namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// El SQL de <c>AllowLedgerPurgeOnTenantDeletion</c> (spec 2026-12-10 §2.5): la excepción del ledger que aprobó el owner para la
/// eliminación de una empresa. Sólo reemplaza el cuerpo de <c>wms.reject_ledger_mutation()</c>, la función que ya ejecuta el trigger
/// <c>trg_stock_movements_immutable</c> en la tabla madre y en cada partición: no toca el trigger ni las particiones. <b>El <c>Up</c>
/// no borra datos</b>: no hay <c>DELETE</c>, <c>TRUNCATE</c>, <c>DROP</c> de tabla o columna ni <c>UPDATE</c>; las filas del ledger
/// las borra <see cref="WmsTenantDataPurger"/> en tiempo de ejecución. El nombre del ajuste va literal porque una migración es
/// historia y no se interpola; <see cref="WmsTenantDataPurger.LedgerPurgeSetting"/> es la misma cadena, y las pruebas del trigger
/// amarran las dos. <c>InventoryLedgerSql</c> no se edita: es la historia de <c>AddInventoryLedger</c>.
/// </summary>
internal static class LedgerTenantPurgeSql
{
    /// <summary>
    /// Sólo <c>DELETE</c>, sólo filas de la empresa nombrada en la transacción (<c>set_config(…, true)</c>, que es <c>SET LOCAL</c>) y
    /// sólo mientras esa transacción dura. Sin el ajuste, <c>current_setting(…, true)</c> da <c>NULL</c> o <c>''</c> y la comparación
    /// es falsa. <c>UPDATE</c> nunca pasa.
    /// </summary>
    public const string Up = """
        CREATE OR REPLACE FUNCTION wms.reject_ledger_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF TG_OP = 'DELETE' AND OLD.tenant_id::text = current_setting('wms.tenant_deletion_purge', true) THEN
                RETURN OLD;
            END IF;
            RAISE EXCEPTION 'wms.ledger.immutable' USING HINT = 'Stock movements are append-only; post a Reversal instead.';
        END $$;
        """;

    /// <summary>La función original, con el mismo cuerpo de <c>InventoryLedgerSql.CreateImmutabilityTrigger</c> y sin tocar el
    /// trigger.</summary>
    public const string Down = """
        CREATE OR REPLACE FUNCTION wms.reject_ledger_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN RAISE EXCEPTION 'wms.ledger.immutable' USING HINT = 'Stock movements are append-only; post a Reversal instead.'; END $$;
        """;
}
