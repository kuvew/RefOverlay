using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RefOverlay;

internal static class ImageUtil
{
    public const string OpenFilter =
        "圖片檔|*.png;*.jpg;*.jpeg;*.jfif;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.ico;*.jxr;*.heic;*.heif;*.avif|所有檔案|*.*";

    static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".jfif", ".bmp", ".gif", ".tif", ".tiff",
        ".webp", ".ico", ".jxr", ".heic", ".heif", ".avif",
    };

    public static bool IsImageFile(string path) => Extensions.Contains(Path.GetExtension(path));

    /// <summary>Decode an image fully into memory (the file is not kept open) and apply its EXIF rotation.</summary>
    public static BitmapSource Load(string path)
    {
        using var stream = new MemoryStream(File.ReadAllBytes(path));
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        BitmapSource image = decoder.Frames[0];

        int rotation = ExifRotation(decoder.Frames[0].Metadata as BitmapMetadata);
        if (rotation != 0)
            image = new TransformedBitmap(image, new RotateTransform(rotation));

        image.Freeze();
        return image;
    }

    /// <summary>Phone photos store "rotate me" in EXIF instead of rotating the pixels.</summary>
    static int ExifRotation(BitmapMetadata? metadata)
    {
        try
        {
            if (metadata?.GetQuery("/app1/ifd/{ushort=274}") is ushort orientation)
                return orientation switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
        }
        catch
        {
            // Formats without EXIF throw here; they simply have no rotation.
        }
        return 0;
    }

    /// <summary>Grayscale that keeps transparency (WPF's Gray8 conversion would drop it).</summary>
    public static BitmapSource ToGrayscale(BitmapSource source)
    {
        var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int width = bgra.PixelWidth, height = bgra.PixelHeight, stride = width * 4;
        var pixels = new byte[stride * height];
        bgra.CopyPixels(pixels, stride, 0);

        for (int i = 0; i < pixels.Length; i += 4)
        {
            // Rec.601 luma: 0.114 B + 0.587 G + 0.299 R, in 1/256ths.
            byte y = (byte)((pixels[i] * 29 + pixels[i + 1] * 150 + pixels[i + 2] * 77) >> 8);
            pixels[i] = pixels[i + 1] = pixels[i + 2] = y;
        }

        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }

    /// <summary>First image file in a drag-and-drop or clipboard file list.</summary>
    public static string? FirstImageFile(IDataObject? data)
    {
        if (data?.GetData(DataFormats.FileDrop) is string[] files)
            return files.FirstOrDefault(IsImageFile);
        return null;
    }

    /// <summary>
    /// Reads an image from the clipboard. Returns a file path if image files were copied
    /// in Explorer, otherwise the image itself (screenshots, "copy image" in a browser).
    /// </summary>
    public static (BitmapSource? Image, string? File) ReadClipboard()
    {
        if (Clipboard.ContainsFileDropList())
        {
            StringCollection files = Clipboard.GetFileDropList();
            foreach (string? file in files)
                if (file != null && IsImageFile(file))
                    return (null, file);
        }

        // Prefer the PNG flavour: it keeps real transparency.
        try
        {
            var data = Clipboard.GetDataObject();
            if (data != null && data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream png)
            {
                var frame = new PngBitmapDecoder(png, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                frame.Freeze();
                return (frame, null);
            }
        }
        catch
        {
            // Fall through to the plain bitmap.
        }

        if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } bitmap)
        {
            // Clipboard bitmaps often carry a bogus all-zero alpha channel; drop it.
            var opaque = new FormatConvertedBitmap(bitmap, PixelFormats.Bgr32, null, 0);
            opaque.Freeze();
            return (opaque, null);
        }

        return (null, null);
    }

    public static void SavePng(BitmapSource image, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
