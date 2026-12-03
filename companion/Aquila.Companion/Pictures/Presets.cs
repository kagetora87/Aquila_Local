using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AquilaLocal.Companion.Pictures;

/// <summary>The three kinds of preset on the Generate screen.</summary>
public static class PresetKinds
{
    public const string Action = "action";
    public const string Outfit = "outfit";
    public const string Scene = "scene";

    public static readonly IReadOnlyList<string> All = new[] { Action, Outfit, Scene };

    public static bool IsKnown(string kind) => All.Contains(kind);

    public static string Label(string kind) => kind switch
    {
        Action => "Action",
        Outfit => "Outfit",
        _ => "Scene"
    };
}

/// <summary>
/// Who and what style the small choice pictures show (Generate presets and the Create Companion steps):
/// the woman, the man and the art style, in your own words. Kept in Data\presets\tile-style.json.
/// </summary>
public sealed class TileStyle
{
    public const int MaxChars = 300;

    public const string DefaultWoman = "a young adult woman";
    public const string DefaultMan = "a young adult man";
    public const string DefaultArt = "anime illustration, clean line art, soft cel shading";
    public const string DefaultClothes = "simple casual clothes";

    /// <summary>Who's in the pictures (every preset except the men's outfits).</summary>
    public string Woman { get; set; } = DefaultWoman;

    /// <summary>Who's in the men's outfit pictures and the male creator choices.</summary>
    public string Man { get; set; } = DefaultMan;

    /// <summary>How the pictures are drawn.</summary>
    public string Art { get; set; } = DefaultArt;

    /// <summary>What they wear in the action pictures and Create Companion's pictures (outfit presets show their own outfit).</summary>
    public string Clothes { get; set; } = DefaultClothes;

    /// <summary>Which picture model draws them (fast or anime; see <see cref="PictureModels"/>).</summary>
    public string Engine { get; set; } = PictureModels.Fast;

    public bool IsDefault => Woman == DefaultWoman && Man == DefaultMan && Art == DefaultArt && Clothes == DefaultClothes && Engine == PictureModels.Fast;

    /// <summary>The tiles' folder: "anime" for the starting style, else one named after the words, so a change draws them again.</summary>
    public string Folder
    {
        get
        {
            if (IsDefault)
            {
                return "anime";
            }
            byte[] hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Woman + "\n" + Man + "\n" + Art + (Clothes == DefaultClothes ? "" : "\n" + Clothes) + (Engine == PictureModels.Fast ? "" : "\nengine:" + Engine)));
            return "style-" + Convert.ToHexString(hash, 0, 4).ToLowerInvariant();
        }
    }

    /// <summary>The words for the person: the man for men-only choices, else the woman.</summary>
    public string Person(string gender) => Genders.IsMale(gender) ? Man : Woman;

    /// <summary>The art style, starting with a capital, for the front of a prompt.</summary>
    public string ArtLead => Art.Length == 0 ? Art : char.ToUpperInvariant(Art[0]) + Art[1..];

    /// <summary>Tidies the words (trimmed, no full stop at the end) and checks them; fails loud on empty or long ones.</summary>
    public void Validate()
    {
        Woman = Tidy(Woman, "who the women are");
        Man = Tidy(Man, "who the men are");
        Art = Tidy(Art, "the art style");
        Clothes = Tidy(Clothes, "what they wear");
        if (!PictureModels.IsKnown(Engine ?? ""))
        {
            throw new PersonaConfigException($"Unknown picture engine \"{Engine}\" for the small pictures.");
        }
    }

    private static string Tidy(string? text, string what)
    {
        string t = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim().TrimEnd('.').Trim();
        if (t.Length == 0)
        {
            throw new PersonaConfigException("Describe " + what + ".");
        }
        if (t.Length > MaxChars)
        {
            throw new PersonaConfigException("Keep " + what + " under " + MaxChars + " characters.");
        }
        return t;
    }
}

/// <summary>
/// One preset: what it adds to the picture (Prompt), the shot it suits (actions only), what moves in a video
/// (actions only), and who it fits ("" anyone, or "female" / "male" for some outfits).
/// </summary>
public sealed record GenPreset(string Id, string Kind, string Name, string Prompt, string Framing = "", string Motion = "", string For = "", bool Custom = false, string Tile = "")
{
    /// <summary>A built-in preset you changed (its words or its picture's prompt).</summary>
    public bool Edited { get; init; }

