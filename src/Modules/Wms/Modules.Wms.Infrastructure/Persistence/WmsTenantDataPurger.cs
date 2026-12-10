namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// Spec 2026-12-10 §2.5 (rebanada 4): el purgador de la bodega. Por ahora sólo el nombre del ajuste que abre la excepción del ledger.
/// </summary>
internal sealed class WmsTenantDataPurger
{
    /// <summary>
    /// El ajuste local de transacción (<c>set_config(…, true)</c>) que <c>wms.reject_ledger_mutation()</c> compara con
    /// <c>OLD.tenant_id</c>: con el id de una empresa, deja pasar sólo el <c>DELETE</c> de sus movimientos. La migración
    /// <c>AllowLedgerPurgeOnTenantDeletion</c> lo lleva literal; las pruebas del trigger usan esta constante contra la base migrada.
    /// </summary>
    internal const string LedgerPurgeSetting = "wms.tenant_deletion_purge";
}
