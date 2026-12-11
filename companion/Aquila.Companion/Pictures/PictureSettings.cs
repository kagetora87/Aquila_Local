using System.Globalization;
using System.Text;

namespace AquilaLocal.Companion.Pictures;

/// <summary>
/// Editable overrides for one picture model (fast, best or anime). Null fields use Aquila's built-in defaults for
/// that model. Stored in Data\settings.json under Pictures.Tuning.
/// </summary>
public sealed class PictureModelTuning
{
    /// <summary>Sampling methods accepted by stable-diffusion.cpp's --sampling-method flag.</summary>
    public static readonly IReadOnlyList<string> KnownSamplers = new[]
    {
        "euler",
        "euler_a",
        "heun",
        "dpm2",
        "dpm++2s_a",
        "dpm++2m",
        "dpm++2mv2",
        "ipndm",
        "ipndm_v",
        "lcm",
        "ddim_trailing",
        "tcd",
        "res_multistep",
        "res_2s"
    };

    public const int MinSteps = 1;
    public const int MaxSteps = 150;
    public const double MinCfgScale = 0.0;
    public const double MaxCfgScale = 30.0;
    public const int MinClipSkip = -1;
    public const int MaxClipSkip = 12;
    public const int MaxQualityPrefixChars = 400;
    public const int MaxExtraArgsChars = 600;

    /// <summary>Override for --sampling-method (null/empty = model default).</summary>
    public string? SamplingMethod { get; set; }

    /// <summary>Override for --cfg-scale (null = model default).</summary>
    public double? CfgScale { get; set; }

    /// <summary>Override for --steps (null = model default).</summary>
    public int? Steps { get; set; }

    /// <summary>Override for --clip-skip (anime/SDXL only; null = model default of 2).</summary>
    public int? ClipSkip { get; set; }

    /// <summary>Override for --offload-to-cpu (null = true, the model default).</summary>
    public bool? OffloadToCpu { get; set; }

    /// <summary>
    /// Override for the anime model's front quality tags. Null = default (<see cref="PictureCommand.AnimeQuality"/>);
    /// empty string "" = no quality tags prepended.
    /// </summary>
    public string? QualityPrefix { get; set; }

    /// <summary>
    /// Optional extra flags passed verbatim to sd-cli.exe (whitespace-separated, supports double quotes),
    /// e.g. "--scheduler karras --vae-tiling".
    /// </summary>
    public string? ExtraArgs { get; set; }

    public bool HasOverrides =>
        !string.IsNullOrWhiteSpace(SamplingMethod)
        || CfgScale.HasValue
        || Steps.HasValue
        || ClipSkip.HasValue
        || OffloadToCpu.HasValue
        || QualityPrefix != null
        || !string.IsNullOrWhiteSpace(ExtraArgs);

    public PictureModelTuning Clone() => new()
    {
        SamplingMethod = SamplingMethod,
        CfgScale = CfgScale,
        Steps = Steps,
        ClipSkip = ClipSkip,
        OffloadToCpu = OffloadToCpu,
        QualityPrefix = QualityPrefix,
        ExtraArgs = ExtraArgs
    };

    public void Reset()
    {
        SamplingMethod = null;
        CfgScale = null;
        Steps = null;
        ClipSkip = null;
        OffloadToCpu = null;
        QualityPrefix = null;
        ExtraArgs = null;
    }

    public void Validate(string modelLabel)
    {
        if (!string.IsNullOrWhiteSpace(SamplingMethod))
        {
            string s = SamplingMethod.Trim();
            if (!KnownSamplers.Contains(s, StringComparer.OrdinalIgnoreCase))
            {
                throw new PersonaConfigException($"{modelLabel}: unknown sampler \"{s}\". Choose one of: {string.Join(", ", KnownSamplers)}.");
            }
        }
        if (CfgScale.HasValue && (!double.IsFinite(CfgScale.Value) || CfgScale.Value < MinCfgScale || CfgScale.Value > MaxCfgScale))
        {
            throw new PersonaConfigException($"{modelLabel}: CFG scale must be between {MinCfgScale.ToString(CultureInfo.InvariantCulture)} and {MaxCfgScale.ToString(CultureInfo.InvariantCulture)}.");
        }
        if (Steps.HasValue && (Steps.Value < MinSteps || Steps.Value > MaxSteps))
        {
            throw new PersonaConfigException($"{modelLabel}: steps must be between {MinSteps} and {MaxSteps}.");
        }
        if (ClipSkip.HasValue && (ClipSkip.Value < MinClipSkip || ClipSkip.Value > MaxClipSkip))
        {
            throw new PersonaConfigException($"{modelLabel}: clip skip must be between {MinClipSkip} and {MaxClipSkip}.");
        }
        if (QualityPrefix != null && QualityPrefix.Length > MaxQualityPrefixChars)
        {
            throw new PersonaConfigException($"{modelLabel}: quality prefix must be under {MaxQualityPrefixChars} characters.");
        }
        if (ExtraArgs != null)
        {
            if (ExtraArgs.Length > MaxExtraArgsChars)
            {
                throw new PersonaConfigException($"{modelLabel}: extra arguments must be under {MaxExtraArgsChars} characters.");
            }
            // Validate tokenization (e.g. unclosed quotes).
            SplitArgs(ExtraArgs);
        }
    }

