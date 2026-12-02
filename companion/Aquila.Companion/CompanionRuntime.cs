using System.Globalization;

namespace AquilaLocal.Companion;

public sealed record PreparedTurn(
    string PersonaId,
    string SystemPrompt,
    string InnerState,
    string RecalledText,
    string TopDrive,
    IReadOnlyList<string> Events,
    IReadOnlyList<DriveChange> Changes,
    IReadOnlyList<Recalled> Recalled,
    InjectedContext Context,
    AppearanceCard Appearance);

/// <param name="SelfChanges">Wardrobe changes she made herself during this turn (also handed to the satisfaction loop).</param>
/// <param name="NotesDue">Not time for the summary pass yet, but enough new messages for a quick note-taking pass.</param>
public sealed record CompletedTurn(LoopResult Loop, long ExchangeId, bool SummaryDue, IReadOnlyList<WardrobeEntry> SelfChanges, bool NotesDue = false);

/// <summary>
/// The persona-agnostic pipeline for one persona: tick drives, apply message events, build her context,
/// then after the reply run the satisfaction loop and remember the exchange. Everything it reads and writes
/// goes through that persona's own store.
/// </summary>
public sealed class CompanionRuntime
{
    /// <summary>A user message less similar than this to everything in her memory is a novelty event.</summary>
    public const double NoveltyBelow = 0.45;

    public PersonaConfig Config { get; }

    public PersonaStore Store { get; }

    public VectorMemory Memory { get; }

    private readonly SatisfactionLoop loop;

    private readonly List<WardrobeEntry> selfChanges = new();

    /// <summary>The user's own "About you" profile (shared by all companions; it isn't persona memory). Set by the app.</summary>
    public string AboutUser { get; set; } = "";

    /// <summary>The soundboard list she may cue sounds from (empty when the soundboard is off or has no sounds).</summary>
    public string Soundboard { get; set; } = "";

    /// <summary>What she's told about her avatar's animations (GestureCues.Prompt), or "". Goes beside the soundboard in her stable prompt.</summary>
    public string Gestures { get; set; } = "";

    private CompanionRuntime(PersonaConfig config, PersonaStore store, IEmbedder embedder, ISatisfactionScorer scorer)
    {
        Config = config;
        Store = store;
        Memory = new VectorMemory(store, embedder);
        loop = new SatisfactionLoop(config, store, scorer);
    }

    /// <summary>Opens a persona for chatting. Throws (never falls back) if anything about her is missing or unreadable.</summary>
    public static CompanionRuntime Open(PersonaRegistry registry, string personaId, IEmbedder embedder, ISatisfactionScorer? scorer = null)
    {
        PersonaConfig config = registry.LoadConfig(personaId);
        List<string> missing = config.MissingInputs();
        if (missing.Count > 0)
        {
            throw new PersonaConfigException($"{config.Name} isn't ready. Still missing: {string.Join("; ", missing)}.");
        }
        PersonaStore store = registry.OpenStore(personaId);
        store.ReadDrives(config.Drives.Select(d => d.Name));
        store.ReadAppearance();
        return new CompanionRuntime(config, store, embedder, scorer ?? new HeuristicScorer()) { Chance = Random.Shared };
    }

    public static CompanionRuntime ForTests(PersonaConfig config, PersonaStore store, IEmbedder embedder) =>
        new(config, store, embedder, new HeuristicScorer());

