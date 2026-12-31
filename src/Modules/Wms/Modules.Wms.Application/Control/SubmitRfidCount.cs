using BuildingBlocks.Application;
using FluentValidation;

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

    // La columna es numeric(18,6): una cantidad mayor desbordaría en la base.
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
            .ChildRules(item => item.RuleFor(value => value!.Quantity).NotNull().InclusiveBetween(0m, QuantityLimit))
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
