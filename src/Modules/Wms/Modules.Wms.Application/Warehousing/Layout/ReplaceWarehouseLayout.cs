using System.Globalization;
using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

public sealed record ReplaceWarehouseLayoutCommand(
    Guid TenantId, Guid WarehouseId, long Version, LayoutBuildingRequest? Building, IReadOnlyList<LayoutElementRequest?> Elements)
    : ICommand<LayoutDto>
{
    public static ReplaceWarehouseLayoutCommand From(Guid tenantId, Guid warehouseId, ReplaceLayoutRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, warehouseId, request.Version, request.Building, request.Elements ?? []);
    }
}

/// <summary>
/// Spec 2026-12-06 §4: claves de <c>errors</c> <c>Version</c>, <c>Building</c> (ausente), <c>Building.WidthM</c>/<c>LengthM</c>/<c>HeightM</c> (no positiva o
/// que no cabe en <c>numeric(9,3)</c>) y, por elemento, <c>elements[i].id</c> (repetido), <c>kind</c> (no es <c>Rack</c>, <c>Zone</c>, <c>Dock</c> o <c>Station</c>),
/// <c>name</c> (vacío o de más de 80), <c>x</c>, <c>z</c>, <c>widthM</c>, <c>depthM</c>, <c>heightM</c>, <c>rotationDeg</c> (fuera de <c>[0, 360)</c>),
/// <c>locationId</c> (repetido, o ausente junto con <c>newLocation</c> en una mesa de trabajo nueva), <c>newLocation</c> (en otro tipo o junto con
/// <c>locationId</c>), <c>newLocation.code</c> (escrito pero en blanco o de más de 32; nulo o ausente lo asigna el backend, y el formato lo da el
/// dominio) y <c>newLocation.zoneId</c> (ausente). Que el id
/// sea de este plano y que la ubicación o la zona sirvan lo dice el handler, que es quien las lee.
/// </summary>
public sealed class ReplaceWarehouseLayoutValidator : AbstractValidator<ReplaceWarehouseLayoutCommand>
{
    public ReplaceWarehouseLayoutValidator()
    {
        RuleFor(command => command.Version).GreaterThanOrEqualTo(0);

        RuleFor(command => command.Building)
            .NotNull()
            .WithMessage("El plano necesita las medidas del edificio.");
        When(command => command.Building is not null, () =>
        {
            RuleFor(command => command.Building!.WidthM).MustBeASize();
            RuleFor(command => command.Building!.LengthM).MustBeASize();
            RuleFor(command => command.Building!.HeightM).MustBeASize();
        });

        RuleFor(command => command.Elements).Custom((items, context) =>
        {
            var ids = new HashSet<Guid>();
            var locations = new HashSet<Guid>();
            for (var index = 0; index < items.Count; index++)
            {
                var item = items[index];
                var prefix = $"elements[{index}]";
                if (item is null)
                {
                    context.AddFailure($"{prefix}.kind", "Cada elemento necesita tipo, nombre y medidas.");
                    continue;
                }

                if (item.Id is { } id && !ids.Add(id))
                {
                    context.AddFailure($"{prefix}.id", "El elemento está repetido.");
                }

                var knownKind = LocationRules.TryParse<LayoutElementKind>(item.Kind, out var kind);
                if (!knownKind)
                {
                    context.AddFailure($"{prefix}.kind", $"Elige uno de: {string.Join(", ", Enum.GetNames<LayoutElementKind>())}.");
                }

                var name = item.Name?.Trim() ?? string.Empty;
                if (name.Length is 0 or > LayoutElement.NameMaxLength)
                {
                    context.AddFailure($"{prefix}.name", $"El nombre va de 1 a {LayoutElement.NameMaxLength} caracteres.");
                }

                AddIf(context, !LayoutMeasureRules.IsPosition(item.X), $"{prefix}.x", LayoutMeasureRules.PositionMessage);
                AddIf(context, !LayoutMeasureRules.IsPosition(item.Z), $"{prefix}.z", LayoutMeasureRules.PositionMessage);
                AddIf(context, !LayoutMeasureRules.IsSize(item.WidthM), $"{prefix}.widthM", LayoutMeasureRules.SizeMessage);
                AddIf(context, !LayoutMeasureRules.IsSize(item.DepthM), $"{prefix}.depthM", LayoutMeasureRules.SizeMessage);
                AddIf(context, !LayoutMeasureRules.IsSize(item.HeightM), $"{prefix}.heightM", LayoutMeasureRules.SizeMessage);
                AddIf(context, !LayoutMeasureRules.IsDegreeTurn(item.RotationDeg), $"{prefix}.rotationDeg", LayoutMeasureRules.DegreeMessage);

                if (item.LocationId is { } location && !locations.Add(location))
                {
                    context.AddFailure($"{prefix}.locationId", "La ubicación ya está atada a otro elemento de este plano.");
                }

                var isStation = knownKind && kind == LayoutElementKind.Station;
                if (item.NewLocation is not { } newLocation)
                {
                    AddIf(
                        context,
                        isStation && item.Id is null && item.LocationId is null,
                        $"{prefix}.locationId",
                        "Elige la ubicación de empaque de la mesa o crea una nueva.");
                    continue;
                }

                AddIf(context, !isStation, $"{prefix}.newLocation", "Sólo una mesa de trabajo crea su ubicación.");
                AddIf(
                    context,
                    isStation && item.LocationId is not null,
                    $"{prefix}.newLocation",
                    "Elige una ubicación existente o crea una nueva, no las dos.");
                AddIf(
                    context,
                    newLocation.Code is not null
                        && (string.IsNullOrWhiteSpace(newLocation.Code) || newLocation.Code.Trim().Length > LocationCodes.MaxLength),
                    $"{prefix}.newLocation.code",
                    $"Si escribes el código, no puede estar en blanco ni pasar de {LocationCodes.MaxLength} caracteres.");
                AddIf(
                    context,
                    newLocation.ZoneId is null || newLocation.ZoneId == Guid.Empty,
                    $"{prefix}.newLocation.zoneId",
                    "Elige la zona de la que cuelga la ubicación.");
            }
        });
    }

