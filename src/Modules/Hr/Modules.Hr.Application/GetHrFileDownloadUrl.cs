using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Hr.Application;

public sealed record HrDownloadUrlDto(string Url);

public sealed record GetHrFileDownloadUrlQuery(Guid TenantId, Guid FileId) : IQuery<HrDownloadUrlDto>;

/// <summary>
/// La URL firmada (5 minutos) de un PDF de Hr. La ruta pide <c>hr.contract.read</c>, pero el permiso que cuenta es el del tipo de
/// documento: se clasifica por los registros que nombran el archivo (<see cref="IHrDocumentUsage.FindKindsAsync"/>) y se exige el de
/// <b>cada</b> tipo (el certificado de un examen médico pide también <c>hr.employee.read</c> y <c>hr.medical.read</c>), con 403 si falta
/// uno. Un archivo que ningún registro nombra, o que no es un <c>HrDocument</c> disponible del tenant, es 404 <c>hr.file.not_found</c>.
/// </summary>
public sealed class GetHrFileDownloadUrlHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IHrDocumentUsage usage,
    IHrDocumentStore store)
    : IQueryHandler<GetHrFileDownloadUrlQuery, HrDownloadUrlDto>
{
    public async Task<HrDownloadUrlDto> HandleAsync(GetHrFileDownloadUrlQuery query, CancellationToken cancellationToken)
    {
        await HrAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken, HrPermissions.ContractRead);

        var kinds = await usage.FindKindsAsync(query.TenantId, query.FileId, cancellationToken);
        if (kinds.Count == 0)
        {
            throw HrNotFound.File(query.FileId);
        }

        foreach (var kind in kinds)
        {
            await HrAuthorization.EnsureAsync(
                executionContext, tenantModules, query.TenantId, cancellationToken, HrDocumentKindPermissions.For(kind));
        }

        var url = await store.CreateDownloadUrlAsync(query.TenantId, query.FileId, cancellationToken)
            ?? throw HrNotFound.File(query.FileId);
        return new HrDownloadUrlDto(url.AbsoluteUri);
    }
}
