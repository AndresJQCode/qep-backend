using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>
/// El plazo de soporte tal como la pantalla lo dibuja (tarjeta 806), en el tablero y en la lista. <c>Status</c> viaja por nombre
/// (<c>NotStarted</c>, <c>Active</c>, <c>Ended</c>): el servidor lo calcula con «hoy» de la empresa para que la pantalla no repita la regla (BFF).
/// <c>EndsOn</c> es <c>null</c> mientras el proyecto no esté cerrado. Son días, no dinero: viaja para cualquiera con <c>projects.read</c>.
/// </summary>
public sealed record ProjectSupportTermDto(int Days, DateOnly? EndsOn, string Status)
{
    public static ProjectSupportTermDto? Of(SupportTerm? term, DateOnly today) =>
        term is null ? null : new ProjectSupportTermDto(term.Days, term.EndsOn, term.StatusOn(today).ToString());
}
