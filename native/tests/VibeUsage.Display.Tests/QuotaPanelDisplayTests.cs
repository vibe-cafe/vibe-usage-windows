using static VibeUsage.Display.Provider;
using static VibeUsage.Display.PaceTone;

namespace VibeUsage.Display.Tests;

public class QuotaPanelDisplayTests
{
    internal static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    internal static QuotaWindow Window(double remaining, double hours, double due) =>
        new(100 - remaining, Now.AddMilliseconds(Math.Round(hours * 3600 * due * 10)), hours * 3600);
    private static QuotaSnapshot S(Provider p, QuotaWindow? shortWindow = null, QuotaWindow? week = null) =>
        new(p) { FiveHour = shortWindow, SevenDay = week };
    private static QuotaMeter Fable(double remaining = 3, double due = 50) => new("fable", "Fable", Window(remaining, 168, due));
    internal static QuotaSubscriptionDisplay Card(QuotaSnapshot s) => new QuotaPanelDisplay([s], [s.Provider], null, Now).Subscriptions[0];
    private static string[] Labels(IEnumerable<QuotaPanelMeter> rows) => rows.Select(r => r.Label).ToArray();
    private static QuotaSnapshot[] Fixtures => [
        S(Codex, Window(12, 5, 29), Window(79, 168, 53)),
        S(ClaudeCode, Window(36, 5, 16), Window(31, 168, 39)),
        S(Cursor) with { Meters = [new("plan", "Month", Window(41, 720, 42))] },
        S(Antigravity, Window(9, 5, 22), Window(70, 168, 62)),
        S(KimiCode, Window(71, 5, 34), Window(40, 168, 52)),
        S(Grok, null, Window(88, 168, 71)), S(OpenCodeGo, Window(64, 5, 16), Window(48, 168, 42)),
        S(ZCode, null, Window(72, 168, 67))];

    [Fact]
    public void ChangingScaleKeepsTheTightestWindowSeverityAndForecast()
    {
        var codex = S(Codex, Window(8, 5, 60), Window(92, 168, 60));
        var empty = S(ClaudeCode) with { Status = QuotaStatus.NoData, EmptyReason = EmptyReason.LimitReached };
        var fresh = S(Grok, new(0));
        foreach (var mode in Enum.GetValues<QuotaDisplayMode>())
        {
            var panel = new QuotaPanelDisplay([fresh, codex, empty], [Grok, Codex, ClaudeCode], Codex, Now, mode: mode);
            var detail = panel.Subscriptions[1];
            bool used = mode == QuotaDisplayMode.Used;
            Assert.Equal(new[] { Grok, Codex, ClaudeCode }, panel.Overview.Rows.Select(s => s.Provider));
            Assert.Equal(Codex, panel.Selected);
            Assert.Equal(Red, detail.Tone);
            var tightest = detail.Tightest!;
            Assert.Equal("5h", tightest.Label);
            Assert.Equal(used ? 92 : 8, tightest.Percent(mode));
            Assert.Equal(used ? 40 : 60, tightest.ExpectedPercent(mode));
            Assert.Equal(new double?[] { used ? 92 : 8, used ? 8 : 92 }, detail.RowWindows.Select(m => m.Percent(mode)));
            Assert.Equal(new QuotaPopoverItem("5h 额度快用完了", "预计 10 分钟后用完"), Assert.Single(detail.PopoverAlerts(TimeZoneInfo.Utc)));
            var exhausted = panel.Subscriptions.Single(s => s.Provider == ClaudeCode);
            Assert.Equal(("已用完", 0d, true), (exhausted.Comment, exhausted.TightestRemaining, exhausted.StrongMessage));
            Assert.Equal(used ? 0 : 100, panel.Subscriptions[0].RowWindows[0].Percent(mode));
        }
    }

    [Fact]
    public void fiveSubscriptionsKeepTheSettingsOrderAndFoldTheLastTwo()
    {
        Provider[] order = [Cursor, Codex, ClaudeCode, KimiCode, Grok];
        var panel = new QuotaPanelDisplay([S(KimiCode, Window(71, 5, 34), Window(60, 168, 52)), .. Fixtures], order, null, Now);
        var o = panel.Overview;
        Assert.Equal(order, panel.Subscriptions.Select(b => b.Provider));
        Assert.Equal([Cursor, Codex, ClaudeCode], o.Rows.Select(r => r.Provider));
        Assert.Equal(["进度正常", "超额 17%", "超额 8%"], o.Rows.Select(r => r.Comment));
        Assert.Equal((5, 7d), (o.Total, o.Gap));
        Assert.Equal([KimiCode, Grok], o.Remainder!.Providers);
        Assert.Null(o.Remainder.BadgeAttention);
        Assert.Equal("其余 2 个订阅", o.Remainder.AccessibilityLabel);
    }

    [Fact]
    public void eightSubscriptionsShowTheFirstThreeOfSettings()
    {
        Provider[] order = [Cursor, KimiCode, Codex, Antigravity, Grok, ClaudeCode, OpenCodeGo, ZCode];
        var panel = new QuotaPanelDisplay(Fixtures, order, null, Now);
        var o = panel.Overview;
        Assert.Equal(order, panel.Subscriptions.Select(b => b.Provider));
        Assert.Equal([Cursor, KimiCode, Codex], o.Rows.Select(r => r.Provider));
        Assert.Equal(["进度正常", "超额 12%", "超额 17%"], o.Rows.Select(r => r.Comment));
        Assert.Equal([Antigravity, Grok, ClaudeCode, OpenCodeGo, ZCode], o.Remainder!.Providers);
        Assert.Equal(QuotaAttention.Alert, o.Remainder.BadgeAttention);
        Assert.Equal("其余 5 个订阅，其中有需要留意的", o.Remainder.AccessibilityLabel);
        Assert.Equal(2, o.Remainder.SlotCount);
    }

