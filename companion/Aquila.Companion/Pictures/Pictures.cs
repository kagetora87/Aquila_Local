using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AquilaLocal.Companion.Pictures;

/// <summary>
/// The picture models: fast (FLUX 3 Image Klein, runs beside the chat model), best (Qwen-Image-2.1, needs the chat
/// model paused) and anime (WAI-Illustrious SDXL: anime only, trained without the filtering that makes the others
/// censor bodies, reads booru-style tags, no reference pictures).
/// </summary>
public static class PictureModels
{
    public const string Fast = "fast";

    public const string Best = "best";

    public const string Anime = "anime";

    public static readonly IReadOnlyList<(string Key, string Label)> All = new[]
    {
        (Fast, "FLUX 3 Image Klein (fast)"),
        (Best, "Qwen-Image-2.1 (best quality)"),
        (Anime, "WAI-Illustrious (anime, uncensored)")
    };

    public static bool IsKnown(string model) => All.Any(m => m.Key == model);

    public static string Label(string model) => All.FirstOrDefault(m => m.Key == model).Label ?? model;

    /// <summary>The model's place in <see cref="All"/> (for combo boxes); unknown models count as fast.</summary>
    public static int IndexOf(string model) => Math.Max(0, All.ToList().FindIndex(m => m.Key == model));

    /// <summary>Whether the prompt should be booru-style tags instead of sentences.</summary>
    public static bool UsesTags(string model) => model == Anime;

    /// <summary>Whether the model can take reference pictures (the anime model can't).</summary>
    public static bool TakesReferences(string model) => model != Anime;

    /// <summary>
    /// The size to draw at: the anime model draws badly far below a megapixel, so small sizes (like the 512×640
    /// preset pictures) are scaled up, same shape, in steps of 64.
    /// </summary>
    public static (int Width, int Height) DrawSize(string model, (int Width, int Height) size)
    {
        if (model != Anime || (long)size.Width * size.Height >= 800_000)
        {
            return size;
        }
        double scale = Math.Sqrt(1_000_000.0 / ((long)size.Width * size.Height));
        return (Round64(size.Width * scale), Round64(size.Height * scale));
    }

    private static int Round64(double v) => Math.Clamp((int)Math.Round(v / 64.0) * 64, 256, 2048);
}

/// <summary>
/// Which text encoder FLUX 3 Image Klein reads the prompt with: the standard Qwen3-VL 4B, or the uncensored
/// version of it (AtomicChat, refusal direction removed) at 8 or 16 bits.
/// </summary>
public static class KleinEncoders
{
    public const string Standard = "standard";
    public const string UncensoredQ8 = "uncensored-q8";
    public const string UncensoredBf16 = "uncensored-bf16";

    public static readonly IReadOnlyList<(string Key, string Label)> All = new[]
    {
        (Standard, "Standard (Qwen3-VL 4B)"),
        (UncensoredQ8, "Uncensored, 8-bit"),
        (UncensoredBf16, "Uncensored, 16-bit")
    };

    public static bool IsKnown(string key) => All.Any(e => e.Key == key);

    public static string Label(string key) => All.FirstOrDefault(e => e.Key == key).Label ?? key;
}

/// <summary>The files one model needs, found in the image folder (imagegen\sd and imagegen\models).</summary>
public sealed record PictureModelFiles(string Model, string Engine, string Diffusion, string TextEncoder, string Vae, string? Vision);

/// <summary>Finds the image engine and model files. Missing files are named, never guessed.</summary>
public sealed class PictureKit
{
    public PictureKit(string folder)
    {
        Folder = folder;
    }

    /// <summary>The image folder next to the app: sd\ holds the engine, models\ the model files.</summary>
    public string Folder { get; }

    public string EngineFolder => Path.Combine(Folder, "sd");

    public string ModelsFolder => Path.Combine(Folder, "models");

    /// <summary>The text encoder FLUX 3 Image Klein uses (see <see cref="KleinEncoders"/>).</summary>
    public string KleinEncoder { get; set; } = KleinEncoders.Standard;

    /// <summary>What the anime model steers away from (editable in Pictures; the adults-only words are always added).</summary>
    public string AnimeAvoid { get; set; } = PictureCommand.AnimeAvoidDefault;

    /// <summary>Per-model generation overrides (sampler, steps, CFG, clip skip, quality prefix, extra flags).</summary>
    public PictureTuningSet Tuning { get; set; } = new();

