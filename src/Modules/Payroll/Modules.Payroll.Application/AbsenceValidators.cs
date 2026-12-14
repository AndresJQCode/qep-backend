using FluentValidation;
using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>
/// La forma del cuerpo de ausencias. Qué se puede hacer con las fechas (contrato, solapes, prórroga, quincenas aprobadas) lo decide
/// <see cref="AbsenceRules"/>; acá sólo el campo que falla. Las claves de <c>errors</c> son <c>type</c>, <c>startDate</c>, etc.
/// </summary>
public sealed class AbsenceRequestValidator : AbstractValidator<AbsenceRequest>
{
    public AbsenceRequestValidator() =>
        RuleFor(request => request).Custom((request, context) =>
        {
            AbsenceShape.Validate(context, request.Type, request.StartDate, request.EndDate, request.PreviousMonthIbc);
            AbsenceShape.ValidateNotes(context, request.Notes);
            AbsenceShape.ValidateTopUp(context, request.Type, request.ExtensionOf, request.TopUpChoice, request.TopUpReason, requireReason: true);
        });
}

/// <summary>El mismo cuerpo que el alta, sin <c>notes</c> ni motivo: el preview no los lee.</summary>
public sealed class AbsencePreviewRequestValidator : AbstractValidator<AbsencePreviewRequest>
{
    public AbsencePreviewRequestValidator() =>
        RuleFor(request => request).Custom((request, context) =>
        {
            AbsenceShape.Validate(context, request.Type, request.StartDate, request.EndDate, request.PreviousMonthIbc);
            AbsenceShape.ValidateTopUp(context, request.Type, request.ExtensionOf, request.TopUpChoice, null, requireReason: false);
        });
}

internal static class AbsenceShape
{
    // A range spans at most a year, inclusive, like a vacation: it keeps the calendars and the date arithmetic bounded.
    public const int MaxDays = 366;

    public const int MaxNotesLength = 500;

    public static void Validate<T>(
        FluentValidation.ValidationContext<T> context, string? type, DateOnly? start, DateOnly? end, decimal? previousMonthIbc)
    {
        if (!EnumNames.TryParse<AbsenceType>(type, out _))
        {
            context.AddFailure("Type", "Elige un tipo de ausencia válido.");
        }

        if (start is null)
        {
            context.AddFailure("StartDate", "Escribe el primer día de la ausencia.");
        }

        if (end is null)
        {
            context.AddFailure("EndDate", "Escribe el último día de la ausencia.");
        }
        else if (start is not null && end < start)
        {
            context.AddFailure("EndDate", "El último día no puede ser anterior al primero.");
        }
        else if (start is not null && end.Value.DayNumber - start.Value.DayNumber + 1 > MaxDays)
        {
            context.AddFailure("EndDate", $"Una ausencia no puede durar más de {MaxDays} días.");
        }

        if (previousMonthIbc is <= 0)
        {
            context.AddFailure("PreviousMonthIbc", "El IBC del mes anterior debe ser mayor que 0.");
        }
        else if (previousMonthIbc is { } ibc && (ibc >= InputLimits.MoneyCeiling || !InputLimits.HasAtMostTwoDecimals(ibc)))
        {
            // numeric(18,2): a bigger value would be a 500 at the database and a third decimal would be rounded without saying so.
            context.AddFailure("PreviousMonthIbc", "El IBC del mes anterior debe ser menor que 10 000 000 000 000 000 y tener máximo 2 decimales.");
        }
    }

    /// <summary>
    /// La excepción de complemento (spec 2026-12-14). Los mensajes no nombran el tipo de ausencia ni repiten el motivo: son datos de
    /// salud y el texto llega a pantallas y registros.
    /// </summary>
    public static void ValidateTopUp<T>(
        FluentValidation.ValidationContext<T> context, string? type, Guid? extensionOf, string? choice, string? reason, bool requireReason)
    {
        if (choice is null)
        {
            return;
        }

        if (!EnumNames.TryParse<GeneralIllnessTopUpChoice>(choice, out var parsed))
        {
            context.AddFailure("TopUpChoice", "Elige una opción válida para el complemento (CompanyPolicy, FirstTwoDays o None).");
            return;
        }

        if (parsed == GeneralIllnessTopUpChoice.CompanyPolicy)
        {
            return;
        }

        // An invalid type already failed on its own field.
        if (EnumNames.TryParse<AbsenceType>(type, out var absenceType)
            && !Absence.TopUpApplies(absenceType, extensionOf is { } extension ? new AbsenceId(extension) : null))
        {
            context.AddFailure("TopUpChoice", "Esta ausencia sigue el complemento de la empresa: no admite otra elección.");
        }

        if (!requireReason)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            context.AddFailure("TopUpReason", "Escribe el motivo de la excepción.");
        }
        else if (reason.Length > Absence.MaxTopUpReasonLength)
        {
            context.AddFailure("TopUpReason", $"El motivo no puede pasar de {Absence.MaxTopUpReasonLength} caracteres. No escribas diagnósticos.");
        }
        else if (reason.Contains('\0', StringComparison.Ordinal))
        {
            context.AddFailure("TopUpReason", "El motivo no puede llevar caracteres de control.");
        }
    }

    public static void ValidateNotes<T>(FluentValidation.ValidationContext<T> context, string? notes)
    {
        if (notes is null)
        {
            return;
        }

        if (notes.Length > MaxNotesLength)
        {
            context.AddFailure("Notes", $"Las notas no pueden pasar de {MaxNotesLength} caracteres. No escribas diagnósticos.");
        }
        else if (notes.Contains('\0', StringComparison.Ordinal))
        {
            context.AddFailure("Notes", "Las notas no pueden llevar caracteres de control.");
        }
    }
}