    /// <param name="verbatimTurnIds">Turns already in the prompt word for word, so recall doesn't repeat them.</param>
    /// <param name="sameSession">True when this isn't the first message of the chat.</param>
    /// <param name="withUser">False when she's talking with another companion: it doesn't count as you talking to her.</param>
    public PreparedTurn Prepare(string userText, ISet<string> verbatimTurnIds, bool sameSession, DateTimeOffset now, bool withUser = true)
    {
        using IDisposable connection = Store.Hold();
        turnText = withUser ? userText : "";
        string[] names = Config.Drives.Select(d => d.Name).ToArray();
        Dictionary<string, DriveValue> drives = Store.ReadDrives(names);
        // Read (and size-check) her card before anything is changed, so a bad card stops the turn cleanly.
        AppearanceCard card = Store.ReadAppearance();
        ContextInjector.AppearanceBlock(Config.Name, card);
        lock (selfChanges)
        {
            selfChanges.Clear();
        }
        DateTimeOffset lastTick = Store.LastTick;

        List<DriveChange> changes = DriveEngine.Tick(Config, drives, lastTick, now);
        var values = drives.ToDictionary(kv => kv.Key, kv => kv.Value.Value);
        foreach (DriveChange c in changes)
        {
            values[c.Drive] = c.New;
        }

        float[] q = Memory.Embed(userText);
        double? closest = Memory.MaxSimilarity(q);
        bool novel = closest is double s && s < NoveltyBelow;
        List<string> events = HeuristicScorer.UserEvents(userText, novel, sameSession);
        List<DriveChange> eventChanges = DriveEngine.ApplyEvents(Config, values, events);
        if (novel && eventChanges.FirstOrDefault(c => c.Reason.Contains(DriveEvents.Novelty)) is DriveChange nc)
        {
            eventChanges[eventChanges.IndexOf(nc)] = nc with { Reason = nc.Reason + string.Create(CultureInfo.InvariantCulture, $" (closest memory {closest:0.00})") };
        }
        changes.AddRange(eventChanges);

        var meta = new Dictionary<string, string> { ["last_tick"] = PersonaStore.Iso(now) };
        if (withUser)
        {
            meta["last_interaction"] = PersonaStore.Iso(now);
        }
        Store.Apply(changes, now, meta: meta);

        (InjectedContext context, string top, card) = Assemble(q, () => PinQuery(userText));
        // Only moments that are really about the same thing come to mind (0.2 let nearly anything in).
        List<Recalled> recalled = Memory.Search(q, Config.Memory.RetrieveTopK, verbatimTurnIds, RecallAbove);
        // Names, places and dates the meaning search can miss: moments that share a rare word with the message.
        foreach (Recalled k in Memory.KeywordSearch(userText, MaxByWord, verbatimTurnIds).Where(k => recalled.All(r => r.Exchange.Id != k.Exchange.Id)))
        {
            recalled.Add(k);
        }
        string recalledText = ContextInjector.RecalledBlock(recalled, now);
        // Now and then a looser association drifts up, the way one thing reminds a person of another.
        if (Chance != null && Chance.NextDouble() < AssociationChance)
        {
            Recalled? loose = Memory.Search(q, 8, verbatimTurnIds, AssociateAbove)
                .Where(r => r.Similarity < RecallAbove && now - r.Exchange.At > TimeSpan.FromDays(1) && recalled.All(x => x.Exchange.Id != r.Exchange.Id))
                .OrderBy(_ => Chance.Next()).FirstOrDefault();
            if (loose != null)
            {
                string assoc = ContextInjector.AssociationBlock(loose, now);
                recalledText = recalledText.Length > 0 ? recalledText + "\n" + assoc : assoc;
            }
        }
        return new PreparedTurn(Config.Id, context.SystemPrompt, context.InnerState,
            recalledText, top, events, changes, recalled, context, card);
    }

    /// <summary>The last few exchanges and the new message: what the conversation is about lately.</summary>
    private float[]? PinQuery(string userText)
    {
        string recent = string.Join("\n", Store.RecentExchanges(4).Select(e => e.User + "\n" + e.Reply)) + "\n" + userText;
        recent = recent.Trim();
        return recent.Length == 0 ? null : Memory.Embed(recent.Length > 4000 ? recent[^4000..] : recent);
    }

    /// <summary>
    /// Reads her current state from her own store and assembles her context: pinned summary, drives, appearance
    /// card. Reads only; throws (naming the file) if anything is missing. This is the part that runs every turn
    /// and is held under 100 ms.
    /// </summary>
    public (InjectedContext Context, string TopDrive, AppearanceCard Card) Assemble() => Assemble(null, null);

    /// <param name="turnQuery">The new message, embedded: memories left out of the pinned block that match it come back to her on this message.</param>
    /// <param name="pinQuery">What the conversation is about lately; picks which memories are pinned when they don't all fit.</param>
    public (InjectedContext Context, string TopDrive, AppearanceCard Card) Assemble(float[]? turnQuery, Func<float[]?>? pinQuery)
    {
        using IDisposable connection = Store.Hold();
        Dictionary<string, DriveValue> drives = Store.ReadDrives(Config.Drives.Select(d => d.Name));
        AppearanceCard card = Store.ReadAppearance();
        string top = DriveEngine.TopDrive(Config, drives);
        string achievements = ContextInjector.AchievementsBlock(Store.Achievements(ContextInjector.AchievementsShown), Store.AchievementCount());
        (StateBlock summary, string fresh) = PinnedSummary(turnQuery, pinQuery);
        return (ContextInjector.Assemble(Config, summary, drives, top, card, achievements, AboutUser, Gestures.Trim().Length > 0 ? (Soundboard.Trim() + "\n" + Gestures.Trim()).Trim() : Soundboard, fresh, MemoryCap, StyleExamples), top, card);
    }

    /// <summary>
    /// The app's share-out of the context window for this chat (null: the persona's own fixed caps, as before).
    /// Sets how much long-term memory is pinned and when older messages are folded.
    /// </summary>
    public ContextBudget? Budget { get; set; }

    /// <summary>A few replies of hers you liked (RatingStore.ExamplesBlock), in her stable prompt. See <see cref="OfferStyleExamples"/>.</summary>
    public string StyleExamples { get; private set; } = "";

