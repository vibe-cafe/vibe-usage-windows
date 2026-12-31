namespace VibeUsage.Display;

/// <summary>What a row's corner badge says (Mac <c>ModernQuotaRow.Attention</c>).</summary>
public enum QuotaAttention { Alert, Paused, Stale }

/// <summary>The way out a row offers when it has no numbers (Mac <c>QuotaSubscriptionDisplay.Recovery</c>).</summary>
public enum QuotaRecovery { Login, Retry, Settings }

/// <summary>One block of a popover: what happened, then when (Mac <c>QuotaPopoverItem</c>).</summary>
public sealed record QuotaPopoverItem(string Title, string? Detail);

/// <summary>
/// One enabled subscription on the 订阅配额 card (Mac <c>QuotaSubscriptionDisplay</c>
/// and the rules next to <c>ModernQuotaRow</c>): its row, its badge, its
/// popover and what Narrator reads. Every word and number comes from here;
/// the view only lays it out.
/// </summary>
public sealed class QuotaSubscriptionDisplay
{
    public Provider Provider { get; }
    public QuotaDisplayMode Mode { get; }
    public string? PlanLabel { get; }
    public int? ResetCreditsCount { get; }
    /// <summary>Every allowance, in the popover's order.</summary>
    public IReadOnlyList<QuotaPanelMeter> Rows { get; }
    public QuotaPanelMeter? Tightest { get; }
    /// <summary>The first allowance as urgent as the worst one that has no bar (Fable).</summary>
    public QuotaPanelMeter? AdditionalAlert { get; }
    /// <summary>The longer and the shorter of the two recognised periods (5h, 7d, …) still running.</summary>
    public QuotaPanelMeter? Outer { get; }
    public QuotaPanelMeter? Inner { get; }
    public PaceTone Tone { get; }
    /// <summary>The short state or pace word (「需登录」, 「已用完」, 「超额 17%」).</summary>
    public string? Comment { get; }
    /// <summary>The tightest allowance's remaining percent; 0 when the source says it is used up.</summary>
    public double? TightestRemaining { get; }
    public ReadState ReadState { get; }
    public bool ShowsSkeleton => ReadState == ReadState.Loading;
    /// <summary>The state's full sentence (「网络出口在中国大陆，已暂停读取」), with or without numbers.</summary>
    public string? StateTitle { get; }
    /// <summary>The state's sentence when there is nothing to draw.</summary>
    public string? DetailTitle => Rows.Count == 0 ? StateTitle : null;
    public string? DetailReason { get; }
    public QuotaAction? Action { get; }
    /// <summary>The popover's last line: when or where kept numbers were read, and why no newer ones.</summary>
    public string? SourceNote { get; }
    /// <summary>
    /// The last read did not succeed and the numbers still shown are at least 30 minutes old:
    /// without the row's 「!」 they would look current (Mac <c>showsOldNumbers</c>).
    /// </summary>
    private readonly bool showsOldNumbers;
    /// <summary>「其余 N 个」 names the row and its numbers' age among its alerts, unless an allowance has more to say.</summary>
    private bool AlertsToOldNumbers => showsOldNumbers && ReadState == ReadState.Normal && Tone == PaceTone.Neutral;

    /// <summary>
    /// Under Claude's numbers in 「其余 N 个」, identify the account or saved reading just as in its own popover,
    /// when the alerts above do not say it already.
    /// </summary>
    public string? FoldSource =>
        Provider == Provider.ClaudeCode && RowWindows.Count > 0 && !AlertsToOldNumbers ? SourceNote : null;

    /// <summary>The row's name: 「OpenCode」 for OpenCode Go; the popover title keeps the full name.</summary>
    public string RowName => Provider.RowName();

    /// <summary>The bars on the row: 5h first, the other period after; without either, the tightest allowance.</summary>
    public IReadOnlyList<QuotaPanelMeter> RowWindows { get; }

    /// <summary>The sentence in the bar's place when the row has no numbers.</summary>
    public string? EmptyRowMessage => ReadState switch
    {
        ReadState.Paused => StateTitle,
        ReadState.OrganizationPolicy => QuotaReading.PolicyBlocksReading,
        _ => SignInHint ?? Comment,
    };

