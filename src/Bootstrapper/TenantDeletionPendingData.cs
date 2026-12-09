using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Tenancy.Application;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Adapta las tablas de los módulos sin purgador al puerto <see cref="ITenantPendingData"/> de Tenancy, que no los referencia (spec
/// 2026-12-08 §2.6). Es SQL crudo sobre la conexión de <see cref="TenancyDbContext"/> y conoce por nombre cada tabla de
/// <see cref="Tables"/> y de <see cref="CountAsync"/>: renombrar una columna compila y deja la vista previa y la solicitud de
/// eliminación respondiendo 500 (<c>42703</c>). Lo amarra <c>TenantDeletionPendingDataTests</c>.
///
/// <para>Con la rebanada 2 (spec 2026-12-09) lo de ventas y catálogo salió de aquí: cada módulo cuenta y borra lo suyo desde su
/// purgador. Lo que queda de conteo es <c>PayrollPeriods</c> (rebanada 4) y <c>Conversations</c> (rebanada 3), y los demás campos van
/// en cero: si siguiera contando lo cubierto, la vista previa lo sumaría dos veces. También queda una condición parcial: una
/// conexión de Integrations que no sea de Siigo ni de Coordinadora sigue bloqueando.</para>
/// </summary>
internal sealed class TenantDeletionPendingData(TenancyDbContext tenancy) : ITenantPendingData
{
    private static readonly TenantDataTable[] Pending =
    [
        // Rebanada 2: ventas y catálogo. Sólo queda la columna que apunta a otra empresa (la desvincula la tarea de los vínculos).
        new("quotations", "orders", "buyer_tenant_id"),

        // Rebanada 3: mensajería y automatización.
        .. InSchema(
            "ai", "agent_connections", "agent_versions", "agents", "copilot_messages", "copilot_questions", "copilot_settings",
            "copilot_threads", "model_jobs", "sessions", "tests", "tool_calls", "turns", "usage_records"),
        .. InSchema(
            "automations", "chatbot_connections", "chatbot_templates", "chatbot_versions", "chatbots", "conversation_runs",
            "http_calls", "run_units", "simulations"),
        .. InSchema(
            "messaging", "automation_inbox", "bot_delegations", "business_hours_schedules", "campaign_recipients", "campaigns",
            "connection_bots", "connection_business_hours", "connection_send_budgets", "conversations", "history_syncs",
            "message_template_retired_header_images", "message_templates", "messages", "quick_replies", "quick_reply_orders",
            "resolution_reasons", "scheduled_messages", "team_members", "teams", "template_mirror_syncs"),

        // Rebanada 4: nómina, RRHH, préstamos, contratos de servicio (esquema billing) y bodega.
        .. InSchema(
            "billing", "charges", "customer_messages", "customer_profiles", "daily_digests", "ipc_rates", "reminder_steps",
            "service_price_changes", "service_price_schedules", "services", "settings", "tenant_runs"),
        .. InSchema(
            "hr", "areas", "birthday_notice_digests", "birthday_notice_runs", "birthday_notice_settings", "daily_digests",
            "employee_activity", "employees", "exit_exam_requirements", "medical_exams", "positions", "sites", "tenant_runs",
            "workplaces"),
        .. InSchema("loans", "capital_payments", "installments", "loans", "tenant_runs"),
        .. InSchema("payroll", "absences", "company_settings", "concepts", "periods", "recurring_concepts", "vacations"),
        .. InSchema(
            "wms", "adjustments", "assignment_wakeups", "balance_change_queue", "balance_checks", "document_stock_states",
            "equipment", "equipment_type_seeds", "equipment_types", "handling_units", "identifiers", "import_previews",
            "inbound_documents", "incident_events", "incidents", "intelligence_ai_requests", "inventory_event_stops",
            "layout_elements", "locations", "lots", "member_scopes", "operating_profile_versions", "operation_receipts",
            "operator_availability", "operator_availability_events", "operator_shift_extensions", "operator_shifts",
            "outbound_orders", "outbound_rules", "owners", "receipt_counts", "receipts", "relocation_proposals", "reservations",
            "serial_units", "settings", "stock_balances", "stock_movements", "task_assignment_modes", "task_dependencies",
            "task_events", "tasks", "units_of_measure", "uom_conversions", "variant_profiles", "warehouse_layouts",
            "warehouse_shift_schedules", "warehouse_shifts", "warehouses"),

        // Rebanada 5: compras, proveedores, mayoristas y vínculos que apuntan a otra empresa, y Shopify (decisión D4 del spec
        // 2026-12-09: desinstalar la app es una baja en un proveedor, como la de WhatsApp).
        .. InSchema(
            "shopify", "city_correction_jobs", "city_corrections", "custom_line_mappings", "order_edits", "order_pushes", "orders",
            "product_imports", "product_links", "stores"),
        .. InSchema("purchases", "order_number_counters", "purchase_orders", "settings"),
        new("purchases", "purchase_orders", "supplier_tenant_id"),
        .. InSchema("suppliers", "suppliers"),
        new("suppliers", "suppliers", "linked_tenant_id"),
        .. InSchema("wholesale", "distributors", "price_lists"),
        new("wholesale", "distributors", "distributor_tenant_id"),
        new("wholesale", "distributor_invitations", "reserved_tenant_id"),
        new("integrations", "shopify_installs", "initiated_tenant_id"),

        // Sin rebanada asignada en la necesidad: agenda, soporte, conexiones de integraciones y ciudades sin resolver.
        .. InSchema("geography", "unresolved_city_occurrences", "unresolved_foreign_city_occurrences"),
        .. InSchema(
            "scheduling", "appointments", "availability_blocks", "closures", "locations", "resources", "services", "sessions",
            "settings"),
        .. InSchema(
            "support", "consents", "form_versions", "legal_acceptances", "legal_document_versions", "legal_text_versions",
            "tenant_settings", "ticket_access", "ticket_attachments", "ticket_events", "ticket_messages", "ticket_notes",
            "ticket_replies", "ticket_reply_documents", "ticket_surveys", "ticket_types", "tickets", "unassigned_alerts",
            "unclassified_messages"),
    ];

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

        // Integrations (D1 del spec 2026-12-09): su purgador borra sólo las conexiones de Siigo y de Coordinadora. Cualquier otra
        // (WhatsApp, Instagram, Zenvia, Shopify, API externa, claves de IA) tiene una baja en el proveedor que no es de esta
        // rebanada y sigue bloqueando. Las rutas cuelgan de las conexiones, así que no se preguntan aparte. No es una entrada de
        // Tables: la prueba de cobertura contaría la tabla dos veces (también está en el purgador).
        var otherConnection = await tenancy.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM integrations.connections
                WHERE tenant_id = {tenantId} AND provider_key NOT IN ('siigo', 'coordinadora')) AS "Value"
            """).SingleAsync(cancellationToken);
        if (otherConnection)
        {
            found.Add("integrations.connections.tenant_id (provider_key fuera de siigo y coordinadora)");
        }

        return found;
    }

    public async Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var row = await tenancy.Database.SqlQuery<CountRow>($"""
            SELECT
                (SELECT count(*) FROM payroll.periods WHERE tenant_id = {tenantId})::int AS "PayrollPeriods",
                (SELECT count(*) FROM messaging.conversations WHERE tenant_id = {tenantId})::int AS "Conversations"
            """).ToListAsync(cancellationToken);

        var counts = row[0];
        // Files lo cuenta el purgador de Storage.
        return TenantDataCounts.Zero with
        {
            PayrollPeriods = counts.PayrollPeriods, Conversations = counts.Conversations,
        };
    }

    private static IEnumerable<TenantDataTable> InSchema(string schema, params string[] tables) =>
        tables.Select(table => new TenantDataTable(schema, table));

    private sealed class CountRow
    {
        public int PayrollPeriods { get; init; }

        public int Conversations { get; init; }
    }
}
