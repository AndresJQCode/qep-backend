namespace ArchitectureTests;

/// <summary>Cómo se contesta una de las dos guardas de un worker periódico (tarjeta 594).</summary>
public enum GuardKind
{
    /// <summary>La aplica <c>TenantSweep</c>: el worker lo llama. La prueba lo comprueba en el IL.</summary>
    Sweep,

    /// <summary>La aplica otro tipo (un procesador, un directorio). La prueba comprueba en el IL que ese tipo hace la pregunta.</summary>
    AppliedBy,

    /// <summary>El worker no la necesita, y el motivo dice por qué. Nunca es el cajón de una brecha.</summary>
    NotNeeded,

    /// <summary>Brecha conocida: hace falta y nadie la hace. Lleva su tarjeta. La lista está congelada y sólo puede encoger.</summary>
    Gap,
}

/// <summary>La respuesta a una guarda. Se construye con las fábricas, que dejan clara la forma de cada una.</summary>
/// <param name="Asks">Sólo en <see cref="GuardKind.AppliedBy"/>: «Tipo.Método» que cada tipo de <paramref name="Types"/> llama, como lo resuelve el IL.</param>
/// <param name="Types">Sólo en <see cref="GuardKind.AppliedBy"/>: nombres completos de quienes hacen la pregunta.</param>
/// <param name="Reason">En <see cref="GuardKind.NotNeeded"/> y <see cref="GuardKind.Gap"/>: por qué.</param>
public sealed record GuardAnswer(GuardKind Kind, string Asks, IReadOnlyList<string> Types, string Reason)
{
    public static GuardAnswer Sweep { get; } = new(GuardKind.Sweep, string.Empty, [], string.Empty);

    public static GuardAnswer AppliedBy(string asks, params string[] types) => new(GuardKind.AppliedBy, asks, types, string.Empty);

    public static GuardAnswer NotNeeded(string reason) => new(GuardKind.NotNeeded, string.Empty, [], reason);

    public static GuardAnswer Gap(string reason) => new(GuardKind.Gap, string.Empty, [], reason);
}

/// <param name="TypeFullName">El <c>BackgroundService</c> periódico, por nombre completo: casi todos son <c>internal</c> de su módulo.</param>
/// <param name="Deletion">La guarda de eliminación pedida (<c>ITenantDeletionState</c>).</param>
/// <param name="Module">La guarda del módulo apagado (<c>ITenantModules</c> o el puerto de estado de su módulo).</param>
public sealed record PeriodicWorkerEntry(string TypeFullName, GuardAnswer Deletion, GuardAnswer Module);

/// <summary>
/// Tarjeta 594: los 45 workers periódicos de <c>src/</c> y qué hace cada uno con las dos guardas de la empresa de un tenant: la eliminación
/// pedida y el módulo apagado. La razón principal de la tarjeta no es repetir menos código sino que no se pueda olvidar una guarda (el aviso
/// del cronómetro nació sin revisar si Proyectos estaba prendido, tarjeta iO8f9mKp). Lo exige <c>PeriodicWorkerGuardInventoryTests</c>: un
/// periódico nuevo sin entrada rompe la prueba, y quien lo agrega contesta las dos preguntas en el mismo commit.
/// <para>Un worker de cola descubre el tenant al reclamar la fila y su procesador ya pregunta ahí; meterlo en <c>TenantSweep</c> cambiaría
/// reclamos y transacciones. Por eso <see cref="GuardKind.AppliedBy"/> nombra al tipo que pregunta. Las brechas
/// (<see cref="GuardKind.Gap"/>) no se arreglan en la tarjeta 594: cada una va a una tarjeta aparte.</para>
/// </summary>
public static class PeriodicWorkerGuardInventory
{
    private const string Deletion = "ITenantDeletionState.IsDeletionRequestedAsync";
    private const string Modules = "ITenantModules.FindAsync";
    private const string TenantStatus = "ITenantDirectory.GetStatusAsync";

    private const string Retention =
        "Retención: un DELETE o UPDATE por fecha sobre filas viejas; correr sobre una empresa con la eliminación pedida no escribe nada nuevo de ella.";

    private const string GapCard =
        "Brecha conocida del inventario de la tarjeta 594 («Brechas de guardas»); no se arregla en esa rama: tarjeta aparte, por abrir.";

    private const string UndecidedCard =
        "Sin guarda de módulo y sin una regla escrita que diga si hace falta (inventario de la tarjeta 594); se resuelve en una tarjeta de deuda, por abrir.";

