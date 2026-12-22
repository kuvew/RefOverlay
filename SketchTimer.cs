using System.ComponentModel;
using System.Media;
using System.Windows.Threading;

namespace RefOverlay;

public enum TimerStatus { Idle, Running, Paused, Finished }

/// <summary>A plain countdown for timed sketches: start, pause, stop, and a chime at the end.</summary>
public sealed class SketchTimer : INotifyPropertyChanged
{
    public sealed record Choice(int Seconds)
    {
        public string Name => Seconds < 60 ? $"{Seconds} 秒" : $"{Seconds / 60} 分鐘";
    }

    public static IReadOnlyList<Choice> Choices { get; } =
        new[] { 30, 45, 60, 120, 180, 300, 600, 900, 1200, 1800, 2700, 3600 }.Select(s => new Choice(s)).ToList();

    readonly AppSettings _settings;
    readonly DispatcherTimer _tick = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(100) };
    long _endsAt;     // Environment.TickCount64, so changing the PC's clock doesn't matter
    long _remaining;  // milliseconds, as of the last tick

    public SketchTimer(AppSettings settings)
    {
        _settings = settings;
        if (Choices.All(c => c.Seconds != settings.TimerSeconds)) settings.TimerSeconds = 300;
        _tick.Tick += (_, _) => Tick();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public TimerStatus Status { get; private set; }
    /// <summary>The clock is on screen.</summary>
    public bool IsOn => Status != TimerStatus.Idle;
    /// <summary>The length can be changed: no countdown is under way.</summary>
    public bool CanChoose => Status is TimerStatus.Idle or TimerStatus.Finished;

    public int Seconds
    {
        get => _settings.TimerSeconds;
        set { _settings.TimerSeconds = value; Raise(); }
    }

    /// <summary>Whole seconds left, rounded up: it starts at the full time and only shows 0:00 when done.</summary>
    public int SecondsLeft => (int)((_remaining + 999) / 1000);
    public string TimeText => $"{SecondsLeft / 60}:{SecondsLeft % 60:00}";

    public string ToggleText => Status switch
    {
        TimerStatus.Running => "暫停",
        TimerStatus.Paused => "繼續",
        TimerStatus.Finished => "再一次",
        _ => "開始",
    };

    /// <summary>Start, pause, continue or start over, whichever comes next.</summary>
    public void Toggle()
    {
        if (Status == TimerStatus.Running)
        {
            _remaining = Math.Max(0, _endsAt - Environment.TickCount64);
            _tick.Stop();
            Status = TimerStatus.Paused;
        }
        else
        {
            if (Status != TimerStatus.Paused) _remaining = Seconds * 1000L;
            _endsAt = Environment.TickCount64 + _remaining;
            _tick.Start();
            Status = TimerStatus.Running;
        }
        Raise();
    }

    public void Stop()
    {
        _tick.Stop();
        Status = TimerStatus.Idle;
        Raise();
    }

    void Tick()
    {
        int before = SecondsLeft;
        _remaining = Math.Max(0, _endsAt - Environment.TickCount64);
        if (_remaining == 0)
        {
            _tick.Stop();
            Status = TimerStatus.Finished;
            if (_settings.TimerSound) Chime();
        }
        else if (SecondsLeft == before)
        {
            return; // nothing new to show
        }
        Raise();
    }

    void Raise() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("")); // "" = everything

    /// <summary>Two soft bell notes, made here because the Windows sound scheme may be silent.</summary>
    static void Chime()
    {
        const int rate = 44100, samples = rate * 13 / 10;
        var wav = new MemoryStream();
        var w = new BinaryWriter(wav);
        w.Write("RIFF"u8); w.Write(36 + samples * 2); w.Write("WAVEfmt "u8);
        w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(samples * 2);
        for (int i = 0; i < samples; i++)
        {
            double t = i / (double)rate;
            w.Write((short)(short.MaxValue * 0.22 * (Note(t, 880) + Note(t - 0.28, 1174.7))));
        }
        wav.Position = 0;
        try
        {
            var player = new SoundPlayer(wav);
            player.Load();
            player.Play();
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            // No sound device: the clock still shows that time is up.
        }

        static double Note(double t, double frequency) => t < 0 ? 0
            : Math.Min(1, t * 200) * Math.Exp(-4 * t) *
              (Math.Sin(2 * Math.PI * frequency * t) + 0.3 * Math.Sin(4 * Math.PI * frequency * t));
    }
}
