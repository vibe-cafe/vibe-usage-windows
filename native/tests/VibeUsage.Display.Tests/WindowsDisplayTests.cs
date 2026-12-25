using System.Globalization;
using static VibeUsage.Display.Tests.QuotaPanelDisplayTests;

namespace VibeUsage.Display.Tests;

public class WindowsDisplayTests
{
    [Theory]
    [InlineData(Failure.DesktopRecordStale, "Claude 桌面端记录已过期")]
    [InlineData(Failure.DesktopMultipleInstalls, "装了多份 Claude 桌面端，账号不明确")]
    [InlineData(Failure.DesktopMixedOrganizations, "Claude 桌面端记录涉及多个组织，账号不明确")]
    [InlineData(Failure.DesktopRecordUnreadable, "Claude 桌面端记录无法解析")]
    public void desktopRecordNamesOnlyTheReportedFailure(Failure failure, string text)
    {
        var c = Card(new(Provider.ClaudeCode, QuotaStatus.NoData) { Source = QuotaSource.DesktopRecord, LiveFailure = failure });
        Assert.Equal(text, c.DetailTitle);
        Assert.Equal(("读取失败", (string?)null), (c.EmptyRowMessage, c.RecoveryLabel));
        Assert.Empty(c.Rows);
        Assert.Null(c.RecordTime);
    }

    [Fact]
    public void desktopRecordShowsTheProductionTimeInTheViewersZone()
    {
        var s = new QuotaSnapshot(Provider.ClaudeCode)
        {
            FiveHour = new(50),
            DataAsOf = Now.AddHours(-1),
            FetchedAt = Now,
            Source = QuotaSource.DesktopRecord,
            SourceLabel = "Claude 桌面历史额度 · 非实时 · 非本机独占用量"
        };
        var c = Card(s);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Singapore");
        var culture = CultureInfo.GetCultureInfo("zh-CN");
        Assert.Equal("记录时间 " + TimeZoneInfo.ConvertTime(Now.AddHours(-1), zone).ToString("G", culture), c.RecordTimeText(zone, culture));
        Assert.Equal("来源：Claude 桌面端记录", c.SourceNote);
        Assert.Equal(c.SourceNote, Card(s with { SourceLabel = null }).SourceNote);
        Assert.Null(Card(s with { Source = QuotaSource.Cache }).RecordTimeText(zone, culture));
        Assert.Null(Card(s with { DataAsOf = null }).RecordTime);
    }

    /// <summary>
    /// The new panel names the record in the Mac's words, the classic card in the record's own. Standing in
    /// for a live read that gave nothing, both cards say why, and keep the record's time.
    /// </summary>
    [Theory]
    [InlineData(null, "来源：Claude 桌面端记录", null)]
    [InlineData(Failure.ClaudeTimedOut, "来源：Claude 桌面端记录 · 读取超时", "来源：Claude 桌面端记录 · 读取超时")]
    // A pause is the popover's first line already.
    [InlineData(Failure.EgressRegionUnsupported, "来源：Claude 桌面端记录", "来源：Claude 桌面端记录 · 网络出口在中国大陆，已暂停读取")]
    public void desktopRecordBehindAFailedReadSaysWhy(Failure? failure, string popover, string? classic)
    {
        var s = new QuotaSnapshot(Provider.ClaudeCode)
        {
            Meters = [new("desktop-fh", "5h", new(64)), new("desktop-sd", "7d", new(69))],
            DataAsOf = Now.AddHours(-1),
            Source = QuotaSource.DesktopRecord,
            SourceLabel = "Claude 桌面历史额度 · 非实时 · 非本机独占用量",
            LiveFailure = failure,
            EgressRegion = "CN"
        };
        var c = Card(s);
        Assert.Equal((popover, s.DataAsOf), (c.SourceNote, c.RecordTime));
        Assert.Equal((classic ?? s.SourceLabel, (string?)null), (ClassicQuota.Source(s), ClassicQuota.AccountNote(s)));
        Assert.Equal(["5h", "7d"], c.RowWindows.Select(m => m.Label));
        Assert.Equal(failure == Failure.EgressRegionUnsupported ? QuotaAttention.Paused : null, c.TileAttention);
        // Without numbers the classic card keeps the record's own line beside its reason.
        var unusable = s with { Status = QuotaStatus.NoData, LiveFailure = Failure.DesktopRecordStale };
        Assert.Equal(s.SourceLabel, ClassicQuota.Source(unusable));
    }

