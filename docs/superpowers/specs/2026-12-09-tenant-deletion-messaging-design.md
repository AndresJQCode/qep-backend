# Eliminar una empresa con mensajería y automatización (rebanada 3 de 5): diseño

Tarjeta: [backend] Eliminar empresa: mensajería y automatización, <https://trello.com/c/DzasN0fE> · Rama:
`feature/tenant-deletion-messaging` · Base: `develop` `0ae758788` (rebanadas 1 y 2 mergeadas:
[`2026-12-08-tenant-deletion-core-design.md`](2026-12-08-tenant-deletion-core-design.md),
[`2026-12-09-tenant-deletion-sales-design.md`](2026-12-09-tenant-deletion-sales-design.md))

## Decisión abierta (para el owner, antes de la tarea 6)

- **DA-1 — Las pruebas legales de Support se borran con la empresa.** `support.consents`, `support.legal_acceptances`,
  `support.legal_document_versions`, `support.legal_text_versions` y `support.ticket_reply_documents` (con su PDF bajo
  `support/` en R2) son «prueba legal: sólo se insertan» según `.claude/rules/soporte-formulario-publico.md` («una purga futura
  de tickets tiene que dejar las aceptaciones fuera») y `.claude/rules/soporte-hub-notas-encuestas.md` (el PDF formal se guarda 10
  años). Pero las cinco tienen `tenant_id`, y la tarjeta pide el purgador de Support sin excepción y deja como único conservado
  `audit.entries`. Para guardarlas habría que agregarlas a `TenantDeletionCoverage.Kept`, y esa lista hoy es sólo de lo que el owner
  aprobó (`audit.entries`, `tenancy.tenant_deletions`).
  **Recomiendo borrarlas** y corregir las dos reglas para decir que la única purga es la eliminación de la empresa. El precedente
  es el de la rebanada 2: `customers.data_consents` se borró y `siigo.invoices` también (D2 de ese spec, decisión del owner del
  2026-12-08). Además, la empresa que guarda la prueba es la que se elimina. Cuesta lo mismo que conservarlas.
  Alternativa: conservarlas en `Kept`. Quedarían filas con el `tenant_id` de una empresa que ya no existe y PDF en R2 sin dueño, y
  harían falta una regla de retención y alguien que las purgue a los 10 años, cosa que ningún módulo hace hoy.
  **Mientras el owner no responda, la tarea 6 implementa la recomendación pero no se mergea:** si la respuesta es «conservar», esas
  cinco tablas pasan a `Kept` y el purgador no las toca. Nada más del spec depende de esta respuesta.

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> Qué y por qué: Que se pueda eliminar una empresa que usó chats y bots: purgadores de Messaging, Automations, Ai, Shopify,
> Integrations, Scheduling, Support, Notifications, ApiAccess y Geography (ocurrencias). Necesidad: https://trello.com/c/eGkNd96U.
> Rebanada 3 de 5.

**Contrato aprobado por el owner (2026-12-08), copiado:** Rutas, campos y errores: los de la rebanada 1; aquí se llena
`conversations`. Lo que no cambia: `audit.entries` se conserva.

**Criterios de aceptación (copiados):**

1. Se elimina una empresa con conversaciones, bots, integraciones y tickets, con sus archivos (incluidos `messaging/…`).
2. Un webhook (WhatsApp, Instagram, Shopify) o un trabajo en cola que llega durante o después del borrado no crea filas de esa
   empresa. Hoy inactivar no los detiene.
3. Esos módulos dejan de responder `deletion_unsupported_data`.

Fuera: nómina, RRHH y WMS (rebanada 4); la baja en los proveedores ante Meta y Shopify (rebanada 5). Habilita: ninguna. Decisiones
pendientes del owner en la tarjeta: ninguna (la DA-1 de arriba la encontró este spec en las reglas del repo).

Prototipo: ninguno
Necesidad: https://trello.com/c/eGkNd96U
Evidencia: ninguna. No se crea ni cambia ningún endpoint ni campo. `conversations` ya viaja en la vista previa desde la rebanada 1
(hoy lo cuenta `TenantDeletionPendingData`) y aquí sólo cambia quién lo cuenta. Los guardas del criterio 2 corren en segundo plano y
no tienen contrato HTTP. El endpoint de webhooks sigue respondiendo 200 como hoy.

Regla dura: ninguna migración borra datos en su `Up`. Esta rebanada no trae migraciones (§2.9).

## 2. Diseño

### 2.1 Términos (de `docs/glosario.md`, sin términos nuevos)

- **Empresa** (`Tenant`): Espacio de trabajo con sus propios datos y usuarios.
- **Eliminación de empresa** (`TenantDeletion`): Borrado irreversible de una **Empresa**, distinto de inactivarla.

Como en las rebanadas 1 y 2, «purgador» es una implementación de `ITenantDataPurger`. «Guarda de eliminación» es la consulta
nueva de §2.5, que un webhook o un trabajo en cola hace antes de escribir filas de una empresa.

### 2.2 Piezas, capa y patrón

| Pieza | Capa / módulo | Patrón del repo |
| --- | --- | --- |
| `ITenantDeletionState` (`IsDeletionRequestedAsync`) | puerto en `Modules.Tenancy.Application` | Puerto de lectura de Tenancy para otros módulos, como `ITenantModules` e `ITenantDirectory.GetStatusAsync`. Ningún módulo suma una referencia nueva: todos los que lo usan ya referencian `Modules.Tenancy.Application` (§2.10) |
| `TenantDeletionState` | `Modules.Tenancy.Infrastructure/Persistence` | Lectura EF sobre `TenancyDbContext.TenantDeletions`, como `TenantDirectory` |
| `MessagingTenantDataPurger` | `Modules.Messaging.Infrastructure/Persistence` | Purgador SQL por `tenant_id`, idempotente. Primero R2 y por lotes con avance por clave, como `QuotationsTenantDataPurger` |
| `AutomationsTenantDataPurger` | `Modules.Automations.Infrastructure/Persistence` | Purgador SQL |
| `AiTenantDataPurger` | `Modules.Ai.Infrastructure/Persistence` | Purgador SQL |
| `ShopifyTenantDataPurger` | `Modules.Shopify.Infrastructure/Persistence` | Purgador SQL |
| `IntegrationsTenantDataPurger` (ya existe, se amplía a todas las conexiones y a `shopify_installs`) | `Modules.Integrations.Infrastructure/Persistence` | Purgador SQL |
| `SchedulingTenantDataPurger` | `Modules.Scheduling.Infrastructure/Persistence` | Purgador SQL |
| `SupportTenantDataPurger` | `Modules.Support.Infrastructure/Persistence` | Purgador SQL. Primero R2, por el puerto de Support |
| `ISupportDocumentStorage.PurgeAsync(storageKey)` | puerto en `Modules.Support.Application`, adaptador `SupportDocumentStorage` (Bootstrapper) | Método de borrado que lanza, como `IQuotationPdfStorage.DeleteAsync` de la rebanada 2. El `DeleteAsync` actual es best effort y traga el error, así que no sirve para purgar |
| `GeographyTenantDataPurger` | `Modules.Geography.Infrastructure/Persistence` | Purgador SQL (sólo las dos tablas de ocurrencias) |
| Guardas de webhook | `WebhookRouting` y `WebhookDeliveryProcessor` (+ `.Instagram.cs`) en Messaging; `ShopifyWebhookDeliveryProcessor` | Descarte con motivo y métrica, como `Paused`, `ModuleOff` y `UnknownShop` |
| Guardas de trabajos en cola | los procesadores de §2.6 | Salida temprana antes de escribir, como la del estado del tenant en `HrBirthdayNoticesProcessor` |
| `TenantDeletionPendingData` | `src/Bootstrapper` | Salen todas las tablas de la rebanada 3 y de «sin rebanada», y la condición parcial de Integrations. El conteo queda sólo con `PayrollPeriods` |

Notifications y ApiAccess ya tienen purgador completo desde la rebanada 1 (verificado: `NotificationsTenantDataPurger.Tables`
declara las seis tablas con `tenant_id` del esquema, y `ApiAccessTenantDataPurger` declara las dos). En esta rebanada:

- Notifications sólo recibe el guarda de §2.6.
- ApiAccess no cambia: `ApiKeyVerifier` (`src/Modules/ApiAccess/Modules.ApiAccess.Application/ApiKeyVerifier.cs:88`) ya rechaza
  una clave de una empresa que no está `Active`, y la eliminación exige `Suspended`.

