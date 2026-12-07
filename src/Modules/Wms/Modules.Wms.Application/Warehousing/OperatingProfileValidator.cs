using FluentValidation;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>
/// La forma del perfil operativo (spec 2026-12-07 §5.2): rangos, largos y claves de catálogo, sin mirar la base. Las rutas son
/// camelCase y relativas al cuerpo, escritas a mano (<c>profile.operators[0].memberId</c>), como
/// <c>ReplaceWarehouseShiftsValidator</c>; los mensajes, en español con tuteo. <b>No</b> se llama con
/// <c>ValidateAndThrowAsync</c> (daría <c>validation.failed</c>): el handler llama <c>ValidateAsync</c> y, si falla, lanza
/// <c>WmsDomainException(wms.operating_profile.invalid)</c> con los errores agrupados por ruta. Los cortes repetidos y los objetivos
/// tienen su propio código (<see cref="OperatingProfileChecks"/>). Un campo ausente llega <c>null</c>: se nombra.
/// </summary>
public sealed class OperatingProfileValidator : AbstractValidator<SaveOperatingProfileVersionCommand>
{
    private const int MaxCutoffs = 24;
    private const int MaxEquipment = 500;
    private const int MaxOperators = 500;
    private const int MaxOperatorZones = 100;
    private const int MaxOperatorEquipmentTypes = 50;
    private const string Required = "Este dato es obligatorio.";

    public OperatingProfileValidator() =>
        RuleFor(command => command.Profile).Custom((profile, context) =>
        {
            if (profile is null)
            {
                context.AddFailure("profile", "El perfil es obligatorio.");
                return;
            }

            ValidateOverrides(profile.Overrides, context);
            ValidateCutoffs(profile, context);
            ValidateKinds(profile.PickFromLocationTypes, context);
            ValidateKey(profile.Allocation, OperatingProfileCatalog.Allocations, "profile.allocation", context);
            ValidateEquipment(profile.EquipmentIds, context);
            if (profile.Sorting is { } sorting)
            {
                ValidateSorting(sorting, context);
            }

            ValidateOperators(profile.Operators, context);
            ValidateRules(profile.Rules, context);
            ValidateKey(profile.SplitPolicy, OperatingProfileCatalog.SplitPolicies, "profile.splitPolicy", context);
            if (profile.Strategy is { } strategy)
            {
                ValidateStrategy(strategy, context);
            }
        });

    /// <summary>La estrategia elegida, igual para guardar, diagnosticar y simular. Los nombres van exactos (ordinal): un
    /// <c>Enum.TryParse</c> aceptaría «0» o mayúsculas distintas.</summary>
    private static void ValidateStrategy(OperatingProfileStrategyRequest strategy, ValidationContext<SaveOperatingProfileVersionCommand> context)
    {
        ValidateKey(strategy.Mode, OperatingProfileCatalog.PickingModes, "profile.strategy.mode", context);
        ValidateKey(strategy.Grouping, OperatingProfileCatalog.SimulationGroupings, "profile.strategy.grouping", context);
        ValidateKey(strategy.Route, OperatingProfileCatalog.SimulationRoutes, "profile.strategy.route", context);
        ValidateKey(strategy.Assignment, OperatingProfileCatalog.SimulationAssignments, "profile.strategy.assignment", context);

        if (strategy.Mode == nameof(PickingMode.SingleOrder))
        {
            if (strategy.GroupSize != 1)
            {
                context.AddFailure("profile.strategy.groupSize", "Pedido por pedido lleva grupos de 1.");
            }
        }
        else
        {
            CheckRange(strategy.GroupSize, 1, 100, "profile.strategy.groupSize", context);
        }

        if (!OperatingProfileStrategy.IsFingerprint(strategy.Fingerprint))
        {
            context.AddFailure("profile.strategy.fingerprint", "La huella no tiene la forma de una huella de QEP.");
        }
    }

    private static void ValidateOverrides(OperatingProfileOverridesRequest? overrides, ValidationContext<SaveOperatingProfileVersionCommand> context)
    {
        if (overrides is null)
        {
            return;
        }

        CheckDecimal(overrides.OrdersPerDay, 1_000_000m, 2, "profile.overrides.ordersPerDay", context);
        CheckDecimal(overrides.LinesPerOrder, 10_000m, 2, "profile.overrides.linesPerOrder", context);
        CheckDecimal(overrides.UnitsPerLine, 1_000_000m, 2, "profile.overrides.unitsPerLine", context);
        CheckDecimal(overrides.UrgentPercent, 100m, 1, "profile.overrides.urgentPercent", context);
        if (overrides.ProductsByClass is { } classes)
        {
            CheckRange(classes.A, 0, 1_000_000, "profile.overrides.productsByClass.a", context);
            CheckRange(classes.B, 0, 1_000_000, "profile.overrides.productsByClass.b", context);
            CheckRange(classes.C, 0, 1_000_000, "profile.overrides.productsByClass.c", context);
        }
    }

