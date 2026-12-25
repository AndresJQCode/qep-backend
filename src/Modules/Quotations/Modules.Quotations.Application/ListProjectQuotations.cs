using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <param name="Stage">Por nombre (<c>Estimating</c>, <c>Pricing</c>, <c>Ready</c>), sin distinguir mayúsculas.</param>
/// <param name="Status">Por nombre del estado de la cotización (<c>Draft</c>, <c>Voided</c>, <c>Approved</c>…).</param>
/// <param name="Sort">Por nombre (<see cref="ProjectQuotationSort"/>), sin distinguir mayúsculas; vacío es <c>Created</c>.</param>
public sealed record ListProjectQuotationsQuery(
    Guid TenantId,
    string? Search,
    string? Stage,
    string? Status,
    Guid? LeadMemberId,
    string? Sort,
    int Page,
    int PageSize) : IQuery<ProjectQuotationPage>;

/// <summary>
/// La lista de cotizaciones de proyecto con plan (mesa 1 del prototipo). La lee quien tiene <c>projects.read</c>; la fila trae su
/// avance y, sólo con <c>projects.manage</c>, el sugerido y el total. Paginada como la de cotizaciones; la búsqueda mira el número,
/// el nombre del proyecto y el nombre del cliente, y el «hoy» del atraso y del vencimiento es el de la empresa.
/// </summary>
public sealed class ListProjectQuotationsHandler(
    IQuotationRepository repository,
    IQuotationCustomerLookup customers,
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    ProjectQuotationComposer composer)
    : IQueryHandler<ListProjectQuotationsQuery, ProjectQuotationPage>
{
    public async Task<ProjectQuotationPage> HandleAsync(
        ListProjectQuotationsQuery query, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureReaderAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken);
        var stage = ParseName<ProjectQuotationStage>(query.Stage, "stage");
        var status = ParseName<QuotationStatus>(query.Status, "status");
        var sort = ParseName<ProjectQuotationSort>(query.Sort, "sort") ?? ProjectQuotationSort.Created;
        var page = QuotationPaging.NormalizePage(query.Page);
        var pageSize = QuotationPaging.NormalizePageSize(query.PageSize);

        // El nombre del cliente vive en Customers: se resuelve a ids por su puerto, y sólo cuando hay algo que buscar.
        IReadOnlySet<Guid>? searchClientIds = string.IsNullOrWhiteSpace(query.Search)
            ? null
            : await customers.SearchIdsByNameAsync(query.TenantId, query.Search, cancellationToken);

        var (quotations, total) = await repository.SearchProjectPlansAsync(
            query.TenantId,
            query.Search,
            searchClientIds,
            stage,
            status,
            query.LeadMemberId is { } lead ? new MemberId(lead) : null,
            sort,
            page,
            pageSize,
            cancellationToken);

        var calendar = await tenantClock.GetAsync(query.TenantId, cancellationToken);
        return new ProjectQuotationPage(
            await composer.ComposeRowsAsync(query.TenantId, quotations, calendar.Today, cancellationToken), total, page, pageSize);
    }

    // Por nombre y no con Enum.TryParse, que aceptaría «1». Otro valor es un 422 con el campo en `errors`, como el filtro `kind` de
    // la lista de cotizaciones; vacío es «sin filtro» (y en `sort`, el orden por defecto).
    private static TEnum? ParseName<TEnum>(string? value, string field)
        where TEnum : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var name = Enum.GetNames<TEnum>()
            .FirstOrDefault(candidate => string.Equals(candidate, value.Trim(), StringComparison.OrdinalIgnoreCase));
        return name is not null
            ? Enum.Parse<TEnum>(name)
            : throw new ValidationException(
                [new ValidationFailure(field, $"Usa uno de: {string.Join(", ", Enum.GetNames<TEnum>())}.")]);
    }
}