    // Verificado contra el código el 2026-12-22, rama chore/periodic-workers-common-594 (45 periódicos). Los cinco que recorren tenants uno
    // a uno (Hr, Loans, ServiceContracts, Projects y Support) pasan a TenantSweep al migrarse.
    public static readonly IReadOnlyList<PeriodicWorkerEntry> Workers =
    [
        // --- Bootstrapper ---
        new("Bootstrapper.Observability.QueueSamplerWorker",
            GuardAnswer.NotNeeded("Sólo mide la profundidad de las colas: no escribe ninguna fila de una empresa."),
            GuardAnswer.NotNeeded("Sólo mide la profundidad de las colas: no depende de un módulo.")),
        new("Bootstrapper.Realtime.RealtimePresenceSweeper",
            GuardAnswer.NotNeeded("Reentrega presencia a sus propias conexiones: estado del pod, no escribe filas."),
            GuardAnswer.NotNeeded("Reentrega presencia a sus propias conexiones: estado del pod, no depende de un módulo.")),
        new("Bootstrapper.Valkey.Presence.AppPresenceHeartbeatWorker",
            GuardAnswer.NotNeeded("Latido del pod (ZADD en Valkey): estado del pod, no escribe filas de una empresa."),
            GuardAnswer.NotNeeded("Latido del pod (ZADD en Valkey): no depende de un módulo.")),
        new("Bootstrapper.Valkey.Presence.PresenceHeartbeatWorker",
            GuardAnswer.NotNeeded("Latido del pod (ZADD en Valkey): estado del pod, no escribe filas de una empresa."),
            GuardAnswer.NotNeeded("Latido del pod (ZADD en Valkey): no depende de un módulo.")),

        // --- Ai, ApiAccess, Automations y Buyers ---
        new("Modules.Ai.Infrastructure.AiInboxWorker",
            GuardAnswer.AppliedBy(Deletion, "Modules.Ai.Application.AiInboxProcessor", "Modules.Ai.Application.AiSessionSweeper"),
            GuardAnswer.AppliedBy("IAiModuleStatus.IsEnabledAsync", "Modules.Ai.Application.AiInboxProcessor")),
        new("Modules.Ai.Infrastructure.AiModelWorker",
            GuardAnswer.AppliedBy(Deletion, "Modules.Ai.Infrastructure.AiModelWorker"),
            GuardAnswer.AppliedBy(Modules, "Modules.Ai.Application.CopilotJobProcessor")),
        new("Modules.ApiAccess.Infrastructure.ApiKeyRequestPurgeWorker", GuardAnswer.NotNeeded(Retention), GuardAnswer.NotNeeded(Retention)),
        new("Modules.Automations.Infrastructure.Engine.AutomationInboxWorker",
            GuardAnswer.AppliedBy(Deletion, "Modules.Automations.Application.Engine.RunProcessor"),
            GuardAnswer.AppliedBy("IAutomationsModuleStatus.IsEnabledAsync", "Modules.Automations.Application.Engine.RunProcessor")),
        new("Modules.Buyers.Infrastructure.BuyerHousekeepingWorker", GuardAnswer.NotNeeded(Retention), GuardAnswer.NotNeeded(Retention)),

        // --- Hr, Loans, ServiceContracts, Projects y Support ---
        // Los tres primeros preguntan por el estado de la empresa (Active), no por la solicitud: Tenant.RequestDeletion exige Suspended, así
        // que una empresa con la eliminación pedida nunca está Active (spec 2026-12-10 tenant-deletion-payroll-wms). Pasan a TenantSweep.
        new("Modules.Hr.Infrastructure.Reminders.HrMedicalExamsReminderWorker",
            GuardAnswer.AppliedBy(
                TenantStatus,
                "Modules.Hr.Infrastructure.Reminders.HrMedicalExamsReminderProcessor",
                "Modules.Hr.Infrastructure.Reminders.HrBirthdayNoticesProcessor"),
            GuardAnswer.AppliedBy(
                Modules,
                "Modules.Hr.Infrastructure.Reminders.HrMedicalExamsReminderProcessor",
                "Modules.Hr.Infrastructure.Reminders.HrBirthdayNoticesProcessor")),
        new("Modules.Loans.Infrastructure.Generation.LoansGenerationWorker",
            GuardAnswer.AppliedBy(TenantStatus, "Modules.Loans.Infrastructure.Generation.LoansGenerationProcessor"),
            GuardAnswer.AppliedBy(Modules, "Modules.Loans.Infrastructure.Generation.LoansGenerationProcessor")),
        new("Modules.ServiceContracts.Infrastructure.Reminders.ServiceContractsReminderWorker",
            GuardAnswer.AppliedBy(TenantStatus, "Modules.ServiceContracts.Infrastructure.Reminders.ServiceContractsReminderProcessor"),
            GuardAnswer.AppliedBy(Modules, "Modules.ServiceContracts.Infrastructure.Reminders.ServiceContractsReminderProcessor")),
        new("Modules.Projects.Infrastructure.ProjectsTimerRunningLongWorker",
            GuardAnswer.AppliedBy(Deletion, "Modules.Projects.Infrastructure.ProjectsTimerRunningLongWorker"),
            GuardAnswer.AppliedBy(Modules, "Modules.Projects.Infrastructure.ProjectsTimerRunningLongWorker")),
        new("Modules.Support.Infrastructure.SupportUnassignedAlertWorker",
            GuardAnswer.AppliedBy(Deletion, "Modules.Support.Infrastructure.SupportUnassignedAlertWorker"),
            GuardAnswer.AppliedBy(Modules, "Modules.Support.Infrastructure.SupportUnassignedAlertWorker")),
        new("Modules.Support.Infrastructure.SupportAutoCloseWorker",
            GuardAnswer.AppliedBy(Deletion, "Modules.Support.Application.SupportAutoCloser"),
            GuardAnswer.Gap("SupportAutoCloser cierra tickets y publica en el hilo con el módulo Soporte apagado. " + GapCard)),
        new("Modules.Support.Infrastructure.SupportThreadFollowWorker",
            GuardAnswer.AppliedBy(Deletion, "Modules.Support.Application.SupportThreadFollower"),
            GuardAnswer.Gap("SupportThreadFollower vincula mensajes y reabre tickets con el módulo Soporte apagado. " + GapCard)),

        // --- Integrations y Shopify ---
        new("Modules.Integrations.Infrastructure.Meta.InstagramTokenRefreshWorker",
            GuardAnswer.Gap("Refresca el token, o marca la conexión, audita y publica, con la eliminación de la empresa pedida. " + GapCard),
            GuardAnswer.NotNeeded("Mantenimiento del token de la conexión: con el módulo apagado el token se mantiene vivo para poder prenderlo otra vez.")),
        new("Modules.Integrations.Infrastructure.SecretProtection.ConnectionSecretRekeyWorker",
            GuardAnswer.NotNeeded("Mantenimiento de la llave de los secretos: no cambia ningún valor ni publica nada."),
            GuardAnswer.NotNeeded("Mantenimiento de la llave de los secretos: no cambia ningún valor ni publica nada.")),
        new("Modules.Integrations.Infrastructure.Shopify.ShopifyInstallSweeper",
            GuardAnswer.NotNeeded("Una instalación a medias no es de ningún tenant, y la barre un DELETE por fecha."),
            GuardAnswer.NotNeeded("Una instalación a medias no es de ningún tenant, y la barre un DELETE por fecha.")),
        new("Modules.Integrations.Infrastructure.Shopify.ShopifyTokenRefreshWorker",
            GuardAnswer.Gap(
                "Refresca el token, o marca la conexión, audita y publica, con la eliminación pedida. Matiz: la baja ante Shopify necesita un token "
                + "vigente (token_expired si venció), así que la guarda ingenua puede dañar esa baja; la tarjeta decide si se exime. " + GapCard),
            GuardAnswer.NotNeeded("Mantenimiento del token de la conexión, como el de Instagram: con el módulo apagado el token se mantiene vivo.")),
        new("Modules.Shopify.Infrastructure.Workers.ShopifyCityCorrectionWorker",
            GuardAnswer.AppliedBy(Deletion, "Modules.Shopify.Application.ShopifyCityCorrectionProcessor"),
            GuardAnswer.Gap(UndecidedCard)),
        new("Modules.Shopify.Infrastructure.Workers.ShopifyOrderPushWorker",
            GuardAnswer.AppliedBy(Deletion, "Bootstrapper.ShopifyConnectionDirectory"),
            GuardAnswer.AppliedBy(Modules, "Bootstrapper.ShopifyConnectionDirectory")),
        new("Modules.Shopify.Infrastructure.Workers.ShopifyReconcileWorker",
            GuardAnswer.AppliedBy(Deletion, "Bootstrapper.ShopifyConnectionDirectory"),
            GuardAnswer.AppliedBy(Modules, "Bootstrapper.ShopifyConnectionDirectory")),
        new("Modules.Shopify.Infrastructure.Workers.ShopifyWebhookDeliveryPurgeWorker", GuardAnswer.NotNeeded(Retention), GuardAnswer.NotNeeded(Retention)),

        // --- Messaging, Notifications y Scheduling ---
        new("Modules.Messaging.Infrastructure.CustomerDeletion.CustomerMediaPurgeWorker",
            GuardAnswer.NotNeeded("Sólo borra en R2 y marca su inbox: no escribe filas nuevas de la empresa."),
            GuardAnswer.NotNeeded("Sólo borra en R2 y marca su inbox: no depende de un módulo.")),
        new("Modules.Messaging.Infrastructure.Coexistence.HistorySyncRequestWorker",
            GuardAnswer.AppliedBy(Deletion, "Modules.Messaging.Infrastructure.Coexistence.HistorySyncRequestProcessor"),
            GuardAnswer.Gap(UndecidedCard)),
        new("Modules.Messaging.Infrastructure.Webhook.WebhookPurgeWorker", GuardAnswer.NotNeeded(Retention), GuardAnswer.NotNeeded(Retention)),
        new("Modules.Notifications.Infrastructure.HrBirthdays.HrBirthdayDeliveryWorker",
            GuardAnswer.AppliedBy(Deletion, "Modules.Notifications.Infrastructure.HrBirthdays.HrBirthdayDeliveryProcessor"),
            GuardAnswer.Gap(UndecidedCard)),
        new("Modules.Notifications.Infrastructure.InApp.InAppNotificationRetentionWorker", GuardAnswer.NotNeeded(Retention), GuardAnswer.NotNeeded(Retention)),
        new("Modules.Notifications.Infrastructure.TaskNotices.TaskNoticeEscalationWorker",
            GuardAnswer.AppliedBy(Deletion, "Modules.Notifications.Infrastructure.TaskNotices.TaskNoticeEscalationProcessor"),
            GuardAnswer.Gap(UndecidedCard)),
        new("Modules.Scheduling.Infrastructure.Reminders.AppointmentReminderWorker",
            GuardAnswer.AppliedBy(Deletion, "Modules.Scheduling.Infrastructure.Reminders.AppointmentReminderProcessor"),
            GuardAnswer.AppliedBy(Modules, "Modules.Scheduling.Infrastructure.Reminders.AppointmentReminderProcessor")),

        // --- Platform, Quotations, Storage y Tenancy ---
        new("Modules.Platform.Infrastructure.Retention.RequestFailurePurgeWorker", GuardAnswer.NotNeeded(Retention), GuardAnswer.NotNeeded(Retention)),
        new("Modules.Quotations.Infrastructure.Expiration.QuotationExpirationWorker",
            GuardAnswer.AppliedBy(Deletion, "Modules.Quotations.Infrastructure.Expiration.QuotationExpirationProcessor"),
            GuardAnswer.Gap(UndecidedCard)),
        new("Modules.Quotations.Infrastructure.Retention.OrderBrowserIpPurgeWorker", GuardAnswer.NotNeeded(Retention), GuardAnswer.NotNeeded(Retention)),
        new("Modules.Storage.Infrastructure.ObjectStorage.StagingCleanupWorker",
            GuardAnswer.NotNeeded("Retención: borra por edad lo que quedó en el área de paso; no escribe filas de una empresa."),
            GuardAnswer.NotNeeded("Retención: borra por edad lo que quedó en el área de paso; no depende de un módulo.")),
        new("Modules.Storage.Infrastructure.PaymentProofs.PaymentProofMoveWorker",
            GuardAnswer.Gap("PaymentProofMoveProcessor y PaymentProofDetachProcessor cambian archivos de la empresa con la eliminación pedida. " + GapCard),
            GuardAnswer.NotNeeded("Un comprobante de pago se mueve aunque se apague el módulo: el archivo ya es del pedido.")),
        new("Modules.Storage.Infrastructure.PaymentProofs.PaymentProofOrphanCleanupWorker",
            GuardAnswer.NotNeeded("Limpieza por edad de comprobantes huérfanos: no escribe filas nuevas de una empresa."),
            GuardAnswer.NotNeeded("Limpieza por edad de comprobantes huérfanos: no depende de un módulo.")),
        new("Modules.Storage.Infrastructure.ProductImages.ProductImageReleaseWorker",
            GuardAnswer.Gap("ProductImageReleaseProcessor purga archivos y audita con la eliminación de la empresa pedida. " + GapCard),
            GuardAnswer.NotNeeded("Soltar un archivo que ya nadie usa no depende del módulo.")),
        new("Modules.Storage.Infrastructure.UnreferencedFiles.UnreferencedFileSweepWorker",
            GuardAnswer.NotNeeded("Limpieza de archivos sin uso, con SKIP LOCKED: no escribe filas nuevas de una empresa."),
            GuardAnswer.NotNeeded("Limpieza de archivos sin uso: no depende de un módulo.")),
        new("Modules.Tenancy.Infrastructure.TenantDeletionWorker",
            GuardAnswer.NotNeeded("Es el worker que ejecuta la eliminación: con la guarda no haría nada."),
            GuardAnswer.NotNeeded("Es el worker que ejecuta la eliminación: corre aunque la empresa tenga los módulos apagados.")),

        // --- Wms ---
        new("Modules.Wms.Infrastructure.Workers.BalanceChangePublisher",
            GuardAnswer.Gap("Publica wms.balance.changed.v1 de la empresa con la eliminación pedida. " + GapCard),
            GuardAnswer.NotNeeded("Publica saldos que ya cambiaron: apagar el módulo no los deshace.")),
        new("Modules.Wms.Infrastructure.Workers.BalanceReconciliationWorker",
            GuardAnswer.NotNeeded("Sólo compara saldos con el ledger, una vez al día: no escribe filas de la empresa."),
            GuardAnswer.NotNeeded("Sólo compara saldos con el ledger: no cambia nada que dependa del módulo.")),
        new("Modules.Wms.Infrastructure.Workers.PartitionMaintenanceWorker",
            GuardAnswer.NotNeeded("Mantiene las particiones de la tabla: no escribe filas de una empresa."),
            GuardAnswer.NotNeeded("Mantiene las particiones de la tabla: no depende de un módulo.")),
        new("Modules.Wms.Infrastructure.Workers.TaskLeaseSweeper",
            GuardAnswer.NotNeeded("Sólo recorre filas que el purgador de la empresa borra (spec 2026-12-10 §2.6)."),
            GuardAnswer.NotNeeded("Sólo libera arriendos vencidos de tareas: no depende de un módulo.")),
        new("Modules.Wms.Infrastructure.Workers.WmsHousekeepingWorker", GuardAnswer.NotNeeded(Retention), GuardAnswer.NotNeeded(Retention)),
    ];

