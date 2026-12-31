using System.Globalization;
using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

public sealed record AssignRfidTagsCommand(Guid TenantId, Guid VariantId, IReadOnlyList<string> Epcs, bool Reassign)
    : ICommand<RfidTagAssignmentDto>
{
    public static AssignRfidTagsCommand From(Guid tenantId, AssignRfidTagsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, request.VariantId, request.Epcs ?? [], request.Reassign);
    }
}

public sealed class AssignRfidTagsValidator : AbstractValidator<AssignRfidTagsCommand>
{
    public AssignRfidTagsValidator()
    {
        RuleFor(command => command.Epcs).EpcCount();
        RuleForEach(command => command.Epcs).EpcFormat().When(command => RfidEpcRules.HasValidCount(command.Epcs));
    }
}

/// <summary>
/// Asocia etiquetas RFID a una variante (spec 967). Ruta IK, <c>wms.receipt.perform</c>. Lee bajo <see cref="RfidTagLock"/>: la
/// etiqueta de otra variante sale en <c>conflicts</c> salvo que se pida reasignar, y la de una variante que ya no está en Catalog
/// cuenta como libre. No toca el ledger ni el stock.
/// </summary>
public sealed class AssignRfidTagsHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IValidator<AssignRfidTagsCommand> validator,
    WmsCaller caller,
    IWmsCatalogReader catalog,
    IRfidTagRepository tags,
    IWmsUnitOfWork unitOfWork,
    IOperationReceipts operationReceipts,
    IWmsAuditRecorder auditRecorder,
    IClock clock)
    : ICommandHandler<AssignRfidTagsCommand, RfidTagAssignmentDto>
{
    public async Task<RfidTagAssignmentDto> HandleAsync(AssignRfidTagsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.ReceiptPerform, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var member = await caller.RequireAsync(command.TenantId, cancellationToken);

        // Una variante inactiva se acepta: puede tener bultos en bodega, como en el perfil logístico.
        if ((await catalog.GetVariantsAsync(command.TenantId, [command.VariantId], cancellationToken))
            .All(found => found.VariantId != command.VariantId))
        {
            throw new WmsDomainException(WmsErrorCodes.ProfileVariantUnknown, "The variant does not exist in the catalog.");
        }

        var epcs = RfidEpc.Distinct(command.Epcs);

        // Catalog se consulta por otra conexión. Pedirla con el candado puesto obliga a quien lo tiene a competir por el pool del pod
        // con los que esperan el candado, y con muchos en espera se agota. Por eso las variantes ajenas se piden antes, con una lectura
        // sin candado; bajo el candado sólo se piden las que aparecieron entretanto. Reasignando no hacen falta.
        var others = new OtherVariants(catalog, command);
        if (!command.Reassign)
        {
            await others.LoadAsync(await tags.ListAsync(command.TenantId, epcs, cancellationToken), cancellationToken);
        }

        // S26: el await using deshace todo si SaveChangesAsync lanza OperationReplayedException (la perdedora de dos peticiones iguales).
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        // Primero el candado y después la lectura: quien llega segundo ve lo que la primera petición ya confirmó.
        await unitOfWork.LockAsync(RfidTagLock.KeyFor(command.TenantId), cancellationToken);
        var existing = (await tags.ListForUpdateAsync(command.TenantId, epcs, cancellationToken))
            .ToDictionary(tag => tag.Epc, StringComparer.Ordinal);
        if (!command.Reassign)
        {
            await others.LoadAsync(existing.Values, cancellationToken);
        }

        var now = clock.UtcNow;
        var added = new List<RfidTag>();
        var moved = new List<(Guid PreviousVariantId, string Epc)>();
        var conflicts = new List<RfidTagDto>();
        var unchanged = 0;
        foreach (var epc in epcs)
        {
            if (!existing.TryGetValue(epc, out var tag))
            {
                added.Add(RfidTag.Create(Guid.CreateVersion7(), command.TenantId, epc, command.VariantId, member, now));
            }
            else if (tag.VariantId == command.VariantId)
            {
                unchanged++;
            }
            else if (others.Known.TryGetValue(tag.VariantId, out var other))
            {
                conflicts.Add(RfidTagDtoMapper.ToDto(tag, other));
            }
            else
            {
                moved.Add((tag.VariantId, tag.Epc));
                tag.ReassignTo(command.VariantId, member, now);
            }
        }

        tags.AddRange(added);
        if (added.Count > 0)
        {
            Audit(command, RfidTagAssigned, [.. added.Select(tag => tag.Epc)], previousVariantId: null, now);
        }

        foreach (var previous in moved.GroupBy(change => change.PreviousVariantId))
        {
            Audit(command, RfidTagReassigned, [.. previous.Select(change => change.Epc)], previous.Key, now);
        }

        var dto = new RfidTagAssignmentDto(added.Count + moved.Count, unchanged, conflicts);
        operationReceipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }

    private void Audit(
        AssignRfidTagsCommand command, string action, IReadOnlyList<string> epcs, Guid? previousVariantId, DateTimeOffset now)
    {
        var fields = new Dictionary<string, string?>
        {
            ["variantId"] = command.VariantId.ToString(),
            ["count"] = epcs.Count.ToString(CultureInfo.InvariantCulture),
            ["epcs"] = string.Join(',', epcs),
        };
        if (previousVariantId is { } previous)
        {
            fields["previousVariantId"] = previous.ToString();
        }

        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            action,
            Resources.RfidTag,
            command.VariantId.ToString(),
            fields,
            now);
    }

    /// <summary>Las variantes de las etiquetas RFID que son de otra variante y que Catalog todavía conoce. Cada id se pide una sola
    /// vez: el que ya se pidió y Catalog no conoce es de una etiqueta libre.</summary>
    private sealed class OtherVariants(IWmsCatalogReader catalog, AssignRfidTagsCommand command)
    {
        private readonly HashSet<Guid> _asked = [command.VariantId];

        public Dictionary<Guid, WmsVariantSnapshot> Known { get; } = [];

        public async Task LoadAsync(IEnumerable<RfidTag> tags, CancellationToken cancellationToken)
        {
            Guid[] missing = [.. tags.Select(tag => tag.VariantId).Where(_asked.Add)];
            if (missing.Length == 0)
            {
                return;
            }

            foreach (var variant in await catalog.GetVariantsAsync(command.TenantId, missing, cancellationToken))
            {
                Known[variant.VariantId] = variant;
            }
        }
    }
}
