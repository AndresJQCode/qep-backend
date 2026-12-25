using FluentValidation;

namespace Modules.Projects.Application;

/// <summary>Las reglas del nombre y del responsable son las de las altas (<see cref="ProjectWriteRules"/>). Las claves del 422 son
/// <c>name</c> y <c>responsibleMemberId</c>.</summary>
public sealed class UpdateProjectValidator : AbstractValidator<UpdateProjectRequest>
{
    public UpdateProjectValidator()
    {
        RuleFor(request => request.Name).ProjectName();
        RuleFor(request => request.ResponsibleMemberId).ResponsibleMember();
    }
}