    [Fact]
    public void upToFourSubscriptionsAreAllRowsAndTheGapNarrowsAtFourSlots()
    {
        QuotaOverviewDisplay Overview(params Provider[] enabled) => new QuotaPanelDisplay(Fixtures, enabled, null, Now).Overview;
        Assert.Equal((2, 12d), (Overview(Codex, ClaudeCode).Rows.Count, Overview(Codex, ClaudeCode).Gap));
        Assert.Equal(12d, Overview(Codex, ClaudeCode, Cursor).Gap);
        var four = Overview(Codex, ClaudeCode, Cursor, Grok);
        Assert.Equal((4, 7d), (four.Rows.Count, four.Gap));
        Assert.Null(four.Remainder);
    }

    /// <summary>Mac #261: a paused row first in the fold must not hide an alert further down.</summary>
    [Fact]
    public void theFoldedBadgeShowsAnAlertBeforeAnyEarlierPauseOrStaleRow()
    {
        var paused = S(Grok, null, Window(88, 168, 71)) with { Status = QuotaStatus.Ok, Source = QuotaSource.Cache, LiveFailure = Failure.ProxyNotDetected };
        var stale = S(ZCode, null, Window(72, 168, 67)) with { LiveFailure = Failure.ClaudeBlockedByPolicy };
        var fast = S(KimiCode, Window(71, 5, 34), Window(40, 168, 52));
        var calm = S(OpenCodeGo, Window(64, 5, 16), Window(48, 168, 42));
        QuotaRemainder Fold(params QuotaSnapshot[] hidden) => new QuotaPanelDisplay([.. Fixtures.Take(3), .. hidden],
            [Codex, ClaudeCode, Cursor, .. hidden.Select(h => h.Provider)], null, Now).Overview.Remainder!;
        Assert.Equal(QuotaAttention.Alert, Fold(paused, stale, fast).BadgeAttention);
        Assert.Equal(QuotaAttention.Paused, Fold(paused, stale, calm).BadgeAttention);
        Assert.Equal(QuotaAttention.Stale, Fold(calm, stale).BadgeAttention);
        Assert.Null(Fold(calm, S(Grok, null, Window(88, 168, 71))).BadgeAttention);
        Assert.Equal("其余 3 个订阅，其中有需要留意的，其中有读取已暂停的，其中有显示上次读取额度的", Fold(paused, stale, fast).AccessibilityLabel);
    }

    [Fact]
    public void paceBoundariesAndForecastsUseUnroundedPercentages()
    {
        (double left, double hours, double due, PaceTone tone, string? comment, string? prediction)[] examples = [
            (45,20,50,Neutral,"进度正常","eta"), (55,20,50,Neutral,"进度正常","reset"),
            (44.9,20,50,Amber,"超额 5%","eta"), (56,20,50,Neutral,"余量 6%","reset"),
            (9,20,86,Red,"超额 77%",null), (10,20,86,Neutral,null,null),
            (9,20,85,Red,"超额 76%","eta"), (10,100,85,Amber,"超额 75%","eta"),
            (10,100,50,Amber,"超额 40%","eta"), (20,6,100.0/3,Red,"超额 13%","eta"),
            (49,2,50,Neutral,"进度正常","eta"), (19,5,20,Neutral,"进度正常","eta"),
            (9,100,10,Red,"超额 1%","eta"), (9,168,9.2,Red,"超额 1%","eta"),
            (7,8,25.0/480*100,Neutral,"进度正常","reset"), (7,5,7,Neutral,"进度正常","reset"),
            (6.8,5,6.8,Neutral,"进度正常","reset"), (15.8,100,20.8,Neutral,"进度正常","eta"),
            (0,20,99,Red,"已用完",null), (100,20,50,Neutral,"余量 50%","reset")];
        foreach (var (left, hours, due, tone, comment, prediction) in examples)
        {
            var card = Card(S(Codex, Window(left, hours, due)));
            var row = Assert.Single(card.Rows);
            Assert.Equal((tone, comment), (card.Tone, card.Comment));
            Assert.Equal(tone, row.Tone);
            Assert.Equal(tone == Neutral ? null : QuotaAttention.Alert, card.Attention);
            if (prediction == "eta")
                Assert.Equal(left * hours * 3600 * (1 - due / 100) / (100 - left), row.Prediction!.RunsOutInSeconds!.Value, 3);
            else Assert.Equal(prediction == null ? null : new Forecast(null), row.Prediction);
        }
    }

    [Fact]
    public void bothForecastAlertsRequireAtLeastFifteenMinutesBeforeReset()
    {
        foreach (var (used, duration) in new[] { (80.0, 18000), (92.0, 180000) })
            foreach (int offset in new[] { -1, 0, 1 })
            {
                var left = duration - (duration - 900) * used / 100 + offset;
                var row = Card(S(Codex, new(used, Now.AddSeconds(left), duration))).Outer!;
                Assert.Equal(offset < 0 ? Neutral : Red, row.Tone);
                Assert.True(row.Prediction!.RunsOutInSeconds < left);
            }
    }

    [Fact]
    public void unavailableTimingAndResetNeverInventAPrediction()
    {
        var c = Card(S(KimiCode) with
        {
            Meters = [new("daily","Daily", new(99, Now.AddHours(1))),
            new("weekly","Weekly",new(90, WindowSeconds: 604800)), new("old","Model A",new(100,Now))]
        });
        Assert.Equal(("1d", 1d, Red), (c.Tightest!.Label, c.TightestRemaining, c.Tone));
        Assert.Null(c.Comment);
        Assert.All(c.Rows, r => { Assert.Null(r.Prediction); Assert.Null(r.ExpectedRemaining); });
        var daily = Assert.Single(c.Rows, r => r.Id == "daily");
        Assert.Null(daily.WindowSeconds);
        Assert.Equal(3600, daily.SecondsLeft);
        Assert.Null(Assert.Single(c.Rows, r => r.Id == "weekly").Elapsed);
        Assert.Equal("已重置，等下次读取", c.Rows[2].Message);
        Assert.Equal("已用完", Card(S(Codex, new(100))).Comment);
    }

