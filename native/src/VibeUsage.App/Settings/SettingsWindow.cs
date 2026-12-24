using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using VibeUsage.App.Panel;
using VibeUsage.App.Shell;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace VibeUsage.App.Settings;

/// <summary>
/// The settings window: the Mac new-style Settings (<c>SettingsView</c> with
/// <c>SettingsTheme.modern</c>, drawings 138–143, and <c>modernLight</c>) —
/// a 180 DIP sidebar of seven pages, the chosen page in a 520 DIP column, light
/// or dark as Settings → 外观 says — in a normal Windows window: native
/// caption buttons in the window's colour, in the taskbar and Alt+Tab,
/// closing only hides it. 700 DIP wide, at least 460 tall,
/// taller by dragging, never wider (Mac: 700 × 460, width fixed).
///
/// Everything is drawn in code from the Mac theme and rebuilt from
/// <see cref="SettingsModel"/> on every change, like the panel; the control
/// that had the keyboard gets it back after a rebuild. Every control is a
/// real button, toggle or radio button with a Narrator name.
/// </summary>
internal sealed partial class SettingsWindow : Window
{
    public const double ClientWidth = 700, ClientHeight = 460, SidebarWidth = 180, PageWidth = 520;
    private const double PageInset = 12, CardInner = PageWidth - 2 * PageInset - 2 * 16;
    private const double CaptionHeight = 32;
    private readonly double clientCaptionHeight;

    private readonly SettingsModel model;
    private readonly LaunchOptions options;
    private readonly Grid root;
    private readonly Grid? frame;
    private readonly TitleBar? caption;
    private readonly Rectangle sidebarLine;
    private readonly StackPanel sidebarItems = new() { Spacing = 2 };
    private readonly Grid sidebarFooter = new() { Height = 18 };
    private readonly ScrollViewer scroller;
    private readonly StackPanel page = new() { Padding = new Thickness(PageInset, 0, PageInset, 14) };
    private readonly Canvas overlay = new() { IsHitTestVisible = false };
    private readonly Dictionary<string, Control> focusables = [];
    private string? focusKey;
    private bool focusByKeyboard;
    private bool renderQueued;
    private bool sized;
    private ImageSource? iconSmall, iconLarge;
    private SettingsPage? renderedPage;

    private readonly Win32.WndProc wndProc;
    private readonly IntPtr previousWndProc;

    public IntPtr Hwnd { get; }

    public bool AllowClose { get; set; }

    public SettingsWindow(SettingsModel model, LaunchOptions options)
    {
        this.model = model;
        this.options = options;
        Title = AppIdentity.Product + " 设置";

        root = new Grid { Language = "zh-CN" };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SidebarWidth - 1) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var sidebar = new Grid { Padding = new Thickness(12, 8, 12, 14) };
        sidebar.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sidebar.Children.Add(sidebarItems);
        sidebarFooter.Margin = new Thickness(8, 0, 8, 0);
        Grid.SetRow(sidebarFooter, 1);
        sidebar.Children.Add(sidebarFooter);
        root.Children.Add(sidebar);

        sidebarLine = new Rectangle { IsHitTestVisible = false };
        var line = sidebarLine;
        Grid.SetColumn(line, 1);
        root.Children.Add(line);

        scroller = new ScrollViewer
        {
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = page,
        };
        Grid.SetColumn(scroller, 2);
        root.Children.Add(scroller);
        Grid.SetColumnSpan(overlay, 3);
        root.Children.Add(overlay);
        root.Loaded += (_, _) => ShellLog.Write("settings content loaded");

