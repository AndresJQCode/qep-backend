using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>
/// Texto libre ⇒ validador, aunque el dominio valide (CLAUDE.md). Las claves son la ruta del campo en el cuerpo
/// (<c>Content.Phases[0].Items[1].Estimates[0].Hours</c>); el 422 las lleva en minúscula inicial por <c>ApiExceptionHandler</c>.
/// </summary>
public sealed class ScopeTemplateWriteValidator : AbstractValidator<ScopeTemplateWriteRequest>
{
    public ScopeTemplateWriteValidator()
    {
        RuleFor(request => request.Name)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Escribe el nombre de la plantilla.")
            .Must(name => name!.Trim().Length <= ScopeTemplateLimits.NameMaxLength)
            .WithMessage($"El nombre de la plantilla admite hasta {ScopeTemplateLimits.NameMaxLength} caracteres.");
        RuleFor(request => request.Content).NotNull().WithMessage("Falta el contenido de la plantilla.");

        When(request => request.Content is not null, () =>
        {
            RuleFor(request => request.Content!.Phases)
                .Must(phases => phases is null || phases.Count <= ScopeTemplateLimits.Phases)
                .WithMessage($"Una plantilla admite hasta {ScopeTemplateLimits.Phases} fases.");
            // El tope de ítems cuenta los de las fases más los sueltos y se marca en el contenido, que es lo que se pasó.
            RuleFor(request => request.Content!)
                .Must(content => CountItems(content) <= ScopeTemplateLimits.Items)
                .WithMessage($"Una plantilla admite hasta {ScopeTemplateLimits.Items} ítems en total.");
            RuleFor(request => request.Content!.Assumptions).MaximumLength(ScopeTemplateLimits.NotesMaxLength)
                .WithMessage($"Los supuestos admiten hasta {ScopeTemplateLimits.NotesMaxLength} caracteres.");
            RuleFor(request => request.Content!.Exclusions).MaximumLength(ScopeTemplateLimits.NotesMaxLength)
                .WithMessage($"Las exclusiones admiten hasta {ScopeTemplateLimits.NotesMaxLength} caracteres.");
            RuleForEach(request => request.Content!.Phases)
                .NotNull()
                .ChildRules(phase =>
                {
                    phase.RuleFor(item => item!.Name)
                        .Cascade(CascadeMode.Stop)
                        .NotEmpty().WithMessage("Escribe el nombre de la fase.")
                        .Must(name => name!.Trim().Length <= ScopeTemplateLimits.PhaseNameMaxLength)
                        .WithMessage($"El nombre de la fase admite hasta {ScopeTemplateLimits.PhaseNameMaxLength} caracteres.");
                    phase.RuleFor(item => item!.Optional).NotNull().WithMessage("Indica si la fase es opcional.");
                    phase.RuleFor(item => item!.DurationBusinessDays)
                        .InclusiveBetween(ScopeTemplateLimits.MinPhaseBusinessDays, ScopeTemplateLimits.MaxPhaseBusinessDays)
                        .WithMessage(
                            $"La duración de la fase va de {ScopeTemplateLimits.MinPhaseBusinessDays} a {ScopeTemplateLimits.MaxPhaseBusinessDays} días hábiles, sin decimales; déjala vacía si no la sabes.");
                    phase.RuleForEach(item => item!.Items).NotNull().ChildRules(AddItemRules);
                });
            RuleForEach(request => request.Content!.Items).NotNull().ChildRules(AddItemRules);
        });
    }

    private static int CountItems(ScopeTemplateContentRequest content) =>
        (content.Phases?.Sum(phase => phase?.Items?.Count ?? 0) ?? 0) + (content.Items?.Count ?? 0);

