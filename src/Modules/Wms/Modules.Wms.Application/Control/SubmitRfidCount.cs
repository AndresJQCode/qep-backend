using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

public sealed record SubmitRfidCountCommand(
    Guid TenantId,
    Guid WarehouseId,
    Guid LocationId,
    IReadOnlyList<string>? Epcs,
    IReadOnlyList<RfidCountQuantityRequest?> Quantities,
    DateTimeOffset? OccurredAt,
    string DeviceId,
    IReadOnlyList<RfidCountPlacementRequest?> Placements) : ICommand<RfidCountDto>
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
            request.DeviceId?.Trim() ?? string.Empty,
            request.Placements ?? []);
    }
}

/// <summary>La ventana de <c>OccurredAt</c> no se mira aquí: la aplica el handler con el código del ledger.</summary>
public sealed class SubmitRfidCountValidator : AbstractValidator<SubmitRfidCountCommand>
{
    /// <summary>Como las líneas de un ajuste.</summary>
    private const int MaxQuantities = 500;

    /// <summary>El tope de las cantidades: hay a lo sumo un slot por producto.</summary>
    private const int MaxPlacements = 500;

    // La columna es numeric(18,6): desde este valor desborda en la base, así que queda fuera.
    private const decimal QuantityLimit = 1_000_000_000_000m;

    public SubmitRfidCountValidator()
    {
        RuleFor(command => command.Epcs).EpcCount(0, RfidEpcRules.MaxPerCount);
        RuleForEach(command => command.Epcs!)
            .EpcFormat()
            .When(command => RfidEpcRules.HasValidCount(command.Epcs, 0, RfidEpcRules.MaxPerCount));

        RuleFor(command => command.Quantities)
            .Must(quantities => quantities.Count <= MaxQuantities && HasNoRepeatedVariant(quantities.Select(item => item?.VariantId)))
            .WithMessage($"Up to {MaxQuantities} quantities are allowed, one per variant.");
        RuleForEach(command => command.Quantities)
            .NotNull()
            .ChildRules(item => item.RuleFor(value => value!.Quantity).NotNull().GreaterThanOrEqualTo(0m).LessThan(QuantityLimit))
            .When(command => command.Quantities.Count <= MaxQuantities);

        RuleFor(command => command.Placements)
            .Must(placements => placements.Count <= MaxPlacements && HasNoRepeatedVariant(placements.Select(item => item?.VariantId)))
            .WithMessage($"Up to {MaxPlacements} placements are allowed, one per variant.");
        RuleForEach(command => command.Placements)
            .NotNull()
            .When(command => command.Placements.Count <= MaxPlacements);

        RuleFor(command => command.OccurredAt).NotNull();
        RuleFor(command => command.DeviceId).MustBeADeviceId();
    }

    // Un elemento nulo no cuenta: lo atrapa su propia regla.
    private static bool HasNoRepeatedVariant(IEnumerable<Guid?> variantIds)
    {
        var seen = new HashSet<Guid>();
        return variantIds.All(id => id is not { } value || seen.Add(value));
    }
}