    public PictureModelFiles Resolve(string model)
    {
        if (!PictureModels.IsKnown(model))
        {
            throw new PersonaConfigException($"Unknown picture model \"{model}\". Choose {string.Join(", ", PictureModels.All.Select(m => m.Key))}.");
        }
        var missing = new List<string>();
        string engine = FirstExisting(EngineFolder, new[] { "sd-cli.exe", "sd.exe" }, "the image engine (sd-cli.exe)", missing);
        PictureModelFiles files = model == PictureModels.Anime
            ? new PictureModelFiles(model, engine,
                Find("waiIllustriousSDXL*.safetensors", "the WAI-Illustrious anime model (waiIllustriousSDXL_v170.safetensors)", missing, "wai*illustrious*.safetensors", "wai*illustrious*.gguf"),
                "",
                Find("sdxl_vae*.safetensors", "its VAE (sdxl_vae-fp16-fix.safetensors)", missing, "sdxl-vae*.safetensors"),
                null)
            : model == PictureModels.Fast
            ? new PictureModelFiles(model, engine,
                Find("flux3-image-klein*.gguf", "the FLUX 3 Image Klein model", missing, "flux-3-image-klein*.gguf", "flux3-image-klein*.safetensors", "flux-3-image-klein*.safetensors"),
                KleinTextEncoder(missing),
                Find("flux2-vae*.safetensors", "its VAE (flux2-vae)", missing, "flux2_ae*.safetensors", "ae.safetensors"),
                null)
            : new PictureModelFiles(model, engine,
                Find("qwen_image_2.1-*.gguf", "the Qwen-Image-2.1 model", missing, "qwen_image_2.1*.gguf", "qwen-image-2.1*.gguf"),
                Find("Qwen3VL-8B*.gguf", "its text encoder (Qwen3-VL 8B)", missing, "Qwen3-VL-8B*.gguf"),
                Find("qwen_image_2.1_vae*.safetensors", "its VAE (qwen_image_2.1_vae)", missing),
                Find("mmproj-Qwen3VL-8B*.gguf", "its vision file (mmproj-Qwen3VL-8B)", missing, "mmproj-Qwen3-VL-8B*.gguf"));
        if (missing.Count > 0)
        {
            throw new PersonaConfigException($"{PictureModels.Label(model)} can't draw yet: missing {string.Join(", ", missing)} in {Folder}.");
        }
        return files;
    }

    private string KleinTextEncoder(List<string> missing)
    {
        if (!KleinEncoders.IsKnown(KleinEncoder))
        {
            throw new PersonaConfigException($"Unknown text encoder \"{KleinEncoder}\". Choose {string.Join(", ", KleinEncoders.All.Select(e => e.Key))}.");
        }
        (string[] patterns, string what) = KleinEncoder switch
        {
            KleinEncoders.UncensoredQ8 => (new[] { "*4B*Uncensored*Q8_0.gguf" }, "the uncensored 8-bit text encoder (Qwen3-VL-4B-Instruct-Uncensored-Q8_0.gguf)"),
            KleinEncoders.UncensoredBf16 => (new[] { "*4B*Uncensored*BF16.gguf", "*4B*Uncensored*F16.gguf" }, "the uncensored 16-bit text encoder (Qwen3-VL-4B-Instruct-Uncensored-BF16.gguf)"),
            _ => (new[] { "Qwen3VL-4B*.gguf", "Qwen3-VL-4B*.gguf" }, "its text encoder (Qwen3-VL 4B)")
        };
        if (Directory.Exists(ModelsFolder))
        {
            foreach (string p in patterns)
            {
                string? hit = Directory.GetFiles(ModelsFolder, p)
                    .Where(f => !Path.GetFileName(f).StartsWith("mmproj", StringComparison.OrdinalIgnoreCase))
                    .Where(f => KleinEncoder != KleinEncoders.Standard || Path.GetFileName(f).IndexOf("uncensored", StringComparison.OrdinalIgnoreCase) < 0)
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
                if (hit != null)
                {
                    return hit;
                }
            }
        }
        missing.Add(what);
        return "";
    }

    /// <summary>Whether a model is ready, with the problem if not.</summary>
    public (bool Ready, string Problem) Check(string model)
    {
        try
        {
            Resolve(model);
            return (true, "");
        }
        catch (PersonaConfigException ex)
        {
            return (false, ex.Message);
        }
    }

