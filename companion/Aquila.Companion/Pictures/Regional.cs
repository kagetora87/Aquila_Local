using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace AquilaLocal.Companion.Pictures;

/// <summary>
/// Per-person prompts ("regional prompting") for the anime model. When a picture has a woman and a man and only one
/// of them has an unusual skin colour, one prompt can't keep the colour on the right person: the model moves it to
/// the man (making him a demon) or drops it. Here the picture is drawn with three prompts at every step: the whole
/// scene (no colours), her own prompt on her side and his own prompt on his side, joined by a soft mask and blended
/// 85/15 with the scene. His side never reads her colour, so it can't land on him.
///
/// Tested on the laptop's card (2 scenes × 6 seeds): 11 of 12 right with normal framing, against 7 of 12 for one
/// prompt; about 35 s and 8 GB instead of 14 s. So it's used only for this case. Settings from that test: Euler,
/// CFG 6, region strength 0.85 on every step (letting the scene prompt finish washed her colour out), each person's
/// prompt names only that person plus the setting and framing, man on the left and woman on the right.
/// </summary>
public static class Regional
{
    public const double Strength = 0.85;

    public const double CfgScale = 6.0;

    /// <summary>How soft the join is: the logistic curve's scale as a share of the width (10%–90% over about 35% of it).</summary>
    public const double EdgeShare = 0.08;

    private static readonly Regex CountOrCouple = new(@"^\s*(\d\+?\s?(girls?|boys?)|multiple (girls|boys)|couple|hetero|duo|2people|two people|solo|solo focus|male focus|female focus)\s*$", RegexOptions.IgnoreCase);

    private static readonly Regex ColourTag = new(@"^\s*(\(?\s*)?(" + string.Join("|", SkinColour.Colours) + @")([- ]skinned\s+(female|woman|girl|male|man|boy)|\s+skin)\b.*$|^\s*colou?red skin\s*$", RegexOptions.IgnoreCase);

    /// <summary>
    /// Tags that describe the pair ("couple", "side by side", "holding hands"), which only the whole-scene prompt may
    /// have. Something one person does in the pose ("hug", "embrace", "kiss") stays in both: in the laptop test that
    /// kept the embrace, and without it they only lay near each other.
    /// </summary>
    private static readonly Regex Together = new(@"\b(holding hands|hand ?holding|couple|hetero|side by side|each other|together|arm around|arms around|hand on another'?s|another'?s|on lap|lap pillow|carrying|princess carry|piggyback|between|face to face|interlocked|sex|vaginal|anal|oral|fellatio|cunnilingus|paizuri|handjob|penetration|straddl\w*|cowgirl position|reverse cowgirl|missionary|doggystyle|from behind|69|grinding|dancing together|leaning on|leaning against person|pov|duo)\b", RegexOptions.IgnoreCase);

    /// <summary>The quality words for each person's own prompt: the short set ("very aesthetic, absurdres" pulled his side towards a pretty girl).</summary>
    public const string SideQuality = "masterpiece, best quality, amazing quality, ";

    /// <summary>The three prompts, or null when the picture isn't the case this is for (the normal path draws it).</summary>
    public sealed record Plan(string Scene, string Her, string Him);

    /// <summary>
    /// Reads the tag prompt the writer made: shared tags, BREAK, one person's tags, BREAK, the other's. Returns a plan
    /// only for exactly one woman and one man, where exactly one of them has an unusual skin colour.
    /// </summary>
    public static Plan? For(string prompt)
    {
        string[] blocks = Regex.Split(SkinColour.Breaks(prompt ?? ""), @"\bBREAK\b").Select(b => b.Trim().Trim(',').Trim()).Where(b => b.Length > 0).ToArray();
        if (blocks.Length != 3)
        {
            return null;
        }
        string shared = blocks[0];
        string? her = null;
        string? him = null;
        foreach (string b in blocks.Skip(1))
        {
            bool f = Owns(b, SkinColour.FemaleToken);
            bool m = Owns(b, SkinColour.MaleToken);
            if (f == m)
            {
                return null;
            }
            if (f)
            {
                if (her != null) return null;
                her = b;
            }
            else
            {
                if (him != null) return null;
                him = b;
            }
        }
        if (her == null || him == null)
        {
            return null;
        }
        bool herColour = Coloured(her);
        bool hisColour = Coloured(him);
        if (herColour == hisColour || Coloured(shared) && !herColour && !hisColour)
        {
            return null;
        }
        // The setting, framing and action, without who's in it or any colour: what each person's own prompt shares.
        // Tags that mean two people ("holding hands", "hug") stay out of the side prompts: on the laptop they made
        // his side draw a second woman instead of him (3 of 6 right with them, 11 of 12 without). So does a bare "adult".
        List<string> setting = Items(shared).Where(t => !CountOrCouple.IsMatch(t) && !ColourTag.IsMatch(t) && !Together.IsMatch(t) && !Regex.IsMatch(t, @"^\s*adult\s*$", RegexOptions.IgnoreCase) && !SkinColour.FemaleToken.IsMatch(t) && !SkinColour.MaleToken.IsMatch(t)).ToList();
        List<string> sceneItems = Items(shared).Where(t => !ColourTag.IsMatch(t) && !Regex.IsMatch(t, @"^\s*\d\+?\s?(girls?|boys?)\s*$", RegexOptions.IgnoreCase)).ToList();
        string scene = Join(new[] { "1girl", "1boy" }.Concat(sceneItems.Where(t => !Regex.IsMatch(t, @"^\s*(solo|solo focus)\s*$", RegexOptions.IgnoreCase))).Append("adult man on the left, girl on the right"));
        return new Plan(
            Clean(scene),
            Clean(Join(new[] { "1girl" }.Concat(Person(her, herColour, female: true)).Concat(setting))),
            Clean(Join(new[] { "1boy", "adult man" }.Concat(Person(him, hisColour, female: false)).Concat(setting))));
    }

