using AquilaLocal.Companion.Helpers;
using AquilaLocal.Companion.Pictures;
using Xunit;

namespace Aquila.Companion.Tests;

public sealed class HelperTests
{
    [Fact]
    public void Pairing_codes_are_easy_to_type_and_compared_loosely()
    {
        string code = HelperProtocol.NewCode();
        Assert.Matches("^[346789A-Y]{4}-[346789A-Y]{4}$", code);
        Assert.DoesNotContain('O', code);
        Assert.DoesNotContain('I', code);
        Assert.True(HelperProtocol.SameCode(code, code.ToLowerInvariant().Replace("-", " ")));
        Assert.False(HelperProtocol.SameCode(code, "AAAA-AAAA"));
        Assert.False(HelperProtocol.SameCode("", ""));
        Assert.False(HelperProtocol.SameCode("ABC", "ABC"));
    }

    [Theory]
    [InlineData("models/wai.safetensors", "models/wai.safetensors")]
    [InlineData("sd\\sd-cli.exe", "sd/sd-cli.exe")]
    [InlineData("llm/gemma.gguf", "llm/gemma.gguf")]
    [InlineData("../evil", null)]
    [InlineData("models/../../evil", null)]
    [InlineData("C:/Windows/x.dll", null)]
    [InlineData("/etc/passwd", null)]
    [InlineData("llama/llama-server.exe", null)]
    [InlineData("models", null)]
    [InlineData("models/a<b", null)]
    [InlineData("models//x", null)]
    [InlineData("models/x.", null)]
    public void Only_the_helpers_own_folders_can_be_written(string path, string? expected)
    {
        Assert.Equal(expected, HelperProtocol.SafeRelative(path));
    }

    [Fact]
    public void Picture_models_by_card_size()
    {
        const long GiB = 1L << 30;
        Assert.Equal(new[] { PictureModels.Anime }, HelperProtocol.PictureModelsFor(8188L << 20));
        Assert.Equal(new[] { PictureModels.Anime, PictureModels.Fast }, HelperProtocol.PictureModelsFor(12282L << 20));
        Assert.Empty(HelperProtocol.PictureModelsFor(6 * GiB));
    }

    [Fact]
    public void The_chores_model_is_the_gemma_12b_when_it_fits_else_the_largest_that_does()
    {
        string dir = Path.Combine(Path.GetTempPath(), "helper-models-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string Make(string name, long bytes)
            {
                string p = Path.Combine(dir, name);
                using (var f = File.Create(p))
                {
                    f.SetLength(bytes);
                }
                return p;
            }
            string gemma12 = Make("gemma-4-12b-heretic-IQ4_XS.gguf", 6_635_255_136);
            string big = Make("gemma-4-31B-it-ARA-heretic.i1-IQ4_XS.gguf", 16_735_792_288);
            Make("gemma-4-31B-it-ARA-heretic.i1-IQ4_XS.mmproj-Q8_0.gguf", 809_541_984);
            string small = Make("tiny-3b.gguf", 2_000_000_000);
            string[] files = Directory.GetFiles(dir);
            // The 4060's 8 GB: the 12B (the engine keeps a layer or two on the processor if it must).
            Assert.Equal(gemma12, HelperSetup.ChoresModel(files, 8188L << 20));
            // A 6 GB card: the 12B doesn't fit, the small one does; never a vision file or the 31B.
            Assert.Equal(small, HelperSetup.ChoresModel(files, 6144L << 20));
            Assert.Null(HelperSetup.ChoresModel(files, 2048L << 20));
            Assert.NotEqual(big, HelperSetup.ChoresModel(files, 24L << 30));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Only_missing_or_different_files_are_copied()
    {
        var wanted = new[] { new HelperCopy("sd/a.dll", "x", 10), new HelperCopy("models/m.gguf", "y", 20), new HelperCopy("models/v.st", "z", 5) };
        var there = new[] { new HelperFile("sd/a.dll", 10), new HelperFile("models/m.gguf", 19) };
        Assert.Equal(new[] { "models/m.gguf", "models/v.st" }, HelperSetup.Missing(wanted, there).Select(c => c.Path));
    }

    [Fact]
    public void Sizes_and_times_in_words()
    {
        Assert.Equal("6.5 GB", HelperSetup.Size(7_000_000_000));
        Assert.Equal("320 MB", HelperSetup.Size(335_544_320));
        Assert.Equal("about a minute", HelperSetup.CopyTime(100L << 20));
        Assert.Equal("about 6 minutes", HelperSetup.CopyTime(8_000_000_000));
    }
}