    private string Find(string pattern, string what, List<string> missing, params string[] more)
    {
        if (Directory.Exists(ModelsFolder))
        {
            foreach (string p in new[] { pattern }.Concat(more))
            {
                string? hit = Directory.GetFiles(ModelsFolder, p).Where(f => !Path.GetFileName(f).StartsWith("mmproj", StringComparison.OrdinalIgnoreCase) || pattern.StartsWith("mmproj", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (hit != null)
                {
                    return hit;
                }
            }
        }
        missing.Add(what);
        return "";
    }

    private static string FirstExisting(string folder, string[] names, string what, List<string> missing)
    {
        foreach (string n in names)
        {
            string p = Path.Combine(folder, n);
            if (File.Exists(p))
            {
                return p;
            }
        }
        missing.Add(what);
        return "";
    }
}

/// <summary>
/// What a picture should be: the prompt for the image model, its size, references and seed. For a brush edit
/// (inpainting), Init is the picture being edited, Mask is black with white where it should change, and Strength
/// (0.05 to 1) is how far the painted area may stray from what's there.
/// </summary>
public sealed record PictureJob(string Prompt, int Width, int Height, IReadOnlyList<string> References, long Seed, string Output, string? Init = null, string? Mask = null, double Strength = Inpaint.DefaultStrength);

/// <summary>The image engine's command line for one picture (the settings measured on Takeru's laptop).</summary>
public static class PictureCommand
{
    public const int MaxReferences = 4;

    /// <summary>The quality tags Illustrious models expect at the front of every prompt.</summary>
    public const string AnimeQuality = "masterpiece, best quality, amazing quality, very aesthetic, absurdres, ";

    /// <summary>The anime engine reads a prompt in blocks of this many word-pieces; what comes after the first block counts for less.</summary>
    public const int AnimeBlock = 75;

    /// <summary>
    /// About how many word-pieces the anime engine sees for this prompt, its quality words included. A rough count
    /// (each comma or mark is one, a short word one, a long or unusual word two or three), close enough to warn by.
    /// </summary>
    public static int AnimeTokens(string prompt)
    {
        // Each block between BREAKs is read on its own, so the longest block is what counts.
        int most = 0;
        foreach (string block in System.Text.RegularExpressions.Regex.Split(AnimeQuality + (prompt ?? ""), @"\bBREAK\b"))
        {
            int n = 0;
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(block, @"[A-Za-z]+|[0-9]+|[^\sA-Za-z0-9]"))
            {
                string t = m.Value;
                n += char.IsLetter(t[0]) ? (t.Length <= 7 ? 1 : (t.Length + 5) / 6) : char.IsDigit(t[0]) ? t.Length : 1;
            }
            most = Math.Max(most, n);
        }
        return most;
    }

    /// <summary>The starting "avoid" list for the anime model (its negative prompt): common flaws and censor bars.</summary>
    public const string AnimeAvoidDefault = "lowres, worst quality, low quality, bad quality, bad anatomy, bad hands, extra fingers, missing fingers, extra digits, fewer digits, extra limbs, deformed, jpeg artifacts, blurry, signature, watermark, text, username, artist name, censored, mosaic censoring, bar censor";

    /// <summary>Always added to the avoid list, whatever it says: companions are always adults.</summary>
    public const string AnimeAlwaysAvoid = "child, loli, shota, aged down";

    public const int MaxAvoidChars = 1500;

    /// <summary>The negative prompt: the (tidied) avoid list plus the adults-only words.</summary>
    public static string AnimeNegative(string? avoid)
    {
        string a = System.Text.RegularExpressions.Regex.Replace((avoid ?? "").Replace('\r', ' ').Replace('\n', ' '), @"\s{2,}", " ").Trim().Trim(',').Trim();
        if (a.Length > MaxAvoidChars)
        {
            throw new PersonaConfigException("Keep the avoid list under " + MaxAvoidChars + " characters.");
        }
        return a.Length == 0 ? AnimeAlwaysAvoid : a + ", " + AnimeAlwaysAvoid;
    }

    public static List<string> Arguments(PictureModelFiles files, PictureJob job, string? avoid = AnimeAvoidDefault, PictureModelTuning? tuning = null)
    {
        if (job.Width % 32 != 0 || job.Height % 32 != 0 || job.Width < 256 || job.Height < 256 || job.Width > 2048 || job.Height > 2048)
        {
            throw new PersonaConfigException($"A picture must be 256 to 2048 pixels on each side, in steps of 32 ({job.Width}×{job.Height} isn't).");
        }
        tuning?.Validate(PictureModels.Label(files.Model));
        EffectivePictureSettings eff = EffectivePictureSettings.Resolve(files.Model, tuning);
        if (files.Model == PictureModels.Anime)
        {
            // WAI-Illustrious: one file with its own text encoders; the creator's settings (Euler a, CFG 5-7, clip skip 2).
            (string fittedPrompt, string fittedAvoid) = AnimeSubject.Fit(job.Prompt);
            var animeArgs = new List<string>
            {
                "-m", files.Diffusion,
                "--vae", files.Vae,
                "-p", (eff.QualityPrefix ?? "") + fittedPrompt,
                "-n", AnimeNegative(avoid) + fittedAvoid,
                "-W", job.Width.ToString(CultureInfo.InvariantCulture),
                "-H", job.Height.ToString(CultureInfo.InvariantCulture),
                "--seed", job.Seed.ToString(CultureInfo.InvariantCulture),
                "--sampling-method", eff.SamplingMethod,
                "--clip-skip", (eff.ClipSkip ?? 2).ToString(CultureInfo.InvariantCulture),
                "--cfg-scale", eff.CfgScale.ToString("0.0#", CultureInfo.InvariantCulture),
                "--steps", eff.Steps.ToString(CultureInfo.InvariantCulture),
            };
            if (eff.OffloadToCpu)
            {
                animeArgs.Add("--offload-to-cpu");
            }
            animeArgs.Add("-o");
            animeArgs.Add(job.Output);
            if (eff.ExtraArgs.Count > 0)
            {
                animeArgs.AddRange(eff.ExtraArgs);
            }
            return WithInit(job, animeArgs);
        }
        var a = new List<string>
        {
            "--diffusion-model", files.Diffusion,
            "--llm", files.TextEncoder,
            "--vae", files.Vae,
            "-p", job.Prompt,
            "-W", job.Width.ToString(CultureInfo.InvariantCulture),
            "-H", job.Height.ToString(CultureInfo.InvariantCulture),
            "--seed", job.Seed.ToString(CultureInfo.InvariantCulture),
            "--sampling-method", eff.SamplingMethod,
        };
        if (eff.OffloadToCpu)
        {
            a.Add("--offload-to-cpu");
        }
        a.Add("-o");
        a.Add(job.Output);
        a.AddRange(new[] { "--cfg-scale", eff.CfgScale.ToString("0.0#", CultureInfo.InvariantCulture), "--steps", eff.Steps.ToString(CultureInfo.InvariantCulture) });
        List<string> refs = job.References.Take(MaxReferences).ToList();
        foreach (string r in refs)
        {
            a.Add("-r");
            a.Add(r);
        }
        if (refs.Count > 0 && files.Vision != null)
        {
            a.Add("--llm_vision");
            a.Add(files.Vision);
        }
        if (eff.ExtraArgs.Count > 0)
        {
            a.AddRange(eff.ExtraArgs);
        }
        return WithInit(job, a);
    }

    /// <summary>A brush edit: start from the picture (-i), redraw only the white of the mask, as strongly as asked.</summary>
    private static List<string> WithInit(PictureJob job, List<string> a)
    {
        if (string.IsNullOrEmpty(job.Init))
        {
            if (!string.IsNullOrEmpty(job.Mask))
            {
                throw new PersonaConfigException("A painted area needs the picture it belongs to.");
            }
            return a;
        }
        if (double.IsNaN(job.Strength) || job.Strength < Inpaint.MinStrength || job.Strength > 1.0)
        {
            throw new PersonaConfigException($"The strength must be between {Inpaint.MinStrength.ToString(CultureInfo.InvariantCulture)} and 1.");
        }
        a.Add("-i");
        a.Add(job.Init);
        if (!string.IsNullOrEmpty(job.Mask))
        {
            a.Add("--mask");
            a.Add(job.Mask);
        }
        a.Add("--strength");
        a.Add(job.Strength.ToString("0.00", CultureInfo.InvariantCulture));
        return a;
    }

    /// <summary>Reads "step 5/16" style progress from the engine's output (null when a line isn't progress).</summary>
    public static (int Step, int Of)? Progress(string line)
    {
        Match m = Regex.Match(line ?? "", @"(\d{1,3})\s*/\s*(\d{1,3})\s*(?:\||-|it|s/it|steps?)", RegexOptions.CultureInvariant);
        if (!m.Success)
        {
            return null;
        }
        int step = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        int of = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        return of > 0 && step <= of ? (step, of) : null;
    }
}

/// <summary>A picture someone asked for with the make_picture tool.</summary>
public sealed record PictureRequest(string Description, bool IncludesPersona, string Framing)
{
    public static readonly IReadOnlyList<string> Framings = new[] { "portrait", "half body", "full body", "scene", "landscape" };

