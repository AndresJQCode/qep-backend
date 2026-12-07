using System.Globalization;
using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary><c>POST …/layout/racks/preview</c>: no escribe. Es una consulta (<c>IQuery</c>) aunque la ruta sea <c>POST</c>, porque lleva un cuerpo.</summary>
public sealed record PreviewRackBlockQuery(Guid TenantId, Guid WarehouseId, RackBlockRequest Request) : IQuery<RackBlockPreviewDto>;

/// <summary><c>POST …/layout/racks</c> (ruta IK): crea el árbol <c>Aisle</c> › <c>Rack</c> › <c>Level</c> › <c>Bin</c> (y la <c>Zone</c> encima, con
/// <c>newZone</c>) y su geometría en una transacción.</summary>
public sealed record GenerateRackBlockCommand(Guid TenantId, Guid WarehouseId, RackBlockRequest Request) : ICommand<LayoutDto>;

/// <summary>
/// El validador de los dos: la vista previa y la generación aplican las mismas reglas (spec 2026-12-06 §2.4), sin repetirlas. Claves de
/// <c>errors</c> planas, las de las propiedades del cuerpo: <c>ZoneId</c> (falta la zona o es vacía), <c>NewZone</c> (viene junto con
/// <c>zoneId</c>), <c>NewZone.Code</c>, <c>AisleCode</c>, <c>RacksPerSide</c>, <c>Sides</c> (distinto de 1 y 2),
/// <c>BaysPerRack</c>, <c>Levels</c>, <c>PositionsPerLevel</c>, <c>BayWidthM</c>, <c>DepthM</c>, <c>LevelHeightM</c>, <c>AisleWidthM</c>, <c>Origin</c>,
/// <c>Origin.X</c>, <c>Origin.Z</c>, <c>RotationDeg</c>, <c>Role</c>, <c>StorageClasses[i]</c>, <c>Capacity.*</c> y <c>CodePattern</c> (token desconocido o llave sin
/// cerrar). El tope de ubicaciones y los conflictos no son del validador: viajan por <c>RackBlockPlan</c>.
/// </summary>
public sealed class RackBlockRequestValidator : AbstractValidator<RackBlockRequest>
{
    public RackBlockRequestValidator()
    {
        When(request => request.ZoneId is null && request.NewZone is null, () =>
            RuleFor(request => request.ZoneId).NotNull().WithMessage("Elige una zona existente o escribe el código de una nueva."));
        // Sobre el valor y no sobre el Guid?: NotEmpty en un anulable sólo mira el nulo y deja pasar el id vacío.
        When(request => request.ZoneId is not null, () =>
            RuleFor(request => request.ZoneId!.Value).NotEmpty().OverridePropertyName(nameof(RackBlockRequest.ZoneId)));
        When(request => request.NewZone is not null, () =>
        {
            RuleFor(request => request.NewZone)
                .Must((request, _) => request.ZoneId is null)
                .WithMessage("Elige una zona existente o crea una nueva, no las dos.");
            RuleFor(request => request.NewZone!.Code)
                .Must(code => !string.IsNullOrWhiteSpace(code) && code.Trim().Length <= LocationCodes.MaxLength)
                .WithMessage($"El código de la zona es obligatorio y tiene como máximo {LocationCodes.MaxLength} caracteres.");
        });
        RuleFor(request => request.AisleCode)
            .Must(code => !string.IsNullOrWhiteSpace(code) && code.Trim().Length <= LocationCodes.MaxLength)
            .WithMessage($"El código del pasillo es obligatorio y tiene como máximo {LocationCodes.MaxLength} caracteres.");

        RuleFor(request => request.RacksPerSide).GreaterThanOrEqualTo(1);
        RuleFor(request => request.Sides).Must(sides => sides is 1 or 2).WithMessage("Un pasillo tiene uno o dos lados.");
        RuleFor(request => request.BaysPerRack).GreaterThanOrEqualTo(1);
        RuleFor(request => request.Levels).GreaterThanOrEqualTo(1);
        RuleFor(request => request.PositionsPerLevel).GreaterThanOrEqualTo(1);

        RuleFor(request => request.BayWidthM).MustBeASize();
        RuleFor(request => request.DepthM).MustBeASize();
        RuleFor(request => request.LevelHeightM).MustBeASize();
        RuleFor(request => request.AisleWidthM).MustBeAGap();
        RuleFor(request => request.RotationDeg).MustBeADegreeTurn();

        RuleFor(request => request.Origin).NotNull().WithMessage("El bloque necesita su origen.");
        When(request => request.Origin is not null, () =>
        {
            RuleFor(request => request.Origin!.X).MustBeAPosition();
            RuleFor(request => request.Origin!.Z).MustBeAPosition();
        });

        RuleFor(request => request.Role)
            .Must(role => LocationRules.TryParse<LocationRole>(role, out _))
            .WithMessage($"Elige uno de: {string.Join(", ", Enum.GetNames<LocationRole>())}.");
        RuleForEach(request => request.StorageClasses).MustBeAStorageClass();

        When(request => request.Capacity is not null, () =>
        {
            RuleFor(request => request.Capacity!.MaxWeightKg).MustFitTheWeightColumn();
            RuleFor(request => request.Capacity!.MaxVolumeM3).MustFitTheVolumeColumn();
        });

        RuleFor(request => request.CodePattern)
            .MaximumLength(RackBlockCodePattern.MaxLength)
            .Must(pattern => RackBlockCodePattern.TryParse(pattern, out _))
            .WithMessage("El patrón sólo admite {aisle}, {side}, {rack}, {bay}, {level} y {position}, con cada llave cerrada.");
    }
}

