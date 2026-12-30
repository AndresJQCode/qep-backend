using BuildingBlocks.Application;
using Modules.Hr.Domain;
using Modules.Tenancy.Application;

namespace Modules.Hr.Application;

/// <param name="FileId">El PDF que queda como hoja de vida; <c>null</c> la quita.</param>
public sealed record SetEmployeeResumeCommand(Guid TenantId, Guid EmployeeId, Guid? FileId) : ICommand<EmployeeDetailDto>;

/// <summary>
/// Adjunta, reemplaza o quita la hoja de vida (spec 950). No pide <c>If-Match</c> ni mira el estado del empleado. Todo lo que puede
/// fallar por el archivo ocurre antes de mutar, así que la anterior queda intacta. Hr no borra el PDF que suelta: lo avisa en el mismo
/// <c>SaveChanges</c> y Storage decide.
/// </summary>
public sealed class SetEmployeeResumeHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IEmployeeRepository employees,
    IHrDocumentStore documents,
    IHrDocumentUsage documentUsage,
    IHrDocumentReleases documentReleases,
    ActivityWriter activity,
    IHrUnitOfWork unitOfWork,
    IHrAuditPublisher auditPublisher,
    EmployeeDetailComposer composer)
    : ICommandHandler<SetEmployeeResumeCommand, EmployeeDetailDto>
{
    public async Task<EmployeeDetailDto> HandleAsync(SetEmployeeResumeCommand command, CancellationToken cancellationToken)
    {
        await HrAuthorization.EnsureAsync(
            executionContext,
            tenantModules,
            command.TenantId,
            cancellationToken,
            HrPermissions.EmployeeRead,
            HrPermissions.EmployeeManage);

        var employee = await employees.FindAsync(command.TenantId, new EmployeeId(command.EmployeeId), cancellationToken)
            ?? throw HrNotFound.Employee(command.EmployeeId);
        var document = await HrDocumentAttachment.ResolveUnusedAsync(
            documents, documentUsage, command.TenantId, employee.ResumeFileId, command.FileId, cancellationToken);

        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        var before = employee.Resume;
        employee.SetResume(document, calendar.UtcNow);
        documentReleases.PublishIfAny(
            command.TenantId, HrReleasedFiles.Replaced(before?.FileId, document?.FileId), calendar.UtcNow);

        var changes = ActivityChanges.ResumeUpdated(before, document);
        if (changes.Count > 0)
        {
            await activity.AppendAsync(
                command.TenantId, employee, HrActivityAction.ResumeUpdated, HrActivityCategory.Personal, null, changes, cancellationToken);
        }

        // La auditoría lleva nombres de campos, nunca el nombre del archivo.
        HrSettingsSupport.PublishAudit(
            auditPublisher, executionContext, command.TenantId, HrAuditActions.EmployeeResumeUpdated, HrAuditActions.Resources.Employee,
            employee.Id.Value, changes.Select(change => change.Field).ToList(), calendar.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return await composer.ComposeAsync(
            employee, executionContext.HasPermission(HrPermissions.ContractRead), calendar.Today, cancellationToken);
    }
}
