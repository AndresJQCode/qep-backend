using Microsoft.EntityFrameworkCore;
using Modules.Ai.Domain;
using Modules.Companies.Infrastructure.Persistence;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-11: el SQL de <see cref="CompanyUsageChecker"/> contra PostgreSQL.
///
/// **Las tablas se crean acá, mínimas, y no por las migraciones.** La réplica lleva sólo las columnas que la consulta lee (el
/// <c>tenant_id</c> y la columna que nombra la compañía) con los mismos nombres de esquema, tabla y columna. Esta prueba no se
/// entera si una migración nombra distinto una columna: eso lo cubre la gemela contra el esquema migrado,
/// <c>CompanyDeletionApiTests.TheRealUsageCheckerRunsAgainstTheMigratedSchema</c>.
/// </summary>
public sealed class CompanyUsageCheckerTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid OtherTenantId = Guid.CreateVersion7();

    // Las tablas relacionales que nombran una compañía sin llave foránea: tabla y columna.
    private static readonly (string Table, string Column)[] ReferencingColumns =
    [
        ("quotations.quotations", "billing_company_id"),
        ("quotations.orders", "billing_company_id"),
        ("store.store_currencies", "billing_company_id"),
        ("wholesale.distributors", "billing_company_id"),
        ("shopify.stores", "billing_company_id"),
        ("siigo.settings", "company_id"),
        ("payroll.concepts", "company_id"),
        ("payroll.recurring_concepts", "company_id"),
        ("projects.project_billing_settings", "billing_company_id"),
        ("projects.project_charges", "billing_company_id"),
    ];

    [Fact]
    public async Task EachTableWithoutForeignKeyMakesTheCompanyUsed()
    {
        await using var database = await StartDatabaseAsync();
        await CreateReplicasAsync(database);
        var companies = new List<Guid>();
        foreach (var (table, column) in ReferencingColumns)
        {
            var company = Guid.CreateVersion7();
            companies.Add(company);
            await InsertAsync(database, table, column, TenantId, company);
        }

        await using var context = CompaniesFor(database);
        var checker = new CompanyUsageChecker(context);

        foreach (var company in companies)
        {
            Assert.True(await checker.IsUsedAsync(TenantId, company, TestContext.Current.CancellationToken));
        }
    }

    // Tarjeta 604: una cotización eliminada ya no hace usada a su compañía; una viva con la misma sí.
    [Fact]
    public async Task ADeletedQuotationDoesNotMakeTheCompanyUsed()
    {
        await using var database = await StartDatabaseAsync();
        await CreateReplicasAsync(database);
        var onlyDeleted = Guid.CreateVersion7();
        var alsoLive = Guid.CreateVersion7();
        await InsertAsync(database, "quotations.quotations", "billing_company_id", TenantId, onlyDeleted);
        await InsertAsync(database, "quotations.quotations", "billing_company_id", TenantId, alsoLive);
        await InsertAsync(database, "quotations.quotations", "billing_company_id", TenantId, alsoLive);
        await ExecuteAsync(database, $"""
            UPDATE quotations.quotations SET deleted_at = now() WHERE billing_company_id = '{onlyDeleted}';
            UPDATE quotations.quotations SET deleted_at = now()
            WHERE ctid = (SELECT ctid FROM quotations.quotations WHERE billing_company_id = '{alsoLive}' LIMIT 1);
            """);

        await using var context = CompaniesFor(database);
        var checker = new CompanyUsageChecker(context);

        Assert.False(await checker.IsUsedAsync(TenantId, onlyDeleted, TestContext.Current.CancellationToken));
        Assert.True(await checker.IsUsedAsync(TenantId, alsoLive, TestContext.Current.CancellationToken));
    }

    // Tarjeta 606: un pedido eliminado ya no hace usada a su compañía; uno vivo con la misma sí.
    [Fact]
    public async Task ADeletedOrderDoesNotMakeTheCompanyUsed()
    {
        await using var database = await StartDatabaseAsync();
        await CreateReplicasAsync(database);
        var onlyDeleted = Guid.CreateVersion7();
        var alsoLive = Guid.CreateVersion7();
        await InsertAsync(database, "quotations.orders", "billing_company_id", TenantId, onlyDeleted);
        await InsertAsync(database, "quotations.orders", "billing_company_id", TenantId, alsoLive);
        await InsertAsync(database, "quotations.orders", "billing_company_id", TenantId, alsoLive);
        await ExecuteAsync(database, $"""
            UPDATE quotations.orders SET deleted_at = now() WHERE billing_company_id = '{onlyDeleted}';
            UPDATE quotations.orders SET deleted_at = now()
            WHERE ctid = (SELECT ctid FROM quotations.orders WHERE billing_company_id = '{alsoLive}' LIMIT 1);
            """);

        await using var context = CompaniesFor(database);
        var checker = new CompanyUsageChecker(context);

        Assert.False(await checker.IsUsedAsync(TenantId, onlyDeleted, TestContext.Current.CancellationToken));
        Assert.True(await checker.IsUsedAsync(TenantId, alsoLive, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ARowOfAnotherTenantDoesNotMakeItUsed()
    {
        await using var database = await StartDatabaseAsync();
        await CreateReplicasAsync(database);
        var company = Guid.CreateVersion7();
        foreach (var (table, column) in ReferencingColumns)
        {
            await InsertAsync(database, table, column, OtherTenantId, company);
        }

        await InsertAgentAsync(database, OtherTenantId, BillingConfig(company));
        await InsertVersionAsync(database, OtherTenantId, BillingConfig(company));

        await using var context = CompaniesFor(database);

        Assert.False(await new CompanyUsageChecker(context).IsUsedAsync(TenantId, company, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AnUnusedCompanyIsNotUsed()
    {
        await using var database = await StartDatabaseAsync();
        await CreateReplicasAsync(database);
        foreach (var (table, column) in ReferencingColumns)
        {
            await InsertAsync(database, table, column, TenantId, Guid.CreateVersion7());
        }

        // A draft with no quotation draft (the default config) and a version with another company's account.
        await InsertAgentAsync(database, TenantId, AgentConfig.Default(Model).ToJson());
        await InsertAgentAsync(database, TenantId, BillingConfig(Guid.CreateVersion7()));

        await using var context = CompaniesFor(database);

        Assert.False(await new CompanyUsageChecker(context).IsUsedAsync(
            TenantId, Guid.CreateVersion7(), TestContext.Current.CancellationToken));
    }

    // El jsonb sale de AgentConfig.ToJson() y no de un literal: si el agente renombra una propiedad, esta prueba se rompe y la
    // consulta no se queda buscando una ruta que ya no existe.
    [Fact]
    public async Task AnAgentDraftOrVersionWithTheCompanyAsBillingAccountMakesItUsed()
    {
        await using var database = await StartDatabaseAsync();
        await CreateReplicasAsync(database);
        var inDraft = Guid.CreateVersion7();
        var inVersion = Guid.CreateVersion7();
        await InsertAgentAsync(database, TenantId, BillingConfig(inDraft));
        await InsertVersionAsync(database, TenantId, BillingConfig(inVersion));

        await using var context = CompaniesFor(database);
        var checker = new CompanyUsageChecker(context);

        Assert.True(await checker.IsUsedAsync(TenantId, inDraft, TestContext.Current.CancellationToken));
        Assert.True(await checker.IsUsedAsync(TenantId, inVersion, TestContext.Current.CancellationToken));
    }

    // Facturación electrónica (spec 2026-12-15): la fila de invoicing.company_providers sólo nombra la empresa cuando tiene conexión;
    // una fila «Sin proveedor» (connection_id nulo) se queda como historial de versión y no impide borrar.
    [Fact]
    public async Task ARowWithAConnectionMakesTheCompanyUsedButOneWithoutProviderDoesNot()
    {
        await using var database = await StartDatabaseAsync();
        await CreateReplicasAsync(database);
        var withConnection = Guid.CreateVersion7();
        var withoutProvider = Guid.CreateVersion7();
        await ExecuteAsync(
            database,
            $"""
            INSERT INTO invoicing.company_providers (tenant_id, company_id, connection_id) VALUES
                ('{TenantId}', '{withConnection}', '{Guid.CreateVersion7()}'),
                ('{TenantId}', '{withoutProvider}', NULL);
            """);

        await using var context = CompaniesFor(database);
        var checker = new CompanyUsageChecker(context);

        Assert.True(await checker.IsUsedAsync(TenantId, withConnection, TestContext.Current.CancellationToken));
        Assert.False(await checker.IsUsedAsync(TenantId, withoutProvider, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AnAssignmentOfAnotherTenantDoesNotMakeTheCompanyUsed()
    {
        await using var database = await StartDatabaseAsync();
        await CreateReplicasAsync(database);
        var company = Guid.CreateVersion7();
        await ExecuteAsync(
            database,
            $"INSERT INTO invoicing.company_providers (tenant_id, company_id, connection_id) VALUES ('{OtherTenantId}', '{company}', '{Guid.CreateVersion7()}');");

        await using var context = CompaniesFor(database);

        Assert.False(await new CompanyUsageChecker(context).IsUsedAsync(TenantId, company, TestContext.Current.CancellationToken));
    }

    private static readonly AgentModelRef Model = new("anthropic", "claude-test");

    private static string BillingConfig(Guid companyId) =>
        (AgentConfig.Default(Model) with
        {
            QuotationDraft = new AgentQuotationDraft(
                Guid.CreateVersion7(), new AgentBillingAccount(companyId, "Bancolombia", "123456789", "COP")),
        }).ToJson();

    private static CompaniesDbContext CompaniesFor(PostgreSqlContainer database) =>
        new(new DbContextOptionsBuilder<CompaniesDbContext>()
            .UseNpgsql(database.GetConnectionString())
            .Options);

    private static async Task CreateReplicasAsync(PostgreSqlContainer database)
    {
        // Los nombres de tabla y de columna son constantes de esta clase, nunca entrada: por eso van interpolados.
        var tables = string.Concat(ReferencingColumns.Select(item =>
            $"CREATE SCHEMA IF NOT EXISTS {item.Table.Split('.')[0]}; CREATE TABLE {item.Table} (tenant_id uuid NOT NULL, {item.Column} uuid);\n"));
        await ExecuteAsync(database, $"""
            {tables}
            ALTER TABLE quotations.quotations ADD COLUMN deleted_at timestamptz;
            ALTER TABLE quotations.orders ADD COLUMN deleted_at timestamptz;
            CREATE SCHEMA invoicing;
            CREATE TABLE invoicing.company_providers (tenant_id uuid NOT NULL, company_id uuid NOT NULL, connection_id uuid);
            CREATE SCHEMA ai;
            CREATE TABLE ai.agents (tenant_id uuid NOT NULL, draft_config jsonb NOT NULL);
            CREATE TABLE ai.agent_versions (tenant_id uuid NOT NULL, config jsonb NOT NULL);
            """);
    }

    private static Task InsertAsync(PostgreSqlContainer database, string table, string column, Guid tenantId, Guid companyId) =>
        ExecuteAsync(database, $"INSERT INTO {table} (tenant_id, {column}) VALUES ('{tenantId}', '{companyId}');");

    private static Task InsertAgentAsync(PostgreSqlContainer database, Guid tenantId, string config) =>
        ExecuteAsync(database, $"INSERT INTO ai.agents (tenant_id, draft_config) VALUES ('{tenantId}', '{config}'::jsonb);");

    private static Task InsertVersionAsync(PostgreSqlContainer database, Guid tenantId, string config) =>
        ExecuteAsync(database, $"INSERT INTO ai.agent_versions (tenant_id, config) VALUES ('{tenantId}', '{config}'::jsonb);");

    private static async Task ExecuteAsync(PostgreSqlContainer database, string sql)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<PostgreSqlContainer> StartDatabaseAsync()
    {
        var database = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("qep")
            .WithUsername("qep")
            .WithPassword("qep-integration")
            .Build();
        await database.StartAsync(TestContext.Current.CancellationToken);
        return database;
    }
}
