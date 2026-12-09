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
/// </summary>
internal sealed class TenantDeletionPendingData(TenancyDbContext tenancy) : ITenantPendingData
{
    private static readonly TenantDataTable[] Pending =
    [
        // Rebanada 2: ventas y catálogo.
        .. InSchema(
            "catalog", "channel_price_lists", "option_definitions", "option_library_provisions", "price_list_overrides",
            "price_lists", "product_categories", "product_price_changes", "product_price_scales", "product_variants", "products",
            "tax_rates"),
        .. InSchema("companies", "companies", "company_withholding_tax_rates"),
        .. InSchema("coordinadora", "settings", "shipments"),
        .. InSchema(
            "customers", "client_classifications", "cuc_counters", "customer_billing_profile_tax_rates", "customer_notes",
            "customer_tags", "customer_tax_rates", "customer_withholding_agent_cities", "customers", "data_consents", "tags"),
        .. InSchema(
            "pipeline", "deal_orders", "deal_quotations", "deal_stage_history", "deals", "pipelines", "reasons",
            "triage_decisions"),
        .. InSchema("pos", "cash_sessions", "sale_number_counters", "sales"),
        .. InSchema(
            "quotations", "carrier_names", "carriers", "document_numbering_formats", "export_jobs", "order_number_counters",
            "orders", "orders_export_layouts", "pdf_payment_account", "pdf_sections", "quotation_number_counters", "quotation_pdfs",
            "quotations", "tenant_whatsapp_channels"),
        new("quotations", "orders", "buyer_tenant_id"),
        .. InSchema(
            "shopify", "city_correction_jobs", "city_corrections", "custom_line_mappings", "order_edits", "order_pushes", "orders",
            "product_imports", "product_links", "stores"),
        .. InSchema(
            "siigo", "call_failures", "invoice_batch_items", "invoice_batches", "invoices", "payment_links", "seller_links",
            "settings", "tax_links", "variant_links", "withholding_links"),
        .. InSchema("store", "order_consents", "store_currencies", "store_domains", "stores"),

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

        // Rebanada 5: compras, proveedores, mayoristas y vínculos que apuntan a otra empresa.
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
        .. InSchema("integrations", "connection_routes", "connections"),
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

        return found;
    }

    public async Task<TenantDataCounts> CountAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var row = await tenancy.Database.SqlQuery<CountRow>($"""
            SELECT
                (SELECT count(*) FROM siigo.invoices WHERE tenant_id = {tenantId})::int AS "Invoices",
                (SELECT count(*) FROM quotations.orders WHERE tenant_id = {tenantId})::int AS "Orders",
                ((SELECT count(*) FROM quotations.order_payment_proofs p
                    JOIN quotations.orders o ON o.id = p.order_id WHERE o.tenant_id = {tenantId})
                 + (SELECT count(*) FROM pos.sale_payments p
                    JOIN pos.sales s ON s.id = p.sale_id WHERE s.tenant_id = {tenantId}))::int AS "Payments",
                (SELECT count(*) FROM payroll.periods WHERE tenant_id = {tenantId})::int AS "PayrollPeriods",
                (SELECT count(*) FROM customers.customers WHERE tenant_id = {tenantId})::int AS "Customers",
                (SELECT count(*) FROM catalog.products WHERE tenant_id = {tenantId})::int AS "Products",
                (SELECT count(*) FROM quotations.quotations WHERE tenant_id = {tenantId})::int AS "Quotations",
                (SELECT count(*) FROM messaging.conversations WHERE tenant_id = {tenantId})::int AS "Conversations"
            """).ToListAsync(cancellationToken);

        var counts = row[0];
        // Files lo cuenta el purgador de Storage.
        return new TenantDataCounts(
            counts.Invoices, counts.Orders, counts.Payments, counts.PayrollPeriods, counts.Customers, counts.Products,
            counts.Quotations, counts.Conversations, Files: 0);
    }

    private static IEnumerable<TenantDataTable> InSchema(string schema, params string[] tables) =>
        tables.Select(table => new TenantDataTable(schema, table));

    private sealed class CountRow
    {
        public int Invoices { get; init; }

        public int Orders { get; init; }

        public int Payments { get; init; }

        public int PayrollPeriods { get; init; }

        public int Customers { get; init; }

        public int Products { get; init; }

        public int Quotations { get; init; }

        public int Conversations { get; init; }
    }
}
