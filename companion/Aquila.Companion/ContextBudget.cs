namespace AquilaLocal.Companion;

/// <summary>
/// How a companion's context window is shared out, worked out from the window the engine actually has (so a
/// bigger window, for example the shared model across PCs, gives her more of everything automatically).
/// All figures are in <see cref="TokenEstimate"/> tokens (characters / 3), which overstate real Gemma/Qwen
/// tokens by about a quarter, so the shares hold with margin.
/// <list type="bullet">
/// <item>Reply: what the reply (thinking included) may use; set by the app.</item>
/// <item>Side jobs: room left in the shared cache for background work on the second slot (notes, summaries,
/// gesture picks) while her chat stays loaded.</item>
/// <item>Core: her sheet, how-to guidance, about you, avatar and sound lists, tool definitions. Not trimmed;
/// it is set aside so the rest is sized against what's really left.</item>
/// <item>Memory: her pinned long-term memory (facts, feelings, open threads).</item>
/// <item>Live: what goes on the current message (now, drives, appearance, her day, recalled moments).</item>
/// <item>History: the conversation word for word. Older messages are folded into memory only when it's full,
/// and then down to <see cref="FoldTo"/>, so the start of the prompt stays put for many turns.</item>
/// </list>
/// </summary>
public sealed record ContextBudget(int Context, int Reply, int SideJobs, int Prompt, int Core, int Memory, int Live, int History, int FoldTo)
{
    public const double MemoryShare = 0.16;
    public const double LiveShare = 0.12;
    public const double CoreShare = 0.12;
    public const double SideShare = 0.20;
    public const double FoldDownTo = 0.6;

    public const int MinMemory = 1500;
    public const int MaxMemory = 12000;
    public const int MinLive = 1500;
    public const int MaxLive = 8000;
    public const int MinCore = 2500;
    public const int MaxCore = 6000;
    public const int MinHistory = 2000;
    public const int MinSide = 4096;
    public const int MaxSide = 16384;

    /// <param name="contextTokens">The window the chat slot really has (real tokens).</param>
    /// <param name="replyTokens">What a reply may use (real tokens).</param>
    public static ContextBudget For(int contextTokens, int replyTokens)
    {
        if (contextTokens <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(contextTokens), "The context window must be positive.");
        }
        int reply = Math.Clamp(replyTokens, 0, contextTokens / 2);
        int side = Math.Clamp((int)(contextTokens * SideShare), MinSide, MaxSide);
        // Real tokens to estimate tokens: the estimate is ~1.3x real, so the same window holds ~1.3x estimate.
        int prompt = Math.Max(0, (int)((contextTokens - reply - side - 64) * 1.3));
        int core = Math.Clamp((int)(prompt * CoreShare), MinCore, MaxCore);
        int memory = Math.Clamp((int)(prompt * MemoryShare), MinMemory, MaxMemory);
        int live = Math.Clamp((int)(prompt * LiveShare), MinLive, MaxLive);
        int history = Math.Max(MinHistory, prompt - core - memory - live);
        return new ContextBudget(contextTokens, reply, side, prompt, core, memory, live, history, (int)(history * FoldDownTo));
    }

    /// <summary>The estimate for one remembered exchange as it sits in her chat (a little for the message wrapping).</summary>
    public static int ExchangeTokens(Exchange e) => TokenEstimate.Of(e.User) + TokenEstimate.Of(e.Reply) + 12;

    /// <summary>"memory 7.1k · now 5.3k · chat 26.6k of 44.4k": the plan, for the activity log.</summary>
    public string Describe() =>
        $"memory {K(Memory)} · right now {K(Live)} · conversation {K(History)} (folds down to {K(FoldTo)}) · her core {K(Core)} · background jobs {K(SideJobs)} · reply {K(Reply)}";

    public static string K(int tokens) => tokens >= 1000 ? (tokens / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "k" : tokens.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
