using System.Globalization;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Qué cierres de una página tienen el plazo de soporte por vencer (tarjeta 806). El plan y el reloj de la empresa son dobles de borde.
/// Hoy es el 2026-12-26 en Bogotá.</summary>
public sealed class ProjectSupportEndingReaderTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Responsible = Guid.Parse("01900000-0000-7000-8000-0000000000f2");
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 26);

    private readonly FakeProjectsBillingPlanSource _plans = new();

    // Un cierre cotizado con esos días de soporte; el plan queda puesto en el doble.
    private ProjectSupportProject Closed(int days, DateOnly closedOn)
    {
        var quotationId = Guid.CreateVersion7();
        _plans.Plans[quotationId] = new ProjectsBillingPlan(
            ProjectBillingMode.Fixed, "COP", false, [], null, [], null, null, days);
        return new ProjectSupportProject(
            Guid.CreateVersion7(), "Portal de pacientes", Responsible, quotationId, ProjectStatus.Closed, closedOn,
            Guid.CreateVersion7());
    }

    private async Task<ProjectSupportPage> ReadAsync(DateTimeOffset now, params ProjectSupportProject[] page)
    {
        var reader = new ProjectSupportEndingReader(
            new ProjectBillingPlanReader(_plans, new FakeTenantDefaultCurrency(), new FakeProjectAddedMilestoneRepository()),
            new FakeTenantClock(now));
        var today = await reader.TodayAsync(Tenant, now, TestContext.Current.CancellationToken);
        return await reader.ReadPageAsync(Tenant, today, page, TestContext.Current.CancellationToken);
    }

    private async Task<IReadOnlyList<ProjectSupportEnding>> ListAsync(DateTimeOffset now, params ProjectSupportProject[] page) =>
        (await ReadAsync(now, page)).Ending;

    private static ProjectSupportNoticeWindow Window(ProjectSupportProject project, string from, string until) =>
        new(project.Id, project.ClosingId, new SupportNoticeWindow(Date(from), Date(until)));

    private static DateOnly Date(string value) => DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task OnlyTheClosingsAboutToEndAreListed()
    {
        var soon = Closed(7, Today);
        var later = Closed(8, Today);
        var without = Closed(0, Today);
        var over = Closed(10, new DateOnly(2026, 12, 15));

        var ending = await ListAsync(Now, soon, later, without, over);

        Assert.Equal(
            new ProjectSupportEnding(soon.Id, "Portal de pacientes", Responsible, soon.ClosingId, new DateOnly(2027, 1, 2)),
            Assert.Single(ending));
    }

    [Fact]
    public async Task EveryClosingThatWasReadGetsItsWindow()
    {
        var soon = Closed(7, Today);
        var later = Closed(30, Today);
        var without = Closed(0, Today);
        var over = Closed(10, new DateOnly(2026, 12, 15));

        var page = await ReadAsync(Now, soon, later, without, over);

        Assert.Equal(
            [
                Window(soon, "2026-12-26", "2027-01-02"),
                Window(later, "2027-01-18", "2027-01-25"),
                new ProjectSupportNoticeWindow(without.Id, without.ClosingId, null),
                Window(over, "2026-12-18", "2026-12-25"),
            ],
            page.Windows);
        Assert.Equal(soon.Id, Assert.Single(page.Ending).ProjectId);
    }

    [Theory]
    [InlineData("2026-11-29")]
    [InlineData("2026-11-26")]
    public async Task ADayWithTheProcessOffIsRecovered(string closedOn)
    {
        var project = Closed(30, DateOnly.Parse(closedOn, CultureInfo.InvariantCulture));

        Assert.Single(await ListAsync(Now, project));
    }

    [Theory]
    [InlineData(4, 59, 0)]
    [InlineData(5, 0, 1)]
    public async Task TodayIsTheDayOfTheCompany(int hour, int minute, int expected)
    {
        // Termina el 2027-01-03: se avisa desde el 27.
        var project = Closed(14, new DateOnly(2026, 12, 20));

        var ending = await ListAsync(new DateTimeOffset(2026, 12, 27, hour, minute, 0, TimeSpan.Zero), project);

        Assert.Equal(expected, ending.Count);
    }

    [Fact]
    public async Task AnUnreadablePlanDoesNotStopTheOthers()
    {
        var broken = Closed(7, Today);
        var good = Closed(7, Today);
        _plans.Missing.Add(broken.QuotationId);

        var page = await ReadAsync(Now, broken, good);

        Assert.Equal(good.Id, Assert.Single(page.Ending).ProjectId);
        Assert.Equal(good.Id, Assert.Single(page.Windows).ProjectId);
    }

    [Fact]
    public async Task ThePlansAreReadOnce()
    {
        Assert.Empty(await ListAsync(Now));
        Assert.Empty(_plans.ManyCalls);

        var ending = await ListAsync(Now, Closed(1, Today), Closed(2, Today), Closed(3, Today));

        Assert.Equal(3, ending.Count);
        Assert.Equal(3, Assert.Single(_plans.ManyCalls).Count);
        Assert.Equal(0, _plans.FindCalls);
    }
}
