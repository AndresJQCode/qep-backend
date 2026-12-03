using Modules.Messaging.Application;

namespace Modules.Messaging.UnitTests;

/// <summary>Spec 2026-12-02 (esperas) D-11: el mismo filtro que <c>summary</c>, con un tope propio de 12 meses.</summary>
public sealed class MessagingWaitsQueryTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000c1");

    [Theory]
    [InlineData("2026-01-01", "2026-04-02", ReportGrouping.Day, true)]
    [InlineData("2026-01-01", "2026-04-03", ReportGrouping.Day, false)]
    [InlineData("2025-10-06", "2026-10-11", ReportGrouping.Week, true)]
    [InlineData("2025-10-06", "2026-10-12", ReportGrouping.Week, false)]
    [InlineData("2025-11-01", "2026-10-31", ReportGrouping.Month, true)]
    [InlineData("2025-11-01", "2026-11-01", ReportGrouping.Month, false)]
    public void TheWaitsRangeIsLimitedPerGrouping(string from, string to, ReportGrouping groupBy, bool allowed) =>
        Assert.Equal(allowed, MessagingReportRange.IsWithinWaitsLimit(
            DateOnly.ParseExact(from, "yyyy-MM-dd"), DateOnly.ParseExact(to, "yyyy-MM-dd"), groupBy));

    [Fact]
    public void TheWaitsFilterHasTheSameRulesAsTheSummary()
    {
        static string[] Keys(GetMessagingWaitsReportQuery query) =>
            [.. new GetMessagingWaitsReportValidator().Validate(query).Errors.Select(error => error.PropertyName).Distinct()];

        var from = new DateOnly(2026, 10, 5);
        Assert.Empty(Keys(new GetMessagingWaitsReportQuery(TenantId, from, from, "day", null)));
        Assert.Equal(["from", "to", "groupBy", "channel"], Keys(new GetMessagingWaitsReportQuery(TenantId, null, null, "year", "Telegram")));
        Assert.Equal(["from"], Keys(new GetMessagingWaitsReportQuery(TenantId, from.AddDays(1), from, "day", null)));
    }
}
