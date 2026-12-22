# Inventario de los workers periódicos (tarjeta 594)

Verificado leyendo el código en `chore/periodic-workers-common-594` (base `a463956fb`). El diseño está en
[`2026-12-22-periodic-workers-594-design.md`](2026-12-22-periodic-workers-594-design.md).

## Cómo se contó

- Hay **81** clases que heredan de `BackgroundService` en `src/`, una por archivo.
- **45 son periódicas**: despiertan por un intervalo fijo. 41 crean su propio `PeriodicTimer` y 4 usan `WorkerLoop` de Wms. Por eso
  `git grep -lF 'new PeriodicTimer(' -- 'src/*.cs'` da 42 archivos: los 41 y `WorkerLoop.cs`.
- **31 esperan sólo un timbre** con `DoorbellPolling`. `AutomationInboxWorker` usa las dos cosas y cuenta como periódica.
- **5 no son periódicas.**

La tarjeta decía 46 con `PeriodicTimer`: varios archivos sólo lo nombran en un comentario (`CampaignDispatchWorker`,
`ScheduledMessageWorker`, `ExportJobWorker`, `BuyerSignupRequestedWorker`, `HrDocumentReleaseWorker`).

## Cómo leer las tablas

- **Primer tick:** «ya» = corre al arrancar; «espera» = corre al cumplirse el primer intervalo; «tras N» = espera N y corre.
- **Recorrido:** «por tenant» = lista tenants y trabaja uno a uno; «cola» = reclama filas de cualquier tenant; «global» = una
  sentencia o una tarea que no distingue tenant; «pod» = estado de su propio pod.
- **Eliminación / Módulo:** quién pregunta `ITenantDeletionState` / `ITenantModules`. «—» = nadie, y no hace falta (motivo en Notas).
  **BRECHA** = nadie, y sí hace falta. «sin guarda» = nadie, y falta decidir si hace falta.
- **Cancelación ajena:** qué pasa con un `OperationCanceledException` que no viene del apagado (un timeout HTTP). «sigue» = se registra
  y el worker sigue; «**muere**» = el ciclo termina en silencio y no vuelve hasta reiniciar el pod; «**sale**» = la excepción sale de
  `ExecuteAsync`, y con el comportamiento por defecto de .NET (`StopHost`) detiene el host.
- Los demás errores del tick se registran y el worker sigue, salvo donde la fila dice otra cosa.
- **Réplicas:** la marca que evita el trabajo doble. El detalle está en `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`.

## Los 45 periódicos

### Bootstrapper (4)

| # | Archivo (`src/Bootstrapper/`) | Intervalo | Primer tick | Recorrido | Eliminación | Módulo | Cancelación ajena | Réplicas | Notas |
|---|---|---|---|---|---|---|---|---|---|
| 1 | `Observability/QueueSamplerWorker.cs` | 15 s | ya | global | — | — | aislada por cola; **sale** si falla el liderazgo | líder en Valkey | Sólo mide colas. No tiene `catch (Exception)` en el tick: cualquier error de `leadership.TryLeadAsync` también sale |
| 2 | `Realtime/RealtimePresenceSweeper.cs` | 5 s | espera | pod | — | — | **sale** | por pod | Reentrega presencia a sus propias conexiones; no escribe filas |
| 3 | `Valkey/Presence/AppPresenceHeartbeatWorker.cs` | 30 s | espera | pod | — | — | **sale** | por pod, `ZADD` | Sin `catch (Exception)` ni logger: confía en que `ValkeyGateway` no lanza. `PeriodicTimer` con `TimeProvider` |
| 4 | `Valkey/Presence/PresenceHeartbeatWorker.cs` | 30 s | espera | pod | — | — | **sale** | por pod, `ZADD` | Igual que el anterior |

### Ai, ApiAccess, Automations y Buyers (5)

