using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows;

namespace RefOverlay;

public enum GuideMode { Off, OnePoint, TwoPoint, ThreePoint }

/// <summary>
/// The perspective guides: which kind, where the vanishing points are (physical desktop pixels, often
/// far off screen) and how the lines look. Saved as is in the settings file.
/// </summary>
public sealed class GuidesState : INotifyPropertyChanged
{
    public const double MinDistance = 0.1, MaxDistance = 6.0;
    public static readonly double MinDistanceLog = Math.Log2(MinDistance), MaxDistanceLog = Math.Log2(MaxDistance);

    GuideMode _mode;
    bool _visible = true;
    double _opacity = 0.8, _spacing = 110;

    public event PropertyChangedEventHandler? PropertyChanged;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public GuideMode Mode
    {
        get => _mode;
        set
        {
            if (!Set(ref _mode, value)) return;
            Raise(nameof(On));
            Raise(nameof(HasDistance));
        }
    }

    public bool Visible { get => _visible; set => Set(ref _visible, value); }
    public double Opacity { get => _opacity; set => Set(ref _opacity, Math.Clamp(value, 0.1, 1)); }

    /// <summary>Rough gap between neighbouring lines around the middle of the screen, in pixels.</summary>
    public double Spacing { get => _spacing; set => Set(ref _spacing, Math.Clamp(value, 40, 300)); }

    // The one-point mode has its own x, so switching modes back and forth loses nothing.
    public double OneX { get; set; }
    public double LeftX { get; set; }
    public double RightX { get; set; }
    public double HorizonY { get; set; }
    public double ThirdX { get; set; }
    public double ThirdY { get; set; }

    /// <summary>Width of the screen the guides were set up on; 0 = not set up yet.</summary>
    public double ScreenWidth { get; set; }

    [JsonIgnore] public bool On => Mode != GuideMode.Off;
    [JsonIgnore] public bool Showing => On && Visible;
    [JsonIgnore] public bool HasDistance => Mode is GuideMode.TwoPoint or GuideMode.ThreePoint;

    [JsonIgnore] public Point Middle => new((LeftX + RightX) / 2, HorizonY);

    /// <summary>Gap between the two horizon points, in screen widths. Small = dramatic, large = calm.</summary>
    [JsonIgnore]
    public double Distance
    {
        get => ScreenWidth > 0 ? (RightX - LeftX) / ScreenWidth : 1;
        set
        {
            if (ScreenWidth <= 0) return;
            double old = Math.Max(1, RightX - LeftX), gap = Math.Clamp(value, MinDistance, MaxDistance) * ScreenWidth;
            var middle = Middle;
            LeftX = middle.X - gap / 2;
            RightX = middle.X + gap / 2;
            // The third point follows, which keeps the three in the same proportion.
            ThirdX = middle.X + (ThirdX - middle.X) * gap / old;
            ThirdY = middle.Y + (ThirdY - middle.Y) * gap / old;
            PointsMoved();
        }
    }

    [JsonIgnore]
    public double DistanceLog
    {
        get => Math.Log2(Math.Clamp(Distance, MinDistance, MaxDistance));
        set => Distance = Math.Pow(2, value);
    }

    public void MoveLeft(double x, double y)
    {
        LeftX = Math.Min(x, RightX - MinDistance * ScreenWidth);
        HorizonY = y;
        PointsMoved();
    }

    public void MoveRight(double x, double y)
    {
        RightX = Math.Max(x, LeftX + MinDistance * ScreenWidth);
        HorizonY = y;
        PointsMoved();
    }

    public void MoveOne(double x, double y)
    {
        OneX = x;
        HorizonY = y;
        PointsMoved();
    }

    public void MoveThird(double x, double y)
    {
        ThirdX = x;
        ThirdY = y;
        PointsMoved();
    }

    /// <summary>Move the horizon with every point on it, and the third point along.</summary>
    public void MoveMiddle(double x, double y)
    {
        double dx = x - Middle.X, dy = y - HorizonY;
        LeftX += dx;
        RightX += dx;
        HorizonY += dy;
        ThirdX += dx;
        ThirdY += dy;
        PointsMoved();
    }

    /// <summary>Default layout on a screen, with the horizon kept clear of the control panel.</summary>
    internal void PlaceOn(NativeRect screen, NativeRect panel)
    {
        double y = screen.Top + screen.Height * 0.4;
        if (y > panel.Top - 40 && y < panel.Bottom + 40)
            y = panel.Top - 60 > screen.Top + 60 ? panel.Top - 60 : Math.Min(panel.Bottom + 60, screen.Bottom - 60);

        double x = screen.Left + screen.Width / 2.0;
        ScreenWidth = screen.Width;
        OneX = x;
        LeftX = x - screen.Width * 0.4;
        RightX = x + screen.Width * 0.4;
        HorizonY = y;
        ThirdX = x;
        ThirdY = y + screen.Height * 1.5;
        PointsMoved();
    }

    void PointsMoved()
    {
        Raise(nameof(Middle));
        Raise(nameof(Distance));
        Raise(nameof(DistanceLog));
    }

    bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name!);
        return true;
    }

    void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