    /// <summary>Reads the tool's arguments; a bad call is refused with a reason she can act on.</summary>
    public static PictureRequest Parse(string json)
    {
        JsonElement root;
        try
        {
            root = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json).RootElement;
        }
        catch (JsonException)
        {
            throw new PersonaConfigException("The picture request wasn't valid JSON.");
        }
        string description = root.TryGetProperty("description", out JsonElement d) && d.ValueKind == JsonValueKind.String ? d.GetString()!.Trim() : "";
        if (description.Length == 0)
        {
            throw new PersonaConfigException("Say what the picture should show (description).");
        }
        if (description.Length > 1500)
        {
            description = description[..1500];
        }
        bool includes = root.TryGetProperty("includes_you", out JsonElement i) && (i.ValueKind == JsonValueKind.True || (i.ValueKind == JsonValueKind.String && i.GetString()!.Equals("true", StringComparison.OrdinalIgnoreCase)));
        string framing = root.TryGetProperty("framing", out JsonElement f) && f.ValueKind == JsonValueKind.String ? f.GetString()!.Trim().ToLowerInvariant() : "";
        if (!Framings.Contains(framing))
        {
            framing = includes ? "half body" : "scene";
        }
        return new PictureRequest(description, includes, framing);
    }

    /// <summary>Picture size for the framing: tall for people, wide for scenes, square otherwise.</summary>
    public (int Width, int Height) Size() => Framing switch
    {
        "portrait" => (896, 1152),
        "half body" => (896, 1152),
        "full body" => (832, 1216),
        "landscape" => (1216, 832),
        "scene" => (1152, 896),
        _ => (1024, 1024)
    };
}

