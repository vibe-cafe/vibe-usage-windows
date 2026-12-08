using System.Linq;
using VibeUsage.App.Panel;
using Xunit;

namespace VibeUsage.App.Tests;

/// <summary>#167: only the Chinese of a semibold text is drawn bold; Latin, digits and symbols keep their face.</summary>
public sealed class CjkTextTests
{
    [Theory]
    [InlineData("订阅配额", new[] { "订阅配额" }, new[] { true })]
    [InlineData("Vibe Usage", new[] { "Vibe Usage" }, new[] { false })]
    [InlineData("↑", new[] { "↑" }, new[] { false })]
    [InlineData("订阅配额 4 / 8 已开启", new[] { "订阅配额", " 4 / 8 ", "已开启" }, new[] { true, false, true })]
    [InlineData("用量统计（可选）", new[] { "用量统计（可选）" }, new[] { true })]
    [InlineData("请在设置中配置 BigModel API Key", new[] { "请在设置中配置", " BigModel API Key" }, new[] { true, false })]
    [InlineData("等待浏览器确认…", new[] { "等待浏览器确认", "…" }, new[] { true, false })]
    [InlineData("Cursor 单独登录：", new[] { "Cursor ", "单独登录：" }, new[] { false, true })]
    [InlineData("「链接」", new[] { "「链接」" }, new[] { true })]
    public void SplitsChineseFromTheRest(string text, string[] parts, bool[] cjk)
    {
        var split = CjkText.Split(text);
        Assert.Equal(parts, split.Select(p => p.Text));
        Assert.Equal(cjk, split.Select(p => p.Cjk));
        Assert.Equal(text, string.Concat(split.Select(p => p.Text)));
        Assert.Equal(cjk.Contains(true), CjkText.Has(text));
    }

    [Fact]
    public void KeepsSurrogatePairsWhole()
    {
        string text = "A\U00020000B";  // an extension B ideograph between two Latin letters
        var split = CjkText.Split(text);
        Assert.Equal(new[] { "A", "\U00020000", "B" }, split.Select(p => p.Text));
        Assert.Equal(new[] { false, true, false }, split.Select(p => p.Cjk));
    }

    [Fact]
    public void AnEmptyOrMissingTextHasNoParts()
    {
        Assert.Empty(CjkText.Split(""));
        Assert.False(CjkText.Has(""));
        Assert.Empty(CjkText.Split(null));
        Assert.False(CjkText.Has(null));
    }

    [Fact]
    public void KoreanIsLeftOut()
    {
        Assert.False(CjkText.Has("한국어"));      // syllables
        Assert.False(CjkText.Has("\u3131"));      // compatibility jamo ㄱ
        Assert.True(CjkText.Has("\u3105"));       // bopomofo ㄅ
    }

    [Fact]
    public void TheClassicStatisticsSplitTheirCurrencyAndUnits()
    {
        Assert.Equal(new[] { ("￥", true), ("320.40", false) }, CjkText.Split("￥320.40"));
        Assert.Equal(new[] { ("1.2", false), ("千万", true) }, CjkText.Split("1.2千万"));
    }
}