    /// <summary>One plain tag list: the writer's BREAK blocks joined back together, repeated tags dropped (the old way of drawing).</summary>
    public static string WithoutBreaks(string prompt)
    {
        if (!Regex.IsMatch(prompt ?? "", @"\bBREAK\b", RegexOptions.IgnoreCase))
        {
            return prompt ?? "";
        }
        return Join(Regex.Split(SkinColour.Breaks(prompt ?? ""), @"\bBREAK\b").SelectMany(Items));
    }

    /// <summary>A person's own tags: their count tag dropped (it's put first), the coloured one named with the gendered tag, the other one with ordinary skin.</summary>
    private static IEnumerable<string> Person(string block, bool coloured, bool female)
    {
        List<string> items = Items(block).Where(t => !CountOrCouple.IsMatch(t)).ToList();
        if (coloured)
        {
            Match g = SkinColour.Gendered.Match(block);
            Match p = SkinColour.Plain.Match(block);
            string colour = (g.Success ? g.Groups[1].Value : p.Groups[1].Value).ToLowerInvariant();
            colour = colour == "gray" ? "grey" : colour;
            string tag = colour + "-skinned " + (female ? "female" : "male");
            return new[] { tag, colour + " skin", "colored skin" }.Concat(items.Where(t => !ColourTag.IsMatch(t) && !Together.IsMatch(t)));
        }
        return items.Where(t => !ColourTag.IsMatch(t) && !Together.IsMatch(t)).Prepend("normal human skin");
    }

    private static bool Owns(string block, Regex who) => Items(block).Any(t => who.IsMatch(t));

    private static bool Coloured(string block) => SkinColour.Gendered.IsMatch(block) || SkinColour.Plain.IsMatch(block);

    private static List<string> Items(string s) => s.Split(',').Select(t => t.Trim()).Where(t => t.Length > 0).ToList();

