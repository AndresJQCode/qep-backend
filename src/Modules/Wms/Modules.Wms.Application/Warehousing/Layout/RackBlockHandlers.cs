using BuildingBlocks.Application;
using FluentValidation;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary><c>POST …/layout/racks/preview</c>: no escribe. Es una consulta (<c>IQuery</c>) aunque la ruta sea <c>POST</c>, porque lleva un cuerpo.</summary>
public sealed record PreviewRackBlockQuery(Guid TenantId, Guid WarehouseId, RackBlockRequest Request) : IQuery<RackBlockPreviewDto>;

/// <summary><c>POST …/layout/racks</c> (ruta IK): crea el árbol <c>Aisle</c> › <c>Rack</c> › <c>Level</c> › <c>Bin</c> y su geometría en una transacción.</summary>
public sealed record GenerateRackBlockCommand(Guid TenantId, Guid WarehouseId, RackBlockRequest Request) : ICommand<LayoutDto>;

/// <summary>
/// El validador de los dos: la vista previa y la generación aplican las mismas reglas (spec 2026-12-06 §2.4), sin repetirlas. Claves de
/// <c>errors</c> planas, las de las propiedades del cuerpo: <c>ZoneId</c>, <c>AisleCode</c>, <c>RacksPerSide</c>, <c>Sides</c> (distinto de 1 y 2),
/// <c>BaysPerRack</c>, <c>Levels</c>, <c>PositionsPerLevel</c>, <c>BayWidthM</c>, <c>DepthM</c>, <c>LevelHeightM</c>, <c>AisleWidthM</c>, <c>Origin</c>,
/// <c>Origin.X</c>, <c>Origin.Z</c>, <c>RotationDeg</c>, <c>Role</c>, <c>StorageClasses[i]</c>, <c>Capacity.*</c> y <c>CodePattern</c> (token desconocido o llave sin
/// cerrar). El tope de ubicaciones y los conflictos no son del validador: viajan por <c>RackBlockPlan</c>.
/// </summary>
public sealed class RackBlockRequestValidator : AbstractValidator<RackBlockRequest>
{
    public RackBlockRequestValidator()
    {
        RuleFor(request => request.ZoneId).NotEmpty();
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
            .Must(pattern => RackBlockCodePattern.TryParse(pattern, out _))
            .WithMessage("El patrón sólo admite {aisle}, {side}, {rack}, {bay}, {level} y {position}, con cada llave cerrada.");
    }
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
            new LocationId(request.ZoneId),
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
            request.CodePattern);
    }
}
