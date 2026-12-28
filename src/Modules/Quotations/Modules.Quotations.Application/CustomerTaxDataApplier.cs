using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary>
/// Trae a un borrador los datos tributarios vigentes de su cliente (spec 901 §3.4 y §3.5): excedente de IVA, retenciones y
/// agencia municipal. Relee al cliente, así que un evento repetido o fuera de orden termina en los datos de ahora. Deja una
/// entrada de historial sin miembro y una auditoría del sistema; si nada cambia, no deja nada. No guarda: guarda el procesador.
/// <para>Necesita la transacción del llamador: antes de leer toma el candado de la fila de la cotización, y lo sostiene hasta el
/// commit, así que leer, decidir y guardar va en serie por borrador. Sin él, quien no ve cambio no guarda, no sube la versión, y
/// otro que leyó datos viejos los guardaría encima sin conflicto. El mismo candado frena el cambio de <c>client_id</c> de una
/// fusión, que no sube la versión.</para>
/// </summary>
public sealed class CustomerTaxDataApplier(
    IQuotationRepository repository,
    IQuotationCustomerLookup customerLookup,
    IQuotationWithholdingLookup withholdingLookup,
    ITenantClock tenantClock,
    ITenantDirectory tenantDirectory,
    IQuotationAuditPublisher auditPublisher)
{
    public const string AuditAction = "quotation.quotation.customer_tax_synced";

    /// <summary><c>true</c> si el borrador cambió.</summary>
    public async Task<bool> ApplyAsync(
        Guid tenantId, QuotationId quotationId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await repository.LockAsync(tenantId, quotationId, cancellationToken);
        var quotation = await repository.FindAsync(tenantId, quotationId, cancellationToken);
        if (quotation is null || !quotation.FollowsCustomerTaxData)
        {
            return false;
        }

        // El cliente de la cotización, no el del evento: pudo cambiar de cliente desde que se publicó.
        var customer = await customerLookup.FindAsync(tenantId, quotation.ClientId, cancellationToken);
        if (customer is null)
        {
            return false;
        }

        // La fecha del documento y no la de hoy, como al cambiar de cliente: es el mismo documento.
        var calendar = await tenantClock.GetAsync(tenantId, cancellationToken);
        var documentDate = DocumentDates.LocalDate(calendar, quotation.CreatedAt);
        var customerWithholdings = await withholdingLookup.ForCustomerAsync(
            tenantId, quotation.ClientId, country: null, documentDate, cancellationToken);
        var municipal = await MunicipalContexts.ForCityAsync(
            withholdingLookup, tenantId, quotation.ClientId, quotation.BillingAccount, quotation.OperationCityId,
            documentDate, cancellationToken);

        var sync = quotation.SyncCustomerTaxData(customer.VatSurplus, customerWithholdings, municipal, now);
        if (sync is null)
        {
            return false;
        }

        quotation.EnsureAmountsFit();
        var format = await HistoryFormat.ReadAsync(tenantDirectory, tenantId, cancellationToken);
        repository.AddHistoryEntry(QuotationHistoryEntry.Create(
            QuotationHistoryEntryId.New(),
            quotation.Id,
            QuotationHistoryEventType.Edited,
            memberId: null,
            QuotationChangeSummary.CustomerTaxDataSynced(sync, format),
            now));
        auditPublisher.PublishBySystem(tenantId, AuditAction, quotation.Id.ToString(), "success", now);
        return true;
    }
}
