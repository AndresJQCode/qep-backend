using System.Globalization;
using System.Net;
using BuildingBlocks.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Companies.Application;
using Modules.Companies.Infrastructure.Persistence;
using Npgsql;
using Testcontainers.PostgreSql;
using static Modules.Companies.IntegrationTests.CompaniesApiHarness;

namespace Modules.Companies.IntegrationTests;

/// <summary>
/// Borrado de empresa.
///
/// La operación que este archivo verifica no es «borrar»: es «borrar **si nadie la referencia**».
/// Dos redes, las dos con el mismo 422 `companies.company.in_use`: la consulta previa de
/// <c>ICompanyUsage</c> (spec 2026-12-11), que ve las filas de otros módulos que nombran la
/// compañía sin llave foránea (aquí, <c>siigo.settings</c>), y la traducción de
/// <c>CompaniesUnitOfWork</c>, que ve las llaves foráneas y es la red para la carrera. La segunda se
/// provoca por SQL: la prueba crea una tabla con una clave foránea contra `companies.companies(id)`
/// y verifica que la violación salga como 422 con código de dominio y no como 500.
/// </summary>
public sealed class CompanyDeletionApiTests
{
    [Fact]
    public async Task DeletingACompanyRemovesItFromTheDatabase()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var created = await CreateCompanyAsync(client, "Andes Logistica S.A.S.", "CTA-000123");