    private static void CheckDecimal(decimal? value, decimal max, int decimals, string path, ValidationContext<SaveOperatingProfileVersionCommand> context)
    {
        if (value is not { } number)
        {
            return;
        }

        if (number < 0 || number > max)
        {
            context.AddFailure(path, $"El valor va de 0 a {max:0}.");
        }
        else if (decimal.Round(number, decimals) != number)
        {
            context.AddFailure(path, decimals == 1 ? "Usa máximo 1 decimal." : $"Usa máximo {decimals} decimales.");
        }
    }

    private static void CheckRange(int? value, int min, int max, string path, ValidationContext<SaveOperatingProfileVersionCommand> context)
    {
        if (value is not { } number)
        {
            context.AddFailure(path, Required);
        }
        else if (number < min || number > max)
        {
            context.AddFailure(path, $"El valor va de {min} a {max}.");
        }
    }

    private static void ValidateCutoffs(OperatingProfileSettingsRequest profile, ValidationContext<SaveOperatingProfileVersionCommand> context)
    {
        if (profile.CutoffTimes is not { } cutoffs)
        {
            context.AddFailure("profile.cutoffTimes", Required);
        }
        else if (cutoffs.Count > MaxCutoffs)
        {
            context.AddFailure("profile.cutoffTimes", $"Hay como máximo {MaxCutoffs} horarios de corte.");
        }
        else
        {
            for (var index = 0; index < cutoffs.Count; index++)
            {
                if (!ShiftClock.TryParse(cutoffs[index], out _))
                {
                    context.AddFailure($"profile.cutoffTimes[{index}]", "La hora de corte va en formato HH:mm.");
                }
            }
        }

        CheckRange(profile.CutoffMarginMin, 0, 240, "profile.cutoffMarginMin", context);
        CheckRange(profile.MaxGroupWaitMin, 0, 240, "profile.maxGroupWaitMin", context);
    }

    private static void ValidateKinds(IReadOnlyList<string>? kinds, ValidationContext<SaveOperatingProfileVersionCommand> context)
    {
        if (kinds is null || kinds.Count == 0)
        {
            context.AddFailure("profile.pickFromLocationTypes", "Elige al menos un tipo de ubicación desde donde se recoge.");
            return;
        }

        for (var index = 0; index < kinds.Count; index++)
        {
            if (!OperatingProfileCatalog.PickLocationKinds.Contains(kinds[index]))
            {
                context.AddFailure($"profile.pickFromLocationTypes[{index}]", "Ese tipo de ubicación no se puede elegir.");
            }
        }
    }

    private static void ValidateKey(string? key, IReadOnlyList<string> catalog, string path, ValidationContext<SaveOperatingProfileVersionCommand> context)
    {
        if (key is null || !catalog.Contains(key))
        {
            context.AddFailure(path, "Elige una de las opciones de la lista.");
        }
    }

    private static void ValidateEquipment(IReadOnlyList<Guid>? equipmentIds, ValidationContext<SaveOperatingProfileVersionCommand> context)
    {
        if (equipmentIds is null)
        {
            context.AddFailure("profile.equipmentIds", Required);
        }
        else if (equipmentIds.Count > MaxEquipment)
        {
            context.AddFailure("profile.equipmentIds", $"Hay como máximo {MaxEquipment} equipos.");
        }
        else
        {
            CheckIds(equipmentIds, "profile.equipmentIds", "El equipo no es válido.", "El equipo está repetido.", context);
        }
    }

    /// <summary>Ids sin vacíos ni repetidos: el error cae en el índice del vacío o del segundo.</summary>
    private static void CheckIds(
        IReadOnlyList<Guid> ids, string path, string emptyMessage, string repeatedMessage, ValidationContext<SaveOperatingProfileVersionCommand> context)
    {
        var seen = new HashSet<Guid>();
        for (var index = 0; index < ids.Count; index++)
        {
            if (ids[index] == Guid.Empty)
            {
                context.AddFailure($"{path}[{index}]", emptyMessage);
            }
            else if (!seen.Add(ids[index]))
            {
                context.AddFailure($"{path}[{index}]", repeatedMessage);
            }
        }
    }

