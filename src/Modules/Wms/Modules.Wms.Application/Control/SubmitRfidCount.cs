using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

public sealed record SubmitRfidCountCommand(
    Guid TenantId,
    Guid WarehouseId,
    Guid LocationId,
    IReadOnlyList<string>? Epcs,
    IReadOnlyList<RfidCountQuantityRequest?> Quantities,
    DateTimeOffset? OccurredAt,
    string DeviceId) : ICommand<RfidCountDto>
{
    public static SubmitRfidCountCommand From(Guid tenantId, Guid warehouseId, SubmitRfidCountRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Epcs ausente se conserva nulo para que la atrape el validador; sin cantidades escritas es lo normal.
        return new(
            tenantId,
            warehouseId,
            request.LocationId,
            request.Epcs,
            request.Quantities ?? [],
            request.OccurredAt,
            request.DeviceId ?? string.Empty);
    }
}

/// <summary>La ventana de <c>OccurredAt</c> no se mira aquí: la aplica el handler con el código del ledger.</summary>
public sealed class SubmitRfidCountValidator : AbstractValidator<SubmitRfidCountCommand>
{
    /// <summary>Como las líneas de un ajuste.</summary>
    private const int MaxQuantities = 500;

    // La columna es numeric(18,6): desde este valor desborda en la base, así que queda fuera.
    private const decimal QuantityLimit = 1_000_000_000_000m;

    public SubmitRfidCountValidator()
    {
        RuleFor(command => command.Epcs).EpcCount(0, RfidEpcRules.MaxPerCount);
        RuleForEach(command => command.Epcs!)
            .EpcFormat()
            .When(command => RfidEpcRules.HasValidCount(command.Epcs, 0, RfidEpcRules.MaxPerCount));

        RuleFor(command => command.Quantities)
            .Must(quantities => quantities.Count <= MaxQuantities && HasNoRepeatedVariant(quantities))
            .WithMessage($"Up to {MaxQuantities} quantities are allowed, one per variant.");
        RuleForEach(command => command.Quantities)
            .NotNull()
            .ChildRules(item => item.RuleFor(value => value!.Quantity).NotNull().GreaterThanOrEqualTo(0m).LessThan(QuantityLimit))
            .When(command => command.Quantities.Count <= MaxQuantities);

        RuleFor(command => command.OccurredAt).NotNull();
        RuleFor(command => command.DeviceId).MustBeADeviceId();
    }

    private static bool HasNoRepeatedVariant(IReadOnlyList<RfidCountQuantityRequest?> quantities)
    {
        var seen = new HashSet<Guid>();
        return quantities.All(item => item is null || seen.Add(item.VariantId));
    }
}