    public bool Fits(string gender) => For.Length == 0 || For == gender;
}

/// <summary>A change you made to a built-in preset: removed (Hidden), or new words. Null fields keep the built-in ones.</summary>
public sealed record BuiltInChange(string Id, bool Hidden = false, string? Name = null, string? Prompt = null, string? Framing = null, string? Motion = null, string? Tile = null);

/// <summary>
/// The presets: the built-in ones, plus the ones you add with Custom (Data\presets\presets.json). Each has a
/// small picture (Data\presets\tiles\&lt;id&gt;.png), made once on this computer by the picture engine.
/// </summary>
public sealed class PresetLibrary
{
    public const int MaxNameChars = 40;
    public const int MaxPromptChars = 300;
    public const int MaxCustom = 200;

    /// <summary>Tile pictures are drawn at this size (3:4, multiples of 64) and shown cropped.</summary>
    public static readonly (int Width, int Height) TileSize = (512, 640);

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public PresetLibrary(string root)
    {
        Root = root;
    }

    public string Root { get; }

    public string CustomPath => Path.Combine(Root, "presets.json");

    /// <summary>Your changes to the built-in presets (removed ones, new words).</summary>
    public string ChangesPath => Path.Combine(Root, "builtin-changes.json");

    public string TilesFolder => Path.Combine(Root, "tiles");

    public string StylePath => Path.Combine(Root, "tile-style.json");

    private TileStyle? style;

    /// <summary>Who and what style the small pictures show (read once; the starting style if you haven't changed it).</summary>
    public TileStyle Style
    {
        get
        {
            if (style == null)
            {
                TileStyle loaded = new();
                if (File.Exists(StylePath))
                {
                    try
                    {
                        loaded = JsonSerializer.Deserialize<TileStyle>(File.ReadAllText(StylePath), Json) ?? throw new PersonaConfigException("The picture style file is empty: " + StylePath);
                    }
                    catch (JsonException ex)
                    {
                        throw new PersonaConfigException("The picture style file isn't valid (" + StylePath + "): " + ex.Message, ex);
                    }
                    loaded.Validate();
                }
                style = loaded;
            }
            return style;
        }
    }

