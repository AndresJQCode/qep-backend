using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Puerto del armado del Excel de la plantilla. Application no sabe qué librería lo escribe; Infrastructure usa ClosedXML.</summary>
public interface IInitialBalanceTemplateBuilder
{
    /// <summary>Un libro cuya primera hoja, «Saldos», sólo trae los encabezados de <see cref="InitialBalanceColumns.Ordered"/>, en ese
    /// orden y con una nota cada uno; le siguen «Instrucciones» y «Ubicaciones» (las de <paramref name="data"/>). El lector sólo mira
    /// la primera hoja.</summary>
    byte[] Build(InitialBalanceTemplateData data);
}

/// <summary>Una ubicación de la hoja «Ubicaciones». <paramref name="Status"/> es <c>null</c> si está activa y, si no, <c>Blocked</c> o
/// <c>Counting</c>: la carga rechaza esas dos.</summary>
public sealed record InitialBalanceTemplateLocation(string WarehouseCode, string Code, string Path, string? Status);

/// <summary>Lo que el libro necesita del tenant además de las columnas: las ubicaciones que reciben saldo.</summary>
public sealed record InitialBalanceTemplateData(IReadOnlyList<InitialBalanceTemplateLocation> Locations);

public sealed record InitialBalanceTemplateFile(byte[] Content, string FileName);

public sealed record GetInitialBalanceTemplateQuery(Guid TenantId) : IQuery<InitialBalanceTemplateFile>;

/// <summary>La plantilla de la carga inicial (RF-024). Mismo permiso que el preview y el commit: bajarla es parte del mismo flujo. Va
/// sin filas a propósito: los códigos de ubicación cambian de una bodega a otra y una fila de ejemplo terminaría importada.</summary>
public sealed class GetInitialBalanceTemplateHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWarehouseRepository warehouses,
    IInitialBalanceTemplateBuilder builder)
    : IQueryHandler<GetInitialBalanceTemplateQuery, InitialBalanceTemplateFile>
{
    public const string FileName = "plantilla-carga-inicial.xlsx";

    public async Task<InitialBalanceTemplateFile> HandleAsync(GetInitialBalanceTemplateQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await authorization.EnsureAsync(executionContext, query.TenantId, WmsPermissions.AdjustmentPropose, ct: cancellationToken);

        // Las ubicaciones que la carga acepta (mismo criterio que InitialBalanceRowRules): ni virtuales ni las que no admiten almacenar.
        // Sólo bodegas activas: son las que la persona puede elegir al subir el archivo.
        var locations = (await warehouses.ListAsync(query.TenantId, includeInactive: false, cancellationToken))
            .SelectMany(warehouse => warehouse.Locations
                .Where(location => !location.IsVirtual && location.AllowsStorage)
                .Select(location => new InitialBalanceTemplateLocation(
                    warehouse.Code,
                    location.Code,
                    location.Path,
                    location.Status == LocationStatus.Active ? null : location.Status.ToString())))
            .OrderBy(location => location.WarehouseCode, StringComparer.Ordinal)
            .ThenBy(location => location.Code, StringComparer.Ordinal)
            .ToList();

        return new InitialBalanceTemplateFile(builder.Build(new InitialBalanceTemplateData(locations)), FileName);
    }
}