/// <summary>
/// <c>POST …/layout/racks/preview</c> (spec 2026-12-06 §2.4): lo que la generación haría, sin escribir nada. Permiso → validador → bodega propia (ajena o
/// inexistente es 403, nunca 404) → bodega y plano <b>sin candado ni transacción</b>: es una lectura y la pantalla la repite mientras el usuario
/// mueve parámetros. Los conflictos (cruce, fuera del edificio, código tomado, demasiadas ubicaciones) viajan en <c>conflicts</c> con 200: la pantalla
/// necesita verlos todos a la vez. Sí son error la validación (422) y una zona que no es una <c>Zone</c> de la bodega (<c>wms.location.parent_invalid</c>).
/// </summary>
public sealed class PreviewRackBlockHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWarehouseLayoutRepository layouts,
    IValidator<RackBlockRequest> validator)
    : IQueryHandler<PreviewRackBlockQuery, RackBlockPreviewDto>
{
    public async Task<RackBlockPreviewDto> HandleAsync(PreviewRackBlockQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(
            executionContext, query.TenantId, WmsPermissions.WarehouseManage, warehouseId: query.WarehouseId, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(query.Request, cancellationToken);

        var warehouse = await warehouses.GetAsync(query.TenantId, new WarehouseId(query.WarehouseId), cancellationToken)
            ?? throw WmsAuthorization.Denied();
        var layout = await layouts.FindAsync(query.TenantId, query.WarehouseId, cancellationToken);

        var plan = RackBlockPlan.Create(RackBlockSpecs.From(query.Request));
        var conflicts = plan.Check(warehouse, layout);

        return new RackBlockPreviewDto(
            [.. plan.ElementsToCreate.Select(LayoutDtoMapper.ToDto)],
            plan.LocationCount,
            plan.BinCount,
            plan.SampleCodes(RackBlockPlan.SampleSize),
            [.. conflicts.Select(RackBlockConflicts.ToDto)]);
    }
}

/// <summary>
/// <c>POST …/layout/racks</c> (spec 2026-12-06 §2.4), ruta IK. Permiso → validador → transacción con el candado <c>warehouse-layout:{id}</c> → bodega y plano
/// → la <b>misma</b> comprobación de la vista previa: el primer conflicto se lanza como su excepción de dominio, así que nada queda a medias →
/// <c>Warehouse.AddLocation</c> por cada nodo en orden padre → hijo (las reglas del árbol y del código son del agregado) →
/// <c>WarehouseLayout.AddRacks</c> → <b>una</b> auditoría → recibo antes de guardar. La misma <c>Idempotency-Key</c> repite el recibo con 200 y no crea nada.
/// </summary>
public sealed class GenerateRackBlockHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWarehouseLayoutRepository layouts,
    IWmsUnitOfWork unitOfWork,
    IOperationReceipts receipts,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IValidator<RackBlockRequest> validator)
    : ICommandHandler<GenerateRackBlockCommand, LayoutDto>
{
    public async Task<LayoutDto> HandleAsync(GenerateRackBlockCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.WarehouseManage, warehouseId: command.WarehouseId, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync(LayoutLocks.Of(command.WarehouseId), cancellationToken);

        var warehouse = await warehouses.GetAsync(command.TenantId, new WarehouseId(command.WarehouseId), cancellationToken)
            ?? throw WmsAuthorization.Denied();
        var layout = await layouts.FindForUpdateAsync(command.TenantId, command.WarehouseId, cancellationToken);

        var plan = RackBlockPlan.Create(RackBlockSpecs.From(command.Request));
        var conflicts = plan.Check(warehouse, layout);
        if (conflicts.Count > 0)
        {
            throw conflicts[0].ToException();
        }

        // Sin plano la comprobación ya lanzó out_of_building: aquí siempre hay uno.
        var plane = layout ?? throw new InvalidOperationException("A rack block needs a layout; the plan check should have rejected it.");
        var now = clock.UtcNow;
        foreach (var node in plan.Nodes)
        {
            warehouse.AddLocation(
                node.Id,
                node.ParentId,
                node.Code,
                node.Kind,
                node.Role,
                node.AllowsStorage,
                node.AllowsPicking,
                node.Capacity,
                putawayPriority: 0,
                node.StorageClasses,
                now);
        }

        // Las ubicaciones primero, dentro de la transacción: la FK de layout_elements.location_id la creó la migración a mano y EF no la conoce, así
        // que no sabe que tiene que insertar las ubicaciones antes que los elementos.
        await unitOfWork.FlushAsync(cancellationToken);
        plane.AddRacks(plan.Elements, plan.ZoneElement, now);

        var bins = plan.Nodes.Where(node => node.Kind == LocationKind.Bin).ToList();
        var changes = new Dictionary<string, string?>
        {
            ["zoneId"] = plan.ZoneId.Value.ToString(),
            ["aisleId"] = plan.AisleId.Value.ToString(),
            ["aisleCode"] = plan.Aisle.Code,
            ["rackElementIds"] = string.Join(',', plan.Elements.Select(element => element.Id)),
            ["locationCount"] = plan.LocationCount.ToString(CultureInfo.InvariantCulture),
            ["firstCode"] = bins[0].Code,
            ["lastCode"] = bins[^1].Code,
        };
        // Sólo cuando el bloque crea su zona: con una existente la auditoría queda como siempre.
        if (plan.ZoneElement is { } zoneElement)
        {
            changes["zoneCode"] = zoneElement.Name;
            changes["zoneElementId"] = zoneElement.Id.ToString();
        }

        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            LayoutRacksGenerated,
            Resources.WarehouseLayout,
            command.WarehouseId.ToString(),
            changes,
            now);

        await unitOfWork.FlushAsync(cancellationToken);
        var dto = LayoutDtoMapper.ToDto(plane);
        receipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }
}

