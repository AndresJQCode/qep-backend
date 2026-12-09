using BuildingBlocks.Application;

namespace Modules.Tenancy.Application;

/// <summary>
/// Spec 2026-12-08 §2.6: las tablas con datos de empresa de módulos que todavía no tienen <see cref="ITenantDataPurger"/>. El
/// adaptador vive en el composition root porque lee tablas de otros módulos por nombre. Mientras una empresa tenga filas ahí no
/// se puede eliminar.
/// </summary>
public interface ITenantPendingData
{
    /// <summary>Las columnas declaradas como pendientes.</summary>
    IReadOnlyCollection<TenantDataTable> Tables { get; }

    /// <summary>Las pendientes (<c>esquema.tabla.columna</c>) donde la empresa tiene al menos una fila.</summary>
    Task<IReadOnlyList<string>> FindTablesWithDataAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Los conteos de negocio de la vista previa que salen de esas tablas.</summary>
    Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken);
}