    /// <summary>
    /// A sign-in Vibe Usage cannot do itself: where to do it, in a few words,
    /// instead of a button that would only open a Settings row with nothing
    /// to sign in on. Cursor (its own sign-in in Settings) and ZCode (its key)
    /// keep their way to Settings.
    /// </summary>
    public string? SignInHint
    {
        get
        {
            if (ReadState is not (ReadState.NeedsLogin or ReadState.LoginExpired)) return null;
            // OpenCode renews an expired sign-in by itself once it is opened (the
            // CLI's expired_credentials, unlike a rejected one): the row says what
            // the popover says (Mac liveFailureText), not 「重新登录」.
            if (Provider == Provider.OpenCodeGo && liveFailure == Failure.CredentialsExpired) return StateTitle;
            bool again = ReadState == ReadState.LoginExpired;
            return Provider switch
            {
                Provider.Cursor or Provider.ZCode => null,
                Provider.Grok => again ? "运行 grok login 重新登录" : "运行 grok login 登录",
                _ => $"在 {Provider.SignInApp()} 里{(again ? "重新登录" : "登录")}",
            };
        }
    }

    /// <summary>The message asks the user to act (sign in) or says used up: a step brighter than the other states.</summary>
    public bool StrongMessage => ReadState is ReadState.NeedsLogin or ReadState.LoginExpired
        || (ReadState == ReadState.Normal && Comment == "已用完");

    /// <summary>
    /// What the row's button does. A read failure offers 「重试」 only when the
    /// reading allows one (<see cref="Action"/>): a failure the backend will
    /// not retry (no Claude Code installed, an encrypted sign-in) must not
    /// send a vendor request on a click. A sign-in goes to Cursor's sign-in
    /// or ZCode's key in Settings; other products say where in <see cref="SignInHint"/>.
    /// </summary>
    public QuotaRecovery? Recovery => ReadState switch
    {
        ReadState.NeedsLogin or ReadState.LoginExpired => Provider switch
        {
            Provider.Cursor => QuotaRecovery.Login,
            Provider.ZCode => QuotaRecovery.Settings,
            _ => null,
        },
        ReadState.NonSubscriptionLogin => QuotaRecovery.Settings,
        _ => Action == QuotaAction.Retry ? QuotaRecovery.Retry : null,
    };

    /// <summary>「去登录」「重试」「去设置」 at the row's right, only when there are no bars to show.</summary>
    public string? RecoveryLabel => RowWindows.Count > 0 || ShowsSkeleton ? null : Recovery switch
    {
        QuotaRecovery.Login => "去登录",
        QuotaRecovery.Retry => "重试",
        QuotaRecovery.Settings => "去设置",
        _ => null,
    };

    /// <summary>Numbers are on screen but the whole subscription has more to say (paused, policy): the bars dim.</summary>
    public bool KeepsStateBesideMeters => RowWindows.Count > 0 && ReadState != ReadState.Normal && !ShowsSkeleton;

    /// <summary>Whether this subscription needs a look: an allowance is fast, reading stopped with numbers kept, or they are old.</summary>
    public QuotaAttention? Attention
    {
        get
        {
            if (ShowsSkeleton) return null;
            if (ReadState == ReadState.Paused) return QuotaAttention.Paused;
            if (Rows.Count > 0 && ReadState != ReadState.Normal) return QuotaAttention.Stale;
            if (Tone != PaceTone.Neutral) return QuotaAttention.Alert;
            return showsOldNumbers ? QuotaAttention.Stale : null;
        }
    }

    /// <summary>The badge on the row's icon: a row without numbers already says why in the bar's place.</summary>
    public QuotaAttention? TileAttention => RowWindows.Count == 0 ? null : Attention;

    private readonly Failure? liveFailure;

