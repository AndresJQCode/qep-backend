using Bootstrapper;
using Modules.Integrations.Application;
using Modules.Integrations.Domain;
using Modules.Siigo.Application;
using Modules.Siigo.Application.Settings;

namespace Bootstrapper.UnitTests;

/// <summary>Tarjeta 0pQhlDt5: el adaptador que une Integrations con la comparación de Siigo. Sólo Siigo, y con usuario y clave, llega a
/// Siigo; con los demás proveedores no se toca ninguna base. El borrado en la transacción lo cubren las pruebas de integración.</summary>
public sealed class SiigoCredentialChangeGuardTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ConnectionId = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Dictionary<string, string> Fields(string username = "api@empresa.test") =>
        new(StringComparer.Ordinal) { [SiigoFieldKeys.Username] = username };

    private static Dictionary<string, string> Secrets(string accessKey = "clave-SENTINEL") =>
        new(StringComparer.Ordinal) { [SiigoFieldKeys.AccessKey] = accessKey };

    private static SiigoCredentialChangeGuard Guard(RecordingChange change, FakeInvoices invoices) =>
        new(change, null!, null!, invoices, invoices);

    [Fact]
    public async Task SiigoCredentialsReachTheComparisonWithTheConnectionId()
    {
        var change = new RecordingChange { Result = true };
        var guard = Guard(change, new FakeInvoices());

        var must = await guard.MustResetConfigurationAsync(
            IntegrationProviders.Siigo.Key, TenantId, ConnectionId, Fields(), Secrets(), confirmed: true, Ct);

        Assert.True(must);
        var call = Assert.Single(change.Calls);
        Assert.Equal((TenantId, ConnectionId, true), (call.TenantId, call.ConnectionId, call.Confirmed));
        Assert.Equal(new SiigoCredentials(ConnectionId, "api@empresa.test", "clave-SENTINEL"), call.Credentials);
    }

    [Fact]
    public async Task AnotherProviderNeverReachesSiigo()
    {
        var change = new RecordingChange { Result = true };
        var guard = Guard(change, new FakeInvoices());

        var must = await guard.MustResetConfigurationAsync(
            IntegrationProviders.Zenvia.Key, TenantId, ConnectionId, Fields(), Secrets(), confirmed: true, Ct);

        Assert.False(must);
        Assert.Empty(change.Calls);
    }

    [Theory]
    [InlineData("", "clave")]
    [InlineData("api@empresa.test", "")]
    public async Task WithoutUsernameOrKeyThereIsNothingToRead(string username, string accessKey)
    {
        var change = new RecordingChange { Result = true };
        var guard = Guard(change, new FakeInvoices());

        var must = await guard.MustResetConfigurationAsync(
            IntegrationProviders.Siigo.Key, TenantId, ConnectionId, Fields(username), Secrets(accessKey), confirmed: false, Ct);

        Assert.False(must);
        Assert.Empty(change.Calls);
    }

    [Fact]
    public async Task AnotherProviderDoesNotResetAnything()
    {
        var change = new RecordingChange();
        var guard = Guard(change, new FakeInvoices());

        await guard.ResetConfigurationAsync(IntegrationProviders.Zenvia.Key, TenantId, ConnectionId, Ct);

        Assert.Equal(0, change.Resets);
    }

    [Fact]
    public async Task TheSameAccountWithInvoicesSavesEvenWhenItsSavedIdsDoNotMatch()
    {
        // La comparación de ids diría «otra cuenta» (Result), pero las credenciales nuevas ven la factura.
        var change = new RecordingChange { Result = true, Holds = true };
        var guard = Guard(change, new FakeInvoices { HasInvoices = true, LatestIssued = ["inv-9"] });

        var must = await guard.MustResetConfigurationAsync(
            IntegrationProviders.Siigo.Key, TenantId, ConnectionId, Fields(), Secrets(), confirmed: false, Ct);

        Assert.False(must);
        Assert.Equal(0, change.Resets);
        var lookup = Assert.Single(change.Lookups);
        Assert.Equal(new SiigoCredentials(ConnectionId, "api@empresa.test", "clave-SENTINEL"), lookup.Credentials);
        Assert.Equal(["inv-9"], lookup.InvoiceIds);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnotherAccountWithInvoicesIsRefusedEvenConfirmed(bool confirmed)
    {
        // La comparación de ids diría «misma cuenta», como con una conexión sin ids guardados.
        var change = new RecordingChange { Result = false, Holds = false };
        var guard = Guard(change, new FakeInvoices { HasInvoices = true, LatestIssued = ["inv-9"] });

        var refused = await Assert.ThrowsAsync<ConnectionHasInvoicesException>(() => guard.MustResetConfigurationAsync(
            IntegrationProviders.Siigo.Key, TenantId, ConnectionId, Fields(), Secrets(), confirmed, Ct));

        Assert.Equal("integrations.connection.has_invoices", refused.Code);
        Assert.Equal(0, change.Resets);
    }

    [Fact]
    public async Task WithOnlyInvoicesInFlightTheCredentialsAreRefused()
    {
        var change = new RecordingChange { Holds = true };
        var guard = Guard(change, new FakeInvoices { HasInvoices = true, LatestIssued = [] });

        var refused = await Assert.ThrowsAsync<ConnectionHasInvoicesException>(() => guard.MustResetConfigurationAsync(
            IntegrationProviders.Siigo.Key, TenantId, ConnectionId, Fields(), Secrets(), confirmed: true, Ct));

        Assert.Equal("integrations.connection.has_invoices", refused.Code);
        Assert.Empty(change.Lookups);
    }

    [Fact]
    public async Task WithoutInvoicesTheConfirmationIsPassedThrough()
    {
        var change = new RecordingChange { Result = false };
        var guard = Guard(change, new FakeInvoices());

        await guard.MustResetConfigurationAsync(
            IntegrationProviders.Siigo.Key, TenantId, ConnectionId, Fields(), Secrets(), confirmed: false, Ct);

        Assert.False(Assert.Single(change.Calls).Confirmed);
    }

    private sealed class FakeInvoices : IConnectionInvoiceUsage, IConnectionIssuedInvoices
    {
        public bool HasInvoices { get; init; }

        public IReadOnlyList<string> LatestIssued { get; init; } = [];

        public Task<bool> HasInvoicesAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            Task.FromResult(HasInvoices);

        public Task<bool> HasInvoicesHoldingAssignmentAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            Task.FromResult(HasInvoices);

        public Task<IReadOnlyList<string>> ListLatestIssuedIdsAsync(
            Guid tenantId, Guid connectionId, string providerKey, int limit, CancellationToken cancellationToken) =>
            Task.FromResult(LatestIssued);
    }

    private sealed record Call(Guid TenantId, Guid ConnectionId, SiigoCredentials Credentials, bool Confirmed);

    private sealed record Lookup(SiigoCredentials Credentials, IReadOnlyList<string> InvoiceIds);

    private sealed class RecordingChange : ISiigoAccountChange
    {
        public bool Result { get; init; }

        public List<Call> Calls { get; } = [];

        public int Resets { get; private set; }

        public bool Holds { get; init; }

        public List<Lookup> Lookups { get; } = [];

        public Task<bool> MustResetAsync(
            Guid tenantId, Guid connectionId, SiigoCredentials credentials, bool confirmed, CancellationToken cancellationToken)
        {
            Calls.Add(new Call(tenantId, connectionId, credentials, confirmed));
            return Task.FromResult(Result);
        }

        public Task<bool> HoldsAnyInvoiceAsync(
            SiigoCredentials credentials, IReadOnlyList<string> siigoInvoiceIds, CancellationToken cancellationToken)
        {
            Lookups.Add(new Lookup(credentials, siigoInvoiceIds));
            return Task.FromResult(Holds);
        }

        public Task ResetAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
        {
            Resets++;
            return Task.CompletedTask;
        }
    }
}