internal static class RackBlockConflicts
{
    /// <summary>Lo que la pantalla resalta: con un cruce, el elemento <b>existente</b> (el que se nombra); con lo demás, el del conflicto.</summary>
    public static RackBlockConflictDto ToDto(RackBlockConflict conflict) =>
        conflict.Code == WmsErrorCodes.LayoutOverlap
            ? new RackBlockConflictDto(conflict.Code, conflict.OtherElementId, conflict.OtherElementName, conflict.LocationCode)
            : new RackBlockConflictDto(conflict.Code, conflict.ElementId, conflict.ElementName, conflict.LocationCode);
}

/// <summary>Del cuerpo ya validado al plan puro del dominio. Aquí se parsea lo que el validador aceptó: el rol, las clases y el patrón.</summary>
internal static class RackBlockSpecs
{
    public static RackBlockSpec From(RackBlockRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var origin = request.Origin ?? throw new ArgumentException("The origin is required.", nameof(request));
        var capacity = request.Capacity is { } value
            ? LocationRules.Capacity(value.MaxWeightKg, value.MaxVolumeM3, value.MaxUnits)
            : LocationCapacity.None;

        return new RackBlockSpec(
            request.ZoneId is { } zoneId ? new LocationId(zoneId) : null,
            request.AisleCode ?? string.Empty,
            request.RacksPerSide,
            request.Sides,
            request.BaysPerRack,
            request.Levels,
            request.PositionsPerLevel,
            request.BayWidthM,
            request.DepthM,
            request.LevelHeightM,
            request.AisleWidthM,
            origin.X,
            origin.Z,
            request.RotationDeg,
            LocationRules.Parse<LocationRole>(request.Role ?? string.Empty),
            LocationRules.Classes(request.StorageClasses),
            capacity,
            request.CodePattern,
            request.NewZone?.Code);
    }
}
