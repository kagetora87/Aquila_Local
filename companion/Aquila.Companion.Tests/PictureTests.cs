using AquilaLocal.Companion;
using AquilaLocal.Companion.Pictures;
using System.Text.Json;
using Xunit;

namespace Aquila.Companion.Tests;

/// <summary>
/// The built-in image generator: finds its files (and names what's missing), builds the engine command with the
/// settings measured on the laptop, reads picture requests, and tidies the prompt the chat model writes.
/// </summary>
public sealed class PictureTests
{
    private static PictureKit Kit(TempDir dir, bool fast = true, bool best = true)
    {
        var kit = new PictureKit(dir.File("imagegen"));
        Directory.CreateDirectory(kit.EngineFolder);
        Directory.CreateDirectory(kit.ModelsFolder);
        File.WriteAllText(Path.Combine(kit.EngineFolder, "sd-cli.exe"), "");
        if (fast)
        {
            foreach (string f in new[] { "flux3-image-klein-Q8_0.gguf", "Qwen3VL-4B-Instruct-Q4_K_M.gguf", "flux2-vae.safetensors" })
            {
                File.WriteAllText(Path.Combine(kit.ModelsFolder, f), "");
            }
        }
        if (best)
        {
            foreach (string f in new[] { "qwen_image_2.1-Q8_0.gguf", "qwen_image_2.1_vae_bf16.safetensors", "Qwen3VL-8B-Instruct-Q4_K_M.gguf", "mmproj-Qwen3VL-8B-Instruct-F16.gguf" })
            {
                File.WriteAllText(Path.Combine(kit.ModelsFolder, f), "");
            }
        }
        return kit;
    }

    [Fact]
    public void Finds_the_files_installed_on_the_laptop()
    {
        using var dir = new TempDir();
        PictureKit kit = Kit(dir);

        PictureModelFiles fast = kit.Resolve(PictureModels.Fast);
        PictureModelFiles best = kit.Resolve(PictureModels.Best);

        Assert.EndsWith("flux3-image-klein-Q8_0.gguf", fast.Diffusion);
        Assert.EndsWith("Qwen3VL-4B-Instruct-Q4_K_M.gguf", fast.TextEncoder);
        Assert.Null(fast.Vision);
        Assert.EndsWith("qwen_image_2.1-Q8_0.gguf", best.Diffusion);
        Assert.EndsWith("Qwen3VL-8B-Instruct-Q4_K_M.gguf", best.TextEncoder);
        Assert.EndsWith("mmproj-Qwen3VL-8B-Instruct-F16.gguf", best.Vision);
    }

    [Fact]
    public void Klein_can_read_prompts_with_the_uncensored_text_encoder()
    {
        using var dir = new TempDir();
        PictureKit kit = Kit(dir, best: false);
        Assert.EndsWith("Qwen3VL-4B-Instruct-Q4_K_M.gguf", kit.Resolve(PictureModels.Fast).TextEncoder);

        kit.KleinEncoder = KleinEncoders.UncensoredQ8;
        var missing = Assert.Throws<PersonaConfigException>(() => kit.Resolve(PictureModels.Fast));
        Assert.Contains("uncensored 8-bit", missing.Message);

        foreach (string f in new[] { "Qwen3-VL-4B-Instruct-Uncensored-Q8_0.gguf", "Qwen3-VL-4B-Instruct-Uncensored-BF16.gguf" })
        {
            File.WriteAllText(Path.Combine(kit.ModelsFolder, f), "");
        }
        Assert.EndsWith("Qwen3-VL-4B-Instruct-Uncensored-Q8_0.gguf", kit.Resolve(PictureModels.Fast).TextEncoder);
        kit.KleinEncoder = KleinEncoders.UncensoredBf16;
        Assert.EndsWith("Qwen3-VL-4B-Instruct-Uncensored-BF16.gguf", kit.Resolve(PictureModels.Fast).TextEncoder);

        // The standard choice never picks an uncensored file, even when its own is missing.
        File.Delete(Path.Combine(kit.ModelsFolder, "Qwen3VL-4B-Instruct-Q4_K_M.gguf"));
        kit.KleinEncoder = KleinEncoders.Standard;
        Assert.Throws<PersonaConfigException>(() => kit.Resolve(PictureModels.Fast));
        kit.KleinEncoder = "nope";
        Assert.Throws<PersonaConfigException>(() => kit.Resolve(PictureModels.Fast));
    }

