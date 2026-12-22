using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RefOverlay;

public enum LineArtMode
{
    Off,
    /// <summary>For drawings on white paper: the paper turns transparent, everything else stays.</summary>
    RemoveWhite,
    /// <summary>For colour pictures and photos: only lines and edges stay, flat areas turn transparent.</summary>
    ExtractLines,
}

public enum LineColor { Original, Black, Blue, Red, Green, White }

/// <summary>
/// Turns one picture into see-through line art. Working out where the ink is happens once, in the
/// constructor; Render only maps that to opacity and colour, so the strength slider stays quick.
/// </summary>
internal sealed class LineArt
{
    readonly BitmapSource _source;
    readonly int _width, _height;
    readonly byte[] _ink; // per pixel: 0 = background, 255 = solid line

    public LineArtMode Mode { get; }

    public LineArt(BitmapSource source, LineArtMode mode)
    {
        _source = source;
        Mode = mode;
        _width = source.PixelWidth;
        _height = source.PixelHeight;

        byte[] pixels = ReadOnWhite();
        _ink = mode == LineArtMode.ExtractLines ? FindLines(pixels) : FindNonWhite(pixels);
    }

    public bool IsFor(BitmapSource source, LineArtMode mode) => ReferenceEquals(source, _source) && mode == Mode;

    /// <param name="color">Line colour, or Original to keep the picture's own colours.</param>
    /// <param name="strength">0 = only the darkest lines, 1 = every faint trace.</param>
    public BitmapSource Render(LineColor color, double strength)
    {
        byte[] opacity = OpacityCurve(strength);
        byte[]? pixels = color == LineColor.Original ? ReadOnWhite() : null;
        var tint = ColorOf(color);
        var output = new byte[_width * _height * 4];

        Parallel.For(0, _height, y =>
        {
            for (int i = y * _width, end = i + _width; i < end; i++)
            {
                int a = opacity[_ink[i]];
                if (a == 0) continue;
                int o = i * 4;
                output[o + 3] = (byte)a;

                // Premultiplied colour, which is what WPF blends and scales with.
                if (pixels == null)
                {
                    output[o] = (byte)(tint.B * a / 255);
                    output[o + 1] = (byte)(tint.G * a / 255);
                    output[o + 2] = (byte)(tint.R * a / 255);
                }
                else if (Mode == LineArtMode.RemoveWhite)
                {
                    // Take the white paper back out of the colour, so soft edges don't keep a pale fringe.
                    for (int c = 0; c < 3; c++)
                        output[o + c] = (byte)Math.Clamp(pixels[o + c] - (255 - a), 0, a);
                }
                else
                {
                    for (int c = 0; c < 3; c++)
                        output[o + c] = (byte)(pixels[o + c] * a / 255);
                }
            }
        });

        var result = BitmapSource.Create(_width, _height, 96, 96, PixelFormats.Pbgra32, null, output, _width * 4);
        result.Freeze();
        return result;
    }

    public static Color ColorOf(LineColor color) => color switch
    {
        LineColor.Blue => Color.FromRgb(0x1E, 0x88, 0xFF),
        LineColor.Red => Color.FromRgb(0xE5, 0x39, 0x35),
        LineColor.Green => Color.FromRgb(0x12, 0xA1, 0x50),
        LineColor.White => Colors.White,
        _ => Colors.Black,
    };

    /// <summary>Ink → opacity: a soft step whose start and width both shrink as strength goes up.</summary>
    static byte[] OpacityCurve(double strength)
    {
        strength = Math.Clamp(strength, 0, 1);
        double start = 0.01 + 0.25 * (1 - strength) * (1 - strength);
        double width = 0.75 - 0.63 * strength;
        var curve = new byte[256];
        for (int i = 1; i < 256; i++)
            curve[i] = (byte)Math.Round(255 * Math.Clamp((i / 255.0 - start) / width, 0, 1));
        return curve;
    }

