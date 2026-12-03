using System.Globalization;
using FluentValidation;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

/// <summary>Spec de productividad del supervisor §4. Propio y no <see cref="ProductivityPeriod"/>: con un <c>Month</c> allá,
/// <c>ProductivityPeriods.Resolve</c> lo trataría como <c>Today</c>, sin error.</summary>
public enum TeamProductivityPeriod
{
    Today,
    Week,
    Month,
    Range,
}

/// <summary>Los tres llegan como texto para que un valor malo sea un 422 con su campo y no un error de enlace (§6.3). En blanco es ausente.</summary>
public sealed record TeamProductivityPeriodInput(string? Period, string? From, string? To);

/// <summary>
/// El período ya resuelto. <see cref="From"/> y <see cref="To"/> son los que se responden; lo demás es qué leer: la ventana de tareas de «Mi día»
/// (hasta 24 h después del último día, para los turnos que terminan al día siguiente) y los turnos desde <c>From − 1</c>, para excluir lo que es
/// del día anterior.
/// </summary>
public sealed record ResolvedTeamPeriod(
    TeamProductivityPeriod Period,
    DateOnly From,
    DateOnly To,
    bool ReadsNothing,
    DateTimeOffset TasksSince,
    DateTimeOffset TasksUntil,
    DateOnly ShiftsFrom,
    DateOnly ShiftsTo);

/// <summary>Spec §4: los períodos del equipo, cortados por la fecha local de la bodega. El «Hoy» de «Mi día» sale del turno de una persona y no sirve
/// para un equipo.</summary>
public static class TeamProductivityPeriods
{
    /// <summary>§4: los días de un <c>range</c>, ambos incluidos.</summary>
    public const int MaxRangeDays = 31;

    private const string DayFormat = "yyyy-MM-dd";

    // Un range no tiene límite de antigüedad ni de futuro, pero 0001-01-01 o 9999-12-31 desbordarían las fechas al sumar o restar días. Antes de
    // este día no existe ningún dato, y después de pasado mañana tampoco: los días que se leen se recortan y los que se responden no.
    private static readonly DateOnly FirstReadableDay = new(2000, 1, 1);

    private static readonly TeamProductivityPeriod[] Known = Enum.GetValues<TeamProductivityPeriod>();

    public static ResolvedTeamPeriod Resolve(TeamProductivityPeriodInput input, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(zone);

        var today = ProductivityPeriods.LocalDate(now, zone);
        _ = TryParsePeriod(input.Period, out var period);
        var (from, to) = period switch
        {
            TeamProductivityPeriod.Week => (ProductivityPeriods.MondayOf(today), today),
            TeamProductivityPeriod.Month => (new DateOnly(today.Year, today.Month, 1), today),
            TeamProductivityPeriod.Range when TryParseDay(input.From, out var first) && TryParseDay(input.To, out var last) => (first, last),
            _ => (today, today),
        };

        var latest = today.AddDays(2);
        var readFrom = from < FirstReadableDay ? FirstReadableDay : from;
        var readTo = to > latest ? latest : to;
        if (readFrom > readTo)
        {
            return new ResolvedTeamPeriod(period, from, to, true, now, now, today, today);
        }

        var calendar = new TenantCalendar(now, zone);
        return new ResolvedTeamPeriod(
            period,
            from,
            to,
            false,
            calendar.StartOfDayUtc(readFrom),
            calendar.EndOfDayExclusiveUtc(readTo).AddDays(1),
            readFrom.AddDays(-1),
            readTo);
    }

    // Por nombre exacto y sin distinguir mayúsculas: Enum.TryParse aceptaría también "0" o "3".
    internal static bool TryParsePeriod(string? text, out TeamProductivityPeriod period)
    {
        var value = text?.Trim();
        period = TeamProductivityPeriod.Today;
        if (string.IsNullOrEmpty(value))
        {
            return true;
        }

        foreach (var known in Known)
        {
            if (value.Equals(known.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                period = known;
                return true;
            }
        }

        return false;
    }

    internal static bool TryParseDay(string? text, out DateOnly day) =>
        DateOnly.TryParseExact(text?.Trim(), DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
}

/// <summary>§6.3: las reglas del período, las mismas para el resumen y el detalle. Con <c>period</c> malo no se opina sobre las fechas.</summary>
internal static class TeamProductivityPeriodRules
{
    private const string BadDay = "La fecha es obligatoria con period=range y debe tener el formato yyyy-MM-dd.";
    private const string UnexpectedDay = "La fecha sólo se envía con period=range.";

    public static void Validate<T>(TeamProductivityPeriodInput input, ValidationContext<T> context)
    {
        if (!TeamProductivityPeriods.TryParsePeriod(input.Period, out var period))
        {
            context.AddFailure("period", "El período debe ser today, week, month o range.");
            return;
        }

        if (period != TeamProductivityPeriod.Range)
        {
            if (!string.IsNullOrWhiteSpace(input.From))
            {
                context.AddFailure("from", UnexpectedDay);
            }

            if (!string.IsNullOrWhiteSpace(input.To))
            {
                context.AddFailure("to", UnexpectedDay);
            }

            return;
        }

        var hasFrom = TeamProductivityPeriods.TryParseDay(input.From, out var from);
        var hasTo = TeamProductivityPeriods.TryParseDay(input.To, out var to);
        if (!hasFrom)
        {
            context.AddFailure("from", BadDay);
        }

        if (!hasTo)
        {
            context.AddFailure("to", BadDay);
        }

        if (!hasFrom || !hasTo)
        {
            return;
        }

        if (from > to)
        {
            context.AddFailure("from", "La fecha inicial no puede ser posterior a la final.");
        }
        else if (to.DayNumber - from.DayNumber >= TeamProductivityPeriods.MaxRangeDays)
        {
            context.AddFailure("to", "El período no puede tener más de 31 días.");
        }
    }
}

public sealed class GetWarehouseProductivityValidator : AbstractValidator<GetWarehouseProductivityQuery>
{
    public GetWarehouseProductivityValidator() =>
        RuleFor(query => query.Period).Custom((period, context) => TeamProductivityPeriodRules.Validate(period, context));
}

public sealed class GetOperatorProductivityValidator : AbstractValidator<GetOperatorProductivityQuery>
{
    public GetOperatorProductivityValidator() =>
        RuleFor(query => query.Period).Custom((period, context) => TeamProductivityPeriodRules.Validate(period, context));
}