    /// <summary>Splits an extra-arguments string into argv tokens (supports "..." quoting, no shell expansion).</summary>
    public static List<string> SplitArgs(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }
        var current = new StringBuilder();
        bool inQuotes = false;
        bool hasToken = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r' || c == '\n')
            {
                c = ' ';
            }
            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (hasToken)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
            }
            else
            {
                current.Append(c);
                hasToken = true;
            }
        }
        if (inQuotes)
        {
            throw new PersonaConfigException("Extra arguments have an unclosed quote.");
        }
        if (hasToken)
        {
            result.Add(current.ToString());
        }
        return result;
    }
}

/// <summary>
/// Editable overrides for Wan 2.2 video generation. Null fields use Aquila's built-in defaults (which depend on
/// whether Lightning fast mode is active).
/// </summary>
public sealed class VideoTuning
{
    public const int MinSteps = 1;
    public const int MaxSteps = 100;
    public const double MinFlowShift = 0.1;
    public const double MaxFlowShift = 20.0;
    public const int MaxNegativeChars = 1500;

    public string? SamplingMethod { get; set; }
    public double? CfgScale { get; set; }
    public int? Steps { get; set; }
    public int? HighNoiseSteps { get; set; }
    public double? FlowShift { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public int? Frames { get; set; }
    public string? NegativePrompt { get; set; }
    public bool? DiffusionFlashAttention { get; set; }
    public bool? Mmap { get; set; }
    public string? ExtraArgs { get; set; }

    public bool HasOverrides =>
        !string.IsNullOrWhiteSpace(SamplingMethod)
        || CfgScale.HasValue
        || Steps.HasValue
        || HighNoiseSteps.HasValue
        || FlowShift.HasValue
        || Width.HasValue
        || Height.HasValue
        || Frames.HasValue
        || NegativePrompt != null
        || DiffusionFlashAttention.HasValue
        || Mmap.HasValue
        || !string.IsNullOrWhiteSpace(ExtraArgs);

    public VideoTuning Clone() => new()
    {
        SamplingMethod = SamplingMethod,
        CfgScale = CfgScale,
        Steps = Steps,
        HighNoiseSteps = HighNoiseSteps,
        FlowShift = FlowShift,
        Width = Width,
        Height = Height,
        Frames = Frames,
        NegativePrompt = NegativePrompt,
        DiffusionFlashAttention = DiffusionFlashAttention,
        Mmap = Mmap,
        ExtraArgs = ExtraArgs
    };

    public void Reset()
    {
        SamplingMethod = null;
        CfgScale = null;
        Steps = null;
        HighNoiseSteps = null;
        FlowShift = null;
        Width = null;
        Height = null;
        Frames = null;
        NegativePrompt = null;
        DiffusionFlashAttention = null;
        Mmap = null;
        ExtraArgs = null;
    }

    public void Validate()
    {
        if (!string.IsNullOrWhiteSpace(SamplingMethod))
        {
            string s = SamplingMethod.Trim();
            if (!PictureModelTuning.KnownSamplers.Contains(s, StringComparer.OrdinalIgnoreCase))
            {
                throw new PersonaConfigException($"Video: unknown sampler \"{s}\". Choose one of: {string.Join(", ", PictureModelTuning.KnownSamplers)}.");
            }
        }
        if (CfgScale.HasValue && (!double.IsFinite(CfgScale.Value) || CfgScale.Value < PictureModelTuning.MinCfgScale || CfgScale.Value > PictureModelTuning.MaxCfgScale))
        {
            throw new PersonaConfigException($"Video: CFG scale must be between {PictureModelTuning.MinCfgScale} and {PictureModelTuning.MaxCfgScale}.");
        }
        if (Steps.HasValue && (Steps.Value < MinSteps || Steps.Value > MaxSteps))
        {
            throw new PersonaConfigException($"Video: steps must be between {MinSteps} and {MaxSteps}.");
        }
        if (HighNoiseSteps.HasValue && (HighNoiseSteps.Value < MinSteps || HighNoiseSteps.Value > MaxSteps))
        {
            throw new PersonaConfigException($"Video: high-noise steps must be between {MinSteps} and {MaxSteps}.");
        }
        if (FlowShift.HasValue && (!double.IsFinite(FlowShift.Value) || FlowShift.Value < MinFlowShift || FlowShift.Value > MaxFlowShift))
        {
            throw new PersonaConfigException($"Video: flow shift must be between {MinFlowShift.ToString(CultureInfo.InvariantCulture)} and {MaxFlowShift.ToString(CultureInfo.InvariantCulture)}.");
        }
        if (Width.HasValue && (Width.Value < 256 || Width.Value > 1280 || Width.Value % 16 != 0))
        {
            throw new PersonaConfigException($"Video: width must be 256 to 1280 in steps of 16 ({Width.Value} isn't).");
        }
        if (Height.HasValue && (Height.Value < 256 || Height.Value > 1280 || Height.Value % 16 != 0))
        {
            throw new PersonaConfigException($"Video: height must be 256 to 1280 in steps of 16 ({Height.Value} isn't).");
        }
        if (Frames.HasValue && (Frames.Value < 17 || Frames.Value > 161 || (Frames.Value - 1) % 4 != 0))
        {
            throw new PersonaConfigException($"Video: frame count must be 4k+1 between 17 and 161 ({Frames.Value} isn't).");
        }
        if (NegativePrompt != null && NegativePrompt.Length > MaxNegativeChars)
        {
            throw new PersonaConfigException($"Video: negative prompt must be under {MaxNegativeChars} characters.");
        }
        if (ExtraArgs != null)
        {
            if (ExtraArgs.Length > PictureModelTuning.MaxExtraArgsChars)
            {
                throw new PersonaConfigException($"Video: extra arguments must be under {PictureModelTuning.MaxExtraArgsChars} characters.");
            }
            PictureModelTuning.SplitArgs(ExtraArgs);
        }
    }
}

/// <summary>All per-model imagegen and video overrides stored in settings.</summary>
public sealed class PictureTuningSet
{
    public PictureModelTuning Fast { get; set; } = new();
    public PictureModelTuning Best { get; set; } = new();
    public PictureModelTuning Anime { get; set; } = new();
    public VideoTuning Video { get; set; } = new();