        var response = await DeleteAsync(client, created.Id);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        // Verificado en base y no por el listado: un filtro mal escrito la escondería del GET
        // dejando la fila donde estaba.
        Assert.Equal(0, await CountCompanyAsync(database, created.Id));
    }

    /// <summary>
    /// Las cuentas bancarias son una colección owned: se van con la empresa. Si quedaran, la tabla
    /// hija acumularía filas huérfanas que ninguna consulta alcanza — invisibles hasta que alguien
    /// mire el esquema.
    /// </summary>
    [Fact]
    public async Task DeletingACompanyTakesItsBankAccountsWithIt()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var created = await CreateCompanyAsync(client, "Andes Logistica S.A.S.", "CTA-000123");

        (await DeleteAsync(client, created.Id)).EnsureSuccessStatusCode();

        Assert.Equal(0, await CountBankAccountsAsync(database, created.Id));
    }

    /// <summary>
    /// El caso que justifica la traducción en <c>CompaniesUnitOfWork</c>.
    ///
    /// Sin ella la violación de la clave foránea sale como **500 `server.unexpected`** y, por el
    /// hallazgo `C` de `CAT-04`, con el nombre de la constraint adentro del mensaje. Lo que se
    /// afirma acá es el código: es lo que el frontend lee para decidir si muestra «la empresa está
    /// en uso» o un error genérico.
    /// </summary>
    [Fact]
    public async Task ACompanyThatAnotherRecordReferencesIsRejectedAndSurvives()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var created = await CreateCompanyAsync(client, "Andes Logistica S.A.S.", "CTA-000123");
        await ReferenceCompanyFromAnotherTableAsync(database, created.Id);

        var response = await DeleteAsync(client, created.Id);

        var body = await response.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("companies.company.in_use", body, StringComparison.Ordinal);
        Assert.Equal(1, await CountCompanyAsync(database, created.Id));
    }

    /// <summary>
    /// Lo que no frena ninguna llave foránea: <c>siigo.settings.company_id</c> (como las demás columnas que nombran una compañía sin
    /// FK) sólo lo ve la consulta previa de <c>ICompanyUsage</c>. Sin ella el borrado sale 204 y deja la configuración apuntando a nada.
    /// </summary>
    [Fact]
    public async Task ACompanyNamedOnlyByARowWithoutForeignKeyIsRejectedAndSurvives()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var created = await CreateCompanyAsync(client, "Andes Logistica S.A.S.", "CTA-000123");
        await NameCompanyInSiigoSettingsAsync(database, Guid.Parse(TenantId), created.Id);

        var response = await DeleteAsync(client, created.Id);

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("companies.company.in_use", body, StringComparison.Ordinal);
        Assert.Equal(1, await CountCompanyAsync(database, created.Id));
    }

    /// <summary>
    /// La carrera que la consulta previa sola no cierra (spec 2026-12-12): un escritor de una tabla sin llave foránea tiene el
    /// candado compartido de la compañía y su fila todavía sin confirmar. El borrado la consulta (no la ve), toma el candado
    /// exclusivo y espera al escritor; al confirmar, vuelve a consultar ya con el candado, ve la fila y responde 422.
    /// </summary>
    [Fact]
    public async Task ADeleteThatWaitsForAWriterInFlightSeesItsRowAndIs422()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var created = await CreateCompanyAsync(client, "Andes Logistica S.A.S.", "CTA-000123");
        var tenantId = Guid.Parse(TenantId);
        await using var scope = factory.Services.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<CompaniesDbContext>().Database;
        // El escritor en vuelo: candado compartido y la referencia ya escrita, sin confirmar.
        await using var writing = await writer.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await writer.ExecuteSqlAsync(
            CompanyReferenceLock.Protocol.Shared(tenantId, created.Id), TestContext.Current.CancellationToken);
        await writer.ExecuteSqlAsync(
            $"INSERT INTO siigo.settings (connection_id, tenant_id, company_id) VALUES ({Guid.CreateVersion7()}, {tenantId}, {created.Id})",
            TestContext.Current.CancellationToken);

        var delete = DeleteAsync(client, created.Id);
        await WaitUntilBlockedAsync(database, tenantId, created.Id, delete);
        await writing.CommitAsync(TestContext.Current.CancellationToken);
        var response = await delete;

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("companies.company.in_use", body, StringComparison.Ordinal);
        Assert.Equal(1, await CountCompanyAsync(database, created.Id));
        Assert.Equal(0, await CountAuditEventsAsync(database, "companies.company.deleted"));
    }

    // Una fila de otro tenant con el mismo id no es de esta compañía: el borrado procede.
    [Fact]
    public async Task ARowOfAnotherTenantNamingTheSameCompanyDoesNotBlockTheDelete()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var created = await CreateCompanyAsync(client, "Andes Logistica S.A.S.", "CTA-000123");
        await NameCompanyInSiigoSettingsAsync(database, Guid.Parse(OtherTenantId), created.Id);

        var response = await DeleteAsync(client, created.Id);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0, await CountCompanyAsync(database, created.Id));
    }

    // La consulta previa rechaza antes de `Remove` y de publicar la auditoría: no queda un «borrado» que no ocurrió.
    [Fact]
    public async Task APreCheckRejectionWritesNoAuditEvent()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var created = await CreateCompanyAsync(client, "Andes Logistica S.A.S.", "CTA-000123");
        await NameCompanyInSiigoSettingsAsync(database, Guid.Parse(TenantId), created.Id);

        var response = await DeleteAsync(client, created.Id);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(0, await CountAuditEventsAsync(database, "companies.company.deleted"));
    }

    // La gemela de `CompanyUsageCheckerTests`, que corre contra réplicas a mano: aquí el SQL real contra el esquema de las
    // migraciones. Renombrar una columna de otro módulo compila y rompe con 42703; esta prueba lo ve.
    [Fact]
    public async Task TheRealUsageCheckerRunsAgainstTheMigratedSchema()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        await using var scope = factory.Services.CreateAsyncScope();

        var used = await scope.ServiceProvider.GetRequiredService<ICompanyUsage>().IsUsedAsync(
            Guid.Parse(TenantId), Guid.CreateVersion7(), TestContext.Current.CancellationToken);

        Assert.False(used);
    }

    /// <summary>
    /// Un `DELETE` que devuelva 404 **y borre igual** sería la peor forma de una fuga entre
    /// tenants: la respuesta no deja rastro de lo que hizo. Por eso la aserción que importa no es
    /// el status sino el conteo en base.
    /// </summary>
    [Fact]
    public async Task ACompanyFromAnotherTenantIsNotFoundAndIsNotDeleted()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var owner = CreateManager(factory);
        using var other = CreateClient(
            factory,
            OtherSubjectId,
            OtherTenantId,
            CompaniesPermissions.CompanyRead,
            CompaniesPermissions.CompanyManage);
        var foreign = await CreateCompanyAsync(
            other, "Empresa Ajena S.A.S.", "CTA-000999", tenantId: OtherTenantId);

        var response = await DeleteAsync(owner, foreign.Id);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(1, await CountCompanyAsync(database, foreign.Id));
    }

    [Fact]
    public async Task DeletingAnUnknownCompanyIsNotFound()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);

        var response = await DeleteAsync(client, Guid.CreateVersion7());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // Borrar es administrar: no estrena permiso propio, pero tampoco lo alcanza el de lectura.
    [Fact]
    public async Task DeletingWithOnlyTheReadPermissionIsForbidden()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var manager = CreateManager(factory);
        using var reader = CreateClient(
            factory, SubjectId, TenantId, CompaniesPermissions.CompanyRead);
        var created = await CreateCompanyAsync(manager, "Andes Logistica S.A.S.", "CTA-000123");

        var response = await DeleteAsync(reader, created.Id);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(1, await CountCompanyAsync(database, created.Id));
    }

    // Desactivar y borrar son operaciones distintas: la segunda no depende de la primera ni la
    // excluye. Una empresa inactiva se borra igual — el PUT es el único verbo que exige actividad.
    [Fact]
    public async Task AnInactiveCompanyIsStillDeletable()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var created = await CreateCompanyAsync(client, "Andes Logistica S.A.S.", "CTA-000123");
        (await client.PostAsync(
            $"{CompaniesUrl()}/{created.Id}/deactivate",
            content: null,
            TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();

        var response = await DeleteAsync(client, created.Id);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0, await CountCompanyAsync(database, created.Id));
    }

    // La auditoría y el borrado, en la misma transacción: el evento viaja por el outbox del propio
    // módulo, así que un DELETE que falle no puede dejar registrado un borrado que no ocurrió.
    [Fact]
    public async Task DeletingWritesExactlyOneAuditEvent()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var created = await CreateCompanyAsync(client, "Andes Logistica S.A.S.", "CTA-000123");

        (await DeleteAsync(client, created.Id)).EnsureSuccessStatusCode();

        Assert.Equal(1, await CountAuditEventsAsync(database, "companies.company.deleted"));
    }

    [Fact]
    public async Task ARejectedDeleteWritesNoAuditEvent()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var client = CreateManager(factory);
        var created = await CreateCompanyAsync(client, "Andes Logistica S.A.S.", "CTA-000123");
        await ReferenceCompanyFromAnotherTableAsync(database, created.Id);

        var response = await DeleteAsync(client, created.Id);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(0, await CountAuditEventsAsync(database, "companies.company.deleted"));
    }

    private static Task<HttpResponseMessage> DeleteAsync(HttpClient client, Guid companyId) =>
        client.DeleteAsync(
            $"{CompaniesUrl()}/{companyId}",
            TestContext.Current.CancellationToken);

    /// <summary>
    /// Espera a que la petición quede detenida en el candado consultivo de la compañía, mirando <c>pg_locks</c> (como
    /// <c>DeleteSupplierApiTests</c>). Falla si la petición termina sin esperar.
    /// </summary>
    private static async Task WaitUntilBlockedAsync(
        PostgreSqlContainer database, Guid tenantId, Guid companyId, Task<HttpResponseMessage> request)
    {
        var key = CompanyReferenceLock.Protocol.KeyFor(tenantId, companyId);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (await CountBlockedAsync(database, key) == 0)
        {
            if (request.IsCompleted)
            {
                var finished = await request;
                Assert.Fail($"The request did not wait for the company lock: {(int)finished.StatusCode}.");
            }

            Assert.False(timeout.IsCancellationRequested, "Timed out waiting for the request to block on the company lock.");
            await Task.Delay(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken);
        }
    }

    private static async Task<int> CountBlockedAsync(PostgreSqlContainer database, string key)
    {
        await using var connection = await OpenAsync(database);
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_locks
            WHERE locktype = 'advisory' AND objsubid = 1 AND NOT granted
              AND ((classid::bigint << 32) | objid::bigint) = hashtextextended(@key, 0)
            """,
            connection);
        command.Parameters.AddWithValue("key", key);
        return Convert.ToInt32(
            await command.ExecuteScalarAsync(TestContext.Current.CancellationToken),
            CultureInfo.InvariantCulture);
    }

    private static async Task<NpgsqlConnection> OpenAsync(PostgreSqlContainer database)
    {
        var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        return connection;
    }

    private static async Task<int> CountCompanyAsync(PostgreSqlContainer database, Guid companyId)
    {
        await using var connection = await OpenAsync(database);
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM companies.companies WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", companyId);
        return Convert.ToInt32(
            await command.ExecuteScalarAsync(TestContext.Current.CancellationToken),
            CultureInfo.InvariantCulture);
    }

    private static async Task<int> CountBankAccountsAsync(
        PostgreSqlContainer database,
        Guid companyId)
    {
        await using var connection = await OpenAsync(database);
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM companies.company_bank_accounts WHERE company_id = @id",
            connection);
        command.Parameters.AddWithValue("id", companyId);
        return Convert.ToInt32(
            await command.ExecuteScalarAsync(TestContext.Current.CancellationToken),
            CultureInfo.InvariantCulture);
    }

    private static async Task<int> CountAuditEventsAsync(
        PostgreSqlContainer database,
        string action)
    {
        await using var connection = await OpenAsync(database);
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*)
            FROM platform.outbox_messages
            WHERE event_name = 'platform.audit.recorded.v1'
              AND payload->>'action' = @action
            """,
            connection);
        command.Parameters.AddWithValue("action", action);
        return Convert.ToInt32(
            await command.ExecuteScalarAsync(TestContext.Current.CancellationToken),
            CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Una fila real de <c>siigo.settings</c> (sólo lleva <c>connection_id</c> y <c>tenant_id</c> como obligatorios) que nombra la
    /// compañía sin llave foránea: la consulta previa de <c>ICompanyUsage</c> es lo único que la ve.
    /// </summary>
    private static async Task NameCompanyInSiigoSettingsAsync(
        PostgreSqlContainer database,
        Guid tenantId,
        Guid companyId)
    {
        await using var connection = await OpenAsync(database);
        await using var insert = new NpgsqlCommand(
            "INSERT INTO siigo.settings (connection_id, tenant_id, company_id) VALUES (@connection, @tenant, @company)",
            connection);
        insert.Parameters.AddWithValue("connection", Guid.CreateVersion7());
        insert.Parameters.AddWithValue("tenant", tenantId);
        insert.Parameters.AddWithValue("company", companyId);
        await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Crea una referencia con llave foránea, la que frena PostgreSQL (la red para la carrera).
    ///
    /// La tabla es de la prueba, no del esquema: lo que se ejercita no es «una cotización apunta a
    /// la empresa» sino la clave foránea, que es lo único que ve <c>CompaniesUnitOfWork</c>. Sin
    /// <c>ON DELETE CASCADE</c> a propósito — el default de PostgreSQL (<c>NO ACTION</c>) es el
    /// que frena el borrado, y es el que va a tener cualquier módulo que no diga lo contrario.
    /// </summary>
    private static async Task ReferenceCompanyFromAnotherTableAsync(
        PostgreSqlContainer database,
        Guid companyId)
    {
        await using var connection = await OpenAsync(database);
        await using var create = new NpgsqlCommand(
            """
            CREATE TABLE IF NOT EXISTS companies.company_references (
                id uuid PRIMARY KEY,
                company_id uuid NOT NULL REFERENCES companies.companies (id)
            )
            """,
            connection);
        await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

        await using var insert = new NpgsqlCommand(
            "INSERT INTO companies.company_references (id, company_id) VALUES (@id, @companyId)",
            connection);
        insert.Parameters.AddWithValue("id", Guid.CreateVersion7());
        insert.Parameters.AddWithValue("companyId", companyId);
        await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