    internal QuotaSubscriptionDisplay(QuotaSnapshot s, DateTimeOffset now, bool refreshing, bool detected, ZCodeRegion region, QuotaDisplayMode mode)
    {
        Provider = s.Provider;
        liveFailure = s.LiveFailure;
        Mode = mode;
        PlanLabel = s.PlanLabel;
        ResetCreditsCount = s.ResetCreditsCount;
        var reading = QuotaReading.Resolve(s, refreshing, detected, region);
        ReadState = reading.State;
        StateTitle = reading.Title;
        var exhausted = s.EmptyReason == EmptyReason.LimitReached && reading.State == ReadState.Normal;
        Rows = s.Status == QuotaStatus.Ok && !exhausted ? QuotaPanelMeter.Rows(s, now) : [];
        DetailReason = reading.Reason;
        Action = reading.Action;
        SourceNote = Rows.Count > 0 ? QuotaReading.PopoverSourceNote(s, now) : null;

        var plan = Rows.Where(m => !m.IsExtra).ToArray();
        var current = plan.Where(m => m.Remaining.HasValue).ToArray();
        Tightest = current.MinBy(m => m.Remaining);
        showsOldNumbers = s.LiveFailure != null && Tightest != null && now - s.DataAsOf >= TimeSpan.FromMinutes(30);
        var rings = current.Where(m => m.PrimaryDuration.HasValue).OrderByDescending(m => m.PrimaryDuration).Take(2).ToArray();
        Outer = rings.FirstOrDefault();
        Inner = rings.ElementAtOrDefault(1);
        TightestRemaining = exhausted ? 0 : Tightest?.Remaining;
        Tone = exhausted ? PaceTone.Red : current.Select(m => m.Tone).DefaultIfEmpty().Max();
        AdditionalAlert = Tone == PaceTone.Neutral ? null : current.FirstOrDefault(m => m.PrimaryDuration == null && m.Tone == Tone);
        Comment = reading.Short ?? PaceComment(current.Max(m => m.CommentLag), plan.Length > 0 && current.Length == 0);

        // Mac ModernQuotaWindows.split: 5h first, the other period after; neither → the tightest.
        var periods = new[] { Inner, Outer }.OfType<QuotaPanelMeter>().ToArray();
        var shortWindow = periods.FirstOrDefault(m => m.Label == "5h");
        var longWindow = periods.Length == 0 ? Tightest : periods.FirstOrDefault(m => m.Label != "5h");
        RowWindows = new[] { shortWindow, longWindow }.OfType<QuotaPanelMeter>().ToArray();
    }

    private string? PaceComment(double? lag, bool reset)
    {
        if (TightestRemaining == 0) return "已用完";
        if (lag is not double delta) return reset ? "已重置" : null;
        if (Tone == PaceTone.Red && delta <= 0) return null;
        if (Tone == PaceTone.Red || delta > 5) return $"超额 {Math.Max(1, QuotaFormat.Round(delta))}%";
        return delta < -5 ? $"余量 {QuotaFormat.Round(-delta)}%" : "进度正常";
    }

    /// <summary>
    /// The popover's blocks (Mac <c>popoverAlerts</c>): the reason when
    /// reading stopped, otherwise one block per allowance running fast,
    /// Fable included. <paramref name="named"/> (the 「其余 N 个」 popover)
    /// puts the product first and adds how much an allowance without a bar
    /// has used and when it resets.
    /// </summary>
    public IReadOnlyList<QuotaPopoverItem> PopoverAlerts(TimeZoneInfo zone, bool named = false)
    {
        string prefix = named ? Provider.DisplayName() + " " : "";
        if (ReadState != ReadState.Normal || (Rows.Count == 0 && !named))
            return (StateTitle ?? Comment) is { } title ? [new(prefix + title, DetailReason)] : [];
        var hot = RowWindows.Where(m => m.Tone != PaceTone.Neutral).ToList();
        if (AdditionalAlert is { } extra && !hot.Contains(extra)) hot.Add(extra);
        // A folded row has no popover of its own to say how old its numbers are.
        if (named && AlertsToOldNumbers) return [new(Provider.DisplayName(), SourceNote)];
        return hot.Select(m =>
        {
            string name = $"{prefix}{m.Label} 额度";
            bool usedUp = m.Remaining == 0;
            string title = usedUp ? name + "已用完" : m.Tone == PaceTone.Red ? name + "快用完了" : name + "用得偏快";
            var parts = new List<string>();
            if (named && !RowWindows.Contains(m) && m.Percent(Mode) is double percent)
            {
                var value = QuotaFormat.Percent(percent, Mode);
                parts.Add(Mode == QuotaDisplayMode.Used ? $"已用 {value}%" : $"还剩 {value}%");
            }
            if (!usedUp && m.Prediction?.RunsOutInSeconds is double seconds) parts.Add($"预计 {QuotaFormat.Roughly(seconds)}后用完");
            if (named && QuotaFormat.ResetText(m, usedUp, zone) is { } reset) parts.Add(reset);
            return new QuotaPopoverItem(title, parts.Count == 0 ? null : string.Join("，", parts));
        }).ToArray();
    }