| # | Archivo (`src/Modules/`) | Intervalo | Primer tick | Recorrido | Eliminación | Módulo | Cancelación ajena | Réplicas | Notas |
|---|---|---|---|---|---|---|---|---|---|
| 5 | `Ai/Modules.Ai.Infrastructure/AiInboxWorker.cs` | `Ai:Workers:PollSeconds` (1 s) | ya | cola + barridos | `AiInboxProcessor`, `AiSessionSweeper`, SQL de `AiDelegationSweep` | `AiInboxProcessor` (`IAiModuleStatus`) | sigue | `SKIP LOCKED` con lease | Con `Enabled = false` no arranca. Tres barridos con su propio vencimiento en memoria. La retención del copiloto borra por fecha |
| 6 | `Ai/Modules.Ai.Infrastructure/AiModelWorker.cs` | `Ai:Workers:PollSeconds` (1 s) | ya | cola | el worker, por trabajo | `CopilotJobProcessor` en los del copiloto; los de sesión los cierra el barrido de `AiInboxWorker` | sigue | `SKIP LOCKED` con lease | `ModelParallelism` (4) carriles, cada uno con su ciclo |
| 7 | `ApiAccess/Modules.ApiAccess.Infrastructure/ApiKeyRequestPurgeWorker.cs` | 24 h | ya | global | — | — | sigue | `DELETE` por fecha | Retención |
| 8 | `Automations/Modules.Automations.Infrastructure/Engine/AutomationInboxWorker.cs` | `AbandonSweepMinutes` (10) y `SimulationSweepMinutes` (10) | espera | cola + global | `RunProcessor` | `RunProcessor` (`IAutomationsModuleStatus`) al procesar | sigue | `SKIP LOCKED` con lease | Tres ciclos: uno de timbre, que no cambia, y dos periódicos. El abandono no mira el módulo: cierra corridas viejas |
| 9 | `Buyers/Modules.Buyers.Infrastructure/BuyerHousekeepingWorker.cs` | 1 h | ya | global | — | — | sigue | `DELETE` por fecha | Retención. Cada paso aislado |

### Hr, Loans, ServiceContracts, Projects y Support (7)

| # | Archivo (`src/Modules/`) | Intervalo | Primer tick | Recorrido | Eliminación | Módulo | Cancelación ajena | Réplicas | Notas |
|---|---|---|---|---|---|---|---|---|---|
| 10 | `Hr/Modules.Hr.Infrastructure/Reminders/HrMedicalExamsReminderWorker.cs` | `Hr:SweepMinutes` (15) | espera | **por tenant** | por estado: los dos procesadores exigen `Active` | los dos procesadores | **muere** | `tenant_runs` por día | Dos corridas por tenant (exámenes y cumpleaños), cada una aislada |
| 11 | `Loans/Modules.Loans.Infrastructure/Generation/LoansGenerationWorker.cs` | `Loans:SweepMinutes` (15) | espera | **por tenant** | por estado: `LoansGenerationProcessor` exige `Active` | `LoansGenerationProcessor` | **muere** | `tenant_runs` por día | |
| 12 | `ServiceContracts/Modules.ServiceContracts.Infrastructure/Reminders/ServiceContractsReminderWorker.cs` | `SweepMinutes` (15) | espera | **por tenant** | por estado: `ServiceContractsReminderProcessor` exige `Active` | `ServiceContractsReminderProcessor` | **muere** | `tenant_runs` por día | |
| 13 | `Projects/Modules.Projects.Infrastructure/ProjectsTimerRunningLongWorker.cs` | `RunningLongTimerIntervalMinutes` (5) | ya | **por tenant** | el worker | el worker | sigue | `UPDATE … IS NULL` con el evento | Lee la hora en un scope del tick |
| 14 | `Support/Modules.Support.Infrastructure/SupportUnassignedAlertWorker.cs` | `UnassignedAlertIntervalMinutes` (5) | ya | **por tenant** | el worker | el worker (tarjeta 599) | sigue | `ON CONFLICT DO NOTHING` con el evento | Recorre ajustes de tenant, no ids sueltos |
| 15 | `Support/Modules.Support.Infrastructure/SupportAutoCloseWorker.cs` | `AutoCloseIntervalMinutes` (15) | ya | por ticket, paginado | `SupportAutoCloser` | **BRECHA** | sigue | versión del ticket | |
| 16 | `Support/Modules.Support.Infrastructure/SupportThreadFollowWorker.cs` | `FollowIntervalSeconds` (5) | ya | por mensaje | `SupportThreadFollower` | **BRECHA** | sigue | índices únicos | |

