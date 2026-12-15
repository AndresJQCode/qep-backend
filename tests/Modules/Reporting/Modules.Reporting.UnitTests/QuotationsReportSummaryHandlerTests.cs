using BuildingBlocks.Application;
using FluentValidation;
using Modules.Reporting.Application;
using Modules.Reporting.Domain;

namespace Modules.Reporting.UnitTests;

/// <summary>
/// El handler del resumen de cotizaciones.
///
/// Comparte con el de pedidos el orden no negociable —autorizar, validar, recien despues tocar el
/// origen— y la regla de la ventana anterior. Lo suyo es el reloj: los tramos de vigencia y la
/// cola de vencimientos dependen de que dia es hoy, y el handler es quien resuelve ese "hoy" para
/// que el origen no consulte ningun reloj.
/// </summary>
public sealed class QuotationsReportSummaryHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid OtherTenant = Guid.Parse("01900000-0000-7000-8000-000000000002");
    private static readonly Guid Advisor = Guid.Parse("01900000-0000-7000-8000-0000000000a1");

    /// <summary>Un instante cualquiera para las pruebas que no miran el hoy.</summary>
    private static readonly DateTimeOffset Now =
        new(2026, 9, 3, 14, 30, 0, TimeSpan.Zero);

    /// <summary>31 de diciembre de 2026 a las 23:00 en Bogotá: en UTC ya es 1 de enero.</summary>
    private static readonly DateTimeOffset NewYearsEveInBogota =
        new(2027, 1, 1, 4, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task SummarizingRejectsATenantThatIsNotTheCallersOne()
    {
        var source = new FakeQuotationsReportSource();
        var handler = Handler(source, OtherTenant, ReportingPermissions.QuotationRead);

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            handler.HandleAsync(
                new GetQuotationsReportSummaryQuery(Filter()),
                TestContext.Current.CancellationToken));

        Assert.Equal("authorization.denied", error.Code);
        Assert.Empty(source.SummarizedCriteria);
    }

    /// <summary>El permiso es el de cotizaciones, no el de pedidos: tenerlos separados es lo unico
    /// que hace que un asesor pueda ver uno y no el otro.</summary>
    [Fact]
    public async Task SummarizingRejectsACallerWithOnlyTheOrdersPermission()
    {
        var source = new FakeQuotationsReportSource();
        var handler = Handler(source, Tenant, ReportingPermissions.OrdersRead);

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            handler.HandleAsync(
                new GetQuotationsReportSummaryQuery(Filter()),
                TestContext.Current.CancellationToken));

        Assert.Equal("authorization.denied", error.Code);
        Assert.Empty(source.SummarizedCriteria);
    }

    [Fact]
    public async Task SummarizingRejectsAnUnknownStatus()
    {
        var source = new FakeQuotationsReportSource();
        var handler = Handler(source, Tenant, ReportingPermissions.QuotationRead);

        var error = await Assert.ThrowsAsync<ValidationException>(() =>
            handler.HandleAsync(
                new GetQuotationsReportSummaryQuery(Filter(status: "Other")),
                TestContext.Current.CancellationToken));

        Assert.Contains(error.Errors, failure => failure.PropertyName == "Status");
        Assert.Empty(source.SummarizedCriteria);
    }

    /// <summary>Los seis estados reales, <c>Converted</c> y <c>Approved</c> incluidos (spec 2026-12-15: lo escribirá la rebanada 5 de
    /// Proyectos y el informe ya lo cuenta). Que el validador rechace un valor inventado (ver
    /// <see cref="SummarizingRejectsAnUnknownStatus"/>) es lo que evita que alguien filtre por un estado que no existe y lea un cero
    /// como "no hubo".</summary>
    [Fact]
    public async Task SummarizingAcceptsTheSixRealStatuses()
    {
        foreach (var status in new[] { "Draft", "Sent", "Expired", "Voided", "Converted", "Approved" })
        {
            var source = new FakeQuotationsReportSource();
            var handler = Handler(source, Tenant, ReportingPermissions.QuotationRead);

            await handler.HandleAsync(
                new GetQuotationsReportSummaryQuery(Filter(status: status)),
                TestContext.Current.CancellationToken);

            Assert.Single(source.SummarizedCriteria);
        }
    }

    /// <summary>El "hoy" de los tramos de vigencia y de la cola de vencimientos es el día del tenant
    /// (spec 2026-09-17, punto 6), no el de UTC ni el de la máquina que corre la API: el 31 de
    /// diciembre a las 23:00 en Bogotá, una cotización que vence el 31 todavía no está vencida.</summary>
    [Fact]
    public async Task SummarizingResolvesTodayInTheTenantsTimeZone()
    {
        var source = new FakeQuotationsReportSource();
        var handler = new GetQuotationsReportSummaryHandler(
            source,
            new QuotationsReportFilterValidator(),
            new FakeExecutionContext(Tenant, ReportingPermissions.QuotationRead),
            new FixedTenantClock(NewYearsEveInBogota),
            new FakeMembershipDirectory());

        await handler.HandleAsync(
            new GetQuotationsReportSummaryQuery(Filter()),
            TestContext.Current.CancellationToken);

        var options = Assert.Single(source.SummarizedOptions);
        Assert.Equal(new DateOnly(2026, 12, 31), options.Today);
        Assert.Equal(ReportSummaryRules.RankSize, options.RankSize);
        Assert.Equal(ReportSummaryRules.ExpiringWithinDays, options.ExpiringWithinDays);
        Assert.Equal(ReportSummaryRules.ExpiringSize, options.ExpiringSize);
    }

    [Fact]
    public async Task SummarizingWithoutADateRangeAsksTheSourceOnceAndHasNoComparison()
    {
        var source = new FakeQuotationsReportSource
        {
            Aggregate = FakeQuotationsReportSource.EmptyAggregate(
                quotationCount: 9, total: 900m),
        };
        var handler = Handler(source, Tenant, ReportingPermissions.QuotationRead);

        var summary = await handler.HandleAsync(
            new GetQuotationsReportSummaryQuery(Filter()),
            TestContext.Current.CancellationToken);

        Assert.Single(source.SummarizedCriteria);
        Assert.Null(summary.Previous);
        Assert.Equal(9, summary.QuotationCount);
        Assert.Equal([new ReportMoneyDto("COP", 900m)], summary.Totals);
    }

    [Fact]
    public async Task SummarizingWithADateRangeComparesAgainstTheWindowImmediatelyBefore()
    {
        var source = new FakeQuotationsReportSource
        {
            Aggregate = FakeQuotationsReportSource.EmptyAggregate(30, 3_000m),
            PrecedingAggregate = FakeQuotationsReportSource.EmptyAggregate(20, 2_500m),
        };
        var handler = Handler(source, Tenant, ReportingPermissions.QuotationRead);

        var summary = await handler.HandleAsync(
            new GetQuotationsReportSummaryQuery(
                Filter(from: new DateOnly(2026, 1, 1), to: new DateOnly(2026, 1, 31))),
            TestContext.Current.CancellationToken);

        Assert.Equal(2, source.SummarizedCriteria.Count);
        var preceding = source.SummarizedCriteria[1];
        // La ventana anterior se corta en el día del tenant igual que la pedida (spec 2026-09-17,
        // punto 4): 00:00 del 1 de diciembre y 00:00 del 1 de enero, en Bogotá.
        Assert.Equal(new DateTimeOffset(2025, 12, 1, 5, 0, 0, TimeSpan.Zero), preceding.Period.Start);
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 5, 0, 0, TimeSpan.Zero), preceding.Period.EndExclusive);

        Assert.NotNull(summary.Previous);
        Assert.Equal(20, summary.Previous.Count);
        Assert.Equal([new ReportMoneyDto("COP", 2_500m)], summary.Previous.Totals);
    }

    [Fact]
    public async Task TheComparisonKeepsEveryOtherFilter()
    {
        var source = new FakeQuotationsReportSource
        {
            PrecedingAggregate = FakeQuotationsReportSource.EmptyAggregate(),
        };
        // Con el permiso de ver a todos: sin él, el asesor pedido se reemplaza por el propio y
        // esta prueba mediría el acotamiento, no que la ventana anterior conserve los filtros.
        var handler = Handler(
            source, Tenant, ReportingPermissions.QuotationRead, ReportingPermissions.AllAdvisorsRead);

        await handler.HandleAsync(
            new GetQuotationsReportSummaryQuery(Filter(
                from: new DateOnly(2026, 1, 1),
                to: new DateOnly(2026, 1, 31),
                advisorId: Advisor,
                status: "Sent")),
            TestContext.Current.CancellationToken);

        var preceding = source.SummarizedCriteria[1];
        Assert.Equal(Tenant, preceding.TenantId);
        Assert.Equal(Advisor, preceding.AdvisorId);
        Assert.Equal(QuotationStatusFilter.Sent, preceding.Status);
    }

    /// <summary>
    /// De la ventana anterior sólo se leen el conteo y el monto, así que no se le pide ni el
    /// ranking ni la cola de vencimientos: son cuatro consultas que nadie mira, y la cola de un
    /// periodo que ya paso no significa nada — "vence en 3 dias" medido contra hoy, sobre
    /// cotizaciones de hace dos meses.
    /// </summary>
    [Fact]
    public async Task TheComparisonDoesNotAskForRankingsOrTheExpiringQueue()
    {
        var source = new FakeQuotationsReportSource
        {
            PrecedingAggregate = FakeQuotationsReportSource.EmptyAggregate(),
        };
        var handler = Handler(source, Tenant, ReportingPermissions.QuotationRead);

        await handler.HandleAsync(
            new GetQuotationsReportSummaryQuery(
                Filter(from: new DateOnly(2026, 1, 1), to: new DateOnly(2026, 1, 31))),
            TestContext.Current.CancellationToken);

        var preceding = source.SummarizedOptions[1];
        Assert.Equal(0, preceding.RankSize);
        Assert.Equal(0, preceding.ExpiringSize);
        // El "hoy" no cambia entre las dos: es el mismo instante de ejecucion.
        Assert.Equal(source.SummarizedOptions[0].Today, preceding.Today);
    }

    private static GetQuotationsReportSummaryHandler Handler(
        IQuotationsReportSource source,
        Guid callerTenant,
        params string[] permissions) =>
        new(
            source,
            new QuotationsReportFilterValidator(),
            new FakeExecutionContext(callerTenant, permissions),
            new FixedTenantClock(Now),
            new FakeMembershipDirectory());

    private static QuotationsReportFilter Filter(
        DateOnly? from = null,
        DateOnly? to = null,
        Guid? advisorId = null,
        string? status = null) =>
        new(Tenant, from, to, advisorId, ClientId: null, status);
}
