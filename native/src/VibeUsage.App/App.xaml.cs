using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using VibeUsage.App.Panel;
using VibeUsage.App.Settings;
using VibeUsage.App.Shell;
using VibeUsage.App.State;
using VibeUsage.Backend;

namespace VibeUsage.App;

/// <summary>
/// Tray app: no main window. A hidden tray-host window owns the icon; the
/// panel is created hidden, warmed up, and toggled from the icon; settings is
/// a normal window. A start by the user opens the panel (activated);
/// --autostart stays in the tray. Quitting hides the windows, removes the
/// icon, closes the backend (it ends its child processes) and exits.
/// </summary>
public partial class ShellApp : Application
{
    private readonly LaunchOptions options;
    private TrayIcon? tray;
    private AppModel? model;
    private PanelWindow? panel;
    private FlyoutController? flyout;
    private SettingsWindow? settings;
    private SettingsModel? settingsModel;
    private DispatcherQueueTimer? iconFileTimer;
    private DispatcherQueueTimer? tooltipClock;
    private bool quitting;
    /// <summary>The last open asked for before the panel exists (#225).</summary>
    private EarlyOpen? earlyOpen;

    public ShellApp(LaunchOptions options)
    {
        this.options = options;
        InitializeComponent();
        // Windows are only hidden, never closed, until Quit; nothing else ends the app.
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        UnhandledException += (_, e) =>
        {
            ShellLog.Write("unhandled: " + e.Exception);
            ShellLog.Flush();
        };
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            await LaunchAsync();
        }
        catch (Exception ex)
        {
            ShellLog.Write("launch failed: " + ex);
            ShellLog.Flush();
            throw;
        }
    }

    private async Task LaunchAsync()
    {
        ShellLog.Write($"startup version={typeof(ShellApp).Assembly.GetName().Version} os={Environment.OSVersion.Version} " +
                       $"arch={RuntimeInformation.ProcessArchitecture} autostart={options.Autostart}");
        var dispatcher = DispatcherQueue.GetForCurrentThread();

        // The icon first: at sign-in it is the only thing the user sees.
        tray = new TrayIcon(options.TrayAddFailures);
        tray.SessionEnding += EndSession;
        tray.QuitRequested += Quit;
        // The panel comes only after the backend's first answers: until then these note what is asked (#225).
        // A double-click brings its clicks' Selected as well.
        tray.Selected += (at, _) => NoteEarlyOpen(at, OpenSource.TrayMouse);
        tray.ContextMenuRequested += OnEarlyContextMenu;
        tray.OpenRequested += activate =>
        {
            ShellLog.Write($"open request from a second start activate={activate}");
            if (flyout is null) NoteEarlyOpen(null, OpenSource.Relaunch);
            else flyout.Show(null, OpenSource.Relaunch);
        };

        var context = SynchronizationContext.Current ?? new DispatcherQueueSynchronizationContext(dispatcher);
        var (roaming, local) = options.DataFolders(AppIdentity.RoamingConfig, AppIdentity.LocalData);
        // The appearance's default needs to know about an earlier install before the style saves its first choice.
        bool earlierInstall = !options.FakeBackend && StylePreference.EarlierInstall(roaming, local);
        var style = options.FakeBackend ? new StylePreference(options.Demo.Classic || options.ClassicStyle
            || options.SettingsScene is string classicScene && DemoSettings.Find(classicScene)?.Classic == true) : new StylePreference(roaming, local);
        var appearance = options.FakeBackend
            ? new AppearancePreference(AppearancePreference.Parse(options.Appearance), SystemTheme.AppsUseLight)
            : new AppearancePreference(roaming, earlierInstall, SystemTheme.AppsUseLight);
        Theme.Palette = Palette.For(appearance.Light);
        tray.SetMenuAppearance(appearance.Light);
        tray.ThemeChanged += appearance.SystemChanged;
        appearance.Changed += () => ApplyAppearance(appearance.Light);
        model = new AppModel(BackendHost.Create(options, context, style.Style == InterfaceStyle.Classic), options.Autostart, style, appearance);
        if (options.ClockRate > 0 && model.Demo is { } demo)
        {
            // CI: the demo's 15:42 moves on, faster than real time, from here.
            long started = Stopwatch.GetTimestamp();
            model.Clock = () => demo.Now + Stopwatch.GetElapsedTime(started) * options.ClockRate;
        }
        void RefreshTip() => tray.SetTooltip(model.TrayTooltip());
        model.Changed += RefreshTip;
        // Relative sync time and the local-day cutoff also change while the panel is hidden.
        tooltipClock = dispatcher.CreateTimer();
        tooltipClock.Interval = TimeSpan.FromMinutes(1);
        tooltipClock.Tick += (_, _) => RefreshTip();
        tooltipClock.Start();
        model.ExitRequested += () => dispatcher.TryEnqueue(Quit);
        try
        {
            if (options.StartDelayMs > 0)
            {
                StartIconFile(dispatcher);
                await Task.Delay(options.StartDelayMs);
            }
            await model.StartAsync();
        }
        catch (Exception ex)
        {
            ShellLog.Write($"backend start failed: {ex.GetType().Name}");
        }

        if (quitting) return;
        panel = new PanelWindow(model, options);
        flyout = new FlyoutController(panel, tray, options) { SettingsWindowHandle = () => settings?.Hwnd ?? IntPtr.Zero };
        flyout.Opening += _ => model.PanelOpening();
        flyout.Hidden += panel.OnHidden;
        tray.ContextMenuRequested += OnTrayContextMenu;
        panel.QuitRequested += Quit;
        panel.SettingsRequested += destination =>
        {
            flyout.Hide("open-settings");
            OpenSettings(destination);
        };
        StartIconFile(dispatcher);

        // Started by the user: open the panel so they see where the app went.
        // --autostart (the sign-in entry) stays in the tray. A settings scene (CI) opens Settings instead.
        flyout.WarmUp(openAfterwards: !options.Autostart && options.SettingsScene == null);
        // One open for all that was asked during the start, at the end of the warm-up; the panel a start by the user opened is that one.
        if (earlyOpen is { } early) flyout.ShowEarly(early);
        earlyOpen = null;
        if (options.SettingsScene is string scene) OpenSettingsScene(scene);
    }

    /// <summary>A click on the icon, or a second start of the exe, before the panel exists: the last one is kept for it.</summary>
    private void NoteEarlyOpen(Win32.POINT? at, OpenSource source)
    {
        if (flyout != null || quitting) return;
        earlyOpen = EarlyOpen.Take(at, source);
        ShellLog.Write($"early open noted during the start: source={source} anchor={(at?.ToString() ?? "none")} " +
                       $"fg={earlyOpen.ForegroundClass} clicked={earlyOpen.ClickedClass ?? "none"}");
    }

    /// <summary>
    /// The right-click menu before the panel exists: 打开面板, noted like a click on the icon, and 退出. The start
    /// goes on while the menu is up, so the panel may be there by the time an item is picked.
    /// </summary>
    private void OnEarlyContextMenu(Win32.POINT anchor, bool keyboard)
    {
        if (tray is null || flyout != null || quitting) return;
        earlyOpen = null; // a right click closes the open panel, so it drops one still to come too
        uint cmd = tray.ShowMenu(anchor, FlyoutController.EdgeAt(anchor), TrayMenu.Starting, defaultId: TrayMenu.Open);
        if (quitting) return;
        if (cmd == TrayMenu.Quit)
        {
            Quit();
            return;
        }
        // Not when a start by the user has given the panel the keyboard meanwhile.
        if (Win32.GetForegroundWindow() == tray.Hwnd) tray.RestoreForegroundAfterMenu();
        if (cmd != TrayMenu.Open) return;
        if (flyout is null) NoteEarlyOpen(anchor, OpenSource.Menu);
        else flyout.Show(anchor, OpenSource.Menu);
    }

    /// <summary>Light or dark changed: every window repaints in the new palette, the tray menu follows.</summary>
    private void ApplyAppearance(bool light)
    {
        var palette = Palette.For(light);
        if (palette == Theme.Palette) return;
        Theme.Palette = palette;
        tray?.SetMenuAppearance(light);
        panel?.ThemeChanged();
        settings?.ThemeChanged();
    }

    /// <summary>The account check before a tray menu with 「2026 年终总结」 is under way: a second request waits for it.</summary>
    private bool trayMenuChecking;

    private async void OnTrayContextMenu(Win32.POINT anchor, bool keyboard)
    {
        if (tray is null || flyout is null || model is null || trayMenuChecking) return;
        flyout.PrepareForMenu();
        // 「2026 年终总结」 only for the account still configured (a local read; the CLI may have changed it
        // since the reply that switched it on). A failed or slow check (2 s at most) leaves it out this time.
        // Without the entry the menu shows at once, as before.
        int? yearReview = model.YearReviewYear;
        if (yearReview != null)
        {
            trayMenuChecking = true;
            try
            {
                yearReview = await model.RecheckYearReviewAsync();
            }
            finally
            {
                trayMenuChecking = false;
            }
            if (tray is null || flyout is null || quitting) return;
        }
        uint cmd = tray.ShowMenu(anchor, FlyoutController.EdgeAt(anchor), TrayMenu.Items(yearReview), defaultId: TrayMenu.Open);

        // Dismissed, 打开面板 and 立即同步 hand the foreground back to where it
        // was; 设置 and 退出 don't need it, nor does 打开面板 from the keyboard:
        // there the panel takes the keyboard, so Esc closes it (decision 4).
        if (OpenPolicy.RestoresForegroundAfterMenu(cmd, keyboard)) tray.RestoreForegroundAfterMenu();
        switch (cmd)
        {
            case TrayMenu.Open:
                flyout.Show(anchor, keyboard ? OpenSource.MenuKeyboard : OpenSource.Menu);
                break;
            case TrayMenu.Sync:
                model.TriggerSync();
                break;
            case TrayMenu.Settings:
                OpenSettings(SettingsDestination.Default);
                break;
            case TrayMenu.Quit:
                Quit();
                break;
            case TrayMenu.YearReview:
                // Checked again: the menu may have stayed open while the CLI changed the account.
                _ = model.OpenYearReviewAsync();
                break;
        }
    }

    /// <summary>
    /// Shows Settings at the entry point's page. Opening it reads nothing
    /// over the network: the pages read local state, and only 订阅配额,
    /// 用量来源 and 数据目录 start the CLI when they are shown (see <see cref="SettingsModel"/>).
    /// </summary>
    private void OpenSettings(SettingsDestination destination, double? height = null)
    {
        if (model is null) return;
        settingsModel ??= new SettingsModel(model);
        settings ??= new SettingsWindow(settingsModel, options);
        settings.ShowInFront(destination, height);
    }

    /// <summary>CI: the settings window in one of <see cref="DemoSettings"/>' states, on the fake backend.</summary>
    private void OpenSettingsScene(string id)
    {
        if (DemoSettings.Find(id) is not { } scene)
        {
            ShellLog.Write($"settings scene {id}: unknown");
            return;
        }
        ShellLog.Write($"settings scene {id}");
        var page = SettingsRules.ParsePage(scene.Page) ?? SettingsPage.General;
        SettingsDestination destination = scene.FromCursorSignIn
            ? new SettingsDestination.Quotas(VibeUsage.Backend.Provider.Cursor, SignIn: true)
            : new SettingsDestination.OnPage(page);
        if (model is null) return;
        settingsModel ??= new SettingsModel(model);
        settings ??= new SettingsWindow(settingsModel, options);
        settings.OpenMenuOnLoad = scene.MenuOpen;
        foreach (var p in scene.Expanded) settingsModel.Expanded.Add(DemoProviders.Backend(p));
        settings.ShowInFront(destination, scene.Height);
        if (scene.Relinking) settingsModel.StartRelink();
        if (scene.Copied) settings.CollectDiagnosticsForScene();
        if (scene.Sources == "rediscovering") settingsModel.RedetectSources();
        if (scene.Sources == "feedback")
        {
            settingsModel.FeedbackLimit = Timeout.InfiniteTimeSpan;
            settingsModel.OpenSourceFeedback();
        }
    }

    /// <summary>
    /// CI only: Shell_NotifyIconGetRect answers only the icon's own process,
    /// so the tray job reads the icon's rectangle (it moves when the 「^」
    /// overflow opens) from a file written here.
    /// </summary>
    private void StartIconFile(DispatcherQueue dispatcher)
    {
        if (options.IconFile is not string file || iconFileTimer != null) return;
        iconFileTimer = dispatcher.CreateTimer();
        iconFileTimer.Interval = TimeSpan.FromMilliseconds(500);
        iconFileTimer.Tick += (_, _) =>
        {
            var r = tray?.TryGetIconRect("ci-icon-file");
            string text = r is Win32.RECT x ? $"{x.Left} {x.Top} {x.Width} {x.Height}" : "none";
            ShellLog.Files.Post("icon rect file", () =>
            {
                try
                {
                    File.WriteAllText(file, text);
                }
                catch (Exception)
                {
                    // The test script may be reading it; next tick writes again.
                }
            });
        };
        iconFileTimer.Start();
    }

    private void Quit()
    {
        if (quitting) return;
        quitting = true;
        ShellLog.Write("quit");
        tooltipClock?.Stop();
        iconFileTimer?.Stop();
        flyout?.Dispose();
        if (options.RectFile != null && panel != null)
            ShellLog.Write($"quit: panel visible before backend close={Win32.IsWindowVisible(panel.Hwnd)}");
        settingsModel?.Dispose();
        if (settings != null)
        {
            settings.AllowClose = true;
            settings.Close();
        }
        tray?.Dispose();
        var watch = Stopwatch.StartNew();
        try
        {
            model?.Dispose();
            if (model?.Backend is NativeBackend { CloseError: { } error })
                ShellLog.Write($"quit: backend close failed {error.Code}");
            else
                ShellLog.Write($"quit: backend closed in {watch.ElapsedMilliseconds} ms");
        }
        catch (Exception ex)
        {
            ShellLog.Write($"quit: backend close failed {ex.GetType().Name}");
        }
        if (panel != null)
        {
            panel.AllowClose = true;
            panel.Close();
        }
        Exit();
    }

    /// <summary>
    /// Shutdown or sign-out: same order as Quit, but never hold the session up.
    /// The backend gets 3 s to end its children; past that the process exits and
    /// the backend's job object ends whatever is left.
    /// </summary>
    private void EndSession()
    {
        if (quitting) return;
        quitting = true;
        ShellLog.Write("session ending");
        tooltipClock?.Stop();
        try
        {
            iconFileTimer?.Stop();
            flyout?.Dispose();
            settingsModel?.Dispose();
            settings?.AppWindow.Hide();
            tray?.Dispose();
            var close = Task.Run(() => model?.Dispose());
            bool closed = close.Wait(TimeSpan.FromSeconds(3));
            ShellLog.Write($"session ending: backend closed={closed}");
        }
        catch (Exception ex)
        {
            ShellLog.Write($"session ending: {ex.GetType().Name} while closing");
        }
        finally
        {
            Environment.Exit(0);
        }
    }
}
