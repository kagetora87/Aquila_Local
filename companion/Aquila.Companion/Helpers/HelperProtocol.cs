using System.Security.Cryptography;
using System.Text;
using AquilaLocal.Companion.Pictures;

namespace AquilaLocal.Companion.Helpers;

/// <summary>
/// How Aquila talks to "Aquila Helper", the small program that lends another PC's graphics card: the ports, the
/// pairing code, which files a helper may hold, and the messages both sides send. Everything travels over the home
/// network only; every request except the hello carries the pairing code.
/// </summary>
public static class HelperProtocol
{
    /// <summary>The helper's web port (requests, results, file copies).</summary>
    public const int HttpPort = 47200;

    /// <summary>Aquila shouts on this port to find helpers on the network; helpers answer with their hello.</summary>
    public const int DiscoveryPort = 47201;

    /// <summary>Where a helper's ggml RPC server listens while it lends its card to one big pooled model.</summary>
    public const int PoolPort = 50052;

    public const string Probe = "AQUILA-HELPER?";

    /// <summary>Bumped when a message changes in a way an older helper can't follow.</summary>
    public const int Version = 1;

    /// <summary>The folders a helper keeps files in (beside the helper program). Nothing else can be written.</summary>
    public static readonly IReadOnlyList<string> FileRoots = new[] { "sd", "models", "llm", "voice" };

    /// <summary>Her voice runtime and models, sent as one file and unpacked on the helper.</summary>
    public const string VoicePack = "voice/speech-pack.zip";

    // No 0/O, 1/I/L, 5/S, 2/Z: easy to read off one screen and type on another.
    private const string CodeLetters = "346789ABCDEFGHJKMNPQRTUVWXY";

    /// <summary>A new pairing code like "K7PQ-4XMA" (eight characters, about 38 bits).</summary>
    public static string NewCode()
    {
        var sb = new StringBuilder(9);
        for (int i = 0; i < 8; i++)
        {
            if (i == 4)
            {
                sb.Append('-');
            }
            sb.Append(CodeLetters[RandomNumberGenerator.GetInt32(CodeLetters.Length)]);
        }
        return sb.ToString();
    }

    /// <summary>The code as typed, tidied: capitals, no spaces or dashes.</summary>
    public static string NormalizeCode(string? typed)
    {
        var sb = new StringBuilder();
        foreach (char c in (typed ?? "").ToUpperInvariant())
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>Whether two codes match, in constant time.</summary>
    public static bool SameCode(string? a, string? b)
    {
        byte[] x = Encoding.UTF8.GetBytes(NormalizeCode(a));
        byte[] y = Encoding.UTF8.GetBytes(NormalizeCode(b));
        return x.Length >= 8 && CryptographicOperations.FixedTimeEquals(x, y);
    }

    /// <summary>
    /// A helper file path ("models/x.safetensors") made safe: forward slashes, one of <see cref="FileRoots"/> first,
    /// no "..", no drive or rooted path, plain file-name characters. Null when it isn't allowed.
    /// </summary>
    public static string? SafeRelative(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 260)
        {
            return null;
        }
        string p = path.Replace('\\', '/').Trim();
        if (p.StartsWith('/') || p.Contains(':') || p.Contains("//"))
        {
            return null;
        }
        string[] parts = p.Split('/');
        if (parts.Length < 2 || !FileRoots.Contains(parts[0]))
        {
            return null;
        }
        foreach (string part in parts)
        {
            if (part.Length == 0 || part == "." || part == ".." || part.EndsWith('.') || part.EndsWith(' ')
                || part.Any(c => c < 32 || "<>\"|?*".Contains(c)))
            {
                return null;
            }
        }
        return string.Join('/', parts);
    }

    /// <summary>Picture models a card of this size can draw (the anime model fits 8 GB; FLUX Klein wants 12).</summary>
    public static IReadOnlyList<string> PictureModelsFor(long vramBytes)
    {
        const long GiB = 1L << 30;
        var list = new List<string>();
        if (vramBytes >= 7 * GiB)
        {
            list.Add(PictureModels.Anime);
        }
        if (vramBytes >= 11 * GiB)
        {
            list.Add(PictureModels.Fast);
        }
        return list;
    }
}

/// <summary>What a helper says about itself, with or without the code (no secrets in it).</summary>
public sealed record HelperHello(string Id, string Name, int Version, string Gpu, long VramBytes);

/// <summary>A file the helper holds and its size.</summary>
public sealed record HelperFile(string Path, long Bytes);

/// <summary>A helper's full state, for Aquila's "Other PCs" window and for routing.</summary>
public sealed record HelperStatus(
    string Id,
    string Name,
    int Version,
    string Gpu,
    long VramBytes,
    long VramFreeBytes,
    string Driver,
    bool EngineReady,
    string EngineProblem,
    IReadOnlyList<HelperFile> Files,
    IReadOnlyList<string> PictureModels,
    string ChoresModel,
    int ChoresContext,
    bool ChoresLoaded,
    bool Pooling,
    string Busy,
    bool VoiceReady = false,
    bool VoiceLoaded = false,
    bool CanVoice = false);

/// <summary>Which model the helper should keep for background chores, and how much it should read at once.</summary>
public sealed record ChoresConfig(string Model, int Context);

/// <summary>One picture to draw. References travel as file name + base64 bytes.</summary>
public sealed record PictureOrder(string Model, string Prompt, int Width, int Height, long Seed, string Avoid, string KleinEncoder, IReadOnlyList<PictureReference> References, PictureModelTuning? Tuning = null);

public sealed record PictureReference(string Name, string Base64);

/// <summary>A line of a picture's streamed reply: progress, the finished PNG, or what went wrong.</summary>
public sealed record PictureProgress(int Step = 0, int Of = 0, string? Png = null, string? Error = null);

/// <summary>Where a helper's pool server is listening and how much card memory it can give.</summary>
public sealed record PoolReply(int Port, long VramFreeBytes, long VramBytes);

/// <summary>
/// One piece of her speech to make on the helper (the same fields the speech worker takes). A cloned voice's sample
/// travels with it the first time, by its id.
/// </summary>
public sealed record VoiceOrder(string Text, string Speaker, string Mood, double Intensity, string Pace, string Direction, string? ReferenceKey = null, string? ReferenceBase64 = null, string? ReferenceText = null);

/// <summary>The finished speech (a 24 kHz mono WAV, base64), or what went wrong.</summary>
public sealed record VoiceReply(string? Wav = null, string? Error = null, double Seconds = 0, string Backend = "");
