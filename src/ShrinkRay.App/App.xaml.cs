using System.Globalization;
using System.Windows;
using ShrinkRay.App.Services;
using ShrinkRay.App.Tray;
using ShrinkRay.App.ViewModels;
using ShrinkRay.App.Views;
using ShrinkRay.Core.Diagnostics;
using ShrinkRay.Core.Settings;
using ShrinkRay.Theme;

namespace ShrinkRay.App;

/// <summary>
/// ShrinkRay. Options: <c>--data &lt;folder&gt;</c> keeps settings, journal and caches somewhere
/// other than <c>%LOCALAPPDATA%\ShrinkRay</c> (for a test library), and <c>--still</c> holds
/// reels, blink and flicker. <c>--demo</c> opens a made-up library and plays encodes without
/// running a tool or touching a file (<see cref="DemoComposition"/>), for recording the deck; it
/// takes <c>--phosphor Amber|Green|Ice</c> and <c>--chassis Beige|Graphite</c>,
/// and <c>--pace &lt;n&gt;</c> runs it n times slower for drawing a video frame by frame. One copy runs per
/// data folder; starting another brings the first one forward.
/// </summary>
public partial class App : Application
{
    private SingleInstance? _instance;
    private TrayModel? _trayModel;
    private TrayIcon? _tray;
    private MiniDeckSwitch? _mini;
    private FaultReporter? _faults;

    // The tray icon goes with the app, so no ghost icon stays behind in the notification area.
    protected override void OnExit(ExitEventArgs e)
    {
        _mini?.Dispose();
        _tray?.Dispose();
        _trayModel?.Dispose();
        _instance?.Dispose();
        _faults?.Dispose();
        base.OnExit(e);
    }

    // Anything unexpected is written down before the app goes. It closes rather than carries on,
    // since the swap journal makes the next start safe and a half-working deck would not be.
    // The report is on disk before the message box opens, and goes to GitHub while it is up or on
    // the next start.
    private void LogCrashes(FileLog log, FaultReporter? faults = null)
    {
        var closing = false;
        DispatcherUnhandledException += (_, e) =>
        {
            log.Write("Crash: " + e.Exception);
            faults?.Note(Fault.From(FaultKind.Crash, e.Exception));
            e.Handled = true;
            if (closing)
            {
                return;
            }

            closing = true;
            MessageBox.Show(
                $"ShrinkRay hit an error and has to close. The next start puts any half-finished swap right.\n\nThe details are in {log.FilePath}",
                "ShrinkRay", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            log.Write("Crash: " + e.ExceptionObject);
            faults?.Note(e.ExceptionObject is Exception ex ? Fault.From(FaultKind.Crash, ex) : null);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            log.Write("A background task failed: " + e.Exception);
            faults?.Note(Fault.From(FaultKind.Background, e.Exception));
            e.SetObserved();
        };
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var dataFolder = AppPaths.DefaultDataFolder;
        var demo = false;
        var pace = 1.0;
        var phosphor = Phosphor.Amber;
        var chassis = Chassis.Beige;
        for (var i = 0; i < e.Args.Length; i++)
        {
            switch (e.Args[i].ToLowerInvariant())
            {
                case "--data" when i + 1 < e.Args.Length:
                    dataFolder = e.Args[++i];
                    break;
                case "--still":
                    MotionPolicy.Override = false;
                    break;
                case "--demo":
                    demo = true;
                    break;
                case "--pace" when i + 1 < e.Args.Length:
                    pace = double.TryParse(e.Args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n >= 1 ? n : pace;
                    break;
                case "--phosphor" when i + 1 < e.Args.Length:
                    phosphor = Enum.TryParse<Phosphor>(e.Args[++i], ignoreCase: true, out var p) ? p : phosphor;
                    break;
                case "--chassis" when i + 1 < e.Args.Length:
                    chassis = Enum.TryParse<Chassis>(e.Args[++i], ignoreCase: true, out var c) ? c : chassis;
                    break;
            }
        }

        if (demo)
        {
            StartDemo(phosphor, chassis, pace);
            return;
        }

        // Before anything reads the data folder: recovery would act on a running copy's encode.
        _instance = SingleInstance.TryClaim(dataFolder);
        if (_instance is null)
        {
            Shutdown();
            return;
        }

        var paths = new AppPaths(dataFolder);
        var log = new FileLog(paths.Log);
        _faults = Faults.Create(paths, log);
        LogCrashes(log, _faults);
        log.Write($"ShrinkRay {typeof(App).Assembly.GetName().Version?.ToString(3)} started");
        var settings = SettingsStore.Load(paths.Settings, ex => _faults.Note(Fault.From(FaultKind.Settings, ex)));
        var preferences = DeckPreferences.Load(paths.Preferences);
        ThemeManager.Apply(preferences.Phosphor, preferences.Chassis);

        var services = Composition.Create(paths, settings, action => Dispatcher.BeginInvoke(action), log, _faults);
        var viewModel = new MainViewModel(services, settings, preferences, paths.DefaultScratch);
        var window = new MainWindow(viewModel);
        MainWindow = window;
        _trayModel = new TrayModel(viewModel);
        _tray = new TrayIcon(window, _trayModel);
        _mini = new MiniDeckSwitch(window, viewModel, _tray.Open);
        window.Show();
        _instance.OnShowRequested(() => Dispatcher.BeginInvoke(_tray.Open));

        _faults.CatchUp();

        // Recovery runs inside StartAsync before the first scan, and Encode stays off until it ends.
        await viewModel.StartAsync();
    }

    /// <summary>
    /// The deck on the demo library. It claims its own instance name, so it runs beside a real copy
    /// without sharing its data folder, and its crash log goes to the temp folder.
    /// </summary>
    private async void StartDemo(Phosphor phosphor, Chassis chassis, double pace)
    {
        _instance = SingleInstance.TryClaim(Path.Combine(Path.GetTempPath(), "ShrinkRay.Demo"));
        if (_instance is null)
        {
            Shutdown();
            return;
        }

        LogCrashes(new FileLog(Path.Combine(Path.GetTempPath(), "ShrinkRay.Demo.log")));
        ThemeManager.Apply(phosphor, chassis);
        MotionPolicy.TimerPace = pace;
        var settings = DemoComposition.Settings();
        var preferences = new DeckPreferences { Phosphor = phosphor, Chassis = chassis, LastShow = DemoComposition.FirstShow };
        var services = DemoComposition.Create(action => Dispatcher.BeginInvoke(action), pace);
        var viewModel = new MainViewModel(services, settings, preferences, DemoComposition.Scratch);
        var window = new MainWindow(viewModel) { Title = "ShrinkRay (demo)" };
        MainWindow = window;
        _trayModel = new TrayModel(viewModel);
        _tray = new TrayIcon(window, _trayModel);
        _mini = new MiniDeckSwitch(window, viewModel, _tray.Open);
        window.Show();
        _instance.OnShowRequested(() => Dispatcher.BeginInvoke(_tray.Open));
        await viewModel.StartAsync();
    }
}
