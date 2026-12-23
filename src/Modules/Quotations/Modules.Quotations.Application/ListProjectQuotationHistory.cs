using BuildingBlocks.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

public sealed record ListProjectQuotationHistoryQuery(Guid TenantId, Guid QuotationId)
    : IQuery<IReadOnlyList<QuotationHistoryEntryDto>>;

/// <summary>
/// La línea de tiempo de una cotización de proyecto con plan (spec 2026-12-15 §2): la creación, las ediciones de la cabecera, «Pasar a
/// precio», devolver y anular. Guardar el alcance no deja fila (D-12). La lectura es la misma del historial de noviembre
/// (<see cref="QuotationHistoryReader"/>); sólo cambian la autorización y la guarda: una cotización sin plan es 404.
/// </summary>
public sealed class ListProjectQuotationHistoryHandler(
    IQuotationRepository repository,
    IQuotationAdvisorLookup advisorLookup,
    IExecutionContext executionContext,
    ITenantModules tenantModules)
    : IQueryHandler<ListProjectQuotationHistoryQuery, IReadOnlyList<QuotationHistoryEntryDto>>
{
    public async Task<IReadOnlyList<QuotationHistoryEntryDto>> HandleAsync(
        ListProjectQuotationHistoryQuery query, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureReaderAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken);
        // Cargar la cotización es la guarda: un id que no existe o que no es de plan es 404, como en el detalle.
        var quotation = await ProjectQuotationLoader.LoadAsync(
            repository, query.TenantId, query.QuotationId, cancellationToken);
        return await QuotationHistoryReader.ReadAsync(
            repository, advisorLookup, query.TenantId, quotation.Id, cancellationToken);
    }
}
