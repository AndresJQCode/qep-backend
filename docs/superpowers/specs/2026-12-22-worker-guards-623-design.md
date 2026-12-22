# Guardas de eliminación y de módulo que faltan en los workers (tarjeta 623) — diseño

Tarjeta: 623 - [backend] Deuda: guardas de eliminación de tenant y de módulo que faltan en workers periódicos y de timbre
(<https://trello.com/c/CGTXq0f5>). Rama `feature/worker-guards-623`, desde `develop` `698477194`.

Risk: medio. Cambia qué hacen ocho workers con una empresa en eliminación o con Soporte apagado; con todo prendido no cambia nada.

## 1. Qué y por qué

Hay workers que siguen escribiendo filas, o mandando mensajes, de una empresa con la eliminación pedida o con el módulo apagado.

Criterios de aceptación (copiados de la tarjeta):

> cada worker de la lista aplica la guarda o queda eximido con motivo escrito en la regla del módulo; prueba por worker con tenant en
> eliminación / módulo apagado. Sin cambio de contrato ni migración.

Se numeran para los pasos:

- **CA-1.** Cada worker de la lista aplica la guarda o queda eximido con motivo escrito en la regla del módulo.
- **CA-2.** Prueba por worker con tenant en eliminación / módulo apagado.
- **CA-3.** Sin cambio de contrato ni migración.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna

Términos nuevos: ninguno. En `docs/glosario.md` la empresa es el **Espacio de trabajo** y su borrado la **Eliminación de empresa**.

## 2. Diseño

### 2.1 Decisión por worker

Leído en el código de esta rama. «Guarda» es `ITenantDeletionState.IsDeletionRequestedAsync`; «módulo», `ITenantModules.FindAsync`, donde
un conjunto `null` (sólo el stub) no bloquea.

| Worker | Eliminación | Módulo |
| --- | --- | --- |
| `InstagramTokenRefreshWorker` | **Se agrega** | No se pide |
| `ShopifyTokenRefreshWorker` | **Eximido el refresco; se guarda el reporte del rechazo** | No se pide |
| `PaymentProofMoveProcessor` | **Se agrega** | No se pide |
| `PaymentProofDetachProcessor` | **Eximido** | No se pide |
| `ProductImageReleaseProcessor` | **Eximido** | No se pide |
| `BalanceChangePublisher` | **Se agrega** | No se pide |
| `SupportSurveyAnswers` | **Se agrega** (tres operaciones) | **Se agrega** |
| `SupportThreadFollower` | Ya la tiene (`:66` y `:99`) | **Se agrega** |
| `SupportAutoCloser` | Ya la tiene (`CloseIfDueAsync`) | **Se agrega** |
| `SupportSurveySender` | Ya la tiene (`ProcessAsync`) | **Se agrega**, como «sin encuesta» |
| `ShopifyCityCorrectionProcessor` | Ya la tiene (`ProcessAsync`) | **Eximido** |
| `HistorySyncRequestProcessor` | Ya la tiene (`RequestAsync`) | Ya la resuelve el directorio de conexiones |
| `QuotationExpirationProcessor` | Ya la tiene (por empresa) | **Eximido** |
| `PushDeliveryProcessor` | **Fuera de alcance por traslape, tarjeta 621** | Ya la revisa `IPushRecipientGate` |
| `TaskNoticeEscalationProcessor` | **Fuera de alcance por traslape, tarjetas 600 y 621** | **Eximido** (sólo la regla) |
| `HrBirthdayDeliveryProcessor` | **Fuera de alcance por traslape, tarjetas 600 y 621** | **Eximido** (sólo la regla) |

La tarjeta dice que los tres con guarda del tercer grupo no la tienen. El código dice que sí, con prueba; gana el código y falta sólo la
regla escrita.

### 2.2 Traslape con otras tarjetas

Comprobado el 2026-12-22 con `git worktree list`, `git branch -a`, `git ls-remote` y los comentarios de Trello.

- **600** (<https://trello.com/c/R02BLmdN>) está mergeada en el `develop` del Mac (`c38c78c67`, sin push). Pone la guarda en
  `TaskNoticeEscalationProcessor`, `HrBirthdayDeliveryProcessor` y `AiSessionSweeper`. **Ese commit no existe en este PC**, así que aquí los
  dos primeros se ven sin guarda. No es una brecha: no se vuelve a escribir.
- **621** (<https://trello.com/c/bXP8IkUK>), rama `chore/push-delivery-deletion-guard-621` en el Mac, ya implementada y sin mergear. Cubre
  `PushDeliveryProcessor` y cambia el reclamo de los otros dos.
- **594** (<https://trello.com/c/KHQFD2qE>), rama `chore/periodic-workers-common-594` en el Mac, en curso. (La rama
  `refactor/periodic-workers-594` de este PC es una versión anterior.) Pasa los workers a un ciclo común y congela estas brechas en
  `PeriodicWorkerGuardInventory`.

**Regla para esta rama:** no se toca ningún archivo de `src/Modules/Notifications/` ni de `tests/Modules/Notifications/`.

**Para facilitar el merge con la 594**, no se toca ningún `ExecuteAsync`, `PeriodicTimer`, `DoorbellPolling` ni `WorkerLoop`. La guarda va en
el método que ya recorre filas o empresas. **Quien mergee de segundo** quita de `PeriodicWorkerGuardInventory` las brechas que esta tarjeta
cierra. Si la 594 entra primero, `SupportWorkGuard` (§2.4) pregunta por su `ITenantWorkGuard` en vez de los dos puertos.

**Nota para la tarjeta** (la publica quien coordina): «`PushDeliveryProcessor`, `TaskNoticeEscalationProcessor` y
`HrBirthdayDeliveryProcessor` salen de la 623 por traslape: los cubren la 600 y la 621. La 623 sólo escribe la regla de módulo de los dos
últimos. Antes de cerrar la rama hace falta el `develop` del Mac, con `c38c78c67`».

### 2.3 Integrations, Storage y Wms

**`InstagramTokenRefreshWorker`: guarda.** En `RefreshOneAsync`, justo después de comprobar que la conexión existe y está `Active`: con la
eliminación pedida devuelve `Outcome.Deferred` sin llamar a Meta ni guardar. No se exime como Shopify porque el token vive 60 días y se
refresca con 15 de margen: la baja, que corre al comienzo de la eliminación, lo encuentra vigente. Además, refrescarlo a la vez podría
dejarle a la baja un token ya cambiado.

**`ShopifyTokenRefreshWorker`: exención parcial.** El token dura cerca de una hora, y `IntegrationsTenantProviderOffboarding` no refresca:
con el token vencido anota `Failed`/`token_expired` y la app queda instalada (spec 2026-12-10, D6). Dejar de refrescar haría fallar la baja
de una eliminación que tarde en correr. La exención llega hasta ahí. Reportar un rechazo (`ReportTokenExpiredAsync`) escribe el estado, la
auditoría y un evento, no ayuda a la baja, y después de `appUninstall` el rechazo lo provocamos nosotros. Los dos puntos que reportan
(sin refresh token y 4xx definitivo) pasan por un método privado que, con la eliminación pedida, no reporta, registra `skipped`/`tenant_deleted`
con `LogOutcome` y devuelve `Outcome.Skipped`. Es el mismo criterio de `ShopifyWebhookDeliveryProcessor`, que no reporta la desinstalación.

**`PaymentProofMoveProcessor`: guarda.** En `MoveAsync`, después de leer el payload: con la eliminación pedida registra un aviso y marca el
mensaje procesado sin mover nada, como `WmsInventoryEventsProcessor`. No queda ningún archivo suelto: `FileObjectPurge` borra el temporal, y
el purgador de Quotations borra la copia pública por la clave del comprobante.

**`PaymentProofDetachProcessor`: eximido.** Sólo borra. Lo que borra incluye la copia pública de un adjunto que ya ningún pedido guarda y que
Storage puede no tener registrada: ningún purgador conoce esa clave. Si se salta, el comprobante queda público; el barrido de huérfanos es la
única otra red y arranca en `DryRun`. Después de la purga no escribe nada de la empresa: sin fila en `storage.file_resources`, sólo marca su
inbox.

**`ProductImageReleaseProcessor`: eximido.** Borra un archivo y sus variantes, lo mismo que hará el purgador. El orden da igual: borrar una
clave que no existe no falla, y sin fila no hace nada. La regla queda escrita por clase: en Storage, quien **registra** algo nuevo lleva la
guarda y quien sólo **borra o da de baja** un archivo queda eximido. Cubre también a sus hermanos (`TemplateHeaderImageReleaseProcessor`,
`ChatbotMediaReleaseProcessor` y `HrDocumentReleaseProcessor`), que sólo sueltan archivos y que la tarjeta no nombra: no se tocan.

**`BalanceChangePublisher`: guarda.** En `PublishOnceAsync`, después de `DequeueAllAsync`: pregunta una vez por empresa distinta del lote y no
publica las claves de las que se están eliminando. Salen de la cola igual, que es lo que haría el purgador. **Sigue devolviendo las claves
sacadas**, no los eventos publicados, porque el ciclo compara ese número con `BatchSize` para saber si queda más.

### 2.4 Soporte

**El problema que no se ve en la tarjeta.** `SupportThreadFeed` y `SupportSurveyFeed` leen los primeros N de **todas** las empresas. Una
empresa en eliminación ocupa esos puestos unos minutos; una con Soporte apagado los ocupa todo el tiempo que dure la ventana (24 horas en
el hilo, 14 días en la encuesta). Con sólo la guarda por fila, una empresa apagada con un lote lleno dejaría a las demás sin seguimiento.
Hay que sacarla **antes** del `LIMIT`.

**`SupportWorkGuard`** (nueva, `Modules.Support.Application`, scoped) reúne lo que hoy estaría en cuatro sitios:

```csharp
public sealed class SupportWorkGuard(ITenantDeletionState deletionState, ITenantModules tenantModules)
{
    // Primero la eliminación, después el módulo. Sin caché propia.
    public Task<bool> CanRunAsync(Guid tenantId, CancellationToken cancellationToken);

    // Lee hasta take filas de empresas que pueden correr. Si la página vino llena y trajo empresas bloqueadas, vuelve a leer sin ellas.
    public Task<IReadOnlyList<T>> ListRunnableAsync<T>(
        int take,
        Func<IReadOnlyCollection<Guid>, Task<IReadOnlyList<T>>> read,
        Func<T, Guid> tenantOf,
        CancellationToken cancellationToken);
}
```

- `ListRunnableAsync` pregunta una vez por empresa de la página. Cada relectura excluye al menos una empresa más, así que termina. Nada pasa
  de un tick al siguiente.
- Es el ciclo de `AiSessionSweeper.SweepIdleAsync` de la 600: puerto más lista de empresas excluidas.
- El módulo se compara con `SupportConversationRules.IsEnabledAsync`, que ya existe.

**Lecturas con exclusión.** `ListPendingAsync`, `ListReassignableUnclassifiedAsync`, `ListTapsAsync`, `ListCommentsAsync` y
`ListPromptPendingAsync` reciben `IReadOnlyCollection<Guid> excludedTenants`. En los feeds es `tenant_id <> ALL({ids})`; en
`ListPendingAsync` va dentro del CTE `followed`. `ListPromptPendingAsync` devuelve además la empresa, con un record
`SupportPendingPrompt(Guid TenantId, Guid SurveyId)`; `SupportSurveyAnswers.ListPendingPromptsAsync` sigue devolviendo ids, y
`SupportSurveyWorker` no cambia.

**Por worker:**

- **`SupportThreadFollower`:** las dos lecturas pasan por `ListRunnableAsync`, y `FollowAsync` y `ReassignAsync` cambian su pregunta por
  `CanRunAsync`. Al prender Soporte se vincula lo de las últimas `FeedLookbackHours`; lo anterior no, igual que con un worker caído.
- **`SupportSurveyAnswers`:** las tres lecturas pasan por `ListRunnableAsync`. `RecordTapAsync` y `RecordCommentAsync` preguntan antes de
  abrir la transacción; `SendPromptAsync`, después de cargar la encuesta y antes de mandar. La segunda pregunta no sobra: entre la lectura y
  el envío pasan los demás elementos del lote.
- **`SupportAutoCloser`:** `CloseIfDueAsync` cambia su pregunta por `CanRunAsync`. Aquí no hace falta excluir: recorre por cursor y una
  empresa bloqueada no tapa a las demás. Al prender Soporte cierra los vencidos en la pasada siguiente; cerrar no le escribe al cliente.
- **`SupportSurveySender`:** con Soporte apagado, `DecideAsync` deja la encuesta `Skipped` con `survey_disabled`, junto a la revisión de
  `SurveyEnabled`. No queda `Pending` como en la eliminación, por dos motivos: al prender el módulo meses después le llegaría al cliente la
  encuesta de una atención vieja, y mientras tanto cada fila se reclamaría de nuevo cada 2 minutos. Es lo que la misma clase ya hace con
  Mensajería apagada. El código `survey_disabled` ya existe y significa que la empresa tiene la encuesta apagada: no cambia el contrato.

### 2.5 Módulo apagado en los demás

- **`ShopifyCityCorrectionProcessor`: eximido.** Corrige pedidos y clientes que ya están en QEP, por una decisión del operador sobre el
  sinónimo. El envío a Shopify que encola sí mira el módulo, por `ShopifyConnectionDirectory`.
- **`HistorySyncRequestProcessor`: ya cubierto.** `ResolveSenderAsync` llega a `IIntegrationConnections.ResolveAsync`, que con Mensajería
  apagada no entrega la conexión. No le pide nada a Meta y la fila queda `Pending` con `connection_unavailable`.
- **`QuotationExpirationProcessor`: eximido.** Vencer es un hecho de la fecha, no un aviso. Congelarlo dejaría como vigentes cotizaciones
  vencidas, que otros módulos leen y que se verían así al prenderlo.
- **`TaskNoticeEscalationProcessor` y `HrBirthdayDeliveryProcessor`: eximidos.** Mandan a lo sumo un aviso por una fila que ya nació, y antes
  de mandarlo revisan que siga teniendo sentido (leída, cerrada o reasignada; vencida ese mismo día). Se escribe la regla y no se toca el
  código.

### 2.6 Alternativas descartadas

- **Camino corto: sólo un `if` por fila en Soporte.** No, porque una empresa apagada bloquearía el lote de las demás (§2.4).
- **Filtrar por SQL contra `tenancy.tenant_modules` en los feeds.** No, porque se salta `ITenantModules` (dependencias entre módulos y conjunto
  `null`) y no sirve para `ListPromptPendingAsync`, que vive en Support.Infrastructure.
- **Poner la guarda en `SupportSurveyWorker` o `SupportThreadFollowWorker`.** No, porque son los archivos que cambia la 594 y las pruebas
  entran por el servicio.
- **Eximir a Shopify del todo.** No, porque el motivo sólo cubre el refresco.
- **Guardar también Detach y Release, por uniformidad.** No, porque en Detach deja un comprobante público.
- **Una guarda común en BuildingBlocks.** No, porque la 594 ya la está creando.

## 3. Código a imitar

| Pieza | Archivo |
| --- | --- |
| `SupportWorkGuard` | `src/Modules/Support/Modules.Support.Infrastructure/SupportUnassignedAlertWorker.cs` (`RunTenantAsync`: orden y trato del `null`) y `src/Modules/Support/Modules.Support.Application/Conversations/SupportConversationRules.cs` |
| Relectura con empresas excluidas | `src/Modules/Ai/Modules.Ai.Application/AiSessionSweeper.cs` (`SweepIdleAsync`), en la versión de la 600; en esta rama todavía no está |
| Mensaje del outbox procesado sin efecto | `src/Modules/Wms/Modules.Wms.Infrastructure/Messaging/WmsInventoryEventsProcessor.cs` (`LogTenantDeleted`) |
| Una pregunta por empresa del lote | `src/Modules/Shopify/Modules.Shopify.Application/ShopifyCityCorrections.cs` (`TenantsBeingDeleted`) |
| «Sin encuesta» por módulo apagado | `src/Modules/Support/Modules.Support.Application/Surveys/SupportSurveySender.cs` (`WhatsAppAsync`, `MessagingDisabled`) |
| Prueba unitaria de la guarda | `tests/Modules/Support/Modules.Support.UnitTests/SupportSurveySenderTests.cs` (dobles `NullModules` y `NoDeletions`) |
| Prueba de eliminación | `tests/Modules/Support/Modules.Support.IntegrationTests/SupportThreadFollowerTests.cs` (`AnInboundOfATenantBeingDeletedIsNotLinked`) |
| Prueba de módulo apagado | `tests/Modules/Support/Modules.Support.IntegrationTests/UnassignedAlertWorkerTests.cs` (`ATenantWithSupportOffGetsNoAlertUntilItIsTurnedOn`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal; los `.cs` se editan con la herramienta de edición; ejecución por bloques; el implementador no corre
  el gate; el commit termina con `Session:`.
- `.claude/rules/tenancy-y-servicios.md`, «La guarda de eliminación»: pregunta por la solicitud, sin caché, y con `true` no escribe nada.
  «La baja ante los proveedores»: corre una vez y no refresca.
- `.claude/rules/shopify.md`: el token de Shopify sólo lo refresca su worker, bajo su candado.
- `.claude/rules/storage-r2.md`: es la regla de Storage; ahí va la exención.
- `.claude/rules/wms.md`: «Un worker nuevo de Wms que escriba filas de una empresa lleva la misma guarda».
- `.claude/rules/soporte-tickets.md`: el lookback del feed no se quita; un vínculo no sube la versión; las pruebas usan `OpenOwnHostAsync`.
- `.claude/rules/soporte-hub-notas-encuestas.md`: el reclamo cubre un envío; el mensaje que pide el comentario sale una vez.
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
| `src/Modules/Storage/Modules.Storage.Infrastructure/PaymentProofs/PaymentProofMoveProcessor.cs` | Guarda en `MoveAsync` |
| `src/Modules/Storage/Modules.Storage.Infrastructure/PaymentProofs/PaymentProofDetachProcessor.cs` | Sólo el comentario de la exención |
| `src/Modules/Storage/Modules.Storage.Infrastructure/ProductImages/ProductImageReleaseProcessor.cs` | Sólo el comentario de la exención, sin mover el método que cita `MultiReplicaInventory` |
| `src/Modules/Wms/Modules.Wms.Infrastructure/Workers/BalanceChangePublisher.cs` | Guarda por empresa del lote; corrige el XML de lo que devuelve |

**Modificar, `tests/`**

| Archivo | Cambio |
| --- | --- |
| `tests/Modules/Support/Modules.Support.IntegrationTests/SupportBootstrapperAdaptersTests.cs` | Firma nueva y prueba de la exclusión en los feeds |
| `tests/Modules/Support/Modules.Support.IntegrationTests/SupportThreadFollowerTests.cs` | Soporte apagado y lote lleno |
| `tests/Modules/Support/Modules.Support.IntegrationTests/SupportSurveyApiTests.cs` | Respuestas con eliminación y con Soporte apagado |
| `tests/Modules/Support/Modules.Support.IntegrationTests/SupportAutoCloseApiTests.cs` | Cierre con Soporte apagado |
| `tests/Modules/Support/Modules.Support.UnitTests/SupportSurveySenderTests.cs` | Envío con Soporte apagado |
| `tests/Modules/Integrations/Modules.Integrations.IntegrationTests/InstagramConnectApiTests.cs` | Refresco de Instagram en eliminación |
| `tests/Modules/Integrations/Modules.Integrations.IntegrationTests/ShopifyTokenRefreshWorkerTests.cs` | Refresco y rechazo de Shopify en eliminación |
| `tests/Modules/Storage/Modules.Storage.IntegrationTests/PaymentProofMoveTests.cs` | Movimiento en eliminación |
| `tests/Modules/Storage/Modules.Storage.IntegrationTests/PaymentProofDetachTests.cs` | Exención del retiro |
| `tests/Modules/Storage/Modules.Storage.IntegrationTests/ProductImageReleaseTests.cs` | Exención de la foto |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/BalanceChangePublisherTests.cs` | Publicación en eliminación |
| `tests/Modules/Shopify/Modules.Shopify.IntegrationTests/ShopifyCityCorrectionFlowTests.cs` | Corrección con Shopify apagado |
| `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/TenantDeletionIntakeTests.cs` | Historial con Mensajería apagada, junto a la de eliminación |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationExpirationApiTests.cs` | Vencimiento con Cotizaciones apagado |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` | Sólo el número de línea que cita `PaymentProofMoveProcessor.cs:75`, si se corre |

**Modificar, reglas**

| Archivo | Qué se escribe |
| --- | --- |
| `.claude/rules/tenancy-y-servicios.md` | Un punto nuevo, después de «Eliminar una empresa»: quién lleva la guarda de módulo, quién queda eximido y dónde está el motivo; excluir antes del `LIMIT`; el motivo de los dos de Notifications, que no tienen regla propia |
| `.claude/rules/soporte-tickets.md` | Seguimiento y cierre con Soporte apagado; por qué los feeds reciben `excludedTenants` |
| `.claude/rules/soporte-hub-notas-encuestas.md` | Encuesta con Soporte apagado: `survey_disabled` y respuestas sin efecto |
| `.claude/rules/shopify.md` | Exención parcial de Shopify, guarda de Instagram y exención de módulo de la corrección de ciudades |
| `.claude/rules/storage-r2.md` | Quien registra lleva guarda; quien sólo borra queda eximido, con el motivo del comprobante público |
| `.claude/rules/wms.md` | `BalanceChangePublisher` lleva la guarda y devuelve claves sacadas |
| `.claude/rules/messaging.md` | El historial: guarda propia de eliminación y módulo resuelto por el directorio |
| `.claude/rules/quotations-pos-catalog.md` | El vencimiento: guarda de eliminación y exención de módulo |

No se crean migraciones ni cambian referencias de proyecto: Support, Integrations, Storage y Wms ya llegan a `Modules.Tenancy.Application`.

## 6. Pasos

Un commit por paso. Las pruebas de integración usan Testcontainers y corren filtradas:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>" -e DOCKER_HOST=npipe://./pipe/kiri`. La eliminación se pide con
`TenantDeletionTestSupport.RequestTenantDeletionAsync`. En Integrations, Storage y Wms el host puede tener prendido el
`TenantDeletionWorker`: ahí se usa `completed: true`, que la guarda trata igual y el worker no toma. Un módulo se apaga con
`UPDATE tenancy.tenant_modules SET status = 'inactive'`.

Una prueba de exención o de algo que ya funciona nace en verde. Su RED es por mutación: se pone (o se quita) la guarda a mano, se guarda la
salida en rojo y se restaura.

### Bloque 1: Soporte

1. **`SupportWorkGuard`.** Pruebas (`SupportWorkGuardTests`, unitarias, con dobles de los dos puertos):
   - `ATenantBeingDeletedCannotRun`, `ATenantWithSupportOffCannotRun` y `ATenantWithoutAModuleSetCanRun`.
   - `AFullPageOfABlockedTenantDoesNotHideTheOthers`: con `take` 2 y las dos primeras filas de una empresa bloqueada, devuelve las de la otra.
   - `APageThatIsNotFullIsReadOnce`: la lectura no se repite y las filas bloqueadas no salen.

   Cambio: la clase y su registro. RED: compilación.
2. **Lecturas con exclusión.** Prueba (`SupportBootstrapperAdaptersTests`): `TheFeedsLeaveOutTheExcludedTenants`. Con filas de dos empresas,
   cada lectura con una excluida devuelve sólo las de la otra, y con la lista vacía las de las dos; incluye `ListPromptPendingAsync`. Cambio:
   los tres puertos, los dos feeds y el repositorio. Quienes llaman pasan `[]` por ahora.
3. **`SupportThreadFollower`.** Pruebas (`SupportThreadFollowerTests`):
   - `AnInboundOfATenantWithSupportOffIsNotLinkedUntilItIsTurnedOn`: ni vínculo, ni cambio de estado, ni fila sin clasificar; al prenderlo, la
     pasada siguiente lo vincula.
   - `AnUnclassifiedRowOfATenantWithSupportOffIsNotReassigned`.
   - `AFullBatchOfATenantWithSupportOffDoesNotHoldBackTheOthers`: con `ProcessBatchAsync(1)` y el entrante más viejo de la empresa apagada,
     se vincula el de la otra.

   Verde: la clase completa, incluida `AnInboundOfATenantBeingDeletedIsNotLinked`.
4. **`SupportSurveyAnswers`.** Pruebas (`SupportSurveyApiTests`):
   - `ATapOfATenantBeingDeletedRatesNothingAndSendsNoPrompt` y `ATapOfATenantWithSupportOffRatesNothingAndSendsNoPrompt`: sin calificación,
     sin envío, sin auditoría y sin aviso.
   - `APendingPromptOfATenantBeingDeletedIsNotSent` y `APendingPromptOfATenantWithSupportOffIsNotSent`: la encuesta ya está calificada y el
     mensaje sin anotar; no sale ni se anota.
   - `ACommentOfATenantBeingDeletedIsNotSaved` y `ACommentOfATenantWithSupportOffIsNotSaved`.
   - `ATapDecidedAfterTheReadIsStillGuarded`: llama a `RecordTapAsync` directo con la eliminación pedida; prueba la segunda pregunta.

   Cambio: `SupportSurveyAnswers`.
5. **`SupportAutoCloser` y `SupportSurveySender`.** Pruebas:
   - `SupportAutoCloseApiTests.ATicketOfATenantWithSupportOffIsNotClosedUntilItIsTurnedOn`: sin traza, sin auditoría y sin `TicketClosed`; al
     prenderlo, cierra.
   - `SupportSurveySenderTests.ATenantWithSupportOffSkipsWithSurveyDisabled` (unitaria): `Skipped`, `survey_disabled` y ningún envío.

   Verde: `ATicketOfATenantBeingDeletedIsNotClosed` y `ATenantBeingDeletedGetsNoSurvey`. Al cerrar el bloque corren una vez las clases que se
   tocaron.

### Bloque 2: Integrations, Storage y Wms

6. **Instagram.** Prueba (`InstagramConnectApiTests`): `TheWorkerDoesNotRefreshATokenOfATenantBeingDeleted`. Con un token por vencer y de más
   de 24 horas, el resultado es (0, 0, 1), Meta no recibe llamadas y el secreto no cambia. Cambio: la guarda.
7. **Shopify.** Pruebas (`ShopifyTokenRefreshWorkerTests`):
   - `ATokenOfATenantBeingDeletedIsStillRefreshed`: fija la exención (RED por mutación).
   - `ARejectedRefreshOfATenantBeingDeletedIsNotReported` (`[Theory]`: 401 y sin refresh token): el resultado es (0, 0, 0, 1), el estado sigue
     `Active` y no hay auditoría ni evento `integrations.connection-needs-attention.v1`.

   Cambio: el método privado que reporta.
8. **Movimiento de comprobantes.** Prueba (`PaymentProofMoveTests`): `AnAttachedProofOfATenantBeingDeletedIsNotMoved`. El temporal sigue, la
   fila no tiene clave pública y el mensaje queda procesado. Cambio: la guarda en `MoveAsync`.
9. **Exenciones de Storage** (RED por mutación). Pruebas:
   - `PaymentProofDetachTests.ADetachedCopyOfATenantBeingDeletedIsStillDeleted`: con otra clave que la del archivo, la copia pública
     desaparece.
   - `ProductImageReleaseTests.AReleasedImageOfATenantBeingDeletedIsStillPurged`.

   Cambio: sólo los comentarios.
10. **Saldos de Wms.** Prueba (`BalanceChangePublisherTests`): `ATenantBeingDeletedPublishesNoBalanceAndTheOthersDo`. Con una clave de cada
    empresa, `PublishOnceAsync` devuelve 2, la cola queda vacía y hay un solo evento, el de la otra. Cambio: la guarda y el XML.

### Bloque 3: lo que ya estaba decidido en el código, y las reglas

11. **Módulo apagado en los tres que ya tienen la guarda de eliminación** (RED por mutación). Pruebas:
    - `ShopifyCityCorrectionFlowTests.APendingCorrectionIsAppliedWithShopifyOff`.
    - `TenantDeletionIntakeTests.AHistorySyncRequestWithMessagingOffAsksNothing`: Meta no recibe `/smb_app_data` y la fila sigue `Pending`. La
      mutación es prender el módulo en la prueba: la petición sí sale.
    - `QuotationExpirationApiTests.SweepExpiresTheQuotationsOfATenantWithQuotationsOff`.

    Verde, sin tocarlas: `AJobOfATenantBeingDeletedWritesNothing`, `AHistorySyncRequestOfATenantBeingDeletedAsksNothing` y
    `SweepSkipsTheQuotationsOfATenantBeingDeleted`, que cubren su eliminación. No hay cambio en `src/`.
12. **Reglas.** Los ocho archivos de §5, en un commit `docs:`. Cada punto nombra la clase, la decisión, el motivo y la prueba que lo amarra.
    Para los dos de Notifications nombra las tarjetas 600 y 621. No lleva prueba: es documentación.
13. **Cierre del implementador.** Build de `src/Api`, las pruebas unitarias de Soporte y `tests/ArchitectureTests`, y
    `.\scripts\test-feature.ps1 -DryRun`. Si se corrió la cita de `MultiReplicaInventory`, el aviso «Requiere autorización del owner» se anota y
    no frena.

**Cobertura.** CA-1: pasos 3 a 10 y 12. CA-2: pasos 3 a 11. CA-3: no hay migraciones ni DTO en §5, y lo confirma el `DryRun` del paso 13.
Los tres de Notifications quedan fuera por §2.2; las pruebas de su eliminación son de la 600 y la 621.

**Antes de mergear**, quien cierra la rama trae un `develop` que ya tenga la 600 y, si entraron, la 621 y la 594.

## 7. Atajos prohibidos

- Tocar `PushDeliveryProcessor`, `TaskNoticeEscalationProcessor` o `HrBirthdayDeliveryProcessor`: **fuera de alcance por traslape, tarjeta
  621** (y 600). Duplicar la guarda aquí garantiza un conflicto.
- Dejar sólo la guarda por fila en Soporte y omitir la exclusión antes del `LIMIT`, o anotarlo como «riesgo aceptado».
- Subir el tamaño del lote para esconder ese bloqueo.
- Guardar sólo la lectura y no la operación, o poner la guarda en el endpoint: a un worker no lo protege.
- Ponerle caché a la guarda, o recordar empresas bloqueadas de un tick a otro.
- Preguntar por el estado de la empresa (`GetStatusAsync`) en vez de por la solicitud.
- Tratar el conjunto de módulos `null` como apagado.
- Eximir con un motivo vacío («no aplica», «por ahora»), o eximir a Shopify entero.
- Agregarle la guarda a `PaymentProofDetachProcessor` «por consistencia».
- Un `catch` que silencie el fallo de la guarda y siga: si no se sabe, no se escribe. El `catch` por fila que ya existe alcanza.
- Devolver en `BalanceChangePublisher` los eventos publicados: cortaría el drenaje de una cola llena.
- Inventar un código como `support_disabled`, o mandar `Pending` las encuestas de un módulo apagado.
- Pruebas que sólo miren el camino feliz, sin una segunda empresa que sí se procese donde el lote es compartido; o que cuenten llamadas a la
  guarda en vez de mirar qué se escribió o se envió.
- Presentar una prueba que nació en verde como RED, sin la mutación.
- Migrar el ciclo de un worker: eso es de la 594.

## 8. Lo que queda al criterio del implementador

- La forma interna de `ListRunnableAsync` y el lugar exacto de `SupportWorkGuard` dentro de `Modules.Support.Application`.
- Los nombres de los métodos privados y el nivel y texto, en inglés, de los `LoggerMessage` nuevos, con ids y nunca con contenido.
- Si las dos variantes de una prueba (eliminación y módulo) van como `[Theory]` o como dos `[Fact]`, con el nombre claro.
- Cómo se siembra cada caso, con los ayudantes que ya tiene el proyecto de pruebas.
- Partir un paso en dos commits si el diff queda grande.
- La redacción de las reglas, mientras digan clase, decisión, motivo y prueba.