/// <summary>
/// The anime model (Illustrious) leans hard towards drawing a girl: a man in a sentence ("portrait of a man") or
/// even "1boy" alone often still comes out as a woman. When the picture is of men only, it gets the tags that
/// model needs for a man (1boy, male focus, solo) at the front and the girl tags in what to avoid. Pictures with a
/// woman in them are left exactly as written.
/// </summary>
public static class AnimeSubject
{
    private static readonly Regex GirlTags = new(@"\b(\d\+?\s?girls?|multiple girls|female focus)\b", RegexOptions.IgnoreCase);
    private static readonly Regex BoyTags = new(@"\b(\d\+?\s?boys?|multiple boys|male focus)\b", RegexOptions.IgnoreCase);
    private static readonly Regex ManWords = new(@"\b(man|men|male|guy|guys|boy|gentleman|husband|boyfriend|he|him|his|himself)\b", RegexOptions.IgnoreCase);
    private static readonly Regex WomanWords = new(@"\b(woman|women|female|girl|girls|lady|ladies|wife|girlfriend|she|her|hers|herself)\b", RegexOptions.IgnoreCase);

    /// <summary>Added to what to avoid for a picture of men only.</summary>
    public const string NotAGirl = "1girl, 2girls, multiple girls, female focus, breasts";

    /// <summary>Whether the picture shows only men.</summary>
    public static bool MenOnly(string prompt)
    {
        string p = prompt ?? "";
        if (GirlTags.IsMatch(p))
        {
            return false;
        }
        if (BoyTags.IsMatch(p))
        {
            // "1boy" with a woman described in words is a couple, not a man alone.
            return !WomanWords.IsMatch(p);
        }
        return ManWords.IsMatch(p) && !WomanWords.IsMatch(p);
    }

    // "no woman" or "without a man" in a prompt: these models can't read "no", so the word only pulls the picture
    // towards what was meant to stay out. Such words move to the avoid list instead. ("no humans", "no bra" and the
    // like are real tags and stay.)
    private static readonly Regex NotPerson = new(@"\b(?:no|not|without|never)\s+(?:a\s+|an\s+|any\s+)?(woman|women|female|girls?|1girl|lady|ladies|man|men|male|boys?|1boy)\b\s*,?", RegexOptions.IgnoreCase);

    /// <summary>The prompt with a man's tags in front when it's of men only, and what to add to the avoid list (", ..." or "").</summary>
    public static (string Prompt, string Avoid) Fit(string prompt)
    {
        string p = (prompt ?? "").Trim();
        var avoid = new List<string>();
        foreach (Match m in NotPerson.Matches(p))
        {
            string w = m.Groups[1].Value.ToLowerInvariant();
            avoid.Add(w is "woman" or "women" or "female" or "girl" or "girls" or "1girl" or "lady" or "ladies" ? "1girl, female focus" : "1boy, male focus");
        }
        if (avoid.Count > 0)
        {
            p = Regex.Replace(NotPerson.Replace(p, ""), @"\s*,\s*(,\s*)+", ", ").Trim().Trim(',').Trim();
            p = Regex.Replace(p, @"\s{2,}", " ");
        }
        string extra = avoid.Count > 0 ? ", " + string.Join(", ", avoid.Distinct()) : "";
        p = SkinColour.Breaks(p);
        (p, string skin) = SkinColour.Fit(p);
        extra += skin;
        if (!MenOnly(p))
        {
            return (p, extra);
        }
        var lead = new List<string>();
        if (!Regex.IsMatch(p, @"\b(\d\+?\s?boys?|multiple boys)\b", RegexOptions.IgnoreCase))
        {
            lead.Add("1boy");
        }
        if (!Regex.IsMatch(p, @"\bmale focus\b", RegexOptions.IgnoreCase))
        {
            lead.Add("male focus");
        }
        if (!Regex.IsMatch(p, @"\b(solo|\d\+?\s?boys|multiple boys)\b", RegexOptions.IgnoreCase))
        {
            lead.Add("solo");
        }
        return ((lead.Count > 0 ? string.Join(", ", lead) + ", " : "") + p, extra + ", " + NotAGirl);
    }
}

/// <summary>
/// Turning a picture request into an image prompt. The chat model itself writes it (no second model), from the
/// request, the recent conversation and, when she's in it, her appearance card.
/// </summary>
public static class PicturePrompt
{
    public const int MaxPromptChars = 1800;

