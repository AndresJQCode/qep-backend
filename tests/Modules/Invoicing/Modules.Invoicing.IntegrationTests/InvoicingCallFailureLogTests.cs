using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Invoicing.Application;
using Modules.Invoicing.Infrastructure.Persistence;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// Spec 2026-12-16: el registro de las llamadas fallidas a un Proveedor de facturación. Contra una base real y migrada, sin levantar el
/// host: el registro sólo necesita las opciones del <c>DbContext</c>, el contexto de ejecución y el reloj.
/// </summary>
public sealed class InvoicingCallFailureLogTests
{
    private static readonly Guid TenantId = Guid.Parse("0193a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a01");
    private static readonly Guid OtherTenantId = Guid.Parse("0193a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a02");
    private const string CurlSentinel = "curl.exe -X POST SENTINEL-CURL";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FixedExecutionContext(Guid? tenantId) : IExecutionContext
    {
        public Guid SubjectId { get; } = Guid.Parse("0193a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a99");

        // Como el contexto de un llamador sin request: no hay claims y lanza.
        public TenantId TenantId => tenantId is { } id ? new TenantId(id) : throw new InvalidOperationException("No tenant.");

        public bool HasPermission(string permission) => true;
    }

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; } = now;
    }

    private sealed class CapturingLogger : ILogger<InvoicingCallFailureLog>
    {
        public List<(LogLevel Level, string Text)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception) + exception));
    }

    private static InvoicingCallFailureReport Report() =>
        new(
            "fake",
            Guid.Parse("0193a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a10"),
            "Send",
            "POST",
            "/fake/invoices",
            400,
            "http_400",
            "abc123",
            "p-1",
            CurlSentinel,
            "{}");

    private static InvoicingCallFailureLog NewLog(
        string connectionString, Guid? tenantId, ILogger<InvoicingCallFailureLog>? logger = null) =>
        new(
            new DbContextOptionsBuilder<InvoicingDbContext>().UseNpgsql(connectionString).Options,
            new FixedExecutionContext(tenantId),
            new FixedClock(DateTimeOffset.UtcNow),
            logger ?? new CapturingLogger());

    private static Task SeedAsync(string connectionString, Guid tenantId, int count, int daysOld, string providerKey = "siigo") =>
        InvoicingApiHarness.ExecuteAsync(
            connectionString,
            """
            INSERT INTO invoicing.call_failures (id, tenant_id, provider_key, connection_id, operation, method, path, reason, request_curl, occurred_at)
            SELECT gen_random_uuid(), @tenant, @provider, @tenant, 'ListRead', 'GET', 'v1/x', 'http_500', 'curl',
                   now() - make_interval(days => @days) - make_interval(secs => g)
            FROM generate_series(1, @count) g
            """,
            ("tenant", tenantId),
            ("provider", providerKey),
            ("days", daysOld),
            ("count", count));

    private static Task<long> CountAsync(string connectionString, string where = "true") =>
        InvoicingApiHarness.ScalarAsync<long>(connectionString, $"SELECT count(*) FROM invoicing.call_failures WHERE {where}");

    private const string Expired = "occurred_at < now() - interval '7 days'";

    [Fact]
    public async Task RecordWritesTheRowWithItsProviderAndTheTenantOfTheContext()
    {
        await using var database = await InvoicingApiHarness.StartDatabaseAsync();
        var connectionString = database.GetConnectionString();

        await NewLog(connectionString, TenantId).RecordAsync(Report(), Ct);

        Assert.Equal(
            "fake|Send|p-1|0193a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a99",
            await InvoicingApiHarness.ScalarAsync<string>(
                connectionString,
                "SELECT concat_ws('|', provider_key, operation, provider_invoice_id, subject_id) FROM invoicing.call_failures WHERE tenant_id = @tenant",
                ("tenant", TenantId)));
    }

    [Fact]
    public async Task RecordDeletesWhatIsOlderThanSevenDaysOfEveryProvider()
    {
        await using var database = await InvoicingApiHarness.StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await SeedAsync(connectionString, TenantId, count: 3, daysOld: 8);
        await SeedAsync(connectionString, OtherTenantId, count: 2, daysOld: 9, providerKey: "fake");
        await SeedAsync(connectionString, TenantId, count: 4, daysOld: 6);

        await NewLog(connectionString, TenantId).RecordAsync(Report(), Ct);

        Assert.Equal(5, await CountAsync(connectionString));
        Assert.Equal(0, await CountAsync(connectionString, Expired));
    }

    [Fact]
    public async Task RecordDeletesAtMostTwoHundredExpiredRowsPerWrite()
    {
        await using var database = await InvoicingApiHarness.StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await SeedAsync(connectionString, TenantId, count: 250, daysOld: 8);

        await NewLog(connectionString, TenantId).RecordAsync(Report(), Ct);

        Assert.Equal(50, await CountAsync(connectionString, Expired));
        Assert.Equal(51, await CountAsync(connectionString));
    }

    [Fact]
    public async Task RecordSwallowsItsOwnFailureAndLogsAnError()
    {
        var logger = new CapturingLogger();
        var log = NewLog("Host=127.0.0.1;Port=1;Database=nope;Username=x;Password=x;Timeout=2;Command Timeout=2", TenantId, logger);

        await log.RecordAsync(Report(), Ct);

        var error = Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Error);
        Assert.Contains("fake", error.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("SENTINEL", error.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutATenantNothingIsWritten()
    {
        await using var database = await InvoicingApiHarness.StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var logger = new CapturingLogger();

        await NewLog(connectionString, tenantId: null, logger).RecordAsync(Report(), Ct);

        Assert.Equal(0, await CountAsync(connectionString));
        Assert.Empty(logger.Entries);
    }
}