Cada purgador nuevo se registra con `services.AddScoped<ITenantDataPurger, …>()` en el `*InfrastructureExtensions.cs` de su
módulo, y todos declaran `Stage => TenantDataPurgeStage.Default` (§2.4).

### 2.3 Qué borra cada purgador

Verificado en las `*DbContextModelSnapshot.cs`, las migraciones y `TenantDeletionPendingData`. Las tablas son exactamente las que
hoy declara la lista pendiente para estos módulos. Cada tarea las saca de la lista y las pone en `Tables` de su purgador en el
mismo commit. Si no, `TenantDeletionCoverageTests` falla por duplicada o por faltante.

| Purgador | `Tables` (columna `tenant_id` salvo que se diga) | Orden de borrado dentro del módulo (por FK) |
| --- | --- | --- |
| Messaging | `messaging.automation_inbox`, `bot_delegations`, `business_hours_schedules`, `campaign_recipients`, `campaigns`, `connection_bots`, `connection_business_hours`, `connection_send_budgets`, `conversations`, `history_syncs`, `message_template_retired_header_images`, `message_templates`, `messages`, `quick_replies`, `quick_reply_orders`, `resolution_reasons`, `scheduled_messages`, `team_members`, `teams`, `template_mirror_syncs` | 1. R2 por lotes de conversaciones (§2.7).<br>2. Cada lote borra sus `conversations` y caen en cascada `messages` → `message_media` (sin `tenant_id`, 1:1) y `scheduled_messages`.<br>3. `resolution_reasons` (RESTRICT desde `conversations`).<br>4. `connection_business_hours`, luego `business_hours_schedules` (RESTRICT).<br>5. `campaigns` (cascada a `campaign_recipients`).<br>6. `message_templates` (cascada a `message_template_retired_header_images`).<br>7. `teams` (cascada a `team_members`).<br>8. Las que no tienen FK: `automation_inbox`, `bot_delegations`, `connection_bots`, `connection_send_budgets`, `history_syncs`, `quick_replies`, `quick_reply_orders`, `template_mirror_syncs` |
| Automations | `automations.chatbot_connections`, `chatbot_templates`, `chatbot_versions`, `chatbots`, `conversation_runs`, `http_calls`, `run_units`, `simulations` | `http_calls` y `run_units` (sin FK a las corridas; el mismo orden que `CustomerDeletionReferences.cs:223-233`) → `conversation_runs` → `chatbots` (cascada a `chatbot_connections` y `chatbot_versions`) → `chatbot_templates`, `simulations` |
| Ai | `ai.agent_connections`, `agent_versions`, `agents`, `copilot_messages`, `copilot_questions`, `copilot_settings`, `copilot_threads`, `model_jobs`, `sessions`, `tests`, `tool_calls`, `turns`, `usage_records` | `tool_calls` → `model_jobs` (sin FK, como `CustomerDeletionReferences.cs:248-270`) → `sessions` (cascada a `turns`), `tests` → `copilot_threads` (cascada a `copilot_messages`) → `copilot_questions`, `copilot_settings` → `agents` (cascada a conexiones y versiones) → `usage_records` |
| Shopify | `shopify.city_correction_jobs`, `city_corrections`, `custom_line_mappings`, `order_edits`, `order_pushes`, `orders`, `product_imports`, `product_links`, `stores` | 1. `webhook_deliveries` (sin `tenant_id`, guarda PII de pedidos) de los `shop_domain` de las `stores` de la empresa que ninguna `store` de otra empresa tenga.<br>2. `orders` (cascada a `order_edits` y `order_pushes`).<br>3. `product_imports` (cascada a `product_import_issues`, sin `tenant_id`).<br>4. El resto; `stores` va último. |
| Integrations | `integrations.connection_routes`, `connections` y `integrations.shopify_installs.initiated_tenant_id` | Todas las `connections` de la empresa, de cualquier `provider_key` (caen en cascada `connection_secrets` y `connection_routes`), y los `shopify_installs` que la empresa inició (guardan tokens cifrados) |
| Scheduling | `scheduling.appointments`, `availability_blocks`, `closures`, `locations`, `resources`, `services`, `sessions`, `settings` | `appointments` (cascada a `appointment_events`, sin `tenant_id`) → `sessions` → `availability_blocks` → `closures` → `resources` → `services` → `locations` → `settings` (todas las FK son RESTRICT) |
| Support | `support.consents`, `form_versions`, `legal_acceptances`, `legal_document_versions`, `legal_text_versions`, `tenant_settings`, `ticket_access`, `ticket_attachments`, `ticket_events`, `ticket_messages`, `ticket_notes`, `ticket_replies`, `ticket_reply_documents`, `ticket_surveys`, `ticket_types`, `tickets`, `unassigned_alerts`, `unclassified_messages` | R2 primero (§2.7) → `ticket_surveys` (RESTRICT a `tickets`) → `tickets` (cascada a acceso, adjuntos, eventos, mensajes, notas con `ticket_note_files` y respuestas con `ticket_reply_documents`) → `ticket_types` → el resto, incluido `form_versions` (su FK a `companies.companies` es RESTRICT, §2.4). Las cinco tablas legales dependen de la DA-1 |
| Geography | `geography.unresolved_city_occurrences`, `unresolved_foreign_city_occurrences` | Sólo las ocurrencias. Las filas globales (`unresolved_cities`, `unresolved_foreign_cities`) no tienen `tenant_id` y se quedan (§2.8 R4) |

`PurgeAsync` devuelve la suma de filas borradas (sin contar las cascadas, como los purgadores de la rebanada 2). Es idempotente:
en un reintento devuelve 0.

**Conteo.** `MessagingTenantDataPurger.CountAsync` devuelve `Conversations` = filas de `messaging.conversations` de la empresa, la
misma definición que hoy usa `TenantDeletionPendingData.CountAsync` (rebanada 1, §2.6). Los demás campos van en 0, y en los demás
purgadores de la rebanada todo va en 0. Al moverlo, `TenantDeletionPendingData.CountAsync` queda sólo con `PayrollPeriods`: si
siguiera contando las conversaciones, la vista previa las sumaría dos veces.

### 2.4 Orden entre módulos

En estos esquemas hay una sola FK que cruza a otro: `support.form_versions.organization_company_id` → `companies.companies`,
RESTRICT. Se agregó a mano en `20261116025810_AddSupportFormOrganization.cs:33-41` y no está en el snapshot. Support corre en
`Default` y Companies en `AfterReferrers`, así que Support borra antes; no hace falta otra etapa. Entre Messaging, Automations,
Ai, Shopify e Integrations no hay FK (los `connection_id`, `conversation_id` y `customer_id` son uuid sueltos), así que el orden
de registro no importa. Las del esquema `geography` apuntan a tablas globales.

Se corrige la documentación que nombra sólo a `pos.cash_sessions` como quien referencia: el XML de
`TenantDataPurgeStage.AfterReferrers` y el de `CompaniesTenantDataPurger` suman `support.form_versions`.

### 2.5 Guarda de eliminación (criterio 2)

**Qué pregunta.** Hay que saber si la empresa tiene una solicitud de eliminación en cualquier estado (`Running`, `Failed` o
`Completed`). No alcanza con mirar el estado de la empresa: inactivarla no debe descartar mensajes («Hoy inactivar no los
detiene» describe el problema, no pide cambiar la inactivación), y una empresa ya eliminada no tiene fila en `tenancy.tenants`.
`ITenantDirectory.GetStatusAsync` devuelve `null` en ese caso, y `null` hoy significa el tenant simulado del stub, que no se
bloquea. `tenancy.tenant_deletions` sí sobrevive a la empresa: es el registro que la rebanada 1 dejó a propósito, sin FK.

```csharp
// Modules.Tenancy.Application
public interface ITenantDeletionState
{
    /// true si la empresa tiene una eliminación solicitada (Running, Failed o Completed). Un Failed no tiene vuelta atrás
    /// (sólo se reintenta, TenantDeletionGuard bloquea reactivar), y un Completed es una empresa que ya no existe.
    Task<bool> IsDeletionRequestedAsync(Guid tenantId, CancellationToken cancellationToken);
}
```

- **Implementación.** `TenantDeletionState(TenancyDbContext)` hace un `AnyAsync` sobre `TenantDeletions` por `TenantId`, sin
  caché, y se registra `AddScoped` en `TenancyInfrastructureExtensions`.