    private string examplesFor = "\0";

    /// <summary>
    /// Takes the latest liked examples only when the chat is re-cut (the pin key changes), like her pinned memory,
    /// so a new 👍 doesn't make the model re-read the whole chat; it shows up from the next fold or chat.
    /// </summary>
    public void OfferStyleExamples(string block)
    {
        if (PinKey.Length == 0 || PinKey != examplesFor)
        {
            examplesFor = PinKey;
            StyleExamples = block;
        }
    }

    /// <summary>How much pinned long-term memory she gets: the budget's share, never less than her own setting.</summary>
    public int MemoryCap => Math.Max(Config.Memory.SummaryTokenCap, Budget?.Memory ?? 0);

    /// <summary>
    /// Set by the app to the chat and how much of it is folded into her memory. While it stays the same, the
    /// long-term memory in her system prompt stays exactly as it was, so the model can reuse what it already read
    /// of the conversation; memories added meanwhile (quick notes, reflections) go on the current message instead.
    /// Empty: always the latest memory in the system prompt.
    /// </summary>
    public string PinKey { get; set; } = "";

    private string pinnedFor = "";

    private HashSet<long> pinnedIds = new();

    /// <summary>Every memory that existed when the block was pinned (pinned or left out), so newer ones can be told apart.</summary>
    private HashSet<long> knownIds = new();

    private readonly Dictionary<long, float[]> entryVectors = new();

    /// <summary>At most this many memories newer than the pinned ones are shown on the current message.</summary>
    public const int MaxFreshMemories = 15;

    /// <summary>At most this many left-out memories come back on a message, when they match it this closely.</summary>
    public const int MaxResurfaced = 4;

    public const double ResurfaceAbove = 0.35;

    /// <summary>At most this many past moments, and this many left-out memories, come back by a shared rare word.</summary>
    public const int MaxByWord = 2;

    /// <summary>The message being answered, for recall by exact words.</summary>
    private string turnText = "";

    /// <summary>What happened at the last pin, for the activity log: memories pinned of all, and how many were left out.</summary>
    public (int Pinned, int Total) LastPin { get; private set; }

    private (StateBlock Summary, string Fresh) PinnedSummary(float[]? turnQuery, Func<float[]?>? pinQuery)
    {
        List<MemoryEntry> active = Store.ActiveMemory();
        if (PinKey.Length == 0 || PinKey != pinnedFor)
        {
            pinnedFor = PinKey;
            knownIds = active.Select(e => e.Id).ToHashSet();
            pinnedIds = MemoryPick.Choose(active, MemoryCap, pinQuery, VectorOf, perEntry: 4).Select(e => e.Id).ToHashSet();
            LastPin = (pinnedIds.Count, active.Count);
        }
        List<MemoryEntry> pinned = active.Where(e => pinnedIds.Contains(e.Id)).ToList();
        List<MemoryEntry> newer = active.Where(e => !knownIds.Contains(e.Id)).TakeLast(MaxFreshMemories).ToList();
        var summary = new StateBlock
        {
            Facts = pinned.Where(e => e.Layer == MemoryLayers.Facts).Select(Dated).ToList(),
            Feelings = pinned.Where(e => e.Layer == MemoryLayers.Feelings).Select(Dated).ToList(),
            Hooks = pinned.Where(e => e.Layer == MemoryLayers.Hooks).Select(Dated).ToList()
        };
        string fresh = newer.Count == 0 ? "" : "[Newly in your long-term memory (since this chat's memory was pinned)]\n" + string.Join("\n", newer.Select(e => "- " + Dated(e))) + "\n[End new memories]";
        if (turnQuery != null)
        {
            List<MemoryEntry> leftOut = active.Where(e => knownIds.Contains(e.Id) && !pinnedIds.Contains(e.Id)).ToList();
            List<MemoryEntry> back = leftOut
                .Select(e => (Entry: e, Sim: VectorMemory.Cosine(turnQuery, VectorOf(e))))
                .Where(x => x.Sim >= ResurfaceAbove)
                .OrderByDescending(x => x.Sim)
                .Take(MaxResurfaced)
                .Select(x => x.Entry)
                .ToList();
            if (turnText.Length > 0 && leftOut.Count > 0)
            {
                // The rarity of a word is judged against all her memories, not just the left-out ones.
                List<HashSet<string>> terms = active.Select(e => KeywordRecall.Terms(e.Text)).ToList();
                var leftIds = leftOut.Select(e => e.Id).ToHashSet();
                int byWord = 0;
                foreach ((int index, _) in KeywordRecall.Rank(terms, turnText, active.Count))
                {
                    MemoryEntry e = active[index];
                    if (byWord >= MaxByWord)
                    {
                        break;
                    }
                    if (leftIds.Contains(e.Id) && !back.Contains(e))
                    {
                        back.Add(e);
                        byWord++;
                    }
                }
            }
            if (back.Count > 0)
            {
                string came = "[From your long-term memory, this came back to you just now]\n" + string.Join("\n", back.Select(e => "- " + Dated(e))) + "\n[End]";
                fresh = fresh.Length > 0 ? fresh + "\n" + came : came;
            }
        }
        return (summary, fresh);
    }

