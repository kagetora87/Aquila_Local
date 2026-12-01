using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AquilaLocal;

/// <summary>
/// Picks a gesture for what the assistant is saying. Each finished sentence of a reply is compared
/// with every gesture's name (and optional "when to use it" text) using the small MiniLM meaning model
/// that also powers memory search. It runs on the CPU in a few milliseconds, works with any chat model
/// and adds nothing to the prompt. A literal word match ("eat" in "eating") counts as a strong match.
/// </summary>
public sealed class GestureMatcher : IDisposable
{
	public sealed record GestureMatch(string Name, double Score);

	private readonly string modelDirectory;

	private readonly object gate = new object();

	private readonly StringBuilder pending = new StringBuilder();

	private EmbeddingModel? model;

	private sealed record Target(SpriteAnimation Animation, List<float[]> Vectors, string[] NameStems, string[] DescriptionStems);

	private List<Target> targets = new List<Target>();

	private readonly Dictionary<string, DateTime> lastFired = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

	private bool disposed;

	/// <summary>0 = only obvious moments, 1 = very expressive.</summary>
	public double Sensitivity { get; set; } = 0.5;

	/// <summary>How long before the same gesture may play again. Different gestures can follow each other.</summary>
	public TimeSpan Cooldown { get; set; } = TimeSpan.FromSeconds(8.0);

	public event Action<string>? Fired;

	/// <summary>
	/// Persona chats: only what she visibly does (&lt;action&gt;…&lt;/action&gt;) picks a gesture, never her speech or
	/// private thoughts. Talking about fishing isn't going fishing.
	/// </summary>
	public bool ActionsOnly { get; set; }

	/// <summary>At most this many gestures per reply, so several don't flash past one after another.</summary>
	public int MaxPerReply { get; set; } = 1;

	private int firedThisReply;

	private bool insideAction;

	/// <summary>Streamed text not yet searched for her &lt;gesture&gt; cue.</summary>
	private readonly StringBuilder cueText = new StringBuilder();

	/// <summary>She named a gesture herself in this reply: that's the one, and guessing from her actions stops.</summary>
	private bool cueChosen;

	/// <summary>A gesture she named while thinking; used if the reply itself leaves the cue out.</summary>
	private string? planned;

	private readonly StringBuilder planText = new StringBuilder();

	private bool plannedFired;

	/// <summary>The reply ended while the side engine was still deciding: if it picks nothing, her plan plays.</summary>
	private bool planAfterPick;

	/// <summary>
	/// Her chats, where she's told the animations and picks one with a &lt;gesture&gt; cue: guessing from what she
	/// does still works when she doesn't, but only for clear matches.
	/// </summary>
	public bool PreferCues { get; set; }

	/// <summary>
	/// Her chats: asks the side engine which animation shows what she just did (it gets her animations and the
	/// action, and answers a name or null). Used when her reply doesn't name one; word matching is the fallback.
	/// </summary>
	public Func<IReadOnlyList<AquilaLocal.Companion.GestureOption>, string, Task<string?>>? Picker { get; set; }

	/// <summary>Side-engine picks asked in this reply (each finished action until one plays, at most a few).</summary>
	private int picksThisReply;

	private const int MaxPicksPerReply = 3;

	private bool pickRunning;

	private string? pickWaiting;

	private int replyNumber;

	/// <summary>How much more sure a guess must be when she can pick herself.</summary>
	private const double CueMargin = 0.15;

	public GestureMatcher(string modelDirectory)
	{
		this.modelDirectory = modelDirectory;
	}

	/// <summary>Similarity needed to fire: 0.62 at the lowest sensitivity, 0.44 in the middle, 0.26 at the highest.</summary>
	public double Threshold => 0.62 - 0.36 * Math.Clamp(Sensitivity, 0.0, 1.0);

	/// <summary>Score for a sentence that literally uses the gesture's name ("eating").</summary>
	private const double NameWordScore = 0.75;

	/// <summary>Score for one word in common with a longer name or description: only plays when "very expressive".</summary>
	private const double PartialWordScore = 0.4;

	/// <summary>Score for a sentence that uses a word from "when should it play" ("breakfast").</summary>
	private const double DescriptionWordScore = 0.6;