- **Sin caché, a propósito.** Las cachés de 60 s que ya existen (la de ruta en `WebhookRouting` y las de módulo:
  `WebhookRouting.IsModuleEnabledAsync`, `AutomationsModuleStatus`, `AiModuleStatus`) son justo la ventana en que el criterio 2
  falla. La tabla tiene una fila por eliminación pedida. El índice parcial `IX_tenant_deletions_tenant_id_open` cubre las abiertas,
  y las `Completed` se leen por barrido de una tabla mínima. No se agrega índice: sería una migración sin necesidad medida.
- **Por qué un puerto nuevo y no un método más en `ITenantDirectory`.** `ITenantDirectory` lo implementan unos 20 dobles de prueba
  en 15 proyectos, y todos tendrían que cambiar sin usarlo.

**Qué hace quien recibe `true`.** No escribe ninguna fila de esa empresa, en ninguna tabla, tampoco en otro módulo: ni el cliente
de `EnsureByPhoneAsync`, ni el `StandDownAsync` del motor, ni la auditoría de cumplimiento de Shopify. Además:

- Un webhook se da por procesado con un motivo de descarte nuevo (§2.6), como hoy `UnknownRoute`. Meta y Shopify no reintentan, y
  la entrega no queda en la cola.
- Un trabajo reclamado se suelta sin efecto. Su fila es de la empresa y la borra su purgador, o ya la borró. No se marca nada nuevo
  ni se reintenta en caliente: el lease que ya tiene cada cola alcanza.

### 2.6 Dónde va el guarda (inventario verificado)

Ningún webhook ni worker pregunta hoy por la empresa. Los que miran el módulo usan `ITenantModules`, que ignora el estado de la
empresa (`TenantModules.cs:32-50`). Las rutas HTTP autenticadas ya están cerradas, porque la membresía exige una empresa `Active`
(`MembershipRepository.cs:45`). Las anónimas también: el formulario público de Support pasa por `SupportPublicResolver.cs:74`, la
tienda por `StoreTenantLookup.cs:29-33` y las claves de API por `ApiKeyVerifier.cs:88`. El guarda va en estos puntos:

| # | Punto | Qué evita | Motivo del descarte |
| --- | --- | --- | --- |
| W1 | `WebhookDeliveryProcessor`, en **cada** cambio que resuelve ruta: mensajes, cambio de número, statuses (opt-out y campañas), historial, ecos, contactos, cambio de user-id, cuenta y estado de plantillas | Conversaciones, mensajes, medios, cola del motor, clientes de Customers, `history_syncs`. Hoy statuses, historial, ecos y contactos se aplican aunque la conexión esté `Paused` o el módulo apagado | `WebhookDiscardReasons.TenantDeleted = "tenant_deleted"` con `MessagingMetrics.RecordDiscarded` y su log, según `messaging.md` |
| W2 | `WebhookDeliveryProcessor.Instagram.cs`, después de `FindInstagramRouteAsync` (entrantes, ecos, leídos y borrados) | Lo mismo para Instagram | El mismo motivo, proveedor Instagram |
| W3 | `ShopifyWebhookDeliveryProcessor.ProcessAsync`, después de `FindByShopDomainAsync` y antes del `switch` | El espejo de pedidos (`shopify.stores`, `shopify.orders`), los productos, la auditoría de cumplimiento y el aviso de desinstalación | `ShopifyIgnoredReasons.TenantDeleted = "tenant_deleted"` |
| Q1 | `ShopifyConnectionDirectory` (Bootstrapper): `IsOperational` y `ListOperationalAsync` | El push de pedidos, la importación de productos y la conciliación, que piden una conexión operativa | (no aplica: cuentan como no operativas) |
| Q2 | `ShopifyCitySynonymEventApplier` y `ShopifyCityCorrectionProcessor` (`ShopifyCityCorrections.cs`), y `QuotationOrderEventsProcessor` | `city_correction_jobs` y `order_pushes` de una empresa que se elimina | — |
| Q3 | `RunProcessor` (Automations) y `AiInboxProcessor` (Ai), **antes** de la consulta del módulo y de `StandDownAsync` | Corridas, unidades, llamadas HTTP, sesiones y turnos, y el mensaje de «no disponible» | — |
| Q4 | `AiModelWorker`, antes de despachar por dueño | Llamadas al modelo, `tool_calls` y `usage_records` | — |
| Q5 | `CampaignDispatcher` (activar, congelar destinatarios y enviar), `ScheduledMessageExecutor`, `CoexistenceEventsProcessor`, `HistorySyncRequestProcessor`, `MediaCopyProcessor` | `campaign_recipients`, mensajes salientes, `history_syncs`, la petición de historial a Meta y el objeto de R2 de un medio cuya fila ya no existe (§2.7) | — |
| Q6 | Los procesadores de `SupportThreadFollowWorker`, `SupportSurveyWorker`, `SupportAutoCloseWorker` y `SupportUnassignedAlertWorker` | `ticket_messages`, `ticket_events`, `ticket_surveys`, `unassigned_alerts` | — |
| Q7 | `AppointmentReminderProcessor` (Scheduling) | El recordatorio y el mensaje que escribe en Messaging | — |
| Q8 | `InAppOutboxConsumer` (Notifications), base de los consumidores in-app y push, y cualquier otro consumidor de Notifications que inserte en una tabla con `tenant_id` | `in_app_notifications`, `push_deliveries`, `task_notice_escalations` de un evento de la empresa que seguía en el outbox | — |
| Q9 | `UnresolvedCityReporter` y `ForeignCityReporter` (Geography.Application), el punto común de Shopify y Siigo | Ocurrencias nuevas en la bandeja de ciudades | — |

En W1 y W2 el guarda va después de la ruta, también cuando la ruta sale de la caché de 60 s de `WebhookRouting`. Esa caché la
pueblan las rutas encontradas y seguiría entregando la de una empresa ya purgada durante un minuto. El nuevo motivo **no** entra
en la alerta `QepWebhookDiscarding`: es un descarte esperado, sin nada que hacer. La decisión queda escrita en
`WebhookDiscardReasons` y en `messaging.md`.

### 2.7 Archivos en R2

- **Archivos de Storage.** Ya los borra `StorageTenantDataPurger` desde la rebanada 1, por `storage.file_resources` en los dos
  buckets. Son las imágenes de cabecera de plantillas (`message_templates.header_image_file_id`, en el bucket público), los medios
  de chatbots (`fileId` dentro del JSON de los flujos), los adjuntos del formulario y de las notas de Support, y las imágenes
  importadas de Shopify (`product_links.image_file_id`). Estas filas sólo guardan ids.
- **`messaging/{tenantId}/{messageId}` (bucket privado).** `MessagingTenantDataPurger` recorre las conversaciones de la empresa por
  lotes con avance por id (como `QuotationsTenantDataPurger`). Por cada lote:
  1. Lee de los mensajes del lote los `message_media` con `storage_file_id` nulo.
  2. Llama `IMessagingMediaStore.DeleteAsync` con su `storage_key` y, si esa columna es nula, también con la clave determinística
     `MessagingMediaKeys.For(tenantId, messageId)`. Eso cubre la copia que subió `MediaCopyProcessor` justo antes de caer sin
     escribir la clave (`MediaCopyProcessor.cs:35` y `:46-51`).
  3. Borra el lote y commitea.

  Borrar una clave que no existe no falla en S3. Con lotes commiteados, un intento que excede el lease deja avance, y el siguiente
  sigue desde ahí. Es el mismo filtro de prefijo que ya aplica `CustomerMediaPurgeProcessor.cs:97-99`.
- **`messaging/scheduled/{tenantId}/…`.** Se borra por `scheduled_messages.media_storage_key` no nula, en el mismo lote que su
  conversación.
- **PDF de respuesta formal (`support/tenants/{tenantId:N}/replies/…`, bucket privado, sin regla de ciclo de vida).**
  `SupportTenantDataPurger` lee `ticket_reply_documents.storage_key` de la empresa y llama al método nuevo
  `ISupportDocumentStorage.PurgeAsync(storageKey)`. El adaptador llama `IObjectStorage.DeleteAsync` y **deja subir** la excepción.
  El `DeleteAsync` actual no sirve porque es best effort y nunca lanza (`SupportDocumentStorage.cs:47-59`). Depende de la DA-1.
- **Un fallo de R2 sube antes de borrar las filas del lote.** El intento falla y el reintento vuelve a borrar lo mismo
  (`storage-r2.md`: `AmazonS3Exception` cuenta como intento fallido).
