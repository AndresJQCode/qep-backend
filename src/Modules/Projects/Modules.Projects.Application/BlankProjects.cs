using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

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

public sealed record CreateBlankProjectCommand(Guid TenantId, CreateBlankProjectRequest Request) : ICommand<ProjectBoardDto>;

/// <summary>
/// Crea un proyecto en blanco (spec 2026-12-19): sin cotización, sin épicas ni historias, con el cliente obligatorio. En este orden:
/// permiso (403), validador (422 <c>validation.failed</c>), cliente ausente (422 <c>customer_required</c>), cliente que no existe, es de
/// otro tenant o está inactivo (422 <c>customer_not_found</c>), responsable que no puede trabajar (422 <c>responsible_not_eligible</c>).
/// El cliente se lee por <see cref="IProjectsCustomerLookup"/>, que no decide: que un inactivo cuente como no encontrado es de este caso de
/// uso. Se guarda la foto de su nombre. El proyecto y su auditoría van juntos por <see cref="IProjectsAuditPublisher"/> (la entrada se
/// acumula en el <c>DbContext</c> del módulo): no por <c>IAuditRecorder</c>, cuya entrada se perdería sin error. No deja actividad (no hay
/// historias), así que no pide membresía activa.
/// </summary>
public sealed class CreateBlankProjectHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectsCustomerLookup customers,
    IProjectsMemberDirectory members,
    IProjectRepository projects,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<CreateBlankProjectRequest> validator,
    ProjectBoardComposer composer)
    : ICommandHandler<CreateBlankProjectCommand, ProjectBoardDto>
{
    public async Task<ProjectBoardDto> HandleAsync(CreateBlankProjectCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        var request = command.Request;
        if (request.CustomerId is not { } customerId || customerId == Guid.Empty)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.CustomerRequired,
                "A blank project needs a customer.",
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["CustomerId"] = ["Elige el cliente del proyecto."] });
        }

        var customer = await customers.FindAsync(command.TenantId, customerId, cancellationToken);
        if (customer is not { IsActive: true })
        {
            throw CustomerNotFound();
        }

        var responsibleId = request.ResponsibleMemberId!.Value;
        if (!await members.IsEligibleAsync(command.TenantId, responsibleId, cancellationToken))
        {
            throw ProjectWriteRules.ResponsibleNotEligible();
        }

        var now = clock.UtcNow;
        var project = Project.CreateBlank(command.TenantId, request.Name!, responsibleId, customer.Id, customer.Name, now);
        projects.Add(project);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.ProjectCreated,
            ProjectsAuditActions.Resources.Project,
            project.Id.ToString(),
            "success",
            ["name", "customerId", "responsibleMemberId"],
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await composer.ComposeAsync(command.TenantId, project, cancellationToken);
    }

    private static ProjectsDomainException CustomerNotFound() => new(
        ProjectsErrorCodes.CustomerNotFound,
        "The customer does not exist in this tenant or is inactive.",
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["CustomerId"] = ["Ese cliente no existe o está inactivo; elige otro."],
        });
}
