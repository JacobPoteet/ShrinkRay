using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ShrinkRay.Theme.Mechanics;

namespace ShrinkRay.Theme.Controls;

/// <summary>
/// The shrink wind: when a file has been replaced, the reels whip to the end of the tape and settle
/// in steps, the label keeps the finished episode, a phosphor ring the size of the original pack
/// drops onto the new, smaller one and leaves a dashed mark where the original reached, and how much
/// smaller it came out counts up between the reels. The reels show the finished file until it
/// ends, then go back to the live run. Held motion shows the finished picture without the movement.
/// </summary>
[TemplatePart(Name = "PART_WindLayer", Type = typeof(FrameworkElement))]
[TemplatePart(Name = "PART_WindRing", Type = typeof(FrameworkElement))]
[TemplatePart(Name = "PART_WindGhost", Type = typeof(FrameworkElement))]
[TemplatePart(Name = "PART_WindDigits", Type = typeof(SevenSegmentDisplay))]
[TemplatePart(Name = "PART_WindSign", Type = typeof(FrameworkElement))]
public partial class TapeDeck
{
    public static readonly DependencyProperty WindProperty = DependencyProperty.Register(
        nameof(Wind), typeof(TapeWind), typeof(TapeDeck), new PropertyMetadata(null, (d, e) => ((TapeDeck)d).Play()));

    private static readonly DependencyPropertyKey ShownSourcePackKey = DependencyProperty.RegisterReadOnly(
        nameof(ShownSourcePack), typeof(double), typeof(TapeDeck), new PropertyMetadata(1.0));

    private static readonly DependencyPropertyKey ShownOutputPackKey = DependencyProperty.RegisterReadOnly(
        nameof(ShownOutputPack), typeof(double), typeof(TapeDeck), new PropertyMetadata(0.0));

    private static readonly DependencyPropertyKey ShownIsSpinningKey = DependencyProperty.RegisterReadOnly(
        nameof(ShownIsSpinning), typeof(bool), typeof(TapeDeck), new PropertyMetadata(false));

    private static readonly DependencyPropertyKey ShownSourceSecondsPerTurnKey = DependencyProperty.RegisterReadOnly(
        nameof(ShownSourceSecondsPerTurn), typeof(double), typeof(TapeDeck), new PropertyMetadata(TapeDeckMath.SourceSecondsPerTurn));

    private static readonly DependencyPropertyKey ShownOutputSecondsPerTurnKey = DependencyProperty.RegisterReadOnly(
        nameof(ShownOutputSecondsPerTurn), typeof(double), typeof(TapeDeck), new PropertyMetadata(TapeDeckMath.OutputSecondsPerTurn));

    private static readonly DependencyPropertyKey ShownEpisodeKey = DependencyProperty.RegisterReadOnly(
        nameof(ShownEpisode), typeof(string), typeof(TapeDeck), new PropertyMetadata(string.Empty));

    private static readonly DependencyPropertyKey ShownEpisodeTitleKey = DependencyProperty.RegisterReadOnly(
        nameof(ShownEpisodeTitle), typeof(string), typeof(TapeDeck), new PropertyMetadata(string.Empty));

    private static readonly DependencyPropertyKey IsWindingKey = DependencyProperty.RegisterReadOnly(
        nameof(IsWinding), typeof(bool), typeof(TapeDeck), new PropertyMetadata(false));

    public static readonly DependencyProperty ShownSourcePackProperty = ShownSourcePackKey.DependencyProperty;
    public static readonly DependencyProperty ShownOutputPackProperty = ShownOutputPackKey.DependencyProperty;
    public static readonly DependencyProperty ShownIsSpinningProperty = ShownIsSpinningKey.DependencyProperty;
    public static readonly DependencyProperty ShownSourceSecondsPerTurnProperty = ShownSourceSecondsPerTurnKey.DependencyProperty;
    public static readonly DependencyProperty ShownOutputSecondsPerTurnProperty = ShownOutputSecondsPerTurnKey.DependencyProperty;
    public static readonly DependencyProperty ShownEpisodeProperty = ShownEpisodeKey.DependencyProperty;
    public static readonly DependencyProperty ShownEpisodeTitleProperty = ShownEpisodeTitleKey.DependencyProperty;
    public static readonly DependencyProperty IsWindingProperty = IsWindingKey.DependencyProperty;