Los tres procesadores de las filas 10 a 12 no preguntan `ITenantDeletionState`, y está bien: `Tenant.RequestDeletion` exige `Suspended`,
así que una empresa con la eliminación pedida nunca está `Active`. Ya lo dejó escrito
`2026-12-10-tenant-deletion-payroll-wms-design.md`. En esos tres, un conjunto de módulos `null` (el tenant del stub) **bloquea**; en
Projects y Support **no bloquea**. Esa diferencia se conserva.

### Integrations y Shopify (8)

| # | Archivo (`src/Modules/`) | Intervalo | Primer tick | Recorrido | Eliminación | Módulo | Cancelación ajena | Réplicas | Notas |
|---|---|---|---|---|---|---|---|---|---|
| 17 | `Integrations/Modules.Integrations.Infrastructure/Meta/InstagramTokenRefreshWorker.cs` | `RefreshIntervalMinutes` (1440) | ya | por conexión | **BRECHA** | — | sigue | advisory lock | `FirstRunCompletion`. Con el módulo apagado el token se mantiene vivo para poder prenderlo otra vez |
| 18 | `Integrations/Modules.Integrations.Infrastructure/SecretProtection/ConnectionSecretRekeyWorker.cs` | `RekeyIntervalMinutes` (60) | ya | por lotes de conexiones | — | — | sigue | idempotente | `FirstRunCompletion`. Mantenimiento de la llave: no cambia ningún valor ni publica nada |
| 19 | `Integrations/Modules.Integrations.Infrastructure/Shopify/ShopifyInstallSweeper.cs` | 1 h | ya | global | — | — | sigue | `DELETE` por fecha | `FirstRunCompletion`. Una instalación no es de ningún tenant |
| 20 | `Integrations/Modules.Integrations.Infrastructure/Shopify/ShopifyTokenRefreshWorker.cs` | 5 min | ya | por conexión | **BRECHA** (con matiz, abajo) | — | sigue | advisory lock | `FirstRunCompletion` |
| 21 | `Shopify/Modules.Shopify.Infrastructure/Workers/ShopifyCityCorrectionWorker.cs` | 10 s | ya | cola | `ShopifyCityCorrectionProcessor` | sin guarda | sigue | lease por intento | |
| 22 | `Shopify/Modules.Shopify.Infrastructure/Workers/ShopifyOrderPushWorker.cs` | 10 s | ya | cola | `ShopifyConnectionDirectory` | `ShopifyConnectionDirectory` | sigue | lease de 2 min | Sin conexión operativa, el envío queda `Held` |
| 23 | `Shopify/Modules.Shopify.Infrastructure/Workers/ShopifyReconcileWorker.cs` | `IntervalMinutes` (10) | ya | por tienda | `ShopifyConnectionDirectory` | `ShopifyConnectionDirectory` | sigue | lease por tienda | Recorre conexiones: un tenant puede tener varias |
| 24 | `Shopify/Modules.Shopify.Infrastructure/Workers/ShopifyWebhookDeliveryPurgeWorker.cs` | 24 h | ya | global | — | — | sigue | `DELETE` por fecha | Retención |

### Messaging, Notifications y Scheduling (7)

