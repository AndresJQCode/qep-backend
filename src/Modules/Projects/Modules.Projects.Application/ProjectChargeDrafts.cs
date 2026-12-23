using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>El cuerpo de <c>POST …/charges/drafts</c> (spec 2026-12-23, tarjeta 650): hasta qué fecha, inclusiva, se recogen las horas.</summary>
public sealed record CreateProjectChargeDraftRequest(DateOnly? Through);

public sealed record CreateProjectChargeDraftCommand(Guid TenantId, Guid ProjectId, CreateProjectChargeDraftRequest Request)
    : ICommand<ProjectChargeDto>;

public sealed class CreateProjectChargeDraftValidator : AbstractValidator<CreateProjectChargeDraftRequest>
{
    public CreateProjectChargeDraftValidator() =>
        RuleFor(request => request.Through).NotNull().WithMessage("Elige hasta qué fecha se cobran las horas.");
}

/// <summary>
/// Crea el borrador de cobro por horas (spec 2026-12-23, tarjeta 650). Orden: permiso de cobros (403), <c>through</c> presente (422), proyecto 404,
/// proyecto por cotización (422 <c>mode_invalid</c>), <c>through</c> posterior a hoy en la zona de la empresa (422 <c>validation.failed</c>), sin
/// empresa que factura (422 <c>company_required</c>) y, en <see cref="ProjectChargeWriter.CreateDraftAsync"/> ya bajo el candado del consecutivo,
/// un borrador abierto (409 <c>draft_open</c>) o ninguna hora que cobrar (422 <c>nothing_to_bill</c>). Funciona con el proyecto pausado, como
/// marcar un hito. No pide <c>If-Match</c>; una hora que cambia en ese instante da 412.
/// </summary>
public sealed class CreateProjectChargeDraftHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IProjectRepository projects,
    IProjectBillingSettingsRepository settingsRepository,
    ProjectBillingPlanReader planReader,
    ProjectChargeWriter writer,
    IValidator<CreateProjectChargeDraftRequest> validator)
    : ICommandHandler<CreateProjectChargeDraftCommand, ProjectChargeDto>
{
    public async Task<ProjectChargeDto> HandleAsync(CreateProjectChargeDraftCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        var plan = await planReader.ReadAsync(command.TenantId, project, cancellationToken);
        if (plan.BillingMode != ProjectBillingMode.Executed)
        {
            throw ProjectWriteRules.ChargeModeInvalid();
        }

        var through = command.Request.Through!.Value;
        if (through > (await tenantClock.GetAsync(command.TenantId, cancellationToken)).Today)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.ValidationFailed,
                "The date is after today in the tenant time zone.",
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["Through"] = ["La fecha no puede ser posterior a hoy."] });
        }

        var settings = await settingsRepository.FindAsync(command.TenantId, project.Id, cancellationToken);
        var companyId = project.QuotationId is null ? settings?.BillingCompanyId : plan.Issuer?.CompanyId;
        if (companyId is null)
        {
            throw ProjectWriteRules.ChargeCompanyRequired();
        }

        var periodFrom = BillingCutSchedule.Of(plan.CutDay, settings).LastBefore(through).AddDays(1);
        return await writer.CreateDraftAsync(command.TenantId, project, plan.Currency, periodFrom, through, cancellationToken);
    }
}
