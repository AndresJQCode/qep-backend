namespace Modules.Wms.Infrastructure.Persistence;

/// <summary>
/// El <c>Up</c> de <c>DeleteExistingWarehouses</c> (spec 2026-12-04 semilla inicial, §3.d y D-4). Borra las bodegas de TODAS las
/// empresas y todo lo que cuelga de ellas, kárdex incluido, para que las nuevas nazcan con el nombre «Principal» y los códigos en
/// español. Conserva owners, lots, units_of_measure, uom_conversions, variant_profiles, identifiers, settings,
/// task_assignment_modes, inventory_event_stops e inbox_messages: ninguna tiene FK hacia lo que se borra.
/// <b>Es un borrado de datos en un <c>Up</c>, autorizado por el owner sólo para esta migración</b> (regla dura de CLAUDE.md). Este
/// SQL no se reutiliza en otra: deshabilita el trigger que hace inmutable el ledger.
/// </summary>
internal static class DeleteExistingWarehousesSql
{
    /// <summary>
    /// Corre en la transacción de la migración. El trigger de inmutabilidad se apaga sólo alrededor del <c>DELETE</c> del ledger:
    /// <c>ALTER TABLE</c> es transaccional, así que un error lo deja como estaba, y su candado impide que otra sesión escriba en el
    /// ledger mientras está apagado. Sobre la tabla particionada, DISABLE/ENABLE se propaga a cada partición; se verifica en
    /// <c>pg_trigger</c> antes y después. Sin <c>TRUNCATE</c> ni <c>CASCADE</c>: los <c>DELETE</c> van de hijos a padres y las únicas
    /// cascadas son las FK <c>CASCADE</c> que ya existen. Una tabla nueva con FK <c>RESTRICT</c> que no esté aquí hace fallar el
    /// <c>Up</c> entero, sin borrar nada a medias.
    /// </summary>
    public const string Up = """
        ALTER TABLE wms.stock_movements DISABLE TRIGGER trg_stock_movements_immutable;

        DO $$
        DECLARE
            v_particiones int;
            v_triggers int;
            v_activos int;
        BEGIN
            SELECT count(*) INTO v_particiones FROM pg_inherits WHERE inhparent = 'wms.stock_movements'::regclass;
            SELECT count(*), count(*) FILTER (WHERE t.tgenabled <> 'D')
              INTO v_triggers, v_activos
              FROM pg_trigger t
             WHERE t.tgname = 'trg_stock_movements_immutable'
               AND (t.tgrelid = 'wms.stock_movements'::regclass
                    OR t.tgrelid IN (SELECT inhrelid FROM pg_inherits WHERE inhparent = 'wms.stock_movements'::regclass));
            IF v_triggers <> v_particiones + 1 OR v_activos <> 0 THEN
                RAISE EXCEPTION 'El trigger de inmutabilidad no quedó deshabilitado en la tabla y sus % particiones (encontrados %, activos %).',
                    v_particiones, v_triggers, v_activos;
            END IF;
        END
        $$;

        DELETE FROM wms.stock_movements;

        ALTER TABLE wms.stock_movements ENABLE TRIGGER trg_stock_movements_immutable;

        DELETE FROM wms.balance_change_queue;
        DELETE FROM wms.balance_checks;

        -- task_events -> tasks es RESTRICT. task_lines y task_dependencies caen en cascada con la tarea.
        DELETE FROM wms.task_events;
        DELETE FROM wms.tasks;

        -- incident_events e incident_evidence caen en cascada. FK_incidents_parent se revisa al final de la sentencia.
        DELETE FROM wms.incidents;

        DELETE FROM wms.receipt_counts;
        DELETE FROM wms.receipts;
        DELETE FROM wms.inbound_documents;

        DELETE FROM wms.outbound_orders;
        DELETE FROM wms.outbound_rules;

        DELETE FROM wms.reservations;
        DELETE FROM wms.stock_balances;
        DELETE FROM wms.adjustments;
        DELETE FROM wms.serial_units;
        DELETE FROM wms.handling_units;

        DELETE FROM wms.document_stock_states;
        DELETE FROM wms.import_previews;
        DELETE FROM wms.member_scopes;
        DELETE FROM wms.assignment_wakeups;
        DELETE FROM wms.operation_receipts;
        DELETE FROM wms.operator_availability_events;
        DELETE FROM wms.operator_availability;
        DELETE FROM wms.operator_shifts;
        DELETE FROM wms.warehouse_shift_schedules;

        -- FK_locations_parent se revisa al final de la sentencia, cuando padre e hija ya se borraron juntas.
        DELETE FROM wms.locations;
        DELETE FROM wms.warehouses;

        DO $$
        DECLARE
            v_inactivos int;
        BEGIN
            SELECT count(*) INTO v_inactivos
              FROM pg_trigger t
             WHERE t.tgname = 'trg_stock_movements_immutable'
               AND t.tgenabled <> 'O'
               AND (t.tgrelid = 'wms.stock_movements'::regclass
                    OR t.tgrelid IN (SELECT inhrelid FROM pg_inherits WHERE inhparent = 'wms.stock_movements'::regclass));
            IF v_inactivos <> 0 THEN
                RAISE EXCEPTION 'El trigger de inmutabilidad quedó deshabilitado en % tabla(s).', v_inactivos;
            END IF;
        END
        $$;
        """;
}
