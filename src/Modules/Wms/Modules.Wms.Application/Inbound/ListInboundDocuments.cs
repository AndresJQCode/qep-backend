using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Inbound;

namespace Modules.Wms.Application;

public sealed record ListInboundDocumentsQuery(Guid TenantId, string? Status, Guid? WarehouseId, int Page, int PageSize)
    : IQuery<InboundDocumentPageDto>;

/// <summary>Un estado que no es un nombre exacto del enum es un 422 <c>validation.failed</c> con la clave del campo.</summary>
public sealed class ListInboundDocumentsValidator : AbstractValidator<ListInboundDocumentsQuery>
{
    public ListInboundDocumentsValidator() =>
        RuleFor(query => query.Status)
            .Must(status => Enum.GetNames<InboundDocumentStatus>().Contains(status, StringComparer.Ordinal))
            .When(query => !string.IsNullOrWhiteSpace(query.Status))
            .WithMessage($"The status must be one of: {string.Join(", ", Enum.GetNames<InboundDocumentStatus>())}.");
}

/// <summary>Los documentos de entrada, el más reciente primero. Con la recepción apagada la lista sale vacía (spec T3a §12 B1).</summary>
public sealed class ListInboundDocumentsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    ReceivingGate gate,
    IInboundDocumentRepository documents,
    IValidator<ListInboundDocumentsQuery> validator)
    : IQueryHandler<ListInboundDocumentsQuery, InboundDocumentPageDto>
{
    public async Task<InboundDocumentPageDto> HandleAsync(ListInboundDocumentsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.DocumentRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        var page = WmsPaging.NormalizePage(query.Page);
        var pageSize = WmsPaging.NormalizePageSize(query.PageSize);
        if (!await gate.IsEnabledAsync(query.TenantId, cancellationToken))
        {
            return new InboundDocumentPageDto([], page, pageSize, 0);
        }

        InboundDocumentStatus? status = string.IsNullOrWhiteSpace(query.Status) ? null : Enum.Parse<InboundDocumentStatus>(query.Status);
        var (items, total) = await documents.ListAsync(query.TenantId, status, query.WarehouseId, page, pageSize, cancellationToken);
        return new InboundDocumentPageDto(
            [.. items.Select(document => new InboundDocumentSummaryDto(
                document.Id,
                document.SourceNumber,
                document.SupplierName,
                document.WarehouseId,
                document.Status.ToString(),
                document.OpenedAt,
                document.Lines.Count,
                document.Version))],
            page,
            pageSize,
            total);
    }
}
