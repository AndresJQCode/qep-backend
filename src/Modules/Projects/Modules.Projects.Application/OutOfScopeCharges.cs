using BuildingBlocks.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary><c>POST …/charges/out-of-scope</c> (tarjeta 668): sin cuerpo y sin <c>If-Match</c>.</summary>
public sealed record CreateOutOfScopeChargeCommand(Guid TenantId, Guid ProjectId) : ICommand<ProjectChargeDetailDto>;

/// <summary>
/// El borrador de lo hecho fuera del alcance (tarjeta 668): todas las horas facturables y sin cobrar de las historias fuera del alcance, hasta hoy.
/// Orden: permiso de cobros (403), proyecto 404, el proyecto no es de precio fijo (422 <c>mode_invalid</c>, también en blanco: por lo ejecutado
/// esas horas ya van en el corte), sin empresa que factura (422 <c>company_required</c>) y, bajo el candado del consecutivo, un borrador abierto
/// (409 <c>draft_open</c>) o ninguna hora (422 <c>nothing_to_bill</c>). Funciona con el proyecto pausado.
/// </summary>
public sealed class CreateOutOfScopeChargeHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IProjectRepository projects,
    IProjectBillingSettingsRepository settingsRepository,
    ProjectBillingPlanReader planReader,
    ProjectChargeWriter writer,
    ProjectChargeDetailComposer detailComposer)
    : ICommandHandler<CreateOutOfScopeChargeCommand, ProjectChargeDetailDto>
{
    public async Task<ProjectChargeDetailDto> HandleAsync(CreateOutOfScopeChargeCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        var plan = await planReader.ReadAsync(command.TenantId, project, cancellationToken);
        if (plan.BillingMode != ProjectBillingMode.Fixed)
        {
            throw ProjectWriteRules.ChargeModeInvalid();
        }

        var settings = await settingsRepository.FindAsync(command.TenantId, project.Id, cancellationToken);
        if (ProjectBillingIssuerFacts.CompanyIdOf(project.QuotationId, plan, settings) is null)
        {
            throw ProjectWriteRules.ChargeCompanyRequired();
        }

        var today = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).Today;
        var chargeId = await writer.CreateDraftAsync(
            command.TenantId,
            project,
            new ProjectDraftSpec(ProjectChargeKind.OutOfScope, plan.Currency, today, PeriodFrom: null),
            cancellationToken);
        return await detailComposer.ComposeAsync(command.TenantId, project, chargeId, cancellationToken);
    }
}