/// <summary>
/// El conteo por RFID de una estantería (tarjetas 974 y 976): compara, propone un ajuste <c>CountVariance</c> por cada diferencia que cabe
/// en una sola clave de saldo (<see cref="CountVarianceProposer"/>; el stock no se mueve hasta que otra persona lo apruebe y
/// contabilice), abre un <c>Count</c> por slot de las que no caben (<see cref="RfidCountRules.SlotsToCount"/>), propone la entrada de un
/// producto no esperado con su slot (<c>placements</c>) y guarda el conteo, todo en una transacción. Lee dos veces: la primera, sin candado, valida las cantidades y trae de Catalog las
/// variantes; la segunda, bajo <see cref="RfidCountLock"/>, es la única que decide. Con el candado puesto no abre otra conexión, salvo
/// la de Catalog si entre las dos lecturas apareció una variante que no se había pedido. Ruta IK.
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
    TaskIncidentRecorder recorder,
    IOwnerRepository owners,
    IWmsProvisioner provisioner,
    IRfidCountRepository rfidCounts,
    IOperationReceipts operationReceipts,
    IClock clock)
    : ICommandHandler<SubmitRfidCountCommand, RfidCountDto>
{
    /// <summary>Tareas que un envío maneja como mucho, las que ya estaban abiertas y las nuevas: cada una es un candado de fila.</summary>
    private const int MaxCounts = 1_000;

    /// <summary>Tareas nuevas que un envío crea como mucho: una lectura vacía de una estantería grande no inunda el pool. Un producto puede
    /// salir <c>Differs</c> con <c>taskNumbers</c> incompleto o vacío; los envíos siguientes piden primero lo que hace más tiempo no se
    /// pide (<see cref="RfidCountRules.NextToCount"/>), así que llegan a todo aunque lo ya contado siga sin cuadrar.</summary>
    private const int MaxNewCounts = 200;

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
        RfidCountRack.EnsureSlots(scope, command.Placements.Select(item => item!.LocationId));
        // Lo que se ajuste de un producto no esperado es del dueño propio. Va antes de la transacción, como el huso.
        var self = await SelfAsync(command, cancellationToken);
        // El huso y Catalog se consultan por otra conexión. Pedirla con el candado puesto obliga a quien lo tiene a competir por el
        // pool del pod con los que esperan ese candado.
        var day = await numberingDay.OfAsync(command.TenantId, now, cancellationToken);
        RfidCountQuantity[] quantities =
            [.. command.Quantities.Select(item => new RfidCountQuantity(item!.VariantId, item.Quantity!.Value))];
        var variants = new RfidCountVariants();
        var slotOf = command.Placements.ToDictionary(item => item!.VariantId, item => item!.LocationId);
        Guid[] placed = [.. command.Placements.Select(item => item!.VariantId)];
        Task<RfidCountReading> ReadAsync() => reader.ReadAsync(
            command.TenantId, scope.LocationIds, command.Epcs!, quantities, placed, variants, cancellationToken);
        await ReadAsync();

        // S26: el await using deshace todo si SaveChangesAsync lanza OperationReplayedException (la perdedora de dos peticiones iguales).
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        // Primero el candado y después la lectura: quien llega segundo ve lo que la primera petición ya confirmó.
        await unitOfWork.LockAsync(RfidCountLock.KeyFor(command.TenantId, scope.Rack.Id.Value), cancellationToken);
        var reading = await ReadAsync();

        var submission = new Submission(command, scope, Guid.CreateVersion7(), member, day, occurredAt, now);
        var (differences, counts) = Split(scope, reading, slotOf, self);
        // Los count-key y los Count abiertos van antes que cualquier numeración (adj-seq, incident-seq, task-seq).
        var targets = await recorder.LockCountTargetsAsync(
            command.TenantId, scope.Warehouse, counts, MaxCounts, MaxNewCounts, cancellationToken);
        var adjustments = await AdjustAsync(submission, differences, cancellationToken);
        var countTasks = await recorder.OpenCountsAsync(
            command.TenantId,
            targets,
            TaskSourceType.RfidCount,
            submission.CountId,
            day,
            now,
            cancellationToken);
        rfidCounts.Add(RfidCount.Create(
            submission.CountId,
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
                    adjustments.TryGetValue(product.Variant.VariantId, out var adjustment) ? adjustment.Id : null,
                    // Un Count de varias líneas puede cubrir dos claves del producto.
                    [
                        .. countTasks
                            .Where(task => task.Target.VariantId == product.Variant.VariantId)
                            .Select(task => task.TaskId)
                            .Distinct(),
                    ])),
            ]));

        var dto = RfidCountDtoMapper.ToDto(
            reading,
            adjustments.ToDictionary(entry => entry.Key, entry => entry.Value.Number),
            countTasks.ToLookup(task => task.Target.VariantId, task => task.Number));
        operationReceipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }

    private async Task<Guid?> SelfAsync(SubmitRfidCountCommand command, CancellationToken cancellationToken)
    {
        if (command.Placements.Count == 0)
        {
            return null;
        }

        await provisioner.EnsureAsync(command.TenantId, cancellationToken);
        return (await owners.GetSelfAsync(command.TenantId, cancellationToken)).Id.Value;
    }

    // Lo que se propone como ajuste y lo que se manda a contar, en el orden de los productos. Un no esperado con su slot entra al dueño
    // propio, sin lote y Available; si el producto va por lote el ajuste no se podría contabilizar sin él, así que se cuenta el slot.
    private static (List<Difference> Differences, List<StockKey> Counts) Split(
        RfidCountRackScope scope, RfidCountReading reading, Dictionary<Guid, Guid> slotOf, Guid? self)
    {
        var differences = new List<Difference>();
        var counts = new List<StockKey>();
        foreach (var product in reading.Products)
        {
            var result = product.Result;
            if (result.AdjustableKey is { } adjustable)
            {
                differences.Add(new Difference(result.VariantId, adjustable, result.ExpectedQty, result.CountedQty));
            }

            counts.AddRange(RfidCountRules.SlotsToCount(
                result, product.Balances, location => scope.Warehouse.IsReceiving(new LocationId(location))));

            if (result is { Status: RfidCountStatus.Unexpected, CountedQty: > 0m }
                && self is { } owner
                && slotOf.TryGetValue(result.VariantId, out var slot))
            {
                var key = new StockKey(owner, slot, result.VariantId, null, StockStatus.Available);
                if (product.IsLotTracked)
                {
                    counts.Add(key);
                }
                else
                {
                    differences.Add(new Difference(result.VariantId, key, 0m, result.CountedQty));
                }
            }
        }

        return (differences, counts);
    }

    /// <summary>Lo que del envío acompaña a sus ajustes: quién, qué estantería, con qué id queda el conteo y cuándo.</summary>
    /// <param name="Day">El día de los números de ajuste y novedad.</param>
    private sealed record Submission(
        SubmitRfidCountCommand Command,
        RfidCountRackScope Scope,
        Guid CountId,
        Guid Member,
        DateOnly Day,
        DateTimeOffset OccurredAt,
        DateTimeOffset Now);

    /// <summary>Una diferencia que cabe en una sola clave de saldo, y por eso se propone como ajuste.</summary>
    private sealed record Difference(Guid VariantId, StockKey Key, decimal Expected, decimal Counted);

    // Un ajuste por producto: la frescura y la aprobación siguen una CountVariance por ajuste, con su clave y lo que esperaba. Si ya hay
    // una abierta con la misma clave y las mismas cantidades es la misma diferencia, y se reutiliza su ajuste.
    private async Task<Dictionary<Guid, (Guid Id, string Number)>> AdjustAsync(
        Submission submission, IReadOnlyList<Difference> differences, CancellationToken cancellationToken)
    {
        var adjustments = new Dictionary<Guid, (Guid Id, string Number)>();
        if (differences.Count == 0)
        {
            return adjustments;
        }

        var open = await incidents.ListOpenCountVariancesAsync(
            submission.Command.TenantId, [.. differences.Select(difference => difference.VariantId)], cancellationToken);
        var pending = new List<Difference>();
        foreach (var difference in differences)
        {
            // La de un ajuste que ya salió de la ventana del ledger no se reutiliza: nadie lo podría contabilizar.
            var same = open.FirstOrDefault(variance => variance.Key == difference.Key
                && variance.ExpectedQty == difference.Expected
                && variance.ActualQty == difference.Counted
                && (variance.AdjustmentOccurredAt is not { } at || LedgerEntryRules.IsOccurredAtInWindow(at, submission.Now)));
            if (same is null)
            {
                pending.Add(difference);
            }
            else
            {
                adjustments[difference.VariantId] = (same.AdjustmentId, same.AdjustmentNumber);
            }
        }

        var rackCode = submission.Scope.Rack.Code;
        var source = new Dictionary<string, string?>
        {
            ["source"] = "rfid_count",
            ["rfidCountId"] = submission.CountId.ToString(),
            ["rackCode"] = rackCode,
        };
        var proposed = await proposer.ProposeAsync(
            submission.Command.TenantId,
            submission.Day,
            [.. pending.Select(difference => Draft(submission, difference, source))],
            submission.Now,
            cancellationToken);
        for (var index = 0; index < pending.Count; index++)
        {
            var adjustment = proposed[index].Adjustment;
            adjustments[pending[index].VariantId] = (adjustment.Id, adjustment.Number);
        }

        return adjustments;
    }

    private static CountVarianceDraft Draft(
        Submission submission, Difference difference, IReadOnlyDictionary<string, string?> source)
    {
        var scope = submission.Scope;
        var name = $"Conteo por RFID de {scope.Rack.Code}";
        var key = difference.Key;
        var atDock = scope.Warehouse.IsReceiving(new LocationId(key.LocationId));
        // En el muelle la frescura suma los estados que un conteo ve juntos: los otros van en cero, porque una clave ajustable es la
        // única fila con existencias del producto en la estantería.
        var onHand = BlindCount.StatusesCountedWith(key.Status, atDock)
            .ToDictionary(status => status, status => status == key.Status ? difference.Expected : 0m);

        return new CountVarianceDraft(
            scope.Warehouse.Id,
            key,
            onHand,
            atDock,
            difference.Counted,
            name,
            name,
            null,
            null,
            submission.Member,
            submission.Command.DeviceId,
            // Sin OperationKey: es única por tenant en las novedades y un conteo deja varias. La repetición la cubre el recibo.
            null,
            submission.OccurredAt,
            source);
    }
}
