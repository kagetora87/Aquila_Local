using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace AquilaLocal.Companion.Helpers;

/// <summary>One file in a Hugging Face model repository: its name, size and SHA-256 fingerprint.</summary>
public sealed record HubFile(string Name, long Bytes, string Sha256);

/// <summary>Where a download is: bytes so far of the total, or (Checking) the fingerprint being checked.</summary>
public readonly record struct DownloadProgress(long Done, long Total, bool Checking);

/// <summary>
/// The sharper copy of the chat model for the shared (pooled) mode: the same Gemma 4 31B ARA-heretic, stored at
/// 6 bits (Q6_K, about 26 GB) instead of about 4 (IQ4_XS, about 17 GB). Same voice, better nuance. It needs the
/// laptop's card plus one other PC's (8 GB or more) to fit, so it's only used while the model is shared.
/// The file's name, size and fingerprint come from Hugging Face itself when the download starts; the download
/// resumes where it stopped and the file is only kept when its fingerprint matches.
/// </summary>
public static class BigModelDownload
{
    public const string Repository = "mradermacher/gemma-4-31B-it-ARA-heretic-GGUF";

    /// <summary>The quality picked for two or three PCs.</summary>
    public const string Quant = "Q6_K";

    public const string Description = "Gemma 4 31B ARA-heretic, sharper copy (Q6_K)";

    /// <summary>Room left on the drive beside the model, so Windows doesn't run out of space.</summary>
    public const long SpareBytes = 3L << 30;

    public static string ListUrl => "https://huggingface.co/api/models/" + Repository + "/tree/main";

    public static string FileUrl(HubFile file) => "https://huggingface.co/" + Repository + "/resolve/main/" + Uri.EscapeDataString(file.Name);

    /// <summary>
    /// The single-file GGUF of the wanted quant in a Hugging Face tree listing (never a vision file or a split
    /// "-00001-of-" part), with its size and fingerprint; null when the listing has none.
    /// </summary>
    public static HubFile? Pick(string listingJson, string quant = Quant)
    {
        using JsonDocument doc = JsonDocument.Parse(listingJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        foreach (JsonElement e in doc.RootElement.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("path", out JsonElement p) || p.ValueKind != JsonValueKind.String)
            {
                continue;
            }
            string name = p.GetString()!;
            if (name.Contains('/') || name.Contains("mmproj", StringComparison.OrdinalIgnoreCase) || name.Contains("-of-", StringComparison.OrdinalIgnoreCase)
                || !name.EndsWith("." + quant + ".gguf", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (!e.TryGetProperty("lfs", out JsonElement lfs) || lfs.ValueKind != JsonValueKind.Object
                || !lfs.TryGetProperty("oid", out JsonElement oid) || oid.ValueKind != JsonValueKind.String
                || !lfs.TryGetProperty("size", out JsonElement size) || !size.TryGetInt64(out long bytes))
            {
                continue;
            }
            string sha = oid.GetString()!;
            if (sha.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            {
                sha = sha[7..];
            }
            if (sha.Length != 64 || !sha.All(Uri.IsHexDigit) || bytes <= 0)
            {
                continue;
            }
            return new HubFile(name, bytes, sha.ToLowerInvariant());
        }
        return null;
    }

    /// <summary>Asks Hugging Face which file to fetch.</summary>
    public static async Task<HubFile> FindAsync(HttpClient http, CancellationToken token)
    {
        string json = await http.GetStringAsync(ListUrl, token).ConfigureAwait(false);
        return Pick(json) ?? throw new IOException("Hugging Face doesn't list a " + Quant + " file for " + Repository + " right now.");
    }

    /// <summary>
    /// Downloads <paramref name="file"/> into <paramref name="folder"/> and returns its path. A finished, matching
    /// copy is reused; a half-finished one (name.part) carries on from where it stopped. The finished file only
    /// gets its real name once its fingerprint matches.
    /// </summary>
    public static async Task<string> DownloadAsync(HttpClient http, string url, HubFile file, string folder, IProgress<DownloadProgress>? progress, CancellationToken token)
    {
        string target = Path.Combine(folder, Path.GetFileName(file.Name));
        if (File.Exists(target) && new FileInfo(target).Length == file.Bytes)
        {
            return target;
        }
        string part = target + ".part";
        long have = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (have > file.Bytes)
        {
            File.Delete(part);
            have = 0;
        }
        if (have < file.Bytes)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (have > 0)
            {
                request.Headers.Range = new RangeHeaderValue(have, null);
            }
            using HttpResponseMessage r = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (r.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                // What's there doesn't line up with the file any more: start over.
                File.Delete(part);
                return await DownloadAsync(http, url, file, folder, progress, token).ConfigureAwait(false);
            }
            r.EnsureSuccessStatusCode();
            bool resumed = have > 0 && r.StatusCode == HttpStatusCode.PartialContent;
            if (!resumed)
            {
                have = 0;
            }
            await using Stream from = await r.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var to = new FileStream(part, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
            byte[] buffer = new byte[1 << 20];
            long lastReport = 0;
            int n;
            while ((n = await from.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                if (have + n > file.Bytes)
                {
                    throw new IOException("The download came out bigger than the file should be.");
                }
                await to.WriteAsync(buffer.AsMemory(0, n), token).ConfigureAwait(false);
                have += n;
                if (have - lastReport >= 16L << 20 || have == file.Bytes)
                {
                    lastReport = have;
                    progress?.Report(new DownloadProgress(have, file.Bytes, Checking: false));
                }
            }
        }
        if (new FileInfo(part).Length != file.Bytes)
        {
            throw new IOException("The download stopped early. Press the button again and it carries on from where it stopped.");
        }
        progress?.Report(new DownloadProgress(file.Bytes, file.Bytes, Checking: true));
        string sha;
        await using (var s = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true))
        {
            sha = Convert.ToHexString(await SHA256.HashDataAsync(s, token).ConfigureAwait(false));
        }
        if (!sha.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(part);
            throw new IOException("The downloaded file didn't match its fingerprint, so it was thrown away. Press the button to download it again.");
        }
        File.Move(part, target, overwrite: true);
        return target;
    }
}