    /// <summary>What Narrator reads for the row (Mac <c>ModernQuotaRow.accessibilityLabel</c>).</summary>
    public string AccessibilityLabel(TimeZoneInfo zone)
    {
        var parts = new List<string> { Provider.DisplayName() };
        if (PlanLabel != null) parts.Add(PlanLabel);
        if (RowWindows.Count == 0)
        {
            var reason = ReadState == ReadState.OrganizationPolicy || SignInHint != null ? EmptyRowMessage : StateTitle;
            if ((reason ?? EmptyRowMessage) is { } said) parts.Add(said);
            if (DetailReason != null) parts.Add(DetailReason);
        }
        foreach (var m in RowWindows)
        {
            if (m.Percent(Mode) is double percent) parts.Add($"{m.Label} {Mode.Title()} {QuotaFormat.Percent(percent, Mode)}%");
            if (QuotaFormat.ResetText(m, m.Remaining == 0, zone) is { } reset) parts.Add(reset);
            parts.AddRange(QuotaFormat.BreakdownLines(m).Select(line => "其中 " + line));
        }
        foreach (var m in Rows.Where(m => !RowWindows.Contains(m)))
        {
            var breakdown = QuotaFormat.BreakdownLines(m);
            if (breakdown.Count == 0) continue;
            parts.Add(m.Label);
            parts.AddRange(breakdown.Select(line => "其中 " + line));
        }
        switch (Attention)
        {
            case QuotaAttention.Alert:
                parts.Add("需要留意");
                break;
            case QuotaAttention.Paused when RowWindows.Count > 0:
                parts.Add(StateTitle ?? "读取已暂停");
                if (DetailReason != null) parts.Add(DetailReason);
                break;
            case QuotaAttention.Stale:
                parts.Add("显示上次读取的额度");
                if (StateTitle != null) parts.Add(StateTitle);
                break;
        }
        if (SourceNote != null) parts.Add(SourceNote);
        return string.Join("，", parts);
    }
}

/// <summary>
/// 「› 其余 N 个」 (Mac <c>QuotaOverviewDisplay.Remainder</c>): the
/// subscriptions after the first three, in Settings order.
/// </summary>
public sealed class QuotaRemainder
{
    public IReadOnlyList<QuotaSubscriptionDisplay> HiddenRows { get; }
    public IReadOnlyList<Provider> Providers => HiddenRows.Select(r => r.Provider).ToArray();

    internal QuotaRemainder(IReadOnlyList<QuotaSubscriptionDisplay> hidden) => HiddenRows = hidden;

    /// <summary>The folded row's badge: any alert first, otherwise the first badge in Settings order.</summary>
    public QuotaAttention? BadgeAttention
    {
        get
        {
            var attentions = HiddenRows.Select(r => r.Attention).OfType<QuotaAttention>().ToArray();
            return attentions.Contains(QuotaAttention.Alert) ? QuotaAttention.Alert : attentions.Length > 0 ? attentions[0] : null;
        }
    }

    /// <summary>How many allowance columns the popover table needs: the most any hidden row draws, at least one.</summary>
    public int SlotCount => Math.Max(1, HiddenRows.Select(r => r.RowWindows.Count).DefaultIfEmpty().Max());

