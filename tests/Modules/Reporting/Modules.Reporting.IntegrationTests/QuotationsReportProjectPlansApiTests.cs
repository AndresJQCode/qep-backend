using System.Net;
using System.Net.Http.Json;
using Modules.Quotations.Application;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;
using static Modules.Reporting.IntegrationTests.ReportingApiHarness;

namespace Modules.Reporting.IntegrationTests;

/// <summary>
/// Tarjeta 518: sin <c>projects.manage</c> el informe de cotizaciones deja fuera las de proyecto con plan, en el listado y en cada
/// parte del resumen; con el permiso salen como siempre. Las normales y las de proyecto de noviembre (sin plan) no cambian.
///
/// El plan se siembra por SQL, igual que <c>AnApprovedQuotationSeededBySqlCountsInItsSlice</c>: los helpers que crean una cotización
/// con plan y precio viven en las pruebas de Quotations, y el informe sólo lee el discriminador <c>project_stage</c>.
/// </summary>
public sealed class QuotationsReportProjectPlansApiTests
{
    [Fact]
    public async Task WithoutProjectsManagePlanQuotationsAreLeftOutOfTheListAndEveryPartOfTheSummary()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenant = await RegisterTenantAsync(factory, ManagerPermissions);
        using var client = tenant.Client;
        var seed = await SeedAsync(factory, database, client, tenant.TenantId);

        using var request = new HttpRequestMessage(HttpMethod.Get, SummaryUrl(tenant.TenantId));
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("quotations_report_summary_without_projects_manage.json", request, null, response);
        var listed = await ListAsync(client, tenant.TenantId);

        Assert.Equal(2, listed.Total);
        Assert.Equal(
            new[] { seed.Standard.Id, seed.November.Id }.Order(),
            listed.Items.Select(item => item.QuotationId).Order());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var summary = await ReadSummaryAsync(response);
        MoneyAmount[] totals = [new("COP", seed.Standard.Total + seed.November.Total)];
        Assert.Equal(2, summary.QuotationCount);
        Assert.Equal(totals, summary.Totals);
        Assert.Equal([new MoneyAmount("COP", seed.Standard.Subtotal + seed.November.Subtotal)], summary.Subtotals);
        Assert.Equal([new MoneyAmount("COP", seed.Standard.TaxAmount + seed.November.TaxAmount)], summary.TaxAmounts);

        Assert.Equal(2, summary.Monthly.Sum(month => month.Count));
        Assert.Equal(totals[0].Amount, summary.Monthly.Sum(month => month.Totals.Single().Amount));

        Assert.Equal(6, summary.ByStatus.Count);
        var sent = Assert.Single(summary.ByStatus, slice => slice.Status == "Sent");
        Assert.Equal(2, sent.Count);
        Assert.Equal(totals, sent.Totals);

        Assert.Equal(2, Assert.Single(summary.ByAdvisor).Count);
        Assert.Equal(2, summary.Validity.WithinSevenDays.Count);
        Assert.Equal(
            new[] { seed.Standard.Id, seed.November.Id }.Order(),
            summary.Expiring.Select(entry => entry.QuotationId).Order());