- **Quedan al ciclo de vida, sin fila que los nombre** (mismo supuesto de la necesidad que las rebanadas 1 y 2):
  - las subidas en staging (`messaging/staging/…`), que tienen la regla `expire-messaging-staging` de 1 día;
  - un PDF formal que no llegó a guardarse (`SendTicketReply.cs:527`, ya huérfano hoy).

  El bucket privado no tiene listado por prefijo (`IObjectStorage` no lo expone), así que esos dos no se pueden barrer.
- **Ai, Automations, Scheduling, Integrations y Geography no guardan objetos propios** (verificado: sin `IObjectStorage` ni claves
  en esos módulos).

### 2.8 Riesgos residuales y decisiones registradas (no bloquean; van en el comentario de cierre)

- **D1 — Integrations borra todas las conexiones, antes de la baja en el proveedor.** La tarjeta pide el purgador de Integrations y
  deja la baja ante Meta y Shopify para la rebanada 5. Sin borrar las conexiones de WhatsApp, Instagram, Zenvia, Shopify, API
  externa y claves de IA, el criterio 1 no se cumple: una empresa con conversaciones tiene una conexión de WhatsApp. Por eso se
  revierte la D1 de la rebanada 2 (que dejaba esas conexiones bloqueando) y sale la condición parcial de `TenantDeletionPendingData`.
  **Consecuencia que el owner debe ver en Code Review:** hasta que exista la rebanada 5, eliminar una empresa deja su número
  registrado en la WABA de Meta y la app instalada en la tienda Shopify, y sus tokens se destruyen con la conexión, así que la
  rebanada 5 no podrá dar de baja a las empresas eliminadas antes de ella. Lo que esos proveedores sigan mandando se descarta por
  el criterio 2 (`unknown_route`, `unknown_shop` o `tenant_deleted`).
- **D2 — La guarda pregunta por la solicitud, no por el estado.** Una empresa sólo inactiva sigue recibiendo mensajes como hoy
  (§2.5). Cambiar eso es una decisión de producto que la tarjeta no pide.
- **D3 — `shopify.webhook_deliveries` de la empresa se borra.** No tiene `tenant_id`, pero su `payload` guarda pedidos con datos
  del comprador y no tiene retención. Se borra por los `shop_domain` de la empresa que ninguna otra tenga conectado.
  `messaging.webhook_deliveries` sí tiene retención (`WebhookPurgeWorker`) y no se toca.
- **R1 — Carrera entre el guarda y la escritura.** Un procesador que preguntó justo antes de la solicitud y escribe después de que
  su purgador corrió deja una fila huérfana. La ventana es el tiempo entre una lectura y su escritura dentro del mismo procesador
  (milisegundos a segundos). La solicitud exige que la empresa ya esté `Suspended`, y el worker de eliminación arranca hasta 10 s
  después (`PollInterval`). Se acepta; un segundo pase de purga se descartó (§2.11).
- **R2 — Consumidores de otros módulos.** Los de Pipeline, Quotations y Wms siguen sin guarda (ya registrado en la rebanada 2,
  §2.10): no son de esta tarjeta.
- **R3 — Lease.** Con mucha media, el purgador de Messaging hace una llamada a R2 por clave. Como commitea por lotes, cada intento
  avanza, y los leases `[10, 15, 30] min` de la rebanada 1 dan tres intentos antes de `Failed`. Si una empresa real lo excede, el
  reintento del operador sigue desde donde quedó.
- **R4 — La bandeja global de ciudades conserva `sample_address`.** `geography.unresolved_cities.sample_address` copia la
  dirección de un pedido y no tiene `tenant_id`. El purgador borra sólo las ocurrencias. Borrar o anonimizar la fila global es de
  Geography y de producto, no de esta tarjeta.

### 2.9 Persistencia

Sin migraciones: no hay tablas ni columnas nuevas, y el guarda lee `tenancy.tenant_deletions`, que ya existe. Las escrituras de los
purgadores corren en tiempo de ejecución, no en un `Up`. Al owner se le informa igual, antes del merge: «ninguna migración nueva».

### 2.10 Pruebas de arquitectura y referencias

- No hay referencias nuevas entre módulos: Messaging, Automations, Ai, Shopify, Support, Scheduling, Notifications y Geography ya
  referencian `Modules.Tenancy.Application` (verificado en sus `.csproj`).
- El adaptador `ShopifyConnectionDirectory` vive en Bootstrapper, que ya lo referencia todo.
- No se modifica nada en `tests/ArchitectureTests/`. Si `test-feature.ps1` avisa «Requiere autorización del owner», se nombra en el
  cierre con su motivo.
- `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Modules.Tenancy.Infrastructure.csproj` suma
  `<InternalsVisibleTo Include="Modules.Messaging.IntegrationTests" />` para correr `TenantDeletionWorker.DrainAsync` en la prueba de
  punta a punta. Es el mismo motivo y la misma forma que la de Purchases en la rebanada 2.

### 2.11 Alternativas descartadas

- **Camino corto: un solo purgador «de mensajería» en Bootstrapper con SQL crudo sobre los nueve esquemas, y apagar los webhooks
  borrando las rutas primero.** Rompe que cada módulo borre lo suyo (rebanada 1, §2.9). Además no detiene la caché de rutas, ni las
  entregas ya encoladas, ni los eventos del outbox. No hay atajo aprobado en la tarjeta.
- **Guarda por estado de la empresa (`!= Active`).** No ve a una empresa ya eliminada (sin fila es `null`, el stub) y cambiaría lo
  que hace inactivar (D2).
- **Un método más en `ITenantDirectory`.** Toca unos 20 dobles que no lo usan (§2.5).
- **Guarda cacheada.** Reabre la ventana de 60 s que el criterio 2 cierra.
- **Un segundo pase de todos los purgadores al final del intento.** Achica R1 pero no la cierra (siempre queda un último hueco), y
  duplica las llamadas a R2. El guarda en cada punto de entrada es la causa; el pase extra sería un síntoma.
- **Dejar en `TenantDeletionPendingData` las conexiones que no son de Siigo ni de Coordinadora hasta la rebanada 5.** Entonces el
  criterio 1 no se cumple (D1).
- **Conservar las tablas legales de Support en `Kept` sin preguntar.** Amplía una lista que sólo el owner amplía (DA-1).

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
| --- | --- |
| Purgadores SQL por tenant | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsTenantDataPurger.cs`, `src/Modules/Notifications/Modules.Notifications.Infrastructure/Persistence/NotificationsTenantDataPurger.cs` |
| Purgador que borra R2 antes que las filas, por lotes | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsTenantDataPurger.cs`, `src/Modules/Storage/Modules.Storage.Infrastructure/StorageTenantDataPurger.cs` |
| Claves de medios de Messaging y su borrado | `src/Modules/Messaging/Modules.Messaging.Infrastructure/CustomerDeletion/CustomerMediaPurgeProcessor.cs`, `src/Bootstrapper/CustomerDeletionReferences.cs` (líneas 193-202, que juntan las claves, y 223-270, el orden de Automations y Ai) |
| `ISupportDocumentStorage.PurgeAsync` | `src/Bootstrapper/QuotationPdfStorage.cs` (`DeleteAsync` de la rebanada 2) |
| `ITenantDeletionState` / `TenantDeletionState` | `src/Modules/Tenancy/Modules.Tenancy.Application/ITenantModules.cs`, `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenantDirectory.cs` (`GetStatusAsync`) |
| Guarda en un worker | `src/Modules/Hr/Modules.Hr.Infrastructure/Reminders/HrBirthdayNoticesProcessor.cs` (salida temprana por estado del tenant, líneas 53-57) |
| Descarte de webhook con motivo y métrica | `src/Modules/Messaging/Modules.Messaging.Infrastructure/Webhook/WebhookDeliveryProcessor.cs` (líneas 150-165, `Paused`/`ModuleOff`), `src/Modules/Messaging/Modules.Messaging.Infrastructure/Webhook/WebhookDiscardReasons.cs` |
| Ignorar una entrega de Shopify | `src/Modules/Shopify/Modules.Shopify.Application/ShopifyWebhookDeliveryProcessor.cs` (líneas 53-57, `UnknownShop`), `src/Modules/Shopify/Modules.Shopify.Application/ShopifyWebhookDeliveries.cs` (`ShopifyIgnoredReasons`) |
| Prueba de purgador por módulo | `tests/Modules/Integrations/Modules.Integrations.IntegrationTests/IntegrationsTenantDataPurgerTests.cs`, `tests/Shared/TenantDataPurgerRows.cs` |
| Prueba de descarte de webhook | `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/InboundIngestionTests.cs` (`PausedModuleOffAndUnknownRoutesDiscardTheInboundAndFinishTheDelivery`), `InstagramInboundTests.cs`, `MessagingApiHarness.cs` (`PostWebhookAsync`, `DrainDeliveriesAsync`, `MetaPayloads`) |
| Prueba de entrega de Shopify | `tests/Modules/Shopify/Modules.Shopify.UnitTests/ShopifyWebhookDeliveryProcessorTests.cs`, `tests/Modules/Shopify/Modules.Shopify.IntegrationTests/ShopifyApiHarness.cs` (`PostWebhookAsync`) |
| Prueba del motor | `tests/Modules/Automations/Modules.Automations.IntegrationTests/AutomationsApiHarness.cs` (`DrainAutomationsAsync`) |
| Dobles de un puerto de Tenancy en unitarias | `tests/Modules/Support/Modules.Support.UnitTests/SupportSurveySenderTests.cs` (doble de `ITenantDirectory`) |
| Punta a punta de la eliminación desde otro proyecto | `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/TenantDeletionLinkedApiTests.cs` |
| Punta a punta en Tenancy y pendientes | `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantDeletionApiTests.cs`, `TenantDeletionPendingDataTests.cs` |
| Prueba de lectura de Tenancy contra el esquema | `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantDeletionPersistenceTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`:
  - TDD con evidencia literal.
  - El `Up` nunca borra (no hay migraciones).
  - Traducir errores de base en Infrastructure.
  - Aislamiento de tenant: todo purgador recibe `tenantId` y nunca toca otra empresa.
  - No inventar: los motivos `tenant_deleted` y el puerto nuevo están nombrados aquí.
  - Commits con `Session:`/`Co-Authored-By:`.
  - Editar los `.cs` con la herramienta de edición.
  - Un subagente en el worktree usa rutas absolutas.
