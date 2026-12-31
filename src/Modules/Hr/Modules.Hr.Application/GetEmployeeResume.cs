using BuildingBlocks.Application;
using Modules.Hr.Domain;
using Modules.Tenancy.Application;

namespace Modules.Hr.Application;

public sealed record GetEmployeeResumeQuery(Guid TenantId, Guid EmployeeId) : IQuery<HrDownloadUrlDto>;

/// <summary>
/// La URL firmada (5 minutos) de la hoja de vida. Firma el archivo guardado en la ficha, nunca un <c>fileId</c> del cliente. No vuelve
/// a clasificarlo por tipo: si alguien ligara el mismo PDF a un contrato, quien sólo tiene <c>hr.employee.read</c> dejaría de verla.
/// </summary>
public sealed class GetEmployeeResumeHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IEmployeeRepository employees,
    IHrDocumentStore documents)
    : IQueryHandler<GetEmployeeResumeQuery, HrDownloadUrlDto>
{
    public async Task<HrDownloadUrlDto> HandleAsync(GetEmployeeResumeQuery query, CancellationToken cancellationToken)
    {
        await HrAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken, HrPermissions.EmployeeRead);

        var employee = await employees.FindAsync(query.TenantId, new EmployeeId(query.EmployeeId), cancellationToken)
            ?? throw HrNotFound.Employee(query.EmployeeId);
        var fileId = employee.ResumeFileId
            ?? throw new ResourceNotFoundException(HrErrorCodes.FileNotFound, "The employee has no resume.");
        var url = await documents.CreateDownloadUrlAsync(query.TenantId, fileId, cancellationToken)
            ?? throw HrNotFound.File(fileId);

        return new HrDownloadUrlDto(url.AbsoluteUri);
    }
}