| # | Archivo (`src/Modules/`) | Intervalo | Primer tick | Recorrido | Eliminación | Módulo | Cancelación ajena | Réplicas | Notas |
|---|---|---|---|---|---|---|---|---|---|
| 25 | `Messaging/Modules.Messaging.Infrastructure/CustomerDeletion/CustomerMediaPurgeWorker.cs` | 15 s | ya | cola (outbox) | — | — | sigue | reclamo en el inbox | Sólo borra en R2 y marca su inbox |
| 26 | `Messaging/Modules.Messaging.Infrastructure/HistorySync/HistorySyncRequestWorker.cs` | 10 s (`HistorySyncRequestSchedule`) | ya | cola | `HistorySyncRequestProcessor` | sin guarda | sigue | `SKIP LOCKED` con lease | Las pruebas reemplazan el intervalo |
| 27 | `Messaging/Modules.Messaging.Infrastructure/Webhook/WebhookPurgeWorker.cs` | `PurgeIntervalHours` (24) | ya | global | — | — | sigue | `DELETE` por fecha | Retención |
| 28 | `Notifications/Modules.Notifications.Infrastructure/HrBirthdays/HrBirthdayDeliveryWorker.cs` | 1 min | espera | cola | `LeasedClaimLoop` (Modules.Notifications.Infrastructure; tarjeta 600) | sin guarda | sigue | `SKIP LOCKED` con lease | Hasta 20 pasadas por tick |
| 29 | `Notifications/Modules.Notifications.Infrastructure/InApp/InAppNotificationRetentionWorker.cs` | 1 h | ya | global | — | — | sigue | `DELETE` por fecha | Retención de tres tablas |
| 30 | `Notifications/Modules.Notifications.Infrastructure/TaskNotices/TaskNoticeEscalationWorker.cs` | 1 min | espera | cola | `LeasedClaimLoop` (Modules.Notifications.Infrastructure; tarjeta 600) | sin guarda | sigue | `SKIP LOCKED` con lease | Hasta 20 pasadas por tick |
| 31 | `Scheduling/Modules.Scheduling.Infrastructure/Reminders/AppointmentReminderWorker.cs` | `ReminderPollSeconds` (60, mínimo 5) | espera | cola | `AppointmentReminderProcessor` | `AppointmentReminderProcessor` | sigue | reclamo por cita | Aquí un conjunto `null` bloquea |

### Platform, Quotations, Storage y Tenancy (9)

| # | Archivo (`src/Modules/`) | Intervalo | Primer tick | Recorrido | Eliminación | Módulo | Cancelación ajena | Réplicas | Notas |
|---|---|---|---|---|---|---|---|---|---|
| 32 | `Platform/Modules.Platform.Infrastructure/Retention/RequestFailurePurgeWorker.cs` | 24 h | ya | global | — | — | sigue | `DELETE` por fecha | Retención |
| 33 | `Quotations/Modules.Quotations.Infrastructure/Expiration/QuotationExpirationWorker.cs` | `ExpirationSweepMinutes` (60) | espera | por tenant dentro del procesador | `QuotationExpirationProcessor` | sin guarda | **muere** | versión | Todos los tenants se guardan en **un solo** `SaveChanges` |
| 34 | `Quotations/Modules.Quotations.Infrastructure/Retention/OrderBrowserIpPurgeWorker.cs` | `BrowserIpPurgeIntervalHours` (24) | ya | global | — | — | sigue | `UPDATE` por fecha | Retención |
| 35 | `Storage/Modules.Storage.Infrastructure/ObjectStorage/StagingCleanupWorker.cs` | `StagingCleanupMinutes` (60) | espera | global | **BRECHA** | — | sigue | borrado por edad | `StagingCleanupProcessor` (`TryPurgeUnclaimedSupportAttachmentAsync`, `TryPurgeUnattachedPaymentProofAsync`) purga archivos y publica auditoría (`storage.file.purged`) con el tenant |
| 36 | `Storage/Modules.Storage.Infrastructure/PaymentProofs/PaymentProofMoveWorker.cs` | 15 s | ya | cola (outbox) | **BRECHA** | — | sigue | clave del inbox | Dos pasos aislados: mover y soltar. Un comprobante se mueve aunque se apague el módulo |
| 37 | `Storage/Modules.Storage.Infrastructure/PaymentProofs/PaymentProofOrphanCleanupWorker.cs` | `IntervalHours` (24) | tras 5 min | global | — | — | sigue | borrado por edad | El temporizador se crea **antes** de la espera inicial |
| 38 | `Storage/Modules.Storage.Infrastructure/ProductImages/ProductImageReleaseWorker.cs` | 15 s | ya | cola (outbox) | **BRECHA** | — | sigue | clave del inbox | Soltar un archivo que ya nadie usa no depende del módulo |
| 39 | `Storage/Modules.Storage.Infrastructure/UnreferencedFiles/UnreferencedFileSweepWorker.cs` | 24 h | tras 10 min | global | **BRECHA** | — | sigue | `SKIP LOCKED` | `UnreferencedFileReleaser.ClaimAndDisposeAsync` borra archivos sin uso y publica auditoría (`storage.file.deleted`) con el tenant. El temporizador se crea **antes** de la espera inicial |
| 40 | `Tenancy/Modules.Tenancy.Infrastructure/TenantDeletionWorker.cs` | 10 s | ya | cola | — | — | sigue | lease por intento | Es el que ejecuta la eliminación: con la guarda no haría nada |

