using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using AquilaLocal.Companion.Helpers;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class BigModelDownloadTests
{
    private const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void Picks_the_single_Q6_K_file_with_its_size_and_fingerprint()
    {
        string json = $$$"""
        [
          {"type":"file","path":".gitattributes","size":2000},
          {"type":"file","path":"gemma-4-31B-it-ARA-heretic.mmproj-Q6_K.gguf","size":10,"lfs":{"oid":"{{{Sha}}}","size":10}},
          {"type":"file","path":"gemma-4-31B-it-ARA-heretic.Q6_K.gguf-00001-of-00002.gguf","size":10,"lfs":{"oid":"{{{Sha}}}","size":10}},
          {"type":"file","path":"gemma-4-31B-it-ARA-heretic.Q8_0.gguf","size":33000000000,"lfs":{"oid":"{{{Sha}}}","size":33000000000}},
          {"type":"file","path":"gemma-4-31B-it-ARA-heretic.Q6_K.gguf","size":25900000000,"lfs":{"oid":"sha256:{{{Sha.ToUpperInvariant()}}}","size":25900000000}}
        ]
        """;
        HubFile? f = BigModelDownload.Pick(json);
        Assert.NotNull(f);
        Assert.Equal("gemma-4-31B-it-ARA-heretic.Q6_K.gguf", f!.Name);
        Assert.Equal(25_900_000_000, f.Bytes);
        Assert.Equal(Sha, f.Sha256);
        Assert.Equal("gemma-4-31B-it-ARA-heretic.Q8_0.gguf", BigModelDownload.Pick(json, "Q8_0")!.Name);
        Assert.Null(BigModelDownload.Pick(json, "IQ4_XS"));
        Assert.Null(BigModelDownload.Pick("{}"));
        Assert.Null(BigModelDownload.Pick("""[{"path":"../x.Q6_K.gguf","lfs":{"oid":"bad","size":1}}]"""));
    }

    [Fact]
    public async Task Downloads_resume_where_they_stopped_and_only_a_matching_file_is_kept()
    {
        byte[] data = RandomNumberGenerator.GetBytes(3 << 20);
        var file = new HubFile("m.Q6_K.gguf", data.Length, Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant());
        string dir = Path.Combine(Path.GetTempPath(), "bigmodel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // Half of it is already there from an earlier try.
            File.WriteAllBytes(Path.Combine(dir, "m.Q6_K.gguf.part"), data.AsSpan(0, data.Length / 2).ToArray());
            var server = new RangeServer(data);
            using var http = new HttpClient(server);
            var seen = new List<DownloadProgress>();
            string path = await BigModelDownload.DownloadAsync(http, "https://example.test/m", file, dir, new SyncProgress(seen.Add), CancellationToken.None);
            Assert.Equal(Path.Combine(dir, "m.Q6_K.gguf"), path);
            Assert.Equal(data, File.ReadAllBytes(path));
            Assert.False(File.Exists(path + ".part"));
            Assert.Equal(data.Length / 2, server.LastFrom);
            Assert.True(seen.Last().Checking);

            // Already there: nothing is fetched again.
            server.Requests = 0;
            await BigModelDownload.DownloadAsync(http, "https://example.test/m", file, dir, null, CancellationToken.None);
            Assert.Equal(0, server.Requests);

            // A wrong fingerprint: the file is thrown away, not kept.
            File.Delete(path);
            var wrong = file with { Sha256 = Sha };
            await Assert.ThrowsAsync<IOException>(() => BigModelDownload.DownloadAsync(http, "https://example.test/m", wrong, dir, null, CancellationToken.None));
            Assert.Empty(Directory.GetFiles(dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private sealed class SyncProgress(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }

    private sealed class RangeServer(byte[] data) : HttpMessageHandler
    {
        public long LastFrom { get; private set; } = -1;

        public int Requests { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            long from = request.Headers.Range?.Ranges.First().From ?? 0;
            LastFrom = from;
            var r = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(data, (int)from, data.Length - (int)from)
            };
            if (from > 0)
            {
                r.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, data.Length - 1, data.Length);
            }
            return Task.FromResult(r);
        }
    }
}
