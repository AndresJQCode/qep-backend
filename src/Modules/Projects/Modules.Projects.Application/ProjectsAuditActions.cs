namespace Modules.Projects.Application;

/// <summary>Las acciones y los recursos que Proyectos escribe en <c>audit.entries</c>.</summary>
internal static class ProjectsAuditActions
{
    public const string RolesReplaced = "projects.roles.replaced";

    // Tarjeta 672. Sólo nombres de campos, nunca la cifra.
    public const string RoleCostSet = "projects.role_cost.set";

    public const string ServiceTypeCreated = "projects.service_type.created";

    public const string ServiceTypeUpdated = "projects.service_type.updated";

    public const string ServiceTypeArchived = "projects.service_type.archived";

    public const string ServiceTypeRestored = "projects.service_type.restored";

    public const string ScopeTemplateCreated = "projects.scope_template.created";

    public const string ScopeTemplateUpdated = "projects.scope_template.updated";

    public const string ScopeTemplateDeleted = "projects.scope_template.deleted";

    public const string ProjectCreated = "projects.project.created";

    public const string ProjectPaused = "projects.project.paused";

    public const string ProjectResumed = "projects.project.resumed";

    public const string ProjectClosed = "projects.project.closed";

    public const string ProjectCancelled = "projects.project.cancelled";

    public const string ProjectReopened = "projects.project.reopened";

    public const string ProjectUpdated = "projects.project.updated";

    /// <summary>Se fijó o se reemplazó la línea base del cronograma (tarjeta 788).</summary>
    public const string ProjectBaselineSet = "projects.project.baseline_set";

    public const string OptionalPhaseAdded = "projects.project.optional_phase_added";

    // Tarjeta 638. No se llama como el código de error projects.project.advance_not_pending; el motivo no viaja: queda en project_advance_waivers.
    public const string ProjectAdvanceWaived = "projects.project.advance_waived";

    // Tarjeta 645. Sólo lleva el nombre del campo «team»: ni las tarifas ni los nombres de las personas.
    public const string TeamReplaced = "projects.team.replaced";

    // Tarjeta 650: día de corte, empresa que factura y cuenta. Sólo nombres de campos.
    public const string BillingSettingsUpdated = "projects.billing_settings.updated";

    public const string StoryUpdated = "projects.story.updated";

    public const string StoryMoved = "projects.story.moved";

    public const string StoryCreated = "projects.story.created";

    public const string StoryDeleted = "projects.story.deleted";

    public const string EpicCreated = "projects.epic.created";

    public const string EpicRenamed = "projects.epic.renamed";

    // Tarjeta 802: sólo nombres de campos (la fecha, quién aceptó y la nota).
    public const string EpicDeliveryRecorded = "projects.epic.delivery_recorded";

    public const string EpicDeliveryReverted = "projects.epic.delivery_reverted";

    public const string TimerStarted = "projects.timer.started";

    public const string TimerStopped = "projects.timer.stopped";

    public const string TimeEntryCreated = "projects.time_entry.created";

    public const string TimeEntryUpdated = "projects.time_entry.updated";

    public const string TimeEntryDeleted = "projects.time_entry.deleted";

    public const string ChargeCreated = "projects.charge.created";

    public const string ChargeVoided = "projects.charge.voided";

    public const string MilestoneVoided = "projects.milestone.voided";

    // No se llaman projects.charge.invoiced ni projects.charge.paid: esos textos ya son códigos de error.
    public const string ChargeInvoiceSet = "projects.charge.invoice_set";

    public const string ChargeInvoiceRemoved = "projects.charge.invoice_removed";

    public const string ChargePaymentSet = "projects.charge.payment_set";

    public const string ChargePaymentRemoved = "projects.charge.payment_removed";

    // Las tres del borrador por horas (tarjeta 651).
    public const string ChargeLinesSet = "projects.charge.lines_set";

    public const string ChargeConfirmed = "projects.charge.confirmed";

    public const string ChargeDeleted = "projects.charge.deleted";

    // La prefactura de un cobro (tarjeta 658). Sólo nombres de campos.
    public const string PreInvoiceGenerated = "projects.pre_invoice.generated";

    public const string PreInvoiceAccountSet = "projects.pre_invoice.account_set";

    public const string PreInvoiceResponded = "projects.pre_invoice.responded";

    public const string PreInvoiceVoided = "projects.pre_invoice.voided";

    // El envío por correo (tarjeta 659): el primero, un reenvío y el que el proveedor rechazó.
    public const string PreInvoiceSent = "projects.pre_invoice.sent";

    public const string PreInvoiceResent = "projects.pre_invoice.resent";

    public const string PreInvoiceSendFailed = "projects.pre_invoice.send_failed";

    // La orden de compra del cliente (tarjeta 664): sólo nombres de campos. Asignarla o quitarla audita el cobro.
    public const string ClientPurchaseOrderCreated = "projects.client_purchase_order.created";

    public const string ClientPurchaseOrderVoided = "projects.client_purchase_order.voided";

    public const string ChargePurchaseOrderSet = "projects.charge.purchase_order_set";

    public static class Resources
    {
        public const string ClientPurchaseOrder = "client_purchase_order";

        // La lista de roles es un solo recurso por tenant: el resourceId es el tenant.
        public const string RoleList = "role_list";

        public const string Role = "role";

        public const string ServiceType = "service_type";

        public const string ScopeTemplate = "scope_template";

        public const string Project = "project";

        public const string Story = "story";

        public const string Epic = "epic";

        public const string Timer = "timer";

        public const string TimeEntry = "time_entry";

        public const string Charge = "charge";

        public const string PreInvoice = "pre_invoice";

        public const string Milestone = "milestone";
    }
}