    /// <summary>
    /// Saves a new style. Its pictures go in their own folder, so the missing ones are offered again; with
    /// keepPictures the current pictures are copied across first, so only new presets get the new style.
    /// </summary>
    public void SaveStyle(TileStyle next, bool keepPictures = false)
    {
        next.Validate();
        if (keepPictures)
        {
            string from = Path.Combine(TilesFolder, Style.Folder);
            string to = Path.Combine(TilesFolder, next.Folder);
            if (Directory.Exists(from) && !string.Equals(Path.GetFullPath(from), Path.GetFullPath(to), StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(to);
                foreach (string file in Directory.GetFiles(from, "*.png"))
                {
                    string target = Path.Combine(to, Path.GetFileName(file));
                    if (!File.Exists(target))
                    {
                        File.Copy(file, target);
                    }
                }
            }
        }
        Directory.CreateDirectory(Root);
        string temp = StylePath + ".saving";
        File.WriteAllText(temp, JsonSerializer.Serialize(next, Json));
        File.Move(temp, StylePath, overwrite: true);
        style = next;
    }

    /// <summary>Pictures of the person the preset pictures should show (Picture style), so they look the same in each.</summary>
    public string StyleReferencesFolder => Path.Combine(Root, "style-references");

    public const int MaxStyleReferences = 4;

    /// <summary>The style's reference pictures in name order, at most four.</summary>
    public List<string> StyleReferences()
    {
        if (!Directory.Exists(StyleReferencesFolder))
        {
            return new List<string>();
        }
        return Directory.GetFiles(StyleReferencesFolder)
            .Where(f => PictureFiles.ReferenceExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .Take(MaxStyleReferences)
            .ToList();
    }

    /// <summary>Copies a picture in as a style reference. Fails loud on a wrong kind of file or when there are four already.</summary>
    public string AddStyleReference(string source)
    {
        string ext = Path.GetExtension(source).ToLowerInvariant();
        if (!PictureFiles.ReferenceExtensions.Contains(ext))
        {
            throw new PersonaConfigException("Reference pictures must be PNG, JPG or WebP files.");
        }
        if (!File.Exists(source))
        {
            throw new PersonaConfigException("That picture wasn't found: " + source);
        }
        if (StyleReferences().Count >= MaxStyleReferences)
        {
            throw new PersonaConfigException($"Up to {MaxStyleReferences} reference pictures; remove one first.");
        }
        Directory.CreateDirectory(StyleReferencesFolder);
        string name = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ext;
        string target = Path.Combine(StyleReferencesFolder, name);
        for (int n = 2; File.Exists(target); n++)
        {
            target = Path.Combine(StyleReferencesFolder, Path.GetFileNameWithoutExtension(name) + "-" + n + ext);
        }
        File.Copy(source, target);
        return target;
    }

    public void RemoveStyleReference(string path)
    {
        string full = Path.GetFullPath(path);
        if (!full.StartsWith(Path.GetFullPath(StyleReferencesFolder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new PersonaConfigException("That isn't one of the style's reference pictures.");
        }
        if (File.Exists(full))
        {
            File.Delete(full);
        }
    }

    /// <summary>The references a preset's picture uses: the style's, for actions and outfits that show the woman (not scenes, not men's outfits).</summary>
    public IReadOnlyList<string> TileReferences(GenPreset p) =>
        p.Kind == PresetKinds.Scene || p.For == Genders.Male ? Array.Empty<string>() : StyleReferences();

    /// <summary>The job that draws a preset's picture: its prompt in the current style, with the style's references where they fit.</summary>
    public TileJob TileJobFor(GenPreset p)
    {
        IReadOnlyList<string> refs = TileReferences(p);
        string prompt = p.Tile.Trim().Length > 0 ? p.Tile.Trim() : TilePrompt(p, Style);
        return new TileJob(p.Id, p.Name, PicturePrompt.WithReferences(prompt, refs.Count), refs);
    }

    /// <summary>A preset or creator tile, in the current style's folder.</summary>
    public string StyledTilePath(string id) => Path.Combine(TilesFolder, Style.Folder, id + ".png");

    public static readonly IReadOnlyList<GenPreset> BuiltIn = new List<GenPreset>
    {
        // Actions: what they're doing, the shot that suits it, and how it moves in a video.
        new("action-smile", PresetKinds.Action, "Smiling", "smiling warmly at the camera", "portrait", "smiles softly, blinks and tilts the head a little"),
        new("action-laugh", PresetKinds.Action, "Laughing", "laughing happily, eyes crinkled", "half body", "laughs, shoulders shaking gently, then smiles"),
        new("action-wave", PresetKinds.Action, "Waving hello", "waving hello with one hand, friendly smile", "half body", "waves hello with one hand and smiles"),
        new("action-kiss", PresetKinds.Action, "Blowing a kiss", "blowing a kiss toward the camera", "portrait", "blows a kiss toward the camera and smiles"),
        new("action-selfie", PresetKinds.Action, "Taking a selfie", "taking a selfie with a phone held at arm's length", "portrait", "holds up the phone, adjusts the angle and smiles"),
        new("action-coffee", PresetKinds.Action, "Drinking coffee", "holding a warm mug of coffee with both hands, taking a sip", "half body", "lifts the mug, takes a sip and lowers it with a content sigh"),
        new("action-read", PresetKinds.Action, "Reading", "reading a book, absorbed in it", "half body", "turns a page slowly, eyes following the lines"),
        new("action-cook", PresetKinds.Action, "Cooking", "cooking at a stove, stirring a pan", "half body", "stirs the pan and tastes from a wooden spoon"),
        new("action-guitar", PresetKinds.Action, "Playing guitar", "playing an acoustic guitar", "half body", "strums the guitar, fingers moving on the strings"),
        new("action-walk", PresetKinds.Action, "Walking", "walking toward the camera, relaxed stride", "full body", "walks toward the camera with a relaxed stride"),
        new("action-dance", PresetKinds.Action, "Dancing", "dancing freely, mid-spin, joyful", "full body", "dances and spins, hair and clothes swaying"),
        new("action-sit", PresetKinds.Action, "Sitting relaxed", "sitting relaxed with legs crossed", "full body", "shifts comfortably and glances toward the camera"),
        new("action-stretch", PresetKinds.Action, "Stretching", "stretching both arms overhead, eyes closed", "full body", "stretches both arms overhead and relaxes"),
        new("action-lie", PresetKinds.Action, "Daydreaming", "lying back, daydreaming, gazing upward", "full body", "breathes slowly, smiles faintly, eyes drifting"),
        new("action-shoulder", PresetKinds.Action, "Over the shoulder", "looking back over the shoulder at the camera", "half body", "turns the head to look back over the shoulder"),
        new("action-sleep", PresetKinds.Action, "Sleeping", "sleeping peacefully, head on a pillow", "half body", "breathes slowly in deep sleep"),

        // Outfits.
        new("outfit-jeans", PresetKinds.Outfit, "Jeans & T-shirt", "a plain white T-shirt and blue jeans"),
        new("outfit-sweater", PresetKinds.Outfit, "Cozy sweater", "an oversized cream knit sweater"),
        new("outfit-hoodie", PresetKinds.Outfit, "Hoodie", "a soft grey hoodie and joggers"),
        new("outfit-leather", PresetKinds.Outfit, "Leather jacket", "a black leather jacket over a dark top, dark jeans and boots"),
        new("outfit-suit", PresetKinds.Outfit, "Business suit", "a tailored navy business suit"),
        new("outfit-sport", PresetKinds.Outfit, "Workout clothes", "athletic workout clothes and running shoes"),
        new("outfit-pajamas", PresetKinds.Outfit, "Pajamas", "soft flannel pajamas"),
        new("outfit-winter", PresetKinds.Outfit, "Winter coat", "a warm wool winter coat, knit scarf and gloves"),
        new("outfit-rain", PresetKinds.Outfit, "Raincoat", "a yellow raincoat and rubber boots"),
        new("outfit-swim", PresetKinds.Outfit, "Swimwear", "swimwear for a day at the beach"),
        new("outfit-yukata", PresetKinds.Outfit, "Yukata", "a patterned summer yukata with an obi sash"),
        new("outfit-summer", PresetKinds.Outfit, "Summer dress", "a light floral summer dress", For: Genders.Female),
        new("outfit-gown", PresetKinds.Outfit, "Evening gown", "an elegant floor-length evening gown", For: Genders.Female),
        new("outfit-shirt", PresetKinds.Outfit, "Linen shirt", "a relaxed linen shirt with rolled sleeves and chinos", For: Genders.Male),
        new("outfit-tux", PresetKinds.Outfit, "Tuxedo", "a classic black tuxedo with a bow tie", For: Genders.Male),

        // Scenes.
        new("scene-living", PresetKinds.Scene, "Cozy living room", "a cozy living room with warm lamps, a soft sofa and plants"),
        new("scene-cafe", PresetKinds.Scene, "Coffee shop", "a sunny coffee shop with wooden tables and big windows"),
        new("scene-kitchen", PresetKinds.Scene, "Kitchen", "a bright home kitchen in the morning"),
        new("scene-bedroom", PresetKinds.Scene, "Bedroom, morning", "a calm bedroom in soft morning light through the curtains"),
        new("scene-library", PresetKinds.Scene, "Library", "a quiet old library with tall wooden shelves"),
        new("scene-beach", PresetKinds.Scene, "Beach at sunset", "a sandy beach at golden sunset, gentle waves"),
        new("scene-park", PresetKinds.Scene, "Autumn park", "a park in autumn with golden trees and fallen leaves"),
        new("scene-city", PresetKinds.Scene, "City at night", "a city street at night with neon signs and wet pavement"),
        new("scene-rooftop", PresetKinds.Scene, "Rooftop at dusk", "a rooftop terrace at dusk with string lights and a skyline"),
        new("scene-lake", PresetKinds.Scene, "Mountain lake", "a clear mountain lake with pine trees and peaks"),
        new("scene-snow", PresetKinds.Scene, "Snowy forest", "a snowy forest with soft falling snow"),
        new("scene-garden", PresetKinds.Scene, "Japanese garden", "a Japanese garden with a koi pond and maple trees"),
        new("scene-dinner", PresetKinds.Scene, "Candlelit dinner", "a candlelit restaurant table for two"),
        new("scene-studio", PresetKinds.Scene, "Photo studio", "a photo studio with a plain backdrop and soft lighting"),
    };

    /// <summary>Built-in presets first (as you changed them, without the ones you removed), then your own; one kind, or all with kind null.</summary>
    public List<GenPreset> Load(string? kind = null)
    {
        Dictionary<string, BuiltInChange> changes = LoadChanges().ToDictionary(c => c.Id);
        List<GenPreset> all = BuiltIn
            .Where(p => !(changes.TryGetValue(p.Id, out BuiltInChange? c) && c.Hidden))
            .Select(p => changes.TryGetValue(p.Id, out BuiltInChange? c) ? Apply(p, c) : p)
            .Concat(LoadCustom()).ToList();
        return kind == null ? all : all.Where(p => p.Kind == kind).ToList();
    }

    private static GenPreset Apply(GenPreset p, BuiltInChange c) => p with
    {
        Name = c.Name ?? p.Name,
        Prompt = c.Prompt ?? p.Prompt,
        Framing = c.Framing ?? p.Framing,
        Motion = c.Motion ?? p.Motion,
        Tile = c.Tile ?? p.Tile,
        Edited = c.Name != null || c.Prompt != null || c.Framing != null || c.Motion != null || c.Tile != null
    };

    public List<BuiltInChange> LoadChanges()
    {
        if (!File.Exists(ChangesPath))
        {
            return new List<BuiltInChange>();
        }
        try
        {
            return (JsonSerializer.Deserialize<List<BuiltInChange>>(File.ReadAllText(ChangesPath), Json) ?? new List<BuiltInChange>())
                .Where(c => BuiltIn.Any(p => p.Id == c.Id)).GroupBy(c => c.Id).Select(g => g.Last()).ToList();
        }
        catch (JsonException ex)
        {
            throw new PersonaConfigException($"Your changes to the built-in presets aren't valid JSON ({ChangesPath}, line {ex.LineNumber + 1}): {ex.Message}", ex);
        }
    }

    private void SaveChanges(List<BuiltInChange> changes)
    {
        Directory.CreateDirectory(Root);
        string temp = ChangesPath + ".saving";
        File.WriteAllText(temp, JsonSerializer.Serialize(changes, Json));
        File.Move(temp, ChangesPath, overwrite: true);
    }

    /// <summary>The built-in presets you removed, so they can be brought back.</summary>
    public List<GenPreset> Removed(string? kind = null)
    {
        HashSet<string> hidden = LoadChanges().Where(c => c.Hidden).Select(c => c.Id).ToHashSet();
        return BuiltIn.Where(p => hidden.Contains(p.Id) && (kind == null || p.Kind == kind)).ToList();
    }

    /// <summary>Brings back built-in presets you removed (keeping any words you changed).</summary>
    public void Restore(IEnumerable<string> ids)
    {
        HashSet<string> back = ids.ToHashSet();
        List<BuiltInChange> changes = LoadChanges().Select(c => back.Contains(c.Id) ? c with { Hidden = false } : c).ToList();
        SaveChanges(changes.Where(c => c.Hidden || c.Name != null || c.Prompt != null || c.Framing != null || c.Motion != null || c.Tile != null).ToList());
    }

    /// <summary>
    /// Changes a preset's words and its picture's prompt (tile: "" means written from the description). A built-in
    /// one keeps only what differs from the original, so "back to how it came" is just its original words.
    /// Returns the preset as it is now.
    /// </summary>
    public GenPreset Update(string id, string name, string prompt, string framing = "", string motion = "", string tile = "")
    {
        GenPreset existing = Find(id) ?? throw new PersonaConfigException("That preset wasn't found.");
        (name, prompt, tile) = Check(existing.Kind, name, prompt, tile);
        if (framing.Length > 0 && !PictureRequest.Framings.Contains(framing))
        {
            framing = "";
        }
        if (existing.Kind != PresetKinds.Action)
        {
            framing = "";
            motion = "";
        }
        motion = Regex.Replace(motion ?? "", @"\s+", " ").Trim();
        if (motion.Length > VideoRequest.MaxMotionChars)
        {
            motion = motion[..VideoRequest.MaxMotionChars];
        }
        string n = name;
        if (Load(existing.Kind).Any(p => p.Id != id && p.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
        {
            throw new PersonaConfigException($"There's already a {PresetKinds.Label(existing.Kind).ToLowerInvariant()} called \"{name}\".");
        }
        GenPreset? original = BuiltIn.FirstOrDefault(p => p.Id == id);
        if (original == null)
        {
            List<GenPreset> custom = LoadCustom();
            int at = custom.FindIndex(p => p.Id == id);
            if (at < 0)
            {
                throw new PersonaConfigException("That preset wasn't found.");
            }
            custom[at] = custom[at] with { Name = name, Prompt = prompt, Framing = framing, Motion = motion, Tile = tile };
            Save(custom);
            return custom[at];
        }
        BuiltInChange change = new(id, false,
            name == original.Name ? null : name,
            prompt == original.Prompt ? null : prompt,
            framing == original.Framing ? null : framing,
            motion == original.Motion ? null : motion,
            tile == original.Tile ? null : tile);
        List<BuiltInChange> changes = LoadChanges().Where(c => c.Id != id).ToList();
        if (change.Name != null || change.Prompt != null || change.Framing != null || change.Motion != null || change.Tile != null)
        {
            changes.Add(change);
        }
        SaveChanges(changes);
        return Find(id)!;
    }

    private static (string Name, string Prompt, string Tile) Check(string kind, string? name, string? prompt, string? tile)
    {
        name = Regex.Replace(name ?? "", @"\s+", " ").Trim();
        prompt = Regex.Replace(prompt ?? "", @"\s+", " ").Trim();
        tile = Regex.Replace(tile ?? "", @"\s+", " ").Trim();
        if (name.Length == 0)
        {
            throw new PersonaConfigException("Give the preset a short name.");
        }
        if (name.Length > MaxNameChars)
        {
            throw new PersonaConfigException($"Keep the name under {MaxNameChars} characters.");
        }
        if (prompt.Length == 0)
        {
            throw new PersonaConfigException("Describe what the preset should show.");
        }
        if (prompt.Length > MaxPromptChars)
        {
            throw new PersonaConfigException($"Keep the description under {MaxPromptChars} characters.");
        }
        if (tile.Length > MaxTilePromptChars)
        {
            throw new PersonaConfigException($"Keep the picture's prompt under {MaxTilePromptChars} characters.");
        }
        return (name, prompt, tile);
    }

    public const int MaxTilePromptChars = 1200;

    public GenPreset? Find(string id) => id.Length == 0 ? null : Load().FirstOrDefault(p => p.Id == id);

    public List<GenPreset> LoadCustom()
    {
        if (!File.Exists(CustomPath))
        {
            return new List<GenPreset>();
        }
        List<GenPreset>? list;
        try
        {
            list = JsonSerializer.Deserialize<List<GenPreset>>(File.ReadAllText(CustomPath), Json);
        }
        catch (JsonException ex)
        {
            throw new PersonaConfigException($"Your presets file isn't valid JSON ({CustomPath}, line {ex.LineNumber + 1}): {ex.Message}", ex);
        }
        return (list ?? new List<GenPreset>()).Select(p => p with { Custom = true }).ToList();
    }

    /// <summary>Adds one of your own presets ("Custom"). Returns it; its tile is drawn separately.</summary>
    public GenPreset AddCustom(string kind, string name, string prompt, string framing = "", string motion = "", string tile = "")
    {
        if (!PresetKinds.IsKnown(kind))
        {
            throw new PersonaConfigException($"\"{kind}\" isn't a kind of preset.");
        }
        (name, prompt, tile) = Check(kind, name, prompt, tile);
        if (framing.Length > 0 && !PictureRequest.Framings.Contains(framing))
        {
            framing = "";
        }
        List<GenPreset> custom = LoadCustom();
        if (custom.Count >= MaxCustom)
        {
            throw new PersonaConfigException($"You already have {MaxCustom} presets of your own. Remove one first.");
        }
        if (Load(kind).Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new PersonaConfigException($"There's already a {PresetKinds.Label(kind).ToLowerInvariant()} called \"{name}\".");
        }
        string slug = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (slug.Length == 0)
        {
            slug = "preset";
        }
        if (slug.Length > 24)
        {
            slug = slug[..24].Trim('-');
        }
        string id = $"custom-{kind}-{slug}";
        for (int n = 2; Load().Any(p => p.Id == id); n++)
        {
            id = $"custom-{kind}-{slug}-{n}";
        }
        GenPreset added = new(id, kind, name, prompt, kind == PresetKinds.Action ? framing : "", kind == PresetKinds.Action ? motion.Trim() : "", "", true, tile);
        custom.Add(added);
        Save(custom);
        return added;
    }

    /// <summary>Removes one of your own presets and its tile; a built-in one is put away (it can be brought back).</summary>
    public void Remove(string id)
    {
        if (BuiltIn.Any(p => p.Id == id))
        {
            List<BuiltInChange> changes = LoadChanges();
            BuiltInChange current = changes.FirstOrDefault(c => c.Id == id) ?? new BuiltInChange(id);
            changes.RemoveAll(c => c.Id == id);
            changes.Add(current with { Hidden = true });
            SaveChanges(changes);
            return;
        }
        List<GenPreset> custom = LoadCustom();
        if (custom.RemoveAll(p => p.Id == id) == 0)
        {
            throw new PersonaConfigException("That preset wasn't found.");
        }
        Save(custom);
        string tile = StyledTilePath(id);
        if (File.Exists(tile))
        {
            File.Delete(tile);
        }
    }

    private void Save(List<GenPreset> custom)
    {
        Directory.CreateDirectory(Root);
        string temp = CustomPath + ".saving";
        File.WriteAllText(temp, JsonSerializer.Serialize(custom.Select(p => p with { Custom = false, Edited = false }).ToList(), Json));
        File.Move(temp, CustomPath, overwrite: true);
    }

    /// <summary>Presets whose small picture hasn't been made yet.</summary>
    public List<GenPreset> MissingTiles() => Load().Where(p => !File.Exists(StyledTilePath(p.Id))).ToList();

    /// <summary>
    /// The prompt for a preset's small picture: an adult model in casual clothes doing the action, a model
    /// wearing the outfit on a plain backdrop, or the place itself with nobody in it.
    /// </summary>
    public static string TilePrompt(GenPreset p, TileStyle? style = null)
    {
        // The woman unless the preset is for men only: a vague "young adult" let the picture model pick a man.
        TileStyle s = style ?? new TileStyle();
        string person = s.Person(p.For);
        return p.Kind switch
        {
            PresetKinds.Action => $"{s.ArtLead}. {Capital(person)}, wearing {s.Clothes}, {p.Prompt}. Soft light, simple softly blurred background, centered.",
            // The anime engine reads tags: the outfit first (what the picture is for), then who, then the shot and the style last.
            // A plain grey backdrop and "even light" made flat, simple drawings there, so it gets soft light and a blurred background.
            PresetKinds.Outfit when PictureModels.UsesTags(s.Engine) =>
                $"{(Genders.IsMale(p.For) ? "1boy" : "1girl")}, solo, adult, {p.Prompt.Trim().TrimEnd('.')}, {person.Trim().TrimEnd('.')}, standing, full body, looking at viewer, soft lighting, blurred background, {s.Art.Trim().TrimEnd('.')}",
            PresetKinds.Outfit => $"{s.ArtLead}. {Capital(person)} wearing {p.Prompt}, full body, standing, plain light grey background, even light.",
            _ => $"{s.ArtLead}. {Capital(p.Prompt)}. No people. Atmospheric wide view, soft light, detailed."
        };
    }

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}

/// <summary>What you picked on the Generate screen: a companion, up to one preset of each kind, extra details and a shot.</summary>
public sealed record GenerateRecipe(GenPreset? Action, GenPreset? Outfit, GenPreset? Scene, string Extra, string Framing = "")
{
    public const int MaxExtraChars = 800;

    /// <summary>The shot: the one you chose, or the action's, or half body.</summary>
    public string Shot => Framing.Length > 0 && PictureRequest.Framings.Contains(Framing) ? Framing : (Action?.Framing.Length > 0 ? Action.Framing : "half body");

    public bool IsEmpty => Action == null && Outfit == null && Scene == null && Extra.Trim().Length == 0;

    private static readonly System.Text.RegularExpressions.Regex ClothesWords = new(
        @"\b(nude|naked|nudity|topless|bottomless|undressed|unclothed|strip(ped|ping)?|no clothes|wearing|dressed|outfit|lingerie|underwear|bra|panties|bikini|swimsuit|swimwear|dress|skirt|shirt|blouse|sweater|hoodie|jeans|pants|shorts|robe|towel|uniform|costume|pajamas|nightgown|kimono|coat|jacket)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>The action or the extra details already say what they wear (or that they're nude), so their usual outfit is left out.</summary>
    public bool NamesClothes => Outfit != null || ClothesWords.IsMatch((Action?.Prompt ?? "") + " " + Extra);

    /// <summary>The picture request in words, for the prompt writer: who, doing what, wearing what, where, and anything extra.</summary>
    public string Describe(string name, string gender)
    {
        string subject = Genders.Subject(gender);
        StringBuilder sb = new();
        sb.Append(name).Append(", an adult");
        sb.Append(Action != null ? ", " + Action.Prompt : ", looking natural and relaxed").Append('.');
        if (Outfit != null)
        {
            sb.Append(' ').Append(Capital(subject)).Append(" is wearing ").Append(Outfit.Prompt).Append(" (instead of ").Append(Genders.Possessive(gender)).Append(" usual outfit).");
        }
        if (Scene != null)
        {
            sb.Append(" Setting: ").Append(Scene.Prompt).Append('.');
        }
        string extra = Extra.Trim();
        if (extra.Length > 0)
        {
            sb.Append(" Also (follow this exactly; it wins over anything above, clothing included): ").Append((extra.Length > MaxExtraChars ? extra[..MaxExtraChars] : extra).TrimEnd());
            if (!".!?".Contains(sb[^1]))
            {
                sb.Append('.');
            }
        }
        return sb.ToString();
    }

    public PictureRequest Request(string name, string gender) => new(Describe(name, gender), true, Shot);

    /// <summary>
    /// The image prompt written directly, for when the chat model isn't loaded to write one: their appearance,
    /// then the request. The appearance should leave out their usual outfit when an outfit was picked.
    /// </summary>
    public string DirectPrompt(string name, string gender, string appearance)
    {
        string prompt = "Picture of " + Describe(name, gender) + " Appearance: " + appearance.Trim().TrimEnd('.') + ". Framing: " + Shot + ". Soft natural light, detailed.";
        return prompt.Length > PicturePrompt.MaxPromptChars ? prompt[..PicturePrompt.MaxPromptChars] : prompt;
    }

    /// <summary>What moves in a video: what you typed, or the action's motion, or a gentle default.</summary>
    public string Motion(string typed)
    {
        string m = typed.Trim();
        if (m.Length > 0)
        {
            return m.Length > VideoRequest.MaxMotionChars ? m[..VideoRequest.MaxMotionChars] : m;
        }
        return Action?.Motion.Length > 0 ? Action.Motion : "breathes and blinks naturally, a slight smile, gentle natural movement";
    }

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}

/// <summary>Their appearance in words, from their persona file, for companions whose card isn't set up yet.</summary>
public static class SeedCaption
{
    public static string For(string name, AppearanceSeed seed, bool withOutfit)
    {
        List<string> parts = seed.Traits.Where(t => t.Text.Trim().Length > 0).Select(t => t.Name.Trim() + ": " + t.Text.Trim().TrimEnd('.')).ToList();
        if (withOutfit && seed.Wardrobe.Outfit.Trim().Length > 0)
        {
            parts.Add("wearing " + ContextInjector.WardrobeText(seed.Wardrobe));
        }
        if (seed.IdentityAnchor.Trim().Length > 0)
        {
            parts.Add("always visible: " + seed.IdentityAnchor.Trim());
        }
        return parts.Count == 0 ? name : name + ", " + string.Join(", ", parts);
    }

    /// <summary>Their appearance card in words; without their current outfit when another outfit was picked.</summary>
    public static string ForCard(string name, AppearanceCard card, bool withOutfit)
    {
        if (withOutfit)
        {
            return AppearanceCaption.For(name, card);
        }
        if (card.Traits.Count == 0 || card.IdentityAnchor.Trim().Length == 0)
        {
            throw new AppearanceCardUnavailableException(card.PersonaId, "the card is incomplete, so no caption can be made.");
        }
        return name.Trim() + ", " + string.Join(", ", card.Traits.Select(t => t.Name.Trim() + ": " + t.Text.Trim().TrimEnd('.'))) + ". Identity anchor, always visible: " + card.IdentityAnchor.Trim();
    }
}
