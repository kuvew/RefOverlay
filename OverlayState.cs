using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RefOverlay;

/// <summary>Everything about the reference image that the panel and the overlay share.</summary>
public sealed class OverlayState : INotifyPropertyChanged
{
    public const double MinOpacity = 0.05, MaxOpacity = 1.0;
    // 1/20x to 20x, so 100% sits exactly in the middle of the size slider.
    public const double MinScale = 0.05, MaxScale = 20.0;
    public static readonly double MinScaleLog = Math.Log2(MinScale), MaxScaleLog = Math.Log2(MaxScale);

    BitmapSource? _source;   // the image as loaded (already EXIF-oriented)
    BitmapSource? _display;  // after line art / grayscale / rotation: what the overlay shows
    LineArt? _lineArt;       // kept while line art is on, so colour and strength changes are quick
    string? _imagePath;
    int _rotation;
    bool _grayscale, _flipH, _locked, _visible;
    LineArtMode _lineMode;
    LineColor _lineColor = LineColor.Blue;
    double _lineStrength = 0.6;
    double _opacity = 0.5, _scale = 1.0;

    public event PropertyChangedEventHandler? PropertyChanged;

    public BitmapSource? Display => _display;
    public bool HasImage => _display != null;

    readonly GuidesState _guides = new();
    /// <summary>Perspective guides; they work with or without a picture.</summary>
    public GuidesState Guides
    {
        get => _guides;
        init
        {
            _guides = value;
            value.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(GuidesState.On)) Raise(nameof(HasContent)); };
        }
    }

    /// <summary>There is something to lock, hide or adjust.</summary>
    public bool HasContent => HasImage || Guides.On;
    public bool ImageShowing => HasImage && Visible;
    public string? ImagePath => _imagePath;

    /// <summary>0.05 – 1. Applied to the image only, not to the overlay's edit frame.</summary>
    public double Opacity
    {
        get => _opacity;
        set => Set(ref _opacity, Math.Clamp(value, MinOpacity, MaxOpacity));
    }

    /// <summary>1.0 = one image pixel per screen pixel.</summary>
    public double Scale
    {
        get => _scale;
        set
        {
            if (Set(ref _scale, Math.Clamp(value, MinScale, MaxScale)))
                Raise(nameof(ScaleLog));
        }
    }

    /// <summary>log2(Scale), so the size slider feels even from 5% to 2000%.</summary>
    public double ScaleLog
    {
        get => Math.Log2(_scale);
        set => Scale = Math.Pow(2, value);
    }

    public bool FlipH { get => _flipH; set => Set(ref _flipH, value); }

    /// <summary>Locked = mouse clicks pass through the overlay to whatever is underneath.</summary>
    public bool Locked { get => _locked; set => Set(ref _locked, value); }

    public bool Visible { get => _visible; set => Set(ref _visible, value); }

    public bool Grayscale
    {
        get => _grayscale;
        set { if (Set(ref _grayscale, value)) RebuildDisplay(); }
    }

    /// <summary>Show only the lines of the picture, with everything else see-through.</summary>
    public LineArtMode LineMode
    {
        get => _lineMode;
        set
        {
            if (!Set(ref _lineMode, value)) return;
            Raise(nameof(LineArtOn));
            RebuildDisplay();
        }
    }

    public bool LineArtOn => _lineMode != LineArtMode.Off;

    public LineColor LineColor
    {
        get => _lineColor;
        set { if (Set(ref _lineColor, value) && LineArtOn) RebuildDisplay(); }
    }

    /// <summary>0 = only the darkest lines, 1 = every faint trace.</summary>
    public double LineStrength
    {
        get => _lineStrength;
        set { if (Set(ref _lineStrength, Math.Clamp(value, 0, 1)) && LineArtOn) RebuildDisplay(); }
    }

    /// <summary>Clockwise rotation in degrees: 0, 90, 180 or 270.</summary>
    public int Rotation
    {
        get => _rotation;
        set { if (Set(ref _rotation, NormalizeRotation(value))) RebuildDisplay(); }
    }

    /// <summary>Swap in a new image with its rotation and scale in one step, so the overlay resizes once.</summary>
    public void SetImage(BitmapSource source, string? path, int rotation, double scale)
    {
        _source = source;
        _imagePath = path;
        _rotation = NormalizeRotation(rotation);
        _scale = Math.Clamp(scale, MinScale, MaxScale);
        RebuildDisplay(raise: false);

        Raise(nameof(ImagePath));
        Raise(nameof(Rotation));
        Raise(nameof(Scale));
        Raise(nameof(ScaleLog));
        Raise(nameof(Display));
        Raise(nameof(HasImage));
        Raise(nameof(HasContent));
    }

    void RebuildDisplay(bool raise = true)
    {
        BitmapSource? image = _source;
        if (image != null)
        {
            if (LineArtOn)
            {
                if (_lineArt == null || !_lineArt.IsFor(image, _lineMode))
                    _lineArt = new LineArt(image, _lineMode);
                image = _lineArt.Render(_lineColor, _lineStrength);
            }
            else
            {
                _lineArt = null;
            }
            // A chosen line colour wins over grayscale; it only applies to the picture's own colours.
            if (_grayscale && (!LineArtOn || _lineColor == LineColor.Original))
                image = ImageUtil.ToGrayscale(image);
            if (_rotation != 0)
                image = new TransformedBitmap(image, new RotateTransform(_rotation));
            if (image.CanFreeze && !image.IsFrozen)
                image.Freeze();
        }
        _display = image;

        if (raise) Raise(nameof(Display));
    }

    static int NormalizeRotation(int degrees) => ((degrees % 360) + 360) % 360 / 90 * 90;

    bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name!);
        return true;
    }

    void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
