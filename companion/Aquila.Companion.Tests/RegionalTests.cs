using AquilaLocal.Companion.Pictures;
using Xunit;

namespace Aquila.Companion.Tests;

public class RegionalTests
{
    private const string Couple = "1girl, 1boy, adult, couple, holding hands, standing, living room, full body BREAK 1girl, red-skinned female, colored skin, long black hair, white sundress, smiling BREAK 1boy, short brown hair, t-shirt, smiling";

    [Fact]
    public void A_coloured_woman_and_an_ordinary_man_get_a_prompt_each()
    {
        Regional.Plan? plan = Regional.For(Couple);
        Assert.NotNull(plan);
        Assert.StartsWith("1girl, 1boy", plan!.Scene);
        Assert.Contains("holding hands", plan.Scene);
        Assert.Contains("adult man on the left, girl on the right", plan.Scene);
        Assert.DoesNotContain("red", plan.Scene);

        Assert.StartsWith("1girl, red-skinned female, red skin, colored skin", plan.Her);
        Assert.Contains("white sundress", plan.Her);
        Assert.Contains("living room", plan.Her);
        Assert.Contains("full body", plan.Her);
        Assert.DoesNotContain("1boy", plan.Her);
        Assert.DoesNotContain("couple", plan.Her);
        Assert.DoesNotContain("holding hands", plan.Her);
        Assert.DoesNotContain("holding hands", plan.Him);
        Assert.DoesNotContain(", adult,", plan.Her + ",");
        Assert.Contains("standing", plan.Him);

        Assert.StartsWith("1boy, adult man, normal human skin", plan.Him);
        Assert.Contains("t-shirt", plan.Him);
        Assert.Contains("living room", plan.Him);
        Assert.DoesNotContain("red", plan.Him);
        Assert.DoesNotContain("1girl", plan.Him);
    }

    [Fact]
    public void A_coloured_man_works_the_same_way_round()
    {
        Regional.Plan? plan = Regional.For("1girl, 1boy, hug, bedroom BREAK 1boy, blue skin, horns BREAK 1girl, blonde hair, nightgown");
        Assert.NotNull(plan);
        Assert.StartsWith("1boy, adult man, blue-skinned male, blue skin, colored skin", plan!.Him);
        Assert.StartsWith("1girl, normal human skin", plan.Her);
        Assert.Contains("nightgown", plan.Her);
        Assert.Contains("hug", plan.Her);
        Assert.Contains("hug", plan.Him);
    }

    [Fact]
    public void Switched_off_the_blocks_become_one_tag_list()
    {
        Assert.Equal("1girl, 1boy, couple, bedroom, red-skinned female, black hair, short hair", Regional.WithoutBreaks("1girl, 1boy, couple, bedroom BREAK 1girl, red-skinned female, black hair BREAK 1boy, short hair"));
        Assert.Equal("1girl, solo, lunch break", Regional.WithoutBreaks("1girl, solo, lunch break"));
    }

    [Theory]
    [InlineData("1girl, 1boy, red-skinned female, holding hands")]
    [InlineData("1girl, 1boy, bedroom BREAK 1girl, red skin BREAK 1boy, blue skin")]
    [InlineData("1girl, 1boy, bedroom BREAK 1girl, black hair BREAK 1boy, brown hair")]
    [InlineData("2girls, bedroom BREAK 1girl, red skin BREAK 1girl, black hair")]
    public void Everything_else_stays_on_the_normal_path(string prompt)
    {
        Assert.Null(Regional.For(prompt));
    }

    [Fact]
    public void The_script_gets_the_values_and_no_stray_quotes()
    {
        Regional.Plan plan = Regional.For(Couple.Replace("white sundress", "white \"sun\" dress"))!;
        var files = new PictureModelFiles(PictureModels.Anime, "sd-cli.exe", @"C:\m\wai.safetensors", "", @"C:\m\vae.safetensors", null);
        string s = Regional.Script(plan, files, 1216, 832, 101, 28, "lowres, bad hands", @"C:\w\mask.png", @"C:\p\out.png");
        Assert.Contains("model_path = \"C:/m/wai.safetensors\"", s);
        Assert.Contains("mask_path = \"C:/w/mask.png\"", s);
        Assert.Contains("seed = 101", s);
        Assert.Contains("width = 1216", s);
        Assert.Contains("cfg_scale = 6.0", s);
        Assert.Contains("region_strength = 0.85", s);
        Assert.Contains("region_steps = 28", s);
        Assert.Contains("a_prompt = \"masterpiece, best quality, amazing quality, 1girl", s);
        Assert.Contains("scene_prompt = \"masterpiece, best quality, amazing quality, very aesthetic", s);
        Assert.DoesNotContain("{", s.Substring(s.IndexOf("var {") + 5, s.IndexOf("}", s.IndexOf("var {")) - s.IndexOf("var {") - 5));
        Assert.DoesNotContain("\"sun\"", s);
    }

    [Fact]
    public void The_mask_is_a_png_white_on_her_side_with_a_soft_middle()
    {
        byte[] png = Regional.MaskPng(1216, 832);
        Assert.Equal(new byte[] { 137, 80, 78, 71 }, png.Take(4));
        // Decode the one row back: inflate after the IHDR chunk.
        int idat = IndexOf(png, "IDAT"u8.ToArray());
        int len = (png[idat - 4] << 24) | (png[idat - 3] << 16) | (png[idat - 2] << 8) | png[idat - 1];
        using var z = new System.IO.Compression.ZLibStream(new MemoryStream(png, idat + 4, len), System.IO.Compression.CompressionMode.Decompress);
        var raw = new MemoryStream();
        z.CopyTo(raw);
        byte[] r = raw.ToArray();
        Assert.Equal((1216 + 1) * 832, r.Length);
        Assert.True(r[1] < 5);
        Assert.True(r[1216] > 250);
        Assert.InRange(r[1 + 608], (byte)120, (byte)135);
    }

    private static int IndexOf(byte[] hay, byte[] needle)
    {
        for (int i = 0; i <= hay.Length - needle.Length; i++)
        {
            if (hay.AsSpan(i, needle.Length).SequenceEqual(needle)) return i;
        }
        return -1;
    }
}
