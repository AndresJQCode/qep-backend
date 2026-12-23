# Guardas de eliminación y de módulo que faltan en los workers (tarjeta 623) — diseño

Tarjeta: 623 - [backend] Deuda: guardas de eliminación de tenant y de módulo que faltan en workers periódicos y de timbre
(<https://trello.com/c/CGTXq0f5>). Rama `feature/worker-guards-623`, con `develop` `11f1c008b` ya mergeado.

Risk: medio. Cambia qué hacen nueve workers con una empresa en eliminación o con Soporte apagado; con todo prendido no cambia nada.

Segunda versión (2026-12-23). La primera se escribió sin ver la 594. Ésta se revisó contra `PeriodicLoop`, `TenantSweep`,
`ITenantWorkGuard` y `PeriodicWorkerGuardInventory`, y suma dos workers de Storage (owner, 2026-12-22). Lo que cambió está en §2.2.

## 1. Qué y por qué

Hay workers que siguen escribiendo filas, o mandando mensajes, de una empresa con la eliminación pedida o con el módulo apagado. La 594
los dejó anotados como brechas (`Gap`) en `PeriodicWorkerGuardInventory`; esta tarjeta las cierra todas.

Criterios de aceptación (copiados de la tarjeta):

> cada worker de la lista aplica la guarda o queda eximido con motivo escrito en la regla del módulo; prueba por worker con tenant en
> eliminación / módulo apagado. Sin cambio de contrato ni migración.

Se numeran para los pasos:

- **CA-1.** Cada worker de la lista aplica la guarda o queda eximido con motivo escrito en la regla del módulo.
- **CA-2.** Prueba por worker con tenant en eliminación / módulo apagado.
- **CA-3.** Sin cambio de contrato ni migración.

Alcance sumado por el owner (comentario del 2026-12-22): `StagingCleanupWorker` y `UnreferencedFileSweepWorker`, a los que «les falta la
guarda de eliminación pedida». `PushDeliveryProcessor` sale de la lista: lo cerró la 621.

Prototipo: no aplica
Necesidad: ninguna
Evidencia: ninguna

Términos nuevos: ninguno. En `docs/glosario.md` la empresa es el **Espacio de trabajo** (`Tenant`) y su borrado la **Eliminación de
empresa** (`TenantDeletion`).

## 2. Diseño

### 2.1 Decisión por worker

«Eliminación» es `ITenantDeletionState.IsDeletionRequestedAsync`; «módulo», `ITenantModules.FindAsync`, donde un conjunto `null` (sólo el
stub) no bloquea.

| Worker o procesador | Eliminación | Módulo |
| --- | --- | --- |
| `SupportThreadFollower` | Ya la tiene; pasa a `SupportWorkGuard` | **Se agrega** |
| `SupportAutoCloser` | Ya la tiene; pasa a `SupportWorkGuard` | **Se agrega** |
| `SupportSurveyAnswers` | **Se agrega** (tres operaciones) | **Se agrega** |
| `SupportSurveySender` | Ya la tiene (`ProcessAsync`) | **Se agrega**, como «sin encuesta» |
| `InstagramTokenRefreshWorker` | **Se agrega** | No se pide |
| `ShopifyTokenRefreshWorker` | **Eximido el refresco; se guarda el reporte del rechazo** | No se pide |
| `BalanceChangePublisher` | **Se agrega** | No se pide |
| `PaymentProofMoveProcessor` | **Se agrega** | No se pide |
| `StagingCleanupProcessor` | **Se agrega** (sus tres pasadas) | No se pide |
| `UnreferencedFileSweep` y `HrDocumentOrphanSweep` (`UnreferencedFileSweepWorker`) | **Se agrega** | No se pide |
| `PaymentProofDetachProcessor` | **Eximido** | No se pide |
| `ProductImageReleaseProcessor` | **Eximido** | No se pide |
| `HistorySyncRequestProcessor` | Ya la tiene | Ya la aplica `IntegrationConnections` |
| `ShopifyCityCorrectionProcessor` | Ya la tiene | **Eximido** |
| `QuotationExpirationProcessor` | Ya la tiene | **Eximido** |
| `TaskNoticeEscalationProcessor` y `HrBirthdayDeliveryProcessor` | Ya la tienen (`LeasedClaimLoop`, 600 y 621) | **Eximidos** |

«No se pide» es una respuesta `NotNeeded` con motivo que el inventario de la 594 ya trae y no cambia.

### 2.2 Qué cambió con la 594, la 600 y la 621 ya en `develop`

- **Se acabó el traslape.** Las tres están mergeadas. Los dos de Notifications ya tienen la guarda de eliminación, así que aquí sólo falta
  su regla de módulo, su prueba y su entrada. No se toca su código.
- **`SupportWorkGuard` usa `ITenantWorkGuard`** y no los dos puertos de Tenancy, como preveía la primera versión.
- **Ningún worker de la lista pasa a `TenantSweep`.** Reclaman colas o recorren filas de todas las empresas; `TenantSweep` es para quien
  recorre empresas una a una. Por eso su entrada es `AppliedBy` o `NotNeeded`.
- **El inventario se cierra.** Las 14 entradas de `FrozenGaps` salen y el conjunto queda vacío. `TheGapsOnlyShrink` sigue comparándolo: una
  brecha nueva tendría que volver a entrar a la vista.
- **Entra `HrDocumentOrphanSweep`.** Lo corre el mismo `UnreferencedFileSweepWorker`, pero no pasa por `UnreferencedFileReleaser`: guardar
  sólo la clase base lo dejaría por fuera.

Las decisiones de la primera versión se comprobaron contra el código y siguen vigentes. Sólo se reescribió el motivo de
`ProductImageReleaseProcessor` (§2.5).

### 2.3 Soporte

**El problema que no se ve en la tarjeta.** `SupportThreadFeed` y `SupportSurveyFeed` leen los primeros N de **todas** las empresas. Una
con Soporte apagado ocuparía esos puestos todo el tiempo que dure la ventana (24 horas en el hilo, 14 días en la encuesta). Con sólo la
guarda por fila, un lote lleno de una empresa apagada dejaría a las demás sin seguimiento. Hay que sacarla **antes** del `LIMIT`, que es lo
que ya manda `tenancy-y-servicios.md`.

**`SupportWorkGuard`** (nueva, capa Application de Support, *scoped*) reúne lo que hoy estaría en tres sitios:

```csharp
public sealed class SupportWorkGuard(ITenantWorkGuard guard)
{
    // Primero la eliminación, después el módulo (TenantModuleKeys.Support), como TenantSweep. Sin caché propia.
    public Task<bool> CanRunAsync(Guid tenantId, CancellationToken cancellationToken);

    // Lee hasta take filas de empresas que pueden correr. Si la página vino llena y trajo empresas bloqueadas, vuelve a leer sin ellas.
    public Task<IReadOnlyList<T>> ListRunnableAsync<T>(
        int take,
        Func<IReadOnlyCollection<Guid>, Task<IReadOnlyList<T>>> read,
        Func<T, Guid> tenantOf,
        CancellationToken cancellationToken);
}
```

- `ListRunnableAsync` pregunta una vez por empresa de la página. Cada relectura excluye al menos una empresa más, así que termina. La lista
  de excluidas no pasa de una llamada a otra.
- Es el ciclo de `AiSessionSweeper.SweepIdleAsync`. No se usa `LeasedClaimLoop`: es interno de Notifications y reclama con lease; estos
  feeds sólo leen.

**Lecturas con exclusión.** `ListPendingAsync`, `ListReassignableUnclassifiedAsync`, `ListTapsAsync`, `ListCommentsAsync` y
`ListPromptPendingAsync` reciben `IReadOnlyCollection<Guid> excludedTenants`. En los feeds es `tenant_id <> ALL({ids})`; en
`ListPendingAsync` va dentro del CTE `followed`. `ListPromptPendingAsync` devuelve además la empresa, con un record
`SupportPendingPrompt(Guid TenantId, Guid SurveyId)`; `SupportSurveyAnswers.ListPendingPromptsAsync` sigue devolviendo ids, y
`SupportSurveyWorker` no cambia.

**Si la guarda falla al listar.** `ListRunnableAsync` no atrapa el error de la pregunta: se corta la pasada entera y se reintenta en el
tick siguiente. Si no se sabe, no se escribe.

**Un scope por elemento en el seguimiento del hilo (corrección de la revisión).** `ITenantModules` memoiza por scope y el worker corría la
pasada entera en uno solo, así que la segunda pregunta no veía un módulo apagado a mitad de pasada. `SupportThreadFollowWorker.RunOnceAsync`
recorre las dos lecturas y corre cada elemento en su propio scope, como `SupportAutoCloseWorker`; `SupportThreadFollower.ProcessBatchAsync`
ya no existe (`TurningSupportOffInTheMiddleOfAPassStopsTheRestOfTheBatch`).

**Por worker:**

- **`SupportThreadFollower`:** las dos lecturas pasan por `ListRunnableAsync`, y `FollowAsync` y `ReassignAsync` cambian su pregunta por
  `CanRunAsync`. Al prender Soporte se vincula lo de las últimas `FeedLookbackHours`; lo anterior no, igual que con un worker caído.
- **`SupportSurveyAnswers`:** las tres lecturas pasan por `ListRunnableAsync`. `RecordTapAsync` y `RecordCommentAsync` preguntan antes de
  abrir la transacción; `SendPromptAsync`, después de cargar la encuesta y antes de mandar. La segunda pregunta no sobra: entre la lectura y
  el envío pasan los demás elementos del lote.
- **`SupportAutoCloser`:** `CloseIfDueAsync` cambia su pregunta por `CanRunAsync`. No hace falta excluir: recorre por cursor y una empresa
  bloqueada no tapa a las demás. Al prender Soporte cierra los vencidos en la pasada siguiente; cerrar no le escribe al cliente.
- **`SupportSurveySender`:** con Soporte apagado, `DecideAsync` deja la encuesta `Skipped` con `survey_disabled`, junto a la revisión de
  `SurveyEnabled` y con `SupportConversationRules.IsEnabledAsync`. No usa `CanRunAsync` porque los dos casos terminan distinto: en
  eliminación queda `Pending` y con el módulo apagado se cierra. Dejarla `Pending` le mandaría al cliente, meses después, la encuesta de una
  atención vieja, y mientras tanto cada fila se reclamaría de nuevo cada 2 minutos. El código `survey_disabled` ya existe: no cambia el
  contrato.

### 2.4 Integrations y Wms

**`InstagramTokenRefreshWorker`: guarda.** En `RefreshOneAsync`, justo después de comprobar que la conexión existe y está `Active`: con la
eliminación pedida devuelve `Outcome.Deferred` sin llamar a Meta ni guardar. No se exime como Shopify porque el token vive 60 días y se
refresca con 15 de margen: la baja, que corre al comienzo de la eliminación, lo encuentra vigente. Además, refrescarlo a la vez podría
dejarle a la baja un token ya cambiado.

**`ShopifyTokenRefreshWorker`: exención parcial.** El token dura cerca de una hora, y `IntegrationsTenantProviderOffboarding` no refresca:
con el token vencido anota `Failed`/`token_expired` y la app queda instalada. Dejar de refrescar haría fallar la baja de una eliminación que
tarde en correr. La exención llega hasta ahí. Reportar un rechazo (`ReportTokenExpiredAsync`) escribe el estado, la auditoría y un evento, no
ayuda a la baja, y después de `appUninstall` el rechazo lo provocamos nosotros. Los dos puntos que reportan (sin refresh token y 4xx
definitivo) pasan por un método privado que, con la eliminación pedida, no reporta, registra `skipped`/`tenant_deleted` con `LogOutcome` y
devuelve `Outcome.Skipped`. Es el criterio de `ShopifyWebhookDeliveryProcessor`, que no reporta la desinstalación. En el inventario queda
`AppliedBy` a sí mismo, con un comentario que dice que el refresco está eximido.

**`BalanceChangePublisher`: guarda.** En `PublishOnceAsync`, después de `DequeueAllAsync`: pregunta una vez por empresa distinta del lote y no
publica las claves de las que se están eliminando. Salen de la cola igual, que es lo que haría el purgador. **Sigue devolviendo las claves
sacadas**, no los eventos publicados, porque el ciclo compara ese número con `BatchSize` para saber si queda más.

### 2.5 Storage

**La regla, por clase.** En Storage, quien **registra algo nuevo** o **decide solo** qué borrar (un barrido) lleva la guarda. Quien **ejecuta
un retiro que otro módulo ya pidió** por el outbox queda eximido. Un barrido no pierde nada al saltarse la empresa: `StorageTenantDataPurger`
se lleva todas sus filas, en cualquier estado, con sus objetos de R2. Un retiro pedido, en cambio, puede dejar una copia pública a la vista.

**`PaymentProofMoveProcessor`: guarda.** En `MoveAsync`, después de leer el payload: con la eliminación pedida registra un aviso y marca el
mensaje procesado sin mover nada, como `WmsInventoryEventsProcessor`. No queda ningún archivo suelto: el purgador de Storage borra el
temporal y el de Quotations borra la copia pública por la clave del comprobante.

**`StagingCleanupProcessor`: guarda en sus tres pasadas.**

- **Adjuntos de Soporte sin reclamar y comprobantes sin vincular:** la pregunta va al comienzo del `try` de
  `TryPurgeUnclaimedSupportAttachmentAsync` y de `TryPurgeUnattachedPaymentProofAsync`. Con `true` devuelven `false`, y el archivo entra en
  los `skipped` que esas pasadas ya usan: no tapa a los demás. Si la pregunta falla, el `catch` de cada archivo lo conserva.
- **Subidas abandonadas:** esta pasada toma sólo las 100 más viejas y no avanza. Un salto por fila dejaría a una empresa ocupando el lote, así
  que se la excluye **antes del `LIMIT`** (`!excluded.Contains(file.TenantId)`) y se vuelve a leer si la página vino llena, como
  `AiSessionSweeper.SweepIdleAsync`. La lista de excluidas dura una pasada.

**`UnreferencedFileSweepWorker`: guarda en sus barridos, no en el worker.**

- **`UnreferencedFileSweep`** (base de `ChatbotMediaSweep`, `LeaveAttachmentSweep` y `TemplateHeaderImageSweep`): la pregunta va en
  `ReleaseAsync`, por archivo y dentro de su `try`. Con `true` devuelve `false`; si falla, el archivo se queda y se registra con
  `LogFileFailed`. Recorre por cursor, así que no hace falta excluir.
- **`HrDocumentOrphanSweep`:** la pregunta va en `SweepTenantAsync`, dentro del `try` que purga y antes de `PurgeAsync`. Se pregunta una vez
  por empresa y página.
- **No va en `UnreferencedFileReleaser` ni en `HrDocumentPurge`:** los comparten `ChatbotMediaReleaseProcessor` y
  `HrDocumentReleaseProcessor`, que ejecutan un retiro pedido y quedan eximidos por clase.

**`PaymentProofDetachProcessor`: eximido.** Lo que borra incluye la copia pública de un adjunto que ya ningún pedido guarda y que Storage
puede no tener registrada: ningún purgador conoce esa clave. Si se salta, el comprobante queda público; el barrido de huérfanos es la única
otra red y arranca en `DryRun`. Comparte worker con el movimiento, y el inventario tiene una sola respuesta por worker: la entrada queda
`AppliedBy` con `PaymentProofMoveProcessor`, y un comentario encima dice por qué el retiro no pregunta.

**`ProductImageReleaseProcessor`: eximido.** Ejecuta un retiro que Catalog ya pidió, y retira también las copias públicas de la foto. Marcar el
mensaje sin hacer nada las dejaría públicas hasta que la purga termine, y una eliminación `Failed` puede tardar; dejarlo sin marcar ocuparía
el lote de 20. Su auditoría no queda huérfana: `audit.entries` se conserva al eliminar la empresa (`TenantDeletionCoverage.Kept`). Después
de la purga no hace nada, porque ya no hay fila. Lo mismo vale para sus hermanos de timbre (`TemplateHeaderImageReleaseProcessor`,
`ChatbotMediaReleaseProcessor` y `HrDocumentReleaseProcessor`), que la tarjeta no nombra: no se tocan.

### 2.6 La regla de módulo que faltaba

**Regla.** Un worker lleva la guarda de módulo cuando **empieza** algo nuevo por la empresa con datos de ese módulo: vincular, cerrar,
encuestar, avisar. Queda eximido cuando **termina** algo que ya se pidió con el módulo prendido, cuando registra un hecho de la fecha, o
cuando sólo hace mantenimiento. Con ella:

- **`ShopifyCityCorrectionProcessor`: eximido.** Corrige pedidos y clientes que ya están en QEP, por una decisión del operador sobre el
  sinónimo. El envío a Shopify que encola sí mira el módulo, por `ShopifyConnectionDirectory`.
- **`HistorySyncRequestProcessor`: ya cubierto.** `ResolveSenderAsync` llega a `IntegrationConnections.ResolveAsync`, que pregunta
  `ITenantModules.FindAsync` y con Mensajería apagada no entrega la conexión. No le pide nada a Meta y la fila queda `Pending` con
  `connection_unavailable`. La entrada pasa a `AppliedBy` con ese tipo.
- **`QuotationExpirationProcessor`: eximido.** Vencer es un hecho de la fecha, no un aviso. Congelarlo dejaría como vigentes cotizaciones
  vencidas, que otros módulos leen y que se verían así al prenderlo.
- **`TaskNoticeEscalationProcessor` y `HrBirthdayDeliveryProcessor`: eximidos.** Mandan a lo sumo un aviso por una fila que nació con el
  módulo prendido, y antes de mandarlo revisan que siga teniendo sentido (leída, cerrada o reasignada; vencida ese mismo día).

### 2.7 Decisiones

Ya aprobadas por el owner con la primera versión: las de Soporte, Instagram, Shopify, Wms, el movimiento y las exenciones. Nuevas:

Decisión tomada: `StagingCleanupProcessor` pregunta en sus tres pasadas, también en la de subidas abandonadas, que no audita; alternativa:
guardar sólo las dos que publican `storage.file.purged`; se deshace con: revertir el commit del paso 9.

Decisión tomada: la guarda de los barridos va en `UnreferencedFileSweep` y en `HrDocumentOrphanSweep`; alternativa: ponerla en
`UnreferencedFileReleaser` y `HrDocumentPurge`, que también cambiaría a dos consumidores eximidos; se deshace con: revertir el commit del
paso 10.

Decisión tomada: `ProductImageReleaseProcessor` sigue eximido, con un motivo más preciso; alternativa: darle la guarda y marcar el mensaje
procesado sin purgar; se deshace con: agregar la pregunta en `ReleaseAsync` y cambiar su entrada a `AppliedBy`.

Decisión tomada: `SupportWorkGuard` se apoya en `ITenantWorkGuard`; alternativa: los dos puertos de Tenancy; se deshace con: cambiar su
constructor.

Decisiones pendientes del owner: ninguna.

### 2.8 Alternativas descartadas

- **Camino corto: un `if` por fila en Soporte y en las subidas abandonadas.** No, porque una empresa bloqueada frenaría el lote de las demás.
- **Camino corto: cambiar las 14 brechas a `NotNeeded`.** La prueba pasaría y los workers seguirían escribiendo.
- **Pasar estos workers a `TenantSweep`.** No, porque cambiaría reclamos y transacciones (594, §2.2).
- **Filtrar por SQL contra `tenancy.tenant_modules` en los feeds.** No, porque se salta `ITenantModules` (dependencias entre módulos y
  conjunto `null`) y no sirve para `ListPromptPendingAsync`, que vive en Support.Infrastructure.
- **Subir `ListRunnableAsync` a BuildingBlocks.** No, porque sólo la usa Soporte.
- **Eximir a Shopify del todo.** No, porque el motivo sólo cubre el refresco.
- **Guardar también Detach y Release, por uniformidad.** No, porque deja copias públicas a la vista.
- **Darle al inventario una respuesta por procesador.** No, porque sólo un worker tiene dos y un comentario alcanza.

## 3. Código a imitar

| Pieza | Archivo |
| --- | --- |
| `SupportWorkGuard.CanRunAsync` | `src/BuildingBlocks/BuildingBlocks.Infrastructure/Workers/TenantSweep.cs` (`RunTenantAsync`: orden de las preguntas) |
| Relectura con empresas excluidas (Soporte y subidas abandonadas) | `src/Modules/Ai/Modules.Ai.Application/AiSessionSweeper.cs` (`SweepIdleAsync`) |
| Exclusión en SQL | `src/Modules/Notifications/Modules.Notifications.Infrastructure/HrBirthdays/HrBirthdayDeliveryProcessor.cs` (`tenant_id <> ALL(...)`) |
| Mensaje del outbox procesado sin efecto | `src/Modules/Wms/Modules.Wms.Infrastructure/Messaging/WmsInventoryEventsProcessor.cs` (`LogTenantDeleted`) |
| Una pregunta por empresa del lote | `src/Modules/Shopify/Modules.Shopify.Application/ShopifyCityCorrections.cs` (`TenantsBeingDeleted`) |
| «Sin encuesta» por módulo apagado | `src/Modules/Support/Modules.Support.Application/Surveys/SupportSurveySender.cs` (`WhatsAppAsync`, `MessagingDisabled`) |
| Archivo que se conserva sin tapar a los demás | `src/Modules/Storage/Modules.Storage.Infrastructure/ObjectStorage/StagingCleanupProcessor.cs` (retenido por una sonda) |
| Entradas `AppliedBy` y `NotNeeded` | `tests/ArchitectureTests/ArchitectureTests/PeriodicWorkerGuardInventory.cs` |
| Doble de `ITenantWorkGuard` | `tests/Bootstrapper/Bootstrapper.UnitTests/Workers/TenantSweepTests.cs` (`FakeGuard`) |
| Doble de `ITenantDeletionState` | `tests/Modules/Notifications/Modules.Notifications.UnitTests/LeasedClaimLoopTests.cs` (`FakeDeletionState`) |
| Prueba de eliminación | `tests/Modules/Support/Modules.Support.IntegrationTests/SupportThreadFollowerTests.cs` (`AnInboundOfATenantBeingDeletedIsNotLinked`) |
| Prueba de lote lleno | `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/HrBirthdayDeliveryTests.cs` (`ManyRowsOfATenantBeingDeletedDoNotHoldBackTheOthers`) |
| Prueba de módulo apagado | `tests/Modules/Support/Modules.Support.IntegrationTests/UnassignedAlertWorkerTests.cs` (`ATenantWithSupportOffGetsNoAlertUntilItIsTurnedOn`) |
| Prueba de un barrido | `tests/Modules/Storage/Modules.Storage.UnitTests/ChatbotMediaSweepTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal; los `.cs` se editan con la herramienta de edición; ejecución por bloques; el implementador no corre
  el gate; `docs/estado.md` no se toca en la rama; el commit termina con `Session:`.
- `.claude/rules/tenancy-y-servicios.md`, «La guarda de eliminación»: pregunta por la solicitud, sin caché, y con `true` no escribe nada; un
  barrido por lotes excluye antes del `LIMIT`. «Un worker periódico nuevo»: las dos guardas se declaran en el inventario. «La baja ante los
  proveedores»: corre una vez y no refresca.
- `.claude/rules/build-y-despliegue.md`: `MultiReplicaInventory` y `PeriodicWorkerGuardInventory` cambian en el mismo commit que su evidencia.
- `.claude/rules/shopify.md`: el token de Shopify sólo lo refresca su worker, bajo su candado.
- `.claude/rules/storage-r2.md` y `.claude/rules/rrhh.md`: Storage y la purga de `HrDocument`.
- `.claude/rules/wms.md`: «Un worker nuevo de Wms que escriba filas de una empresa lleva la misma guarda».
- `.claude/rules/soporte-tickets.md`: el lookback del feed no se quita; un vínculo no sube la versión; las pruebas usan `OpenOwnHostAsync`.
- `.claude/rules/soporte-hub-notas-encuestas.md`: el reclamo cubre un envío; el mensaje que pide el comentario sale una vez.
- `.claude/rules/soporte-formulario-publico.md`: el tope de `SupportAttachmentLookback` no se quita.
- `.claude/rules/sql-entre-modulos.md`: los feeds leen por nombre. No se agrega ninguna columna ni tabla nueva.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre y una corrida a la vez.
- `.claude/rules/messaging.md`, `.claude/rules/geografia-ciudades.md` y `.claude/rules/quotations-pos-catalog.md`: se leen antes del bloque 3.

## 5. Archivos

**Crear**

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Support/Modules.Support.Application/SupportWorkGuard.cs` | Las dos guardas y la lectura que salta empresas bloqueadas |
| `tests/Modules/Support/Modules.Support.UnitTests/SupportWorkGuardTests.cs` | Pruebas de la guarda y de la relectura |

**Modificar, `src/`**

| Archivo | Cambio |
| --- | --- |
| `src/Modules/Support/Modules.Support.Infrastructure/SupportInfrastructureExtensions.cs` | Registra `SupportWorkGuard` |
| `src/Modules/Support/Modules.Support.Application/ISupportThreadFeed.cs` | `excludedTenants` en las dos lecturas |
| `src/Modules/Support/Modules.Support.Application/ISupportSurveyFeed.cs` | `excludedTenants` en toques y comentarios |
| `src/Modules/Support/Modules.Support.Application/ISupportSurveyRepository.cs` | `ListPromptPendingAsync` con `excludedTenants` y `SupportPendingPrompt` |
| `src/Bootstrapper/SupportThreadFeed.cs` | La exclusión en el SQL, antes del `LIMIT` |
| `src/Bootstrapper/SupportSurveyFeed.cs` | Igual |
| `src/Modules/Support/Modules.Support.Infrastructure/Persistence/SupportSurveyRepository.cs` | La exclusión y la empresa en la consulta |
| `src/Modules/Support/Modules.Support.Application/Thread/SupportThreadFollower.cs` | Usa `SupportWorkGuard` |
| `src/Modules/Support/Modules.Support.Application/Surveys/SupportSurveyAnswers.cs` | Usa `SupportWorkGuard` en lecturas y operaciones |
| `src/Modules/Support/Modules.Support.Application/AutoClose/SupportAutoCloser.cs` | Usa `SupportWorkGuard` |
| `src/Modules/Support/Modules.Support.Application/Surveys/SupportSurveySender.cs` | `survey_disabled` con Soporte apagado |
| `src/Modules/Integrations/Modules.Integrations.Infrastructure/Meta/InstagramTokenRefreshWorker.cs` | Guarda en `RefreshOneAsync` |
| `src/Modules/Integrations/Modules.Integrations.Infrastructure/Shopify/ShopifyTokenRefreshWorker.cs` | Reporte del rechazo con guarda; motivo de la exención en el XML |
| `src/Modules/Wms/Modules.Wms.Infrastructure/Workers/BalanceChangePublisher.cs` | Guarda por empresa del lote; corrige el XML de lo que devuelve |
| `src/Modules/Storage/Modules.Storage.Infrastructure/PaymentProofs/PaymentProofMoveProcessor.cs` | Guarda en `MoveAsync` |
| `src/Modules/Storage/Modules.Storage.Infrastructure/ObjectStorage/StagingCleanupProcessor.cs` | Guarda en las tres pasadas |
| `src/Modules/Storage/Modules.Storage.Infrastructure/UnreferencedFiles/UnreferencedFileSweep.cs` | Guarda en `ReleaseAsync` |
| `src/Modules/Storage/Modules.Storage.Infrastructure/UnreferencedFiles/ChatbotMediaSweep.cs` | Pasa el puerto a la base |
| `src/Modules/Storage/Modules.Storage.Infrastructure/UnreferencedFiles/LeaveAttachmentSweep.cs` | Igual |
| `src/Modules/Storage/Modules.Storage.Infrastructure/TemplateImages/TemplateHeaderImageSweep.cs` | Igual |
| `src/Modules/Storage/Modules.Storage.Infrastructure/HrDocuments/HrDocumentOrphanSweep.cs` | Guarda en `SweepTenantAsync` |
| `src/Modules/Storage/Modules.Storage.Infrastructure/PaymentProofs/PaymentProofDetachProcessor.cs` | Sólo el comentario de la exención |
| `src/Modules/Storage/Modules.Storage.Infrastructure/ProductImages/ProductImageReleaseProcessor.cs` | Sólo el comentario de la exención |

**Modificar, `tests/`**

| Archivo | Cambio |
| --- | --- |
| `tests/ArchitectureTests/ArchitectureTests/PeriodicWorkerGuardInventory.cs` | Las 14 brechas salen de `Workers` y de `FrozenGaps`, cada una con su paso; al final se borran `GapCard` y `UndecidedCard` y se ajusta el XML |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` | Las líneas citadas de `PaymentProofMoveProcessor`, `StagingCleanupProcessor`, `ProductImageReleaseProcessor` y `SupportSurveyRepository`, si se corren |
| `tests/Modules/Support/Modules.Support.IntegrationTests/SupportBootstrapperAdaptersTests.cs` | Firma nueva y prueba de la exclusión |
| `tests/Modules/Support/Modules.Support.IntegrationTests/SupportThreadFollowerTests.cs` | Soporte apagado y lote lleno |
| `tests/Modules/Support/Modules.Support.IntegrationTests/SupportSurveyApiTests.cs` | Respuestas con eliminación y con Soporte apagado |
| `tests/Modules/Support/Modules.Support.IntegrationTests/SupportAutoCloseApiTests.cs` | Cierre con Soporte apagado |
| `tests/Modules/Support/Modules.Support.UnitTests/SupportSurveySenderTests.cs` | Envío con Soporte apagado |
| `tests/Modules/Integrations/Modules.Integrations.IntegrationTests/InstagramConnectApiTests.cs` | Refresco de Instagram en eliminación |
| `tests/Modules/Integrations/Modules.Integrations.IntegrationTests/ShopifyTokenRefreshWorkerTests.cs` | Refresco y rechazo de Shopify en eliminación |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/BalanceChangePublisherTests.cs` | Publicación en eliminación |
| `tests/Modules/Storage/Modules.Storage.IntegrationTests/PaymentProofMoveTests.cs` | Movimiento en eliminación |
| `tests/Modules/Storage/Modules.Storage.IntegrationTests/PaymentProofStagingCleanupTests.cs` | Las tres pasadas en eliminación y el lote lleno |
| `tests/Modules/Storage/Modules.Storage.IntegrationTests/HrDocumentOrphanSweepTests.cs` | PDF huérfano en eliminación |
| `tests/Modules/Storage/Modules.Storage.UnitTests/UnreferencedFileTestDoubles.cs` | Doble de `ITenantDeletionState` |
| `tests/Modules/Storage/Modules.Storage.UnitTests/ChatbotMediaSweepTests.cs` | Constructor y pruebas de la guarda (borrado lógico) |
| `tests/Modules/Storage/Modules.Storage.UnitTests/LeaveAttachmentSweepTests.cs` | Constructor y prueba de la guarda (purga) |
| `tests/Modules/Storage/Modules.Storage.UnitTests/TemplateHeaderImageSweepTests.cs` | Sólo el constructor |
| `tests/Modules/Storage/Modules.Storage.IntegrationTests/PaymentProofDetachTests.cs` | Exención del retiro |
| `tests/Modules/Storage/Modules.Storage.IntegrationTests/ProductImageReleaseTests.cs` | Exención de la foto |
| `tests/Modules/Shopify/Modules.Shopify.IntegrationTests/ShopifyCityCorrectionFlowTests.cs` | Corrección con Shopify apagado |
| `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/TenantDeletionIntakeTests.cs` | Historial con Mensajería apagada, junto a la de eliminación |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationExpirationApiTests.cs` | Vencimiento con Cotizaciones apagado |
| `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/TaskNoticeEscalationTests.cs` | Aviso con Soporte apagado |
| `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/HrBirthdayDeliveryTests.cs` | Aviso con RRHH apagado |

**Modificar, reglas**

| Archivo | Qué se escribe |
| --- | --- |
| `.claude/rules/tenancy-y-servicios.md` | Después de «La guarda de eliminación», la regla de módulo de §2.6, y el motivo de los dos de Notifications, que no tienen regla propia |
| `.claude/rules/soporte-tickets.md` | Seguimiento y cierre con Soporte apagado; `SupportWorkGuard`; por qué los feeds reciben `excludedTenants` |
| `.claude/rules/soporte-hub-notas-encuestas.md` | Encuesta con Soporte apagado: `survey_disabled` y respuestas sin efecto |
| `.claude/rules/shopify.md` | Exención parcial de Shopify, guarda de Instagram y exención de módulo de la corrección de ciudades |
| `.claude/rules/storage-r2.md` | La regla por clase de §2.5, con el motivo de la copia pública |
| `.claude/rules/wms.md` | `BalanceChangePublisher` lleva la guarda y devuelve claves sacadas |
| `.claude/rules/messaging.md` | El historial: guarda propia de eliminación y módulo resuelto por `IntegrationConnections` |
| `.claude/rules/quotations-pos-catalog.md` | El vencimiento: guarda de eliminación y exención de módulo |

No se crean migraciones ni cambian referencias de proyecto: Support, Integrations, Storage y Wms ya llegan a `Modules.Tenancy.Application`,
e `ITenantWorkGuard` está en `BuildingBlocks.Application`.

## 6. Pasos

Un commit por paso. Las pruebas de integración usan Testcontainers y corren filtradas:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>" -e DOCKER_HOST=npipe://./pipe/kiri`. Si el RED esperado es de compilación, la
evidencia es la salida del build, sin contenedores.

- **La eliminación** se pide con `TenantDeletionTestSupport.RequestTenantDeletionAsync`. Donde el host tenga prendido el
  `TenantDeletionWorker` se usa `completed: true`, que la guarda trata igual y el worker no toma.
- **Un módulo** se apaga con el ayudante de cada harness, o con `UPDATE tenancy.tenant_modules SET status = 'inactive'`. La prueba
  comprueba con `ITenantModules` que quedó apagado: un `UPDATE` que no toca ninguna fila la dejaría en verde sin probar nada.
- **El inventario va en el mismo commit que la guarda.** Cambiar la entrada a `AppliedBy` y sacarla de `FrozenGaps` es un RED rápido y sin
  contenedores: `EveryAppliedByTypeAsksForItsGuard` falla hasta que el código pregunta. Acompaña a la prueba de comportamiento, no la
  reemplaza.
- **Una exención, o algo que ya funciona, nace en verde.** Su RED es por mutación: se pone (o se quita) la guarda a mano, se guarda la salida
  en rojo y se restaura.

### Bloque 1: Soporte

1. **`SupportWorkGuard`.** Pruebas (`SupportWorkGuardTests`, unitarias, con un doble de `ITenantWorkGuard`):
   - `ATenantBeingDeletedCannotRun`, `ATenantWithSupportOffCannotRun` (la clave preguntada es `support`) y `AnyOtherTenantCanRun`.
   - `AFullPageOfABlockedTenantDoesNotHideTheOthers`: con `take` 2 y las dos primeras filas de una empresa bloqueada, devuelve las de la otra.
   - `APageThatIsNotFullLeavesTheBlockedRowsOut`: devuelve sólo las filas de la empresa que puede correr.

   Cambio: la clase y su registro. RED: compilación.
2. **Lecturas con exclusión.** Prueba (`SupportBootstrapperAdaptersTests`): `TheFeedsLeaveOutTheExcludedTenants`. Con filas de dos empresas,
   cada una de las cinco lecturas con una excluida devuelve sólo las de la otra, y con la lista vacía las de las dos. Cambio: los tres
   puertos, los dos feeds y el repositorio. Quienes llaman pasan `[]` por ahora. RED: compilación.
3. **`SupportThreadFollower`.** Pruebas (`SupportThreadFollowerTests`):
   - `AnInboundOfATenantWithSupportOffIsNotLinkedUntilItIsTurnedOn`: ni vínculo, ni cambio de estado, ni fila sin clasificar; al prenderlo, la
     pasada siguiente lo vincula.
   - `AnUnclassifiedRowOfATenantWithSupportOffIsNotReassigned`.
   - `AFullBatchOfATenantWithSupportOffDoesNotHoldBackTheOthers`: con `ProcessBatchAsync(1)` y el entrante más viejo de la empresa apagada,
     se vincula el de la otra.

   Cambio: el seguidor. Inventario: las dos respuestas de `SupportThreadFollowWorker` son
   `AppliedBy("SupportWorkGuard.CanRunAsync", "Modules.Support.Application.SupportThreadFollower")`. Verde: la clase completa, incluida
   `AnInboundOfATenantBeingDeletedIsNotLinked`.
4. **`SupportSurveyAnswers`.** Pruebas (`SupportSurveyApiTests`):
   - `ATapOfATenantBeingDeletedRatesNothingAndSendsNoPrompt` y `ATapOfATenantWithSupportOffRatesNothingAndSendsNoPrompt`: sin calificación,
     sin envío, sin auditoría y sin aviso.
   - `APendingPromptOfATenantBeingDeletedIsNotSent` y `APendingPromptOfATenantWithSupportOffIsNotSent`: la encuesta ya está calificada y el
     mensaje sin anotar; no sale ni se anota.
   - `ACommentOfATenantBeingDeletedIsNotSaved` y `ACommentOfATenantWithSupportOffIsNotSaved`.
   - `ATapDecidedAfterTheReadIsStillGuarded`: llama a `RecordTapAsync` directo con la eliminación pedida; prueba la segunda pregunta.

   Cambio: `SupportSurveyAnswers`. `SupportSurveyWorker` es de timbre y no está en el inventario.

   Como quedó: las variantes de eliminación y de módulo son `[Theory]` con `supportOff`, `...OfATenantThatCannotRun...`
   (`ATapOfATenantThatCannotRunRatesNothingAndSendsNoPrompt`, `APendingPromptOfATenantThatCannotRunIsNotSent` y
   `ACommentOfATenantThatCannotRunIsNotSaved`). A la segunda pregunta la cubren `ATapDecidedAfterTheReadIsStillGuarded`,
   `APromptDecidedAfterTheReadIsStillGuarded` y `ACommentDecidedAfterTheReadIsStillGuarded`.
5. **`SupportAutoCloser` y `SupportSurveySender`.** Pruebas:
   - `SupportAutoCloseApiTests.ATicketOfATenantWithSupportOffIsNotClosedUntilItIsTurnedOn`: sin traza, sin auditoría y sin `TicketClosed`; al
     prenderlo, cierra.
   - `SupportSurveySenderTests.ATenantWithSupportOffSkipsWithSurveyDisabled` (unitaria): `Skipped`, `survey_disabled` y ningún envío.

   Inventario: `SupportAutoCloseWorker`, igual que en el paso 3 con `SupportAutoCloser`. Verde: `ATicketOfATenantBeingDeletedIsNotClosed` y
   `ATenantBeingDeletedGetsNoSurvey`. Al cerrar el bloque corren una vez las clases que se tocaron.

### Bloque 2: Integrations, Wms y Storage

6. **Instagram y Shopify.** Pruebas:
   - `InstagramConnectApiTests.TheWorkerDoesNotRefreshATokenOfATenantBeingDeleted`: con un token por vencer y de más de 24 horas, el resultado
     es (0, 0, 1), Meta no recibe llamadas y el secreto no cambia.
   - `ShopifyTokenRefreshWorkerTests.ATokenOfATenantBeingDeletedIsStillRefreshed`: fija la exención (RED por mutación).
   - `ShopifyTokenRefreshWorkerTests.ARejectedRefreshOfATenantBeingDeletedIsNotReported` (`[Theory]`: 401 y sin refresh token): el resultado
     es (0, 0, 0, 1), el estado sigue `Active` y no hay auditoría ni evento `integrations.connection-needs-attention.v1`.

   Cambio: la guarda de Instagram y el método privado que reporta en Shopify. Inventario: los dos quedan `AppliedBy(Deletion, …)` a sí mismos.
7. **Saldos de Wms.** Prueba (`BalanceChangePublisherTests`): `ATenantBeingDeletedPublishesNoBalanceAndTheOthersDo`. Con una clave de cada
   empresa, `PublishOnceAsync` devuelve 2, la cola queda vacía y hay un solo evento, el de la otra. Cambio: la guarda, el XML y su entrada.
8. **Comprobantes: movimiento y retiro.** Pruebas:
   - `PaymentProofMoveTests.AnAttachedProofOfATenantBeingDeletedIsNotMoved`: el temporal sigue, la fila no tiene clave pública y el mensaje
     queda procesado.
   - `PaymentProofDetachTests.ADetachedCopyOfATenantBeingDeletedIsStillDeleted` (RED por mutación): con otra clave que la del archivo, la
     copia pública desaparece.

   Cambio: la guarda en `MoveAsync`, el comentario del retiro y la entrada de `PaymentProofMoveWorker` con su comentario.
9. **Barrido de `staging/`.** Pruebas (`PaymentProofStagingCleanupTests`):
   - `NothingOfATenantBeingDeletedIsPurgedAndTheOthersAre`: con una subida abandonada, un comprobante sin vincular y un adjunto de Soporte sin
     reclamar de cada empresa, los de la que se elimina conservan estado y objeto y no tienen auditoría `storage.file.purged`; los de la otra
     quedan `Purged`.
   - `ManyAbandonedUploadsOfATenantBeingDeletedDoNotHoldBackTheOthers`: con un lote entero, más viejo, de la empresa que se elimina, la subida
     de la otra se purga en la misma corrida.

   Cambio: `StagingCleanupProcessor`. Inventario: `StagingCleanupWorker` queda `AppliedBy(Deletion, …StagingCleanupProcessor)`.
10. **Barridos de archivos sin uso.** Pruebas:
    - `ChatbotMediaSweepTests.AFileOfATenantBeingDeletedIsKeptAndTheOthersAreReleased` (unitaria): sin cambio de estado, sin borrado en R2 y sin
      auditoría para la primera; `Deleted` para la otra.
    - `ChatbotMediaSweepTests.AFailingDeletionCheckKeepsTheFile` (unitaria): si la pregunta lanza, el archivo se queda y los de la otra
      empresa se sueltan.
    - `LeaveAttachmentSweepTests.AnAttachmentOfATenantBeingDeletedIsNotPurged` (unitaria): el camino que purga.
    - `HrDocumentOrphanSweepTests.AnOrphanOfATenantBeingDeletedIsKept` (integración, con el puerto real): sigue `Available`, con su objeto y sin
      auditoría.

    Cambio: `UnreferencedFileSweep`, sus tres hijas y `HrDocumentOrphanSweep`. Inventario: `UnreferencedFileSweepWorker` queda
    `AppliedBy(Deletion, …UnreferencedFileSweep, …HrDocumentOrphanSweep)`.
11. **Exención de la foto de producto** (RED por mutación). Prueba:
    `ProductImageReleaseTests.AReleasedImageOfATenantBeingDeletedIsStillPurged`: la foto queda `Purged` y sin copias públicas. Cambio: el
    comentario y la entrada, que pasa a `NotNeeded` con el motivo de §2.5.

    Al cerrar el bloque corren una vez las clases que se tocaron.

### Bloque 3: la regla de módulo y el cierre del inventario

12. **Módulo apagado en los que ya tienen la guarda de eliminación** (RED por mutación). Pruebas:
    - `ShopifyCityCorrectionFlowTests.APendingCorrectionIsAppliedWithShopifyOff`.
    - `TenantDeletionIntakeTests.AHistorySyncRequestWithMessagingOffAsksNothing`: Meta no recibe `/smb_app_data` y la fila sigue `Pending`. La
      mutación es prender el módulo en la prueba: la petición sí sale.
    - `QuotationExpirationApiTests.SweepExpiresTheQuotationsOfATenantWithQuotationsOff`.
    - `TaskNoticeEscalationTests.AnEscalationOfATenantWithSupportOffIsStillSent`.
    - `HrBirthdayDeliveryTests.ADeliveryOfATenantWithHrOffIsStillSent`.

    Inventario: `HistorySyncRequestWorker` queda `AppliedBy(Modules, "Modules.Integrations.Application.IntegrationConnections")` y los otros
    cuatro `NotNeeded` con su motivo de §2.6. Verde, sin tocarlas: `AJobOfATenantBeingDeletedWritesNothing`,
    `AHistorySyncRequestOfATenantBeingDeletedAsksNothing`, `SweepSkipsTheQuotationsOfATenantBeingDeleted`,
    `ATenantBeingDeletedGetsNoEscalationAndItsRowStaysPending` y `ATenantBeingDeletedGetsNoGreetingsAndItsRowsStayPending`, que cubren su
    eliminación. No hay cambio en `src/`.
13. **Cierre del inventario.** `FrozenGaps` queda vacío, se borran `GapCard` y `UndecidedCard`, y el XML dice que las brechas de la 594 las
    cerró la 623. `GuardKind.Gap` y `TheGapsOnlyShrink` se conservan. Verde: el proyecto `ArchitectureTests` entero.
14. **Reglas.** Los ocho archivos de §5, en un commit `docs:`. Cada punto nombra la clase, la decisión, el motivo y la prueba que lo amarra. No
    lleva prueba: es documentación.
15. **Cierre del implementador.** Build de `src/Api`, las pruebas unitarias de Soporte y de Storage, `tests/ArchitectureTests` y
    `.\scripts\test-feature.ps1 -DryRun`. El aviso «Requiere autorización del owner» por los dos inventarios se anota en el cierre, con su
    motivo, y no frena.

**Cobertura.** CA-1: pasos 3 a 14. CA-2: pasos 3 a 12. CA-3: no hay migraciones ni DTO en §5, y lo confirma el `DryRun` del paso 15. El alcance
que sumó el owner: pasos 9 y 10.

## 7. Atajos prohibidos

- Cambiar una brecha a `NotNeeded` sin una decisión de este spec, o con un motivo vacío («no aplica», «por ahora»).
- Quitar `TheGapsOnlyShrink`, o aflojar una prueba del inventario para que pase.
- Dejar sólo la guarda por fila en Soporte o en las subidas abandonadas y omitir la exclusión antes del `LIMIT`, o anotarlo como «riesgo
  aceptado».
- Subir el tamaño del lote para esconder ese bloqueo.
- Guardar sólo la lectura y no la operación, o poner la guarda en el endpoint: a un worker no lo protege.
- Poner la guarda en `UnreferencedFileReleaser` o en `HrDocumentPurge`, u olvidar `HrDocumentOrphanSweep` porque no hereda de la base.
- Ponerle caché a la guarda, o recordar empresas bloqueadas de una pasada a otra.
- Preguntar por el estado de la empresa (`GetStatusAsync`) en vez de por la solicitud.
- Tratar el conjunto de módulos `null` como apagado.
- Eximir a Shopify entero.
- Agregarle la guarda a `PaymentProofDetachProcessor` o a `ProductImageReleaseProcessor` «por consistencia».
- Un `catch` que silencie el fallo de la guarda y siga: si no se sabe, no se escribe. El `catch` por fila que ya existe alcanza.
- Devolver en `BalanceChangePublisher` los eventos publicados: cortaría el drenaje de una cola llena.
- Inventar un código como `support_disabled`, o dejar `Pending` las encuestas de un módulo apagado.
- Pruebas que sólo miren el camino feliz, sin una segunda empresa que sí se procese donde el lote es compartido; o que cuenten llamadas a la
  guarda en vez de mirar qué se escribió o se envió.
- Presentar una prueba que nació en verde como RED, sin la mutación.
- Cambiar el ciclo, el intervalo o el primer tick de un worker, o pasarlo a `TenantSweep`.

## 8. Lo que queda al criterio del implementador

- La forma interna de `ListRunnableAsync` y el lugar exacto de `SupportWorkGuard` dentro de `Modules.Support.Application`.
- Los nombres de los métodos privados y el nivel y texto, en inglés, de los `LoggerMessage` nuevos, con ids y nunca con contenido.
- Si las dos variantes de una prueba (eliminación y módulo) van como `[Theory]` o como dos `[Fact]`, con el nombre claro.
- Cómo se siembra cada caso, con los ayudantes que ya tiene el proyecto de pruebas, y si `BatchSize` de `StagingCleanupProcessor` pasa a
  `internal` para el lote lleno.
- Partir un paso en dos commits si el diff queda grande.
- La redacción de las reglas y de los motivos del inventario, mientras digan clase, decisión, motivo y prueba.