    [Fact]
    public void exhaustedModelOverridesThePaceCommentAndButtonEvenWithoutDuration()
    {
        foreach (double? duration in new double?[] { 604800, null })
        {
            var c = Card(S(ClaudeCode, Window(12, 5, 29)) with { ModelScopedMeters = [new("f", "Fable", new(100, Now.AddHours(1), duration))] });
            Assert.Equal(("已用完", 0d, Red, QuotaAttention.Alert), (c.Comment, c.TightestRemaining, c.Tone, c.TileAttention));
            Assert.Contains(new QuotaPopoverItem("Fable 额度已用完", null), c.PopoverAlerts(TimeZoneInfo.Utc));
        }
    }

    [Fact]
    public void hiddenFableGetsTheAlertWhenWeeklyIsEquallyUrgentButFurtherBehind()
    {
        var c = Card(S(ClaudeCode, Window(50, 5, 50), Window(8, 168, 50)) with { SevenDayOpus = Window(6, 168, 35), ModelScopedMeters = [Fable(3, 10)] });
        Assert.Equal(("7d", Red, "Fable", 3d, "超额 42%"), (c.Outer!.Label, c.Outer.Tone, c.AdditionalAlert!.Label, c.TightestRemaining, c.Comment));
    }

    [Fact]
    public void claudeWeeklyWithFableHasOneBarAndAlertsOnFable()
    {
        var c = Card(S(ClaudeCode, null, Window(60, 168, 50)) with { ModelScopedMeters = [Fable()] });
        Assert.Equal(["7d", "Fable"], Labels(c.Rows));
        Assert.Equal(["7d"], Labels(c.RowWindows));
        Assert.Null(c.Inner);
        Assert.Equal(("Fable", Red, 3d), (c.AdditionalAlert!.Label, c.Tone, c.TightestRemaining));
        Assert.Equal("Fable 额度快用完了", Assert.Single(c.PopoverAlerts(TimeZoneInfo.Utc)).Title);
    }

    [Fact]
    public void rowBarsAreTheRecognisedPeriodsAndNeverAModelAllowanceOrExtra()
    {
        var s = Fixtures[1] with { SevenDayOpus = Window(4, 168, 14), ModelScopedMeters = [Fable(9, 61)], ExtraUsage = new(true, 99, 100) };
        var c = Card(s);
        Assert.Equal(("Opus", 4d), (c.Tightest!.Label, c.TightestRemaining));
        Assert.Equal(["5h", "7d"], Labels(c.RowWindows));
        Assert.Equal(["7d"], Labels(Card(s with { FiveHour = null }).RowWindows));
        var pool = Card(S(Cursor) with { Meters = [new("team", "Team", Window(5, 720, 33))] });
        Assert.Null(pool.Outer);
        Assert.Equal(["Team"], Labels(pool.RowWindows));
        // Without 5h the shorter period is drawn (Mac ModernQuotaWindows.split).
        var daily = Card(S(KimiCode) with { Meters = [new("d", "Daily", Window(50, 24, 50)), new("w", "Weekly", Window(60, 168, 50))] });
        Assert.Equal(["1d"], Labels(daily.RowWindows));
    }

    [Fact]
    public void claudeExtraUsageFromTheBackendIsTheLastRowWithoutPaceOrRed()
    {
        // The backend sends extra_usage as an on-demand meter and Opus / Sonnet as the Mac's fields.
        var s = Fixtures[1] with
        {
            ModelScopedMeters = [Fable(58, 39)], SevenDayOpus = Window(39, 168, 39), SevenDaySonnet = Window(91, 168, 39),
            Meters = [new("on-demand", "额外", new(99))],
        };
        var c = Card(s);
        Assert.Equal(["5h", "7d", "Fable", "Opus", "Sonnet", "额外"], Labels(c.Rows));
        Assert.Equal(["5h", "7d"], Labels(c.RowWindows));
        var extra = c.Rows[^1];
        Assert.Equal((99d, Neutral), (extra.UsedPercent!.Value, extra.Tone));
        Assert.Null(extra.ExpectedPercent(QuotaDisplayMode.Used));
        Assert.Null(extra.Prediction);
        Assert.Equal(["5h", "7d"], Labels(Card(Fixtures[1]).Rows));
    }

    [Fact]
    public void expiredPeriodsLeaveTheTightestAllowanceAsTheOnlyBar()
    {
        var expired = new QuotaWindow(40, Now.AddMinutes(-1), 18000);
        var c = Card(S(ClaudeCode, expired, expired) with { ModelScopedMeters = [Fable()] });
        Assert.Null(c.Outer);
        Assert.Equal("Fable", c.Tightest!.Label);
        Assert.Equal(["Fable"], Labels(c.RowWindows));
        Assert.Equal(["Opus"], Labels(Card(S(ClaudeCode) with { SevenDayOpus = Window(30, 168, 50), ExtraUsage = new(true, 90, 100) }).RowWindows));
        Assert.Equal(["Code review"], Labels(Card(S(Codex) with { Meters = [new("r", "Code review", new(10))] }).RowWindows));
        Assert.Empty(Card(S(Codex, expired)).RowWindows);
    }

    [Fact]
    public void claudeProWithoutModelAllowancesShowsOnlyItsTwoWindows()
    {
        var c = Card(Fixtures[1] with { PlanLabel = "Pro" });
        Assert.Equal(("Claude", "Pro"), (c.RowName, c.PlanLabel));
        Assert.Equal(["5h", "7d"], Labels(c.Rows));
        Assert.Null(c.AdditionalAlert);
        Assert.Equal(("7d", "5h"), (c.Outer!.Label, c.Inner!.Label));
    }

    [Fact]
    public void claudeWeeklyAloneHasOneRingAndOneRow()
    {
        var c = Card(S(ClaudeCode, null, Window(60, 168, 50)));
        Assert.Equal("7d", Assert.Single(c.Rows).Label);
        Assert.Same(c.Rows[0], c.Outer);
        Assert.Null(c.Inner);
        Assert.Null(c.AdditionalAlert);
    }

