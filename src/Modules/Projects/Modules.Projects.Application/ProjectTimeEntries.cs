using FluentValidation;
using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>
/// Texto libre (<c>note</c>) ⇒ validador, aunque el dominio valide (CLAUDE.md): el dominio da un código, el validador da el campo. Las
/// claves quedan <c>date</c>, <c>minutes</c> y <c>note</c>. La fecha futura <b>no</b> va acá: depende del «hoy» del tenant (zona horaria,
/// con I/O) y la da el dominio con su código <c>projects.time_entry.future_date</c>.
/// </summary>
public sealed class TimeEntryWriteValidator : AbstractValidator<TimeEntryWriteRequest>
{
    public TimeEntryWriteValidator()
    {
        RuleFor(request => request.Date)
            .NotNull().WithMessage("Elige la fecha.");
        RuleFor(request => request.Minutes)
            .Cascade(CascadeMode.Stop)
            .NotNull().WithMessage("Escribe los minutos.")
            .InclusiveBetween(1, TimeEntry.MaxManualMinutes).WithMessage($"Registra entre 1 y {TimeEntry.MaxManualMinutes} minutos.");
        RuleFor(request => request.Note)
            .Must(note => note!.Trim().Length <= TimeEntry.NoteMaxLength)
            .When(request => request.Note is not null)
            .WithMessage($"La nota admite hasta {TimeEntry.NoteMaxLength} caracteres.");
    }
}