    /// <summary>BGRA pixels with any transparency flattened onto white.</summary>
    byte[] ReadOnWhite()
    {
        var bgra = new FormatConvertedBitmap(_source, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[_width * _height * 4];
        bgra.CopyPixels(pixels, _width * 4, 0);

        Parallel.For(0, _height, y =>
        {
            for (int o = y * _width * 4, end = o + _width * 4; o < end; o += 4)
            {
                int a = pixels[o + 3];
                if (a == 255) continue;
                for (int c = 0; c < 3; c++)
                    pixels[o + c] = (byte)((pixels[o + c] * a + 255 * (255 - a)) / 255);
                pixels[o + 3] = 255;
            }
        });
        return pixels;
    }

    /// <summary>How far each pixel is from the paper colour.</summary>
    byte[] FindNonWhite(byte[] pixels)
    {
        // The weakest channel, not brightness: pure yellow is almost as bright as white but is not paper.
        var weakest = new byte[_width * _height];
        Parallel.For(0, _height, y =>
        {
            for (int i = y * _width, end = i + _width; i < end; i++)
                weakest[i] = Math.Min(pixels[i * 4], Math.Min(pixels[i * 4 + 1], pixels[i * 4 + 2]));
        });

        // Scans and photos of paper are rarely pure white: treat the common bright tone as white.
        var histogram = new int[256];
        foreach (byte v in weakest) histogram[v]++;
        long brighter = 0, tenth = weakest.Length / 10;
        int paper = 255;
        while (paper > 200 && (brighter += histogram[paper]) < tenth) paper--;

        for (int i = 0; i < weakest.Length; i++)
            weakest[i] = (byte)(255 - Math.Min(255, weakest[i] * 255 / paper));
        return weakest;
    }

    /// <summary>
    /// How much darker each pixel is than the brightest spot right next to it. Flat areas of any colour
    /// give 0; a line gives its full contrast, and so does the edge between a light and a dark area.
    /// </summary>
    byte[] FindLines(byte[] pixels)
    {
        var light = new byte[_width * _height];
        Parallel.For(0, _height, y =>
        {
            for (int i = y * _width, end = i + _width; i < end; i++)
                light[i] = (byte)((pixels[i * 4] * 29 + pixels[i * 4 + 1] * 150 + pixels[i * 4 + 2] * 77) >> 8);
        });
        light = Soften(light);

        // Look a little further in bigger pictures, where lines are more pixels wide.
        int reach = Math.Clamp((int)Math.Round(Math.Min(_width, _height) / 450.0), 1, 12);
        byte[] nearby = Brightest(light, reach);

        const int darkBias = 24; // keeps noise in near-black areas from counting as lines
        var ink = new byte[light.Length];
        Parallel.For(0, _height, y =>
        {
            for (int i = y * _width, end = i + _width; i < end; i++)
                ink[i] = (byte)((nearby[i] - light[i]) * 255 / (nearby[i] + darkBias));
        });
        return ink;
    }

    /// <summary>3×3 smoothing (1-2-1 both ways), enough to calm JPEG and camera noise.</summary>
    byte[] Soften(byte[] input)
    {
        var across = new byte[input.Length];
        Parallel.For(0, _height, y =>
        {
            int row = y * _width;
            for (int x = 0; x < _width; x++)
                across[row + x] = (byte)((input[row + Math.Max(0, x - 1)] + 2 * input[row + x] + input[row + Math.Min(_width - 1, x + 1)] + 2) / 4);
        });
        var output = new byte[input.Length];
        Parallel.For(0, _height, y =>
        {
            int row = y * _width, above = Math.Max(0, y - 1) * _width, below = Math.Min(_height - 1, y + 1) * _width;
            for (int x = 0; x < _width; x++)
                output[row + x] = (byte)((across[above + x] + 2 * across[row + x] + across[below + x] + 2) / 4);
        });
        return output;
    }

    /// <summary>Brightest value within a square of the given reach around each pixel.</summary>
    byte[] Brightest(byte[] input, int reach)
    {
        var across = new byte[input.Length];
        Parallel.For(0, _height, y =>
        {
            int row = y * _width;
            for (int x = 0; x < _width; x++)
            {
                byte max = 0;
                for (int k = Math.Max(0, x - reach), end = Math.Min(_width - 1, x + reach); k <= end; k++)
                    if (input[row + k] > max) max = input[row + k];
                across[row + x] = max;
            }
        });
        var output = new byte[input.Length];
        Parallel.For(0, _height, y =>
        {
            int first = Math.Max(0, y - reach), last = Math.Min(_height - 1, y + reach);
            for (int x = 0; x < _width; x++)
            {
                byte max = 0;
                for (int k = first; k <= last; k++)
                    if (across[k * _width + x] > max) max = across[k * _width + x];
                output[y * _width + x] = max;
            }
        });
        return output;
    }
}
