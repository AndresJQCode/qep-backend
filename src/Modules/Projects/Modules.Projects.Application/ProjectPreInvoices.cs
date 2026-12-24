using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>
/// El único sitio que lee la opción de prefactura y la cuenta, pide el número, genera y audita la generación (spec 2026-12-23, tarjeta 658). Lo usan los caminos que
/// dejan un cobro listo (marcar un hito o el soporte, el proceso por fecha y confirmar un borrador de horas) y el <c>POST …/pre-invoice</c>.
/// <b>Todo va con la transacción del cobro ya abierta</b>: el número es el consecutivo de la empresa en su propia serie y, si algo falla, vuelve.
/// Quien además toma el contador de cobros lo toma <b>primero</b>.
/// </summary>
public sealed class ProjectPreInvoiceGenerator(
    IProjectBillingSettingsRepository settings,
    IProjectPreInvoiceNumberGenerator numbers,
    IProjectsAuditPublisher auditPublisher,
    IExecutionContext executionContext)
{
    // Los nombres de los campos, nunca sus valores: la cuenta no viaja a la auditoría.
    private static readonly string[] GeneratedFields = ["number", "status", "billingAccount"];

    /// <summary>La opción viva: apagada en un proyecto sin ajustes.</summary>
    internal async Task<bool> IsRequiredAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        (await settings.FindAsync(tenantId, projectId, cancellationToken))?.PreInvoiceEnabled ?? false;

    /// <summary>La prefactura, con su auditoría, de un cobro que una persona acaba de dejar listo. Con la opción apagada no pide número ni hace
    /// nada.</summary>
    internal async Task GenerateIfRequiredAsync(
        Guid tenantId,
        bool quoted,
        ProjectsBillingIssuer? issuer,
        ProjectCharge charge,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (await CreateIfRequiredAsync(tenantId, quoted, issuer, charge, now, cancellationToken) is { } preInvoice)
        {
            Publish(tenantId, preInvoice, now);
        }
    }

    /// <summary>Lo mismo sin ninguna persona detrás (el proceso de los hitos por fecha): se audita como el sistema.</summary>
    internal async Task GenerateIfRequiredAsSystemAsync(
        Guid tenantId,
        bool quoted,
        ProjectsBillingIssuer? issuer,
        ProjectCharge charge,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (await CreateIfRequiredAsync(tenantId, quoted, issuer, charge, now, cancellationToken) is { } preInvoice)
        {
            auditPublisher.PublishSystem(
                tenantId, ProjectsAuditActions.PreInvoiceGenerated, ProjectsAuditActions.Resources.PreInvoice, preInvoice.Id.ToString(),
                GeneratedFields, now);
        }
    }

    /// <summary>La que pide una persona (<c>POST …/pre-invoice</c>): aquí el número se pide siempre y el agregado decide si se puede (el estado
    /// del cobro, la opción apagada, ya hay una vigente). Si rechaza, la transacción se deshace y el número vuelve.</summary>
    internal async Task GenerateOnDemandAsync(
        Guid tenantId,
        bool quoted,
        ProjectsBillingIssuer? issuer,
        ProjectCharge charge,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(charge);
        var stored = await settings.FindAsync(tenantId, charge.ProjectId, cancellationToken);
        Publish(tenantId, await GenerateAsync(tenantId, quoted, issuer, stored, charge, now, cancellationToken), now);
    }

    private async Task<ProjectPreInvoice?> CreateIfRequiredAsync(
        Guid tenantId,
        bool quoted,
        ProjectsBillingIssuer? issuer,
        ProjectCharge charge,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(charge);
        var stored = await settings.FindAsync(tenantId, charge.ProjectId, cancellationToken);
        return stored is { PreInvoiceEnabled: true }
            ? await GenerateAsync(tenantId, quoted, issuer, stored, charge, now, cancellationToken)
            : null;
    }

    private void Publish(Guid tenantId, ProjectPreInvoice preInvoice, DateTimeOffset now) =>
        auditPublisher.Publish(
            tenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.PreInvoiceGenerated,
            ProjectsAuditActions.Resources.PreInvoice,
            preInvoice.Id.ToString(),
            "success",
            GeneratedFields,
            now);

    private async Task<ProjectPreInvoice> GenerateAsync(
        Guid tenantId,
        bool quoted,
        ProjectsBillingIssuer? issuer,
        ProjectBillingSettings? stored,
        ProjectCharge charge,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var number = await numbers.NextAsync(tenantId, cancellationToken);
        return charge.GeneratePreInvoice(
            number, ProjectBillingIssuerFacts.PayeeOf(quoted, issuer, stored), stored?.PreInvoiceEnabled ?? false, now);
    }
}

public sealed record GenerateProjectPreInvoiceCommand(Guid TenantId, Guid ProjectId, Guid ChargeId, long ExpectedVersion)
    : ICommand<ProjectChargeDto>;

/// <summary>La respuesta del cliente que registra una persona: <c>Accepted</c> o <c>ChangesRequested</c>, con su comentario.</summary>
public sealed record RespondProjectPreInvoiceRequest(string? Answer, string? Comment);