	private int version;

	private List<AquilaLocal.Companion.GestureOption> options = new List<AquilaLocal.Companion.GestureOption>();

	/// <summary>Finishes when the latest SetAnimations has been read in.</summary>
	public Task Ready { get; private set; } = Task.CompletedTask;

	public void SetAnimations(IEnumerable<SpriteAnimation> animations)
	{
		List<SpriteAnimation> list = animations.Where((SpriteAnimation a) => a.Kind == SpriteKind.Gesture).ToList();
		lock (gate)
		{
			options = list.Select((SpriteAnimation a) => new AquilaLocal.Companion.GestureOption(a.Name, a.Meta.Description ?? "", Array.Empty<string>())).ToList();
		}
		int mine = Interlocked.Increment(ref version);
		Ready = Task.Run(delegate
		{
			List<Target> value = list.Select(BuildTarget).ToList();
			lock (gate)
			{
				// An older set finishing late must never replace a newer one (a deleted animation coming back).
				if (mine == version)
				{
					targets = value;
				}
			}
		});
	}

	/// <summary>Another matcher using the same model folder, for trying out a set that isn't beside the chat.</summary>
	public GestureMatcher Sibling() => new GestureMatcher(modelDirectory) { Sensitivity = Sensitivity };

	/// <summary>
	/// Each phrase of the description ("saying hi, hello, welcome or goodbye") is compared on its
	/// own, because one long list blurs the meaning of every item in it.
	/// </summary>
	private Target BuildTarget(SpriteAnimation animation)
	{
		List<string> phrases = new List<string> { animation.Name };
		// "not for reverse cowgirl" says when it must NOT play: matching on those words would do the opposite.
		string description = WithoutExclusions(animation.Meta.Description ?? "");
		if (!string.IsNullOrWhiteSpace(description))
		{
			phrases.Add(animation.Name + ". " + description);
			phrases.AddRange(from p in Regex.Split(description, "[,;/\\n]|\\bor\\b|\\band\\b", RegexOptions.IgnoreCase)
				select p.Trim() into p
				where p.Length >= 3
				select p);
		}
		List<float[]> vectors = (from p in phrases.Distinct(StringComparer.OrdinalIgnoreCase)
			select Encode(p) into v
			where v != null
			select v).ToList();
		string[] nameStems = Stems(animation.Name);
		string[] descriptionStems = Stems(description).Except(nameStems).ToArray();
		return new Target(animation, vectors, nameStems, descriptionStems);
	}

	/// <summary>A description without its "not for …" / "never when …" parts.</summary>
	internal static string WithoutExclusions(string description)
	{
		string s = Regex.Replace(description, "\\b(not|never|don't|do not|isn't|avoid|except)\\b[^.;\\n]*", "", RegexOptions.IgnoreCase);
		s = Regex.Replace(s, "\\(\\s*\\)", "");
		s = Regex.Replace(s, "\\s*,\\s*([.;]|$)", "$1");
		return Regex.Replace(s, "[ \\t]{2,}", " ").Trim().Trim(',').Trim();
	}

	/// <summary>Call at the start of each reply.</summary>
	public void Reset()
	{
		lock (gate)
		{
			pending.Clear();
			firedThisReply = 0;
			insideAction = false;
			cueText.Clear();
			cueChosen = false;
			planned = null;
			planText.Clear();
			plannedFired = false;
			planAfterPick = false;
			picksThisReply = 0;
			pickRunning = false;
			pickWaiting = null;
			replyNumber++;
		}
	}

	/// <summary>
	/// Feed her thinking. Reasoning models often plan "&lt;gesture&gt;joking&lt;/gesture&gt;" there and then forget
	/// to write it in the reply; the planned one plays as soon as the reply starts, unless the reply names one.
	/// </summary>
	public void FeedReasoning(string text)
	{
		lock (gate)
		{
			if (planText.Length > 20000)
			{
				return;
			}
			planText.Append(text);
			List<string> names = AquilaLocal.Companion.GestureCues.Names(planText.ToString());
			if (names.Count > 0)
			{
				List<string> known = targets.Select((Target t) => t.Animation.Name).ToList();
				// The last one she settled on while thinking.
				planned = Enumerable.Reverse(names).Select((string n) => AquilaLocal.Companion.GestureCues.Match(n, known)).FirstOrDefault((string? n) => n != null) ?? planned;
			}
		}
	}

