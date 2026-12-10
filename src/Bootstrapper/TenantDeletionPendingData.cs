using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Tenancy.Application;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Adapta las tablas de los módulos sin purgador al puerto <see cref="ITenantPendingData"/> de Tenancy, que no los referencia (spec
/// 2026-12-08 §2.6). Es SQL crudo sobre la conexión de <see cref="TenancyDbContext"/> y conoce por nombre cada tabla de
/// <see cref="Tables"/>: renombrar una columna compila y deja la solicitud de eliminación respondiendo 500 (<c>42703</c>). Lo amarra
/// <c>TenantDeletionPendingDataTests</c>.
///
/// <para>Las rebanadas 2 y 3 (spec 2026-12-09) sacaron de aquí ventas, catálogo, mensajería y lo demás, y la rebanada 4 (spec
/// 2026-12-10 §2.7) nómina, RRHH, préstamos, contratos de servicio y bodega: cada módulo cuenta y borra lo suyo desde su purgador, y la
/// lista queda vacía. Ninguna empresa real recibe ya <c>tenancy.tenant.deletion_unsupported_data</c>.</para>
///
/// <para><b>Se conserva vacío a propósito</b> (D3 del spec): es la red para el próximo módulo que agregue una tabla con
/// <c>tenant_id</c> sin su purgador. Esa tabla entra en <see cref="Pending"/> como <c>new("esquema", "tabla")</c>, y la eliminación de
/// una empresa con filas ahí responde 422 en vez de dejar datos adentro. <see cref="CountAsync"/> no cuenta nada: lo que la vista previa
/// muestra lo cuentan los purgadores (Files el de Storage, Conversations el de Messaging, PayrollPeriods el de Payroll) y contarlo aquí
/// lo sumaría dos veces.</para>
/// </summary>
internal sealed class TenantDeletionPendingData(TenancyDbContext tenancy) : ITenantPendingData
{
    private static readonly TenantDataTable[] Pending = [];

    public IReadOnlyCollection<TenantDataTable> Tables => Pending;

    public async Task<IReadOnlyList<string>> FindTablesWithDataAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var found = new List<string>();
        foreach (var table in Pending)
        {
            // Los identificadores salen de la lista de arriba, nunca de una entrada; el id va como parámetro.
            var sql = $"SELECT EXISTS (SELECT 1 FROM \"{table.Schema}\".\"{table.Table}\" WHERE \"{table.Column}\" = {{0}}) AS \"Value\"";
            if (await tenancy.Database.SqlQueryRaw<bool>(sql, tenantId).SingleAsync(cancellationToken))
            {
                found.Add($"{table.Schema}.{table.Table}.{table.Column}");
            }
        }

        return found;
    }

    /// <summary>Todo lo que la vista previa cuenta lo cuenta ya un purgador.</summary>
    public Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantDataCounts.Zero);
}
