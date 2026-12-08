using System;
using System.Diagnostics;
using System.Numerics;
using System.Threading.Tasks;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using VibeUsage.App.Shell;

namespace VibeUsage.App.Panel;

internal sealed partial class PanelWindow
{
    private readonly Grid surface = new();
    private readonly Grid detailHost = new();
    /// <summary>The 近期消耗 stack detailHost was last put in. <c>Parent</c> does not report it, and WinUI throws when the host is added again while still a child.</summary>
    private Microsoft.UI.Xaml.Controls.Panel? detailParent;

    /// <summary>Takes the box out of the card it was last put in (a card the redraw replaced, or the one it folds away from).</summary>
    private void DetachDetails()
    {
        detailParent?.Children.Remove(detailHost);
        detailParent = null;
    }
    private Visual surfaceVisual = null!;
    private readonly PanelWindowRegion windowRegion = new();
    private readonly PanelFrameClip frameClip;
    public bool DetailFramePending => frameClip.Pending;
    private Box cardInWindow;
    private double dpiScale;
    private Action? popFinished;
    private Pop popTarget;
    private float fromScale, fromOpacity;
    private long popStarted;
    private bool retainDetails;
    private double scrollAtFold;

    private Canvas CreateSurface()
    {
        var stage = new Canvas();
        stage.Children.Add(surface);
        ElementCompositionPreview.GetElementVisual(surfaceShadow).IsHitTestVisible = false;
        surface.Children.Add(surfaceShadow);
        surface.Children.Add(surfaceMask);
        surface.Children.Add(root);
        surface.Children.Add(surfaceEdge);
        ApplyChrome();
        surfaceVisual = ElementCompositionPreview.GetElementVisual(surface);
        return stage;
    }

    private readonly Grid surfaceShadow = new() { IsHitTestVisible = false };
    private readonly Rectangle surfaceMask = new() { RadiusX = PanelRegion.CornerRadius, RadiusY = PanelRegion.CornerRadius };
    private readonly Border surfaceEdge = new()
    {
        IsHitTestVisible = false, CornerRadius = new CornerRadius(PanelRegion.CornerRadius), BorderThickness = new Thickness(1),
    };
    private Palette? chromePalette;

    /// <summary>
    /// The window's own chrome in the appearance the panel shows: the XAML
    /// theme of what the system draws in it (tool tips, scroll bars, text
    /// boxes, the classic date fields), the backdrop under the rounded
    /// corners, the outline and the drop shadow. Both styles share it, as both
    /// share the one window on the Mac; the classic panel paints its own
    /// background over the backdrop.
    /// </summary>
    private void ApplyChrome()
    {
        var p = Theme.Palette;
        if (p == chromePalette) return;
        chromePalette = p;
        root.RequestedTheme = Theme.ElementThemeOf(p);
        if (!model.Classic) root.Background = Theme.Solid(Theme.FromArgb(p.Panel));
        surfaceMask.Fill = Theme.Solid(Theme.FromArgb(p.Panel));
        surfaceEdge.BorderBrush = Theme.Solid(Theme.FromArgb(p.PanelEdge));
        Gauges.DropShadow(surfaceShadow, surfaceMask, PanelRegion.ShadowBlur, PanelRegion.ShadowOffsetY, .45f, p);
    }

    /// <summary>The appearance changed (Settings → 外观, or the system's while following it): repaint now.</summary>
    public void ThemeChanged()
    {
        ApplyChrome();
        Render();
    }

    public void PlaceCard(Box card, Box host, double scale, TaskbarEdge edge, bool farCorner, bool detailFrame)
    {
        dpiScale = scale;
        // SetWindowRgn uses the HWND origin. Canvas uses the client origin.
        bool haveWindow = Win32.GetWindowRect(Hwnd, out var window);
        cardInWindow = new(card.X - (haveWindow ? window.Left : host.X),
            card.Y - (haveWindow ? window.Top : host.Y), card.W, card.H);
        var origin = new Win32.POINT();
        bool located = Win32.ClientToScreen(Hwnd, ref origin);
        Canvas.SetLeft(surface, (card.X - (located ? origin.X : host.X)) / scale);
        Canvas.SetTop(surface, (card.Y - (located ? origin.Y : host.Y)) / scale);
        surface.Width = card.W / scale;
        surface.Height = card.H / scale;
        surfaceVisual.CenterPoint = PanelMotion.Pivot(edge, farCorner, (float)surface.Width, (float)surface.Height);
        if (surface.IsLoaded) surface.UpdateLayout();
        UpdateWindowRegion(detailFrame);
    }

    private void UpdateWindowRegion(bool detailFrame = false)
    {
        bool pending = frameClip.Pending;
        frameClip.Place(PanelRegion.ForPose(cardInWindow, surfaceVisual.CenterPoint, dpiScale, surfaceVisual.Scale.X), detailFrame);
        if (!pending && frameClip.Pending) CompositionTarget.Rendered += OnDetailRendered;
        if (pending && !frameClip.Pending) CompositionTarget.Rendered -= OnDetailRendered;
    }

    private async void OnDetailRendered(object? sender, RenderedEventArgs args)
    {
        await frameClip.RenderedAsync(PresentAsync);
        if (!frameClip.Pending) CompositionTarget.Rendered -= OnDetailRendered;
    }

