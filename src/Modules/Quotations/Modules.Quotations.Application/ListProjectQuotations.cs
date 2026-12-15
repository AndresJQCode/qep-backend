using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <param name="Stage">Por nombre (<c>Estimating</c>, <c>Pricing</c>, <c>Ready</c>), sin distinguir mayúsculas.</param>
/// <param name="Status">Por nombre del estado de la cotización (<c>Draft</c>, <c>Voided</c>, <c>Approved</c>…).</param>
public sealed record ListProjectQuotationsQuery(
    Guid TenantId,
    string? Search,
    string? Stage,
    string? Status,
    Guid? LeadMemberId,
    int Page,
    int PageSize) : IQuery<ProjectQuotationPage>;

/// <summary>
/// La lista de cotizaciones de proyecto con plan (mesa 1 del prototipo). La lee quien tiene <c>projects.read</c>; la fila trae su
/// avance y, sólo con <c>projects.manage</c>, el sugerido. Paginada como la de cotizaciones, de la más nueva a la más vieja.
/// </summary>
public sealed class ListProjectQuotationsHandler(
    IQuotationRepository repository,
    IExecutionContext executionContext,
    ITenantModules tenantModules,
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
        var page = QuotationPaging.NormalizePage(query.Page);
        var pageSize = QuotationPaging.NormalizePageSize(query.PageSize);

        var (quotations, total) = await repository.SearchProjectPlansAsync(
            query.TenantId,
            query.Search,
            stage,
            status,
            query.LeadMemberId is { } lead ? new MemberId(lead) : null,
            page,
            pageSize,
            cancellationToken);

        return new ProjectQuotationPage(
            await composer.ComposeRowsAsync(query.TenantId, quotations, cancellationToken), total, page, pageSize);
    }

    // Por nombre y no con Enum.TryParse, que aceptaría «1». Otro valor es un 422 con el campo en `errors`, como el filtro `kind` de
    // la lista de cotizaciones; vacío es «sin filtro».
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
