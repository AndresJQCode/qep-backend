using FluentValidation;
using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>
/// Texto libre ⇒ validador, aunque el dominio valide (CLAUDE.md): el dominio da un código, el validador da el campo. Valida el cuerpo y
/// no el comando para que la ruta del error sea <c>Criteria[0].Text</c> (calco de <see cref="ReplaceProjectRolesValidator"/>); el
/// 422 las lleva en camelCase por <c>ApiExceptionHandler</c>.
/// </summary>
public sealed class UpdateProjectStoryValidator : AbstractValidator<UpdateProjectStoryRequest>
{
    public UpdateProjectStoryValidator()
    {
        RuleFor(request => request.Title)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Escribe el título de la historia.")
            .Must(title => title!.Trim().Length <= ProjectStory.TitleMaxLength)
            .WithMessage($"El título admite hasta {ProjectStory.TitleMaxLength} caracteres.");
        RuleFor(request => request.Description)
            .Must(description => description!.Trim().Length <= ProjectStory.DescriptionMaxLength)
            .When(request => request.Description is not null)
            .WithMessage($"La historia de usuario admite hasta {ProjectStory.DescriptionMaxLength} caracteres.");
        RuleFor(request => request.AssigneeMemberId)
            .NotEqual(Guid.Empty)
            .When(request => request.AssigneeMemberId is not null);
        RuleFor(request => request.EpicId)
            .NotEqual(Guid.Empty)
            .When(request => request.EpicId is not null);
        RuleFor(request => request.Criteria)
            .Cascade(CascadeMode.Stop)
            .NotNull().WithMessage("Envía la lista de criterios, aunque esté vacía.")
            .Must(criteria => criteria!.Count <= ProjectStory.MaxCriteria)
            .WithMessage($"Puedes guardar hasta {ProjectStory.MaxCriteria} criterios.");
        RuleForEach(request => request.Criteria)
            .NotNull()
            .ChildRules(criterion =>
            {
                criterion.RuleFor(item => item!.Id)
                    .NotEqual(Guid.Empty)
                    .When(item => item!.Id is not null);
                criterion.RuleFor(item => item!.Text)
                    .Cascade(CascadeMode.Stop)
                    .NotEmpty().WithMessage("Escribe el criterio.")
                    .Must(text => text!.Trim().Length <= AcceptanceCriterion.TextMaxLength)
                    .WithMessage($"Cada criterio admite hasta {AcceptanceCriterion.TextMaxLength} caracteres.");
            });
    }
}

/// <summary>La columna es uno de los nombres de <see cref="StoryColumn"/>, sin distinguir mayúsculas y nunca un número (un
/// <c>Enum.TryParse</c> aceptaría «2»). Clave <c>column</c>.</summary>
public sealed class MoveProjectStoryValidator : AbstractValidator<MoveProjectStoryRequest>
{
    public MoveProjectStoryValidator() =>
        RuleFor(request => request.Column)
            .Must(column => MoveProjectStoryColumn.TryParse(column, out _))
            .WithMessage($"Usa una de: {string.Join(", ", Enum.GetNames<StoryColumn>())}.");
}

internal static class MoveProjectStoryColumn
{
    /// <summary>Por nombre y no con <c>Enum.TryParse</c>, que aceptaría «2» y números fuera de rango.</summary>
    public static bool TryParse(string? value, out StoryColumn column)
    {
        column = default;
        var name = string.IsNullOrWhiteSpace(value)
            ? null
            : Enum.GetNames<StoryColumn>()
                .FirstOrDefault(candidate => string.Equals(candidate, value.Trim(), StringComparison.OrdinalIgnoreCase));
        if (name is null)
        {
            return false;
        }

        column = Enum.Parse<StoryColumn>(name);
        return true;
    }
}