    private static void AddItemRules(InlineValidator<ScopeItemRequest?> item)
    {
        item.RuleFor(value => value!.Text)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Escribe el texto del ítem.")
            .Must(text => text!.Trim().Length <= ScopeTemplateLimits.ItemTextMaxLength)
            .WithMessage($"El texto del ítem admite hasta {ScopeTemplateLimits.ItemTextMaxLength} caracteres.");
        item.RuleFor(value => value!.Detail)
            .MaximumLength(ScopeTemplateLimits.ItemDetailMaxLength)
            .WithMessage($"El detalle del ítem admite hasta {ScopeTemplateLimits.ItemDetailMaxLength} caracteres.");
        item.RuleForEach(value => value!.Estimates)
            .NotNull()
            .ChildRules(estimate =>
            {
                estimate.RuleFor(value => value!.RoleId)
                    .Cascade(CascadeMode.Stop)
                    .NotNull().WithMessage("Elige el rol de la estimación.")
                    .NotEqual(Guid.Empty).WithMessage("Elige el rol de la estimación.");
                estimate.RuleFor(value => value!.Hours)
                    .Cascade(CascadeMode.Stop)
                    .NotNull().WithMessage("Escribe las horas de la estimación.")
                    .GreaterThan(0m).WithMessage("Las horas deben ser mayores que cero.")
                    .LessThanOrEqualTo(ScopeTemplateLimits.MaxHours).WithMessage($"Las horas admiten hasta {ScopeTemplateLimits.MaxHours:0}.")
                    .Must(hours => decimal.Round(hours!.Value, 2) == hours).WithMessage("Las horas admiten hasta dos decimales.");
            });
        // Un rol a lo sumo una vez por ítem: se marca la segunda aparición.
        item.RuleFor(value => value!.Estimates).Custom((estimates, context) =>
        {
            var seen = new HashSet<Guid>();
            for (var index = 0; index < (estimates?.Count ?? 0); index++)
            {
                if (estimates![index]?.RoleId is { } roleId && roleId != Guid.Empty && !seen.Add(roleId))
                {
                    context.AddFailure($"Estimates[{index}].RoleId", "Ese rol ya tiene horas en este ítem.");
                }
            }
        });
    }
}

/// <summary>
/// Cada <c>roleId</c> de las estimaciones es un rol del tenant. Uno archivado vale: los roles nunca se borran, así que una plantilla no
/// queda con un rol colgando. Lo llaman crear y editar después del validador.
/// </summary>
public sealed class ScopeTemplateRoles(IProjectRoleRepository roles)
{
    public async Task EnsureKnownAsync(Guid tenantId, ScopeTemplateContentRequest content, CancellationToken cancellationToken)
    {
        var known = (await roles.ListAsync(tenantId, cancellationToken)).Select(role => role.Id).ToHashSet();
        var failures = new List<ValidationFailure>();
        for (var phaseIndex = 0; phaseIndex < (content.Phases?.Count ?? 0); phaseIndex++)
        {
            var items = content.Phases![phaseIndex]?.Items;
            for (var itemIndex = 0; itemIndex < (items?.Count ?? 0); itemIndex++)
            {
                Check(items![itemIndex], $"Content.Phases[{phaseIndex}].Items[{itemIndex}]", known, failures);
            }
        }

        for (var itemIndex = 0; itemIndex < (content.Items?.Count ?? 0); itemIndex++)
        {
            Check(content.Items![itemIndex], $"Content.Items[{itemIndex}]", known, failures);
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }
    }

    private static void Check(ScopeItemRequest? item, string path, HashSet<Guid> known, List<ValidationFailure> failures)
    {
        for (var index = 0; index < (item?.Estimates?.Count ?? 0); index++)
        {
            if (item!.Estimates![index]?.RoleId is { } roleId && !known.Contains(roleId))
            {
                failures.Add(new ValidationFailure($"{path}.Estimates[{index}].RoleId", "Ese rol no existe en tu configuración."));
            }
        }
    }
}

public sealed record ListScopeTemplatesQuery(Guid TenantId) : IQuery<IReadOnlyList<ScopeTemplateSummaryDto>>;

public sealed record GetScopeTemplateQuery(Guid TenantId, Guid Id) : IQuery<ScopeTemplateDto>;

public sealed record CreateScopeTemplateCommand(Guid TenantId, ScopeTemplateWriteRequest Request) : ICommand<ScopeTemplateDto>;

public sealed record UpdateScopeTemplateCommand(Guid TenantId, Guid Id, ScopeTemplateWriteRequest Request) : ICommand<ScopeTemplateDto>;

public sealed record DeleteScopeTemplateCommand(Guid TenantId, Guid Id) : ICommand<bool>;

public sealed class ListScopeTemplatesHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IScopeTemplateRepository templates)
    : IQueryHandler<ListScopeTemplatesQuery, IReadOnlyList<ScopeTemplateSummaryDto>>
{
    public async Task<IReadOnlyList<ScopeTemplateSummaryDto>> HandleAsync(
        ListScopeTemplatesQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.Read, cancellationToken);

        return (await templates.ListSummariesAsync(query.TenantId, cancellationToken))
            .OrderBy(template => template.Name, StringComparer.InvariantCultureIgnoreCase)
            .ThenBy(template => template.Id)
            .Select(template => new ScopeTemplateSummaryDto(
                template.Id, template.Name, template.Content.PhaseCount, template.Content.ItemCount))
            .ToList();
    }
}

public sealed class GetScopeTemplateHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IScopeTemplateRepository templates)
    : IQueryHandler<GetScopeTemplateQuery, ScopeTemplateDto>
{
    public async Task<ScopeTemplateDto> HandleAsync(GetScopeTemplateQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.Read, cancellationToken);

        var template = await templates.FindAsync(query.TenantId, query.Id, cancellationToken)
            ?? throw ProjectsNotFound.ScopeTemplate(query.Id);
        return ScopeTemplateMapping.ToDto(template);
    }
}