    private static void ValidateSorting(OperatingProfileSortingRequest sorting, ValidationContext<SaveOperatingProfileVersionCommand> context)
    {
        CheckRange(sorting.Positions, 1, 500, "profile.sorting.positions", context);
        CheckRange(sorting.SimultaneousGroups, 1, 50, "profile.sorting.simultaneousGroups", context);
        CheckRange(sorting.MaxOrdersPerGroup, 1, 100, "profile.sorting.maxOrdersPerGroup", context);
        ValidateKey(sorting.IdMethod, OperatingProfileCatalog.IdMethods, "profile.sorting.idMethod", context);
        CheckRange(sorting.Readers, 0, 100, "profile.sorting.readers", context);
        CheckRange(sorting.Staff, 0, 100, "profile.sorting.staff", context);
        CheckRange(sorting.UnitsPerHour, 1, 100_000, "profile.sorting.unitsPerHour", context);

        if (sorting.Checks is null)
        {
            context.AddFailure("profile.sorting.checks", Required);
            return;
        }

        CheckKeys(sorting.Checks, OperatingProfileCatalog.Checks, "profile.sorting.checks", context);
    }

    /// <summary>Claves de un catálogo, sin repetir: una desconocida o repetida marca su índice.</summary>
    private static void CheckKeys(
        IReadOnlyList<string> keys, IReadOnlyList<string> catalog, string path, ValidationContext<SaveOperatingProfileVersionCommand> context)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < keys.Count; index++)
        {
            if (keys[index] is null || !catalog.Contains(keys[index]))
            {
                context.AddFailure($"{path}[{index}]", "Elige una de las opciones de la lista.");
            }
            else if (!seen.Add(keys[index]))
            {
                context.AddFailure($"{path}[{index}]", "La opción está repetida.");
            }
        }
    }

    private static void ValidateRules(IReadOnlyList<string>? rules, ValidationContext<SaveOperatingProfileVersionCommand> context)
    {
        if (rules is null)
        {
            context.AddFailure("profile.rules", Required);
            return;
        }

        CheckKeys(rules, [.. OperatingProfileCatalog.Rules.Select(rule => rule.Key)], "profile.rules", context);
    }

    private static void ValidateOperators(IReadOnlyList<OperatingProfileOperatorRequest>? operators, ValidationContext<SaveOperatingProfileVersionCommand> context)
    {
        if (operators is null)
        {
            context.AddFailure("profile.operators", Required);
            return;
        }

        if (operators.Count > MaxOperators)
        {
            context.AddFailure("profile.operators", $"Hay como máximo {MaxOperators} operarios.");
            return;
        }

        var members = new HashSet<Guid>();
        for (var index = 0; index < operators.Count; index++)
        {
            var prefix = $"profile.operators[{index}]";
            if (operators[index] is not { } item)
            {
                context.AddFailure(prefix, Required);
                continue;
            }

            if (item.MemberId is not { } member || member == Guid.Empty)
            {
                context.AddFailure($"{prefix}.memberId", "Elige a la persona.");
            }
            else if (!members.Add(member))
            {
                context.AddFailure($"{prefix}.memberId", "La persona está repetida.");
            }

            if (item.Picks is null)
            {
                context.AddFailure($"{prefix}.picks", Required);
            }

            ValidateOperatorIds(
                item.ZoneLocationIds, $"{prefix}.zoneLocationIds", MaxOperatorZones, "zonas", "La zona no es válida.", "La zona está repetida.", context);
            ValidateOperatorIds(
                item.EquipmentTypeIds, $"{prefix}.equipmentTypeIds", MaxOperatorEquipmentTypes, "tipos de equipo",
                "El tipo de equipo no es válido.", "El tipo de equipo está repetido.", context);
        }
    }

    private static void ValidateOperatorIds(
        IReadOnlyList<Guid>? ids, string path, int max, string plural, string emptyMessage, string repeatedMessage, ValidationContext<SaveOperatingProfileVersionCommand> context)
    {
        if (ids is null)
        {
            context.AddFailure(path, Required);
        }
        else if (ids.Count > max)
        {
            context.AddFailure(path, $"Hay como máximo {max} {plural} por operario.");
        }
        else
        {
            CheckIds(ids, path, emptyMessage, repeatedMessage, context);
        }
    }
}
