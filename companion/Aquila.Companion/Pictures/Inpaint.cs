namespace AquilaLocal.Companion.Pictures;

/// <summary>
/// Brush edits (inpainting): you paint over part of a picture and say what it should become; the engine redraws
/// only that part, starting from the picture itself. All three picture models can do it, because the engine blends
/// the painted area into the untouched rest at every step. Afterwards the new pixels are laid back onto the
/// original with a soft edge, so everything you didn't paint stays exactly as it was.
/// </summary>
public static class Inpaint
{
    /// <summary>Light touch-ups sit near 0.35, full redraws of the painted area at 1.</summary>
    public const double MinStrength = 0.2;

    public const double DefaultStrength = 0.85;

    /// <summary>How the painted area's soft edge spreads, as a share of the picture's shorter side.</summary>
    public const double FeatherShare = 0.012;

    /// <summary>
    /// The size to draw an edit at: the picture's shape, about one megapixel (what all three models draw best at),
    /// in steps of 64, 512 to 2048 a side. Pictures already between 0.8 and 1.7 megapixels keep their size.
    /// </summary>
    public static (int Width, int Height) DrawSize(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new PersonaConfigException("That picture has no size.");
        }
        long area = (long)width * height;
        double scale = area >= 800_000 && area <= 1_700_000 ? 1.0 : Math.Sqrt(1_048_576.0 / area);
        int w = Round64(width * scale);
        int h = Round64(height * scale);
        // Very long, thin pictures: clamping one side changes the shape a little, which the final fit puts back.
        return (w, h);
    }

    private static int Round64(double v) => Math.Clamp((int)Math.Round(v / 64.0) * 64, 512, 2048);

    /// <summary>How much of the mask (one byte per pixel, 0 = keep) is painted, 0 to 1.</summary>
    public static double PaintedShare(byte[] mask)
    {
        if (mask.Length == 0)
        {
            return 0;
        }
        long n = 0;
        foreach (byte b in mask)
        {
            if (b >= 128)
            {
                n++;
            }
        }
        return (double)n / mask.Length;
    }

    /// <summary>
    /// The blend weights for laying the new picture onto the old: the painted area fully, fading out over
    /// <paramref name="radius"/> pixels beyond its edge (a blur of the mask, doubled so the inside stays solid).
    /// </summary>
    public static byte[] Soften(byte[] mask, int width, int height, int radius)
    {
        if (mask.Length != width * height)
        {
            throw new ArgumentException("The mask doesn't match the picture's size.");
        }
        if (radius <= 0)
        {
            return (byte[])mask.Clone();
        }
        // Grow the mask by half the radius first, so the fade straddles just beyond what was painted, then blur
        // twice (two box blurs are close to a smooth one).
        byte[] grown = GrowOnly(mask, width, height, radius / 2);
        float[] a = new float[grown.Length];
        for (int i = 0; i < a.Length; i++)
        {
            a[i] = grown[i] / 255f;
        }
        int r = Math.Max(1, radius / 2);
        for (int pass = 0; pass < 2; pass++)
        {
            a = BlurRows(a, width, height, r);
            a = BlurColumns(a, width, height, r);
        }
        byte[] result = new byte[a.Length];
        for (int i = 0; i < a.Length; i++)
        {
            // Everything painted stays fully new, however the blur thinned it.
            float v = mask[i] >= 128 ? 1f : Math.Min(1f, a[i]);
            result[i] = (byte)Math.Round(v * 255f);
        }
        return result;
    }

    /// <summary>Lays the new picture onto the original (both BGRA, same size) with the blend weights from <see cref="Soften"/>.</summary>
    public static byte[] Composite(byte[] original, byte[] redrawn, byte[] weights)
    {
        if (original.Length != redrawn.Length || original.Length != weights.Length * 4)
        {
            throw new ArgumentException("The pictures and the mask don't match in size.");
        }
        byte[] result = new byte[original.Length];
        for (int p = 0; p < weights.Length; p++)
        {
            int w = weights[p];
            int i = p * 4;
            if (w == 0)
            {
                result[i] = original[i];
                result[i + 1] = original[i + 1];
                result[i + 2] = original[i + 2];
            }
            else
            {
                for (int c = 0; c < 3; c++)
                {
                    result[i + c] = (byte)((original[i + c] * (255 - w) + redrawn[i + c] * w + 127) / 255);
                }
            }
            result[i + 3] = original[i + 3];
        }
        return result;
    }

    /// <summary>
    /// The prompt for a model that sees the picture as a reference (Klein, Qwen): an edit instruction, which is how
    /// those models are trained to change one thing and keep the rest.
    /// </summary>
    public static string EditInstruction(string change)
    {
        string c = (change ?? "").Trim().TrimEnd('.');
        if (c.Length == 0)
        {
            throw new PersonaConfigException("Say what the painted area should become.");
        }
        return "Edit the reference picture: " + c + ". Change only that, in the painted area, and keep everything else exactly as it is: the same people, faces, hair, bodies, clothes, pose, background, lighting and art style. Blend the change in seamlessly.";
    }

    /// <summary>
    /// The prompt for a picture with no saved prompt, for a model that reads tags or descriptions without seeing the
    /// picture (the anime model): what it should become, plus what's kept.
    /// </summary>
    public static string Describe(string change, string original)
    {
        string c = (change ?? "").Trim();
        string o = (original ?? "").Trim();
        if (c.Length == 0)
        {
            throw new PersonaConfigException("Say what the painted area should become.");
        }
        return o.Length == 0 ? c : o.TrimEnd(',', ' ') + ", " + c;
    }

    /// <summary>Grows the white of a mask by radius pixels (a square grow: rows, then columns).</summary>
    private static byte[] GrowOnly(byte[] mask, int width, int height, int radius)
    {
        byte[] rows = new byte[mask.Length];
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            int lastOn = int.MinValue / 2;
            for (int x = 0; x < width; x++)
            {
                if (mask[row + x] >= 128) lastOn = x;
                if (x - lastOn <= radius) rows[row + x] = 255;
            }
            lastOn = int.MaxValue / 2;
            for (int x = width - 1; x >= 0; x--)
            {
                if (mask[row + x] >= 128) lastOn = x;
                if (lastOn - x <= radius) rows[row + x] = 255;
            }
        }
        byte[] grown = new byte[mask.Length];
        for (int x = 0; x < width; x++)
        {
            int lastOn = int.MinValue / 2;
            for (int y = 0; y < height; y++)
            {
                if (rows[y * width + x] == 255) lastOn = y;
                if (y - lastOn <= radius) grown[y * width + x] = 255;
            }
            lastOn = int.MaxValue / 2;
            for (int y = height - 1; y >= 0; y--)
            {
                if (rows[y * width + x] == 255) lastOn = y;
                if (lastOn - y <= radius) grown[y * width + x] = 255;
            }
        }
        return grown;
    }

    private static float[] BlurRows(float[] a, int width, int height, int r)
    {
        float[] o = new float[a.Length];
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            float sum = 0;
            int count = 0;
            for (int x = -r; x < width + r; x++)
            {
                int add = x + r;
                if (add < width && add >= 0)
                {
                    sum += a[row + add];
                    count++;
                }
                if (x >= 0 && x < width)
                {
                    o[row + x] = count > 0 ? sum / count : 0;
                }
                int drop = x - r;
                if (drop >= 0 && drop < width)
                {
                    sum -= a[row + drop];
                    count--;
                }
            }
        }
        return o;
    }

    private static float[] BlurColumns(float[] a, int width, int height, int r)
    {
        float[] o = new float[a.Length];
        for (int x = 0; x < width; x++)
        {
            float sum = 0;
            int count = 0;
            for (int y = -r; y < height + r; y++)
            {
                int add = y + r;
                if (add < height && add >= 0)
                {
                    sum += a[add * width + x];
                    count++;
                }
                if (y >= 0 && y < height)
                {
                    o[y * width + x] = count > 0 ? sum / count : 0;
                }
                int drop = y - r;
                if (drop >= 0 && drop < height)
                {
                    sum -= a[drop * width + x];
                    count--;
                }
            }
        }
        return o;
    }
}
