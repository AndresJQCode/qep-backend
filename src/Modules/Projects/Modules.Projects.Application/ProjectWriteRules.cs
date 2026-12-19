using FluentValidation;
using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>
/// Lo que comparten las dos altas de proyecto (desde cotización y en blanco), con un solo texto: las reglas de validador del nombre y del
/// responsable, y el 422 del responsable que no puede trabajar en proyectos. Calco de <c>ProjectStoryRules.StoryTitle</c>.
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

    /// <summary>El 422 del responsable que no puede trabajar en proyectos, el mismo en las dos altas.</summary>
    public static ProjectsDomainException ResponsibleNotEligible() => new(
        ProjectsErrorCodes.ResponsibleNotEligible,
        "The responsible member must be an active member who can work on projects.",
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["ResponsibleMemberId"] = ["Elige a alguien que pueda trabajar en proyectos."],
        });
}