    private static string Join(IEnumerable<string> items)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return string.Join(", ", items.Select(t => t.Trim()).Where(t => t.Length > 0 && seen.Add(t)));
    }

    /// <summary>Prompts go inside the script's string literals: no quotes, backslashes or line breaks.</summary>
    public static string Clean(string s) => Regex.Replace((s ?? "").Replace('"', ' ').Replace('\\', ' ').Replace('\r', ' ').Replace('\n', ' '), @"\s{2,}", " ").Trim();

    /// <summary>The engine's script for one picture (sd-cli -M dgl --script file).</summary>
    public static string Script(Plan plan, PictureModelFiles files, int width, int height, long seed, int steps, string negative, string mask, string output, double? cfgScale = null, string? qualityPrefix = null)
    {
        string S(string v) => "\"" + Clean(v) + "\"";
        string P(string path) => S(path.Replace('\\', '/'));
        var inv = CultureInfo.InvariantCulture;
        double cfg = cfgScale ?? CfgScale;
        string scenePrefix = qualityPrefix ?? PictureCommand.AnimeQuality;
        return Template
            .Replace("{model}", P(files.Diffusion))
            .Replace("{vae}", P(files.Vae))
            .Replace("{mask}", P(mask))
            .Replace("{output}", P(output))
            .Replace("{scene}", S(scenePrefix + plan.Scene))
            .Replace("{her}", S(SideQuality + plan.Her))
            .Replace("{him}", S(SideQuality + plan.Him))
            .Replace("{negative}", S(negative))
            .Replace("{seed}", seed.ToString(inv))
            .Replace("{width}", width.ToString(inv))
            .Replace("{height}", height.ToString(inv))
            .Replace("{steps}", steps.ToString(inv))
            .Replace("{cfg}", cfg.ToString("0.0", inv))
            .Replace("{strength}", Strength.ToString("0.00", inv));
    }

    /// <summary>The mask: greyscale, white on the right (her side), black on the left (his), a soft logistic join in the middle.</summary>
    public static byte[] MaskPng(int width, int height)
    {
        byte[] row = new byte[width];
        double scale = EdgeShare * width;
        for (int x = 0; x < width; x++)
        {
            double t = (x - 0.5 * width) / scale;
            row[x] = (byte)Math.Round(255.0 / (1.0 + Math.Exp(-t)));
        }
        var raw = new MemoryStream();
        for (int y = 0; y < height; y++)
        {
            raw.WriteByte(0);
            raw.Write(row, 0, row.Length);
        }
        byte[] packed;
        using (var z = new MemoryStream())
        {
            using (var zs = new ZLibStream(z, CompressionLevel.Optimal, leaveOpen: true))
            {
                raw.Position = 0;
                raw.CopyTo(zs);
            }
            packed = z.ToArray();
        }
        var png = new MemoryStream();
        png.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        byte[] ihdr = new byte[13];
        BigEndian(ihdr, 0, (uint)width);
        BigEndian(ihdr, 4, (uint)height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 0; // greyscale
        Chunk(png, "IHDR", ihdr);
        Chunk(png, "IDAT", packed);
        Chunk(png, "IEND", Array.Empty<byte>());
        return png.ToArray();
    }

    private static void BigEndian(byte[] b, int at, uint v)
    {
        b[at] = (byte)(v >> 24);
        b[at + 1] = (byte)(v >> 16);
        b[at + 2] = (byte)(v >> 8);
        b[at + 3] = (byte)v;
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        byte[] len = new byte[4];
        BigEndian(len, 0, (uint)data.Length);
        s.Write(len);
        byte[] td = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        s.Write(td);
        byte[] crc = new byte[4];
        BigEndian(crc, 0, Crc32(td));
        s.Write(crc);
    }

    private static uint Crc32(byte[] data)
    {
        uint c = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            c ^= b;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }
        }
        return c ^ 0xFFFFFFFF;
    }

    /// <summary>The script as tested on the laptop (regional v4), with the values filled in by <see cref="Script"/>.</summary>
    public const string Template = """
# version: 0.0.0
# Aquila: per-person prompts for the anime model (latent couple). Each step: denoise with the whole-scene prompt
# and with each person's prompt, join the two people's results with the mask, then blend with the scene result.

var {
    model_path = {model}
    vae_path = {vae}
    mask_path = {mask}
    output_path = {output}

    scene_prompt = {scene}
    a_prompt = {her}
    b_prompt = {him}
    negative_prompt = {negative}

    seed = {seed}
    width = {width}
    height = {height}
    steps = {steps}
    cfg_scale = {cfg}
    region_strength = {strength}
    region_steps = {steps}
    scheduler = "discrete"
}

fn latent_mask(mask, like) {
    shape = tensor::shape(like)
    w = shape[0]
    h = shape[1]
    batch = shape[3]
    resized = tensor::interpolate(image::to_f32(mask), size = [w, h], mode = "bilinear")
    return tensor::broadcast_to(resized, [w, h, 1, batch])
}

fn guided_for(model, text, prompt, neg, w, h, scale) {
    cond = encode_prompt(text, prompt, width = w, height = h)
    pos = predictor(model, cond)
    return cfg(pos, neg, scale = scale)
}

fn region_step(x, i, sigmas, scene, a, b, mask, rng, strength) {
    seg = sigmas[i:i + 2]
    xs = sample(x, seg, predict = scene, method = "euler", rng = rng)
    xa = sample(x, seg, predict = a, method = "euler", rng = rng)
    xb = sample(x, seg, predict = b, method = "euler", rng = rng)
    regional = tensor::lerp(xb, xa, mask)
    return tensor::lerp(xs, regional, strength)
}

fn main() {
    model = load_unet(model_path, family = "sdxl")
    text = load_text_encoder(model_path, family = "sdxl")
    vae = load_vae(vae_path, family = "sdxl", conv_scale = 0.03125)

    base = tensor::zeros(latent_shape(vae, width = width, height = height))
    neg_text = encode_prompt(text, negative_prompt, width = width, height = height)
    neg = predictor(model, {crossattn = neg_text.crossattn, vector = neg_text.vector})

    scene = guided_for(model, text, scene_prompt, neg, width, height, cfg_scale)
    a = guided_for(model, text, a_prompt, neg, width, height, cfg_scale)
    b = guided_for(model, text, b_prompt, neg, width, height, cfg_scale)

    mask = latent_mask(tensor::grayscale(image::load(mask_path), axis = 0), base)
    sigmas = make_sigmas(scene, latent = base, steps = steps, scheduler = scheduler)
    rng = make_rng("cuda", seed = seed)
    start = add_noise(scene, base, tensor::randn_like(base, rng = rng), sigma = sigmas[0])

    idx = tensor::to_list(tensor::arange(0, region_steps))
    latent = fold(idx, start, process = region_step, sigmas = sigmas, scene = scene, a = a, b = b, mask = mask, rng = rng, strength = region_strength)
    image = vae_decode(vae, unet_to_vae_latents(vae, latent))
    image::save(output_path, image)
    return {image = image}
}
""";
}
