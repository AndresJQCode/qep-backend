using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

/// <summary><c>Cursor</c> nulo arranca desde la consulta más reciente.</summary>
public sealed record ListIntelligenceAiLogQuery(Guid TenantId, Guid WarehouseId, string? Cursor) : IQuery<IntelligenceAiLogPage>
{
    public const int PageSize = 50;
}

/// <summary>El cursor es el del libro (<see cref="MovementCursor"/>): misma llave, instante e id.</summary>
public sealed class ListIntelligenceAiLogValidator : AbstractValidator<ListIntelligenceAiLogQuery>
{
    public ListIntelligenceAiLogValidator()
    {
        RuleFor(query => query.Cursor)
            .Must(value => MovementCursor.TryDecode(value, out _)).When(query => query.Cursor is not null)
            .WithMessage("El cursor no es de esta lista.");
    }
}

/// <summary>
/// <c>GET /warehouses/{warehouseId}/intelligence/ai-log</c> (spec 2026-12-07 de la IA §6.8). Orden: permiso → bodega del tenant (403)
/// → validador → página de 50, del más reciente al más viejo, con el nombre de cada persona en una sola lectura.
/// </summary>
public sealed class ListIntelligenceAiLogHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IIntelligenceAiRequestRepository requests,
    IWmsMemberDirectory members,
    IValidator<ListIntelligenceAiLogQuery> validator)
    : IQueryHandler<ListIntelligenceAiLogQuery, IntelligenceAiLogPage>
{
    public async Task<IntelligenceAiLogPage> HandleAsync(ListIntelligenceAiLogQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.IntelligenceRead, warehouseId: query.WarehouseId, ct: cancellationToken);
        await EquipmentRules.EnsureWarehouseAsync(warehouses, query.TenantId, query.WarehouseId, cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        var after = query.Cursor is not null && MovementCursor.TryDecode(query.Cursor, out var cursor)
            ? new IntelligenceAiCursor(cursor.OccurredAt, cursor.Id)
            : null;
        // Una de más dice si hay otra página.
        var rows = await requests.ListAsync(
            query.TenantId, query.WarehouseId, after, ListIntelligenceAiLogQuery.PageSize + 1, cancellationToken);
        var page = rows.Take(ListIntelligenceAiLogQuery.PageSize).ToList();
        var names = await members.FindNamesAsync(
            query.TenantId, [.. page.Select(row => row.MemberId).Distinct()], cancellationToken);

        var items = page.Select(row =>
        {
            var (lines, suggestion) = IntelligenceAiStoredAnswer.Read(row);
            return new IntelligenceAiLogEntryDto(
                row.Id,
                row.Kind.ToString(),
                row.Status.ToString(),
                row.MemberId,
                names.GetValueOrDefault(row.MemberId),
                row.CreatedAt,
                row.CompletedAt,
                row.Question,
                row.ProposalId,
                lines,
                suggestion,
                row.ErrorCode,
                row.Provider,
                row.Model);
        }).ToList();

        var next = rows.Count > page.Count
            ? MovementCursor.Encode(new MovementCursor(page[^1].CreatedAt, page[^1].Id))
            : null;
        return new IntelligenceAiLogPage(items, next);
    }
}