	private void FirePlanned()
	{
		string? name = null;
		lock (gate)
		{
			// With the side engine picking from what she does, a gesture she only planned while thinking doesn't play:
			// her plans go by mood ("frisky") even mid-activity.
			if (planned != null && !cueChosen && !plannedFired && Picker == null)
			{
				plannedFired = true;
				cueChosen = true;
				name = planned;
				firedThisReply++;
				lastFired[name] = DateTime.UtcNow;
			}
		}
		if (name != null)
		{
			this.Fired?.Invoke(name);
		}
	}

	/// <summary>Finds finished &lt;gesture&gt; cues in the stream and plays the one she named.</summary>
	private void ScanCues(string text)
	{
		string? name = null;
		lock (gate)
		{
			cueText.Append(text);
			string all = cueText.ToString();
			List<string> names = AquilaLocal.Companion.GestureCues.Names(all);
			if (names.Count > 0)
			{
				int end = all.LastIndexOf("</gesture", StringComparison.OrdinalIgnoreCase);
				int close = end >= 0 ? all.IndexOf('>', end) : -1;
				cueText.Remove(0, close >= 0 ? close + 1 : all.Length);
				if (!cueChosen || plannedFired)
				{
					List<string> known = targets.Select((Target t) => t.Animation.Name).ToList();
					name = names.Select((string n) => AquilaLocal.Companion.GestureCues.Match(n, known)).FirstOrDefault((string? n) => n != null);
					if (plannedFired)
					{
						// Her plan already played; the reply's own cue replaces it only if it's a different one.
						plannedFired = false;
						if (string.Equals(name, planned, StringComparison.OrdinalIgnoreCase))
						{
							name = null;
						}
					}
					if (name != null)
					{
						cueChosen = true;
						if (firedThisReply >= MaxPerReply)
						{
							// A guess already played; her own pick still wins.
							firedThisReply = MaxPerReply - 1;
						}
						firedThisReply++;
						lastFired[name] = DateTime.UtcNow;
					}
				}
			}
			else
			{
				int lt = all.LastIndexOf('<');
				if (lt < 0 || all.Length - lt > 80)
				{
					cueText.Clear();
				}
				else if (lt > 0)
				{
					cueText.Remove(0, lt);
				}
			}
		}
		if (name != null)
		{
			this.Fired?.Invoke(name);
		}
	}

	/// <summary>Feed streamed reply text; finished sentences are checked in the background.</summary>
	public void Feed(string text)
	{
		ScanCues(text);
		FirePlanned();
		if (ActionsOnly)
		{
			FeedActions(text);
			return;
		}
		List<string> list = new List<string>();
		lock (gate)
		{
			pending.Append(text);
			string text2 = pending.ToString();
			int num = 0;
			for (int i = 0; i < text2.Length; i++)
			{
				char c = text2[i];
				if ((c == '.' || c == '!' || c == '?' || c == '\n') && (i + 1 >= text2.Length || char.IsWhiteSpace(text2[i + 1])) && i + 1 < text2.Length)
				{
					string text3 = text2.Substring(num, i + 1 - num).Trim();
					if (text3.Length >= 3)
					{
						list.Add(text3);
					}
					num = i + 1;
				}
			}
			pending.Remove(0, num);
		}
		foreach (string item in list)
		{
			Task.Run(delegate
			{
				Check(item);
			});
		}
	}