    private static void AddIf(ValidationContext<ReplaceWarehouseLayoutCommand> context, bool failed, string key, string message)
    {
        if (failed)
        {
            context.AddFailure(key, message);
        }
    }
}

/// <summary>
/// <c>PUT /warehouses/{warehouseId}/layout</c> (spec 2026-12-06 §2.3): reemplaza la geometría del plano con <c>wms.warehouse.manage</c>. Mismo patrón que
/// el horario de turnos (<see cref="ReplaceWarehouseShiftsHandler"/>), el otro reemplazo versionado del módulo.
/// <list type="bullet">
/// <item>Permiso → bodega propia (ajena o inexistente es 403, nunca 404) → validador → transacción con el candado <c>warehouse-layout:{id}</c>, el
/// mismo de las tres escrituras del plano, y la <c>version</c> se compara bajo él (vieja, 412; <c>0</c> crea la fila).</item>
/// <item>Un <c>id</c> que no es de este plano, un cambio de <c>kind</c>, una ubicación que no es de esta bodega, es virtual o no corresponde al tipo del
/// elemento, y una zona de <c>newLocation</c> que no es una zona de esta bodega son 422 <c>validation.failed</c> con el campo del elemento.</item>
/// <item>Una mesa de trabajo con <c>newLocation</c> crea su bin de empaque en la misma transacción (<c>Warehouse.AddLocation</c>), antes que el plano,
/// y la auditoría lo nombra en <c>createdLocations</c>. Sin <c>code</c> toma el primer <c>MESA-NN</c> libre; un código repetido o mal escrito es 422 con
/// <c>elementIndex</c>, <c>elementId</c>, <c>elementName</c> y <c>locationCode</c>.</item>
/// <item>Una ubicación que pasa de un elemento a otro se suelta primero y se guarda sin confirmar
/// (<see cref="WarehouseLayout.ReleaseLocations"/>): el índice único <c>IX_layout_elements_location</c> puede chocar a mitad del guardado.</item>
/// <item>Repetir lo mismo es 200 sin subir la versión ni auditar. <b>Nunca edita ni borra una ubicación</b>: mover una estantería no cambia sus códigos ni sus ids.</item>
/// </list>
/// </summary>
public sealed class ReplaceWarehouseLayoutHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IWarehouseLayoutRepository layouts,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IValidator<ReplaceWarehouseLayoutCommand> validator)
    : ICommandHandler<ReplaceWarehouseLayoutCommand, LayoutDto>
{
    public async Task<LayoutDto> HandleAsync(ReplaceWarehouseLayoutCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.WarehouseManage, warehouseId: command.WarehouseId, ct: cancellationToken);
        await WmsWarehouseFilter.EnsureOwnedAsync(warehouses, command.TenantId, command.WarehouseId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync(LayoutLocks.Of(command.WarehouseId), cancellationToken);

        var layout = await layouts.FindForUpdateAsync(command.TenantId, command.WarehouseId, cancellationToken);
        WmsVersions.Ensure(layout?.Version ?? 0, command.Version);

        var requests = command.Elements.Select(element => element!).ToList();
        var warehouse = requests.Any(request => request.LocationId is not null || request.NewLocation is not null)
            ? await warehouses.GetAsync(command.TenantId, new WarehouseId(command.WarehouseId), cancellationToken) ?? throw WmsAuthorization.Denied()
            : null;
        var failures = FindFailures(layout, requests, warehouse);
        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }

        var building = new LayoutBuilding(command.Building!.WidthM, command.Building.LengthM, command.Building.HeightM);
        var now = clock.UtcNow;
        var created = warehouse is null ? [] : AddStationLocations(warehouse, requests, now);
        if (created.Count > 0)
        {
            // Las ubicaciones primero, dentro de la transacción: la FK de layout_elements.location_id la creó la migración a mano y EF no la
            // conoce, así que no sabe que tiene que insertar las ubicaciones antes que los elementos.
            await unitOfWork.FlushAsync(cancellationToken);
        }

        var drafts = requests.Select((request, index) => Draft(request, created.GetValueOrDefault(index))).ToList();
        var before = Describe(layout);

        bool changed;
        if (layout is null)
        {
            layout = WarehouseLayout.Create(command.TenantId, command.WarehouseId, building, drafts, now);
            layouts.Add(layout);
            changed = true;
        }
        else
        {
            if (layout.ReleaseLocations(drafts))
            {
                await unitOfWork.FlushAsync(cancellationToken);
            }

            changed = layout.Replace(building, drafts, now);
        }

        if (changed)
        {
            var after = Describe(layout);
            var changedFields = new Dictionary<string, string?>();
            if (before.Building != after.Building)
            {
                changedFields["building"] = after.Building;
            }

            if (before.Elements != after.Elements)
            {
                changedFields["elements"] = after.Elements;
            }

            // Sólo cuando el PUT crea ubicaciones: sin mesas nuevas la auditoría queda como siempre.
            if (created.Count > 0)
            {
                changedFields["createdLocations"] = string.Join(
                    "; ", created.OrderBy(pair => pair.Key).Select(pair => $"{pair.Value.Code} ({pair.Value.Id.Value})"));
            }

            auditRecorder.Record(
                command.TenantId,
                executionContext.SubjectId,
                WmsActorType.Human,
                LayoutUpdated,
                Resources.WarehouseLayout,
                command.WarehouseId.ToString(),
                changedFields,
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return LayoutDtoMapper.ToDto(layout);
    }

    /// <summary>Lo que sólo se sabe leyendo: ids que no son de este plano, tipos que cambian, y ubicaciones y zonas que no sirven.
    /// <paramref name="warehouse"/> es nulo sólo cuando ningún elemento trae <c>locationId</c> ni <c>newLocation</c>.</summary>
    private static List<ValidationFailure> FindFailures(WarehouseLayout? layout, List<LayoutElementRequest> requests, Warehouse? warehouse)
    {
        var failures = new List<ValidationFailure>();
        var known = layout?.Elements.ToDictionary(element => element.Id, element => element.Kind) ?? [];
        for (var index = 0; index < requests.Count; index++)
        {
            if (requests[index].Id is not { } id)
            {
                continue;
            }

            if (!known.TryGetValue(id, out var kind))
            {
                failures.Add(new ValidationFailure($"elements[{index}].id", "El elemento no es de este plano."));
            }
            else if (LocationRules.Parse<LayoutElementKind>(requests[index].Kind!) != kind)
            {
                failures.Add(new ValidationFailure($"elements[{index}].kind", "Un elemento conserva su tipo: crea uno nuevo en vez de cambiarlo."));
            }
        }

        if (warehouse is null)
        {
            return failures;
        }

        for (var index = 0; index < requests.Count; index++)
        {
            if (requests[index].LocationId is { } locationId)
            {
                var location = warehouse.FindLocation(new LocationId(locationId));
                if (location is null
                    || !LayoutElementLocations.Accepts(
                        LocationRules.Parse<LayoutElementKind>(requests[index].Kind!), location.Kind, location.Role, location.IsVirtual))
                {
                    failures.Add(new ValidationFailure(
                        $"elements[{index}].locationId",
                        "La ubicación debe ser de esta bodega, no virtual, y la que pide el elemento: para una mesa de trabajo, un bin de empaque."));
                }
            }

            if (requests[index].NewLocation is { } newLocation
                && warehouse.FindLocation(new LocationId(newLocation.ZoneId!.Value)) is not { IsVirtual: false, Kind: LocationKind.Zone })
            {
                failures.Add(new ValidationFailure($"elements[{index}].newLocation.zoneId", "Elige una zona de esta bodega."));
            }
        }

        return failures;
    }

    /// <summary>
    /// Crea, en el orden de los elementos, el bin de empaque de cada mesa de trabajo nueva, sin banderas ni capacidad. Sin código, la bodega
    /// da el primero libre (<see cref="Warehouse.NextStationLocationCode"/>). El formato del código, que no esté repetido (tampoco dentro del
    /// mismo <c>PUT</c>) y el árbol son reglas del agregado: si lanza, la transacción se deshace. A los dos errores de código se les suma qué
    /// mesa fue (<see cref="LayoutStationLocationCodeException"/>): la posición en <c>elements</c> es de la petición, no del agregado.
    /// </summary>
    private static Dictionary<int, Location> AddStationLocations(Warehouse warehouse, List<LayoutElementRequest> requests, DateTimeOffset now)
    {
        var created = new Dictionary<int, Location>();
        for (var index = 0; index < requests.Count; index++)
        {
            if (requests[index].NewLocation is not { } newLocation)
            {
                continue;
            }

            var code = newLocation.Code ?? warehouse.NextStationLocationCode();
            try
            {
                created[index] = warehouse.AddLocation(
                    LocationId.New(),
                    new LocationId(newLocation.ZoneId!.Value),
                    code,
                    LocationKind.Bin,
                    LocationRole.Packing,
                    allowsStorage: false,
                    allowsPicking: false,
                    LocationCapacity.None,
                    putawayPriority: 0,
                    [],
                    now);
            }
            catch (WmsDomainException exception)
                when (exception.Code is WmsErrorCodes.LocationCodeTaken or WmsErrorCodes.LocationCodeInvalid)
            {
                throw new LayoutStationLocationCodeException(
                    exception.Code, index, requests[index].Id, requests[index].Name!.Trim(), code, exception);
            }
        }

        return created;
    }

    private static LayoutElementDraft Draft(LayoutElementRequest request, Location? created) =>
        new(
            request.Id,
            LocationRules.Parse<LayoutElementKind>(request.Kind!),
            created?.Id.Value ?? request.LocationId,
            request.Name ?? string.Empty,
            request.X,
            request.Z,
            request.WidthM,
            request.DepthM,
            request.HeightM,
            request.RotationDeg);

    /// <summary>La foto que va a la auditoría: el edificio y los elementos en texto legible (tipo, nombre, posición, medidas y giro).</summary>
    private static (string Building, string Elements) Describe(WarehouseLayout? layout)
    {
        if (layout is null)
        {
            return (string.Empty, string.Empty);
        }

        static string Number(decimal value) => value.ToString("0.###", CultureInfo.InvariantCulture);

        return (
            $"{Number(layout.WidthM)}×{Number(layout.LengthM)}×{Number(layout.HeightM)} m",
            string.Join(
                "; ",
                layout.Elements
                    .OrderBy(element => element.Name, StringComparer.Ordinal)
                    .ThenBy(element => element.Id)
                    .Select(element =>
                        $"{element.Kind} {element.Name} en ({Number(element.XM)}, {Number(element.ZM)}) "
                        + $"{Number(element.WidthM)}×{Number(element.DepthM)}×{Number(element.HeightM)} m, {Number(element.RotationDeg)}°")));
    }
}

/// <summary>El candado de las tres escrituras del plano de una bodega: la misma clave en todas, o se pisarían entre sí (spec 2026-12-06 §2.3).</summary>
internal static class LayoutLocks
{
    public static string Of(Guid warehouseId) => $"warehouse-layout:{warehouseId:N}";
}

/// <summary>Las medidas que se guardan en <c>numeric(9,3)</c> y el giro de <c>numeric(6,2)</c>: lo que cabe en la columna, una sola vez para el
/// <c>PUT</c> y para el generador.</summary>
internal static class LayoutMeasureRules
{
    public static readonly string SizeMessage = $"La medida va de {LayoutGeometry.MinSizeM} a {LayoutGeometry.MaxMeters} metros.";
    public static readonly string PositionMessage = $"La medida no puede pasar de {LayoutGeometry.MaxMeters} metros.";
    public static readonly string GapMessage = $"La medida va de 0 a {LayoutGeometry.MaxMeters} metros.";
    public const string DegreeMessage = "El giro va de 0 a menos de 360 grados.";

    /// <summary>Una medida positiva (al menos un milímetro) que cabe en la columna.</summary>
    public static bool IsSize(decimal value) => value is >= LayoutGeometry.MinSizeM and <= LayoutGeometry.MaxMeters;

    /// <summary>Una coordenada: puede ser negativa (el dominio la rechaza por fuera del edificio), pero cabe en la columna.</summary>
    public static bool IsPosition(decimal value) => Math.Abs(value) <= LayoutGeometry.MaxMeters;

    /// <summary>Una separación que puede ser cero.</summary>
    public static bool IsGap(decimal value) => value is >= 0m and <= LayoutGeometry.MaxMeters;

    public static bool IsDegreeTurn(decimal value) => value is >= 0m and < 360m;

    public static IRuleBuilderOptions<T, decimal> MustBeASize<T>(this IRuleBuilder<T, decimal> rule) =>
        rule.Must(IsSize).WithMessage(SizeMessage);

    public static IRuleBuilderOptions<T, decimal> MustBeAPosition<T>(this IRuleBuilder<T, decimal> rule) =>
        rule.Must(IsPosition).WithMessage(PositionMessage);

    public static IRuleBuilderOptions<T, decimal> MustBeAGap<T>(this IRuleBuilder<T, decimal> rule) =>
        rule.Must(IsGap).WithMessage(GapMessage);

    public static IRuleBuilderOptions<T, decimal> MustBeADegreeTurn<T>(this IRuleBuilder<T, decimal> rule) =>
        rule.Must(IsDegreeTurn).WithMessage(DegreeMessage);
}