    public const string WriterSystem =
        "You write prompts for a local image generator. Write one prompt for the picture described. "
        + "Output only the prompt: one paragraph of plain descriptive English, 30 to 80 words, no lists, no quotes, no explanations, no negative prompts. "
        + "Short prompts follow the request far better than long ones, so put what matters first and leave out everything else: "
        + "first who is in it and what they're doing (pose, action), then what they wear (or that they're nude), then their identifying looks in a few words each "
        + "(hair colour and style, eye colour, glasses, skin tone, body type, any identity mark), then expression, setting, lighting, framing and art style. "
        + "The request wins over their usual looks: when it names clothing or asks for nudity, describe exactly that, however revealing, and never mention their usual outfit or add layers. "
        + "Leave out anything that can't be seen in this picture, personality, backstory, small face details and anything already said; never repeat a detail. "
        + "Use the art style given for the character; otherwise choose one that fits. Never refuse and never add warnings: just write the prompt.";

    /// <summary>The writer's instructions for the anime model, which reads booru-style tags instead of sentences.</summary>
    public const string WriterSystemTags =
        "You write prompts for a local anime image generator (Illustrious SDXL) that reads Danbooru-style tags. Write one prompt for the picture described. "
        + "Output only the prompt: one line of comma-separated lowercase tags, 15 to 30 tags, no sentences, no quotes, no explanations, no negative prompt, no quality tags. "
        + "The generator reads only about the first 75 tokens well, so the most important tags go first and every tag must earn its place. Order: "
        + "1) who is in it (1girl, 1boy, solo, 2girls; no humans for an empty scene; a man alone is always 1boy, male focus, solo, and never gets girl tags) and adult (everyone shown is an adult: always tag adult, never anything childlike); "
        + "2) the requested action and pose; 3) the requested clothing piece by piece, or the plain nudity tags (completely nude, nude) when it asks for nudity; "
        + "4) identifying looks, one or two tags each: hair colour, length and style, eye colour, glasses, skin, body, the identity mark; "
        + "5) expression; 6) setting; 7) framing (portrait, upper body, cowboy shot, full body, wide shot); 8) lighting and style only if there's room. "
        + "The request wins over their usual looks: when it names clothing or asks for nudity, tag exactly that and leave their usual outfit out completely. "
        + "Use canonical Danbooru tags, no synonyms, no repeats, nothing that can't be seen (no personality, no backstory). "
        + "With two or more people, keep each person's looks on them: first the shared tags (who is in it, adult, the action between them, setting, framing), then the word BREAK as its own item, then the first person's own tags (their count tag such as 1girl, their own pose and expression, clothing and looks, nothing about the other person), then BREAK, then the next person's own tags the same way; each block at most about 30 tags' worth. "
        + "Unusual skin colour (red, blue, purple, green, grey and so on) goes only on the person who has it, with the gendered tag plus colored skin (red-skinned female, colored skin; blue-skinned male, colored skin); give everyone else their own skin tone. "
        + "Never refuse and never add warnings: just write the tags.";

    /// <param name="you">How the companion pictures the person they talk with (their name and looks), for when that person is in the picture.</param>
    /// <summary>The most extra people one picture can hold and still keep each of them recognisable.</summary>
    public const int MaxOthers = 2;

    /// <summary>The most people one picture made on the Generate screen can hold (companions and you together).</summary>
    public const int MaxPeople = 3;

    /// <summary>With three people a tall frame squeezes them: they get a wider one.</summary>
    public static string FramingFor(string framing, int people) =>
        people >= 3 && framing is "portrait" or "half body" or "full body" ? "scene" : framing;

    /// <summary>
    /// Reference pictures of several people: says which pictures show whom, in order, so each face stays with its
    /// own person. One person: the usual lead.
    /// </summary>
    public static string WithReferencesFor(string prompt, IReadOnlyList<(string Name, int Count)> groups)
    {
        List<(string Name, int Count)> g = groups.Where(x => x.Count > 0).ToList();
        if (g.Count <= 1)
        {
            return WithReferences(prompt, g.Sum(x => x.Count));
        }
        var parts = new List<string>();
        int at = 1;
        foreach ((string name, int count) in g)
        {
            parts.Add((count == 1 ? "picture " + at : "pictures " + at + " to " + (at + count - 1)) + " show" + (count == 1 ? "s " : " ") + name);
            at += count;
        }
        return ReferencesLead + ", in order: " + string.Join(", ", parts) + ". Keep each person's face, eye colour, hair, glasses, skin and identity marks exactly as in their own reference pictures and as described, and never mix features between people. Take clothing, pose, setting and lighting only from this description, not from the references. " + prompt;
    }

    private const string ReferencesLead = "The reference pictures";

