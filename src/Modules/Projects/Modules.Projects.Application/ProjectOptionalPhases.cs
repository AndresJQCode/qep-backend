using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record AddProjectOptionalPhaseCommand(
    Guid TenantId, Guid ProjectId, Guid PhaseId, long ExpectedVersion, AddProjectOptionalPhaseRequest? Request) : ICommand<ProjectBoardDto>;

/// <summary>El cuerpo, opcional, de <c>POST …/optional-phases/{phaseId}</c> (tarjeta 670): cómo se suma el hito de la fase. Sin cuerpo o con
/// <c>paymentPlan</c> ausente es <see cref="OptionalPhasePaymentPlan.FixedAmount"/>, lo que hace el frontend que no lo manda.</summary>
public sealed record AddProjectOptionalPhaseRequest(string? PaymentPlan);

/// <summary><c>paymentPlan</c> es uno de los nombres de <see cref="OptionalPhasePaymentPlan"/>, sin distinguir mayúsculas y nunca un número.
/// Ausente vale. Clave <c>paymentPlan</c>.</summary>
public sealed class AddProjectOptionalPhaseValidator : AbstractValidator<AddProjectOptionalPhaseRequest>
{
    public AddProjectOptionalPhaseValidator() =>
        RuleFor(request => request.PaymentPlan)
            .Must(value => value is null || AddProjectOptionalPhasePlan.TryParse(value, out _))
            .WithMessage($"Usa una de: {string.Join(", ", Enum.GetNames<OptionalPhasePaymentPlan>())}.");
}

internal static class AddProjectOptionalPhasePlan
{
    /// <summary>Por nombre y no con <c>Enum.TryParse</c>, que aceptaría «1».</summary>
    public static bool TryParse(string value, out OptionalPhasePaymentPlan paymentPlan)
    {
        var name = Enum.GetNames<OptionalPhasePaymentPlan>()
            .FirstOrDefault(candidate => string.Equals(candidate, value.Trim(), StringComparison.OrdinalIgnoreCase));
        paymentPlan = name is null ? default : Enum.Parse<OptionalPhasePaymentPlan>(name);
        return name is not null;
    }
}

/// <summary>
/// Agrega al proyecto una fase opcional que el cliente no aceptó al aprobar (spec 2026-12-19, rebanada 5): su épica al final y una historia
/// por ítem en <c>ToDo</c>, dentro del alcance cotizado. En un proyecto de cobro fijo suma además un hito al plan de pagos con el valor de la
/// fase, congelado en este momento (tarjeta 670); lo crea quien gestiona, sin ver su monto. Orden: permiso de gestionar, 422
/// <c>validation.failed</c> del cuerpo, proyecto 404, versión 412, 422 <c>paused</c>, 409
/// <c>phase_already_added</c> y el agregado (422 <c>phase_not_optional</c>). El 409 vive aquí y no en el dominio porque
/// <see cref="ResourceConflictException"/> es de <c>BuildingBlocks.Application</c> y el dominio sólo lanza 422 (precedente:
/// <c>ProjectQuotationGate</c>); una fase obligatoria también está aceptada, pero no es opcional y sale 422. La fase sale de la foto del
/// alcance cotizado, no de la cotización: una aprobada no se edita, así que son lo mismo y no hace falta cruzar a Quotations. Quien agrega
/// sin membresía activa sigue pudiendo (la fila <c>Created</c> de cada historia sale sin actor, como al crear el proyecto), así que no usa
/// <c>RequireAsync</c>. Se audita por <see cref="IProjectsAuditPublisher"/>, no por <c>IAuditRecorder</c>: su entrada se acumula en el
/// <c>DbContext</c> del módulo y se perdería sin error. Devuelve el tablero entero: la pantalla que agrega es el tablero, y con él recibe
/// las épicas, las historias, <c>availableOptionalPhases</c> y la versión nueva sin un segundo viaje (BFF).
/// </summary>
public sealed class AddProjectOptionalPhaseHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRepository projects,
    ProjectHoursWriter hours,
    IProjectsAuditPublisher auditPublisher,
    ProjectsCaller caller,
    ProjectBoardComposer composer,
    ProjectBillingPlanReader planReader,
    IProjectAddedMilestoneRepository addedMilestones,
    IValidator<AddProjectOptionalPhaseRequest> validator)
    : ICommandHandler<AddProjectOptionalPhaseCommand, ProjectBoardDto>
{
    // Sólo nombres, nunca montos. Los dos últimos, si nació hito.
    private static readonly string[] ChangedFields = ["quotedScope", "epics", "stories"];
    private static readonly string[] ChangedFieldsWithMilestone = [.. ChangedFields, "milestones", "paymentPlan"];

    public async Task<ProjectBoardDto> HandleAsync(AddProjectOptionalPhaseCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        if (command.Request is not null)
        {
            await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        }

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        ProjectBoardWriteGate.Ensure(project, command.ExpectedVersion);

        if (project.QuotedScope?.FindPhase(command.PhaseId) is { IsAddedOptional: true })
        {
            throw new ResourceConflictException(ProjectsErrorCodes.PhaseAlreadyAdded, "That optional phase is already in the project.");
        }

        var actorMemberId = await caller.FindAsync(command.TenantId, cancellationToken);
        var now = clock.UtcNow;
        project.AddOptionalPhase(command.PhaseId, actorMemberId, now);
        // El tablero de la respuesta necesita el estimado: uno que no se puede calcular lanza aquí, antes de guardar (tarjeta 812). Guardar para
        // fallar después dejaría la fase agregada y otro error al reintentar. Sin tolerancia: es una escritura de este proyecto.
        _ = project.QuotedScope!.EstimatedMinutes();
        // Se lee después de agregar para conservar los códigos de error. Un proyecto de cobro fijo sin monto es un dato roto: lanza y no se
        // guarda ni la fase ni el hito.
        var amounts = await planReader.PriceOptionalPhaseAsync(command.TenantId, project, command.PhaseId, cancellationToken);
        if (amounts is not null)
        {
            addedMilestones.Add(ProjectAddedMilestone.Create(
                command.TenantId,
                project.Id,
                command.PhaseId,
                project.QuotedScope!.FindPhase(command.PhaseId)!.Name,
                PaymentPlanOf(command.Request),
                new ProjectChargeAmounts(amounts.Base, amounts.TaxableBase, amounts.ExemptBase, amounts.TaxAmount),
                now));
        }

        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.OptionalPhaseAdded,
            ProjectsAuditActions.Resources.Project,
            project.Id.ToString(),
            "success",
            amounts is null ? ChangedFields : ChangedFieldsWithMilestone,
            now);
        // La fase sube el estimado: el nivel de consumo de horas puede bajar.
        await hours.SaveAsync(command.TenantId, project.Id, now, cancellationToken);

        return await composer.ComposeAsync(command.TenantId, project, cancellationToken);
    }

    // El validador ya rechazó un texto que no es un nombre.
    private static OptionalPhasePaymentPlan PaymentPlanOf(AddProjectOptionalPhaseRequest? request) =>
        request?.PaymentPlan is { } value && AddProjectOptionalPhasePlan.TryParse(value, out var paymentPlan)
            ? paymentPlan
            : OptionalPhasePaymentPlan.FixedAmount;
}