	/// <summary>Collects the text of each finished &lt;action&gt;…&lt;/action&gt; and checks it as one piece.</summary>
	private void FeedActions(string text)
	{
		List<string> found = new List<string>();
		lock (gate)
		{
			pending.Append(text);
			while (true)
			{
				string all = pending.ToString();
				if (!insideAction)
				{
					int open = all.IndexOf("<action>", StringComparison.OrdinalIgnoreCase);
					if (open < 0)
					{
						// Keep a possible half-written tag at the end, drop the rest.
						int lt = all.LastIndexOf('<');
						pending.Remove(0, (lt >= 0 && all.Length - lt < 8) ? lt : all.Length);
						break;
					}
					pending.Remove(0, open + "<action>".Length);
					insideAction = true;
					continue;
				}
				int close = all.IndexOf("</action>", StringComparison.OrdinalIgnoreCase);
				if (close < 0)
				{
					break;
				}
				string action = all.Substring(0, close).Trim();
				if (action.Length >= 3)
				{
					found.Add(action);
				}
				pending.Remove(0, close + "</action>".Length);
				insideAction = false;
			}
		}
		foreach (string action in found)
		{
			if (Picker != null)
			{
				_ = PickAsync(action);
			}
			else
			{
				Task.Run(delegate
				{
					Check(action);
				});
			}
		}
	}

	/// <summary>
	/// The reply is over and nothing played: the animation she planned while thinking plays after all, so a reply
	/// never ends with her intended gesture lost (the side engine's pick from what she did still comes first).
	/// </summary>
	private void FirePlanAtEnd()
	{
		string? name = null;
		lock (gate)
		{
			if (pickRunning)
			{
				planAfterPick = true;
				return;
			}
			if (planned != null && firedThisReply == 0 && !cueChosen)
			{
				name = planned;
				cueChosen = true;
				firedThisReply++;
				lastFired[name] = DateTime.UtcNow;
			}
		}
		if (name != null)
		{
			this.Fired?.Invoke(name);
		}
	}

	/// <summary>Call when the reply ends so a final sentence without trailing space is checked too.</summary>
	public void Flush()
	{
		if (ActionsOnly)
		{
			lock (gate)
			{
				pending.Clear();
				insideAction = false;
			}
			FirePlanAtEnd();
			return;
		}
		string text;
		lock (gate)
		{
			text = pending.ToString().Trim();
			pending.Clear();
		}
		if (text.Length >= 3)
		{
			Task.Run(delegate
			{
				Check(text);
			});
		}
	}

	/// <summary>
	/// Asks the side engine about one finished action. One question at a time: actions that finish meanwhile wait
	/// (only the latest), and asking stops once something plays.
	/// </summary>
	private async Task PickAsync(string action)
	{
		Func<IReadOnlyList<AquilaLocal.Companion.GestureOption>, string, Task<string?>>? picker;
		List<AquilaLocal.Companion.GestureOption> list;
		int reply;
		lock (gate)
		{
			picker = Picker;
			if (cueChosen || firedThisReply >= MaxPerReply || picksThisReply >= MaxPicksPerReply || options.Count == 0 || picker == null)
			{
				return;
			}
			if (pickRunning)
			{
				pickWaiting = action;
				return;
			}
			pickRunning = true;
			picksThisReply++;
			list = options;
			reply = replyNumber;
		}
		string? name = null;
		bool failed = false;
		try
		{
			name = await picker(list, action).ConfigureAwait(false);
		}
		catch (Exception)
		{
			failed = true;
		}
		string? next = null;
		bool fire = false;
		lock (gate)
		{
			if (reply != replyNumber)
			{
				return;
			}
			pickRunning = false;
			if (name != null && !cueChosen && firedThisReply < MaxPerReply)
			{
				// Her pick: it plays even if the same one played a moment ago (she's still doing it).
				firedThisReply++;
				lastFired[name] = DateTime.UtcNow;
				fire = true;
			}
			else if (!fire)
			{
				next = pickWaiting;
			}
			pickWaiting = null;
		}
		if (fire)
		{
			this.Fired?.Invoke(name!);
			return;
		}
		if (failed)
		{
			// The side engine is busy or unavailable: word matching, as before.
			Check(action);
		}
		if (next != null)
		{
			await PickAsync(next).ConfigureAwait(false);
			return;
		}
		bool planNow;
		lock (gate)
		{
			planNow = planAfterPick && reply == replyNumber;
			planAfterPick = false;
		}
		if (planNow)
		{
			FirePlanAtEnd();
		}
	}

	private void Check(string sentence)
	{
		GestureMatch match = Best(sentence);
		if (match != null && match.Score >= Threshold + (PreferCues ? CueMargin : 0.0))
		{
			lock (gate)
			{
				if (cueChosen)
				{
					return;
				}
				if (lastFired.TryGetValue(match.Name, out DateTime last) && DateTime.UtcNow - last < Cooldown)
				{
					return;
				}
				if (firedThisReply >= MaxPerReply)
				{
					return;
				}
				firedThisReply++;
				lastFired[match.Name] = DateTime.UtcNow;
			}
			this.Fired?.Invoke(match.Name);
		}
	}

