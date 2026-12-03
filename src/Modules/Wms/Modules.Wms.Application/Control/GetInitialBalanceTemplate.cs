using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

/// <summary>Puerto del armado del Excel de la plantilla. Application no sabe qué librería lo escribe; Infrastructure usa ClosedXML.</summary>
public interface IInitialBalanceTemplateBuilder
{
    /// <summary>Un libro con una hoja que sólo trae los encabezados de <see cref="InitialBalanceColumns.Ordered"/>, en ese orden.</summary>
    byte[] Build();
}

public sealed record InitialBalanceTemplateFile(byte[] Content, string FileName);

public sealed record GetInitialBalanceTemplateQuery(Guid TenantId) : IQuery<InitialBalanceTemplateFile>;

/// <summary>La plantilla de la carga inicial (RF-024). Mismo permiso que el preview y el commit: bajarla es parte del mismo flujo. Va
/// sin filas a propósito: los códigos de ubicación cambian de una bodega a otra y una fila de ejemplo terminaría importada.</summary>
public sealed class GetInitialBalanceTemplateHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IInitialBalanceTemplateBuilder builder)
    : IQueryHandler<GetInitialBalanceTemplateQuery, InitialBalanceTemplateFile>
{
    public const string FileName = "plantilla-carga-inicial.xlsx";

    public async Task<InitialBalanceTemplateFile> HandleAsync(GetInitialBalanceTemplateQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.AdjustmentPropose, ct: cancellationToken);

        return new InitialBalanceTemplateFile(builder.Build(), FileName);
    }
}