    [Fact]
    public void Missing_files_are_named_not_guessed()
    {
        using var dir = new TempDir();
        PictureKit kit = Kit(dir, best: false);

        var ex = Assert.Throws<PersonaConfigException>(() => kit.Resolve(PictureModels.Best));
        Assert.Contains("Qwen-Image-2.1 model", ex.Message);
        Assert.Contains("vision file", ex.Message);
        Assert.True(kit.Check(PictureModels.Fast).Ready);
    }

    [Fact]
    public void The_fast_model_uses_16_steps_and_no_guidance()
    {
        using var dir = new TempDir();
        PictureModelFiles files = Kit(dir).Resolve(PictureModels.Fast);
        List<string> args = PictureCommand.Arguments(files, new PictureJob("a cat", 1024, 1024, new[] { "a.png" }, 42, "out.png"));

        Assert.Equal("16", args[args.IndexOf("--steps") + 1]);
        Assert.Equal("1.0", args[args.IndexOf("--cfg-scale") + 1]);
        Assert.Contains("--offload-to-cpu", args);
        Assert.Equal("a.png", args[args.IndexOf("-r") + 1]);
        Assert.DoesNotContain("--llm_vision", args);
    }

    [Fact]
    public void The_best_model_needs_its_vision_file_for_references_and_takes_at_most_four()
    {
        using var dir = new TempDir();
        PictureModelFiles files = Kit(dir).Resolve(PictureModels.Best);
        List<string> args = PictureCommand.Arguments(files, new PictureJob("a cat", 1024, 1024, new[] { "1.png", "2.png", "3.png", "4.png", "5.png" }, 7, "out.png"));

        Assert.Equal(4, args.Count(a => a == "-r"));
        Assert.Contains("--llm_vision", args);
        Assert.Equal("6.0", args[args.IndexOf("--cfg-scale") + 1]);
    }

    [Fact]
    public void The_anime_model_is_one_checkpoint_with_tags_a_negative_prompt_and_no_references()
    {
        using var dir = new TempDir();
        PictureKit kit = Kit(dir);
        var missing = Assert.Throws<PersonaConfigException>(() => kit.Resolve(PictureModels.Anime));
        Assert.Contains("WAI-Illustrious", missing.Message);
        Assert.Contains("sdxl_vae-fp16-fix", missing.Message);

        File.WriteAllText(Path.Combine(kit.ModelsFolder, "waiIllustriousSDXL_v170.safetensors"), "");
        File.WriteAllText(Path.Combine(kit.ModelsFolder, "sdxl_vae-fp16-fix.safetensors"), "");
        PictureModelFiles files = kit.Resolve(PictureModels.Anime);
        List<string> args = PictureCommand.Arguments(files, new PictureJob("1girl, solo, adult", 832, 1216, new[] { "a.png" }, 3, "out.png"));

        Assert.EndsWith("waiIllustriousSDXL_v170.safetensors", args[args.IndexOf("-m") + 1]);
        Assert.EndsWith("sdxl_vae-fp16-fix.safetensors", args[args.IndexOf("--vae") + 1]);
        Assert.DoesNotContain("--diffusion-model", args);
        Assert.DoesNotContain("--llm", args);
        Assert.DoesNotContain("-r", args);
        Assert.StartsWith("masterpiece, best quality", args[args.IndexOf("-p") + 1]);
        Assert.EndsWith("1girl, solo, adult", args[args.IndexOf("-p") + 1]);
        Assert.Contains("censored", args[args.IndexOf("-n") + 1]);
        Assert.Contains("loli", args[args.IndexOf("-n") + 1]);
        Assert.Equal("euler_a", args[args.IndexOf("--sampling-method") + 1]);
        Assert.Equal("2", args[args.IndexOf("--clip-skip") + 1]);
        Assert.True(PictureModels.UsesTags(PictureModels.Anime));
        Assert.False(PictureModels.TakesReferences(PictureModels.Anime));
        Assert.Equal(2, PictureModels.IndexOf(PictureModels.Anime));
    }