    public async Task<bool> PresentAsync()
    {
        // Leave XAML's Rendered handler before requesting the panel's commit.
        // DwmFlush alone only covers work that has already reached DWM.
        await Task.Yield();
        bool committed = true;
        try { await Compositor.RequestCommitAsync(); }
        catch (Exception ex)
        {
            committed = false;
            ShellLog.Write($"panel composition commit failed: 0x{ex.HResult:X8}");
        }
        int hr = await Task.Run(Win32.DwmFlush);
        if (hr < 0) ShellLog.Write($"panel DwmFlush failed: 0x{hr:X8}");
        return committed && hr >= 0;
    }

    private void SetPose(float scale, float opacity)
    {
        surfaceVisual.Scale = new Vector3(scale, scale, 1);
        surfaceVisual.Opacity = opacity;
        UpdateWindowRegion();
    }

    public void PrimePop(bool animate) => SetPose(animate ? PanelMotion.InitialScale : 1, animate ? 0 : 1);

    public void SnapPop(Pop target)
    {
        StopPop();
        SetPose(target.Scale, target.Opacity);
    }

    public void AnimatePop(Pop target, Action finished)
    {
        StopPop();
        fromScale = surfaceVisual.Scale.X;
        fromOpacity = surfaceVisual.Opacity;
        popTarget = target;
        popStarted = Stopwatch.GetTimestamp();
        popFinished = finished;
        CompositionTarget.Rendering += OnPopFrame;
    }

    // Drive the compositor and the window region from the same pose,
    // including a tray click that reverses an in-flight close.
    private void OnPopFrame(object? sender, object args)
    {
        double elapsed = Stopwatch.GetElapsedTime(popStarted).TotalMilliseconds / options.PanelMotionTimeScale;
        var t = PanelMotion.Progress(popTarget, elapsed, popTarget.TransformMs);
        var fade = PanelMotion.Progress(popTarget, elapsed, popTarget.FadeMs);
        SetPose((float)PanelMotion.Lerp(fromScale, popTarget.Scale, t),
            (float)PanelMotion.Lerp(fromOpacity, popTarget.Opacity, fade));
        if (t < 1 || fade < 1) return;
        var finished = popFinished;
        StopPop();
        finished?.Invoke();
    }

    private void StopPop()
    {
        if (popFinished != null) CompositionTarget.Rendering -= OnPopFrame;
        popFinished = null;
    }

    public void EnableCard(bool enable) => surface.IsHitTestVisible = enable;

    /// <summary>Which disclosure the card is moving for: 「› 详情」 or 「› 其余 N 个」.</summary>
    private DisclosureKind disclosure;
    /// <summary>「› 详情」's chevron as last drawn, turned with the box.</summary>
    private Canvas? detailsChevron;

    /// <summary>
    /// One disclosure starts. Another one still moving takes its end state at
    /// once (its content only; the card carries on from where it is on screen).
    /// </summary>
    private void BeginDisclosure(DisclosureKind kind)
    {
        if (disclosure != DisclosureKind.None && disclosure != kind) FinishDisclosureContent(disclosure);
        disclosure = kind;
    }

    private void ToggleDetails()
    {
        bool expand = !model.Panel.DetailsExpanded;
        BeginDisclosure(DisclosureKind.Details);
        retainDetails = !expand;
        scrollAtFold = scroller.VerticalOffset;
        detailHost.IsHitTestVisible = expand;
        model.ToggleDetails();
        DetailsToggled?.Invoke(DisclosureKind.Details, expand);
    }

    /// <summary>
    /// A frame of the disclosure: the box's opacity and the chevron follow
    /// <paramref name="opacity"/> (0 closed, 1 open); <paramref name="progress"/>
    /// is the spring's way from the start to the end (it may pass 1 a little),
    /// <paramref name="cardShare"/> the card's own way, which stops early where
    /// the work area caps it.
    /// </summary>
    public void PaintDisclosure(double opacity, double progress, double cardShare)
    {
        switch (disclosure)
        {
            case DisclosureKind.Details:
                detailHost.Opacity = opacity;
                Disclosure.Turn(detailsChevron, opacity);
                // Folding away, the scroll comes back to the top as the card shrinks onto it.
                if (retainDetails && scrollAtFold > 0) scroller.ChangeView(null, scrollAtFold * (1 - Math.Clamp(cardShare, 0, 1)), null, true);
                break;
            case DisclosureKind.Fold:
                PaintFold(opacity, progress);
                break;
        }
    }

    public void FinishDisclosure()
    {
        var kind = disclosure;
        disclosure = DisclosureKind.None;
        FinishDisclosureContent(kind);
    }

    private void FinishDisclosureContent(DisclosureKind kind)
    {
        if (kind == DisclosureKind.Fold)
        {
            FinishFold();
            return;
        }
        if (kind != DisclosureKind.Details) return;
        if (!model.Panel.DetailsExpanded)
        {
            DetachDetails();
            detailHost.Children.Clear();
        }
        retainDetails = false;
        detailHost.Opacity = 1;
        detailHost.IsHitTestVisible = true;
        Disclosure.Turn(detailsChevron, model.Panel.DetailsExpanded ? 1 : 0);
    }
}
