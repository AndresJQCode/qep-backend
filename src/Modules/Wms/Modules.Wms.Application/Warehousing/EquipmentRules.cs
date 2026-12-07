using System.Globalization;
using FluentValidation;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Los campos editables de un equipo, comunes al alta y a la edición: de ahí salen las reglas compartidas.</summary>
public interface IEquipmentFields
{
    string Code { get; }

    string Name { get; }

    Guid TypeId { get; }

    int Quantity { get; }

    decimal? MaxWeightKg { get; }

    decimal? MaxVolumeL { get; }

    decimal? LengthCm { get; }

    decimal? WidthCm { get; }

    decimal? HeightCm { get; }

    int? Compartments { get; }

    IReadOnlyList<string>? Restrictions { get; }

    IReadOnlyList<string>? PickingModes { get; }

    string Status { get; }

    EquipmentBasePositionDto? BasePosition { get; }
}

/// <summary>
/// Reglas de §8 del spec (S-10 a S-14). Cada tope superior es la precisión de su columna: sin él, un número que no cabe es 22003 y
/// 500. Lo que el dominio lanzaría como <see cref="ArgumentException"/> (500) se frena acá para que sea 422 con el campo.
/// </summary>
public abstract class EquipmentFieldsValidator<TCommand> : AbstractValidator<TCommand>
    where TCommand : IEquipmentFields
{
    private const decimal MaxCapacity = 999_999_999.999m; // numeric(12,3)
    private const decimal MaxSizeCm = 9_999_999.99m; // numeric(9,2)
    private const decimal MaxPositionM = 999_999.999m; // numeric(9,3)

    /// <summary>Postgres redondea al guardar: 359.999 en numeric(6,2) queda 360.00 y rompe el CHECK, 0.0001 en numeric(12,3) queda 0.000.
    /// Se rechaza todo valor con más decimales que la escala de su columna (precedente: <c>UpdateVariantProfile</c>).</summary>
    private static bool HasAtMostDecimals(decimal value, int scale) => decimal.Round(value, scale) == value;

    protected EquipmentFieldsValidator()
    {
        RuleFor(command => command.Code)
            .Must(EquipmentRules.IsAValidCode)
            .WithMessage($"The code is required, has at most {Equipment.CodeMaxLength} characters and only A-Z, 0-9, '.', '_' and '-'.");
        RuleFor(command => command.Name).MustBeAnEquipmentName();
        RuleFor(command => command.TypeId).NotEmpty();
        RuleFor(command => command.Quantity).InclusiveBetween(1, 9999);
        RuleFor(command => command.MaxWeightKg).GreaterThan(0).LessThanOrEqualTo(MaxCapacity).When(command => command.MaxWeightKg is not null);
        RuleFor(command => command.MaxWeightKg!.Value).Must(value => HasAtMostDecimals(value, 3)).WithMessage("At most 3 decimals.").When(command => command.MaxWeightKg is not null).OverridePropertyName("MaxWeightKg");
        RuleFor(command => command.MaxVolumeL).GreaterThan(0).LessThanOrEqualTo(MaxCapacity).When(command => command.MaxVolumeL is not null);
        RuleFor(command => command.MaxVolumeL!.Value).Must(value => HasAtMostDecimals(value, 3)).WithMessage("At most 3 decimals.").When(command => command.MaxVolumeL is not null).OverridePropertyName("MaxVolumeL");
        RuleFor(command => command.LengthCm).GreaterThan(0).LessThanOrEqualTo(MaxSizeCm).When(command => command.LengthCm is not null);
        RuleFor(command => command.LengthCm!.Value).Must(value => HasAtMostDecimals(value, 2)).WithMessage("At most 2 decimals.").When(command => command.LengthCm is not null).OverridePropertyName("LengthCm");
        RuleFor(command => command.WidthCm).GreaterThan(0).LessThanOrEqualTo(MaxSizeCm).When(command => command.WidthCm is not null);
        RuleFor(command => command.WidthCm!.Value).Must(value => HasAtMostDecimals(value, 2)).WithMessage("At most 2 decimals.").When(command => command.WidthCm is not null).OverridePropertyName("WidthCm");
        RuleFor(command => command.HeightCm).GreaterThan(0).LessThanOrEqualTo(MaxSizeCm).When(command => command.HeightCm is not null);
        RuleFor(command => command.HeightCm!.Value).Must(value => HasAtMostDecimals(value, 2)).WithMessage("At most 2 decimals.").When(command => command.HeightCm is not null).OverridePropertyName("HeightCm");
        RuleFor(command => command.Compartments).InclusiveBetween(1, 999).When(command => command.Compartments is not null);
        RuleForEach(command => command.Restrictions!).MustBeAnEnumName<TCommand, EquipmentRestriction>().When(command => command.Restrictions is not null);
        RuleForEach(command => command.PickingModes!).MustBeAnEnumName<TCommand, PickingMode>().When(command => command.PickingModes is not null);
        RuleFor(command => command.Status).MustBeAnEnumName<TCommand, EquipmentStatus>();
        RuleFor(command => command.BasePosition!).SetValidator(new BasePositionValidator()).When(command => command.BasePosition is not null);
    }

    private sealed class BasePositionValidator : AbstractValidator<EquipmentBasePositionDto>
    {
        public BasePositionValidator()
        {
            RuleFor(position => position.X).InclusiveBetween(0, MaxPositionM);
            RuleFor(position => position.X).Must(value => HasAtMostDecimals(value, 3)).WithMessage("At most 3 decimals.");
            RuleFor(position => position.Z).InclusiveBetween(0, MaxPositionM);
            RuleFor(position => position.Z).Must(value => HasAtMostDecimals(value, 3)).WithMessage("At most 3 decimals.");
            RuleFor(position => position.RotationDeg).GreaterThanOrEqualTo(0).LessThan(360);
            RuleFor(position => position.RotationDeg).Must(value => HasAtMostDecimals(value, 2)).WithMessage("At most 2 decimals.");
        }
    }
}

