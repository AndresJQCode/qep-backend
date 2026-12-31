using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modules.Hr.Application;

namespace Modules.Hr.Api;

/// <summary>
/// La hoja de vida del empleado (spec 950). Tiene rutas propias para que quien sólo gestiona empleados no necesite los permisos de
/// contrato que piden las de <c>/files/*</c>. Abrir la subida y escribir piden <c>hr.employee.read</c> y <c>hr.employee.manage</c>;
/// ver, sólo <c>hr.employee.read</c>. Cada handler los vuelve a comprobar contra el tenant de la ruta.
/// </summary>
internal static class EmployeeResumeEndpoints
{
    private const string Resume = "/employees/{employeeId:guid}/resume";

    public static void MapEmployeeResume(this RouteGroupBuilder group)
    {
        group.MapPost("/employees/resume/upload-session", OpenUploadSessionAsync)
            .RequireAuthorization(HrPermissions.EmployeeRead, HrPermissions.EmployeeManage)
            .Accepts<HrUploadSessionRequest>("application/json")
            .Produces<HrUploadSessionDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet(Resume, GetAsync)
            .RequireAuthorization(HrPermissions.EmployeeRead)
            .Produces<HrDownloadUrlDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Sin If-Match: el 412 sólo aparece si otra escritura del mismo empleado gana la carrera (Employee.Version).
        group.MapPut(Resume, SetAsync)
            .RequireAuthorization(HrPermissions.EmployeeRead, HrPermissions.EmployeeManage)
            .Accepts<DocumentRequest>("application/json")
            .Produces<EmployeeDetailDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> GetAsync(
        Guid tenantId, Guid employeeId, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.QueryAsync(new GetEmployeeResumeQuery(tenantId, employeeId), cancellationToken));

    private static async Task<IResult> SetAsync(
        Guid tenantId, Guid employeeId, DocumentRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(new SetEmployeeResumeCommand(tenantId, employeeId, request.FileId), cancellationToken));

    // Un campo ausente es un archivo inválido: el handler lo rechaza con hr.file.invalid, nunca un 400 de binding.
    private static async Task<IResult> OpenUploadSessionAsync(
        Guid tenantId, HrUploadSessionRequest request, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
        Results.Ok(await dispatcher.SendAsync(
            new OpenEmployeeResumeUploadSessionCommand(
                tenantId, request.FileName ?? string.Empty, request.MimeType ?? string.Empty, request.SizeBytes ?? 0),
            cancellationToken));
}