- `.claude/rules/tenancy-y-servicios.md` (entrada «Eliminar una empresa»):
  - Una tabla con `tenant_id` entra en un purgador o en la lista pendiente.
  - `Kept` es sólo `audit.entries` y `tenancy.tenant_deletions` (DA-1).
  - El orden se declara en `Stage`.
  - El lease no se renueva (R3).
- `.claude/rules/sql-entre-modulos.md`:
  - `TenantDeletionPendingData` lee por nombre. Esta rebanada saca sus tablas, la condición de `provider_key` y el conteo de
    conversaciones.
  - `ShopifyConnectionDirectory` y `CustomerDeletionReferences` leen tablas ajenas por nombre.
- `.claude/rules/messaging.md`:
  - Los `reason` de `qep_webhook_discarded_total` son contrato con la alerta. El motivo nuevo va en `WebhookDiscardReasons` y en
    `WebhookDiscardReasonsTests`, y se decide si entra en la alerta (no entra, §2.6).
  - La caché de rutas de 60 s.
- `.claude/rules/shopify.md`: la ingesta del espejo y los motivos de entrega ignorada.
- `.claude/rules/automatizaciones.md`: la cola del motor y `StandDownAsync` con el módulo apagado.
- `.claude/rules/ai-copiloto.md`: las sesiones, los trabajos del modelo y la delegación a chatbots.
- `.claude/rules/soporte-tickets.md`, `.claude/rules/soporte-formulario-publico.md` y `.claude/rules/soporte-hub-notas-encuestas.md`:
  las pruebas legales que «sólo se insertan» (DA-1), el PDF formal sin ciclo de vida y los workers de seguimiento, encuesta y cierre.
- `.claude/rules/geografia-ciudades.md`: la bandeja global y quién escribe las ocurrencias.
- `.claude/rules/infra-valkey-sesiones.md`: cachés por pod de 60 s (módulos, rutas). El guarda no se cachea.
- `.claude/rules/storage-r2.md`:
  - `AmazonS3Exception` cuenta como intento fallido.
  - Un `AccessDenied` es token, no código.
  - El bucket privado no tiene listado por prefijo.
- `.claude/rules/pruebas-y-entorno-local.md`:
  - Host propio para lo que espera un worker.
  - Integración filtrada por nombre.
  - Nunca dos corridas de integración a la vez.

## 5. Archivos

**Tenancy**
- `src/Modules/Tenancy/Modules.Tenancy.Application/ITenantDeletionState.cs` (crear): el puerto de §2.5, con el motivo en el XML.
- `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenantDeletionState.cs` (crear): `AnyAsync` sobre
  `TenantDeletions`.
- `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/TenancyInfrastructureExtensions.cs` (modificar): el registro.
- `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Modules.Tenancy.Infrastructure.csproj` (modificar): `InternalsVisibleTo` de
  `Modules.Messaging.IntegrationTests`.

**BuildingBlocks y Companies**
- `src/BuildingBlocks/BuildingBlocks.Application/ITenantDataPurger.cs` (modificar): el XML de `AfterReferrers` nombra también
  `support.form_versions`.
- `src/Modules/Companies/Modules.Companies.Infrastructure/Persistence/CompaniesTenantDataPurger.cs` (modificar): ídem en su XML.

**Purgadores** (crear o modificar el archivo y registrarlo en el `*InfrastructureExtensions.cs` del módulo, que se modifica)
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingTenantDataPurger.cs` (crear): tablas, R2 por lotes y
  conteo `Conversations`.
- `src/Modules/Automations/Modules.Automations.Infrastructure/Persistence/AutomationsTenantDataPurger.cs` (crear).
- `src/Modules/Ai/Modules.Ai.Infrastructure/Persistence/AiTenantDataPurger.cs` (crear).
- `src/Modules/Shopify/Modules.Shopify.Infrastructure/Persistence/ShopifyTenantDataPurger.cs` (crear): incluye
  `webhook_deliveries` (D3).
- `src/Modules/Integrations/Modules.Integrations.Infrastructure/Persistence/IntegrationsTenantDataPurger.cs` (modificar): todas
  las conexiones y `shopify_installs.initiated_tenant_id`; el XML ya no dice «sólo Siigo y Coordinadora».
- `src/Modules/Scheduling/Modules.Scheduling.Infrastructure/Persistence/SchedulingTenantDataPurger.cs` (crear).
- `src/Modules/Support/Modules.Support.Infrastructure/Persistence/SupportTenantDataPurger.cs` (crear): tablas y PDF formales.
- `src/Modules/Geography/Modules.Geography.Infrastructure/Persistence/GeographyTenantDataPurger.cs` (crear).

**Support (R2)**
- `src/Modules/Support/Modules.Support.Application/ISupportDocumentStorage.cs` (modificar): `PurgeAsync(string storageKey,
  CancellationToken)`, que lanza.
- `src/Bootstrapper/SupportDocumentStorage.cs` (modificar): su implementación sobre `IObjectStorage.DeleteAsync`.
- Los dobles de `ISupportDocumentStorage` que dejen de compilar (en `tests/Modules/Support/…`).

**Guardas (§2.6)**
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Webhook/WebhookRouting.cs` (modificar): recibe `ITenantDeletionState`
  y expone la consulta sin caché.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Webhook/WebhookDeliveryProcessor.cs` y
  `WebhookDeliveryProcessor.Instagram.cs` (modificar): W1 y W2 en cada cambio con ruta.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Webhook/WebhookDiscardReasons.cs` (modificar): `TenantDeleted =
  "tenant_deleted"` y la nota de que no entra en la alerta.
- `src/Modules/Shopify/Modules.Shopify.Application/ShopifyWebhookDeliveryProcessor.cs` (modificar) y `ShopifyWebhookDeliveries.cs`
  (modificar: `ShopifyIgnoredReasons.TenantDeleted`).
- `src/Bootstrapper/ShopifyConnectionDirectory.cs` (modificar): Q1.
- `src/Modules/Shopify/Modules.Shopify.Application/ShopifyCityCorrections.cs`,
  `src/Modules/Shopify/Modules.Shopify.Infrastructure/Messaging/QuotationOrderEventsProcessor.cs` (modificar): Q2.
- `src/Modules/Automations/Modules.Automations.Application/Engine/RunProcessor.cs`,
  `src/Modules/Ai/Modules.Ai.Application/AiInboxProcessor.cs` (modificar): Q3.
- `src/Modules/Ai/Modules.Ai.Infrastructure/AiModelWorker.cs` (modificar): Q4.
- `src/Modules/Messaging/Modules.Messaging.Application/CampaignDispatch.cs`, `ScheduledMessageExecutor.cs`,
  `src/Modules/Messaging/Modules.Messaging.Infrastructure/HistorySync/CoexistenceEventsProcessor.cs`,
  `HistorySync/HistorySyncRequestProcessor.cs`, `Media/MediaCopyProcessor.cs` (modificar): Q5.
