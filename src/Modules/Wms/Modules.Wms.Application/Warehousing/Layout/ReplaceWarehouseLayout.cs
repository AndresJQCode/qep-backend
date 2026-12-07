using BuildingBlocks.Application;
using FluentValidation;
using Modules.Wms.Domain.Warehousing;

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
/// que no cabe en <c>numeric(9,3)</c>) y, por elemento, <c>elements[i].id</c> (repetido), <c>kind</c> (no es <c>Rack</c>, <c>Zone</c> o <c>Dock</c>),
/// <c>name</c> (vacío o de más de 80), <c>x</c>, <c>z</c>, <c>widthM</c>, <c>depthM</c>, <c>heightM</c>, <c>rotationDeg</c> (fuera de <c>[0, 360)</c>) y
/// <c>locationId</c> (repetido). Que el id sea de este plano y que la ubicación sirva lo dice el handler, que es quien las lee.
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

                if (!LocationRules.TryParse<LayoutElementKind>(item.Kind, out _))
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
