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
            LeaveRequestShape.Validate(context, request.Type, request.StartDate, request.EndDate);

            if (request.Notes is { Length: > LeaveRequest.MaxNotesLength })
            {
                context.AddFailure("Notes", $"Las notas no pueden pasar de {LeaveRequest.MaxNotesLength} caracteres.");
            }
            else if (request.Notes?.Contains('\0', StringComparison.Ordinal) is true)
            {
                context.AddFailure("Notes", "Las notas no pueden llevar caracteres de control.");
            }
        });
}

public sealed class LeaveRequestPreviewRequestValidator : AbstractValidator<LeaveRequestPreviewRequest>
{
    public LeaveRequestPreviewRequestValidator() =>
        RuleFor(request => request).Custom((request, context) =>
            LeaveRequestShape.Validate(context, request.Type, request.StartDate, request.EndDate));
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
    public static void Validate<T>(
        FluentValidation.ValidationContext<T> context, string? type, DateOnly? start, DateOnly? end)
    {
        if (!EnumNames.TryParse<LeaveRequestType>(type, out _))
        {
            context.AddFailure("Type", "Elige un tipo válido (Vacation).");
        }

        VacationDates.Validate(context, start, end);
    }
}