    private readonly Stopwatch _clock = new();
    private readonly List<(TimeSpan At, Action Run)> _steps = [];
    private DispatcherTimer? _timer;
    private FrameworkElement? _layer;
    private FrameworkElement? _ring;
    private FrameworkElement? _ghost;
    private SevenSegmentDisplay? _digits;
    private FrameworkElement? _sign;
    private ScaleTransform? _ringScale;

    public TapeDeck()
    {
        Unloaded += (_, _) => Finish();
    }

    /// <summary>Set a new value to play the shrink wind for a file that was just replaced.</summary>
    public TapeWind? Wind
    {
        get => (TapeWind?)GetValue(WindProperty);
        set => SetValue(WindProperty, value);
    }

    /// <summary>The source reel's fill as drawn: <see cref="SourcePack"/>, or the wind's during a wind.</summary>
    public double ShownSourcePack => (double)GetValue(ShownSourcePackProperty);

    public double ShownOutputPack => (double)GetValue(ShownOutputPackProperty);

    public bool ShownIsSpinning => (bool)GetValue(ShownIsSpinningProperty);

    public double ShownSourceSecondsPerTurn => (double)GetValue(ShownSourceSecondsPerTurnProperty);

    public double ShownOutputSecondsPerTurn => (double)GetValue(ShownOutputSecondsPerTurnProperty);

    /// <summary>The label's episode code as drawn: <see cref="Episode"/>, or the wound file's during a wind.</summary>
    public string ShownEpisode => (string)GetValue(ShownEpisodeProperty);

    public string ShownEpisodeTitle => (string)GetValue(ShownEpisodeTitleProperty);

    /// <summary>True while the shrink wind holds the reels and the label.</summary>
    public bool IsWinding => (bool)GetValue(IsWindingProperty);

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _layer = GetTemplateChild("PART_WindLayer") as FrameworkElement;
        _ring = GetTemplateChild("PART_WindRing") as FrameworkElement;
        _ghost = GetTemplateChild("PART_WindGhost") as FrameworkElement;
        _digits = GetTemplateChild("PART_WindDigits") as SevenSegmentDisplay;
        _sign = GetTemplateChild("PART_WindSign") as FrameworkElement;
        _ringScale = null;
        if (_ring is not null)
        {
            _ringScale = new ScaleTransform(1, 1);
            _ring.RenderTransform = _ringScale;
            _ring.RenderTransformOrigin = new Point(0.5, 0.5);
        }