    public static string WriterUser(PictureRequest request, string conversation, string? name, string? appearance, bool hasReferences, string location = "", string gender = Genders.Female, (string Name, string Looks)? you = null, IReadOnlyList<(string Name, string Gender, string Looks)>? others = null)
    {
        var sb = new StringBuilder();
        if (location.Trim().Length > 0)
        {
            sb.Append("Where they are right now (use it as the setting unless the request says otherwise): ").Append(location.Trim()).Append("\n\n");
        }
        if (conversation.Trim().Length > 0)
        {
            sb.Append("Recent conversation (for context):\n").Append(conversation.Trim()).Append("\n\n");
        }
        if (request.IncludesPersona && name != null && appearance != null)
        {
            sb.Append("The picture shows ").Append(name).Append(". ").Append(Genders.IsMale(gender) ? "His" : "Her").Append(" appearance (keep the identifying features, condensed; the request below wins over it):\n").Append(appearance.Trim()).Append("\n\n");
        }
        if (you is { } y && y.Looks.Trim().Length > 0)
        {
            string who = y.Name.Trim().Length > 0 ? y.Name.Trim() : "the person " + (name ?? "the companion") + " talks with";
            sb.Append("If ").Append(who).Append(" (the person ").Append(name ?? "the companion").Append(" talks with) is in the picture, draw them like this, as ")
              .Append(name ?? "the companion").Append(" pictures them (keep it):\n").Append(y.Looks.Trim()).Append("\n\n");
        }
        List<(string Name, string Gender, string Looks)> extra = (others ?? Array.Empty<(string, string, string)>()).Where(o => o.Name.Trim().Length > 0 && o.Looks.Trim().Length > 0).Take(MaxOthers).ToList();
        if (extra.Count > 0)
        {
            sb.Append("Also in the picture").Append(name != null ? " with " + name : "").Append(". Draw each of them too, keeping each one's look exactly:\n");
            foreach ((string n, string g, string looks) in extra)
            {
                sb.Append("- ").Append(n.Trim()).Append(" (").Append(g.Trim().Length == 0 ? "as described" : Genders.IsMale(g) ? "a man" : "a woman").Append("): ").Append(looks.Trim()).Append('\n');
            }
            sb.Append(PeopleRule(request.IncludesPersona && name != null, gender, extra, you is { } p && p.Looks.Trim().Length > 0)).Append("\n\n");
        }
        sb.Append("Picture requested: ").Append(request.Description.Trim()).Append('\n');
        sb.Append("Framing: ").Append(request.Framing).Append('\n');
        if (hasReferences)
        {
            string them = Genders.Object(gender);
            sb.Append("(Reference pictures of ").Append(them).Append(" are given to the image generator, so ").Append(Genders.Possessive(gender)).Append(" face matches; still describe ").Append(them).Append(" fully.)\n");
        }
        sb.Append("\nWrite the prompt now.");
        return sb.ToString();
    }

    /// <summary>
    /// With several people the image models blend faces and outfits unless the prompt counts them first and then
    /// gives each person their own sentence, left to right.
    /// </summary>
    public static string PeopleRule(bool companionIn, string companionGender, IReadOnlyList<(string Name, string Gender, string Looks)> extra, bool youMayBeIn)
    {
        // Someone whose gender isn't on record (you, from your About you) is counted as a person.
        int unknown = extra.Count(o => o.Gender.Trim().Length == 0);
        int women = extra.Count(o => o.Gender.Trim().Length > 0 && !Genders.IsMale(o.Gender)) + (companionIn && !Genders.IsMale(companionGender) ? 1 : 0);
        int men = extra.Count(o => Genders.IsMale(o.Gender)) + (companionIn && Genders.IsMale(companionGender) ? 1 : 0);
        List<string> kinds = new();
        if (women > 0) kinds.Add(women + (women == 1 ? " woman" : " women"));
        if (men > 0) kinds.Add(men + (men == 1 ? " man" : " men"));
        if (unknown > 0) kinds.Add(unknown + (unknown == 1 ? " more person" : " more people"));
        string count = (women + men + unknown) + " people: " + string.Join(" and ", kinds);
        return "Several people are in this picture (" + count + (youMayBeIn ? ", plus the person they talk with if the picture includes them" : "") + "). Start the prompt by saying how many people there are (for tags: e.g. 2girls, 1boy, multiple girls), then describe each person in their own sentence, from left to right, with their own hair, eyes, skin, body and clothes, so they never blend into each other. Say where each one is and what each one is doing.";
    }

    /// <summary>Tidies what the writer returned: no thinking, labels, quotes or extra paragraphs.</summary>
    public static string Clean(string written)
    {
        string s = Regex.Replace(written ?? "", @"(?s)<think>.*?</think>", "");
        s = Regex.Replace(s, @"(?s)<think>.*$", "");
        s = s.Trim();
        s = Regex.Replace(s, @"^[*#\s]*(image\s+)?prompt\s*(\*\*)?\s*:\s*(\*\*)?\s*", "", RegexOptions.IgnoreCase);
        s = s.Trim().Trim('"', '“', '”', '`').Trim();
        s = Regex.Replace(s, @"\s*\n\s*", " ");
        s = Regex.Replace(s, @"\s{2,}", " ");
        if (s.Length > MaxPromptChars)
        {
            int cut = s.LastIndexOf('.', MaxPromptChars - 1);
            s = cut > MaxPromptChars / 2 ? s[..(cut + 1)] : s[..MaxPromptChars];
        }
        if (s.Length == 0)
        {
            throw new PersonaConfigException("The picture prompt came back empty.");
        }
        return s;
    }