    public string AccessibilityLabel
    {
        get
        {
            var attentions = HiddenRows.Select(r => r.Attention).OfType<QuotaAttention>().ToArray();
            var parts = new List<string> { $"其余 {HiddenRows.Count} 个订阅" };
            if (attentions.Contains(QuotaAttention.Alert)) parts.Add("其中有需要留意的");
            if (attentions.Contains(QuotaAttention.Paused)) parts.Add("其中有读取已暂停的");
            if (attentions.Contains(QuotaAttention.Stale)) parts.Add("其中有显示上次读取额度的");
            return string.Join("，", parts);
        }
    }

    /// <summary>The popover's alerts, each with the product's name (Mac <c>ModernQuotaRemainderPopoverContent</c>).</summary>
    public IReadOnlyList<QuotaPopoverItem> PopoverAlerts(TimeZoneInfo zone) =>
        HiddenRows.SelectMany(r => r.PopoverAlerts(zone, named: true)).ToArray();
}

/// <summary>The rows on the card: every subscription up to four; from five on, the first three and 「其余 N 个」.</summary>
public sealed class QuotaOverviewDisplay
{
    public int Total { get; }
    public IReadOnlyList<QuotaSubscriptionDisplay> Rows { get; }
    public QuotaRemainder? Remainder { get; }
    /// <summary>The space between rows (no line): 12 DIP, 7 once four slots share the card.</summary>
    public double Gap => Rows.Count + (Remainder == null ? 0 : 1) >= 4 ? 7 : 12;

    internal QuotaOverviewDisplay(QuotaSubscriptionDisplay[] subscriptions)
    {
        Total = subscriptions.Length;
        if (Total < 5)
        {
            Rows = subscriptions;
            return;
        }
        Rows = subscriptions[..3];
        Remainder = new(subscriptions[3..]);
    }
}

/// <summary>
/// The 订阅配额 card at an instant (Mac <c>QuotaPanelDisplay</c>). Rows keep
/// the order of Settings (#256); a click on a row filters 近期消耗 to it
/// when there is more than one to choose from.
/// </summary>
public sealed class QuotaPanelDisplay
{
    /// <summary>Every enabled subscription, in Settings order.</summary>
    public IReadOnlyList<QuotaSubscriptionDisplay> Subscriptions { get; }
    public QuotaOverviewDisplay Overview { get; }
    /// <summary>A click picks a row only when there is a choice.</summary>
    public bool Selectable => Subscriptions.Count > 1;
    /// <summary>The row whose tool 近期消耗 counts, or null.</summary>
    public Provider? Selected { get; }
    /// <summary>「刷新额度」 reads every enabled subscription.</summary>
    public IReadOnlyList<Provider> RefreshTargets { get; }
    public bool IsRefreshing { get; }
    public bool IsEmpty => Overview.Total == 0;
    public string? EmptyTitle => IsEmpty ? "还没有要看的订阅" : null;
    public string? EmptyActionLabel => IsEmpty ? "去设置" : null;

    public QuotaPanelDisplay(IReadOnlyList<QuotaSnapshot> snapshots, IReadOnlyList<Provider> enabled, Provider? selected,
        DateTimeOffset now, IReadOnlySet<Provider>? refreshing = null, IReadOnlySet<Provider>? detected = null,
        ZCodeRegion region = ZCodeRegion.BigModel, QuotaDisplayMode mode = QuotaDisplayMode.Used)
    {
        var subscriptions = enabled.Select(p => new QuotaSubscriptionDisplay(
            snapshots.FirstOrDefault(s => s.Provider == p) ?? new(p, QuotaStatus.NoData), now,
            refreshing?.Contains(p) == true, detected?.Contains(p) == true, region, mode)).ToArray();
        Subscriptions = subscriptions;
        Overview = new(subscriptions);
        Selected = enabled.Count > 1 && selected is { } p && enabled.Contains(p) ? p : null;
        RefreshTargets = enabled.ToArray();
        IsRefreshing = refreshing?.Overlaps(RefreshTargets) == true;
    }
}
