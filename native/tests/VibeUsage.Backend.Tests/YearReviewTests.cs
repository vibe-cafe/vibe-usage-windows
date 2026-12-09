using System.Text.Json;

namespace VibeUsage.Backend.Tests;

/// <summary>
/// The server's 年终总结 switch on the <c>/api/usage</c> reply (<c>yearReview</c>): present, missing or
/// malformed, the usage itself always reads, and anything but a well-formed switch reads as none.
/// </summary>
public class YearReviewTests
{
    private const string Bucket = """
        {"source":"codex","project":"p","model":"m","hostname":"h","bucketStart":"2026-12-09T00:00:00Z",
         "inputTokens":12,"outputTokens":2,"cachedInputTokens":1,"reasoningOutputTokens":0,"totalTokens":15}
        """;

    private static UsageData Read(string? yearReview)
    {
        string field = yearReview == null ? "" : $""","yearReview":{yearReview}""";
        using var doc = JsonDocument.Parse($$"""{"buckets":[{{Bucket}}],"hasAnyData":true,"desktopReadId":7{{field}}}""");
        return Wire.Read<UsageData>(doc.RootElement);
    }

    private static void UsageStillReads(UsageData data)
    {
        Assert.Single(data.Buckets);
        Assert.Equal(15, data.Buckets[0].TotalTokens);
        Assert.True(data.HasAnyData);
        Assert.Equal(7UL, data.DesktopReadId);
    }

    [Theory]
    [InlineData("""{"year":2026,"show":true}""", 2026, true)]
    [InlineData("""{"year":2026,"show":false}""", 2026, false)]
    [InlineData("""{"show":true,"year":2027,"extra":{"ignored":[1,2]}}""", 2027, true)]
    [InlineData("""{"year":2000,"show":true}""", 2000, true)]
    [InlineData("""{"year":2100,"show":true}""", 2100, true)]
    public void AWellFormedSwitchReads(string field, int year, bool show)
    {
        var data = Read(field);
        UsageStillReads(data);
        Assert.Equal(new YearReview(year, show), data.YearReview);
    }

    [Fact]
    public void AnOlderServerWithoutTheFieldReadsAsNone()
    {
        var data = Read(null);
        UsageStillReads(data);
        Assert.Null(data.YearReview);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("\"2026\"")]
    [InlineData("2026")]
    [InlineData("[2026,true]")]
    [InlineData("{}")]
    [InlineData("""{"year":2026}""")]
    [InlineData("""{"show":true}""")]
    [InlineData("""{"year":"2026","show":true}""")]
    [InlineData("""{"year":2026.5,"show":true}""")]
    [InlineData("""{"year":99999999999,"show":true}""")]
    [InlineData("""{"year":-1,"show":true}""")]
    [InlineData("""{"year":26,"show":true}""")]
    [InlineData("""{"year":1999,"show":true}""")]
    [InlineData("""{"year":2101,"show":true}""")]
    [InlineData("""{"year":20260,"show":true}""")]
    [InlineData("""{"year":2026,"show":"true"}""")]
    [InlineData("""{"year":2026,"show":1}""")]
    [InlineData("""{"year":2026,"show":null}""")]
    [InlineData("""{"year":null,"show":true}""")]
    public void AMalformedSwitchReadsAsNoneAndTheUsageStillReads(string field)
    {
        var data = Read(field);
        UsageStillReads(data);
        Assert.Null(data.YearReview);
    }

    [Fact]
    public void TheSwitchSurvivesTheWireBothWays()
    {
        var data = Read("""{"year":2026,"show":true}""");
        var written = Wire.Element(data);
        Assert.Equal(2026, written.GetProperty("yearReview").GetProperty("year").GetInt32());
        Assert.True(written.GetProperty("yearReview").GetProperty("show").GetBoolean());
        Assert.Equal(data.YearReview, Wire.Read<UsageData>(written).YearReview);
    }

    [Fact]
    public void ASnapshotEventCarriesIt()
    {
        // The backend's usage event ("usage" with query and data) parses through the same type.
        using var doc = JsonDocument.Parse("""{"query":{"kind":"days","days":1},"data":{"buckets":["""
            + Bucket + """],"hasAnyData":true,"yearReview":{"year":2026,"show":true}}}""");
        var snapshot = Wire.Read<UsageSnapshot>(doc.RootElement);
        Assert.Equal(new YearReview(2026, true), snapshot.Data.YearReview);
        Assert.Single(snapshot.Data.Buckets);
    }
}