    /// <summary>Claude Code is signed in to another account than Claude Desktop: said on hover only, on both panels.</summary>
    [Fact]
    public void anotherAccountIsNamedOnHoverOnly()
    {
        var s = new QuotaSnapshot(Provider.ClaudeCode) { FiveHour = new(64), Source = QuotaSource.Live, SourceLabel = "Claude Code 登录的账号" };
        Assert.Equal("来源：Claude Code 登录的账号", Card(s).SourceNote);
        Assert.Equal(((string?)null, "来源：Claude Code 登录的账号"), (ClassicQuota.Source(s), ClassicQuota.AccountNote(s)));
        Assert.Null(Card(s).RecordTime);

        // Kept after a read that failed, or was paused; from the live read or from Claude Code's cache.
        foreach (var source in new[] { QuotaSource.Live, QuotaSource.Cache })
        {
            var kept = s with { Source = source, LiveFailure = Failure.ClaudeTimedOut };
            var origin = source == QuotaSource.Live ? "上次实时读取" : "缓存";
            Assert.Equal($"来源：Claude Code 登录的账号 · {origin} · 读取超时", Card(kept).SourceNote);
            Assert.Equal($"来源：Claude Code 登录的账号 · {origin}", Card(kept with { LiveFailure = Failure.EgressUnconfirmed }).SourceNote);
            Assert.Equal(source == QuotaSource.Live ? "来源：上次实时读取 · 读取超时" : "来源：缓存 · 读取超时", ClassicQuota.Source(kept));
        }

        var same = s with { SourceLabel = null };
        Assert.Equal(((string?)null, (string?)null, (string?)null), (Card(same).SourceNote, ClassicQuota.Source(same), ClassicQuota.AccountNote(same)));
    }

    [Fact]
    public void foldedSourcesFollowOnlyClaudesVisibleNumbersAndDoNotRepeatPauses()
    {
        var zone = TimeZoneInfo.Utc;
        var culture = CultureInfo.InvariantCulture;
        var claude = new QuotaSnapshot(Provider.ClaudeCode)
        {
            FiveHour = new(64), Source = QuotaSource.Cache, SourceLabel = "Claude Code 登录的账号",
            LiveFailure = Failure.ClaudeTimedOut
        };
        QuotaPopoverItem? Source(QuotaSnapshot s) => Card(s).FoldSource(zone, culture);
        Assert.Equal(new QuotaPopoverItem("来源：Claude Code 登录的账号 · 缓存 · 读取超时", null), Source(claude));
        Assert.Equal(new QuotaPopoverItem("来源：缓存 · 读取超时", null), Source(claude with { SourceLabel = null }));
        Assert.Null(Source(claude with { SourceLabel = null, Source = QuotaSource.Live, LiveFailure = null }));
        Assert.Null(Source(claude with { FiveHour = new(64, Now.AddMinutes(-1)) }));
        Assert.Null(Source(claude with { Status = QuotaStatus.NoData }));
        Assert.Null(Source(new(Provider.Grok) { SevenDay = new(14), Source = QuotaSource.Cache, LiveFailure = Failure.CliTimedOut }));

        var desktop = claude with { Source = QuotaSource.DesktopRecord, SourceLabel = null, DataAsOf = Now.AddHours(-1) };
        var time = "记录时间 " + desktop.DataAsOf.Value.ToString("G", culture);
        Assert.Equal(new QuotaPopoverItem("来源：Claude 桌面端记录 · 读取超时", time), Source(desktop));
        var paused = Card(desktop with { LiveFailure = Failure.EgressUnconfirmed });
        Assert.Equal(new QuotaPopoverItem("来源：Claude 桌面端记录", time), paused.FoldSource(zone, culture));
        Assert.Equal("Claude 无法确认网络出口，已暂停读取", Assert.Single(paused.PopoverAlerts(zone, named: true)).Title);
    }

    [Fact]
    public void desktopModelAllowancesNeverTakeABar()
    {
        var s = new QuotaSnapshot(Provider.ClaudeCode)
        {
            Source = QuotaSource.DesktopRecord,
            Meters = [new("desktop-so", "Opus", new(98)), new("desktop-sn", "Sonnet", new(35))]
        };
        var c = Card(s);
        Assert.Equal(2, c.TightestRemaining);
        Assert.Equal(["Opus"], c.RowWindows.Select(m => m.Label));
        Assert.Equal("Opus", c.AdditionalAlert!.Label);
    }

    [Theory]
    [InlineData(ZCodeRegion.BigModel, "请在设置中配置 BigModel API Key")]
    [InlineData(ZCodeRegion.Zai, "请在设置中配置 Z.ai API Key")]
    public void missingZCodeKeyNamesItsRegion(ZCodeRegion region, string expected)
    {
        var s = new QuotaSnapshot(Provider.ZCode, QuotaStatus.Unauthorized) { LiveFailure = Failure.CredentialsNotFound };
        var c = new QuotaPanelDisplay([s], [Provider.ZCode], null, Now, region: region).Subscriptions[0];
        Assert.Equal(("需 Key", expected), (c.Comment, c.DetailTitle));
        Assert.Equal("API Key 无效，请在设置中更换", Card(s with { LiveFailure = Failure.CredentialsRejected }).DetailTitle);
    }

    [Fact]
    public void credentialStoreFailureIsNotAnExpiredKey()
    {
        var c = Card(new(Provider.ZCode, QuotaStatus.RetryableError) { LiveFailure = Failure.CredentialStoreUnavailable });
        Assert.Equal(("读取失败", "无法读取 Windows 凭据管理器", QuotaAction.Retry), (c.Comment, c.DetailReason, c.Action));
    }

    [Fact]
    public void cursorSignInTakesPrecedenceOverEncryptedCredentialFailure()
    {
        var c = Card(new(Provider.Cursor, QuotaStatus.NoData) { SignIn = CursorSignIn.Required, LiveFailure = Failure.CredentialsEncrypted });
        Assert.Equal(("需要登录 Cursor", QuotaAction.CursorSettings), (c.DetailTitle, c.Action));
    }
}
