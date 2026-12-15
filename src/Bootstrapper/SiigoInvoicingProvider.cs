using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Modules.Integrations.Domain;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Modules.Invoicing.Infrastructure.Persistence;
using Modules.Siigo.Application.Invoicing;
using Modules.Siigo.Application.Settings;
using Modules.Siigo.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Spec 2026-12-15 §2: Siigo como proveedor de facturación electrónica. Invoicing no referencia Siigo ni Siigo a Invoicing
/// (<c>InvoicingLayerTests</c>, <c>SiigoLayerTests</c>): este adaptador de Bootstrapper une los dos puertos.
///
/// **Reflejar la asignación corre sobre la conexión y la transacción del <see cref="InvoicingDbContext"/> del scope**: el
/// <see cref="SiigoDbContext"/> se enrola en ellas, como en <c>SiigoCredentialChangeGuard</c>, así que la asignación, su auditoría y el
/// espejo en <c>siigo.settings.company_id</c> (con la suya) confirman juntos o ninguno queda. Se hace en un scope hijo, con su propio
/// <see cref="SiigoDbContext"/>: después del commit, un contexto enrolado apunta a una transacción terminada y ninguna lectura posterior
/// del scope de la petición (armar la respuesta) debe usarlo.
/// </summary>
internal sealed class SiigoInvoicingProvider(
    SiigoInvoicingFacts facts,
    InvoicingDbContext invoicing,
    IServiceScopeFactory scopeFactory) : IInvoicingProvider
{
    public string Key => IntegrationProviders.Siigo.Key;

    public string Name => IntegrationProviders.Siigo.DisplayName;

    public async Task<IReadOnlyList<InvoicingConnectionRef>> ListConnectionsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        [
            .. (await facts.ListConnectionsAsync(tenantId, cancellationToken))
                .Select(connection => new InvoicingConnectionRef(connection.Id, connection.Name)),
        ];

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> MissingStepsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken) =>
        await facts.MissingStepsAsync(tenantId, connectionIds, cancellationToken);

    public async Task<IReadOnlyList<InvoicingOpenInvoice>> ListOpenInvoicesAsync(
        Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
        [
            .. (await facts.ListOpenInvoicesAsync(tenantId, connectionId, cancellationToken))
                .Select(invoice => new InvoicingOpenInvoice(invoice.OrderId, invoice.OrderNumber, ToInvoicingStatus(invoice.Status))),
        ];

    private static InvoicingOpenInvoiceStatus ToInvoicingStatus(SiigoOpenInvoiceStatus status) => status switch
    {
        SiigoOpenInvoiceStatus.Sending => InvoicingOpenInvoiceStatus.Sending,
        SiigoOpenInvoiceStatus.ToConfirm => InvoicingOpenInvoiceStatus.ToConfirm,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    public async Task ApplyAssignmentAsync(InvoicingAssignmentChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var transaction = invoicing.Database.CurrentTransaction
            ?? throw new InvalidOperationException("Mirroring the assignment must run inside the Invoicing transaction.");

        await using var scope = scopeFactory.CreateAsyncScope();
        var siigo = scope.ServiceProvider.GetRequiredService<SiigoDbContext>();
        siigo.Database.SetDbConnection(invoicing.Database.GetDbConnection(), contextOwnsConnection: false);
        await siigo.Database.UseTransactionAsync(transaction.GetDbTransaction(), cancellationToken);
        await scope.ServiceProvider.GetRequiredService<SiigoCompanyMirror>().ApplyAsync(
            change.TenantId,
            change.CompanyId,
            change.ActorId,
            change.ReleasedConnectionId,
            change.AssignedConnectionId,
            change.ExpectedConnectionVersion,
            cancellationToken);
    }
}