    [Fact]
    public void codexFeatureQuotaNeverFillsAMissingRing()
    {
        var s = S(Codex, null, Window(8, 168, 50)) with { Meters = [new("review", "Code review", Window(5, 168, 50))] };
        var c = Card(s);
        Assert.Equal(["7d", "Code review"], Labels(c.Rows));
        Assert.Null(c.Inner);
        Assert.Equal("review", c.AdditionalAlert!.Id);
        var feature = Card(s with { SevenDay = null });
        Assert.Null(feature.Outer);
        Assert.Equal(5, feature.TightestRemaining);
        Assert.Equal(["Code review"], Labels(feature.RowWindows));
    }

    [Fact]
    public void multipleModelAllowancesUseTheirOwnTimingAndStaySeparateFromTheMainRings()
    {
        var c = Card(S(ClaudeCode, Window(36, 5, 16), Window(53, 168, 39)) with
        {
            SevenDayOpus = Window(4, 168, 14),
            SevenDaySonnet = Window(33, 168, 31),
            ExtraUsage = new(true, 100, 100),
            PlanLabel = "Max",
            ResetCreditsCount = 2,
            ModelScopedMeters = [new("a", "Model A", Window(9, 168, 61)), new("b", "Model B", new(98))]
        });
        Assert.Equal(["5h", "7d", "Model A", "Model B", "Opus", "Sonnet", "额外"], Labels(c.Rows));
        Assert.Equal(["5h", "7d"], Labels(c.RowWindows));
        Assert.Equal(("超额 52%", "Model A", 2d, "Max", 2),
            (c.Comment, c.AdditionalAlert!.Label, c.TightestRemaining, c.PlanLabel, c.ResetCreditsCount));
        Assert.Equal(Neutral, c.Rows[^1].Tone);
    }

    [Fact]
    public void calendarMonthCanBeTightestAndPayAsYouGoNeverOwnsARing()
    {
        var month = new QuotaMeter("m", "Monthly", new(78));
        var c = Card(S(OpenCodeGo, Window(64, 5, 16), Window(48, 168, 39)) with { Meters = [month] });
        Assert.Equal(["5h", "7d", "mo"], Labels(c.Rows));
        Assert.Equal("mo", c.Tightest!.Label);
        Assert.Equal(("7d", "5h"), (c.Outer!.Label, c.Inner!.Label));
        var cursor = Card(S(Cursor) with { Meters = [new("on-demand", "On-demand", new(100)), month] });
        Assert.Equal(("mo", 22d, Neutral), (cursor.Outer!.Label, cursor.TightestRemaining, cursor.Tone));
        Assert.Equal(["mo"], Labels(cursor.RowWindows));
        Assert.Null(cursor.Inner);
        Assert.Null(cursor.Outer.Prediction);
    }

    [Fact]
    public void selectionAndRefreshFollowOnlyEnabledSubscriptions()
    {
        QuotaPanelDisplay Panel(Provider[] enabled, Provider? selected) => new(Fixtures, enabled, selected, Now);
        var empty = Panel([], Codex);
        Assert.True(empty.IsEmpty);
        Assert.Equal(("还没有要看的订阅", "去设置"), (empty.EmptyTitle, empty.EmptyActionLabel));
        Assert.Empty(empty.Subscriptions);
        Assert.Empty(empty.RefreshTargets);
        Assert.Null(empty.Selected);
        var single = Panel([Grok], Grok);
        Assert.False(single.Selectable);
        Assert.Null(single.Selected);
        Assert.Equal(Grok, Assert.Single(single.Overview.Rows).Provider);
        Provider[] order = [Grok, ClaudeCode, Cursor, Codex];
        var overview = Panel(order, ZCode);
        Assert.True(overview.Selectable);
        Assert.Null(overview.Selected);
        Assert.Equal(order, overview.RefreshTargets);
        Assert.Equal(order, overview.Overview.Rows.Select(r => r.Provider));
        Assert.Null(overview.Overview.Remainder);
        var selected = Panel(order, Cursor);
        Assert.Equal(Cursor, selected.Selected);
        Assert.Equal(order, selected.RefreshTargets);
    }

    [Fact]
    public void exhaustedWithoutAWindowIsOneRedSubscriptionWithNoInventedMeter()
    {
        var s = new QuotaSnapshot(Codex, QuotaStatus.NoData) { EmptyReason = EmptyReason.LimitReached };
        var p = new QuotaPanelDisplay([s], [Codex, Cursor], Codex, Now);
        var codex = p.Subscriptions[0];
        Assert.Equal(("已用完", 0d, Red), (codex.DetailTitle, codex.TightestRemaining, codex.Tone));
        Assert.Empty(codex.Rows);
        Assert.Empty(codex.RowWindows);
        Assert.Equal(("已用完", true, (QuotaAttention?)null), (codex.EmptyRowMessage, codex.StrongMessage, codex.TileAttention));
        Assert.Equal(QuotaAttention.Alert, codex.Attention);
        Assert.Null(codex.RecoveryLabel);
    }

    [Fact]
    public void coldReadsShowSkeletonsAndWarmRefreshesKeepTheirNumbers()
    {
        var p = new QuotaPanelDisplay([Fixtures[0]], [Cursor, Codex], Cursor, Now, new HashSet<Provider> { Cursor, Codex });
        Assert.True(p.IsRefreshing);
        var cursor = p.Subscriptions[0];
        Assert.True(cursor.ShowsSkeleton);
        Assert.Equal("正在读取…", cursor.DetailTitle);
        Assert.Null(cursor.TightestRemaining);
        Assert.Null(cursor.Attention);
        Assert.Null(cursor.RecoveryLabel);
        Assert.Equal((ReadState.Normal, 12d), (p.Subscriptions[1].ReadState, p.Subscriptions[1].TightestRemaining));
    }