        Hwnd = WindowNative.GetWindowHandle(this);
        var presenter = OverlappedPresenter.Create();
        presenter.IsMaximizable = false;
        AppWindow.SetPresenter(presenter);
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "SettingsIcon.ico"));
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            // Both pieces of caption ink now use the same DPI-aware WinUI row.
            // TitleBar retains the icon's system menu, drag region and caption buttons.
            ExtendsContentIntoTitleBar = true;
            clientCaptionHeight = CaptionHeight;
            caption = new TitleBar
            {
                Title = Title, Height = CaptionHeight,
                // The ICO's original 32 px frame covers the 16 DIP caption up to 200%.
                IconSource = new BitmapIconSource { UriSource = new Uri("ms-appx:///Assets/SettingsCaption.png"), ShowAsMonochrome = false },
            };
            caption.Resources["TitleBarLeftHeaderPaddingWidth"] = 6d;
            // The title's visible glyphs sit about 1.5 DIP below the center of its line box.
            caption.Resources["TitleBarIconMargin"] = new Thickness(0, 3, 7, 0);
            frame = new Grid { Language = root.Language };
            frame.RowDefinitions.Add(new RowDefinition { Height = new GridLength(CaptionHeight) });
            frame.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            frame.Children.Add(caption);
            Grid.SetRow(root, 1);
            frame.Children.Add(root);
            Content = frame;
            SetTitleBar(caption);
        }
        else Content = root;
        ApplyTheme();
        AppWindow.Closing += (_, e) =>
        {
            if (AllowClose) return;
            e.Cancel = true;
            AppWindow.Hide();
            model.Hidden();
            ShellLog.Write("settings hidden");
        };

        // 700 DIP wide and at least 460 tall (client area), whatever the frame and the DPI.
        wndProc = WndProc;
        previousWndProc = Win32.SetWindowLongPtr(Hwnd, Win32.GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(wndProc));

        // The window's own state, and the app's (account, settings, quotas, sync) it shows.
        model.Changed += QueueRender;
        model.App.Changed += QueueRender;
        LoadIcons();
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        var result = Win32.CallWindowProcW(previousWndProc, hWnd, msg, wParam, lParam);
        if (msg == Win32.WM_GETMINMAXINFO && lParam != IntPtr.Zero)
        {
            double scale = Win32.GetDpiForWindow(hWnd) / 96.0;
            Win32.GetWindowRect(hWnd, out var w);
            Win32.GetClientRect(hWnd, out var c);
            int frameW = w.Width - c.Width, frameH = w.Height - c.Height;
            var info = Marshal.PtrToStructure<Win32.MINMAXINFO>(lParam);
            int width = (int)Math.Round(ClientWidth * scale) + frameW;
            info.ptMinTrackSize.X = width;
            info.ptMaxTrackSize.X = width;
            info.ptMinTrackSize.Y = (int)Math.Round((ClientHeight + clientCaptionHeight) * scale) + frameH;
            Marshal.StructureToPtr(info, lParam, false);
        }
        return result;
    }

    /// <summary>
    /// The appearance's colours on what is built once: the roots (and the XAML
    /// theme of what the system draws in them), the sidebar line, the caption
    /// and its buttons. Windows 10 keeps its system title bar in the same
    /// appearance; Windows 11 paints it in the window's colour, so the sidebar
    /// and the page run up to it like the Mac window's full-size content.
    /// </summary>
    private void ApplyTheme()
    {
        var background = new SolidColorBrush(Theme.Panel);
        root.RequestedTheme = Theme.ElementTheme;
        root.Background = background;
        if (frame != null)
        {
            frame.RequestedTheme = Theme.ElementTheme;
            frame.Background = background;
        }
        sidebarLine.Fill = Theme.SettingsLine;
        if (openDialog != null) openDialog.RequestedTheme = Theme.ElementTheme;
        Win32.SetDwmInt(Hwnd, Win32.DWMWA_USE_IMMERSIVE_DARK_MODE, Theme.Palette.IsDark ? 1 : 0);
        if (caption == null) return;
        caption.Foreground = Theme.Text;
        var bar = AppWindow.TitleBar;
        bar.BackgroundColor = bar.InactiveBackgroundColor = Theme.Panel;
        bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = Theme.Panel;
        bar.ForegroundColor = bar.ButtonForegroundColor = Theme.TextC();
        bar.InactiveForegroundColor = bar.ButtonInactiveForegroundColor = Theme.TextC(0.5);
        bar.ButtonHoverBackgroundColor = Theme.CaptionHover;
        bar.ButtonHoverForegroundColor = Theme.TextC();
        bar.ButtonPressedBackgroundColor = Theme.CaptionPressed;
        bar.ButtonPressedForegroundColor = Theme.TextC();
    }

    /// <summary>The confirmation on screen, if any (重置配置, 退出 Cursor 登录).</summary>
    private ContentDialog? openDialog;

    /// <summary>Shows a confirmation and keeps it in the appearance: a change while it waits repaints it in place, its answer still pending.</summary>
    private async System.Threading.Tasks.Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        openDialog = dialog;
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            if (openDialog == dialog) openDialog = null;
        }
    }

    /// <summary>The appearance changed (Settings → 外观, or the system's while following it): repaint now.</summary>
    public void ThemeChanged()
    {
        ApplyTheme();
        if (model.Visible) Render();
    }

    /// <summary>
    /// Shows it in front at the entry point's page: 700 × 460 DIP centred on
    /// its screen the first time (<paramref name="height"/> overrides the
    /// height for the CI screenshots).
    /// </summary>
    public void ShowInFront(SettingsDestination destination, double? height = null)
    {
        if (!sized || height != null)
        {
            sized = true;
            double scale = Win32.GetDpiForWindow(Hwnd) / 96.0;
            var client = new SizeInt32((int)Math.Round(ClientWidth * scale), (int)Math.Round(((height ?? ClientHeight) + clientCaptionHeight) * scale));
            AppWindow.ResizeClient(client);
            var size = AppWindow.Size;
            var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            AppWindow.Move(new PointInt32(work.X + Math.Max(0, (work.Width - size.Width) / 2), work.Y + Math.Max(0, (work.Height - size.Height) / 2)));
        }
        if (destination is SettingsDestination.Quotas { Focus: not null }) focusKey = null;
        if (model.Shown(destination)) Render();
        Activate();
        bool fg = Win32.SetForegroundWindow(Hwnd);
        ShellLog.Write($"settings shown foreground={fg}");
        WriteRectFile();
    }

    /// <summary>CI only: the window handle and its client area on screen (the screenshots crop the title bar off for the side-by-side).</summary>
    public void WriteRectFile()
    {
        if (options.SettingsRectFile is not { Length: > 0 } file) return;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            Win32.GetClientRect(Hwnd, out var c);
            var origin = new Win32.POINT(0, 0);
            Win32.ClientToScreen(Hwnd, ref origin);
            var visible = Win32.VisibleRect(Hwnd);
            int captionPixels = (int)Math.Round(clientCaptionHeight * Win32.GetDpiForWindow(Hwnd) / 96.0);
            string text = $"{(long)Hwnd} {origin.X} {origin.Y + captionPixels} {c.Width} {c.Height - captionPixels} {visible.Left} {visible.Top} {visible.Width} {visible.Height}";
            ShellLog.Files.Post("settings rect file", () =>
            {
                try
                {
                    File.WriteAllText(file, text);
                }
                catch (Exception ex)
                {
                    ShellLog.Write("settings rect file: " + ex.GetType().Name);
                }
            });
        });
    }

    // -- rebuild ----------------------------------------------------------------------------------

    private void QueueRender()
    {
        if (renderQueued || !model.Visible) return;
        renderQueued = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            renderQueued = false;
            Render();
        });
    }

    private void Render()
    {
        if (drag?.Active == true)
        {
            // Rebuilding would drop the row being dragged; draw once it is dropped.
            renderAfterDrag = true;
            return;
        }
        if (egressMenu?.IsOpen == true)
        {
            // The open menu hangs on its button: draw once it closes.
            renderAfterMenu = true;
            return;
        }
        focusables.Clear();
        RenderSidebar();
        bool newPage = renderedPage != model.Page;
        renderedPage = model.Page;
        page.Children.Clear();
        rowsForDrag.Clear();
        switch (model.Page)
        {
            case SettingsPage.General: GeneralPage(); break;
            case SettingsPage.Appearance: AppearancePage(); break;
            case SettingsPage.Quotas: QuotasPage(); break;
            case SettingsPage.Sources: SourcesPage(); break;
            case SettingsPage.Sync: SyncPage(); break;
            case SettingsPage.Directories: DirectoriesPage(); break;
            default: AboutPage(); break;
        }
        if (newPage) scroller.ChangeView(null, 0, null, true);
        RestoreFocus();
    }

    /// <summary>Registers a control that keeps the keyboard across a rebuild, named by what it is.</summary>
    private void Focusable(Control c, string key)
    {
        focusables[key] = c;
        c.GotFocus += (_, _) =>
        {
            focusKey = key;
            focusByKeyboard = c.FocusState == FocusState.Keyboard;
        };
    }

    private void RestoreFocus()
    {
        if (focusKey is not string key || !focusables.TryGetValue(key, out var c)) return;
        if (Win32.GetForegroundWindow() != Hwnd) return;
        var state = focusByKeyboard ? FocusState.Keyboard : FocusState.Programmatic;
        DispatcherQueue.TryEnqueue(() => c.Focus(state));
    }

    // -- sidebar (Mac SettingsSidebar, modern) --------------------------------------------------

    private void RenderSidebar()
    {
        sidebarItems.Children.Clear();
        foreach (var p in SettingsRules.Pages) sidebarItems.Children.Add(SidebarItem(p));
        sidebarFooter.Children.Clear();
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(AppIcon(18, small: true));
        sidebarFooter.Children.Add(left);
        if (model.Status is { UpdatesAvailable: false } status)
        {
            left.Children.Add(NumberLine("版本 " + SettingsRules.Version(status), 11, Wt.Regular, Theme.Secondary));
            return;
        }
        left.Children.Add(TextLine(Theme.T("Vibe Usage", 11, Face.Text, Wt.Regular, Theme.Secondary), (11, Face.Text)));
        var version = TextLine(Theme.T(model.Status?.Version ?? "", 11, Face.Mono, Wt.Regular, Theme.Secondary), (11, Face.Mono));
        version.HorizontalAlignment = HorizontalAlignment.Right;
        sidebarFooter.Children.Add(version);
    }

    private RadioButton SidebarItem(SettingsPage p)
    {
        bool selected = model.Page == p;
        // The unselected pages step back to the secondary text in dark only; light keeps them all in the text colour (Mac SettingsView.item).
        var brush = selected || !Theme.Palette.IsDark ? Theme.Text : Theme.Secondary;
        var row = new Grid { Height = 28, Padding = new Thickness(8, 0, 8, 0) };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(PageIcon(p, brush));
        content.Children.Add(TextLine(Theme.T(SettingsRules.Title(p), 13, Face.Text, selected ? Wt.SemiBold : Wt.Medium, brush), (13, Face.Text)));
        row.Children.Add(content);
        // One mark only: a red dot on 数据同步 after a failed sync, visible from every page (maintainer 2026-11-20).
        if (p == SettingsPage.Sync && model.SidebarDot)
        {
            var dot = StatusDot(StatusKind.Error);
            dot.HorizontalAlignment = HorizontalAlignment.Right;
            dot.Margin = new Thickness(0, 0, 2, 0);
            row.Children.Add(dot);
        }
        var wash = new Border { CornerRadius = new CornerRadius(6), Background = selected ? Theme.Selection : Theme.Transparent, Child = row };
        var b = new RadioButton
        {
            Style = (Style)Application.Current.Resources["BareRadioButtonStyle"],
            Content = wash,
            GroupName = "settings-pages",
            IsChecked = selected,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(b, SettingsRules.Title(p));
        b.Checked += (_, _) =>
        {
            if (model.Page == p) return;
            focusKey = "page-" + SettingsRules.Key(p);
            focusByKeyboard = b.FocusState == FocusState.Keyboard;
            model.ShowPage(p);
        };
        b.PointerEntered += (_, _) => { if (!selected) wash.Background = Theme.Solid(Theme.TextC(0.05)); };
        b.PointerExited += (_, _) => { if (!selected) wash.Background = Theme.Transparent; };
        b.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            // ↑ ↓ move between the pages, like a list (handled even if the radio button took the key).
            int i = Array.IndexOf(SettingsRules.Pages, p);
            int next = e.Key switch { Windows.System.VirtualKey.Up => i - 1, Windows.System.VirtualKey.Down => i + 1, _ => -1 };
            if (e.Key is not (Windows.System.VirtualKey.Up or Windows.System.VirtualKey.Down)) return;
            e.Handled = true;
            if (next < 0 || next >= SettingsRules.Pages.Length) return;
            focusKey = "page-" + SettingsRules.Key(SettingsRules.Pages[next]);
            focusByKeyboard = true;
            model.ShowPage(SettingsRules.Pages[next]);
        }), true);
        Focusable(b, "page-" + SettingsRules.Key(p));
        return b;
    }

    /// <summary>The seven SF Symbols of the Mac settings sidebar, in 14-DIP slots.</summary>
    private static FrameworkElement PageIcon(SettingsPage p, Brush brush) => p switch
    {
        SettingsPage.General => Icons.MenuBar(brush),
        SettingsPage.Appearance => Icons.HalfFilledCircle(brush),
        SettingsPage.Quotas => Icons.Gauge(brush),
        SettingsPage.Sources => Icons.Bars(brush),
        SettingsPage.Sync => QuotaIcons.Refresh(brush),
        SettingsPage.Directories => Icons.Folder(brush),
        _ => Icons.Info(brush),
    };

    // -- the app icon (the real one, from the ICO) ----------------------------------------------

    /// <summary>
    /// The app icon as the Mac draws it: the mark (Assets\AppIcon.ico, a black
    /// mark on a clear ground) on a light rounded plate, which keeps it legible
    /// on the dark window (Apple's icon grid: the plate 80.5 % of the box,
    /// corners 22.5 % of the plate).
    /// </summary>
    private FrameworkElement AppIcon(double size, bool small)
    {
        double plate = Math.Round(size * 0.805);
        var box = new Grid { Width = size, Height = size, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
        box.Children.Add(new Border
        {
            Width = plate,
            Height = plate,
            CornerRadius = new CornerRadius(plate * 0.225),
            Background = Theme.VerticalGradient(Theme.Hex(0xFFFFFF), Theme.Hex(0xE4E4E4)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        double mark = Math.Round(plate * 0.62);
        box.Children.Add(new Image
        {
            Width = mark,
            Height = mark,
            Source = small ? iconSmall : iconLarge,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        AutomationProperties.SetAccessibilityView(box, AccessibilityView.Raw);
        return box;
    }

    /// <summary>Decodes Assets\AppIcon.ico (local file, no network): the frames nearest the two sizes drawn.</summary>
    private async void LoadIcons()
    {
        try
        {
            double scale = Win32.GetDpiForWindow(Hwnd) / 96.0;
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            using var stream = await FileRandomAccessStream.OpenAsync(path, FileAccessMode.Read);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var frames = new List<(uint Index, uint Size)>();
            for (uint i = 0; i < decoder.FrameCount; i++)
            {
                var f = await decoder.GetFrameAsync(i);
                frames.Add((i, f.PixelWidth));
            }
            async System.Threading.Tasks.Task<ImageSource> Source(double dip)
            {
                double want = dip * scale;
                frames.Sort((a, b) => a.Size.CompareTo(b.Size));
                var pick = frames.Find(f => f.Size >= want);
                if (pick.Size == 0) pick = frames[^1];
                var frame = await decoder.GetFrameAsync(pick.Index);
                var bitmap = await frame.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
                var source = new SoftwareBitmapSource();
                await source.SetBitmapAsync(bitmap);
                return source;
            }
            iconSmall = await Source(18 * 0.805 * 0.62);
            iconLarge = await Source(68 * 0.805 * 0.62);
            QueueRender();
        }
        catch (Exception ex)
        {
            ShellLog.Write($"settings icon: {ex.GetType().Name}");
        }
    }
}
