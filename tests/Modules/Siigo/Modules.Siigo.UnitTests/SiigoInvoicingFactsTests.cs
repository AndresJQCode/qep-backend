using Modules.Siigo.Application;
using Modules.Siigo.Application.Invoicing;
using Modules.Siigo.Application.Settings;
using Modules.Siigo.Domain;

namespace Modules.Siigo.UnitTests;

/// <summary>
/// Spec 2026-12-15 §2 y §6 (tarea 2.2): lo que Siigo le cuenta a Facturación electrónica. Los pasos que le faltan a una conexión salen de la
/// misma evaluación del asistente (sin «Empresa», que ahora decide Invoicing, y sin «Productos», que es opcional). Las facturas abiertas
/// que frenan soltar la conexión ya no son de Siigo: las lee Facturación electrónica de sus propias tablas.
/// </summary>
public sealed class SiigoInvoicingFactsTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();

    [Fact]
    public async Task MissingStepsListsTheIncompleteStepsWithoutCompanyNorProducts()
    {
        var withNothing = Guid.CreateVersion7();
        var withoutRow = Guid.CreateVersion7();
        var rejected = Guid.CreateVersion7();
        var gone = Guid.CreateVersion7();
        var facts = Facts(
            connections:
            [
                new SiigoConnectionInfo(withNothing, "Siigo principal", "Active"),
                new SiigoConnectionInfo(withoutRow, "Siigo norte", "Paused"),
                new SiigoConnectionInfo(rejected, "Siigo sur", "NeedsAttention"),
            ],
            settings: [SiigoSettings.Create(withNothing, TenantId), SiigoSettings.Create(rejected, TenantId)]);

        var missing = await facts.MissingStepsAsync(TenantId, [withNothing, withoutRow, rejected, gone], CancellationToken.None);

        var everything = new[] { "Document", "Taxes", "Payments", "Sellers" };
        Assert.Equal(everything, missing[withNothing]);
        // Sin fila de configuración todo falta, y una pausada tiene credenciales (pausar es dejar de facturar).
        Assert.Equal(everything, missing[withoutRow]);
        // La credencial rechazada es lo primero que se ve, y una conexión borrada ya no tiene credenciales.
        Assert.Equal(["Credentials", .. everything], missing[rejected]);
        Assert.Equal(["Credentials", .. everything], missing[gone]);
    }

    [Theory]
    [InlineData("Active")]
    [InlineData("Paused")]
    [InlineData("NeedsAttention")]
    [InlineData("Disconnected")]
    [InlineData(null)]
    public async Task MissingStepsCredentialsFollowTheSameRuleAsTheWizard(string? status)
    {
        var connectionId = Guid.CreateVersion7();
        var connection = status is null ? null : new SiigoConnectionInfo(connectionId, "Siigo", status);
        var facts = Facts(connections: connection is null ? [] : [connection], settings: []);

        var missing = await facts.MissingStepsAsync(TenantId, [connectionId], CancellationToken.None);

        // La regla vive en un solo lugar (SiigoSettingsSupport.CredentialsStep): el asistente y Facturación electrónica no pueden divergir.
        var credentialsComplete = SiigoSettingsSupport.CredentialsStep(connection).Complete;
        Assert.Equal(!credentialsComplete, missing[connectionId].Contains("Credentials"));
    }

    [Fact]
    public async Task ListConnectionsReturnsTheTenantConnectionsByName()
    {
        var first = new SiigoConnectionInfo(Guid.CreateVersion7(), "Siigo norte", "Active");
        var second = new SiigoConnectionInfo(Guid.CreateVersion7(), "Siigo principal", "Paused");
        var facts = Facts(connections: [first, second], settings: []);

        var connections = await facts.ListConnectionsAsync(TenantId, CancellationToken.None);

        Assert.Equal([(first.Id, "Siigo norte"), (second.Id, "Siigo principal")], connections.Select(item => (item.Id, item.Name)));
    }

    private static SiigoInvoicingFacts Facts(
        IReadOnlyList<SiigoConnectionInfo> connections,
        IReadOnlyList<SiigoSettings> settings) =>
        new(new Connections(connections), new Settings(settings));

    private sealed class Connections(IReadOnlyList<SiigoConnectionInfo> rows) : ISiigoConnectionDirectory
    {
        public Task<SiigoConnectionInfo?> FindAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            Task.FromResult(rows.FirstOrDefault(row => row.Id == connectionId));

        public Task<SiigoConnectionResolution> ResolveAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SiigoConnectionResolution> ResolveForSetupAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SiigoConnectionInfo>> ListByTenantAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(rows);
    }

    private sealed class Settings(IReadOnlyList<SiigoSettings> rows) : ISiigoSettingsRepository
    {
        public Task<SiigoSettings?> FindOrCreateAsync(
            Guid tenantId, Guid connectionId, bool withVariantLinks, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SiigoSettings?> FindAsync(
            Guid tenantId, Guid connectionId, bool withVariantLinks, CancellationToken cancellationToken) =>
            Task.FromResult(rows.FirstOrDefault(row => row.ConnectionId == connectionId));

        public Task<SiigoSettings?> FindByCompanyAsync(
            Guid tenantId, Guid companyId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Remove(SiigoSettings settings) => throw new NotSupportedException();

        public Task ReloadAsync(SiigoSettings settings, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<SiigoSettings?> FindByConnectionForInvoiceAsync(
            Guid tenantId, Guid connectionId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