    [Fact]
    public void emptyStatesSayWhyInTheBarsPlaceAndOfferOnlyTheApplicableWayOut()
    {
        (Provider p, QuotaStatus status, Failure? failure, EmptyReason? empty, CursorSignIn? signIn, ReadState state, string comment, string title, string message, string? fix, QuotaAction? action)[] cases = [
            (Cursor,QuotaStatus.NoData,null,null,CursorSignIn.Required,ReadState.NeedsLogin,"需登录","需要登录 Cursor","需登录","去登录",QuotaAction.CursorSettings),
            (Cursor,QuotaStatus.NoData,null,null,CursorSignIn.Expired,ReadState.LoginExpired,"登录已失效","Cursor 登录已失效","登录已失效","去登录",QuotaAction.CursorSettings),
            (Cursor,QuotaStatus.Unauthorized,Failure.CredentialsNotFound,null,null,ReadState.NeedsLogin,"需登录","请先登录 Cursor","需登录","去登录",QuotaAction.Retry),
            (ClaudeCode,QuotaStatus.Unauthorized,Failure.CredentialsRejected,null,null,ReadState.LoginExpired,"登录已失效","登录已失效，请重新登录","在 Claude Code 里重新登录",null,QuotaAction.Retry),
            (KimiCode,QuotaStatus.Unauthorized,Failure.CredentialsNotFound,null,null,ReadState.NeedsLogin,"需登录","请先登录 Kimi Code","在 Kimi Code 里登录",null,QuotaAction.Retry),
            (ZCode,QuotaStatus.Unauthorized,Failure.CredentialsRejected,null,null,ReadState.LoginExpired,"Key 无效","API Key 无效，请在设置中更换","Key 无效","去设置",QuotaAction.Retry),
            (Antigravity,QuotaStatus.Unauthorized,Failure.CredentialsRejected,null,null,ReadState.NeedsLogin,"需登录","请在 Antigravity 中登录","在 Antigravity 里登录",null,QuotaAction.Retry),
            // OpenCode renews an expired sign-in when it is opened; a rejected one needs a new sign-in.
            (OpenCodeGo,QuotaStatus.NoData,Failure.CredentialsExpired,null,null,ReadState.LoginExpired,"登录已失效","打开 OpenCode 后自动显示","打开 OpenCode 后自动显示",null,null),
            (OpenCodeGo,QuotaStatus.Unauthorized,Failure.CredentialsRejected,null,null,ReadState.LoginExpired,"登录已失效","请在 OpenCode 中重新登录后重试","在 OpenCode 里重新登录",null,QuotaAction.Retry),
            (OpenCodeGo,QuotaStatus.NoData,Failure.CredentialsNotFound,null,null,ReadState.NeedsLogin,"需登录","在 OpenCode 里登录后自动显示","在 OpenCode 里登录",null,null),
            (Grok,QuotaStatus.NoData,Failure.CredentialsNotFound,null,null,ReadState.NeedsLogin,"需登录","运行 grok login 后可实时读取","运行 grok login 登录",null,null),
            (Grok,QuotaStatus.RetryableError,Failure.EndpointTimedOut,null,null,ReadState.ReadFailed,"读取失败","暂时读不到额度","读取失败","重试",QuotaAction.Retry),
            (Codex,QuotaStatus.Error,null,null,null,ReadState.ReadFailed,"读取失败","暂时读不到额度","读取失败","重试",QuotaAction.Retry),
            (ClaudeCode,QuotaStatus.NoData,null,EmptyReason.NonessentialTrafficDisabled,null,ReadState.OrganizationPolicy,"组织策略","组织策略关闭了 Claude Code 非必要流量 · 无法读取","组织策略关闭了 Claude Code 非必要流量 · 无法读取",null,null),
            (ClaudeCode,QuotaStatus.NoData,null,EmptyReason.SessionWithoutPlanLimits,null,ReadState.NonSubscriptionLogin,"未使用订阅登录","Claude Code 未使用订阅登录","未使用订阅登录","去设置",null),
            (Codex,QuotaStatus.NoData,null,EmptyReason.NoWindow,null,ReadState.Normal,"无窗口","没有生效的额度窗口","无窗口",null,null)];
        foreach (var e in cases)
        {
            var c = Card(new(e.p, e.status) { EmptyReason = e.empty, LiveFailure = e.failure, SignIn = e.signIn, FetchedAt = Now });
            Assert.Equal((e.comment, e.state, e.title, e.message, e.fix, e.action), (c.Comment, c.ReadState, c.DetailTitle, c.EmptyRowMessage, c.RecoveryLabel, c.Action));
            Assert.Equal(e.state is ReadState.NeedsLogin or ReadState.LoginExpired, c.StrongMessage);
            Assert.Equal(e.failure == Failure.EndpointTimedOut ? "读取超时" : null, c.DetailReason);
            Assert.Null(c.TightestRemaining);
            Assert.Empty(c.RowWindows);
            Assert.Null(c.TileAttention);
            Assert.Null(c.Attention);
            Assert.Equal(new QuotaPopoverItem(e.title, c.DetailReason), Assert.Single(c.PopoverAlerts(TimeZoneInfo.Utc)));
        }
    }

    /// <summary>An expired OpenCode sign-in renews when OpenCode opens: the row, the popover and Narrator say the same; a rejected one asks for a new sign-in.</summary>
    [Fact]
    public void openCodeExpiredAndRejectedSignInsSayDifferentThings()
    {
        var expired = Card(new(OpenCodeGo, QuotaStatus.NoData) { LiveFailure = Failure.CredentialsExpired, FetchedAt = Now });
        Assert.Equal("打开 OpenCode 后自动显示", expired.EmptyRowMessage);
        Assert.Equal("打开 OpenCode 后自动显示", Assert.Single(expired.PopoverAlerts(TimeZoneInfo.Utc)).Title);
        Assert.Equal("OpenCode Go，打开 OpenCode 后自动显示", expired.AccessibilityLabel(TimeZoneInfo.Utc));
        var rejected = Card(new(OpenCodeGo, QuotaStatus.Unauthorized) { LiveFailure = Failure.CredentialsRejected, FetchedAt = Now });
        Assert.Equal("在 OpenCode 里重新登录", rejected.EmptyRowMessage);
        Assert.Equal("请在 OpenCode 中重新登录后重试", Assert.Single(rejected.PopoverAlerts(TimeZoneInfo.Utc)).Title);
        Assert.Equal("OpenCode Go，在 OpenCode 里重新登录", rejected.AccessibilityLabel(TimeZoneInfo.Utc));
        Assert.Null(expired.RecoveryLabel);
        Assert.Null(rejected.RecoveryLabel);
    }