    [Fact]
    public void The_avoid_list_is_editable_but_always_keeps_the_adults_only_words()
    {
        Assert.Equal("blurry, " + PictureCommand.AnimeAlwaysAvoid, PictureCommand.AnimeNegative("  blurry,\n "));
        Assert.Equal(PictureCommand.AnimeAlwaysAvoid, PictureCommand.AnimeNegative(""));
        Assert.Throws<PersonaConfigException>(() => PictureCommand.AnimeNegative(new string('a', PictureCommand.MaxAvoidChars + 1)));

        using var dir = new TempDir();
        PictureKit kit = Kit(dir);
        File.WriteAllText(Path.Combine(kit.ModelsFolder, "waiIllustriousSDXL_v170.safetensors"), "");
        File.WriteAllText(Path.Combine(kit.ModelsFolder, "sdxl_vae-fp16-fix.safetensors"), "");
        List<string> args = PictureCommand.Arguments(kit.Resolve(PictureModels.Anime), new PictureJob("1girl", 832, 1216, Array.Empty<string>(), 3, "out.png"), "watermark");
        Assert.Equal("watermark, " + PictureCommand.AnimeAlwaysAvoid, args[args.IndexOf("-n") + 1]);
    }

    [Fact]
    public void The_anime_model_draws_small_pictures_bigger_and_drops_the_reference_lead()
    {
        Assert.Equal((896, 1152), PictureModels.DrawSize(PictureModels.Anime, (896, 1152)));
        (int w, int h) = PictureModels.DrawSize(PictureModels.Anime, (512, 640));
        Assert.Equal((896, 1088), (w, h));
        Assert.Equal((512, 640), PictureModels.DrawSize(PictureModels.Fast, (512, 640)));

        Assert.Equal("A cat.", PicturePrompt.WithoutReferences(PicturePrompt.WithReferences("A cat.", 1)));
        Assert.Equal("A cat.", PicturePrompt.WithoutReferences(PicturePrompt.WithReferences("A cat.", 3)));
        Assert.Equal("A cat.", PicturePrompt.WithoutReferences("A cat."));
    }

    [Fact]
    public void Odd_sizes_are_refused()
    {
        using var dir = new TempDir();
        PictureModelFiles files = Kit(dir).Resolve(PictureModels.Fast);

        Assert.Throws<PersonaConfigException>(() => PictureCommand.Arguments(files, new PictureJob("x", 1000, 1024, Array.Empty<string>(), 1, "o.png")));
    }

    [Fact]
    public void Reads_a_picture_request_and_picks_a_shape()
    {
        PictureRequest r = PictureRequest.Parse("{\"description\":\"me on the sofa with coffee\",\"includes_you\":true}");

        Assert.True(r.IncludesPersona);
        Assert.Equal("half body", r.Framing);
        Assert.True(r.Size().Height > r.Size().Width);
        Assert.Equal("scene", PictureRequest.Parse("{\"description\":\"the lab at night\"}").Framing);
        Assert.Throws<PersonaConfigException>(() => PictureRequest.Parse("{\"includes_you\":true}"));
    }

    [Fact]
    public void The_writer_gets_her_appearance_only_when_she_is_in_the_picture()
    {
        var withHer = new PictureRequest("me waving", true, "portrait");
        var without = new PictureRequest("a sunset", false, "landscape");

        Assert.Contains("platinum", PicturePrompt.WriterUser(withHer, "", "Vicki", "Vicki, hair: platinum ponytail", false));
        Assert.DoesNotContain("platinum", PicturePrompt.WriterUser(without, "", "Vicki", "Vicki, hair: platinum ponytail", false));
    }

    [Fact]
    public void The_writer_is_told_where_they_are()
    {
        string user = PicturePrompt.WriterUser(new PictureRequest("me waving", true, "portrait"), "", "Vicki", "Vicki", false, "a rooftop bar at night");

        Assert.Contains("a rooftop bar at night", user);
        Assert.DoesNotContain("Where they are", PicturePrompt.WriterUser(new PictureRequest("me waving", true, "portrait"), "", "Vicki", "Vicki", false));
    }

    [Fact]
    public void The_written_prompt_is_tidied()
    {
        Assert.Equal("A woman in a lab, warm light.", PicturePrompt.Clean("<think>hmm</think>\n**Prompt:** \"A woman in a lab,\nwarm light.\""));
        Assert.Throws<PersonaConfigException>(() => PicturePrompt.Clean("<think>only thinking</think>"));
        Assert.True(PicturePrompt.Clean(new string('a', 5000)).Length <= PicturePrompt.MaxPromptChars);
    }

    [Fact]
    public void With_references_the_clothes_come_from_the_prompt_not_the_reference()
    {
        string p = PicturePrompt.WithReferences("She wears a red sweater.", 2);

        Assert.Contains("not from the references", p);
        Assert.EndsWith("She wears a red sweater.", p);
        Assert.Equal("x", PicturePrompt.WithReferences("x", 0));
    }

