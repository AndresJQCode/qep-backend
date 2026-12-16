using BuildingBlocks.Application;
using FluentValidation;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>
/// <c>GET …/invoicing/call-failures?page&amp;pageSize&amp;provider&amp;operation&amp;status&amp;from&amp;to</c> (<c>invoicing.calls.read</c>).
/// Todos los filtros llegan como texto: un valor que no se puede leer es 422 <c>validation.failed</c> con el mapa <c>errors</c> y el campo,
/// que es el único 422 que el formulario sabe marcar; un parámetro tipado daría un 400 de enlace sin campo.
/// </summary>
public sealed record ListInvoicingCallFailuresQuery(
    Guid TenantId, string? Provider, string? Operation, string? Status, string? From, string? To, string? Page, string? PageSize)
    : IQuery<InvoicingCallFailurePageDto>;

public sealed class ListInvoicingCallFailuresValidator : AbstractValidator<ListInvoicingCallFailuresQuery>
{
    public ListInvoicingCallFailuresValidator()
    {
        RuleFor(query => query.Provider).MaximumLength(InvoicingCallFailure.ProviderKeyMaxLength);
        RuleFor(query => query.Operation).MaximumLength(InvoicingCallFailure.OperationMaxLength);
        RuleFor(query => query.Status)
            .Must(status => InvoicingPaging.TryInt(status, out var code) && code is >= 100 and <= 599)
            .When(query => !string.IsNullOrWhiteSpace(query.Status))
            .WithMessage("The status must be an HTTP status code between 100 and 599.");
        RuleFor(query => query.From)
            .Must(value => InvoicingPaging.TryDate(value, out _))
            .When(query => !string.IsNullOrWhiteSpace(query.From))
            .WithMessage("The from date must be an ISO 8601 date or date and time.");
        RuleFor(query => query.To)
            .Must(value => InvoicingPaging.TryDate(value, out _))
            .When(query => !string.IsNullOrWhiteSpace(query.To))
            .WithMessage("The to date must be an ISO 8601 date or date and time.");
        RuleFor(query => query.Page)
            .Must(value => InvoicingPaging.TryInt(value, out _))
            .When(query => !string.IsNullOrWhiteSpace(query.Page))
            .WithMessage("The page must be a whole number.");
        RuleFor(query => query.PageSize)
            .Must(value => InvoicingPaging.TryInt(value, out _))
            .When(query => !string.IsNullOrWhiteSpace(query.PageSize))
            .WithMessage("The page size must be a whole number.");
    }
}

/// <summary>
/// Spec 2026-12-16. En orden: tenant, permiso y módulo (403, nunca 404); la forma (422); los filtros contra lo que declaran los
/// Proveedores de facturación (422). Sin curl ni respuesta en la lista: ver <see cref="InvoicingCallFailureSummaryDto"/>.
/// </summary>
public sealed class ListInvoicingCallFailuresHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IInvoicingCallFailureRepository repository,
    IValidator<ListInvoicingCallFailuresQuery> validator,
    IEnumerable<IInvoicingProvider> providers,
    InvoiceDtoReader reader) : IQueryHandler<ListInvoicingCallFailuresQuery, InvoicingCallFailurePageDto>
{
    public async Task<InvoicingCallFailurePageDto> HandleAsync(
        ListInvoicingCallFailuresQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await InvoicingAuthorization.EnsureAsync(
            executionContext, tenantModules, access, query.TenantId, InvoicingPermissions.CallsRead, cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);
        var filters = InvoicingCallFailureFilters.Resolve(providers, query.Provider, query.Operation);

        var page = InvoicingPaging.NormalizePage(Int(query.Page) ?? 1);
        var pageSize = InvoicingPaging.NormalizePageSize(Int(query.PageSize) ?? 0);
        var (items, total) = await repository.SearchAsync(
            query.TenantId, filters.ProviderKey, filters.Operation, Int(query.Status), Date(query.From), Date(query.To), page, pageSize,
            cancellationToken);
        return new InvoicingCallFailurePageDto(
            [.. items.Select(item => InvoicingCallFailureSummaryDto.From(item, reader))], total, page, pageSize);
    }

    private static int? Int(string? value) => InvoicingPaging.TryInt(value, out var parsed) ? parsed : null;

    private static DateTimeOffset? Date(string? value) => InvoicingPaging.TryDate(value, out var parsed) ? parsed : null;
}
