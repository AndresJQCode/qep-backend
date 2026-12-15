using Modules.Siigo.Application;
using Modules.Siigo.Application.Invoicing;
using Modules.Siigo.Application.Settings;
using Modules.Siigo.Domain;

namespace Modules.Siigo.UnitTests;

/// <summary>
/// Spec 2026-12-15 §2 y §6 (tarea 2.2): lo que Siigo le cuenta a Facturación electrónica. Los pasos que le faltan a una conexión salen de la
/// misma evaluación del asistente (sin «Empresa», que ahora decide Invoicing, y sin «Productos», que es opcional) y las facturas abiertas
/// son las que frenan soltar la conexión.
/// </summary>
public sealed class SiigoInvoicingFactsTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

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

    [Fact]
    public async Task OpenInvoicesMapPendingToSendingAndUnknownToToConfirm()
    {
        var connectionId = Guid.CreateVersion7();
        var sendingOrder = Guid.CreateVersion7();
        var unknownOrder = Guid.CreateVersion7();
        var both = Guid.CreateVersion7();
        var staleSince = Now.AddHours(-25);
        var unknown = Invoice(connectionId, unknownOrder, staleSince);
        Assert.True(unknown.ExpireIfStale(Now));
        var unknownOnBoth = Invoice(connectionId, both, staleSince);
        Assert.True(unknownOnBoth.ExpireIfStale(Now));
        var facts = Facts(
            connections: [],
            settings: [],
            invoices: [Invoice(connectionId, sendingOrder, Now.AddMinutes(-1)), unknown, unknownOnBoth, Invoice(connectionId, both, Now)],
            labels: new Dictionary<Guid, SiigoOrderLabel>
            {
                [sendingOrder] = new("PED-1001", "Café La Montaña"),
                [unknownOrder] = new("PED-1002", null),
            });

        var open = await facts.ListOpenInvoicesAsync(TenantId, connectionId, CancellationToken.None);

        Assert.Equal(
            [
                new SiigoOpenInvoice(sendingOrder, "PED-1001", SiigoOpenInvoiceStatus.Sending),
                new SiigoOpenInvoice(unknownOrder, "PED-1002", SiigoOpenInvoiceStatus.ToConfirm),
                // Un pedido con una fila por confirmar y otra saliendo cuenta una vez, por confirmar; sin etiqueta, el número es nulo.
                new SiigoOpenInvoice(both, null, SiigoOpenInvoiceStatus.ToConfirm),
            ],
            open);
    }

    [Fact]
    public async Task AConnectionWithoutOpenInvoicesReturnsNone()
    {
        var facts = Facts(connections: [], settings: [], invoices: []);

        Assert.Empty(await facts.ListOpenInvoicesAsync(TenantId, Guid.CreateVersion7(), CancellationToken.None));
    }

    private static SiigoInvoice Invoice(Guid connectionId, Guid orderId, DateTimeOffset createdAt) =>
        SiigoInvoice.PendingFor(
            Guid.CreateVersion7(), TenantId, connectionId, orderId, SiigoInvoiceKind.Order, "{}", 1, Guid.CreateVersion7(), createdAt);

    private static SiigoInvoicingFacts Facts(
        IReadOnlyList<SiigoConnectionInfo> connections,
        IReadOnlyList<SiigoSettings> settings,
        IReadOnlyList<SiigoInvoice>? invoices = null,
        IReadOnlyDictionary<Guid, SiigoOrderLabel>? labels = null) =>
        new(
            new Connections(connections),
            new Settings(settings),
            new Invoices(invoices ?? []),
            new Orders(labels ?? new Dictionary<Guid, SiigoOrderLabel>()));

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

    private sealed class Invoices(IReadOnlyList<SiigoInvoice> rows) : ISiigoInvoiceRepository
    {
        public Task<IReadOnlyList<SiigoInvoice>> ListByOrderAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SiigoInvoice>> ListByIdsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> invoiceIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SiigoInvoice>> ListFreightAsync(
            Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SiigoInvoice>> ListOpenByConnectionAsync(
            Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<SiigoInvoice>>(
                [.. rows.Where(row => row.ConnectionId == connectionId && row.IsOpen)]);

        public void Add(SiigoInvoice invoice) => throw new NotSupportedException();
    }

    private sealed class Orders(IReadOnlyDictionary<Guid, SiigoOrderLabel> labels) : ISiigoOrderSource
    {
        public Task<SiigoInvoiceInput?> GetAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<long?> GetVersionAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task MarkInvoicedAsync(
            Guid tenantId, Guid orderId, string number, string siigoInvoiceId, Guid memberId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> IsMarkedInvoicedAsync(Guid tenantId, Guid orderId, string number, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> UnmarkInvoicedAsync(
            Guid tenantId, Guid orderId, string number, Guid memberId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, SiigoOrderLabel>> ListLabelsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, SiigoOrderLabel>>(
                labels.Where(pair => orderIds.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value));
    }
}