internal static class EquipmentRules
{
    public static bool IsAValidCode(string? code)
    {
        var normalized = (code ?? string.Empty).Trim().ToUpperInvariant();
        return normalized.Length is >= 1 and <= Equipment.CodeMaxLength
            && normalized.All(c => c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '_' or '-');
    }

    /// <summary>Una bodega ajena o inexistente es 403, nunca 404: el 404 confirmaría que el id existe en otro tenant. Misma semántica
    /// que <c>WmsWarehouseFilter.EnsureOwnedAsync</c>, pero con la consulta liviana, sin cargar el árbol de ubicaciones.</summary>
    public static async Task EnsureWarehouseAsync(IWarehouseRepository warehouses, Guid tenantId, Guid warehouseId, CancellationToken ct)
    {
        if (!await warehouses.ExistsAsync(tenantId, new WarehouseId(warehouseId), ct))
        {
            throw WmsAuthorization.Denied();
        }
    }

    /// <summary>La FK <c>type_id</c> no mira el tenant (igual que <c>task_lines.lot_id</c>), así que el tipo se busca acá: uno
    /// inexistente o de otro tenant es 422 <c>validation.failed</c> con <c>errors.TypeId</c> (S-18).</summary>
    public static async Task<EquipmentType> RequireTypeAsync(IEquipmentTypeRepository types, Guid tenantId, Guid typeId, CancellationToken ct) =>
        await types.FindAsync(tenantId, typeId, ct)
            ?? throw new ValidationException([new FluentValidation.Results.ValidationFailure("TypeId", "The equipment type does not exist.")]);

    public static IRuleBuilderOptions<T, string> MustBeAnEquipmentName<T>(this IRuleBuilder<T, string> rule) =>
        rule.Must(name => !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= Equipment.NameMaxLength)
            .WithMessage($"The name is required and has at most {Equipment.NameMaxLength} characters.");

    public static IReadOnlyList<TEnum> ParseAll<TEnum>(IReadOnlyList<string>? names)
        where TEnum : struct, Enum =>
        [.. (names ?? []).Select(LocationRules.Parse<TEnum>)];

    public static EquipmentBasePosition? ToDomain(EquipmentBasePositionDto? position) =>
        position is null ? null : new EquipmentBasePosition(position.X, position.Z, position.RotationDeg);

    public static EquipmentTypeDto ToDto(EquipmentType type, bool inUse) => new(type.Id, type.Name, type.IsSeed, inUse, type.Version);

    public static EquipmentDto ToDto(Equipment equipment, string typeName) =>
        new(
            equipment.Id,
            equipment.Code,
            equipment.Name,
            equipment.TypeId,
            typeName,
            equipment.Quantity,
            equipment.MaxWeightKg,
            equipment.MaxVolumeL,
            equipment.LengthCm,
            equipment.WidthCm,
            equipment.HeightCm,
            equipment.Compartments,
            [.. equipment.Restrictions.Select(restriction => restriction.ToString())],
            [.. equipment.PickingModes.Select(mode => mode.ToString())],
            equipment.Status.ToString(),
            equipment.BasePosition is { } position ? new EquipmentBasePositionDto(position.X, position.Z, position.RotationDeg) : null,
            equipment.Version);

    /// <summary>Los campos editables como texto, para auditar sólo los que cambiaron (el reporte pregunta «qué campo»).</summary>
    public static Dictionary<string, string?> Snapshot(Equipment equipment) => new()
    {
        ["typeId"] = equipment.TypeId.ToString(),
        ["code"] = equipment.Code,
        ["name"] = equipment.Name,
        ["quantity"] = equipment.Quantity.ToString(CultureInfo.InvariantCulture),
        ["maxWeightKg"] = equipment.MaxWeightKg?.ToString(CultureInfo.InvariantCulture),
        ["maxVolumeL"] = equipment.MaxVolumeL?.ToString(CultureInfo.InvariantCulture),
        ["lengthCm"] = equipment.LengthCm?.ToString(CultureInfo.InvariantCulture),
        ["widthCm"] = equipment.WidthCm?.ToString(CultureInfo.InvariantCulture),
        ["heightCm"] = equipment.HeightCm?.ToString(CultureInfo.InvariantCulture),
        ["compartments"] = equipment.Compartments?.ToString(CultureInfo.InvariantCulture),
        ["restrictions"] = string.Join(',', equipment.Restrictions),
        ["pickingModes"] = string.Join(',', equipment.PickingModes),
        ["status"] = equipment.Status.ToString(),
        ["basePosition"] = equipment.BasePosition is { } position
            ? string.Create(CultureInfo.InvariantCulture, $"{position.X},{position.Z},{position.RotationDeg}")
            : null,
    };

    public static Dictionary<string, string?> Diff(Dictionary<string, string?> before, Dictionary<string, string?> after) =>
        after.Where(field => before[field.Key] != field.Value).ToDictionary(field => field.Key, field => field.Value);
}
