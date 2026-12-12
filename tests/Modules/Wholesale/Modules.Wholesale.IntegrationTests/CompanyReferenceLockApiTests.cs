using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wholesale.Application;
using Npgsql;

namespace Modules.Wholesale.IntegrationTests;

/// <summary>
/// Borrar compañías (spec 2026-12-12): invitar o editar un distribuidor con otra compañía facturadora toma el candado compartido de
/// esa compañía y comprueba que exista dentro de su transacción. Aquí el borrado se simula con el candado exclusivo tomado a mano.
/// Invitar y editar escriben además el correo de la compañía (<c>companies.companies</c>) antes de guardar: si el compartido se
/// tomara recién al guardar, ese <c>UPDATE</c> ya tendría el candado de fila que el <c>DELETE</c> necesita mientras el borrado tiene
/// el exclusivo, y la base abortaría uno con <c>40P01</c>. Por eso se toma justo después de abrir la transacción.
/// </summary>
public sealed class CompanyReferenceLockApiTests(SharedWholesaleHost host) : IClassFixture<SharedWholesaleHost>
{
    private static readonly TimeSpan NoAnswerWindow = TimeSpan.FromMilliseconds(500);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private WholesaleApiHarness.QepApiFactory Factory => host.Factory;

    private string ConnectionString => Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;

    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> HoldExclusiveAsync(
        string connectionString, Guid tenantId, Guid companyId, bool deleteTheCompany)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        var key = CompanyReferenceLock.Protocol.KeyFor(tenantId, companyId);
        await using (var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", connection, transaction))
        {
            command.Parameters.AddWithValue("key", key);
            await command.ExecuteNonQueryAsync(Ct);
        }

        if (deleteTheCompany)
        {
            await using var delete = new NpgsqlCommand("DELETE FROM companies.companies WHERE id = @id", connection, transaction);
            delete.Parameters.AddWithValue("id", companyId);
            await delete.ExecuteNonQueryAsync(Ct);
        }

        return (connection, transaction);
    }

    private async Task<long> CountDistributorsAsync(Guid tenantId) =>
        (await WholesaleApiHarness.RowsAsync<long>(
            Factory, $"""SELECT count(*) AS "Value" FROM wholesale.distributors WHERE tenant_id = {tenantId}""")).Single();

    private async Task<(WholesaleTestTenant Tenant, HttpClient Manager, Guid PriceList)> WholesalerAsync()
    {
        var tenant = await WholesaleApiHarness.NewTenantAsync(Factory);
        var manager = WholesaleApiHarness.CreateManager(Factory, tenant);
        var list = await WholesaleApiHarness.CreatePriceListAsync(manager, tenant.TenantId, "Oro", 10m);
        // Calentamiento: la primera petición arma el modelo de EF; sin esto la escritura podría "esperar" por arranque en frío y
        // la prueba pasaría aunque el candado no existiera.
        (await manager.GetAsync(WholesaleApiHarness.DistributorsUrl(tenant.TenantId), Ct)).EnsureSuccessStatusCode();
        return (tenant, manager, list.Id);
    }

    private static Task<Guid> CompanyAsync(HttpClient manager, WholesaleTestTenant tenant, string? email, string taxId = "900111222") =>
        WholesaleApiHarness.CreateCompanyAsync(manager, tenant.TenantId, "Mayorista Central SAS", taxId, email);

    private static async Task<HttpResponseMessage> InviteAsync(
        HttpClient client, WholesaleTestTenant tenant, Guid priceList, Guid company, string? billingCompanyEmail = null) =>
        await client.PostAsJsonAsync(
            WholesaleApiHarness.DistributorsUrl(tenant.TenantId),
            new
            {
                email = "ana@distri.co",
                businessName = "Distribuciones Norte SAS",
                country = "CO",
                identificationType = "NIT",
                identificationNumber = "900123456",
                contactName = "Ana Pérez",
                priceListId = priceList,
                advisorId = tenant.MemberId,
                billingCompanyId = company,
                billingCompanyEmail,
                cityId = await WholesaleApiHarness.MedellinAsync(client),
            },
            Ct);

    private static async Task<HttpResponseMessage> UpdateAsync(
        HttpClient manager, WholesaleTestTenant tenant, DistributorDetailDto distributor, Guid priceList, Guid company)
    {
        using var request = WholesaleApiHarness.WithIfMatch(
            new HttpRequestMessage(HttpMethod.Put, $"{WholesaleApiHarness.DistributorsUrl(tenant.TenantId)}/{distributor.Id}")
            {
                Content = JsonContent.Create(new
                {
                    priceListId = priceList,
                    advisorId = tenant.MemberId,
                    billingCompanyId = company,
                }),
            },
            distributor.Version);
        return await manager.SendAsync(request, Ct);
    }