### Wms (5)

| # | Archivo (`src/Modules/Wms/Modules.Wms.Infrastructure/Workers/`) | Intervalo | Primer tick | Recorrido | Eliminación | Módulo | Cancelación ajena | Réplicas | Notas |
|---|---|---|---|---|---|---|---|---|---|
| 41 | `BalanceChangePublisher.cs` | `BalanceChangePublishSeconds` (10) | tras `WorkerStartupSeconds` (30 s) | cola | **BRECHA** | — | sigue | `SKIP LOCKED` con el evento | `WorkerLoop`. Publica saldos que ya cambiaron |
| 42 | `BalanceReconciliationWorker.cs` | `ReconciliationSweepMinutes` (30) | tras 30 s | por bodega | — | — | sigue | advisory lock | `WorkerLoop`. Corre una vez al día a su hora; sólo compara |
| 43 | `PartitionMaintenanceWorker.cs` | `PartitionSweepHours` (24) | tras 30 s | global | — | — | sigue | ruidoso | `WorkerLoop`. No escribe filas de empresa |
| 44 | `TaskLeaseSweeper.cs` | `TaskLeaseSweepSeconds` (60) | tras 30 s | cola | — | — | sigue | `SKIP LOCKED` | `WorkerLoop`. Sólo recorre filas que el purgador borra (spec 2026-12-10 §2.6) |
| 45 | `WmsHousekeepingWorker.cs` | `HousekeepingHours` (24) | tras `HousekeepingStartupSeconds` (60 s) | global | — | — | **muere** | `DELETE` por fecha | Copia propia del ciclo, sin `WorkerLoop`. Retención |

## Los que quedan fuera

### Sólo de timbre (31)

Esperan con `DoorbellPolling`, que ya es su ciclo común. No se migran.

- **Audit:** `AuditProjectionWorker`.
- **Buyers:** `BuyerSignupRequestedWorker`.
- **Identity:** `OrphanUserCleanupWorker`, `SessionRevocationWorker`.
- **Invoicing:** `InvoiceBatchWorker`.
- **Messaging:** `CampaignDispatchWorker`, `CoexistenceEventsWorker`, `MediaCopyWorker`, `ScheduledMessageWorker`, `WebhookDeliveryWorker`.
- **Notifications:** `NotificationsDeliveryWorker`.
- **Pipeline:** `QuotationEventsWorker`.
- **Purchases:** `WholesaleOrderEventsWorker`, `WmsInboundEventsWorker`.
- **Quotations:** `ExportJobWorker`, `QuotationsSupportEventsWorker`, `QuotationsWmsEventsWorker`.
- **Shopify:** `CitySynonymEventsWorker`, `QuotationOrderEventsWorker`, `ShopifyProductImportWorker`, `ShopifyWebhookDeliveryWorker`.
- **Storage:** `ChatbotMediaReleaseWorker`, `HrDocumentReleaseWorker`, `TemplateHeaderImageReleaseWorker`.
- **Support:** `SupportProjectQuotationEventsWorker`, `SupportSurveyWorker`.
- **Tenancy:** `OutboxPublisherWorker`.
- **Wholesale:** `InvitationNoticeWorker`.
- **Wms:** `OperatorSignalSweeper`, `WmsAssignmentWorker`, `WmsInventoryEventsWorker`. Los tres hacen un `Task.Delay` de arranque y
  después entran al timbre.

