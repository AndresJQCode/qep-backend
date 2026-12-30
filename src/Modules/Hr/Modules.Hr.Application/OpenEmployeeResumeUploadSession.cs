using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Hr.Application;

public sealed record OpenEmployeeResumeUploadSessionCommand(Guid TenantId, string FileName, string MimeType, long SizeBytes)
    : ICommand<HrUploadSessionDto>;

/// <summary>
/// Abre la subida de la hoja de vida (spec 950). Mismos límites que los demás PDF de Hr, pero con permisos de empleado:
/// <c>/files/upload-session</c> pide permisos de contrato, que no tiene quien sólo gestiona empleados.
/// </summary>
public sealed class OpenEmployeeResumeUploadSessionHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IHrDocumentStore store)
    : ICommandHandler<OpenEmployeeResumeUploadSessionCommand, HrUploadSessionDto>
{
    public async Task<HrUploadSessionDto> HandleAsync(
        OpenEmployeeResumeUploadSessionCommand command, CancellationToken cancellationToken)
    {
        await HrAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken, HrPermissions.EmployeeRead, HrPermissions.EmployeeManage);

        return await HrDocumentUploads.OpenAsync(
            store, command.TenantId, command.FileName, command.MimeType, command.SizeBytes, cancellationToken);
    }
}