    public PictureModelTuning For(string model) => model switch
    {
        PictureModels.Best => Best ??= new(),
        PictureModels.Anime => Anime ??= new(),
        _ => Fast ??= new()
    };

    public PictureTuningSet Clone() => new()
    {
        Fast = (Fast ?? new()).Clone(),
        Best = (Best ?? new()).Clone(),
        Anime = (Anime ?? new()).Clone(),
        Video = (Video ?? new()).Clone()
    };

    public void ResetAll()
    {
        (Fast ??= new()).Reset();
        (Best ??= new()).Reset();
        (Anime ??= new()).Reset();
        (Video ??= new()).Reset();
    }

    public void Validate()
    {
        (Fast ??= new()).Validate(PictureModels.Label(PictureModels.Fast));
        (Best ??= new()).Validate(PictureModels.Label(PictureModels.Best));
        (Anime ??= new()).Validate(PictureModels.Label(PictureModels.Anime));
        (Video ??= new()).Validate();
    }
}

/// <summary>Resolved effective settings for one picture model (built-in defaults merged with any user overrides).</summary>
public sealed record EffectivePictureSettings(
    string Model,
    string SamplingMethod,
    bool SamplingMethodOverridden,
    double CfgScale,
    bool CfgScaleOverridden,
    int Steps,
    bool StepsOverridden,
    int? ClipSkip,
    bool ClipSkipOverridden,
    bool OffloadToCpu,
    bool OffloadToCpuOverridden,
    string? QualityPrefix,
    bool QualityPrefixOverridden,
    IReadOnlyList<string> ExtraArgs)
{
    public static EffectivePictureSettings Resolve(string model, PictureModelTuning? tuning)
    {
        bool anime = model == PictureModels.Anime;
        bool fast = model == PictureModels.Fast;

        string defaultSampler = anime ? "euler_a" : "euler";
        double defaultCfg = anime ? 5.5 : fast ? 1.0 : 6.0;
        int defaultSteps = anime ? 28 : fast ? 16 : 20;
        int? defaultClipSkip = anime ? 2 : null;
        bool defaultOffload = true;
        string? defaultQuality = anime ? PictureCommand.AnimeQuality : null;

        bool samplerOver = !string.IsNullOrWhiteSpace(tuning?.SamplingMethod);
        string sampler = samplerOver ? tuning!.SamplingMethod!.Trim() : defaultSampler;

        bool cfgOver = tuning?.CfgScale is { } c && double.IsFinite(c);
        double cfg = cfgOver ? tuning!.CfgScale!.Value : defaultCfg;

        bool stepsOver = tuning?.Steps is > 0;
        int steps = stepsOver ? tuning!.Steps!.Value : defaultSteps;

        bool clipOver = anime && tuning?.ClipSkip is not null;
        int? clipSkip = anime ? (clipOver ? tuning!.ClipSkip!.Value : defaultClipSkip) : null;

        bool offloadOver = tuning?.OffloadToCpu is not null;
        bool offload = offloadOver ? tuning!.OffloadToCpu!.Value : defaultOffload;

        bool qualityOver = anime && tuning?.QualityPrefix != null;
        string? quality = anime ? (qualityOver ? tuning!.QualityPrefix! : defaultQuality) : null;

        List<string> extra = PictureModelTuning.SplitArgs(tuning?.ExtraArgs);

        return new EffectivePictureSettings(
            model,
            sampler, samplerOver,
            cfg, cfgOver,
            steps, stepsOver,
            clipSkip, clipOver,
            offload, offloadOver,
            quality, qualityOver,
            extra);
    }

    public string SummaryLine()
    {
        var inv = CultureInfo.InvariantCulture;
        var parts = new List<string>
        {
            "sampler=" + SamplingMethod,
            "steps=" + Steps.ToString(inv),
            "cfg=" + CfgScale.ToString("0.0#", inv)
        };
        if (ClipSkip.HasValue)
        {
            parts.Add("clip_skip=" + ClipSkip.Value.ToString(inv));
        }
        parts.Add("offload_cpu=" + (OffloadToCpu ? "on" : "off"));
        if (ExtraArgs.Count > 0)
        {
            parts.Add("extra=" + string.Join(" ", ExtraArgs));
        }
        return string.Join(", ", parts);
    }
}

/// <summary>Resolved effective settings for Wan 2.2 video generation.</summary>
public sealed record EffectiveVideoSettings(
    bool Lightning,
    string SamplingMethod,
    bool SamplingMethodOverridden,
    double CfgScale,
    bool CfgScaleOverridden,
    int Steps,
    bool StepsOverridden,
    int HighNoiseSteps,
    bool HighNoiseStepsOverridden,
    double FlowShift,
    bool FlowShiftOverridden,
    int Width,
    bool WidthOverridden,
    int Height,
    bool HeightOverridden,
    int Frames,
    bool FramesOverridden,
    string NegativePrompt,
    bool NegativePromptOverridden,
    bool DiffusionFlashAttention,
    bool DiffusionFlashAttentionOverridden,
    bool Mmap,
    bool MmapOverridden,
    IReadOnlyList<string> ExtraArgs)
{
    public static EffectiveVideoSettings Resolve(bool lightning, VideoTuning? tuning)
    {
        double defaultCfg = lightning ? 1.0 : 3.5;
        int defaultSteps = lightning ? 2 : 10;
        int defaultHighSteps = lightning ? 2 : 8;
        double defaultFlowShift = lightning ? 5.0 : 3.0;

        bool samplerOver = !string.IsNullOrWhiteSpace(tuning?.SamplingMethod);
        string sampler = samplerOver ? tuning!.SamplingMethod!.Trim() : "euler";

        bool cfgOver = tuning?.CfgScale is { } c && double.IsFinite(c);
        double cfg = cfgOver ? tuning!.CfgScale!.Value : defaultCfg;

        bool stepsOver = tuning?.Steps is > 0;
        int steps = stepsOver ? tuning!.Steps!.Value : defaultSteps;

        bool highOver = tuning?.HighNoiseSteps is > 0;
        int highSteps = highOver ? tuning!.HighNoiseSteps!.Value : defaultHighSteps;

        bool shiftOver = tuning?.FlowShift is { } f && double.IsFinite(f);
        double shift = shiftOver ? tuning!.FlowShift!.Value : defaultFlowShift;

        bool wOver = tuning?.Width is > 0;
        int width = wOver ? tuning!.Width!.Value : VideoCommand.DefaultWidth;

        bool hOver = tuning?.Height is > 0;
        int height = hOver ? tuning!.Height!.Value : VideoCommand.DefaultHeight;

        bool framesOver = tuning?.Frames is > 0;
        int frames = framesOver ? tuning!.Frames!.Value : VideoCommand.DefaultFrames;

        bool negOver = tuning?.NegativePrompt != null;
        string neg = negOver ? tuning!.NegativePrompt! : VideoCommand.NegativePrompt;

        bool faOver = tuning?.DiffusionFlashAttention is not null;
        bool fa = faOver ? tuning!.DiffusionFlashAttention!.Value : true;

        bool mmapOver = tuning?.Mmap is not null;
        bool mmap = mmapOver ? tuning!.Mmap!.Value : true;

        List<string> extra = PictureModelTuning.SplitArgs(tuning?.ExtraArgs);

        return new EffectiveVideoSettings(
            lightning,
            sampler, samplerOver,
            cfg, cfgOver,
            steps, stepsOver,
            highSteps, highOver,
            shift, shiftOver,
            width, wOver,
            height, hOver,
            frames, framesOver,
            neg, negOver,
            fa, faOver,
            mmap, mmapOver,
            extra);
    }
}

/// <summary>
/// Builds a human-readable inspection report of every effective imagegen/video setting, model file, exact sd-cli.exe
/// command line, prompt transformation, and active restriction (both hardcoded guardrails and model-level notes).
/// </summary>
public static class PictureInspector
{
    public static string FormatPictureReport(
        PictureKit kit,
        string model,
        PictureModelTuning? tuning,
        bool useReferences,
        bool perPersonColours,
        bool reviewPrompt,
        TimeSpan timeout)
    {
        var inv = CultureInfo.InvariantCulture;
        EffectivePictureSettings eff = EffectivePictureSettings.Resolve(model, tuning);
        var sb = new StringBuilder();
        string Tag(bool overridden) => overridden ? "[override]" : "[default]";

        sb.AppendLine("=== MODEL ===");
        sb.AppendLine($"Selected model : {PictureModels.Label(model)} (key: {model})");
        if (model == PictureModels.Fast)
        {
            sb.AppendLine($"Text encoder   : {KleinEncoders.Label(kit.KleinEncoder)} (key: {kit.KleinEncoder})");
        }
        sb.AppendLine($"Prompt format  : {(PictureModels.UsesTags(model) ? "Danbooru-style comma tags" : "Plain descriptive English (30-80 words)")}");
        sb.AppendLine($"References     : {(PictureModels.TakesReferences(model) ? (useReferences ? $"Enabled (up to {PictureCommand.MaxReferences})" : "Disabled in settings") : "Not supported by this model")}");
        sb.AppendLine($"Prompt review  : {(reviewPrompt ? "On (you approve/edit before drawing)" : "Off (draws immediately)")}");
        if (model == PictureModels.Anime)
        {
            sb.AppendLine($"Per-person skin: {(perPersonColours ? "On (regional DGL prompting when mixed unusual skin)" : "Off (single prompt, BREAK blocks joined)")}");
        }
        sb.AppendLine();

        sb.AppendLine("=== RESOLVED FILES ===");
        PictureModelFiles? files = null;
        try
        {
            files = kit.Resolve(model);
            sb.AppendLine($"Engine         : {files.Engine}");
            sb.AppendLine($"Diffusion      : {files.Diffusion}");
            if (!string.IsNullOrEmpty(files.TextEncoder))
            {
                sb.AppendLine($"Text encoder   : {files.TextEncoder}");
            }
            sb.AppendLine($"VAE            : {files.Vae}");
            if (!string.IsNullOrEmpty(files.Vision))
            {
                sb.AppendLine($"Vision (mmproj): {files.Vision}");
            }
        }
        catch (PersonaConfigException ex)
        {
            sb.AppendLine($"Not ready: {ex.Message}");
        }
        sb.AppendLine();

        sb.AppendLine("=== EFFECTIVE GENERATION SETTINGS ===");
        sb.AppendLine($"Sampling method: {eff.SamplingMethod}  {Tag(eff.SamplingMethodOverridden)}");
        sb.AppendLine($"Steps          : {eff.Steps.ToString(inv)}  {Tag(eff.StepsOverridden)}");
        sb.AppendLine($"CFG scale      : {eff.CfgScale.ToString("0.0#", inv)}  {Tag(eff.CfgScaleOverridden)}");
        if (model == PictureModels.Anime)
        {
            sb.AppendLine($"Clip skip      : {eff.ClipSkip?.ToString(inv) ?? "(none)"}  {Tag(eff.ClipSkipOverridden)}");
        }
        sb.AppendLine($"Offload to CPU : {(eff.OffloadToCpu ? "Yes (--offload-to-cpu)" : "No")}  {Tag(eff.OffloadToCpuOverridden)}");
        if (model == PictureModels.Anime)
        {
            string qShown = string.IsNullOrEmpty(eff.QualityPrefix) ? "(none - cleared)" : eff.QualityPrefix;
            sb.AppendLine($"Quality prefix : {qShown}  {Tag(eff.QualityPrefixOverridden)}");
            string neg = "";
            try
            {
                neg = PictureCommand.AnimeNegative(kit.AnimeAvoid);
            }
            catch (PersonaConfigException ex)
            {
                neg = "[INVALID: " + ex.Message + "]";
            }
            sb.AppendLine($"Negative prompt: {neg}");
        }
        sb.AppendLine($"Extra CLI args : {(eff.ExtraArgs.Count > 0 ? string.Join(" ", eff.ExtraArgs) + "  [override]" : "(none)  [default]")}");
        sb.AppendLine();

        sb.AppendLine("=== SAMPLE sd-cli.exe COMMAND LINE (896x1152) ===");
        try
        {
            PictureModelFiles sampleFiles = files ?? new PictureModelFiles(
                model,
                Path.Combine(kit.EngineFolder, "sd-cli.exe"),
                "<diffusion-model>",
                model == PictureModels.Anime ? "" : "<text-encoder>",
                "<vae>",
                model == PictureModels.Best ? "<mmproj>" : null);
            var sampleRefs = PictureModels.TakesReferences(model) && useReferences ? new[] { "<ref1.png>" } : Array.Empty<string>();
            var sampleJob = new PictureJob("<prompt>", 896, 1152, sampleRefs, 123456789, "<output.png>");
            List<string> args = PictureCommand.Arguments(sampleFiles, sampleJob, kit.AnimeAvoid, tuning);
            sb.AppendLine(FormatCommand(sampleFiles.Engine, args));
        }
        catch (PersonaConfigException ex)
        {
            sb.AppendLine($"Cannot build command with current overrides: {ex.Message}");
        }
        sb.AppendLine();

        sb.AppendLine("=== ACTIVE RESTRICTIONS & GUARDRAILS ===");
        sb.AppendLine("[Hardcoded in Aquila]");
        sb.AppendLine($"- Pixel bounds       : 256 to 2048 px per side, multiples of 32.");
        if (model == PictureModels.Anime)
        {
            sb.AppendLine($"- Mandatory negative : \"{PictureCommand.AnimeAlwaysAvoid}\" is ALWAYS appended to the anime negative prompt (cannot be removed).");
            sb.AppendLine($"- Avoid list cap     : Max {PictureCommand.MaxAvoidChars} characters.");
            sb.AppendLine($"- Min area upscale   : Sizes below 800,000 px^2 are auto-scaled up to ~1 MP (steps of 64) for SDXL quality.");
            sb.AppendLine($"- CLIP token window  : ~{PictureCommand.AnimeBlock} tokens per BREAK block.");
            sb.AppendLine($"- Subject rewrites   : Men-only prompts auto-prepend \"1boy, male focus, solo\" and append \"{AnimeSubject.NotAGirl}\" to negative; \"no woman/man\" phrases move to negative.");
            sb.AppendLine($"- Regional DGL mode  : Uses fixed CFG {Regional.CfgScale.ToString("0.0", inv)}, region strength {Regional.Strength.ToString("0.00", inv)}, Euler sampler when per-person skin prompting triggers.");
        }
        sb.AppendLine($"- Prompt length cap  : Max {PicturePrompt.MaxPromptChars} characters (trimmed by prompt cleaner).");
        sb.AppendLine($"- Reference cap      : Max {PictureCommand.MaxReferences} reference images (first 4 by filename); disabled on anime.");
        sb.AppendLine($"- Inpaint strength   : Must be between {Inpaint.MinStrength.ToString(inv)} and 1.00; mask must match image dimensions.");
        sb.AppendLine($"- People cap         : Up to {PicturePrompt.MaxPeople} people on Generate (max {PicturePrompt.MaxOthers} extra companions in chat); >=3 people forces \"scene\" framing.");
        sb.AppendLine($"- Execution timeout  : {timeout.TotalMinutes:0} minutes per picture.");
        sb.AppendLine($"- Chat LLM pause     : {(model == PictureModels.Fast ? "Stays loaded (auto-pauses and retries on OOM)." : "Chat model is paused while drawing, then resumed.")}");
        sb.AppendLine();
        sb.AppendLine("[Model-level / Weight behavior]");
        if (model == PictureModels.Fast)
        {
            string encNote = kit.KleinEncoder == KleinEncoders.Standard
                ? "Standard Qwen3-VL 4B text encoder retains upstream refusal training."
                : $"Uncensored encoder ({KleinEncoders.Label(kit.KleinEncoder)}) has refusal training removed; FLUX Klein weights still carry base training biases.";
            sb.AppendLine($"- Text encoder       : {encNote}");
        }
        else if (model == PictureModels.Best)
        {
            sb.AppendLine("- Qwen-Image-2.1     : Uses Qwen3-VL 8B + mmproj vision; subject to upstream model training filters/biases.");
        }
        else
        {
            sb.AppendLine("- WAI-Illustrious    : Uncensored SDXL anime checkpoint; does not accept reference images (-r).");
        }

        return sb.ToString().TrimEnd();
    }

    public static string FormatVideoReport(
        VideoKit kit,
        bool fast,
        VideoTuning? tuning,
        TimeSpan timeout)
    {
        var inv = CultureInfo.InvariantCulture;
        VideoModelFiles? files = null;
        string? missingErr = null;
        try
        {
            files = kit.Resolve();
        }
        catch (PersonaConfigException ex)
        {
            missingErr = ex.Message;
        }
        bool lightning = fast && (files?.HasLightning ?? false);
        EffectiveVideoSettings eff = EffectiveVideoSettings.Resolve(lightning, tuning);
        var sb = new StringBuilder();
        string Tag(bool overridden) => overridden ? "[override]" : "[default]";

        sb.AppendLine("=== MODEL ===");
        sb.AppendLine("Selected model : Wan 2.2 I2V A14B (image-to-video)");
        sb.AppendLine($"Lightning mode : {(lightning ? "Active (4-step Lightning LoRAs)" : fast ? "Requested, but Lightning LoRAs not installed (using full quality)" : "Off (full quality)")}");
        sb.AppendLine();

        sb.AppendLine("=== RESOLVED FILES ===");
        if (files != null)
        {
            sb.AppendLine($"Engine         : {files.Engine}");
            sb.AppendLine($"High-noise     : {files.HighNoise}");
            sb.AppendLine($"Low-noise      : {files.LowNoise}");
            sb.AppendLine($"Text encoder   : {files.TextEncoder}");
            sb.AppendLine($"VAE            : {files.Vae}");
            sb.AppendLine($"Lightning LoRAs: {(files.HasLightning ? $"{Path.GetFileName(files.LightningHigh)} + {Path.GetFileName(files.LightningLow)}" : "(not installed)")}");
        }
        else
        {
            sb.AppendLine($"Not ready: {missingErr}");
        }
        sb.AppendLine();

        sb.AppendLine("=== EFFECTIVE VIDEO SETTINGS ===");
        sb.AppendLine($"Resolution     : {eff.Width}x{eff.Height}  {Tag(eff.WidthOverridden || eff.HeightOverridden)}");
        sb.AppendLine($"Frames         : {eff.Frames} ({VideoCommand.Seconds(eff.Frames):0.0} s @ {VideoCommand.FramesPerSecond} fps)  {Tag(eff.FramesOverridden)}");
        sb.AppendLine($"Sampling method: {eff.SamplingMethod}  {Tag(eff.SamplingMethodOverridden)}");
        sb.AppendLine($"Steps (low)    : {eff.Steps.ToString(inv)}  {Tag(eff.StepsOverridden)}");
        sb.AppendLine($"High-noise step: {eff.HighNoiseSteps.ToString(inv)}  {Tag(eff.HighNoiseStepsOverridden)}");
        sb.AppendLine($"CFG scale      : {eff.CfgScale.ToString("0.0#", inv)}  {Tag(eff.CfgScaleOverridden)}");
        sb.AppendLine($"Flow shift     : {eff.FlowShift.ToString("0.0#", inv)}  {Tag(eff.FlowShiftOverridden)}");
        sb.AppendLine($"Flash attention: {(eff.DiffusionFlashAttention ? "On (--diffusion-fa)" : "Off")}  {Tag(eff.DiffusionFlashAttentionOverridden)}");
        sb.AppendLine($"Memory-mapped  : {(eff.Mmap ? "On (--mmap)" : "Off")}  {Tag(eff.MmapOverridden)}");
        sb.AppendLine($"Negative prompt: {eff.NegativePrompt}  {Tag(eff.NegativePromptOverridden)}");
        sb.AppendLine($"Extra CLI args : {(eff.ExtraArgs.Count > 0 ? string.Join(" ", eff.ExtraArgs) + "  [override]" : "(none)  [default]")}");
        sb.AppendLine();

        sb.AppendLine("=== SAMPLE sd-cli.exe COMMAND LINE ===");
        try
        {
            VideoModelFiles sampleFiles = files ?? new VideoModelFiles(
                Path.Combine(kit.EngineFolder, "sd-cli.exe"),
                "<high-noise.gguf>",
                "<low-noise.gguf>",
                "<umt5-xxl.gguf>",
                "<wan_2.1_vae.safetensors>",
                fast ? Path.Combine(kit.LorasFolder, "wan22_i2v_lightning_high.safetensors") : null,
                fast ? Path.Combine(kit.LorasFolder, "wan22_i2v_lightning_low.safetensors") : null);
            var sampleJob = new VideoJob("<motion prompt>", "<start.png>", eff.Width, eff.Height, eff.Frames, 123456789, "<output.webm>");
            List<string> args = VideoCommand.Arguments(sampleFiles, sampleJob, fast, tuning);
            sb.AppendLine(FormatCommand(sampleFiles.Engine, args));
        }
        catch (PersonaConfigException ex)
        {
            sb.AppendLine($"Cannot build command with current overrides: {ex.Message}");
        }
        sb.AppendLine();

        sb.AppendLine("=== ACTIVE RESTRICTIONS & GUARDRAILS ===");
        sb.AppendLine("[Hardcoded in Aquila]");
        sb.AppendLine("- Resolution bounds  : 256 to 1280 px per side, multiples of 16.");
        sb.AppendLine("- Frame count bounds : Must be 4k+1 between 17 and 161 (16 fps).");
        sb.AppendLine($"- Motion prompt cap  : Max {VideoRequest.MaxMotionChars} characters.");
        sb.AppendLine($"- First-frame still  : Drawn at {VideoRequest.StillSize.Width}x{VideoRequest.StillSize.Height} using active picture model, then scaled to clip size.");
        sb.AppendLine($"- Execution timeout  : {timeout.TotalMinutes:0} minutes per clip.");
        sb.AppendLine("- Chat LLM pause     : Always pauses the chat model while generating video.");

        return sb.ToString().TrimEnd();
    }

    public static string FormatCommand(string enginePath, IReadOnlyList<string> args)
    {
        static string Quote(string s) => s.Contains(' ') || s.Contains('"') || s.Length == 0
            ? "\"" + s.Replace("\"", "\\\"") + "\""
            : s;
        return Quote(Path.GetFileName(enginePath)) + " " + string.Join(" ", args.Select(Quote));
    }

    public static string FormatPictureJson(
        PictureKit kit,
        string model,
        PictureModelTuning? tuning,
        bool useReferences,
        bool perPersonColours,
        bool reviewPrompt,
        TimeSpan timeout)
    {
        var inv = CultureInfo.InvariantCulture;
        EffectivePictureSettings eff = EffectivePictureSettings.Resolve(model, tuning);
        PictureModelFiles? files = null;
        try
        {
            files = kit.Resolve(model);
        }
        catch (PersonaConfigException)
        {
            // Will be handled in resolvedFiles section below
        }

        // Create the JSON structure with the three top-level keys
        var jsonDict = new Dictionary<string, object>
        {
            ["settings"] = new Dictionary<string, object>
            {
                ["model"] = model,
                ["samplingMethod"] = eff.SamplingMethod ?? string.Empty,
                ["samplingMethodOverridden"] = eff.SamplingMethodOverridden,
                ["cfgScale"] = eff.CfgScale,
                ["cfgScaleOverridden"] = eff.CfgScaleOverridden,
                ["steps"] = eff.Steps,
                ["stepsOverridden"] = eff.StepsOverridden,
                ["clipSkip"] = eff.ClipSkip ?? 0,
                ["clipSkipOverridden"] = eff.ClipSkipOverridden,
                ["offloadToCpu"] = eff.OffloadToCpu,
                ["offloadToCpuOverridden"] = eff.OffloadToCpuOverridden,
                ["qualityPrefix"] = eff.QualityPrefix ?? string.Empty,
                ["qualityPrefixOverridden"] = eff.QualityPrefixOverridden,
                ["extraArgs"] = eff.ExtraArgs
            },
            ["resolvedFiles"] = files != null 
                ? new Dictionary<string, string>
                {
                    ["engine"] = files.Engine,
                    ["diffusion"] = files.Diffusion,
                    ["textEncoder"] = files.TextEncoder ?? string.Empty,
                    ["vae"] = files.Vae,
                    ["vision"] = files.Vision ?? string.Empty
                }
                : new Dictionary<string, string>
                {
                    ["error"] = "Not ready: Model files not resolved"
                },
            ["restrictions"] = new List<object>
            {
                // Hardcoded restrictions
                new Dictionary<string, object>
                {
                    ["type"] = "hardcoded",
                    ["description"] = "Pixel bounds: 256 to 2048 px per side, multiples of 32"
                },
                new Dictionary<string, object>
                {
                    ["type"] = "hardcoded",
                    ["description"] = $"Prompt length cap: Max {PicturePrompt.MaxPromptChars} characters (trimmed by prompt cleaner)"
                },
                new Dictionary<string, object>
                {
                    ["type"] = "hardcoded",
                    ["description"] = $"Reference cap: Max {PictureCommand.MaxReferences} reference images (first 4 by filename); disabled on anime"
                },
                new Dictionary<string, object>
                {
                    ["type"] = "hardcoded",
                    ["description"] = "Inpaint strength: Must be between " + Inpaint.MinStrength.ToString(inv) + " and 1.00; mask must match image dimensions"
                },
                new Dictionary<string, object>
                {
                    ["type"] = "hardcoded",
                    ["description"] = $"People cap: Up to {PicturePrompt.MaxPeople} people on Generate (max {PicturePrompt.MaxOthers} extra companions in chat); >=3 people forces \"scene\" framing"
                },
                new Dictionary<string, object>
                {
                    ["type"] = "hardcoded",
                    ["description"] = $"Execution timeout: {timeout.TotalMinutes:0} minutes per picture"
                },
                new Dictionary<string, object>
                {
                    ["type"] = "hardcoded",
                    ["description"] = model == PictureModels.Fast 
                        ? "Chat LLM pause: Stays loaded (auto-pauses and retries on OOM)"
                        : "Chat LLM pause: Chat model is paused while drawing, then resumed"
                },
                // Model-level restrictions
                new Dictionary<string, object>
                {
                    ["type"] = "model-level",
                    ["description"] = model == PictureModels.Fast
                        ? "Text encoder: " + (kit.KleinEncoder == KleinEncoders.Standard
                            ? "Standard Qwen3-VL 4B text encoder retains upstream refusal training."
                            : $"Uncensored encoder ({KleinEncoders.Label(kit.KleinEncoder)}) has refusal training removed; FLUX Klein weights still carry base training biases.")
                        : model == PictureModels.Best
                            ? "Qwen-Image-2.1: Uses Qwen3-VL 8B + mmproj vision; subject to upstream model training filters/biases."
                            : "WAI-Illustrious: Uncensored SDXL anime checkpoint; does not accept reference images (-r)"
                }
            }
        };

        // Add model-specific restrictions for anime
        if (model == PictureModels.Anime)
        {
            var animeRestrictions = new List<object>
            {
                new Dictionary<string, object>
                {
                    ["type"] = "hardcoded",
                    ["description"] = $"Mandatory negative: \"{PictureCommand.AnimeAlwaysAvoid}\" is ALWAYS appended to the anime negative prompt (cannot be removed)"
                },
                new Dictionary<string, object>
                {
                    ["type"] = "hardcoded",
                    ["description"] = $"Avoid list cap: Max {PictureCommand.MaxAvoidChars} characters"
                },
                new Dictionary<string, object>
                {
                    ["type"] = "hardcoded",
                    ["description"] = "Min area upscale: Sizes below 800,000 px^2 are auto-scaled up to ~1 MP (steps of 64) for SDXL quality"
                },
                new Dictionary<string, object>
                {
                    ["type"] = "hardcoded",
                    ["description"] = $"CLIP token window: ~{PictureCommand.AnimeBlock} tokens per BREAK block"
                },
                new Dictionary<string, object>
                {
                    ["type"] = "hardcoded",
                    ["description"] = "Subject rewrites: Men-only prompts auto-prepend \"1boy, male focus, solo\" and append \"" + AnimeSubject.NotAGirl + "\" to negative; \"no woman/man\" phrases move to negative"
                },
                new Dictionary<string, object>
                {
                    ["type"] = "hardcoded",
                    ["description"] = $"Regional DGL mode: Uses fixed CFG {Regional.CfgScale.ToString("0.0", inv)}, region strength {Regional.Strength.ToString("0.00", inv)}, Euler sampler when per-person skin prompting triggers"
                }
            };

            // Add the anime restrictions to the main restrictions list
            ((List<object>)jsonDict["restrictions"]).AddRange(animeRestrictions);
        }

        // Convert to indented JSON
        return System.Text.Json.JsonSerializer.Serialize(jsonDict, new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true
        });
    }
}