### No periódicos (5)

| Archivo | Motivo |
|---|---|
| `src/Bootstrapper/ApiKeys/ExternalApiCallLogWriter.cs` | Vacía un canal en memoria |
| `src/Bootstrapper/Realtime/RealtimeEventsListener.cs` | `LISTEN` de Postgres; su `Task.Delay` es la espera para reconectar |
| `src/Modules/Messaging/Modules.Messaging.Infrastructure/Realtime/MessagingEventsListener.cs` | Igual que el anterior |
| `src/Bootstrapper/Seeding/ExportLoadSeedWorker.cs` | Corre una vez, y sólo si está configurado |
| `src/Modules/Customers/Modules.Customers.Infrastructure/Phones/CustomerPhoneBackfillWorker.cs` | Corre una vez al arrancar |

## Brechas de guardas

No se arreglan en esta rama: cada una va a una tarjeta aparte.

**En workers periódicos:**

| Dónde | Guarda que falta | Qué pasa hoy |
|---|---|---|
| `SupportAutoCloser` (`SupportAutoCloseWorker`) | Módulo Soporte | Cierra tickets y publica en el hilo con el módulo apagado |
| `SupportThreadFollower` (`SupportThreadFollowWorker`) | Módulo Soporte | Vincula mensajes y reabre tickets con el módulo apagado |
| `InstagramTokenRefreshWorker` | Eliminación pedida | Refresca el token, o marca la conexión, audita y publica |
| `ShopifyTokenRefreshWorker` | Eliminación pedida | Igual. **Matiz:** la baja ante Shopify necesita un token vigente (`token_expired` si venció), así que la guarda ingenua puede dañar esa baja. La tarjeta decide si se exime |
| `PaymentProofMoveProcessor`, `PaymentProofDetachProcessor` (`PaymentProofMoveWorker`) | Eliminación pedida | Cambian archivos de la empresa |
| `ProductImageReleaseProcessor` (`ProductImageReleaseWorker`) | Eliminación pedida | Purga archivos y audita |
| `StagingCleanupProcessor` (`StagingCleanupWorker`) | Eliminación pedida | Purga adjuntos de Soporte y comprobantes sin vincular y publica `storage.file.purged` con el tenant |
| `UnreferencedFileReleaser` (`UnreferencedFileSweepWorker`) | Eliminación pedida | Borra archivos sin uso y publica `storage.file.deleted` con el tenant |
| `BalanceChangePublisher` | Eliminación pedida | Publica `wms.balance.changed.v1` de la empresa |

**En workers de timbre, vistas de paso:**

| Dónde | Guarda que falta |
|---|---|
| `SupportSurveySender` (`SupportSurveyWorker`) | Módulo Soporte; sólo mira Mensajería |
| `SupportSurveyAnswers` (`SupportSurveyWorker`) | Eliminación pedida y módulo Soporte. Puede mandar por WhatsApp el mensaje que pide el comentario |

**Sin guarda de módulo y sin una regla escrita que diga si hace falta:** `ShopifyCityCorrectionProcessor`,
`HistorySyncRequestProcessor`, `HrBirthdayDeliveryProcessor`, `TaskNoticeEscalationProcessor` y `QuotationExpirationProcessor`. No se
cuentan como brecha; se resuelven en la misma tarjeta de deuda.

Los demás workers de timbre no se revisaron uno por uno.
