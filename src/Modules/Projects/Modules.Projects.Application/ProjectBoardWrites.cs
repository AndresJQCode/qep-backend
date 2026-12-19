using FluentValidation;
using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>
/// Texto libre ⇒ validador, aunque el dominio valide (CLAUDE.md): el dominio da un código, el validador da el campo. El título usa la misma
/// regla que la edición de una historia (<see cref="ProjectStoryRules"/>); <c>EpicId</c> y <c>ServiceTypeId</c>, si vienen, no son
/// <see cref="Guid.Empty"/>. El 422 lleva las claves en camelCase por <c>ApiExceptionHandler</c>.
/// </summary>
public sealed class CreateProjectStoryValidator : AbstractValidator<CreateProjectStoryRequest>
{
    public CreateProjectStoryValidator()
    {
        RuleFor(request => request.Title).StoryTitle();
        RuleFor(request => request.EpicId)
            .NotEqual(Guid.Empty)
            .When(request => request.EpicId is not null);
        RuleFor(request => request.ServiceTypeId)
            .NotEqual(Guid.Empty)
            .When(request => request.ServiceTypeId is not null);
    }
}

/// <summary>El nombre de una épica: obligatorio y de hasta <see cref="ProjectEpic.NameMaxLength"/> caracteres recortado. Clave <c>name</c>.</summary>
public sealed class ProjectEpicWriteValidator : AbstractValidator<ProjectEpicWriteRequest>
{
    public ProjectEpicWriteValidator() =>
        RuleFor(request => request.Name)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Escribe el nombre de la épica.")
            .Must(name => name!.Trim().Length <= ProjectEpic.NameMaxLength)
            .WithMessage($"El nombre de la épica admite hasta {ProjectEpic.NameMaxLength} caracteres.");
}
