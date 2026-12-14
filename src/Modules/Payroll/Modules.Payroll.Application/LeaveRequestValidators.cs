using System.Globalization;
using System.Text;
using FluentValidation;
using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>
/// La forma del cuerpo de una solicitud. Lo que depende de datos (compañía, contrato, festivos, solapamiento) lo decide
/// <see cref="LeaveRequestRules"/>.
/// </summary>
public sealed class LeaveRequestCreateRequestValidator : AbstractValidator<LeaveRequestCreateRequest>
{
    public LeaveRequestCreateRequestValidator() =>
        RuleFor(request => request).Custom((request, context) =>
        {
            var type = LeaveRequestShape.Validate(context, request.Type, request.StartDate, request.EndDate);

            if (request.IsExtension is true && type is { } extended && !LeaveRequestTypes.CanBeExtension(extended))
            {
                context.AddFailure("IsExtension", "Sólo una incapacidad puede ser prórroga.");
            }

            if (request.FileId is not null && type is { } unsupported && !LeaveRequestTypes.IsAbsence(unsupported))
            {
                context.AddFailure("FileId", "Las vacaciones no llevan soporte.");
            }

            if (type is { } compensation && LeaveRequestTypes.IsCompensation(compensation))
            {
                ValidateCompensation(context, request);
            }
            else if (type is not null && request.CompensatedDays is not null)
            {
                context.AddFailure("CompensatedDays", "Sólo las vacaciones compensadas llevan días compensados.");
            }

            if (request.Notes is { Length: > LeaveRequest.MaxNotesLength })
            {
                context.AddFailure("Notes", $"Las notas no pueden pasar de {LeaveRequest.MaxNotesLength} caracteres.");
            }
            else if (request.Notes?.Contains('\0', StringComparison.Ordinal) is true)
            {
                context.AddFailure("Notes", "Las notas no pueden llevar caracteres de control.");
            }
        });

    // La fecha de pago no se pide: es el día de la aprobación.
    private static void ValidateCompensation(
        FluentValidation.ValidationContext<LeaveRequestCreateRequest> context, LeaveRequestCreateRequest request)
    {
        const string noDates = "Las vacaciones compensadas no llevan fechas: se pagan en la quincena en que se aprueban.";

        if (request.StartDate is not null)
        {
            context.AddFailure("StartDate", noDates);
        }

        if (request.EndDate is not null)
        {
            context.AddFailure("EndDate", noDates);
        }

        if (request.CompensatedDays is not { } days
            || days <= 0m
            || days > Vacation.MaxCompensatedDays
            || !InputLimits.HasAtMostTwoDecimals(days))
        {
            context.AddFailure("CompensatedDays", "Los días compensados deben ser mayores que 0, hasta 360 y con máximo 2 decimales.");
        }
    }
}

public sealed class LeaveRequestPreviewRequestValidator : AbstractValidator<LeaveRequestPreviewRequest>
{
    public LeaveRequestPreviewRequestValidator() =>
        RuleFor(request => request).Custom((request, context) =>
        {
            var type = LeaveRequestShape.Validate(context, request.Type, request.StartDate, request.EndDate);
            if (type is { } other && other != LeaveRequestType.Vacation)
            {
                context.AddFailure("Type", "La vista previa sólo calcula vacaciones.");
            }
        });
}

/// <summary>El cuerpo de la sesión de subida del Soporte de la incapacidad.</summary>
public sealed class LeaveAttachmentUploadRequestValidator : AbstractValidator<LeaveAttachmentUploadRequest>
{
    private const int MaxFileNameLength = LeaveRequest.MaxAttachmentFileNameLength;

    public LeaveAttachmentUploadRequestValidator() =>
        RuleFor(request => request).Custom((request, context) =>
        {
            var name = request.FileName?.Trim();

            // Una ruta la rechazaría Storage; los de control y de formato romperían o disfrazarían el nombre en la descarga.
            if (string.IsNullOrEmpty(name) || name.Length > MaxFileNameLength || name.IndexOfAny(['/', '\\']) >= 0
                || HasControlOrFormatCharacters(name))
            {
                context.AddFailure("FileName", "Escribe un nombre de archivo válido.");
            }
            else if (!LeaveAttachmentPolicy.IsAllowedType(name, request.MimeType))
            {
                context.AddFailure("FileName", "Sube un PDF o una imagen (JPG, PNG o WEBP).");
            }

            if (request.SizeBytes is not (> 0 and <= LeaveAttachmentPolicy.MaxSizeBytes))
            {
                context.AddFailure("SizeBytes", "El soporte puede pesar hasta 10 MB.");
            }
        });

    // Por runas y no por char: un carácter de formato fuera del plano básico llega como dos sustitutos.
    private static bool HasControlOrFormatCharacters(string name) =>
        name.EnumerateRunes().Any(rune => Rune.IsControl(rune) || Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format);
}

public sealed class LeaveRequestRejectRequestValidator : AbstractValidator<LeaveRequestRejectRequest>
{
    public LeaveRequestRejectRequestValidator() =>
        RuleFor(request => request.RejectionReason)
            .Must(reason => !string.IsNullOrWhiteSpace(reason)).WithMessage("Escribe el motivo del rechazo.")
            .Must(reason => reason is null || reason.Trim().Length <= LeaveRequest.MaxRejectionReasonLength)
            .WithMessage($"El motivo no puede pasar de {LeaveRequest.MaxRejectionReasonLength} caracteres.")
            // PostgreSQL no guarda el carácter nulo: sin esta regla saldría como 500.
            .Must(reason => reason?.Contains('\0', StringComparison.Ordinal) is not true)
            .WithMessage("El motivo no puede llevar caracteres de control.");
}

internal static class LeaveRequestShape
{
    /// <returns>El tipo, o nulo si no es uno de los ocho.</returns>
    public static LeaveRequestType? Validate<T>(
        FluentValidation.ValidationContext<T> context, string? type, DateOnly? start, DateOnly? end)
    {
        LeaveRequestType? parsed = EnumNames.TryParse<LeaveRequestType>(type, out var value) ? value : null;
        if (parsed is null)
        {
            context.AddFailure("Type", "Elige un tipo válido.");
        }

        // Una compensada no lleva fechas. En el resto, las dos reglas de fechas son las mismas (hasta 366 días); cambia cómo se
        // nombra lo que se pide.
        if (parsed is { } compensation && LeaveRequestTypes.IsCompensation(compensation))
        {
            return parsed;
        }

        if (parsed is { } known && LeaveRequestTypes.IsAbsence(known))
        {
            AbsenceShape.Validate(context, type, start, end, previousMonthIbc: null);
        }
        else
        {
            VacationDates.Validate(context, start, end);
        }

        return parsed;
    }
}