public sealed record RespondProjectPreInvoiceCommand(
    Guid TenantId, Guid ProjectId, Guid ChargeId, long ExpectedVersion, RespondProjectPreInvoiceRequest Request) : ICommand<ProjectChargeDto>;

public sealed record VoidProjectPreInvoiceCommand(
    Guid TenantId, Guid ProjectId, Guid ChargeId, long ExpectedVersion, VoidProjectChargeRequest Request) : ICommand<ProjectChargeDto>;

/// <summary>La respuesta va por su nombre exacto (422 en <c>answer</c>). El comentario es obligatorio al pedir cambios y admite hasta
/// <see cref="ProjectPreInvoice.CommentMaxLength"/> caracteres, medido recortado (422 en <c>comment</c>).</summary>
public sealed class RespondProjectPreInvoiceValidator : AbstractValidator<RespondProjectPreInvoiceRequest>
{
    public RespondProjectPreInvoiceValidator()
    {
        RuleFor(request => request.Answer)
            .Must(answer => answer is not null && Enum.GetNames<ProjectPreInvoiceAnswer>().Contains(answer, StringComparer.Ordinal))
            .WithMessage($"Usa una de: {string.Join(", ", Enum.GetNames<ProjectPreInvoiceAnswer>())}.");
        RuleFor(request => request.Comment)
            .NotEmpty()
            .When(request => request.Answer == nameof(ProjectPreInvoiceAnswer.ChangesRequested), ApplyConditionTo.CurrentValidator)
            .WithMessage("Escribe qué hay que cambiar.")
            .MustFitThePreInvoiceComment();
    }
}

/// <summary>La regla del comentario de una respuesta (tope medido recortado y sin carácter nulo), compartida entre la respuesta a mano y la
/// de la página pública (tarjeta 662).</summary>
internal static class ProjectPreInvoiceCommentRules
{
    public static IRuleBuilderOptions<T, string?> MustFitThePreInvoiceComment<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(comment => comment is null || comment.Trim().Length <= ProjectPreInvoice.CommentMaxLength)
            .WithMessage($"El comentario admite hasta {ProjectPreInvoice.CommentMaxLength} caracteres.")
            .WithoutNullCharacter("El comentario tiene un carácter no permitido.");
}

/// <summary>
/// Genera a mano la prefactura de un cobro listo (spec 2026-12-23, tarjeta 658). El endpoint exige <c>If-Match</c> (428) antes del handler.
/// Orden: permiso de cobros (403), proyecto 404, cobro 404, versión distinta 412 y el agregado (422): el estado del cobro, después la opción
/// apagada y al final ya con una vigente. Responde 200 con el cobro.
/// </summary>
public sealed class GenerateProjectPreInvoiceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ProjectBillingPlanReader planReader,
    ProjectChargeWriter writer)
    : ICommandHandler<GenerateProjectPreInvoiceCommand, ProjectChargeDto>
{
    public async Task<ProjectChargeDto> HandleAsync(GenerateProjectPreInvoiceCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        var plan = await planReader.ReadAsync(command.TenantId, project, cancellationToken);

        return await writer.GeneratePreInvoiceAsync(
            new ProjectChargeReference(command.TenantId, project, command.ChargeId, command.ExpectedVersion), plan.Issuer, cancellationToken);
    }
}

/// <summary>Registra la respuesta del cliente. Orden: permiso de cobros (403), validador (422 <c>validation.failed</c> en <c>answer</c> o
/// <c>comment</c>), proyecto 404, cobro 404, versión distinta 412 y el agregado (422 <c>projects.pre_invoice.closed</c>).</summary>
public sealed class RespondProjectPreInvoiceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ProjectChargeWriter writer,
    IValidator<RespondProjectPreInvoiceRequest> validator)
    : ICommandHandler<RespondProjectPreInvoiceCommand, ProjectChargeDto>
{
    public async Task<ProjectChargeDto> HandleAsync(RespondProjectPreInvoiceCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);

        return await writer.RespondPreInvoiceAsync(
            new ProjectChargeReference(command.TenantId, project, command.ChargeId, command.ExpectedVersion),
            Enum.Parse<ProjectPreInvoiceAnswer>(command.Request.Answer!),
            command.Request.Comment,
            cancellationToken);
    }
}

/// <summary>Anula a mano la prefactura vigente, con su motivo. Orden: permiso de cobros (403), motivo (422 en <c>reason</c>), proyecto 404,
/// cobro 404, versión distinta 412 y el agregado (422 <c>projects.pre_invoice.closed</c>).</summary>
public sealed class VoidProjectPreInvoiceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ProjectChargeWriter writer,
    IValidator<VoidProjectChargeRequest> validator)
    : ICommandHandler<VoidProjectPreInvoiceCommand, ProjectChargeDto>
{
    public async Task<ProjectChargeDto> HandleAsync(VoidProjectPreInvoiceCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);

        return await writer.VoidPreInvoiceAsync(
            new ProjectChargeReference(command.TenantId, project, command.ChargeId, command.ExpectedVersion),
            command.Request.Reason!,
            cancellationToken);
    }
}