    [Fact]
    public void The_context_leaves_out_your_thoughts_and_sound_cues()
    {
        string c = PicturePrompt.Conversation(new[] { ("Hi <thought>secret</thought>", "Hello! <sound>Giggle</sound>") }, "Vicki");

        Assert.DoesNotContain("secret", c);
        Assert.DoesNotContain("Giggle", c);
        Assert.Contains("Vicki: Hello!", c);
    }

    [Fact]
    public void Pictures_get_dated_names_and_references_are_listed_in_order()
    {
        using var dir = new TempDir();
        string path = PictureFiles.NewOutput(dir.File("pictures"), "Vicki on the sofa!", TestPersona.T0);
        Assert.EndsWith(Path.Combine("2026-11", "20261126-200000-vicki-on-the-sofa.png"), path);

        string refs = PictureFiles.ReferenceFolder(dir.File("vicki"));
        Directory.CreateDirectory(refs);
        File.WriteAllText(Path.Combine(refs, "b.png"), "");
        File.WriteAllText(Path.Combine(refs, "a.jpg"), "");
        File.WriteAllText(Path.Combine(refs, "notes.txt"), "");
        Assert.Equal(new[] { "a.jpg", "b.png" }, PictureFiles.References(dir.File("vicki")).Select(Path.GetFileName));
    }

    [Fact]
    public void A_brush_edit_starts_from_the_picture_and_redraws_only_the_mask_on_every_model()
    {
        using var dir = new TempDir();
        PictureKit kit = Kit(dir);
        File.WriteAllText(Path.Combine(kit.ModelsFolder, "waiIllustriousSDXL_v170.safetensors"), "");
        File.WriteAllText(Path.Combine(kit.ModelsFolder, "sdxl_vae-fp16-fix.safetensors"), "");
        foreach (string model in new[] { PictureModels.Fast, PictureModels.Best, PictureModels.Anime })
        {
            List<string> args = PictureCommand.Arguments(kit.Resolve(model), new PictureJob("a cup", 1024, 1024, Array.Empty<string>(), 1, "o.png", "in.png", "mask.png", 0.6));
            Assert.Equal("in.png", args[args.IndexOf("-i") + 1]);
            Assert.Equal("mask.png", args[args.IndexOf("--mask") + 1]);
            Assert.Equal("0.60", args[args.IndexOf("--strength") + 1]);
        }
        List<string> plain = PictureCommand.Arguments(kit.Resolve(PictureModels.Fast), new PictureJob("a cup", 1024, 1024, Array.Empty<string>(), 1, "o.png"));
        Assert.DoesNotContain("-i", plain);
        Assert.DoesNotContain("--mask", plain);
        Assert.DoesNotContain("--strength", plain);
        Assert.Throws<PersonaConfigException>(() => PictureCommand.Arguments(kit.Resolve(PictureModels.Fast), new PictureJob("x", 1024, 1024, Array.Empty<string>(), 1, "o.png", "in.png", "m.png", 1.5)));
        Assert.Throws<PersonaConfigException>(() => PictureCommand.Arguments(kit.Resolve(PictureModels.Fast), new PictureJob("x", 1024, 1024, Array.Empty<string>(), 1, "o.png", null, "m.png")));
    }

    [Fact]
    public void Brush_edits_draw_at_about_a_megapixel_in_the_pictures_shape()
    {
        Assert.Equal((896, 1152), Inpaint.DrawSize(896, 1152));
        (int w, int h) = Inpaint.DrawSize(512, 640);
        Assert.Equal((896, 1152), (w, h));
        (w, h) = Inpaint.DrawSize(4000, 3000);
        Assert.Equal((1152, 896), (w, h));
        Assert.True(w % 64 == 0 && h % 64 == 0);
    }