	/// <summary>The best-matching gesture and its score, for the Test box. Null when there are none.</summary>
	public GestureMatch? Best(string sentence)
	{
		List<Target> list;
		lock (gate)
		{
			list = targets;
		}
		if (list.Count == 0 || string.IsNullOrWhiteSpace(sentence))
		{
			return null;
		}
		float[] array = Encode(sentence);
		HashSet<string> words = Stems(sentence).ToHashSet();
		GestureMatch match = null;
		foreach (Target item in list)
		{
			double num = 0.0;
			if (array != null)
			{
				foreach (float[] vector in item.Vectors)
				{
					num = Math.Max(num, EmbeddingModel.Similarity(array, vector));
				}
			}
			// Literal words only count when they say the same thing: "reading a book at a library" isn't
			// meant by any sentence that happens to contain "book", and one shared word like "playing" means little.
			int nameHits = item.NameStems.Count(words.Contains);
			if (nameHits > 0 && (nameHits == item.NameStems.Length || nameHits >= 2))
			{
				num = Math.Max(num, NameWordScore);
			}
			else if (nameHits > 0)
			{
				num = Math.Max(num, PartialWordScore);
			}
			int descriptionHits = item.DescriptionStems.Count(words.Contains);
			if (descriptionHits >= 2 || (descriptionHits == 1 && item.DescriptionStems.Length == 1))
			{
				num = Math.Max(num, DescriptionWordScore);
			}
			else if (descriptionHits == 1)
			{
				num = Math.Max(num, PartialWordScore);
			}
			if (match == null || num > match.Score)
			{
				match = new GestureMatch(item.Animation.Name, num);
			}
		}
		return match;
	}

	private float[]? Encode(string text)
	{
		try
		{
			lock (gate)
			{
				if (disposed)
				{
					return null;
				}
				if (model == null)
				{
					model = new EmbeddingModel(modelDirectory);
				}
				return model.Encode(text, CancellationToken.None);
			}
		}
		catch (Exception ex) when (ex is IOException || ex is InvalidOperationException || ex is ArgumentException || ex is UnauthorizedAccessException || ex is DllNotFoundException || ex is TypeInitializationException || ex.GetType().Name == "OnnxRuntimeException")
		{
			return null;
		}
	}

	/// <summary>Crude word stems ("eating" → "eat", "waving" → "wav") for literal matches.</summary>
	private static string[] Stems(string text)
	{
		return (from System.Text.RegularExpressions.Match m in Regex.Matches(text.ToLowerInvariant(), "[a-z]{3,}")
			select m.Value into w
			where !Stop.Contains(w)
			select Stem(w)).Distinct().ToArray();
	}

	private static string Stem(string word)
	{
		string[] array = new string[6] { "ing", "ed", "es", "s", "ly", "er" };
		foreach (string text in array)
		{
			if (word.Length > text.Length + 2 && word.EndsWith(text))
			{
				return word.Substring(0, word.Length - text.Length);
			}
		}
		return word;
	}

	private static readonly HashSet<string> Stop = new HashSet<string>
	{
		"the", "and", "you", "your", "for", "with", "that", "this", "are", "was",
		"but", "not", "have", "has", "can", "will", "just", "from", "what", "when",
		"some", "something", "someone", "saying", "say", "being", "having", "use",
		"like", "about", "them", "they", "then", "there", "here", "really", "very", "much",
		"want", "would", "could", "should", "time", "thing", "things", "one", "all", "out",
		"get", "got", "make", "made", "know", "think", "good", "great", "well", "now", "how",
		"who", "why", "where", "which", "its", "it's", "our", "ours", "his", "her", "him", "she",
		"going", "doing", "look", "looking", "take", "taking", "into", "onto", "over", "around", "little", "bit"
	};

	public void Dispose()
	{
		lock (gate)
		{
			disposed = true;
			model?.Dispose();
			model = null;
		}
	}
}
