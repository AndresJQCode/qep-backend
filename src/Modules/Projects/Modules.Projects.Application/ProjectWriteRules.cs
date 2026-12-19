using FluentValidation;
using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>
/// Las reglas de validador que comparten las dos altas de proyecto (desde cotización y en blanco), con un solo texto: el nombre y el
/// responsable. Calco de <c>ProjectStoryRules.StoryTitle</c>.
/// </summary>
internal static class ProjectWriteRules
{
    public static IRuleBuilderOptions<T, string?> ProjectName<T>(this IRuleBuilder<T, string?> rule) =>
        rule
            .NotEmpty().WithMessage("Escribe el nombre del proyecto.")
            .Must(name => name is null || name.Trim().Length <= Project.NameMaxLength)
            .WithMessage($"El nombre del proyecto admite hasta {Project.NameMaxLength} caracteres.");

    public static IRuleBuilderOptions<T, Guid?> ResponsibleMember<T>(this IRuleBuilder<T, Guid?> rule) =>
        rule
            .Must(id => id is { } value && value != Guid.Empty)
            .WithMessage("Elige el responsable del proyecto.");
}