        Assert.NotNull(summary.Previous);
        Assert.Equal(0, summary.Previous.Count);
        Assert.Empty(summary.Previous.Totals);
    }

    [Fact]
    public async Task WithProjectsManagePlanQuotationsCountEverywhereAsBefore()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        var tenant = await RegisterTenantAsync(factory, [.. ManagerPermissions, QuotationsPermissions.ProjectManage]);
        using var client = tenant.Client;
        var seed = await SeedAsync(factory, database, client, tenant.TenantId);

        using var request = new HttpRequestMessage(HttpMethod.Get, SummaryUrl(tenant.TenantId));
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("quotations_report_summary_with_projects_manage.json", request, null, response);
        var listed = await ListAsync(client, tenant.TenantId);

        Assert.Equal(3, listed.Total);
        Assert.Contains(listed.Items, item => item.QuotationId == seed.Plan.Id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var summary = await ReadSummaryAsync(response);
        Assert.Equal(3, summary.QuotationCount);
        MoneyAmount[] totals = [new("COP", seed.Standard.Total + seed.November.Total + seed.Plan.Total)];
        Assert.Equal(totals, summary.Totals);
        Assert.Equal(
            [new MoneyAmount("COP", seed.Standard.Subtotal + seed.November.Subtotal + seed.Plan.Subtotal)],
            summary.Subtotals);
        Assert.Equal(
            [new MoneyAmount("COP", seed.Standard.TaxAmount + seed.November.TaxAmount + seed.Plan.TaxAmount)],
            summary.TaxAmounts);
        Assert.Equal(3, summary.Monthly.Sum(month => month.Count));
        Assert.Equal(totals[0].Amount, summary.Monthly.Sum(month => month.Totals.Single().Amount));
        Assert.Equal(3, Assert.Single(summary.ByStatus, slice => slice.Status == "Sent").Count);
        Assert.Equal(3, Assert.Single(summary.ByAdvisor).Count);
        Assert.Equal(3, summary.Validity.WithinSevenDays.Count);
        Assert.Contains(summary.Expiring, entry => entry.QuotationId == seed.Plan.Id);

        Assert.NotNull(summary.Previous);
        Assert.Equal(1, summary.Previous.Count);
        Assert.Equal([new MoneyAmount("COP", seed.PreviousPlan.Total)], summary.Previous.Totals);
    }

    // Los siete días que terminan hoy: la ventana anterior son los siete de antes.
    private static string Range() =>
        $"from={TodayInBogota().AddDays(-6):yyyy-MM-dd}&to={TodayInBogota():yyyy-MM-dd}";

    private static string SummaryUrl(Guid tenantId) => $"{ReportsUrl(tenantId)}/quotations/summary?{Range()}";

    private static async Task<ReportPageDto<QuotationsReportItem>> ListAsync(HttpClient client, Guid tenantId)
    {
        var page = await client.GetFromJsonAsync<ReportPageDto<QuotationsReportItem>>(
            $"{ReportsUrl(tenantId)}/quotations?{Range()}", TestContext.Current.CancellationToken);
        Assert.NotNull(page);
        return page;
    }

    private static async Task<QuotationsReportSummary> ReadSummaryAsync(HttpResponseMessage response)
    {
        var summary = await response.Content.ReadFromJsonAsync<QuotationsReportSummary>(TestContext.Current.CancellationToken);
        Assert.NotNull(summary);
        return summary;
    }

    private static async Task<Seed> SeedAsync(
        QepApiFactory factory, PostgreSqlContainer database, HttpClient client, Guid tenantId)
    {
        var customer = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductAsync(client, tenantId);
        Task<QuotationResponse> SendAsync() => CreateSentQuotationAsync(
            client, factory, tenantId, customer.Id, productId, validUntil: TodayInBogota().AddDays(3));

        var standard = await SendAsync();
        var november = await SendAsync();
        var plan = await SendAsync();
        var previousPlan = await SendAsync();

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        // De noviembre: tipo proyecto, con su alcance y precio global (project_scope y su espejo), y sin plan (project_stage nulo).
        var novemberScope =
            $$"""{"serviceVariantId":"{{productId}}","pricingMode":"Global","globalPrice":100000,"phases":[],"items":[]}""";
        await UpdateAsync(
            connection,
            "kind = 'Project', project_scope = @scope::jsonb, project_pricing_mode = 'Global'",
            november.Id,
            new NpgsqlParameter("scope", novemberScope));
        // Con plan y con precio: etapa Ready.
        const string withPlan = "kind = 'Project', project_stage = 'Ready', project_name = 'Portal de prueba'";
        await UpdateAsync(connection, withPlan, plan.Id);
        await UpdateAsync(connection, withPlan, previousPlan.Id);
        // Mediodía en Bogotá (UTC-5) de hace diez días: cae en la ventana anterior.
        var tenDaysAgo = new DateTimeOffset(TodayInBogota().AddDays(-10).ToDateTime(new TimeOnly(17, 0)), TimeSpan.Zero);
        await UpdateAsync(
            connection, "created_at = @createdAt", previousPlan.Id, new NpgsqlParameter("createdAt", tenDaysAgo));

        return new Seed(standard, november, plan, previousPlan);
    }

    private static async Task UpdateAsync(
        NpgsqlConnection connection, string assignments, Guid quotationId, params NpgsqlParameter[] parameters)
    {
        await using var command = new NpgsqlCommand(
            $"UPDATE quotations.quotations SET {assignments} WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", quotationId);
        command.Parameters.AddRange(parameters);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
    }

    private sealed record Seed(
        QuotationResponse Standard, QuotationResponse November, QuotationResponse Plan, QuotationResponse PreviousPlan);
}