    [Fact]
    public void The_soft_edge_keeps_the_painted_area_whole_and_leaves_far_pixels_alone()
    {
        const int W = 40, H = 20;
        byte[] mask = new byte[W * H];
        for (int y = 5; y < 15; y++)
        {
            for (int x = 15; x < 25; x++)
            {
                mask[y * W + x] = 255;
            }
        }
        byte[] soft = Inpaint.Soften(mask, W, H, 4);
        Assert.Equal(255, soft[10 * W + 20]);
        Assert.Equal(255, soft[5 * W + 15]);
        Assert.InRange(soft[10 * W + 13], (byte)1, (byte)254);
        Assert.Equal(0, soft[10 * W + 2]);
        Assert.Equal(0, soft[10 * W + 38]);
        Assert.InRange(Inpaint.PaintedShare(mask), 0.124, 0.126);

        byte[] original = Enumerable.Repeat((byte)10, W * H * 4).ToArray();
        byte[] redrawn = Enumerable.Repeat((byte)200, W * H * 4).ToArray();
        byte[] mixed = Inpaint.Composite(original, redrawn, soft);
        Assert.Equal(200, mixed[(10 * W + 20) * 4]);
        Assert.Equal(10, mixed[(10 * W + 2) * 4]);
        Assert.Equal(10, mixed[(10 * W + 20) * 4 + 3]);
    }

    [Fact]
    public void Brush_edit_prompts_say_what_changes()
    {
        Assert.StartsWith("Edit the reference picture: holding a coffee cup. Change only that", Inpaint.EditInstruction(" holding a coffee cup. "));
        Assert.Equal("1girl, solo, holding cup", Inpaint.Describe("holding cup", "1girl, solo,"));
        Assert.Equal("holding cup", Inpaint.Describe("holding cup", ""));
        Assert.Throws<PersonaConfigException>(() => Inpaint.EditInstruction(" "));
    }

    [Theory]
    [InlineData("  5/16 - 0.65s/it", 5, 16)]
    [InlineData("|=====>      | 12/20 - 1.53s/it", 12, 20)]
    [InlineData("|===============>                                  |  5/16 -   1.14s/it - ETA 00:18\u001b[K", 5, 16)]
    public void Reads_progress_from_the_engine(string line, int step, int of)
    {
        Assert.Equal((step, of), PictureCommand.Progress(line));
    }

    [Fact]
    public void Three_people_get_a_wide_frame_labelled_references_and_a_head_count()
    {
        Assert.Equal("scene", PicturePrompt.FramingFor("portrait", 3));
        Assert.Equal("portrait", PicturePrompt.FramingFor("portrait", 2));
        Assert.Equal("landscape", PicturePrompt.FramingFor("landscape", 3));
        string lead = PicturePrompt.WithReferencesFor("Three friends at a cafe.", new List<(string, int)> { ("Kayla", 2), ("Tanya", 1), ("Ru", 1) });
        Assert.Contains("pictures 1 to 2 show Kayla, picture 3 shows Tanya, picture 4 shows Ru", lead);
        Assert.EndsWith("Three friends at a cafe.", lead);
        Assert.Equal("Three friends at a cafe.", PicturePrompt.WithoutReferences(lead));
        Assert.StartsWith("The same person", PicturePrompt.WithReferencesFor("Solo.", new List<(string, int)> { ("Kayla", 2), ("Tanya", 0) }));
        string rule = PicturePrompt.PeopleRule(true, Genders.Female, new List<(string, string, string)> { ("Tanya", Genders.Female, "blonde"), ("Ru", "", "tall") }, false);
        Assert.Contains("3 people: 2 women and 1 more person", rule);
    }