- Los procesadores de los cuatro workers de `src/Modules/Support/Modules.Support.Infrastructure/` (`SupportThreadFollowWorker.cs`,
  `SupportSurveyWorker.cs` → `Modules.Support.Application/Surveys/SupportSurveySender.cs`, `SupportAutoCloseWorker.cs`,
  `SupportUnassignedAlertWorker.cs` → `Persistence/SupportUnassignedAlertStore.cs`) (modificar): Q6. El implementador ubica la clase
  que escribe en cada uno.
- `src/Modules/Scheduling/Modules.Scheduling.Infrastructure/Reminders/AppointmentReminderProcessor.cs` (modificar): Q7.
- `src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/InAppOutboxConsumer.cs` (modificar): Q8, más los
  consumidores de Notifications que inserten en tablas con `tenant_id` y no hereden de esa base.
- `src/Modules/Geography/Modules.Geography.Application/UnresolvedCityReporter.cs`, `ForeignCityReporter.cs` (modificar): Q9.

**Bootstrapper**
- `src/Bootstrapper/TenantDeletionPendingData.cs` (modificar):
  - quedan sólo los grupos de la rebanada 4 (`billing`, `hr`, `loans`, `payroll`, `wms`);
  - salen la condición parcial de Integrations y `Conversations` del conteo;
  - el XML de la clase dice lo que queda.

**Pruebas**
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantDeletionPersistenceTests.cs` (modificar): casos del puerto.
- Una clase `<Modulo>TenantDataPurgerTests.cs` (crear) en el proyecto de integración de cada purgador nuevo:
  `tests/Modules/{Messaging,Automations,Ai,Shopify,Scheduling,Support,Geography}/Modules.<Modulo>.IntegrationTests/`. La de
  Integrations (`IntegrationsTenantDataPurgerTests.cs`) se modifica.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/TenantDeletionIntakeTests.cs` (crear): W1, W2 y Q5 con la cola real.
- `tests/Modules/Messaging/Modules.Messaging.UnitTests/WebhookDiscardReasonsTests.cs` (modificar): el motivo nuevo.
- `tests/Modules/Shopify/Modules.Shopify.UnitTests/ShopifyWebhookDeliveryProcessorTests.cs` (modificar) y
  `tests/Modules/Shopify/Modules.Shopify.IntegrationTests/ShopifyTenantDeletionIntakeTests.cs` (crear): W3, Q1 y Q2.
- `tests/Modules/Automations/Modules.Automations.IntegrationTests/AutomationsTenantDeletionIntakeTests.cs` (crear) y unitarias en
  `tests/Modules/Ai/Modules.Ai.UnitTests/`: Q3 y Q4.
- Unitarias en `tests/Modules/{Support,Scheduling,Notifications,Geography}/…UnitTests/`, junto a las pruebas que ya existan de cada
  procesador: Q6 a Q9.
