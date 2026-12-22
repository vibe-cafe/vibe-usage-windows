using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using VibeUsage.App.Shell;
using VibeUsage.App.State;
using VibeUsage.Display;

namespace VibeUsage.App.Panel;

/// <summary>
/// What the panel draws from <see cref="State.AppModel"/>. Period, filter and
/// activity changes update the usage cards. The header (Mac <c>ModernHeaderBar</c>),
/// the scrolling cards, the footer (<c>ModernFooterBar</c>), sizes and type
/// from the Mac theme. The 订阅配额 card is <c>QuotaCard.cs</c> (one row per
/// subscription, #145 W2); 近期消耗 is <c>RecentUsage.cs</c> with
/// its filter menu in <c>UsageMenu.cs</c>, and 展开详情 is
/// <c>DetailsCards.cs</c> (#96).
///
/// Every control is a real <see cref="Button"/> with a Narrator name, so
/// keyboard focus, Enter/Space and the Windows focus ring work from the start.
/// </summary>
internal sealed partial class PanelWindow
{
    private readonly Dictionary<string, Control> focusables = [];
    private readonly HashSet<string> usageFocusKeys = [];
    private bool buildingFixedControls;
    private string? focusKey;
    private bool focusByKeyboard;
    private bool showFocusVisuals;
    private string? lastSyncKind;
    /// <summary>Cards a usage-only redraw keeps at the top: the switch-back banner and the 订阅配额 card, when shown.</summary>
    private int fixedCards;