    [Fact]
    public void Per_model_tuning_overrides_sd_cli_arguments_and_validates_bounds()
    {
        using var dir = new TempDir();
        PictureKit kit = Kit(dir);
        File.WriteAllText(Path.Combine(kit.ModelsFolder, "waiIllustriousSDXL_v170.safetensors"), "");
        File.WriteAllText(Path.Combine(kit.ModelsFolder, "sdxl_vae-fp16-fix.safetensors"), "");

        var animeTuning = new PictureModelTuning
        {
            SamplingMethod = "dpm++2m",
            Steps = 34,
            CfgScale = 6.5,
            ClipSkip = 1,
            OffloadToCpu = false,
            QualityPrefix = "",
            ExtraArgs = "--scheduler karras --vae-tiling"
        };
        List<string> animeArgs = PictureCommand.Arguments(
            kit.Resolve(PictureModels.Anime),
            new PictureJob("1girl, solo, adult", 1024, 1024, Array.Empty<string>(), 42, "out.png"),
            PictureCommand.AnimeAvoidDefault,
            animeTuning);

        Assert.Equal("dpm++2m", animeArgs[animeArgs.IndexOf("--sampling-method") + 1]);
        Assert.Equal("34", animeArgs[animeArgs.IndexOf("--steps") + 1]);
        Assert.Equal("6.5", animeArgs[animeArgs.IndexOf("--cfg-scale") + 1]);
        Assert.Equal("1", animeArgs[animeArgs.IndexOf("--clip-skip") + 1]);
        Assert.DoesNotContain("--offload-to-cpu", animeArgs);
        Assert.Equal("1girl, solo, adult", animeArgs[animeArgs.IndexOf("-p") + 1]);
        Assert.Contains("--scheduler", animeArgs);
        Assert.Contains("karras", animeArgs);
        Assert.Contains("--vae-tiling", animeArgs);
        // Mandatory adult-only suffix is still enforced even with custom tuning.
        Assert.Contains(PictureCommand.AnimeAlwaysAvoid, animeArgs[animeArgs.IndexOf("-n") + 1]);

        var fastTuning = new PictureModelTuning { Steps = 24, CfgScale = 2.0, SamplingMethod = "heun" };
        List<string> fastArgs = PictureCommand.Arguments(
            kit.Resolve(PictureModels.Fast),
            new PictureJob("a portrait", 896, 1152, Array.Empty<string>(), 7, "fast.png"),
            PictureCommand.AnimeAvoidDefault,
            fastTuning);
        Assert.Equal("heun", fastArgs[fastArgs.IndexOf("--sampling-method") + 1]);
        Assert.Equal("24", fastArgs[fastArgs.IndexOf("--steps") + 1]);
        Assert.Equal("2.0", fastArgs[fastArgs.IndexOf("--cfg-scale") + 1]);

        Assert.Throws<PersonaConfigException>(() => new PictureModelTuning { SamplingMethod = "bogus" }.Validate("Fast"));
        Assert.Throws<PersonaConfigException>(() => new PictureModelTuning { Steps = 999 }.Validate("Fast"));
        Assert.Throws<PersonaConfigException>(() => new PictureModelTuning { CfgScale = -1 }.Validate("Fast"));
        Assert.Throws<PersonaConfigException>(() => new PictureModelTuning { ExtraArgs = "--flag \"unclosed" }.Validate("Fast"));
    }

    [Fact]
    public void Inspector_reports_effective_settings_overrides_command_and_restrictions()
    {
        using var dir = new TempDir();
        PictureKit kit = Kit(dir);
        File.WriteAllText(Path.Combine(kit.ModelsFolder, "waiIllustriousSDXL_v170.safetensors"), "");
        File.WriteAllText(Path.Combine(kit.ModelsFolder, "sdxl_vae-fp16-fix.safetensors"), "");

        var tuning = new PictureModelTuning { Steps = 32, CfgScale = 7.0 };
        string report = PictureInspector.FormatPictureReport(
            kit,
            PictureModels.Anime,
            tuning,
            useReferences: true,
            perPersonColours: false,
            reviewPrompt: true,
            TimeSpan.FromMinutes(6));

        Assert.Contains("WAI-Illustrious", report);
        Assert.Contains("Steps          : 32  [override]", report);
        Assert.Contains("CFG scale      : 7.0  [override]", report);
        Assert.Contains("Sampling method: euler_a  [default]", report);
        Assert.Contains("sd-cli.exe", report);
        Assert.Contains(PictureCommand.AnimeAlwaysAvoid, report);
        Assert.Contains("ACTIVE RESTRICTIONS & GUARDRAILS", report);
    }

    [Fact]
    public void FormatPictureJson_Returns_Expected_Json_Structure()
    {
        // Arrange
        var kit = new PictureKit(new TempDir().File("test"));
        string model = PictureModels.Fast;
        var tuning = new PictureModelTuning();
        bool useReferences = false;
        bool perPersonColours = false;
        bool reviewPrompt = false;
        TimeSpan timeout = TimeSpan.FromMinutes(5);

        // Act
        string json = PictureInspector.FormatPictureJson(kit, model, tuning, useReferences, perPersonColours, reviewPrompt, timeout);

        // Assert
        Assert.NotNull(json);
        Assert.Contains("\"settings\"", json);
        Assert.Contains("\"resolvedFiles\"", json);
        Assert.Contains("\"restrictions\"", json);
        
        // Parse the JSON to verify structure
        var jsonDoc = JsonDocument.Parse(json);
        Assert.True(jsonDoc.RootElement.TryGetProperty("settings", out _));
        Assert.True(jsonDoc.RootElement.TryGetProperty("resolvedFiles", out _));
        Assert.True(jsonDoc.RootElement.TryGetProperty("restrictions", out _));
    }
}