    /// <summary>A failure the backend does not retry has no 「重试」: a click would send a vendor request it should not.</summary>
    [Theory]
    [InlineData(Provider.ClaudeCode, QuotaStatus.NoData, Failure.ClaudeBinaryNotFound, "未找到 Claude Code")]
    [InlineData(Provider.Cursor, QuotaStatus.NoData, Failure.CredentialsEncrypted, "登录信息已加密，暂时读不了")]
    [InlineData(Provider.ClaudeCode, QuotaStatus.NoData, Failure.DesktopRecordStale, "Claude 桌面端记录已过期")]
    [InlineData(Provider.Antigravity, QuotaStatus.NoData, Failure.ProgramNotFound, "请安装 agy 或 Antigravity")]
    public void aFailureWithoutARetryActionOffersNoRetry(Provider p, QuotaStatus status, Failure failure, string title)
    {
        var c = Card(new(p, status) { LiveFailure = failure, FetchedAt = Now });
        Assert.Equal((ReadState.ReadFailed, "读取失败", title, (QuotaAction?)null), (c.ReadState, c.EmptyRowMessage, c.DetailTitle, c.Action));
        Assert.Null(c.Recovery);
        Assert.Null(c.RecoveryLabel);
        Assert.Equal($"{p.DisplayName()}，{title}", c.AccessibilityLabel(TimeZoneInfo.Utc));
    }

    [Theory]
    [InlineData(Failure.EgressRegionUnsupported, "网络出口在中国大陆，已暂停读取")]
    [InlineData(Failure.EgressUnconfirmed, "无法确认网络出口，已暂停读取")]
    [InlineData(Failure.ProxyNotDetected, "未检测到代理，已暂停读取")]
    [InlineData(Failure.ProxyUnsupported, "代理无法照着走，已暂停读取", "改用 http:// 开头的代理地址（HTTP 端口或混合端口）")]
    [InlineData(Failure.ProxyUnresolved, "系统代理没响应，已暂停读取", "检查代理软件有没有打开、代理地址有没有写对")]
    public void everyNetworkPauseKeepsAvailableMetersAndExplainsItsRoute(Failure failure, string reason, string? remedy = null)
    {
        var s = new QuotaSnapshot(Codex, QuotaStatus.NoData) { LiveFailure = failure, EgressRegion = "CN" };
        var empty = Card(s);
        Assert.Equal((ReadState.Paused, reason, "已暂停读取", reason), (empty.ReadState, empty.DetailTitle, empty.Comment, empty.EmptyRowMessage));
        Assert.Null(empty.Action);
        Assert.Null(empty.RecoveryLabel);
        Assert.Null(empty.TightestRemaining);
        Assert.Null(empty.TileAttention);
        // Only a proxy that cannot be followed or does not answer has a way out to name, in the popover and to Narrator.
        Assert.Equal(new QuotaPopoverItem(reason, remedy), Assert.Single(empty.PopoverAlerts(TimeZoneInfo.Utc)));
        var spoken = remedy == null ? reason : reason + "，" + remedy;
        Assert.Equal("Codex，" + spoken, empty.AccessibilityLabel(TimeZoneInfo.Utc));
        foreach (var left in new[] { 36, 0 })
        {
            var kept = Card(s with { Status = QuotaStatus.Ok, SevenDay = Window(left, 168, 48), Source = QuotaSource.Cache });
            Assert.Equal(left == 0 ? Red : Amber, kept.Tone);
            // The pause is the popover's first line, so the source line does not repeat it.
            Assert.Equal((left, "来源：缓存", QuotaAttention.Paused, true), ((int)kept.TightestRemaining!, kept.SourceNote, kept.TileAttention, kept.KeepsStateBesideMeters));
            Assert.Equal(new QuotaPopoverItem(reason, remedy), Assert.Single(kept.PopoverAlerts(TimeZoneInfo.Utc)));
            Assert.EndsWith(spoken + "，来源：缓存", kept.AccessibilityLabel(TimeZoneInfo.Utc));
            Assert.Null(kept.DetailTitle);
            Assert.Null(kept.RecoveryLabel);
        }
    }

    [Theory]
    [InlineData(QuotaSource.Live, "上次实时读取")]
    [InlineData(QuotaSource.LocalLog, "本地日志")]
    [InlineData(QuotaSource.Cache, "缓存")]
    [InlineData(QuotaSource.DesktopRecord, "Claude 桌面端记录")]
    public void keptNumbersNameTheirSourceAndAnyReason(QuotaSource source, string name)
    {
        var s = Fixtures[0] with { Source = source };
        Assert.Equal(source == QuotaSource.Live ? null : "来源：" + name, Card(s).SourceNote);
        var kept = Card(s with { LiveFailure = Failure.EndpointTimedOut });
        Assert.Equal("来源：" + name + " · 读取超时", kept.SourceNote);
        Assert.Equal((ReadState.Normal, QuotaAttention.Alert, false), (kept.ReadState, kept.Attention, kept.KeepsStateBesideMeters));
        Assert.Equal(12, kept.TightestRemaining);
    }

