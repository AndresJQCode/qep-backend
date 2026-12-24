using BuildingBlocks.Application;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>
/// Verifica contra el proveedor que las facturas vivas ya se anularon (o borraron) y sólo entonces las pasa a <c>Annulled</c>, igual para un
/// pedido y para un Cobro (tarjeta 677). Ante cualquier duda rechaza sin cambiar nada: soltar el origen con la factura viva deja facturarlo
/// otra vez y duplica un documento legal. No guarda.
/// </summary>
internal static class InvoiceAnnulmentCheck
{
    private const string AnnulledOutcome = "annulled";
    private const string DeletedOutcome = "deleted";

    // Todo o nada: primero se confirman todas contra el proveedor y sólo entonces se tocan las filas.
    public static async Task AnnulAsync(
        IEnumerable<IInvoicingProvider> providers,
        IInvoicingAuditPublisher auditPublisher,
        IExecutionContext executionContext,
        IReadOnlyList<Invoice> live,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (live.FirstOrDefault(row => !row.IsAnnulmentVerifiable) is { } unverifiable)
        {
            throw Rejected(InvoicingErrorCodes.InvoiceAnnulmentUnverifiable, unverifiable);
        }

        var confirmed = new List<(Invoice Row, bool Deleted)>(live.Count);
        foreach (var row in live)
        {
            var lookup = await InvoiceSupport.ProviderOf(providers, row.ProviderKey).LookupAsync(InvoiceSupport.RefOf(row), cancellationToken);
            confirmed.Add((row, ConfirmedAsDeleted(row, lookup)));
        }

        foreach (var (row, deleted) in confirmed)
        {
            var fromStatus = row.Status.ToString();
            row.MarkAnnulled(deleted, now);
            InvoiceSupport.Audit(
                auditPublisher,
                executionContext,
                row,
                InvoicingAuditActions.InvoiceAnnulled,
                now,
                deleted ? DeletedOutcome : AnnulledOutcome,
                fromStatus);
        }
    }

    // Si la respuesta confirma la anulación, dice si fue por borrado; si no la confirma, rechaza. Anulada y aprobada por la DIAN a la vez es
    // una respuesta contradictoria.
    private static bool ConfirmedAsDeleted(Invoice row, InvoiceLookupResult lookup) => lookup switch
    {
        InvoiceLookupResult.Found { Annulled: false } => throw Rejected(InvoicingErrorCodes.InvoiceNotAnnulled, row),
        InvoiceLookupResult.Found { AcceptedByTaxAuthority: false } => false,
        InvoiceLookupResult.Deleted => true,
        _ => throw Rejected(InvoicingErrorCodes.InvoiceAnnulmentUnclear, row),
    };

    private static InvoiceAnnulmentRejectedException Rejected(string code, Invoice row) => new(code, row.Kind, row.Number);
}
