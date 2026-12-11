using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using VibeUsage.App.Settings;
using VibeUsage.App.Shell;
using VibeUsage.App.State;
using VibeUsage.Display;
using Windows.UI.Text;

namespace VibeUsage.App.Panel;

internal sealed partial class PanelWindow
{
    private bool drawingClassic;
    private bool classicInstallerStarted;
    private static ClassicPalette Classic => ClassicPalette.For(!Theme.Palette.IsDark);
    private static SolidColorBrush ClassicBrush(uint rgb) => Theme.Solid(Theme.Hex(rgb));
    /// <summary>The frozen panel's text; <paramref name="bold"/> is its font-semibold (CSS 600).</summary>
    private static TextBlock ClassicText(string value, double size, uint color, bool bold = false) =>
        ClassicText(value, size, color, (ushort)(bold ? 600 : 400));

    /// <summary>
    /// The frozen panel's text at a CSS <paramref name="weight"/>: 600 (font-semibold) or 700
    /// (font-bold), which the browser draws in the system face's semibold or bold and, for Chinese,
    /// in YaHei's bold face (it has no semibold); so the Chinese of a 600 or 700 text is asked for 700
    /// here and the rest keeps the weight given (<see cref="CjkText"/>, #167).
    /// </summary>
    private static TextBlock ClassicText(string value, double size, uint color, ushort weight)
    {
        var text = new TextBlock
        {
            FontSize = size, Foreground = ClassicBrush(color),
            FontWeight = new FontWeight { Weight = weight },
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        if (weight < 600 || !CjkText.Has(value)) text.Text = value;
        else
            foreach (var (part, cjk) in CjkText.Split(value))
                text.Inlines.Add(new Run { Text = part, FontWeight = new FontWeight { Weight = cjk ? (ushort)700 : weight } });
        return text;
    }

    // The frozen panel's font-mono uses JetBrains Mono; WinUI can synthesize the heavier weights.
    private static TextBlock ClassicMono(string value, double size, uint color, ushort weight = 400)
    {
        var text = ClassicText(value, size, color);
        text.FontFamily = Theme.Font(Face.Mono, weight == 400 ? Wt.Regular : Wt.Medium).Family;
        text.FontWeight = new FontWeight { Weight = weight };
        return text;
    }

    private static StackPanel Vertical(double gap, params UIElement[] items)
    {
        var stack = new StackPanel { Spacing = gap };
        foreach (var item in items) stack.Children.Add(item);
        return stack;
    }

    private static StackPanel Across(double gap, params UIElement[] items)
    {
        var stack = Vertical(gap, items);
        stack.Orientation = Orientation.Horizontal;
        stack.VerticalAlignment = VerticalAlignment.Center;
        return stack;
    }

    private static Grid Split(FrameworkElement leading, FrameworkElement trailing)
    {
        var grid = new Grid { ColumnSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(trailing, 1);
        grid.Children.Add(leading);
        grid.Children.Add(trailing);
        return grid;
    }

    private static Grid EqualColumns(double gap, params FrameworkElement[] items)
    {
        var grid = new Grid { ColumnSpacing = gap };
        foreach (var item in items)
        {
            Grid.SetColumn(item, grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Children.Add(item);
        }
        return grid;
    }

    private static Border ClassicBox(UIElement child, Thickness pad, uint? fill = null, double radius = 4,
        uint? line = null, double stroke = 1) => new()
    {
        Child = child, Padding = pad, Background = ClassicBrush(fill ?? Classic.Card), BorderBrush = ClassicBrush(line ?? Classic.Rule),
        BorderThickness = new Thickness(stroke), CornerRadius = new CornerRadius(radius),
    };

    private Button ClassicButton(string label, string key, Action action, uint color, uint? fill = null,
        double size = 11, double radius = 4, string? tip = null, bool bold = false)
    {
        var text = ClassicText(label, size, color, bold);
        UIElement face = fill is uint bg ? ClassicBox(text, new Thickness(8, 3, 8, 3), bg, radius, stroke: 0) : text;
        return Bare(face, key, label, action, on => text.Opacity = on ? .8 : 1, tip);
    }

    private static Border ClassicDivider() => new() { Background = ClassicBrush(Classic.Rule), Height = 1 };

    // The frozen panel keeps the last six characters visible in narrow columns.
    private static FrameworkElement ClassicName(string value, double size, uint color)
    {
        if (value.Length <= 6) return ClassicText(value, size, color);
        var label = NameWithTail(value, part => ClassicText(part, size, color));
        ToolTipService.SetToolTip(label, value);
        return label;
    }

    private static FrameworkElement NameWithTail(string value, Func<string, FrameworkElement> part)
    {
        const int tailLength = 6;
        if (value.Length <= tailLength) return part(value);
        var elements = StringInfo.ParseCombiningCharacters(value);
        if (elements.Length <= tailLength) return part(value);
        int tailStart = elements[^tailLength];
        var label = Split(part(value[..tailStart]), part(value[tailStart..]));
        label.ColumnSpacing = 0;
        label.HorizontalAlignment = HorizontalAlignment.Left;
        return label;
    }

    private void RenderClassic()
    {
        classicClockMeters.Clear();
        classicUsageShape = null;
        classicSyncText = null;
        classicSyncLine = null;
        classicFooterRefresh = null;
        classicQuotaSection = null;
        classicSectionShape = null;
        classicQuotaFollow = null;
        classicBanner = null;
        classicAnchor = null;
        menuLayer.Children.Clear();
        if (!drawingClassic)
        {
            drawingClassic = true;
            HideTooltip();
            HideUsageFloat();
            remainderLayer.Children.Clear();
            scroller.ChangeView(null, 0, null, true);
        }
        focusables.Clear();
        usageFocusKeys.Clear();
        cards.Children.Clear();
        headerHost.Children.Clear();
        rowHost.Children.Clear();
        footerHost.Children.Clear();
        root.Background = ClassicBrush(Classic.Panel);
        scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        cards.Padding = new Thickness(16);
        cards.Spacing = model.IsConfigured ? 14 : 16;
        // At its own height, not stretched to the middle's: signed out the panel follows the cards
        // (ClassicSizing), and a stack stretched to the old height would not report getting shorter
        // (the code going away, a failure). The panel's background is the root's, so nothing shows.
        cards.VerticalAlignment = VerticalAlignment.Top;
        headerHost.Children.Add(Vertical(0, ClassicHeader(), ClassicDivider()));
        // Signed out there is no footer, as on the Mac (ClassicSizing).
        if (ClassicSizing.ShowsFooter(model.IsConfigured)) footerHost.Children.Add(ClassicFooterBand());
        classicBanner = StylePreference.InviteBannerEnabled && model.Style.Invite ? StyleBanner(true) : null;
        if (classicBanner != null) cards.Children.Add(classicBanner);
        if (ClassicAlert() is { } alert) cards.Children.Add(alert);
        // 「显示订阅配额」 off: no quota section and no rule under it (Mac PopoverView.rateLimitSection).
        classicQuotaSection = model.ShowQuotaSection ? ClassicQuotas() : null;
        if (classicQuotaSection != null) cards.Children.Add(classicQuotaSection);
        foreach (var part in ClassicUsageParts()) cards.Children.Add(part);
        ClassicUsageState();
    }

    /// <summary>The invite banner as drawn (its buttons stay when the usage part is drawn again).</summary>
    private FrameworkElement? classicBanner;

    /// <summary>A refresh that failed: the figures shown may be old (above the quotas, as in the frozen panel).</summary>
    private TextBlock? ClassicAlert()
    {
        if (!model.IsConfigured || model.ClassicError is not { } error) return null;
        var alert = ClassicText("用量刷新失败，当前显示可能是旧数据：" + error, 11, Classic.RefreshError);
        alert.TextWrapping = TextWrapping.Wrap;
        alert.MaxLines = 2;
        ToolTipService.SetToolTip(alert, error);
        return alert;
    }

    /// <summary>
    /// The usage part under the quotas: the rule, then sign-in, the figures (controls,
    /// summary, trend, distributions), 暂无数据, or the blocks of a first read.
    /// </summary>
    private List<UIElement> ClassicUsageParts()
    {
        var parts = new List<UIElement>();
        bool quotas = model.ShowQuotaSection;
        classicUsageShape = null;
        if (!model.IsConfigured)
        {
            if (quotas) parts.Add(ClassicDivider());
            parts.Add(ClassicLogin());
        }
        else if (model.ClassicHasData == true)
        {
            if (quotas) parts.Add(ClassicDivider());
            parts.Add(ClassicControls());
            var data = ClassicFiguresShown();
            classicUsageShape = ClassicClock.UsageShape(data);
            parts.Add(ClassicSummary(data));
            parts.Add(ClassicTrend(data));
            parts.Add(ClassicDistributions(data));
        }
        else if (model.ClassicHasData == false || model.ClassicError != null)
        {
            var empty = Vertical(10, Icons.Fluent("\uE715", 32, ClassicBrush(Classic.EmptyIcon)),
                ClassicText("暂无数据", 15, Classic.EmptyTitle), ClassicText("使用 AI 编程工具后数据将自动同步", 13, Classic.Caption));
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            foreach (FrameworkElement child in empty.Children) child.HorizontalAlignment = HorizontalAlignment.Center;
            empty.VerticalAlignment = VerticalAlignment.Center;
            parts.Add(Body(200, empty));
        }
        else
        {
            if (quotas) parts.Add(ClassicDivider());
            Border Block(double h) => ClassicBox(new Grid { Height = h - 2 }, new Thickness(0));
            parts.Add(EqualColumns(8, Block(70), Block(70), Block(70), Block(70)));
            parts.Add(Block(238));
            parts.Add(Vertical(10, EqualColumns(10, Block(190), Block(190)), EqualColumns(10, Block(190), Block(190))));
        }
        return parts;
    }

    /// <summary>
    /// What the usage part's state puts over the cards: while a period loads over figures,
    /// every card at 72 % and the 加载中 pill over the scrolling middle; a filter list
    /// whose button is gone closes.
    /// </summary>
    private void ClassicUsageState()
    {
        if (model.IsConfigured && model.ClassicHasData == true && model.ClassicLoading)
            foreach (UIElement child in cards.Children) child.Opacity = .72;
        else
            foreach (var kept in new[] { classicBanner, classicQuotaSection }) if (kept != null) kept.Opacity = 1;
        rowHost.Children.Clear();
        if (model.IsConfigured && (model.ClassicLoading || model.ClassicHasData == null && model.ClassicError == null))
        {
            var pill = ClassicBox(Across(8, Icons.Spinner(14, Classic.Spinner), ClassicText("加载中", 12, Classic.LoadingLabel)), new Thickness(12, 8, 12, 8),
                Classic.LoadingFill, 16, Classic.LoadingBorder);
            pill.HorizontalAlignment = HorizontalAlignment.Center;
            pill.VerticalAlignment = VerticalAlignment.Top;
            pill.Margin = new Thickness(0, 90, 0, 0);
            rowHost.Children.Add(pill);
            // Overlay the scrolling middle without changing the header's height.
            Grid.SetRow(rowHost, 2);
            Canvas.SetZIndex(rowHost, 1);
            rowHost.IsHitTestVisible = false;
        }
        else ResetClassicOverlay();
        if (classicDropdown != null && classicAnchor == null) CloseMenu(redraw: false);
    }

    /// <summary>
    /// A usage or activity reading reaches the classic panel (#163): its usage part (the
    /// alert, the figures and their controls) is drawn again alone; the header, the invite
    /// banner, the quotas and the footer stay. The keyboard goes back by its key; an open
    /// filter list hangs from its new button.
    /// </summary>
    private void RefreshClassicUsage()
    {
        var previousKey = focusKey;
        bool previousKeyboard = focusByKeyboard;
        bool had = HasFocusWithin(cards) && !(classicQuotaSection != null && HasFocusWithin(classicQuotaSection)) && !(classicBanner != null && HasFocusWithin(classicBanner));
        for (int i = cards.Children.Count - 1; i >= 0; i--)
        {
            var child = cards.Children[i];
            if (!ReferenceEquals(child, classicQuotaSection) && !ReferenceEquals(child, classicBanner)) cards.Children.RemoveAt(i);
        }
        classicAnchor = null;
        menuLayer.Children.Clear();
        if (ClassicAlert() is { } alert) cards.Children.Insert(classicBanner != null ? 1 : 0, alert);
        foreach (var part in ClassicUsageParts()) cards.Children.Add(part);
        ClassicUsageState();
        if (had) RestoreFocus(previousKey, previousKeyboard);
        ShellLog.Write("classic usage: drawn again alone");
    }

    private void ResetClassicOverlay()
    {
        Grid.SetRow(rowHost, 1);
        Canvas.SetZIndex(rowHost, 0);
        rowHost.IsHitTestVisible = true;
    }

    private Grid ClassicHeader()
    {
        // The frozen panel's title is font-bold (HeaderBar), as is Mac PopoverView's.
        var title = Across(6, ClassicText("Vibe Usage", 15, Classic.Text, 700));
        if (model.Status?.IsDev == true) title.Children.Add(ClassicMono("DEBUG", 10, Classic.DebugBadge, 700));
        if (model.UpdateOffer != null)
        {
            var label = classicInstallerStarted ? "正在启动安装…" :
                model.UpdatePhase == UpdatePhase.Failed ? model.InstallError + "，点此重试" : model.PanelUpdateButton.Label;
            var update = ClassicButton(label, "update", async () => {
                await model.InstallUpdateAsync();
                classicInstallerStarted = model.UpdatePhase == UpdatePhase.Installing;
                Render();
            }, Classic.UpdateBadge, Classic.UpdateBadgeFill, 10, tip: model.UpdatePhase == UpdatePhase.Idle ? $"发现新版本 {model.UpdateOffer.Version}，点击更新" : label);
            update.IsEnabled = model.UpdatePhase != UpdatePhase.Installing;
            update.MaxWidth = 180;
            title.Children.Add(update);
        }
        Button Link(string label, string key, string page) => Bare(ClassicBox(Across(3,
            ClassicText(label, 11, Classic.SecondaryText), Icons.ArrowUpRight(ClassicBrush(Classic.SecondaryText))),
            new Thickness(8, 3, 8, 3), Classic.HeaderButton, 4, Classic.HeaderButtonBorder, .5), key, label, () => model.OpenWeb(page));
        var web = Link("详情", "web", "usage");
        var rank = Link("排行榜", "rank", "rank");
        web.IsEnabled = rank.IsEnabled = !string.IsNullOrEmpty(model.Status?.ApiUrl);
        var row = Split(title, Across(6, web, rank, ClassicButton("设置", "settings",
            () => SettingsRequested?.Invoke(SettingsDestination.Default), Classic.SecondaryText, Classic.SettingsButton)));
        // Centred between the window's top edge and the rule, as Mac PopoverView.headerBar after
        // vibe-usage-app#302 (10 and 10, not the frozen panel's pt-3 pb-2): the same 20 in all,
        // so the header and the scrolling middle keep their heights.
        row.Padding = new Thickness(16, 10, 16, 10);
        return row;
    }

    /// <summary>The footer with its rule above, signed in only (<see cref="ClassicSizing.ShowsFooter"/>).</summary>
    private StackPanel ClassicFooterBand() => Vertical(0, ClassicDivider(), ClassicFooter());

    private Grid ClassicFooter()
    {
        bool busy = model.IsConfigured && model.Sync.Status == "syncing";
        bool failed = model.IsConfigured && model.Sync.Status == "error";
        string sync = ClassicClock.SyncText(model.IsConfigured, model.Sync.Status, model.Sync.Message, model.LastSuccessfulSync, model.Now);
        Button ActionButton(string label, string glyph, string key, Action action) => Bare(Across(4,
            Icons.Fluent(glyph, 12, ClassicBrush(Classic.SecondaryText)), ClassicText(label, 11, Classic.SecondaryText)), key, label, action);
        var refresh = ActionButton("更新数据", "\uE72C", "sync", () => {
            if (SyncBusy)
            {
                ShellLog.Write("update data ignored: syncing");
                return;
            }
            if (model.IsConfigured) model.TriggerSync();
            model.RefreshQuotas(null);
        });
        // Waits enabled, so the keyboard stays on it and never lands on 「关闭」 (SetSyncWaiting).
        SetSyncWaiting(refresh, busy, dim: false);
        classicSyncText = ClassicText(sync, 11, Classic.Caption);
        classicSyncLine = Across(6, Icons.ClassicSyncMark(busy, failed, Classic), classicSyncText);
        classicSyncMark = (busy, failed);
        classicFooterRefresh = refresh;
        var row = Split(classicSyncLine, Across(12, refresh, ActionButton("关闭", Icons.Power, "quit", QuitFromFooter)));
        // Already centred between the rule and the window's bottom edge, 31 in all, as Mac's after #302.
        row.Padding = new Thickness(16, 8, 16, 8);
        return row;
    }

    // -- the panel's clock (#161) -------------------------------------------------------------------

    /// <summary>The footer's left words as drawn, and the usage part's <see cref="ClassicClock.UsageShape"/> (null without one).</summary>
    private TextBlock? classicSyncText;
    private string? classicUsageShape;

    /// <summary>The usage the classic panel draws: the dates being edited, or the selected period.</summary>
    private ClassicUsage ClassicFiguresShown() =>
        model.ClassicFigures(editingClassicDates && classicFrom is { } from && classicTo is { } to ? new UsageRange(from, to) : null);

    /// <summary>
    /// A tick of the panel's clock on the classic panel, as the frozen Tauri
    /// panel's React re-render did it: 「上次同步: N 分钟前」 and each quota
    /// meter's elapsed bar and hover lines change in place. False when the
    /// usage part's slots or totals moved on (a new hour, the 24 hours sliding):
    /// that part needs drawing again. A new day, signed in, is read again as a new
    /// selection, which draws the whole panel (<see cref="AppModel.PanelClockTick"/>).
    /// </summary>
    private bool ClassicClockTick(DateTimeOffset now)
    {
        ClassicMetersClockTick(now);
        // The relative time moves on in place; a new sync state too (its own event redraws it anyway).
        RefreshClassicFooter();
        return classicUsageShape == null || ClassicClock.UsageShape(ClassicFiguresShown()) == classicUsageShape;
    }

    /// <summary>The classic sync line as drawn (its mark and words in a row), the state its mark shows, and 「更新数据」.</summary>
    private StackPanel? classicSyncLine;
    private (bool Busy, bool Failed) classicSyncMark;
    private Button? classicFooterRefresh;
    /// <summary>The classic quotas as drawn, which a reading draws again alone.</summary>
    private FrameworkElement? classicQuotaSection;
    /// <summary>The open filter list waiting for the quotas' new height, to follow its button.</summary>
    private (FrameworkElement Section, SizeChangedEventHandler Placed)? classicQuotaFollow;

    /// <summary>
    /// A change reached these parts of the classic panel (#163; the frozen
    /// Tauri panel re-rendered through React, which changes only what differs):
    /// the header drawn again, the quotas drawn again alone, the footer in place,
    /// a usage reading's usage part drawn again alone (<see cref="RefreshClassicUsage"/>).
    /// A new usage selection, and anything wider, draws the whole classic panel as before.
    /// </summary>
    private void RefreshClassic(PanelArea area)
    {
        if (area.HasFlag(PanelArea.Usage))
        {
            Render();
            return;
        }
        if (area.HasFlag(PanelArea.UsageData)) RefreshClassicUsage();
        // Read before the old controls go: taking one away hands the keyboard to a neighbour, which takes the key.
        var previousKey = focusKey;
        bool previousKeyboard = focusByKeyboard;
        if (area.HasFlag(PanelArea.Header))
        {
            bool had = HasFocusWithin(headerHost);
            focusables.Remove("update");
            headerHost.Children.Clear();
            headerHost.Children.Add(Vertical(0, ClassicHeader(), ClassicDivider()));
            if (had) RestoreFocus(previousKey, previousKeyboard);
        }
        // 「显示订阅配额」 off: no quotas to draw (turning it on or off is a settings change that draws the panel).
        if (area.HasFlag(PanelArea.Quotas) && model.ShowQuotaSection)
        {
            int at = classicQuotaSection == null ? -1 : cards.Children.IndexOf(classicQuotaSection);
            if (at < 0)
            {
                Render();
                return;
            }
            var old = classicQuotaSection!;
            double height = old.ActualHeight;
            // A reading changes the quotas in place where it can, so a hover line that is up stays up.
            int? redrawn = RefreshClassicQuotasInPlace(previousKey, previousKeyboard);
            if (redrawn == null)
            {
                bool had = HasFocusWithin(old);
                ShellLog.Write("classic quotas: drawn again");
                classicClockMeters.Clear();
                var fresh = ClassicQuotas();
                classicQuotaSection = fresh;
                cards.Children.RemoveAt(at);
                cards.Children.Insert(at, fresh);
                if (had) RestoreFocus(previousKey, previousKeyboard);
            }
            var section = classicQuotaSection!;
            // An open filter list hangs from its button: once layout has placed the new quotas, if they
            // changed height (the button below moved), the list follows.
            // One waits at a time: a reading before the last one was laid out replaces it.
            if (classicAnchor != null && redrawn != 0)
            {
                if (classicQuotaFollow is { } waiting) waiting.Section.SizeChanged -= waiting.Placed;
                SizeChangedEventHandler placed = null!;
                placed = (_, args) =>
                {
                    section.SizeChanged -= placed;
                    classicQuotaFollow = null;
                    if (classicAnchor is { } anchor && Math.Abs(args.NewSize.Height - height) > 0.5) RenderClassicDropdown(anchor, new RoutedEventArgs());
                };
                section.SizeChanged += placed;
                classicQuotaFollow = (section, placed);
            }
        }
        if (area.HasFlag(PanelArea.Footer)) RefreshClassicFooter();
    }

    /// <summary>The classic footer in place: its words, its mark when the state changed, whether 「更新数据」 waits.</summary>
    private void RefreshClassicFooter()
    {
        // Signed out there is no footer to change (ClassicSizing); one left from before goes.
        if (!ClassicSizing.ShowsFooter(model.IsConfigured))
        {
            if (footerHost.Children.Count > 0) RenderFooter();
            return;
        }
        if (classicSyncText is not { } text || classicSyncLine is not { } line || classicFooterRefresh is not { } refresh)
        {
            RenderFooter();
            return;
        }
        bool busy = model.IsConfigured && model.Sync.Status == "syncing";
        bool failed = model.IsConfigured && model.Sync.Status == "error";
        var sync = ClassicClock.SyncText(model.IsConfigured, model.Sync.Status, model.Sync.Message, model.LastSuccessfulSync, model.Now);
        if (text.Text != sync) text.Text = sync;
        if (classicSyncMark != (busy, failed))
        {
            line.Children.RemoveAt(0);
            line.Children.Insert(0, Icons.ClassicSyncMark(busy, failed, Classic));
            classicSyncMark = (busy, failed);
        }
        SetSyncWaiting(refresh, busy, dim: false);
    }

    private FrameworkElement StyleBanner(bool invite)
    {
        // The new panel's switch-back notice keeps its own colours, not the classic panel's. Light
        // (Mac ModernSwitchBackBanner): a 6 % text fill, secondary text, a tertiary ×, each as the
        // opaque colour it makes on the light panel.
        bool dark = Theme.Palette.IsDark;
        uint noticeText = dark ? 0xCFD1D3u : 0x55585Bu, dismissText = dark ? 0x808080u : 0x6C6F72u;
        uint noticeFill = dark ? 0x22262Au : 0xD8DADDu, noticeLine = dark ? 0x292929u : 0xD8DADDu;
        var body = invite ? Split(ClassicText("Vibe Usage 有新版皮肤了，要不要试试看？", 12, Classic.NoticeText),
            Across(4, ClassicButton("先不用", "style-dismiss", () => model.ChangeStyle(s => s.Dismiss()), Classic.ActionLabel),
                ClassicButton("切换新版", "style-try", () => model.ChangeStyle(s => s.TryModern()), Classic.ProminentLabel, Classic.ProminentFill, 12, 12)))
            : Split(ClassicButton("想换回经典，可以在 设置 → 外观 → 样式 里切换", "style-settings", () => {
                model.ChangeStyle(s => s.Dismiss());
                SettingsRequested?.Invoke(new SettingsDestination.OnPage(SettingsPage.Appearance));
            }, noticeText, size: 13), ClassicButton("×", "style-dismiss", () => model.ChangeStyle(s => s.Dismiss()), dismissText, tip: "关闭"));
        return invite ? ClassicBox(body, new Thickness(10, 6, 7, 6), Classic.Inset, 4, Classic.InsetBorder)
            : ClassicBox(body, new Thickness(10, 6, 7, 6), noticeFill, 10, noticeLine);
    }

    private FrameworkElement ClassicLogin()
    {
        var stack = Vertical(8, ClassicText("用量统计（可选）", 13, Classic.SignInTitle, true),
            ClassicText(model.ShowQuotaSection ? "登录 Vibe Usage 后可同步 Token 与查看统计；不影响上方订阅配额。" : "登录 Vibe Usage 后可同步 Token 与查看统计。",
                11, Classic.SignInDetail));
        if (model.LinkCode != null)
        {
            stack.Children.Add(ClassicText("请确认浏览器中显示的验证码与下方一致", 12, Classic.SignInInstruction));
            stack.Children.Add(ClassicText("验证码", 10, Classic.CodeLabel));
            stack.Children.Add(ClassicMono(model.LinkCode, 22, Classic.Text, 600));
        }
        if (model.LinkError != null) stack.Children.Add(ClassicText(model.LinkError, 12, Classic.Error));
        var label = model.Linking ? "等待浏览器确认…" : "登录并链接数据";
        // The frozen panel's button is font-medium (500), which the browser draws in YaHei's regular face.
        var face = ClassicText(label, 13, Classic.ProminentLabel);
        face.HorizontalAlignment = HorizontalAlignment.Center;
        var login = Bare(ClassicBox(face, new Thickness(8), Classic.ProminentFill, 6), "link", label, () => _ = model.StartLinkAsync());
        login.HorizontalAlignment = HorizontalAlignment.Stretch;
        login.IsEnabled = !model.Linking;
        stack.Children.Add(login);
        if (model.Linking) stack.Children.Add(ClassicButton("取消，重新开始", "cancel-link", () => _ = model.CancelLinkAsync(), Classic.ActionLabel));
        return ClassicBox(stack, new Thickness(12));
    }
}