    private void Render(bool usageOnly = false)
    {
        ApplyChrome();
        var now = model.Now;
        // Removing the focused control can move focus to the new header.
        // Restore the user's target from before the tree was replaced.
        var previousKey = focusKey;
        bool previousKeyboard = focusByKeyboard;
        if (model.Classic)
        {
            RenderClassic();
            RestoreFocus(previousKey, previousKeyboard);
            return;
        }
        if (drawingClassic)
        {
            drawingClassic = false;
            ResetClassicOverlay();
            CloseMenu(redraw: false);
            editingClassicDates = false;
            cards.Padding = new Thickness(Theme.CardInset, 0, Theme.CardInset, 0);
            cards.Spacing = Theme.CardSpacing;
            cards.VerticalAlignment = VerticalAlignment.Stretch;
            root.Background = Theme.Solid(Theme.Panel);
            scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            scroller.ChangeView(null, 0, null, true);
            usageOnly = false;
        }
        if (usageOnly)
        {
            if (previousKey == null || !usageFocusKeys.Contains(previousKey)) previousKey = null;
            foreach (var key in usageFocusKeys) focusables.Remove(key);
        }
        else focusables.Clear();
        usageFocusKeys.Clear();
        HideUsageFloat();
        remainderRows.Clear();
        filterButton = null;
        if (!usageOnly)
        {
            buildingFixedControls = true;
            var quota = model.QuotaDisplay(now);
            headerHost.Children.Clear();
            headerHost.Children.Add(Header());
            rowHost.Children.Clear();
            // The 4 DIP under the header (Mac ModernPanelView); the 概览 row is gone (12-04 design).
            rowHost.Children.Add(new Grid { Height = 4 });
            // 「显示订阅配额」 off hides the card.
            bool quotas = model.ShowQuotaSection;
            DetachQuotaRows();
            cards.Children.Clear();
            var quotaCard = quotas ? QuotaCard(quota) : null;
            if (quotaCard == null) ForgetQuotaCard();
            if (model.Style.SwitchBack)
                cards.Children.Add(quotaCard != null ? Vertical(Theme.CardSpacing, StyleBanner(false), quotaCard) : StyleBanner(false));
            else if (quotaCard != null) cards.Children.Add(quotaCard);
            fixedCards = cards.Children.Count;
            buildingFixedControls = false;
        }
        else
        {
            while (cards.Children.Count > fixedCards) cards.Children.RemoveAt(cards.Children.Count - 1);
        }
        // 近期消耗 carries 「› 详情」 and, open (or folding away), the box in detailHost.
        cards.Children.Add(UsageCard(now));
        if (!(model.IsConfigured && model.Panel.DetailsExpanded))
        {
            if (!retainDetails)
            {
                detailHost.Children.Clear();
                DetachDetails();
            }
            if (openRemainder != null)
            {
                openRemainder = null;
                remainderLayer.Children.Clear();
                remainderList = null;
            }
        }
        if (!model.Panel.FilterMenuOpen) menuLayer.Children.Clear();
        // A new period or filter can leave no 「其余 N 个」 on the card whose list is open: close it.
        if (openRemainder is { } open && !remainderRows.ContainsKey(open))
        {
            ShellLog.Write($"remainder {open} closed (no longer in the ranking)");
            openRemainder = null;
            remainderLayer.Children.Clear();
            remainderList = null;
        }
        ApplyPendingSwitch();
        if (!usageOnly)
        {
            buildingFixedControls = true;
            footerHost.Children.Clear();
            footerHost.Children.Add(Footer());
            buildingFixedControls = false;
        }
        RestoreFocus(previousKey, previousKeyboard);
        if (tooltip != null) DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, PlaceTooltip);
        else HideTooltip();
    }

    /// <summary>
    /// 订阅配额 drawn again alone, when a reading or the panel's clock found it in a
    /// new frame (subscriptions enabled or reordered, a pick, 「其余 N 个」's badge or
    /// contents; <see cref="RefreshQuotaCard"/>): the header, 近期消耗 and the
    /// footer stay, so 近期消耗 stays off the clock. The keyboard and a popover
    /// come back as after any rebuild.
    /// </summary>
    private void RenderQuotaCard()
    {
        if (model.Classic || !model.ShowQuotaSection || fixedCards == 0 || cards.Children.Count <= fixedCards)
        {
            Render();
            return;
        }
        var previousKey = focusKey;
        bool previousKeyboard = focusByKeyboard;
        buildingFixedControls = true;
        DetachQuotaRows();
        var quotaCard = QuotaCard(model.QuotaDisplay(model.Now));
        UIElement fixedCard = model.Style.SwitchBack ? Vertical(Theme.CardSpacing, StyleBanner(false), quotaCard) : quotaCard;
        cards.Children.RemoveAt(0);
        cards.Children.Insert(0, fixedCard);
        buildingFixedControls = false;
        RestoreFocus(previousKey, previousKeyboard);
        if (tooltip != null) DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, PlaceTooltip);
        else HideTooltip();
    }

    /// <summary>
    /// Registers a control that keeps the keyboard across a rebuild (a
    /// backend event, a click, 订阅配额 changing shape on the panel's clock): the key names it by what it is (a
    /// product, an allowance), not by its place, so the same control gets
    /// the focus back.
    /// </summary>
    private void Focusable(Control c, string key)
    {
        focusables[key] = c;
        if (!buildingFixedControls) usageFocusKeys.Add(key);
        c.GotFocus += (_, _) =>
        {
            // XAML handing the keyboard on from a control that waits is not the user moving it.
            if (HoldsLentFocus(c)) return;
            focusKey = key;
            focusByKeyboard = c.FocusState == FocusState.Keyboard;
        };
    }

    // Activation and rebuilding the header can give a button keyboard focus
    // before FocusFirst runs. Keep the opening modality on replacement controls too.
    public void SetFocusVisuals(bool show)
    {
        if (showFocusVisuals == show) return;
        showFocusVisuals = show;
        foreach (var button in focusables.Values.OfType<Button>()) button.UseSystemFocusVisuals = show;
    }

    /// <summary>
    /// The keyboard a control that waits in place lent on (#164): disabled while it has the
    /// keyboard, the control loses it to the next one (XAML moves focus at once and raises
    /// GotFocus later, the disabled control's own first); it comes back once the control takes
    /// clicks again, if it is still where XAML put it.
    /// </summary>
    private sealed class LentFocus(Control owner, FocusState state)
    {
        public Control Owner { get; } = owner;
        public FocusState State { get; } = state;
        /// <summary>Where XAML put the keyboard, once read (null: nowhere).</summary>
        public object? HandedTo { get; set; }
        public bool Read { get; set; }
    }
    private LentFocus? lentFocus;

    /// <summary>
    /// <paramref name="c"/> only holds the keyboard a waiting control lent it (or is that control,
    /// whose late GotFocus arrives once it is disabled): its focus is not the user's move, so no key
    /// changes and no row lights or hangs its popover.
    /// </summary>
    private bool HoldsLentFocus(object c) =>
        lentFocus is { } lent && (ReferenceEquals(c, lent.Owner) || !lent.Read || ReferenceEquals(c, lent.HandedTo));

    /// <summary>
    /// 「刷新额度」 while quotas read: the control waits in place, disabled as on the Mac. One that
    /// had the keyboard (a click, Enter, Narrator's invoke) takes it back when it is enabled again,
    /// unless the user moved the keyboard meanwhile. 「更新数据」 waits otherwise (<see cref="SetSyncWaiting"/>).
    /// </summary>
    private void SetWaiting(Control c, bool waiting)
    {
        if (waiting)
        {
            if (!c.IsEnabled) return;
            var lent = c.FocusState == FocusState.Unfocused ? null : new LentFocus(c, c.FocusState);
            if (lent != null) lentFocus = lent;
            c.IsEnabled = false;
            if (lent == null) return;
            void ReadWhere()
            {
                lent.HandedTo = c.XamlRoot == null ? null : FocusManager.GetFocusedElement(c.XamlRoot);
                lent.Read = true;
            }
            if (c.XamlRoot != null && !ReferenceEquals(FocusManager.GetFocusedElement(c.XamlRoot), c)) ReadWhere();
            else DispatcherQueue.TryEnqueue(ReadWhere);
            return;
        }
        if (c.IsEnabled) return;
        c.IsEnabled = true;
        if (lentFocus is not { } back || !ReferenceEquals(back.Owner, c)) return;
        lentFocus = null;
        var now = c.XamlRoot == null ? null : FocusManager.GetFocusedElement(c.XamlRoot);
        if (now == null || ReferenceEquals(now, back.HandedTo))
            c.Focus(back.State == FocusState.Keyboard && showFocusVisuals ? FocusState.Keyboard : FocusState.Pointer);
    }

    /// <summary>
    /// 「更新数据」 while syncing, in both panels: it waits in place but stays enabled, so the keyboard
    /// stays on it. Disabled, XAML hands the keyboard on to the next control, which there is 「退出」
    /// (classic 「关闭」): a second Enter would quit the app. Meanwhile it takes no click
    /// (<see cref="SyncBusy"/>), Narrator reads it as 正在更新 (its item status), and the new panel
    /// dims it as Mac's disabled one (0.48), without lighting under the pointer.
    /// </summary>
    private static void SetSyncWaiting(Button button, bool syncing, bool dim)
    {
        AutomationProperties.SetItemStatus(button, syncing ? "正在更新" : "");
        if (dim) button.Opacity = syncing ? 0.48 : 1;
    }

    /// <summary>A sync is under way: 「更新数据」 waits (<see cref="SetSyncWaiting"/>).</summary>
    private bool SyncBusy => model.IsConfigured && model.Sync.Status == "syncing";

    /// <summary>After a rebuild, the control the user just used or moved to keeps the keyboard, if the panel has it.</summary>
    private void RestoreFocus(string? key, bool keyboard)
    {
        if (key == null || !focusables.TryGetValue(key, out var b)) return;
        if (Win32.GetForegroundWindow() != Hwnd) return;
        var state = showFocusVisuals && keyboard ? FocusState.Keyboard : FocusState.Pointer;
        DispatcherQueue.TryEnqueue(() => b.Focus(state));
    }

    // -- header (136a) ------------------------------------------------------------------------

    private UIElement Header()
    {
        // The links keep their centre at y=22; the × uses the space above and below them.
        var g = new Grid { Height = 40, Padding = new Thickness(Theme.TextInset, 6, Theme.CardInset, 2) };
        double baseline = Theme.BaselineIn(20, (13, Face.Text));
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Height = 20,
            VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(Theme.AtBaseline(Theme.T("Vibe Usage", 13, Face.Text, Wt.SemiBold, Theme.Text, -0.13), baseline));
        bool busy = model.UpdatePhase == Settings.UpdatePhase.Installing;
        bool showUpdate = model.Status?.UpdatesAvailable == true && (model.UpdateOffer != null || busy);
        if (showUpdate)
        {
            var (label, toolTip) = model.PanelUpdateButton;
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            content.Children.Add(busy ? Icons.Spinner(10) : Theme.T("↑", 10, weight: Wt.SemiBold));
            content.Children.Add(Theme.T(label, 11, weight: Wt.Medium));
            var chip = new Border { Background = Theme.Chip, Height = 18, CornerRadius = new CornerRadius(9),
                Padding = new Thickness(6, 0, 8, 0), Child = content };
            var update = Bare(chip, "update", label, () => _ = model.InstallUpdateAsync(), tooltip: toolTip);
            update.IsEnabled = !busy && !model.CheckingUpdate;
            title.Children.Add(update);
        }
        // 「正在下载更新…」 leaves no room beside it, and the app restarts once the download is done.
        if (model.YearReviewYear is { } year && !busy) title.Children.Add(YearReviewEntry(year));
        g.Children.Add(title);

        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, HorizontalAlignment = HorizontalAlignment.Right };
        links.Children.Add(WebLink("网页版", "web", "usage", baseline));
        links.Children.Add(WebLink("排行榜", "rank", "rank", baseline));
        var settings = Theme.T("设置", 13, Face.Text, Wt.Regular, Theme.Secondary);
        links.Children.Add(Bare(Sized(Theme.AtBaseline(settings, baseline), 20), "settings", "设置",
            () => SettingsRequested?.Invoke(Settings.SettingsDestination.Default), Lights(Theme.Secondary, b => settings.Foreground = b)));
        var cancel = Icons.Fluent(Icons.Cancel, 12, Theme.Secondary);
        var dismiss = Bare(cancel, "dismiss", "收起面板", DismissFromHeader,
            Lights(Theme.Secondary, b => cancel.Foreground = b), "收起");
        dismiss.Width = dismiss.Height = 32;
        links.Children.Add(dismiss);
        g.Children.Add(links);
        return g;
    }

    /// <summary>
    /// 「2026 年终总结 ↗」, when the server switched it on (<see cref="AppModel.YearReviewYear"/>): the same capsule
    /// as 「发现更新」 (Mac <c>ModernHeaderBar</c>, vibe-usage-app#301: primary colour, 11 medium, 18 DIP high,
    /// 8 DIP after what is before it, 8 DIP inside), with the web links' arrow at 0.8. It opens the page in the
    /// default browser as 「网页版」 does. Only this method draws it: moving the entry elsewhere is moving the one
    /// call in <see cref="Header"/>.
    /// </summary>
    private Button YearReviewEntry(int year)
    {
        string title = $"{year} 年终总结";
        var arrow = Icons.ArrowUpRight(new SolidColorBrush(Theme.TextC(0.8)));
        arrow.VerticalAlignment = VerticalAlignment.Center;
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        // Set as 「发现更新」's words are, so the two capsules side by side read on one line.
        content.Children.Add(Theme.T(title, 11, weight: Wt.Medium));
        content.Children.Add(arrow);
        var chip = new Border { Background = Theme.Chip, Height = 18, CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8, 0, 8, 0), Child = content };
        var entry = Bare(chip, "year-review", title, () => _ = model.OpenYearReviewAsync());
        AutomationProperties.SetHelpText(entry, "在浏览器中打开");
        return entry;
    }

    private Button WebLink(string title, string key, string path, double baseline)
    {
        var text = Theme.T(title, 13, Face.Text, Wt.Regular, Theme.Secondary);
        var arrowBrush = new SolidColorBrush(Theme.TextC(0.62 * 0.8));
        var arrow = Icons.ArrowUpRight(arrowBrush);
        arrow.VerticalAlignment = VerticalAlignment.Top;
        arrow.Margin = new Thickness(3, 7, 0, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Theme.AtBaseline(text, baseline));
        row.Children.Add(arrow);
        return Bare(Sized(row, 20), key, title, () => model.OpenWeb(path), on =>
        {
            text.Foreground = on ? Theme.Text : Theme.Secondary;
            foreach (var p in arrow.Children.OfType<Path>()) p.Stroke = on ? new SolidColorBrush(Theme.TextC(0.8)) : arrowBrush;
        });
    }

    // -- cards ----------------------------------------------------------------------------------

    /// <summary>Mac <c>ModernCard</c>: 20 DIP title row (13 semibold, secondary) with an optional control at its right edge, the body 16 below (12-04 design).</summary>
    /// <param name="underlay">When given, lies behind the whole card interior (padding included), for highlights that reach past the body.</param>
    /// <param name="titleAccessory">A small part 8 DIP after the title (近期消耗's 「Codex ×」).</param>
    private static Grid CardFrame(string title, UIElement body, FrameworkElement? accessory = null, Canvas? underlay = null,
        FrameworkElement? titleAccessory = null)
    {
        var stack = new StackPanel { Spacing = 16 };
        var titleRow = new Grid { Height = 20 };
        var titleText = Theme.AtBaseline(Theme.T(title, 13, Face.Text, Wt.SemiBold, Theme.Secondary), Theme.BaselineIn(20, (13, Face.Text)));
        if (titleAccessory == null) titleRow.Children.Add(titleText);
        else
        {
            var lead = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Left };
            lead.Children.Add(titleText);
            lead.Children.Add(titleAccessory);
            titleRow.Children.Add(lead);
        }
        if (accessory != null)
        {
            accessory.HorizontalAlignment = HorizontalAlignment.Right;
            accessory.VerticalAlignment = VerticalAlignment.Center;
            titleRow.Children.Add(accessory);
        }
        stack.Children.Add(titleRow);
        stack.Children.Add(body);
        if (underlay == null) return Theme.Card(stack);
        stack.Margin = new Thickness(Theme.CardPadding - 1);
        var inside = new Grid();
        inside.Children.Add(underlay);
        inside.Children.Add(stack);
        return Theme.Card(inside, new Thickness(0));
    }

    private static Grid Body(double height, params UIElement[] children)
    {
        var g = new Grid { Height = height };
        foreach (var c in children) g.Children.Add(c);
        return g;
    }

    // -- footer (Mac ModernFooterBar, #258) ------------------------------------------------------

    /// <summary>
    /// Left, only shown: when the last sync succeeded, 同步中, or 同步出错 and
    /// its reason (Mac <c>ModernSyncStatus</c>). Right: 「更新数据」 (「重试更新」
    /// after an error), a rule and 「退出」. Signed out, only 「退出」.
    /// </summary>
    private UIElement Footer()
    {
        syncLead = null;
        syncShown = null;
        footerGrid = null;
        footerStatus = null;
        footerUpdate = null;
        footerUpdateText = null;
        footerUpdateRelight = null;
        var g = new Grid { Height = 38, Padding = new Thickness(Theme.TextInset, 10, Theme.TextInset, 10) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(right, 1);
        if (model.IsConfigured)
        {
            var label = SyncLabel.Make(model.Sync.Status, model.Sync.Message, model.LastSuccessfulSync, model.Now, model.Sync.Paused);
            var status = SyncStatus(label);
            status.Margin = new Thickness(0, 0, 12, 0);
            g.Children.Add(status);
            bool syncing = label is SyncLabel.Syncing;
            string title = label is SyncLabel.Failed ? "重试更新" : "更新数据";
            // The whole error also on the button, which the keyboard reaches (the status line is not focusable).
            string? help = SyncHelp(label);
            var update = FooterAction(title, Icons.Refresh, "update-data", title, UpdateData, help, out var words, out var relight, () => SyncBusy);
            SetSyncWaiting(update, syncing, dim: true);
            right.Children.Add(update);
            footerGrid = g;
            footerStatus = status;
            footerUpdate = update;
            footerUpdateText = words;
            footerUpdateRelight = relight;
            var sep = VRule(12);
            sep.Margin = new Thickness(10, 0, 10, 0);
            right.Children.Add(sep);
        }
        right.Children.Add(FooterAction("退出", Icons.Power, "quit", "退出 Vibe Usage", QuitFromFooter, "退出 Vibe Usage"));
        g.Children.Add(right);
        return g;
    }

    /// <summary>What the sync line and 「更新数据」 say on hover: the whole error, or why syncing is paused.</summary>
    private static string? SyncHelp(SyncLabel label) => label switch
    {
        SyncLabel.Failed { Detail.Length: > 0 } failed => failed.Detail,
        SyncLabel.Paused paused => paused.Text,
        _ => null,
    };

    /// <summary>The sync line's words as drawn (<see cref="SyncStatus"/>), which the panel's clock moves on in place.</summary>
    private TextBlock? syncLead;
    private SyncLabel? syncShown;

    /// <summary>
    /// A tick of the panel's clock on the sync line (Mac <c>ModernSyncStatus</c>,
    /// a <c>TimelineView</c> every 30 s): 「上次同步 26 分钟前」 and 「同步中 · 上次同步 …」
    /// take the new relative time in the same text, which Narrator reads but does
    /// not announce (only a change of state is announced). False when the state
    /// itself changed, which a sync event redraws anyway.
    /// </summary>
    private bool SyncClockTick(DateTimeOffset now)
    {
        if (syncLead is not { } lead || syncShown is not { } shown || !model.IsConfigured) return true;
        var label = SyncLabel.Make(model.Sync.Status, model.Sync.Message, model.LastSuccessfulSync, now, model.Sync.Paused);
        if (label == shown) return true;
        string? text = (label, shown) switch
        {
            (SyncLabel.Synced synced, SyncLabel.Synced) => synced.Text,
            (SyncLabel.Syncing syncing, SyncLabel.Syncing) => syncing.Text,
            _ => null,
        };
        // The run carries the font (Theme.T): change its words, not the block's.
        if (text == null || lead.Inlines.Count != 1 || lead.Inlines[0] is not Microsoft.UI.Xaml.Documents.Run run) return false;
        run.Text = text;
        AutomationProperties.SetName(lead, text);
        syncShown = label;
        return true;
    }

    /// <summary>「更新数据」: syncs usage and refreshes every enabled quota (Mac #258); nothing while it waits.</summary>
    private void UpdateData()
    {
        if (SyncBusy)
        {
            ShellLog.Write("update data ignored: syncing");
            return;
        }
        model.UpdatePanelData();
    }

    /// <summary>A footer button: a 10 DIP icon in a 12 DIP column, 4 DIP, the 11 DIP title; light grey, white under the pointer.</summary>
    private Button FooterAction(string title, string glyph, string key, string name, Action action, string? tooltip = null) =>
        FooterAction(title, glyph, key, name, action, tooltip, out _, out _);

    /// <param name="waiting">While true the button does not light under the pointer (<see cref="SetSyncWaiting"/>).</param>
    /// <param name="relight">Lights it again as the pointer is now, for when <paramref name="waiting"/> changes under a resting pointer.</param>
    private Button FooterAction(string title, string glyph, string key, string name, Action action, string? tooltip, out TextBlock text,
        out Action relight, Func<bool>? waiting = null)
    {
        var icon = Icons.Fluent(glyph, 10, Theme.Strong);
        var iconBox = new Grid { Width = 12, Height = 18 };
        iconBox.Children.Add(icon);
        var words = Theme.T(title, 11, Face.Text, Wt.Regular, Theme.Strong);
        text = words;
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        content.Children.Add(iconBox);
        content.Children.Add(Theme.AtBaseline(words, Theme.BaselineIn(18, (11, Face.Text))));
        var light = Lights(Theme.Strong, b => words.Foreground = b, b => icon.Foreground = b);
        void Hover(bool on) => light(on && waiting?.Invoke() != true);
        var button = Bare(Sized(content, 18), key, name, action, Hover, tooltip);
        relight = () => Hover(button.IsPointerOver);
        return button;
    }

    // -- a change reaching one part of the panel (#163) ------------------------------------------

    /// <summary>The footer as drawn: its grid, the sync line, 「更新数据」 and its words.</summary>
    private Grid? footerGrid;
    private FrameworkElement? footerStatus;
    private Button? footerUpdate;
    private TextBlock? footerUpdateText;
    private Action? footerUpdateRelight;

    /// <summary>
    /// A change reached these parts of the panel (Mac: SwiftUI redraws only the
    /// views that read what changed). The modern panel redraws only those: the
    /// header, 订阅配额 in place (<see cref="RefreshQuotaCard"/>), 近期消耗, the
    /// footer in place (<see cref="RefreshFooter"/>). Anything else, the account,
    /// a change of style, draws the whole panel as before.
    /// </summary>
    private void Refresh(PanelArea area)
    {
        if (area == PanelArea.All || model.Classic != drawingClassic)
        {
            Render();
            return;
        }
        if (model.Classic)
        {
            RefreshClassic(area);
            return;
        }
        if (area.HasFlag(PanelArea.Header)) RenderHeader();
        if (area.HasFlag(PanelArea.Quotas)) RefreshQuotaCard();
        if (area.HasFlag(PanelArea.Footer)) RefreshFooter();
        if (area.HasFlag(PanelArea.Usage)) Render(usageOnly: true);
        else if (area.HasFlag(PanelArea.UsageData)) RefreshUsageCard();
    }

    /// <summary>The keyboard is on a control inside <paramref name="host"/>.</summary>
    private bool HasFocusWithin(UIElement host)
    {
        if (Content?.XamlRoot is not { } xamlRoot) return false;
        for (var node = FocusManager.GetFocusedElement(xamlRoot) as DependencyObject; node != null; node = VisualTreeHelper.GetParent(node))
            if (ReferenceEquals(node, host)) return true;
        return false;
    }

    /// <summary>The header drawn again alone (an update offer, an install starting or failing).</summary>
    private void RenderHeader()
    {
        // Read before the old controls go: taking one away hands the keyboard to a neighbour, which takes the key.
        var previousKey = focusKey;
        bool previousKeyboard = focusByKeyboard, had = HasFocusWithin(headerHost);
        // The update button and the 年终总结 entry come and go; their keys must not point at the old ones.
        focusables.Remove("update");
        focusables.Remove("year-review");
        buildingFixedControls = true;
        headerHost.Children.Clear();
        headerHost.Children.Add(Header());
        buildingFixedControls = false;
        if (had) RestoreFocus(previousKey, previousKeyboard);
    }

    /// <summary>
    /// A sync state reached the footer (Mac <c>ModernSyncStatus</c> and 「更新数据」,
    /// which only it redraws): the sync line is drawn again in its place (it
    /// takes no click; Narrator hears a new state, as before) and 「更新数据」
    /// changes its words, whether it waits and its hint in place.
    /// </summary>
    private void RefreshFooter()
    {
        if (!model.IsConfigured || footerGrid is not { } g || footerStatus is not { } old || footerUpdate is not { } update
            || footerUpdateText is not { } words || words.Inlines.Count != 1 || words.Inlines[0] is not Run run)
        {
            RenderFooter();
            return;
        }
        var label = SyncLabel.Make(model.Sync.Status, model.Sync.Message, model.LastSuccessfulSync, model.Now, model.Sync.Paused);
        if (label != syncShown)
        {
            var status = SyncStatus(label);
            status.Margin = old.Margin;
            int at = g.Children.IndexOf(old);
            g.Children.RemoveAt(at);
            g.Children.Insert(at, status);
            footerStatus = status;
        }
        bool syncing = label is SyncLabel.Syncing;
        string title = label is SyncLabel.Failed ? "重试更新" : "更新数据";
        string? help = SyncHelp(label);
        if (run.Text != title) run.Text = title;
        AutomationProperties.SetName(update, title);
        if (help == null) ToolTipService.SetToolTip(update, null);
        else if (ToolTipService.GetToolTip(update) is not ToolTip { Content: string shown } || shown != help)
        {
            var tip = new ToolTip { Content = help };
            tip.Opened += (_, _) => Note("tooltip", "update-data");
            ToolTipService.SetToolTip(update, tip);
        }
        SetSyncWaiting(update, syncing, dim: true);
        // A click leaves the pointer resting on it: unlit while it waits, lit again when the sync ends.
        footerUpdateRelight?.Invoke();
    }

    /// <summary>The footer drawn again alone (the account changed under it).</summary>
    private void RenderFooter()
    {
        var previousKey = focusKey;
        bool previousKeyboard = focusByKeyboard, had = HasFocusWithin(footerHost);
        buildingFixedControls = true;
        footerHost.Children.Clear();
        footerHost.Children.Add(model.Classic ? Vertical(0, ClassicDivider(), ClassicFooter()) : Footer());
        buildingFixedControls = false;
        if (had) RestoreFocus(previousKey, previousKeyboard);
    }

    /// <summary>
    /// The sync state at the footer's left (Mac <c>ModernSyncStatus</c>): a clock and
    /// 「上次同步 26 分钟前」, a spinner and 「同步中 · 上次同步 …」, or the pale
    /// yellow mark, 「同步出错」 and the reason's first line, cut to fit (the whole
    /// message on hover), or the mark and why syncing is paused. Narrator hears it change.
    /// </summary>
    private FrameworkElement SyncStatus(SyncLabel label)
    {
        var g = new Grid { Height = 18, ColumnSpacing = 6, Background = Theme.Transparent };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        double baseline = Theme.BaselineIn(18, (11, Face.Text));
        FrameworkElement Clock()
        {
            var box = new Grid { Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center };
            box.Children.Add(Icons.Fluent(Icons.Clock, 10, Theme.Secondary));
            return box;
        }
        FrameworkElement icon;
        TextBlock lead;
        TextBlock? reason = null;
        string spoken;
        switch (label)
        {
            case SyncLabel.Syncing syncing:
                icon = Icons.Spinner(12);
                lead = Theme.T(syncing.Text, 11, Face.Text, Wt.Regular, Theme.Secondary);
                spoken = syncing.Text;
                break;
            case SyncLabel.Failed failed:
                icon = Icons.AlertFilled();
                icon.VerticalAlignment = VerticalAlignment.Center;
                lead = Theme.T("同步出错", 11, Face.Text, Wt.Regular, Theme.Strong);
                if (failed.Reason.Length > 0) reason = Theme.T(failed.Reason, 11, Face.Text, Wt.Regular, Theme.Secondary);
                spoken = failed.Reason.Length > 0 ? $"同步出错，{failed.Reason}" : "同步出错";
                break;
            case SyncLabel.Paused paused:
                icon = Icons.AlertFilled();
                icon.VerticalAlignment = VerticalAlignment.Center;
                lead = Theme.T(paused.Text, 11, Face.Text, Wt.Regular, Theme.Strong);
                spoken = paused.Text;
                break;
            case SyncLabel.Synced synced:
                icon = Clock();
                lead = Theme.T(synced.Text, 11, Face.Text, Wt.Regular, Theme.Secondary);
                spoken = synced.Text;
                break;
            default:
                icon = Clock();
                lead = Theme.T(SyncLabel.Never.Text, 11, Face.Text, Wt.Regular, Theme.Secondary);
                spoken = SyncLabel.Never.Text;
                break;
        }
        if (SyncHelp(label) is { } help)
        {
            var tip = new ToolTip { Content = help };
            tip.Opened += (_, _) => Note("tooltip", "sync");
            ToolTipService.SetToolTip(g, tip);
        }
        g.Children.Add(icon);
        var leadBox = Theme.AtBaseline(lead, baseline);
        Grid.SetColumn(leadBox, 1);
        g.Children.Add(leadBox);
        if (reason != null)
        {
            reason.TextTrimming = TextTrimming.CharacterEllipsis;
            // Narrator reads it in 「同步出错，原因」 on the lead.
            AutomationProperties.SetAccessibilityView(reason, AccessibilityView.Raw);
            var reasonBox = Theme.AtBaseline(reason, baseline);
            Grid.SetColumn(reasonBox, 2);
            g.Children.Add(reasonBox);
        }
        else
        {
            // A long 「同步中 · 上次同步 …」 gives way like the reason does.
            Grid.SetColumnSpan(leadBox, 2);
            lead.TextTrimming = TextTrimming.CharacterEllipsis;
        }
        AutomationProperties.SetName(lead, spoken);
        AutomationProperties.SetLiveSetting(lead, AutomationLiveSetting.Polite);
        syncLead = lead;
        syncShown = label;

        string kind = label.GetType().Name;
        if (lastSyncKind != null && lastSyncKind != kind && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
        {
            DispatcherQueue.TryEnqueue(() =>
                FrameworkElementAutomationPeer.CreatePeerForElement(lead)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged));
        }
        if (lastSyncKind != kind) ShellLog.Write($"sync label {kind}");
        lastSyncKind = kind;
        return g;
    }

    // -- small parts ------------------------------------------------------------------------------

    /// <summary>
    /// A chrome-less button around drawn content: keyboard focus, Enter/Space
    /// and Narrator as a normal Windows button; the pointer brightens it the
    /// Mac way (<paramref name="hover"/>).
    /// </summary>
    private Button Bare(UIElement content, string key, string name, Action click, Action<bool>? hover = null, string? tooltip = null)
    {
        var b = new Button
        {
            Style = (Style)Application.Current.Resources["BareButtonStyle"],
            UseSystemFocusVisuals = showFocusVisuals,
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(b, name);
        if (tooltip != null)
        {
            var tip = new ToolTip { Content = tooltip };
            tip.Opened += (_, _) => Note("tooltip", key);
            ToolTipService.SetToolTip(b, tip);
        }
        b.Click += (_, _) =>
        {
            focusKey = key;
            focusByKeyboard = b.FocusState == FocusState.Keyboard;
            ShellLog.Write($"click {key}");
            click();
        };
        b.PointerEntered += (_, _) =>
        {
            Note("hover", key);
            hover?.Invoke(true);
        };
        if (hover != null)
        {
            b.PointerExited += (_, _) => hover(false);
            b.PointerCanceled += (_, _) => hover(false);
        }
        Focusable(b, key);
        return b;
    }

    /// <summary>Text and icons that light to the primary colour under the pointer (Mac <c>ModernTextButtonStyle</c>).</summary>
    private static Action<bool> Lights(Brush rest, params Action<Brush>[] setters) => on =>
    {
        foreach (var set in setters) set(on ? Theme.Text : rest);
    };

    private static Grid Sized(UIElement child, double height)
    {
        var g = new Grid { Height = height, Background = Theme.Transparent };
        g.Children.Add(child);
        return g;
    }

    private static Rectangle VRule(double height) => new()
    {
        Width = 1,
        Height = height,
        Fill = Theme.Separator,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static FrameworkElement Placed(FrameworkElement e, double left, double top)
    {
        e.HorizontalAlignment = HorizontalAlignment.Left;
        e.VerticalAlignment = VerticalAlignment.Top;
        e.Margin = new Thickness(left, top, 0, 0);
        return e;
    }
}