    /// <summary>"(Nov 28) …": when she came to know it, so two kisses on different days stay two days. Seed memories are from before, so undated.</summary>
    public static string Dated(MemoryEntry e) => e.Author == MemoryAuthors.Seed ? e.Text : "(" + e.At.ToLocalTime().ToString("MMM d", CultureInfo.InvariantCulture) + ") " + e.Text;

    private float[] VectorOf(MemoryEntry e)
    {
        lock (entryVectors)
        {
            if (entryVectors.TryGetValue(e.Id, out float[]? v))
            {
                return v;
            }
        }
        float[] made = Memory.Embed(e.Text);
        lock (entryVectors)
        {
            entryVectors[e.Id] = made;
        }
        return made;
    }

    /// <summary>
    /// Logs a wardrobe change (hers through the change_outfit tool, or the operator's). Anything the change
    /// leaves out stays as it was. Append-only: the old outfit stays in her diary.
    /// </summary>
    public WardrobeEntry ChangeWardrobe(WardrobeChange change, string reason, string author, DateTimeOffset now)
    {
        if (change.IsEmpty)
        {
            throw new ArgumentException("Say what changed: outfit, colour, fabric or condition.");
        }
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("A wardrobe change needs a reason.");
        }
        Wardrobe current = Store.ReadAppearance().Wardrobe.Wardrobe;
        var next = new Wardrobe
        {
            Outfit = Pick(change.Outfit, current.Outfit),
            Color = Pick(change.Color, current.Color),
            Fabric = Pick(change.Fabric, current.Fabric),
            Condition = Pick(change.Condition, current.Condition)
        };
        long id = Store.AppendWardrobe(next, author, reason, now);
        WardrobeEntry entry = Store.WardrobeHistory().Last(e => e.Id == id);
        if (author == MemoryAuthors.Persona)
        {
            lock (selfChanges)
            {
                selfChanges.Add(entry);
            }
        }
        return entry;
    }

    private static string Pick(string? change, string current) => string.IsNullOrWhiteSpace(change) ? current : change.Trim();

    /// <param name="spoken">True when the user said this aloud (it reached her as a transcript), so she can later tell hearing from reading.</param>
    /// <summary>How close (cosine, MiniLM) a past moment must be to the new message to be recalled.</summary>
    public const double RecallAbove = 0.38;

    /// <summary>How often a loose association is offered ("that reminds me…"), and how loose it may be.</summary>
    public const double AssociationChance = 0.25;

    public const double AssociateAbove = 0.25;

    /// <summary>Chance for associations: null (tests) offers none; the app's Open passes Random.Shared.</summary>
    public Random? Chance { get; init; }

    public CompletedTurn Complete(PreparedTurn prepared, string chatId, string turnId, string userText, string reply, DateTimeOffset now, bool spoken = false)
    {
        if (prepared.PersonaId != Config.Id)
        {
            throw new InvalidOperationException($"A turn prepared for '{prepared.PersonaId}' can't be completed by '{Config.Id}'.");
        }
        using IDisposable connection = Store.Hold();
        double? similarity = Memory.MaxSimilarity(Memory.Embed(reply), minimumMemories: 10);
        List<WardrobeEntry> mine;
        lock (selfChanges)
        {
            mine = selfChanges.ToList();
            selfChanges.Clear();
        }
        LoopResult result = loop.Run(new TurnObservation(userText, reply, prepared.TopDrive, similarity, mine), now);
        // She remembers what you said and did, never what you only thought.
        long id = Memory.Add(chatId, turnId, now, ThoughtMarkup.StripThoughts(userText), Sounds.SoundCues.Strip(reply), spoken);
        var bookkeeping = new Summarizer(Config, Store, NoGenerator.Instance) { Budget = Budget };
        bool summaryDue = bookkeeping.IsDue;
        bool notesDue = !summaryDue && bookkeeping.NotesDue;
        return new CompletedTurn(result, id, summaryDue, mine, notesDue);
    }

    public Summarizer Summarizer(ITextGenerator generator) => new(Config, Store, generator) { Budget = Budget };
}

/// <summary>Stands in where only a summarizer's bookkeeping is needed, never its model.</summary>
internal sealed class NoGenerator : ITextGenerator
{
    public static readonly NoGenerator Instance = new();

    public Task<string> GenerateJsonAsync(string system, string user, int maxTokens, CancellationToken ct) =>
        throw new InvalidOperationException("No model is connected here.");
}