        Finish();
    }

    private static void OnLiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var deck = (TapeDeck)d;
        if (!deck.IsWinding)
        {
            deck.ShowLive();
        }
    }

    private void ShowLive()
    {
        SetValue(ShownSourcePackKey, SourcePack);
        SetValue(ShownOutputPackKey, OutputPack);
        SetValue(ShownIsSpinningKey, IsSpinning);
        SetValue(ShownSourceSecondsPerTurnKey, SourceSecondsPerTurn);
        SetValue(ShownOutputSecondsPerTurnKey, OutputSecondsPerTurn);
        SetValue(ShownEpisodeKey, Episode);
        SetValue(ShownEpisodeTitleKey, EpisodeTitle);
    }

    private void Play()
    {
        Stop();
        if (Wind is not { } wind || _layer is null || !IsLoaded)
        {
            return;
        }

        var ratio = WindMath.Ratio(wind.SourceBytes, wind.OutputBytes);
        var motion = MotionPolicy.IsMotionEnabled;
        SetValue(IsWindingKey, true);
        SetValue(ShownSourcePackKey, 0.0);
        SetValue(ShownOutputPackKey, ratio);
        if (wind.Episode.Length > 0)
        {
            SetValue(ShownEpisodeKey, wind.Episode);
            SetValue(ShownEpisodeTitleKey, wind.EpisodeTitle);
        }
        _layer.BeginAnimation(OpacityProperty, null);
        _layer.Opacity = 1;
        _layer.Visibility = Visibility.Visible;
        var finalScale = WindMath.RingScale(ratio, 1);
        if (!motion)
        {
            // The finished picture, held still for as long as the wind would have run.
            SetValue(ShownIsSpinningKey, false);
            SetRing(finalScale, null);
            Show(_ghost, true);
            SetDigits(wind, roll: false);
            At(WindMath.End, Finish);
            Start();
            return;
        }

        // The whip: fast, then slower in two clicks, then still.
        for (var i = 0; i < WindMath.WhipTurns.Length; i++)
        {
            var turn = WindMath.WhipTurns[i];
            At(TimeSpan.FromTicks(WindMath.Whip.Ticks * i / WindMath.WhipTurns.Length), () =>
            {
                SetValue(ShownSourceSecondsPerTurnKey, turn * TapeDeckMath.SourceSecondsPerTurn / TapeDeckMath.OutputSecondsPerTurn);
                SetValue(ShownOutputSecondsPerTurnKey, turn);
                SetValue(ShownIsSpinningKey, true);
            });
        }

        At(WindMath.Whip, () => SetValue(ShownIsSpinningKey, false));

        // The ring starts at the original's size and drops onto the new pack.
        Show(_ghost, false);
        SetRing(1, null);
        _ring?.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        SetRing(finalScale, new DoubleAnimation(1, finalScale, WindMath.RingDropEnd - WindMath.RingDropStart)
        {
            BeginTime = WindMath.RingDropStart,
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseIn, Amplitude = 0.35 },
        });
        At(WindMath.RingDropEnd, () => Show(_ghost, true));

        SetDigits(null, roll: false);
        At(WindMath.CountStart, () => SetDigits(wind, roll: true));

        At(WindMath.FadeStart, () =>
            _layer?.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, WindMath.End - WindMath.FadeStart)));
        At(WindMath.End, Finish);
        Start();
    }

    private void SetRing(double scale, DoubleAnimation? drop)
    {
        if (_ring is null || _ringScale is null)
        {
            return;
        }

        _ring.Visibility = Visibility.Visible;
        if (drop is null)
        {
            _ringScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _ringScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _ringScale.ScaleX = scale;
            _ringScale.ScaleY = scale;
            return;
        }

        _ringScale.BeginAnimation(ScaleTransform.ScaleXProperty, drop);
        _ringScale.BeginAnimation(ScaleTransform.ScaleYProperty, drop);
    }

    private void SetDigits(TapeWind? wind, bool roll)
    {
        if (_digits is null)
        {
            return;
        }

        // Dark until the count starts, so the first frame never reads "- 0 %".
        _digits.Text = wind is null ? "  " : WindMath.SavedDigits(wind.SourceBytes, wind.OutputBytes);
        if (_sign is not null)
        {
            _sign.Visibility = wind is null ? Visibility.Hidden : Visibility.Visible;
        }

        _digits.Roll = roll && wind is not null ? new CounterRoll(" 0", wind.Serial) : null;
    }

    private static void Show(FrameworkElement? part, bool visible)
    {
        if (part is null)
        {
            return;
        }

        part.BeginAnimation(OpacityProperty, null);
        part.Opacity = 1;
        part.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
    }

    private void At(TimeSpan at, Action run) => _steps.Add((at, run));

    private void Start()
    {
        _steps.Sort((a, b) => a.At.CompareTo(b.At));
        _clock.Restart();
        _timer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Render, (_, _) => Step(), Dispatcher);
        _timer.Start();
        Step();
    }

    private void Step()
    {
        while (_steps.Count > 0 && _steps[0].At <= _clock.Elapsed / MotionPolicy.TimerPace)
        {
            var step = _steps[0];
            _steps.RemoveAt(0);
            step.Run();
        }

        if (_steps.Count == 0)
        {
            _timer?.Stop();
        }
    }

    /// <summary>Drops any wind in progress without putting the reels back.</summary>
    private void Stop()
    {
        _timer?.Stop();
        _steps.Clear();
    }

    /// <summary>Ends the wind: the readout goes and the reels follow the live run again.</summary>
    private void Finish()
    {
        Stop();
        if (_layer is not null)
        {
            _layer.BeginAnimation(OpacityProperty, null);
            _layer.Visibility = Visibility.Collapsed;
        }

        SetValue(IsWindingKey, false);
        ShowLive();
    }
}
