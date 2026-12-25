using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary>
/// Guarda una cotización con su consecutivo en una sola transacción y cierra la carrera de la clave externa, gemelo de
/// <see cref="KeyedOrderCommit"/>. Lo comparten el borrador de una integración (<see cref="ExternalQuotationService"/>) y
/// el alta de la cotización de proyecto (<see cref="ProjectQuotationOpening"/>): ninguno gasta un número si el guardado
/// no se confirma.
/// </summary>
internal static class KeyedQuotationCommit
{
    /// <summary>
    /// El contador y la cotización se confirman juntos. <paramref name="build"/> arma la cotización con su número, el hoy
    /// y la hora del calendario del tenant; <paramref name="stage"/> deja en el unit of work lo demás (historial y
    /// auditoría). Devuelve <c>null</c> sólo si otra llamada con la misma clave guardó primero y el índice cerró la
    /// carrera: la transacción ya se deshizo (el consecutivo vuelve atrás, sin huecos), lo pendiente se descartó y quien
    /// llama lee a la ganadora. Sin <paramref name="externalKey"/> el choque no se espera y se propaga.
    /// </summary>
    public static async Task<Quotation?> CommitAsync(
        IQuotationRepository repository,
        IQuotationsUnitOfWork unitOfWork,
        IQuotationNumberGenerator numberGenerator,
        IDocumentNumberingFormatLookup numberingFormats,
        ITenantClock tenantClock,
        Guid tenantId,
        string? externalKey,
        Func<string, DateOnly, DateTimeOffset, Task<Quotation>> build,
        Action<Quotation, DateTimeOffset> stage,
        CancellationToken cancellationToken)
    {
        // El año del consecutivo es el del día del tenant, no el de UTC (spec 2026-09-17, punto 2a).
        var calendar = await tenantClock.GetAsync(tenantId, cancellationToken);
        var year = calendar.Today.Year;
        var format = await numberingFormats.GetAsync(tenantId, DocumentNumberType.Quotation, cancellationToken);
        var counterYear = format.IncludeYear ? year : 0;
        var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var sequence = await numberGenerator.NextAsync(tenantId, counterYear, cancellationToken);
            var quotationNumber = DocumentNumberFormatter.Format(format, year, sequence);
            var quotation = await build(quotationNumber, calendar.Today, calendar.UtcNow);
            repository.Add(quotation);
            stage(quotation, calendar.UtcNow);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return quotation;
        }
        catch (QuotationsDomainException error)
            when (externalKey is not null && error.Code == ExternalQuotationErrors.ExternalKeyTaken)
        {
            // Otra llamada con la misma clave guardó primero y el índice cerró la carrera. La transacción se
            // deshace en el finally antes de que quien llama lea a la ganadora.
        }
        finally
        {
            await transaction.DisposeAsync();
        }

        // Lo que quedó pendiente del intento fallido (la cotización, su historial y la auditoría) no debe volver a
        // intentarse en el próximo guardado de este scope.
        unitOfWork.DiscardPendingChanges();
        return null;
    }
}