/// <summary>
/// El conteo por RFID de una estantería (tarjeta 974): compara, propone un ajuste <c>CountVariance</c> por cada diferencia que cabe en
/// una sola clave de saldo (<see cref="CountVarianceProposer"/>; el stock no se mueve hasta que otra persona lo apruebe y contabilice)
/// y guarda el conteo, todo en una transacción. Lee dos veces: la primera, sin candado, valida las cantidades y trae de Catalog las
/// variantes; la segunda, bajo <see cref="RfidCountLock"/>, es la única que decide. Con el candado puesto no abre otra conexión. Ruta IK.
/// </summary>
public sealed class SubmitRfidCountHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IValidator<SubmitRfidCountCommand> validator,
    WmsCaller caller,
    IWarehouseRepository warehouses,
    WmsNumberingDay numberingDay,
    RfidCountReader reader,
    IWmsUnitOfWork unitOfWork,
    IIncidentRepository incidents,
    CountVarianceProposer proposer,
    IRfidCountRepository rfidCounts,
    IOperationReceipts operationReceipts,
    IClock clock)
    : ICommandHandler<SubmitRfidCountCommand, RfidCountDto>
{
    public async Task<RfidCountDto> HandleAsync(SubmitRfidCountCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.CountPerform, warehouseId: command.WarehouseId, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var member = await caller.RequireAsync(command.TenantId, cancellationToken);
        var now = clock.UtcNow;
        var occurredAt = command.OccurredAt!.Value;
        LedgerEntryRules.EnsureOccurredAtInWindow(occurredAt, now);

        var scope = await RfidCountRack.ResolveAsync(
            warehouses, command.TenantId, command.WarehouseId, command.LocationId, cancellationToken);
        // El huso y Catalog se consultan por otra conexión. Pedirla con el candado puesto obliga a quien lo tiene a competir por el
        // pool del pod con los que esperan ese candado.
        var day = await numberingDay.OfAsync(command.TenantId, now, cancellationToken);
        RfidCountQuantity[] quantities =
            [.. command.Quantities.Select(item => new RfidCountQuantity(item!.VariantId, item.Quantity!.Value))];
        var variants = new RfidCountVariants();
        Task<RfidCountReading> ReadAsync() => reader.ReadAsync(
            command.TenantId, scope.LocationIds, command.Epcs!, quantities, variants, cancellationToken);
        await ReadAsync();

        // S26: el await using deshace todo si SaveChangesAsync lanza OperationReplayedException (la perdedora de dos peticiones iguales).
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        // Primero el candado y después la lectura: quien llega segundo ve lo que la primera petición ya confirmó.
        await unitOfWork.LockAsync(RfidCountLock.KeyFor(command.TenantId, scope.Rack.Id.Value), cancellationToken);
        var reading = await ReadAsync();

        var countId = Guid.CreateVersion7();
        var adjustments = await AdjustAsync(command, scope, reading, countId, member, day, occurredAt, now, cancellationToken);
        rfidCounts.Add(RfidCount.Create(
            countId,
            command.TenantId,
            scope.Warehouse.Id,
            scope.Rack.Id,
            member,
            command.DeviceId,
            occurredAt,
            now,
            reading.UnknownTags,
            [
                .. reading.Products.Select(product => RfidCountLine.Create(
                    product.Result,
                    adjustments.TryGetValue(product.Variant.VariantId, out var adjustment) ? adjustment.Id : null)),
            ]));

        var dto = RfidCountDtoMapper.ToDto(
            reading, adjustments.ToDictionary(entry => entry.Key, entry => entry.Value.Number));
        operationReceipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }

    // Un ajuste por producto: la frescura y la aprobación siguen una CountVariance por ajuste, con su clave y lo que esperaba. Si ya hay
    // una abierta con la misma clave y las mismas cantidades es la misma diferencia, y se reutiliza su ajuste.
    private async Task<Dictionary<Guid, (Guid Id, string Number)>> AdjustAsync(
        SubmitRfidCountCommand command,
        RfidCountRackScope scope,
        RfidCountReading reading,
        Guid countId,
        Guid member,
        DateOnly day,
        DateTimeOffset occurredAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var adjustments = new Dictionary<Guid, (Guid Id, string Number)>();
        var adjustable = reading.Products.Where(product => product.Result.AdjustableKey is not null).ToList();
        if (adjustable.Count == 0)
        {
            return adjustments;
        }

        var open = await incidents.ListOpenCountVariancesAsync(
            command.TenantId, [.. adjustable.Select(product => product.Variant.VariantId)], cancellationToken);
        var pending = new List<RfidCountResult>();
        foreach (var result in adjustable.Select(product => product.Result))
        {
            // La de un ajuste que ya salió de la ventana del ledger no se reutiliza: nadie lo podría contabilizar.
            var same = open.FirstOrDefault(variance => variance.Key == result.AdjustableKey
                && variance.ExpectedQty == result.ExpectedQty
                && variance.ActualQty == result.CountedQty
                && (variance.AdjustmentOccurredAt is not { } at || LedgerEntryRules.IsOccurredAtInWindow(at, now)));
            if (same is null)
            {
                pending.Add(result);
            }
            else
            {
                adjustments[result.VariantId] = (same.AdjustmentId, same.AdjustmentNumber);
            }
        }

        var name = $"Conteo por RFID de {scope.Rack.Code}";
        var source = new Dictionary<string, string?>
        {
            ["source"] = "rfid_count",
            ["rfidCountId"] = countId.ToString(),
            ["rackCode"] = scope.Rack.Code,
        };
        var proposed = await proposer.ProposeAsync(
            command.TenantId,
            day,
            [.. pending.Select(result => Draft(command, scope, result, name, source, member, occurredAt))],
            now,
            cancellationToken);
        for (var index = 0; index < pending.Count; index++)
        {
            var adjustment = proposed[index].Adjustment;
            adjustments[pending[index].VariantId] = (adjustment.Id, adjustment.Number);
        }

        return adjustments;
    }

    private static CountVarianceDraft Draft(
        SubmitRfidCountCommand command,
        RfidCountRackScope scope,
        RfidCountResult result,
        string name,
        IReadOnlyDictionary<string, string?> source,
        Guid member,
        DateTimeOffset occurredAt)
    {
        var key = result.AdjustableKey!.Value;
        var atDock = scope.Warehouse.IsReceiving(new LocationId(key.LocationId));
        // En el muelle la frescura suma los estados que un conteo ve juntos: los otros van en cero, porque una clave ajustable es la
        // única fila con existencias del producto en la estantería.
        var onHand = BlindCount.StatusesCountedWith(key.Status, atDock)
            .ToDictionary(status => status, status => status == key.Status ? result.ExpectedQty : 0m);

        return new CountVarianceDraft(
            scope.Warehouse.Id,
            key,
            onHand,
            atDock,
            result.CountedQty,
            name,
            name,
            null,
            null,
            member,
            command.DeviceId,
            // Sin OperationKey: es única por tenant en las novedades y un conteo deja varias. La repetición la cubre el recibo.
            null,
            occurredAt,
            source);
    }
}