- Los dobles de `ITenantDeletionState` en los proyectos de prueba que lo necesiten (uno por proyecto, junto a sus dobles
  existentes). También ajustar los dobles o constructores que dejen de compilar al recibir el puerto.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/TenantDeletionMessagingApiTests.cs` (crear): punta a punta de los
  criterios 1, 2 y 3.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantDeletionPendingDataTests.cs` (modificar):
  `AConnectionOfAnotherProviderStillBlocks` pasa a `AConnectionOfAnyProviderNoLongerBlocks`.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantDeletionApiTests.cs` (modificar sólo si alguna prueba contaba
  `conversations` por la lista pendiente o sembraba un módulo que deja de estar pendiente).

**Reglas**
- `.claude/rules/sql-entre-modulos.md`: pendientes sólo de la rebanada 4, sin condición de `provider_key`, conteo sólo de
  `payroll.periods`.
- `.claude/rules/tenancy-y-servicios.md`: el guarda `ITenantDeletionState`. Un webhook o worker nuevo que escriba filas de una
  empresa lo pregunta, sin caché.
- `.claude/rules/messaging.md`: `tenant_deleted`, fuera de la alerta; la purga de `messaging/…` por clave guardada y clave
  determinística.
- `.claude/rules/shopify.md`: `tenant_deleted` y el borrado de `webhook_deliveries` por dominio (D3).
- `.claude/rules/soporte-formulario-publico.md` y `.claude/rules/soporte-hub-notas-encuestas.md`: según la DA-1.
- `.claude/rules/geografia-ciudades.md`: la eliminación borra las ocurrencias, no la bandeja global (R4).

## 6. Pasos

Tres bloques, y cada tarea con su commit.

- **RED.** Si falla por compilación (clase o miembro inexistente), la evidencia es la salida del build, sin contenedores.
- **Integración.** Se corre filtrada por el nombre de la prueba (`--filter "FullyQualifiedName~<Nombre>"`), una clase a la vez y
  nunca dos corridas a la vez.
- **Lista pendiente.** Cada tarea de purgador saca sus tablas de `TenantDeletionPendingData` en el mismo commit y deja verde
  `TenantDeletionCoverageTests` (filtrada).

**El patrón de cada `<Modulo>TenantDataPurgerTests`** es el de la rebanada 2:

1. Dos empresas sembradas por la API o el harness del módulo: la de purgar y una testigo.
2. Resolver el purgador por `IEnumerable<ITenantDataPurger>` con su `Source`.
3. `TenantDataPurgerRows.OfAsync` antes.
4. `PurgeAsync`.
5. Afirmar 0 filas de la empresa en cada entrada de `Tables`, la testigo igual que antes, y un segundo `PurgeAsync` que devuelve 0.

Las pruebas de guardas ponen la empresa en eliminación con `TenantDeletion.Request(…)` por `ITenantDeletionRepository` y la unidad
de trabajo de Tenancy del host (el agregado real, no un `INSERT`). Para «después», además la llevan a `Completed` con
`TenantDeletion.Complete`.

### Bloque A: puerto y purgadores de mensajería, bots e integraciones

**Tarea 1. Puerto de la guarda.**
- RED (integración, filtrada, en `TenantDeletionPersistenceTests`):
  - `TheDeletionStateIsFalseWithoutARequest`: empresa registrada sin eliminación da `false`.
  - `TheDeletionStateIsTrueWhileRunningFailedAndAfterCompleted`: la misma empresa con una `TenantDeletion` en `Running` da `true`.
    Llevada a `Failed` (por `MarkFailedAsync` de la cola) da `true`, y llevada a `Completed` con la fila de `tenancy.tenants` ya
    borrada también da `true`.
  - `TheDeletionStateOfAnotherTenantIsFalse`.

  Falla por compilación.
- GREEN: `ITenantDeletionState`, `TenantDeletionState` y el registro.
- Firma: `Task<bool> IsDeletionRequestedAsync(Guid tenantId, CancellationToken cancellationToken);`
- Commit: `feat: tell other modules when a tenant deletion was requested`.

**Tarea 2. Messaging con sus archivos.**
- RED (integración, filtrada, `MessagingTenantDataPurgerTests`):
  - `ThePurgeLeavesNoMessagingRowOfTheTenantAndKeepsTheOtherOne`. Siembra por el harness: una conversación con un entrante con
    medio copiado (`DrainMediaAsync`) y otra con un mensaje programado con adjunto; una respuesta rápida con su orden; un equipo
    con un miembro; un horario con su conexión; un motivo de resolución usado por una conversación; una campaña con destinatarios;
    una plantilla con imagen retirada; una fila de `automation_inbox`.
  - `TheMediaObjectsLeaveTheBucket`: el doble de `IMessagingMediaStore` del proyecto ya no tiene `messaging/{t}/{messageId}` ni
    `messaging/scheduled/{t}/…`, y conserva las claves de la testigo.
  - `ADeterministicKeyWithoutStorageKeyIsAlsoDeleted`: el `storage_key` se anula por SQL después de copiar el medio (es el estado
    que deja `MediaCopyProcessor` si cae entre la subida y el `UPDATE`) y el objeto se borra igual.
  - `AnR2FailureKeepsTheRows`: el doble falla en `DeleteAsync`, la excepción sube y la conversación sigue.
  - `TheCountIsTheTenantConversations`: con dos conversaciones sembradas, `CountAsync` da `Conversations: 2` y los demás campos 0.

  Falla por compilación.
- GREEN: el purgador (orden de §2.3, lotes de §2.7), el registro, la salida del grupo `messaging` de la lista pendiente y la de
  `Conversations` de `TenantDeletionPendingData.CountAsync`.
- Commit: `feat: purge messaging with its media on tenant deletion`.

**Tarea 3. Automations y Ai.**
- RED (integración, filtrada):
  - `AutomationsTenantDataPurgerTests.ThePurgeLeavesNoAutomationsRowOfTheTenantAndKeepsTheOtherOne`: un chatbot publicado con una
    versión y una conexión; una plantilla; una simulación; una corrida con unidad y llamada HTTP (con `DrainAutomationsAsync` y el
    doble HTTP del proyecto).
  - `AiTenantDataPurgerTests.ThePurgeLeavesNoAiRowOfTheTenantAndKeepsTheOtherOne`: un agente con versión y conexión; una sesión con
    turno; una prueba; un hilo del copiloto con mensaje y pregunta; ajustes; un trabajo de modelo con `tool_call` y `usage_record`,
    con el proveedor de IA doble del proyecto.
- GREEN: los dos purgadores, el registro y la salida de sus grupos.
- Commit: `feat: purge chatbots and AI agents on tenant deletion`.

**Tarea 4. Integrations y Shopify.**
- RED (integración, filtrada):
  - `IntegrationsTenantDataPurgerTests.EveryConnectionOfTheTenantIsPurged` reemplaza a `OnlySiigoAndCoordinadoraConnectionsArePurged`.
    Siembra conexiones `siigo`, `whatsapp-cloud` y `zenvia` de la empresa, y una `siigo` de la testigo. Quedan 0 conexiones, 0
    secretos y 0 rutas de la empresa; la testigo intacta; el segundo `PurgeAsync` da 0.
  - `AnInstallStartedByTheTenantIsPurged`: un `shopify_installs` con `initiated_tenant_id` de la empresa se va, y uno sin tenant
    (iniciado desde Shopify) se queda.
  - `TenantDeletionPendingDataTests.AConnectionOfAnyProviderNoLongerBlocks`: con una conexión Zenvia, `FindAsync` da vacío.
  - `ShopifyTenantDataPurgerTests.ThePurgeLeavesNoShopifyRowOfTheTenantAndKeepsTheOtherOne`: una tienda conectada con el harness,
    un pedido entrado por webhook (espejo, edición y push), una importación con un problema, un vínculo de producto, una corrección
    de ciudad con su trabajo y un mapeo de línea.
  - `TheTenantWebhookDeliveriesLeaveAndTheOtherShopStays`: quedan 0 `webhook_deliveries` del dominio de la empresa, y siguen los
    del dominio de la testigo.
- GREEN: el purgador de Integrations ampliado; el de Shopify; la salida de `shopify.*` y de `shopify_installs` de la lista pendiente;
  la salida de la condición parcial de `FindTablesWithDataAsync`.
- Commit: `feat: purge every integration and the Shopify mirror on tenant deletion`.

### Bloque B: soporte, agenda y ciudades

**Tarea 5. Agenda y ocurrencias de ciudades.**
- RED (integración, filtrada):
  - `SchedulingTenantDataPurgerTests.ThePurgeLeavesNoSchedulingRowOfTheTenantAndKeepsTheOtherOne`: una sede con un recurso, un
    servicio, una sesión, un bloqueo, un cierre y una cita con su evento, todo sembrado por la API de Scheduling.
  - `GeographyTenantDataPurgerTests.ThePurgeLeavesNoOccurrenceOfTheTenantAndKeepsTheGlobalInbox`: una ocurrencia colombiana y una
    extranjera de la empresa y una de la testigo sobre la misma ciudad sin resolver. Quedan 0 ocurrencias de la empresa, la de la
    testigo, y la fila global de `unresolved_cities` (R4).

    Se siembra por `UnresolvedCityReporter` y `ForeignCityReporter`, la entrada del módulo, no por `INSERT`.
- GREEN: los dos purgadores, el registro y la salida de `geography.*` y `scheduling.*` de la lista pendiente.
- Commit: `feat: purge scheduling and unresolved city occurrences on tenant deletion`.

**Tarea 6. Support con sus PDF formales (depende de la DA-1 para mergear).**
- RED (integración, filtrada, `SupportTenantDataPurgerTests`):
  - `ThePurgeLeavesNoSupportRowOfTheTenantAndKeepsTheOtherOne`. Siembra por las APIs y el formulario público: un tipo de ticket; un
    ticket con acceso, adjunto, nota con archivo, mensaje, evento, encuesta y una respuesta formal con PDF (doble de `qcode-pdf` del
    proyecto); un documento legal publicado y aceptado; consentimiento; versión de formulario con organización (empresa de
    Companies); ajustes; una alerta sin asignar; un mensaje sin clasificar.
  - `TheFormalReplyPdfLeavesTheBucket`: el doble del bucket privado no tiene la clave de `ticket_reply_documents.storage_key`.
  - `AnR2FailureKeepsTheRows`: el doble falla, la excepción sube y el ticket sigue.
  - `TheSupportPurgerRunsBeforeTheCompaniesOne`: con la versión de formulario que apunta a una empresa de Companies, correr los dos
    purgadores por `TenantDeletionProcessor` no lanza `23001`.

  Falla por compilación (`ISupportDocumentStorage.PurgeAsync`).
- GREEN: `PurgeAsync` en el puerto y en `SupportDocumentStorage`; el purgador; el registro; la salida de `support.*` de la lista
  pendiente; los XML de `AfterReferrers` y de `CompaniesTenantDataPurger` (§2.4); las reglas de Support según la DA-1.
- Commit: `feat: purge support tickets with their formal reply files on tenant deletion`.

### Bloque C: guardas del criterio 2 y punta a punta

**Tarea 7. Webhooks de Meta (W1, W2).**
- RED:
  - (unitaria) `WebhookDiscardReasonsTests` incluye `tenant_deleted`. Falla por compilación.
  - (integración, filtrada, `TenantDeletionIntakeTests`, host propio):
    - `AWhatsAppInboundOfATenantBeingDeletedCreatesNoRow`: conexión sembrada; un primer entrante con la empresa sin eliminación
      llena la caché de ruta; se registra la eliminación `Running`; llega un segundo entrante de otro número de cliente
      (`MetaPayloads.InboundText`) y se corre `DrainDeliveriesAsync`. Afirma: la entrega queda procesada; ninguna conversación ni
      mensaje nuevo de la empresa; ningún cliente nuevo en `customers.customers` para ese teléfono; ninguna fila nueva en
      `automation_inbox`; la métrica de descarte suma `tenant_deleted`.
    - `EveryWhatsAppChangeOfATenantBeingDeletedWritesNothing` (`Theory` con `MetaPayloads.Status`, `History`, el eco, los
      contactos y `AccountUpdate`): con la eliminación `Running`, el conteo de filas de la empresa en las tablas de
      `MessagingTenantDataPurger.Tables` y en `customers.customers` no cambia.
    - `AnInstagramInboundOfATenantBeingDeletedCreatesNoRow`: lo mismo con `InstagramPayloads.Text`.
    - `AWebhookAfterTheDeletionCompletedCreatesNoRow`: caché de ruta llena; se corren los purgadores de Integrations y Messaging,
      la eliminación pasa a `Completed`, y un entrante del mismo número dentro de los 60 s no deja filas de la empresa.
- GREEN: el motivo nuevo, la consulta en `WebhookRouting` y el guarda en cada cambio con ruta.
- Commit: `feat: discard Meta webhooks of a tenant being deleted`.

**Tarea 8. Shopify (W3, Q1, Q2).**
- RED:
  - (unitaria) `ShopifyWebhookDeliveryProcessorTests.AnOrderOfATenantBeingDeletedIsIgnored`: con el doble del puerto en `true`,
    `ProcessAsync` devuelve `Ignored("tenant_deleted")` y el doble de la ingesta no recibe nada. Lo mismo para
    `customers/data_request` (sin auditoría) y `app/uninstalled` (sin `ReportUninstalledAsync`). Falla por compilación.
  - (integración, filtrada, `ShopifyTenantDeletionIntakeTests`):
    - `AnOrderWebhookOfATenantBeingDeletedCreatesNoMirrorRow`: tienda conectada con eliminación `Running`; un `orders/create`
      firmado con `ShopifyApiHarness.PostWebhookAsync` y drenado no deja filas en `shopify.orders` ni en `shopify.stores` nuevas.
    - `AnOperationalConnectionOfATenantBeingDeletedIsNotOperational`: `ListOperationalAsync` no la devuelve.
    - `ACitySynonymCreatesNoCorrectionJobForATenantBeingDeleted`: con ocurrencias de la empresa y de la testigo, el evento de
      sinónimo crea el trabajo sólo para la testigo.
- GREEN: el motivo `TenantDeleted` y los guardas W3, Q1 y Q2.
- Commit: `feat: ignore Shopify work of a tenant being deleted`.

**Tarea 9. Colas de mensajería, motor e IA (Q3, Q4, Q5).**
- RED:
  - (integración, filtrada, `AutomationsTenantDeletionIntakeTests`) `AnInboundQueuedBeforeTheDeletionRunsNoBot`: chatbot conectado;
    un entrante encolado con la empresa sin eliminación; se registra la eliminación `Running`; `DrainAutomationsAsync`. Afirma:
    ninguna `conversation_runs` ni `run_units`, ningún mensaje saliente, ni siquiera el de `StandDownAsync`.
  - (unitarias, `Modules.Ai.UnitTests`):
    - `AiInboxProcessor…ATenantBeingDeletedStartsNoSession`: el doble del puerto en `true`; no se crea sesión ni se llama al
      proveedor.
    - `AiModelWorker…AJobOfATenantBeingDeletedIsNotDispatched`: el doble del proveedor de IA no recibe la llamada.
  - (integración, filtrada, en `TenantDeletionIntakeTests`):
    - `ACampaignOfATenantBeingDeletedSendsNothing`: campaña programada; eliminación `Running`; `DrainCampaignsAsync` no congela
      destinatarios ni inserta mensajes, y el doble de Meta no recibe envíos.
    - `AScheduledMessageOfATenantBeingDeletedIsNotSent` (`DrainScheduledMessagesAsync`).
    - `AMediaCopyOfATenantBeingDeletedUploadsNothing` (`DrainMediaAsync`: el doble del bucket no recibe la clave).
    - `AHistorySyncRequestOfATenantBeingDeletedAsksNothing` (`DrainHistorySyncRequestsAsync`: el doble de Meta no recibe la
      petición).
- GREEN: los guardas Q3, Q4 y Q5, y los dobles del puerto en los proyectos de prueba que lo necesiten.
- Commit: `feat: stop queued messaging, bot and AI work of a tenant being deleted`.

**Tarea 10. Colas de soporte, agenda, avisos y ciudades (Q6 a Q9).**
- RED (unitarias, junto a las pruebas que ya existan de cada procesador, con el doble del puerto en `true`):
  - `SupportSurveySenderTests.ATenantBeingDeletedGetsNoSurvey`.
  - Un caso por cada uno de los otros tres workers de Support: no escribe en `ticket_messages`, `ticket_events` ni
    `unassigned_alerts`, ni llama al canal.
  - `AppointmentReminderProcessor…ATenantBeingDeletedGetsNoReminder`.
  - `InAppOutboxConsumer…AnEventOfATenantBeingDeletedCreatesNoNotification`: el evento queda consumido (inbox marcado) sin
    `in_app_notifications` ni push.
  - `UnresolvedCityReporter…` y `ForeignCityReporter…ATenantBeingDeletedReportsNoOccurrence`.

  Fallan por compilación (los constructores no reciben el puerto).
- GREEN: los guardas Q6 a Q9.
- Commit: `feat: stop support, scheduling, notification and city work of a tenant being deleted`.

**Tarea 11. Punta a punta (criterios 1, 2 y 3) y reglas.**
- RED (integración, host propio, `TenantDeletionMessagingApiTests` en `Modules.Messaging.IntegrationTests`):
  - `ATenantWithConversationsBotsIntegrationsAndTicketsIsDeletedWithItsFiles`. Empresa real registrada (como `RegisterAsync` de
    Tenancy) con:
    - conexión de WhatsApp;
    - conversación con medio copiado y mensaje programado con adjunto;
    - chatbot conectado;
    - agente de IA;
    - conexión de Siigo;
    - ticket de soporte por el formulario público.

    Luego se inactiva, se pide la vista previa, `POST …/deletion` responde 202 y no `deletion_unsupported_data`, y corre
    `DrainAsync`. Afirma:
    - `Completed`;
    - 0 filas de la empresa en cada `Tables` de los purgadores de esta rebanada;
    - los dobles de R2 sin claves `messaging/{t}/…` ni `messaging/scheduled/{t}/…`;
    - la testigo igual;
    - `audit.entries` conserva `tenancy.tenant.deleted`.
  - `ThePreviewCountsTheConversations`: con la misma siembra, la vista previa da `conversations: 1` y los demás campos según su
    módulo.
  - `AWebhookAfterTheTenantWasDeletedCreatesNothing`: después del caso anterior, el mismo entrante de WhatsApp firmado y drenado no
    deja ninguna fila con ese `tenant_id` en esas tablas ni en `customers.customers`.

  Si la siembra deja filas en un módulo todavía pendiente (rebanada 4), la solicitud responde `deletion_unsupported_data`. Se reporta
  como hallazgo y no se borra a mano.
- GREEN: el `InternalsVisibleTo` de Tenancy.Infrastructure para este proyecto, lo que falte en los purgadores, y las reglas de §5. La
  clase `TenantDeletionCoverageTests` completa corre una vez al final del bloque.
- Commit: `test: delete a tenant with conversations, bots and tickets end to end`.

**Cobertura de criterios:**
- Criterio 1: tareas 2 a 6 y 11.
- Criterio 2: tareas 1 y 7 a 10, y `AWebhookAfterTheTenantWasDeletedCreatesNothing`.
- Criterio 3: la salida de cada grupo de la lista pendiente (tareas 2 a 6), `AConnectionOfAnyProviderNoLongerBlocks`, la prueba de
  cobertura y el 202 de la tarea 11.

## 7. Atajos prohibidos

- Un purgador que borre tablas de otro módulo, o uno «de mensajería» en Bootstrapper con SQL crudo.
- Resolver el criterio 2 sólo borrando las rutas primero o con una etapa nueva para Integrations: la caché de 60 s, las entregas ya
  encoladas y el outbox siguen escribiendo.
- Cachear la guarda, o preguntar por `ITenantDirectory.GetStatusAsync` (no ve a una empresa eliminada y cambiaría lo que hace
  inactivar).
- Descartar un webhook con un motivo que ya existe (`unknown_route`, `module_off`) o sin `RecordDiscarded`: deja la métrica muda o
  dispara la alerta por algo esperado.
- Dejar que el guarda escriba algo «inofensivo» (`StandDownAsync`, el cliente por teléfono, la auditoría de cumplimiento) antes de
  salir.
- Tragar un error de R2 o de un purgador (`catch` vacío, log y seguir). En Support, purgar con el `DeleteAsync` best effort en vez
  de `PurgeAsync`.
- Hacer pasar la prueba de cobertura moviendo tablas a `TenantDeletionCoverage.Kept`, salvo lo que el owner decida en la DA-1, o
  declarando en `Tables` una columna que el purgador no deja sin filas.
- Sembrar filas de prueba con `INSERT` cuando el módulo tiene API, harness o reporter para crearlas; poner la empresa en eliminación
  con `INSERT` en vez del agregado `TenantDeletion`; simular un módulo propio. Sólo se simulan R2, el reloj, Meta, Shopify, el
  proveedor de IA y `qcode-pdf`, con los dobles que ya usan sus proyectos.
- Una prueba que sólo mire el status HTTP o el conteo sin comprobar filas y R2; una que calcule el conteo esperado con la misma
  consulta del purgador; una de guarda que no compruebe que **ninguna** fila de la empresa apareció, también en Customers.
- Una migración en esta rebanada (no hace falta ninguna).

## 8. Lo que queda al criterio del implementador

- El tamaño de lote de Messaging y si los demás purgadores borran en una o varias sentencias.
- `ExecuteSqlAsync` o `ExecuteDeleteAsync` para los borrados, mientras respete el orden de §2.3.
- Cómo expone `WebhookRouting` la guarda (un método aparte o devolviendo la ruta con su estado), siempre sin caché y con el motivo
  `tenant_deleted`.
- La clase exacta donde va el guarda en cada worker de Support y en los consumidores de Notifications que no heredan de
  `InAppOutboxConsumer`, siempre antes de la primera escritura.
- Cómo se siembra cada prueba con los arneses que ya tiene su proyecto, y el nombre de los dobles del puerto.
- El texto en inglés de los mensajes de log (`LoggerMessage`).
- Nada de §2.8: son decisiones registradas. Se implementa lo propuesto y se nombra cada una en el comentario de cierre. La DA-1 la
  decide el owner.
