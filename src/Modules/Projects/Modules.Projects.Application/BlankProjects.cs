using FluentValidation;

namespace Modules.Projects.Application;

/// <summary>
/// Texto libre ⇒ validador, aunque el dominio valide (CLAUDE.md). Las claves son <c>Name</c> y <c>ResponsibleMemberId</c>; el 422 las
/// lleva en minúscula inicial por <c>ApiExceptionHandler</c>. El cliente <b>no</b> va acá: el contrato le da su propio código
/// (<c>projects.project.customer_required</c>) y una <c>ValidationException</c> siempre sale <c>validation.failed</c>; lo responde el
/// handler.
/// </summary>
public sealed class CreateBlankProjectValidator : AbstractValidator<CreateBlankProjectRequest>
{
    public CreateBlankProjectValidator()
    {
        RuleFor(request => request.Name).ProjectName();
        RuleFor(request => request.ResponsibleMemberId).ResponsibleMember();
    }
}