    private static async Task<string?> CompanyEmailAsync(HttpClient manager, WholesaleTestTenant tenant, Guid company)
    {
        var body = await manager.GetFromJsonAsync<JsonElement>($"/api/v1/tenants/{tenant.TenantId}/companies/{company}", Ct);
        return body.GetProperty("email").GetString();
    }

    [Fact]
    public async Task InvitingADistributorWaitsForTheDeletionAndThenFails()
    {
        var (tenant, manager, list) = await WholesalerAsync();
        var company = await CompanyAsync(manager, tenant, email: "ventas@mayorista.co");
        var (connection, transaction) = await HoldExclusiveAsync(ConnectionString, tenant.TenantId, company, deleteTheCompany: true);
        await using var _c = connection;
        await using var _t = transaction;

        var post = InviteAsync(manager, tenant, list, company);

        Assert.NotSame(post, await Task.WhenAny(post, Task.Delay(NoAnswerWindow, Ct)));
        await transaction.CommitAsync(Ct);

        var response = await post;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wholesale.distributor.company_invalid", await WholesaleApiHarness.CodeOfAsync(response));
        Assert.Equal(0L, await CountDistributorsAsync(tenant.TenantId));
    }

    [Fact]
    public async Task ChangingTheCompanyOfADistributorWaitsForTheDeletionAndThenFails()
    {
        var (tenant, manager, list) = await WholesalerAsync();
        var first = await CompanyAsync(manager, tenant, email: "ventas@mayorista.co");
        var second = await CompanyAsync(manager, tenant, email: "pagos@mayorista.co", taxId: "900333444");
        var invited = await InviteAsync(manager, tenant, list, first);
        Assert.Equal(HttpStatusCode.Created, invited.StatusCode);
        var distributor = (await invited.Content.ReadFromJsonAsync<DistributorDetailDto>(Ct))!;
        var (connection, transaction) = await HoldExclusiveAsync(ConnectionString, tenant.TenantId, second, deleteTheCompany: true);
        await using var _c = connection;
        await using var _t = transaction;

        var put = UpdateAsync(manager, tenant, distributor, list, second);

        Assert.NotSame(put, await Task.WhenAny(put, Task.Delay(NoAnswerWindow, Ct)));
        await transaction.CommitAsync(Ct);

        var response = await put;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("wholesale.distributor.company_invalid", await WholesaleApiHarness.CodeOfAsync(response));
        Assert.Equal(
            first,
            (await WholesaleApiHarness.RowsAsync<Guid>(
                Factory, $"""SELECT billing_company_id AS "Value" FROM wholesale.distributors WHERE id = {distributor.Id}""")).Single());
    }

    // The invitation writes the company e-mail before saving. If it did so while the delete holds the exclusive lock, the invitation
    // would own the row lock the DELETE needs and the database would abort one of them with 40P01. The shared lock goes first: the
    // invitation waits without touching the row, which the test proves by taking the row lock itself with NOWAIT.
    [Fact]
    public async Task InvitingWithTheMissingCompanyEmailWhileTheDeleteWaitsIsNotADeadlock()
    {
        var (tenant, manager, list) = await WholesalerAsync();
        var company = await CompanyAsync(manager, tenant, email: null);
        var (connection, transaction) = await HoldExclusiveAsync(ConnectionString, tenant.TenantId, company, deleteTheCompany: false);
        await using var _c = connection;
        await using var _t = transaction;

        var post = InviteAsync(manager, tenant, list, company, billingCompanyEmail: "pagos@mayorista.co");

        Assert.NotSame(post, await Task.WhenAny(post, Task.Delay(NoAnswerWindow, Ct)));
        await using (var probe = new NpgsqlConnection(ConnectionString))
        {
            await probe.OpenAsync(Ct);
            await using var probeTransaction = await probe.BeginTransactionAsync(Ct);
            await using var rowLock = new NpgsqlCommand(
                "SELECT 1 FROM companies.companies WHERE id = @id FOR UPDATE NOWAIT", probe, probeTransaction);
            rowLock.Parameters.AddWithValue("id", company);
            Assert.Equal(1, await rowLock.ExecuteScalarAsync(Ct));
        }

        await transaction.CommitAsync(Ct);

        var response = await post;
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("pagos@mayorista.co", await CompanyEmailAsync(manager, tenant, company));
    }

    [Fact]
    public async Task WithoutADeletionNothingChanges()
    {
        var (tenant, manager, list) = await WholesalerAsync();
        var company = await CompanyAsync(manager, tenant, email: "ventas@mayorista.co");

        var response = await InviteAsync(manager, tenant, list, company);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1L, await CountDistributorsAsync(tenant.TenantId));
    }
}