    /// <summary>Numbers that are not from the read just made say how old they are, on hover in the new panel only (Mac <c>thePopoverSaysHowOldAKeptReadingIs</c>).</summary>
    [Theory]
    [InlineData(0.0, "刚刚")]
    [InlineData(59.0, "刚刚")]
    [InlineData(12.5 * 60, "12 分钟前")]
    [InlineData(3.9 * 3600, "3 小时前")]
    [InlineData(49.0 * 3600, "2 天前")]
    [InlineData(null, null)]
    public void thePopoverSaysHowOldAKeptReadingIs(double? age, string? text)
    {
        var s = Fixtures[0] with { DataAsOf = age is { } seconds ? Now.AddSeconds(-seconds) : null };
        string? Note(QuotaSource source, Failure? failure = null) => Card(s with { Source = source, LiveFailure = failure }).SourceNote;
        Assert.Null(Note(QuotaSource.Live));
        // An earlier read of our own: when it was; unknown, as before.
        var own = text == null ? null : text + "读取";
        Assert.Equal(own ?? "来源：缓存", Note(QuotaSource.Cache));
        Assert.Equal((own ?? "来源：缓存") + " · 没有返回额度", Note(QuotaSource.Cache, Failure.ProgramNoAnswer));
        Assert.Equal((own ?? "来源：上次实时读取") + " · 没有返回额度", Note(QuotaSource.Live, Failure.ProgramNoAnswer));
        // Paused: the reason is already the popover's first line.
        Assert.Equal(own ?? "来源：上次实时读取", Note(QuotaSource.Live, Failure.EgressUnconfirmed));
        // Any other source keeps its name.
        var aged = text == null ? "" : " · " + text;
        Assert.Equal("来源：Claude 桌面端记录" + aged, Note(QuotaSource.DesktopRecord));
        Assert.Equal($"来源：本地日志{aged} · 读取超时", Note(QuotaSource.LocalLog, Failure.EndpointTimedOut));
        // The classic card's line stays as it was.
        Assert.Equal("来源：缓存 · 没有返回额度", ClassicQuota.Source(s with { Source = QuotaSource.Cache, LiveFailure = Failure.ProgramNoAnswer }));
    }

    /// <summary>A failed read that leaves numbers of half an hour ago or more marks the row; a pace alert, a pause and the policy's own badge come first.</summary>
    [Fact]
    public void aFailedReadMarksNumbersThatAreAtLeastHalfAnHourOld()
    {
        QuotaSnapshot Reading(double? minutesAgo, Failure? failure = Failure.ProgramNoAnswer, QuotaSource source = QuotaSource.Cache,
            Provider provider = Grok, double used = 20, double resetsInHours = 100) => new(provider)
            {
                SevenDay = new(used, Now.AddHours(resetsInHours), 168 * 3600), FetchedAt = Now, Source = source, LiveFailure = failure,
                DataAsOf = minutesAgo is { } ago ? Now.AddMinutes(-ago) : null,
            };
        (QuotaSnapshot Snapshot, QuotaAttention? Badge)[] examples = [
            (Reading(29), null), (Reading(30), QuotaAttention.Stale),
            (Reading(120, source: QuotaSource.Live), QuotaAttention.Stale),
            (Reading(29, source: QuotaSource.LocalLog), null), (Reading(120, source: QuotaSource.LocalLog), QuotaAttention.Stale),
            (Reading(120, source: QuotaSource.DesktopRecord, provider: ClaudeCode), QuotaAttention.Stale),
            // Nothing failed, or the age is not known.
            (Reading(120, null), null), (Reading(null), null),
            // Every window has reset: no number is left to mistake for a current one.
            (Reading(120, resetsInHours: -1), null),
            (Reading(120, used: 95), QuotaAttention.Alert), (Reading(120, used: 100), QuotaAttention.Alert),
            (Reading(120, Failure.EgressUnconfirmed), QuotaAttention.Paused)];
        foreach (var (s, badge) in examples)
        {
            var row = Card(s);
            Assert.Equal((badge, badge), (row.Attention, row.TileAttention));
            Assert.Equal(badge == QuotaAttention.Stale, row.AccessibilityLabel(TimeZoneInfo.Utc).Contains("显示上次读取的额度"));
            // The bars stay as bright as any: the numbers are the last ones known, not a stopped reading.
            Assert.Equal(badge == QuotaAttention.Paused, row.KeepsStateBesideMeters);
        }
        var own = Card(Reading(120));
        Assert.Empty(own.PopoverAlerts(TimeZoneInfo.Utc));
        Assert.EndsWith("，显示上次读取的额度，2 小时前读取 · 没有返回额度", own.AccessibilityLabel(TimeZoneInfo.Utc));

        // Folded: 「其余 N 个」 carries the badge and its popover names the row and the age.
        foreach (var (used, badge, title) in new (double, QuotaAttention, string?)[] { (20, QuotaAttention.Stale, null), (100, QuotaAttention.Alert, "Kimi Code 7d 额度已用完") })
        {
            var kimi = Reading(0, null, QuotaSource.Live, KimiCode, used);
            var fold = new QuotaPanelDisplay([Reading(120), kimi], [ClaudeCode, Codex, Cursor, Grok, KimiCode], null, Now).Overview.Remainder!;
            Assert.Equal(badge, fold.BadgeAttention);
            Assert.Contains("其中有显示上次读取额度的", fold.AccessibilityLabel);
            var alerts = fold.PopoverAlerts(TimeZoneInfo.Utc);
            Assert.Equal(new[] { "Grok", title }.OfType<string>(), alerts.Select(a => a.Title));
            Assert.Equal("2 小时前读取 · 没有返回额度", alerts[0].Detail);
        }
        // Running fast as well: the pale yellow badge and the alert first, then the age; the row's own popover says it once, on its last line.
        var fast = new QuotaPanelDisplay([Reading(120, used: 95)], [ClaudeCode, Codex, Cursor, KimiCode, Grok], null, Now).Overview.Remainder!;
        Assert.Equal(QuotaAttention.Alert, fast.BadgeAttention);
        Assert.Equal([new("Grok 7d 额度快用完了", "预计 4 小时后用完，4 天后重置"), new("Grok", "2 小时前读取 · 没有返回额度")], fast.PopoverAlerts(TimeZoneInfo.Utc));
        Assert.Equal("7d 额度快用完了", Assert.Single(fast.HiddenRows[1].PopoverAlerts(TimeZoneInfo.Utc)).Title);
        // Read just now, or not old enough yet: the alert alone.
        foreach (var fresh in new[] { Reading(0, null, QuotaSource.Live, used: 95), Reading(29, used: 95) })
            Assert.Equal("Grok 7d 额度快用完了", Assert.Single(Card(fresh).PopoverAlerts(TimeZoneInfo.Utc, named: true)).Title);
    }

