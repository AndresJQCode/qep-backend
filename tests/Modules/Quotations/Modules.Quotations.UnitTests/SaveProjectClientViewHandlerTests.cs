using System.Text.Json;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// El ajuste «mostrar la duración» de la vista del cliente (spec 798): apagado hasta que el líder lo prende, y ausente conserva lo
/// guardado, para que un cliente anterior que no manda la clave no lo apague.
/// </summary>
public sealed class SaveProjectClientViewHandlerTests
{
    private static readonly Guid SubjectId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 16, 0, 0, TimeSpan.Zero);

    private static async Task<ProjectClientViewDto> SaveAsync(Quotation quotation, bool? showSchedule)
    {
        var handler = new SaveProjectClientViewHandler(
            new StubQuotationRepository(quotation),
            new TokenAwareQuotationsUnitOfWork(),
            new RecordingQuotationAuditPublisher(),
            new StubQuotationCustomerLookup(new QuotationCustomerRef(
                quotation.ClientId, quotation.TenantId, "CUC-1", true, "Ferretería El Tornillo", null, null, false, false)),
            new StubTenantDirectory(),
            new StubMembershipDirectory(Guid.CreateVersion7()),
            new StubExecutionContext(SubjectId, quotation.TenantId),
            new FixedClock(Now),
            FixedTenantModules.Simulated,
            new ProjectClientViewValidator());

        return await handler.HandleAsync(
            new SaveProjectClientViewCommand(
                quotation.TenantId, quotation.Id.Value, quotation.Version,
                new SaveProjectClientViewRequest(true, false) { ShowSchedule = showSchedule }),
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TheScheduleIsOffUntilTheLeadTurnsItOn()
    {
        var quotation = new ProjectPricingFixtures().PricedQuotation();

        var view = await SaveAsync(quotation, showSchedule: null);

        Assert.False(view.Settings.ShowSchedule);
    }

    [Fact]
    public async Task AnAbsentScheduleKeepsTheSavedOne()
    {
        var quotation = new ProjectPricingFixtures().PricedQuotation();
        Assert.True((await SaveAsync(quotation, showSchedule: true)).Settings.ShowSchedule);

        Assert.True((await SaveAsync(quotation, showSchedule: null)).Settings.ShowSchedule);
        Assert.False((await SaveAsync(quotation, showSchedule: false)).Settings.ShowSchedule);
    }

    [Fact]
    public async Task ChangingTheScheduleRaisesTheVersionAndKeepsTheStage()
    {
        var quotation = ProjectClientResponseTests.Ready();
        var version = quotation.Version;

        var view = await SaveAsync(quotation, showSchedule: true);

        Assert.Equal(version + 1, view.Version);
        Assert.Equal(ProjectQuotationStage.Ready, quotation.ProjectPlan!.Stage);
    }

    [Fact]
    public void AViewSavedBeforeTheScheduleReadsItOff()
    {
        var settings = JsonSerializer.Deserialize<ProjectClientViewSettings>(
            """{"showPhasePrices":true,"showHours":false}""", JsonSerializerOptions.Web)!;

        Assert.False(settings.ShowSchedule);
    }
}