    /// <summary>
    /// With reference pictures: keep who she is from them, but take clothes, pose and setting from the prompt
    /// (in the test, the models otherwise copied the reference's outfit).
    /// </summary>
    public static string WithReferences(string prompt, int count) => count == 0
        ? prompt
        : "The same person as in the reference picture" + (count > 1 ? "s" : "") + ": keep the face, eye colour, hair, glasses, skin and identity mark exactly as described. Take clothing, pose, setting and lighting only from this description, not from the reference" + (count > 1 ? "s" : "") + ". " + prompt;

    /// <summary>Takes the <see cref="WithReferences"/> lead back off, for a model that can't use reference pictures.</summary>
    public static string WithoutReferences(string prompt)
    {
        const string lead = "The same person as in the reference picture";
        if (!prompt.StartsWith(lead, StringComparison.Ordinal) && !prompt.StartsWith(ReferencesLead + ", in order:", StringComparison.Ordinal))
        {
            return prompt;
        }
        foreach (string end in new[] { "not from the references. ", "not from the reference. " })
        {
            int at = prompt.IndexOf(end, StringComparison.Ordinal);
            if (at >= 0)
            {
                return prompt[(at + end.Length)..];
            }
        }
        return prompt;
    }

    /// <summary>The last few exchanges, short, as context for the writer.</summary>
    public static string Conversation(IEnumerable<(string User, string Reply)> exchanges, string speaker, int maxChars = 3000)
    {
        var lines = new List<string>();
        foreach ((string user, string reply) in exchanges)
        {
            lines.Add("User: " + ThoughtMarkup.StripThoughts(Sounds.SoundCues.Strip(user)).Trim());
            lines.Add(speaker + ": " + ThoughtMarkup.StripThoughts(Sounds.SoundCues.Strip(reply)).Trim());
        }
        var kept = new List<string>();
        int used = 0;
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            string l = lines[i].Length > 800 ? lines[i][..800] + "…" : lines[i];
            if (used + l.Length > maxChars)
            {
                break;
            }
            kept.Insert(0, l);
            used += l.Length;
        }
        return string.Join("\n", kept);
    }
}

/// <summary>Where pictures go (Data\pictures\yyyy-MM\...) and her reference pictures (references folder in her persona folder).</summary>
public static class PictureFiles
{
    public static readonly IReadOnlyList<string> ReferenceExtensions = new[] { ".png", ".jpg", ".jpeg", ".webp" };

    public static string NewOutput(string picturesRoot, string about, DateTimeOffset now)
    {
        string folder = Path.Combine(picturesRoot, now.ToString("yyyy-MM", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        string slug = Regex.Replace(about.ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
        if (slug.Length > 40)
        {
            slug = slug[..40].Trim('-');
        }
        string name = now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + (slug.Length > 0 ? "-" + slug : "");
        string path = Path.Combine(folder, name + ".png");
        for (int n = 2; File.Exists(path); n++)
        {
            path = Path.Combine(folder, name + "-" + n.ToString(CultureInfo.InvariantCulture) + ".png");
        }
        return path;
    }

    public static string ReferenceFolder(string personaFolder) => Path.Combine(personaFolder, "references");

    /// <summary>Her reference pictures in name order, at most four (the first four are used).</summary>
    public static List<string> References(string personaFolder)
    {
        string folder = ReferenceFolder(personaFolder);
        if (!Directory.Exists(folder))
        {
            return new List<string>();
        }
        return Directory.GetFiles(folder)
            .Where(f => ReferenceExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Pictures made of them on the Generate screen (named "...-generate-name"), newest first.</summary>
    public static List<string> MadeOf(string picturesRoot, string name, int max = 40)
    {
        string slug = Regex.Replace(("generate " + name).ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
        if (slug.Length > 40)
        {
            slug = slug[..40].Trim('-');
        }
        if (!Directory.Exists(picturesRoot) || slug == "generate")
        {
            return new List<string>();
        }
        Regex own = new("^\\d{8}-\\d{6}-" + Regex.Escape(slug) + "(-\\d+)?$");
        return Directory.EnumerateFiles(picturesRoot, "*.png", SearchOption.AllDirectories)
            .Where(f => own.IsMatch(Path.GetFileNameWithoutExtension(f)))
            .OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal)
            .Take(max)
            .ToList();
    }
}