    /// <summary>
    /// Las brechas congeladas, «worker:guarda»: la lista sólo puede encoger. Arreglar una la saca de acá y de <see cref="Workers"/> en el mismo
    /// commit; una brecha nueva no entra sin cambiar esta lista, que es una decisión visible en el diff.
    /// </summary>
    public static readonly IReadOnlySet<string> FrozenGaps = new HashSet<string>(StringComparer.Ordinal)
    {
        "Modules.Support.Infrastructure.SupportAutoCloseWorker:module",
        "Modules.Support.Infrastructure.SupportThreadFollowWorker:module",
        "Modules.Integrations.Infrastructure.Meta.InstagramTokenRefreshWorker:deletion",
        "Modules.Integrations.Infrastructure.Shopify.ShopifyTokenRefreshWorker:deletion",
        "Modules.Shopify.Infrastructure.Workers.ShopifyCityCorrectionWorker:module",
        "Modules.Messaging.Infrastructure.Coexistence.HistorySyncRequestWorker:module",
        "Modules.Notifications.Infrastructure.HrBirthdays.HrBirthdayDeliveryWorker:module",
        "Modules.Notifications.Infrastructure.TaskNotices.TaskNoticeEscalationWorker:module",
        "Modules.Quotations.Infrastructure.Expiration.QuotationExpirationWorker:module",
        "Modules.Storage.Infrastructure.PaymentProofs.PaymentProofMoveWorker:deletion",
        "Modules.Storage.Infrastructure.ProductImages.ProductImageReleaseWorker:deletion",
        "Modules.Wms.Infrastructure.Workers.BalanceChangePublisher:deletion",
    };
}