    [Fact]
    public void policyKeepsTheDesktopReadingAndExplainsOnlyTheLiveRead()
    {
        var s = S(ClaudeCode, new(28)) with { Source = QuotaSource.DesktopRecord, LiveFailure = Failure.ClaudeBlockedByPolicy };
        var kept = Card(s);
        Assert.Equal((72d, "组织策略", QuotaAttention.Stale, "来源：Claude 桌面端记录"),
            (kept.TightestRemaining, kept.Comment, kept.TileAttention, kept.SourceNote));
        Assert.True(kept.KeepsStateBesideMeters);
        Assert.Equal("组织策略关闭了 Claude Code 非必要流量", Assert.Single(kept.PopoverAlerts(TimeZoneInfo.Utc)).Title);
        var empty = Card(s with { Status = QuotaStatus.NoData });
        Assert.Empty(empty.Rows);
        Assert.Null(empty.Action);
        Assert.Equal("组织策略关闭了 Claude Code 非必要流量", empty.DetailTitle);
        Assert.Equal("组织策略关闭了 Claude Code 非必要流量 · 无法读取", empty.EmptyRowMessage);
    }

    [Fact]
    public void hoverUsesTheReportedWindowAndThePanelClock()
    {
        var c = Card(S(Codex, Window(70, 4, 25), new(90, Now, 604800)));
        var current = c.Rows[0];
        Assert.Equal((14400d, 10800d, 30d, 3600d), (current.WindowSeconds, current.Elapsed, current.UsedPercent, current.SecondsLeft));
        var expired = c.Rows[1];
        Assert.Equal(604800, expired.WindowSeconds);
        Assert.Null(expired.UsedPercent);
        Assert.Null(expired.Elapsed);
    }

    [Fact]
    public void mixedWindowsKeepMainRowsFirstAndExpiredReadingsExplainThemselves()
    {
        var c = Card(S(OpenCodeGo) with
        {
            Meters = [new("m","Monthly",new(30)),new("s","1h",Window(100,1,50)),
            new("long","Weekly",Window(31,168,39)),new("session","5h",Window(36,5,16)),new("g","Model group",new(3))]
        });
        Assert.Equal(["5h", "7d", "1h", "Model group", "mo"], Labels(c.Rows));
        Assert.Equal("7d", c.Tightest!.Label);
        var expired = Card(S(Codex, new(100, Now.AddSeconds(-1))));
        Assert.Equal("已重置", expired.Comment);
        Assert.Null(expired.TightestRemaining);
        Assert.Equal(Neutral, expired.Tone);
    }

    [Fact]
    public void aFoldedRowThatNeedsASignInSaysSoInThePopoverWithItsName()
    {
        var missing = new QuotaSnapshot(OpenCodeGo, QuotaStatus.NoData) { LiveFailure = Failure.CredentialsNotFound };
        var p = new QuotaPanelDisplay([missing, .. Fixtures], [Codex, ClaudeCode, Cursor, Grok, OpenCodeGo], OpenCodeGo, Now);
        var fold = p.Overview.Remainder!;
        Assert.Equal([Grok, OpenCodeGo], fold.Providers);
        Assert.Null(fold.BadgeAttention);
        Assert.Equal([new QuotaPopoverItem("OpenCode Go 在 OpenCode 里登录后自动显示", null)], fold.PopoverAlerts(TimeZoneInfo.Utc));
        Assert.Equal(OpenCodeGo, p.Selected);
    }

    [Fact]
    public void theFoldPopoverNamesEachFastAllowanceAndWhatABarlessOneHasUsed()
    {
        var claude = Fixtures[1] with { ModelScopedMeters = [Fable(9, 61)] };
        var p = new QuotaPanelDisplay([claude, .. Fixtures], [Codex, Cursor, Grok, ClaudeCode, KimiCode], null, Now);
        var alerts = p.Overview.Remainder!.PopoverAlerts(TimeZoneInfo.Utc);
        Assert.Equal(["Claude 7d 额度用得偏快", "Claude Fable 额度快用完了", "Kimi Code 7d 额度用得偏快"], alerts.Select(a => a.Title));
        Assert.StartsWith("已用 91%，预计 ", alerts[1].Detail);
        Assert.EndsWith("天后重置", alerts[1].Detail);
        var remaining = new QuotaPanelDisplay([claude, .. Fixtures], [Codex, Cursor, Grok, ClaudeCode, KimiCode], null, Now, mode: QuotaDisplayMode.Remaining);
        Assert.StartsWith("还剩 9%，", remaining.Overview.Remainder!.PopoverAlerts(TimeZoneInfo.Utc)[1].Detail);
    }

    [Fact]
    public void theFoldPopoverHasOneColumnWhenEveryHiddenRowHasOneBar()
    {
        var cursor = S(Cursor, null, Window(63, 168, 48)) with { PlanLabel = "Pro" };
        var grok = S(Grok, null, Window(88, 168, 71));
        var p = new QuotaPanelDisplay([cursor, grok, .. Fixtures], [ClaudeCode, Codex, Antigravity, Cursor, Grok], null, Now);
        Assert.Equal(1, p.Overview.Remainder!.SlotCount);
    }

    [Fact]
    public void urgencyAndCommentCanComeFromDifferentWindows()
    {
        var c = Card(S(ClaudeCode, Window(45, 5, 65), Window(72, 168, 60)) with { ModelScopedMeters = [new("m", "Model", Window(8, 168, 9))] });
        Assert.Equal((Red, Amber, "Model", "超额 20%"), (c.Tone, c.Inner!.Tone, c.AdditionalAlert!.Label, c.Comment));
        Assert.Equal("超额 4%", Card(S(ClaudeCode, Window(10.5, 8, 13.5), Window(46, 168, 50))).Comment);
        Assert.Equal("超额 6%", Card(S(ClaudeCode, Window(20, 5, 90), Window(44, 168, 50))).Comment);
    }
}