public sealed class CreateScopeTemplateHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IScopeTemplateRepository templates,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<ScopeTemplateWriteRequest> validator,
    ScopeTemplateRoles knownRoles)
    : ICommandHandler<CreateScopeTemplateCommand, ScopeTemplateDto>
{
    public async Task<ScopeTemplateDto> HandleAsync(CreateScopeTemplateCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        await knownRoles.EnsureKnownAsync(command.TenantId, command.Request.Content!, cancellationToken);

        var now = clock.UtcNow;
        var template = ScopeTemplate.Create(
            command.TenantId, command.Request.Name!, ScopeTemplateMapping.ToContent(command.Request.Content!), now);
        templates.Add(template);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.ScopeTemplateCreated,
            ProjectsAuditActions.Resources.ScopeTemplate,
            template.Id.ToString(),
            "success",
            ["name", "content"],
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ScopeTemplateMapping.ToDto(template);
    }
}

/// <summary>Reemplaza la plantilla entera: lo que no viene en el cuerpo desaparece.</summary>
public sealed class UpdateScopeTemplateHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IScopeTemplateRepository templates,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<ScopeTemplateWriteRequest> validator,
    ScopeTemplateRoles knownRoles)
    : ICommandHandler<UpdateScopeTemplateCommand, ScopeTemplateDto>
{
    public async Task<ScopeTemplateDto> HandleAsync(UpdateScopeTemplateCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        await knownRoles.EnsureKnownAsync(command.TenantId, command.Request.Content!, cancellationToken);

        var template = await templates.FindAsync(command.TenantId, command.Id, cancellationToken)
            ?? throw ProjectsNotFound.ScopeTemplate(command.Id);
        var now = clock.UtcNow;
        template.Update(command.Request.Name!, ScopeTemplateMapping.ToContent(command.Request.Content!), now);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.ScopeTemplateUpdated,
            ProjectsAuditActions.Resources.ScopeTemplate,
            template.Id.ToString(),
            "success",
            ["name", "content"],
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ScopeTemplateMapping.ToDto(template);
    }
}

public sealed class DeleteScopeTemplateHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IScopeTemplateRepository templates,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher)
    : ICommandHandler<DeleteScopeTemplateCommand, bool>
{
    public async Task<bool> HandleAsync(DeleteScopeTemplateCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);

        var template = await templates.FindAsync(command.TenantId, command.Id, cancellationToken)
            ?? throw ProjectsNotFound.ScopeTemplate(command.Id);
        templates.Remove(template);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.ScopeTemplateDeleted,
            ProjectsAuditActions.Resources.ScopeTemplate,
            template.Id.ToString(),
            "success",
            ["deleted"],
            clock.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return true;
    }
}

/// <summary>Del cuerpo (ya validado) al contenido del dominio y del dominio al DTO, con las listas siempre presentes.</summary>
internal static class ScopeTemplateMapping
{
    public static ScopeTemplateContent ToContent(ScopeTemplateContentRequest request) => new(
        (request.Phases ?? []).Select(phase => new ScopePhase(
            phase!.Name!.Trim(), phase.Optional!.Value, (phase.Items ?? []).Select(ToItem).ToList(),
            phase.DurationBusinessDays)).ToList(),
        (request.Items ?? []).Select(ToItem).ToList(),
        (request.Assumptions ?? string.Empty).Trim(),
        (request.Exclusions ?? string.Empty).Trim());

    public static ScopeTemplateDto ToDto(ScopeTemplate template) => new(
        template.Id,
        template.Name,
        new ScopeTemplateContentDto(
            template.Content.Phases.Select(phase => new ScopePhaseDto(
                phase.Name, phase.Optional, phase.Items.Select(ToDto).ToList(), phase.DurationBusinessDays)).ToList(),
            template.Content.Items.Select(ToDto).ToList(),
            template.Content.Assumptions,
            template.Content.Exclusions));

    private static ScopeItem ToItem(ScopeItemRequest? item) => new(
        item!.Text!.Trim(),
        string.IsNullOrWhiteSpace(item.Detail) ? null : item.Detail.Trim(),
        (item.Estimates ?? []).Select(estimate => new ScopeEstimate(estimate!.RoleId!.Value, estimate.Hours!.Value)).ToList());

    private static ScopeItemDto ToDto(ScopeItem item) =>
        new(item.Text, item.Detail, item.Estimates.Select(estimate => new ScopeEstimateDto(estimate.RoleId, estimate.Hours)).ToList());
}
