using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Application;

/// <summary>Lo que se sabe de la factura de un cobro: el cobro, todo lo que falta, con quién se factura y, si el proveedor la armó, la factura.
/// </summary>
public sealed record ProjectChargeInvoiceReading(
    InvoicingProjectCharge Charge,
    IReadOnlyList<InvoiceMissing> Missing,
    string? CompanyName,
    InvoicingProviderRefDto? Provider,
    PreparedInvoice? Draft,
    InvoiceTotalsMismatchDto? TotalsMismatch);

/// <summary>
/// El único camino de la disponibilidad y de la vista previa de la factura de un cobro (spec 2026-12-23, tarjeta 676). No se detiene en el primer
/// problema: junta, en este orden y sin repetir, lo del cobro y del cliente, la empresa y su asignación, lo que el proveedor rechaza, lo que
/// falta al armar, la conexión que no se puede usar y el descuadre. La factura se compara <b>sin tolerancia</b> con el total del cobro: un
/// centavo de diferencia no se tapa. Sólo lee. <b>Quien lo use tiene que haber autorizado</b> <c>invoicing.invoice.issue</c>.
/// </summary>
public sealed class ProjectChargeInvoiceReader(
    IInvoicingProjectCharges charges,
    IInvoicingCompanyDirectory companies,
    ICompanyInvoicingProviderRepository assignments,
    IEnumerable<IInvoicingProvider> providers)
{
    public async Task<ProjectChargeInvoiceReading> ReadAsync(InvoicingProjectChargeKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        return await ReadAsync(key.TenantId, await charges.GetAsync(key, cancellationToken), cancellationToken);
    }

    /// <summary>Lo mismo sobre una foto ya leída: no vuelve a leer el cobro (tarjeta 731).</summary>
    public async Task<ProjectChargeInvoiceReading> ReadAsync(
        Guid tenantId, InvoicingProjectCharge charge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(charge);
        var missing = new List<InvoiceMissing>(charge.Missing);
        var companyName = charge.CompanyId is { } id ? (await companies.FindAsync(tenantId, id, cancellationToken))?.Name : null;
        var assigned = charge.CompanyId is { } companyId
            ? await InvoiceSupport.FindAssignedAsync(assignments, tenantId, companyId, cancellationToken)
            : null;
        var providerRef = assigned is { } found ? InvoiceSupport.ProviderRefOf(providers, found.ProviderKey) : null;
        PreparedInvoice? draft = null;
        InvoiceTotalsMismatchDto? mismatch = null;

        // A un cobro que no está confirmado no le falta un dato de la empresa: ahí termina la lista. Uno confirmado sin nada que facturar sí
        // dice lo de la empresa y su conexión, pero no se le arma nada: al proveedor no se le llama.
        if (charge.IsConfirmed)
        {
            if (charge.CompanyId is null)
            {
                missing.Add(Of(InvoiceSupport.NoCompany()));
            }
            else if (assigned is not { } assignment)
            {
                missing.Add(Of(InvoiceSupport.NoConnection()));
            }
            else if (charge.CanBePrepared)
            {
                (draft, mismatch) = await PrepareAsync(
                    tenantId, charge, assignment.ProviderKey, assignment.ConnectionId, missing, cancellationToken);
            }
        }

        return new ProjectChargeInvoiceReading(
            charge,
            [.. missing.DistinctBy(value => (value.Code, value.Reference))],
            companyName,
            providerRef,
            draft,
            mismatch);
    }

    /// <summary>El cuadre de la factura armada contra el total del Cobro, sin tolerancia; <c>null</c> si cuadra. El mismo al mostrarla y al
    /// emitirla.</summary>
    internal static InvoiceTotalsMismatchDto? MismatchOf(PreparedInvoice draft, InvoicingProjectCharge charge)
    {
        var computed = draft.Detail.Lines.Sum(line => line.Base + line.TaxAmount);
        return computed == charge.Total ? null : new InvoiceTotalsMismatchDto(charge.Total, computed);
    }

    private async Task<(PreparedInvoice? Draft, InvoiceTotalsMismatchDto? Mismatch)> PrepareAsync(
        Guid tenantId,
        InvoicingProjectCharge charge,
        string providerKey,
        Guid connectionId,
        List<InvoiceMissing> missing,
        CancellationToken cancellationToken)
    {
        if (InvoiceSupport.FindProvider(providers, providerKey) is not { } provider)
        {
            missing.Add(new InvoiceMissing(InvoicingErrorCodes.ConnectionUnavailable, null, null));
            return (null, null);
        }

        PreparedInvoice? draft = null;
        InvoiceTotalsMismatchDto? mismatch = null;
        if (await provider.RefusalForAsync(tenantId, connectionId, charge.Currency, cancellationToken) is { } refusal)
        {
            missing.Add(Of(InvoiceSupport.RefusedBy(refusal)));
        }
        else
        {
            var preparation = await provider.PrepareProjectChargeAsync(
                new ProjectChargePreparationRequest(tenantId, connectionId, charge, InvoicePreparationMode.Preview), cancellationToken);
            switch (preparation)
            {
                case InvoicePreparation.Ready ready:
                    draft = ready.Drafts.Single();
                    mismatch = MismatchOf(draft, charge);
                    break;
                case InvoicePreparation.NotReady notReady:
                    missing.AddRange(notReady.Missing);
                    break;
                case InvoicePreparation.TotalsMismatch totals:
                    mismatch = new InvoiceTotalsMismatchDto(totals.QepTotal, totals.ComputedTotal);
                    break;
                case InvoicePreparation.Refused refused:
                    missing.Add(Of(InvoiceSupport.RefusedBy(refused.Reason)));
                    break;
                default:
                    throw new InvalidOperationException("Unknown preparation.");
            }
        }

        try
        {
            await provider.EnsureConnectionUsableAsync(tenantId, connectionId, cancellationToken);
        }
        catch (InvoicingConnectionUnavailableException exception)
        {
            missing.Add(new InvoiceMissing(exception.Code, null, null));
        }

        if (mismatch is not null)
        {
            missing.Add(new InvoiceMissing(InvoicingErrorCodes.InvoiceTotalsMismatch, null, null));
        }

        return (draft, mismatch);
    }

    private static InvoiceMissing Of(InvoicingDomainException reason) => new(reason.Code, null, null);
}
