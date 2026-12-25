# 796 - Cotización de proyecto: saber si el cliente la abrió y avisar si no responde o va a vencer

Plan cerrado para implementar. Lo citado del código es de `develop` en `22dc7ed42`. Rama: `feat/project-quotation-followup-796`.

Rutas cortas: `Q.` = `src/Modules/Quotations/Modules.Quotations.`, `N.` = `src/Modules/Notifications/Modules.Notifications.`,
`TU` = `tests/Modules/Quotations/Modules.Quotations.UnitTests`, `TI` = `tests/Modules/Quotations/Modules.Quotations.IntegrationTests`,
`NU` y `NI` = `tests/Modules/Notifications/Modules.Notifications.UnitTests` e `.IntegrationTests`,
`BU` = `tests/Bootstrapper/Bootstrapper.UnitTests`, `AT` = `tests/ArchitectureTests/ArchitectureTests`.

## Qué y por qué

Pedido literal de la tarjeta (https://trello.com/c/QSl7KTWN):

> **Qué y por qué.** Después de enviar una cotización no se sabe si el cliente la vio, y nadie recuerda hacer seguimiento.
> `ProjectApprovalLink` guarda cuándo se creó, se revocó y se aprobó, pero no cuándo se abrió. Necesidad: https://trello.com/c/8WD1W2Sy.
> Rebanada 8 de 8.
>
> **Contrato** (propuesto; lo decidió el agente el 2026-12-25 con la autonomía que dio el owner):
> - El detalle y la lista ganan `firstViewedAt` y `lastViewedAt`: instantes o nulos. Son del enlace vigente: al reenviar vuelven a nulo.
> - `POST …/quotation/lookup` (público, ya existe) los registra cuando el enlace está vigente. Su respuesta no cambia.
> - Campana al líder, con dos `InAppNotificationKind` nuevos al final:
>   - `ProjectQuotationAwaitingReply`: 5 días hábiles después del envío, sin aprobación ni respuesta.
>   - `ProjectQuotationExpiring`: 3 días antes de `ValidUntil`, si sigue sin aprobar.
>
> **Reglas:**
> - Cada aviso sale una vez por envío. Si el cliente pidió cambios o rechazó, no sale.
> - Nunca se escribe al cliente de forma automática.
> - La vista previa de la consola no cuenta como abierta.
> - Un correo que precarga enlaces puede marcarla como abierta: es una señal, no una prueba. Registrar desde `lookup`, que corre con la
>   página cargada, lo reduce.
> - No se guarda IP ni navegador del cliente.
> - El barrido sigue el patrón de `ProjectsMilestoneDueWorker` (`PeriodicLoop`, zona del tenant). Los días hábiles salen del calendario
>   que ya existe, por un puerto con adaptador en `src/Bootstrapper`.
>
> **Términos:** ninguno.
>
> **Escenarios:** ninguno.
>
> **Fuera de esta rebanada:** elegir los plazos y recordatorios al cliente.
>
> **Habilita:** https://trello.com/c/QGBvcuqh (frontend).
>
> **Decisiones pendientes del owner:** ninguna.

Criterios de aceptación:

- **CA-1** Si registrar la apertura falla, el cliente ve igual su cotización.
- **CA-2** Varias réplicas no duplican un aviso.
- **CA-3** Al desplegar no se avisan de golpe las cotizaciones viejas: sólo cuentan los envíos posteriores.

Del contrato y las reglas, para seguirlos en los pasos: **R1** `firstViewedAt` y `lastViewedAt` del enlace vigente; **R2** los dos avisos con
sus plazos; **R3** una vez por envío y nunca si el cliente respondió; **R4** la vista previa no cuenta y no se guarda nada del visitante.

Prototipo: https://claude.ai/artifact/F6wH4V3FKp1Z6hUMaohwwQ, mesa `3-cotizacion`
Necesidad: https://trello.com/c/8WD1W2Sy
Evidencia: ninguna

Respuesta del owner (2026-12-25): no se corren pruebas de integración ni la suite completa. Se escriben, deben compilar y se ejecutan en
https://trello.com/c/lAJvDrRN. El cierre usa build, unitarias de los módulos tocados, `ArchitectureTests` y
`.\scripts\test-feature.ps1 -DryRun`.

## Diseño

Términos: ninguno nuevo. Se usan **Enlace de aprobación**, **Líder** y **Respuesta del cliente** del glosario.

### Lo verificado en el código

- **Un envío es un enlace.** `SendProjectQuotationHandler` revoca los anteriores y emite uno con `ProjectApprovalLink.Issue`; su `CreatedAt`
  es el mismo instante que `Quotation.SentAt`. Un correo rechazado revoca el nuevo y no reabre los viejos.
- **El enlace no tiene token de concurrencia.** El único es `quotations.version`. `RevokeAsync` ya escribe el enlace en su propia sentencia,
  fuera de la unidad de trabajo, sin tocar la cotización. Al guardar, EF sólo escribe las columnas que cambiaron.
- **`lookup` lee sin rastreo** (`FindSettledAsync(tracked: false)`) y no guarda nada. `ComposeAsync` responde 409 si el enlace está cerrado o
  venció, y también sirve en sólo lectura una aprobada o rechazada por ese enlace.
- **Editar la cabecera borra `ProjectClientResponse`** y no lo que pasó: `quotation_history` conserva `ClientChangesRequested` y
  `ClientRejected`, con el índice `IX_quotation_history_quotation_event_at`.
- **`ValidUntil` no cambia en una enviada**: sólo lo escribe el precio, que exige borrador. Sin vigencia no se puede enviar
  (`ProjectPricingGapCode.ValidUntilMissing`), pero la columna admite nulo.
- **La vista previa de la consola es `GET …/client-view`**, con sesión; no pasa por `lookup`.
- **`InAppNotificationKind` viaja y se guarda por nombre** (`HasConversion<string>()`, `varchar(64)`): un valor nuevo no pide migración. Un pod
  que no lo conoce falla al leer esa fila. No hay categorías, preferencias ni push por tipo que actualizar: `InAppNotificationMapper.KeysOf` es
  el único mapa. `MarkResourceNotificationsRead` acepta los nombres del enum solo.
- **La campana descarta eventos de más de 24 horas** (`InAppOutboxConsumer.MaxEventAge`).
- **No hay `If-None-Match` ni 304**: el `ETag` de la consola sólo sirve para `If-Match`.

### Piezas

| Pieza | Capa y patrón | Qué hace |
| --- | --- | --- |
| Cinco propiedades de `ProjectApprovalLink` | Domain | Aperturas, marca de seguimiento y marcas de aviso |
| `ProjectQuotationFollowUp` y `Quotation.IsWaitingForClient` | Domain | Los plazos y quién sigue esperando al cliente |
| `RecordViewAsync` y `ListViewsAsync` en `IProjectApprovalLinkRepository` | Application e Infrastructure | Escribir y leer las aperturas |
| `LookupPublicProjectQuotationHandler` (cambia) | Application | Registrar sin poder dañar la respuesta |
| `ProjectQuotationComposer` (cambia) | Application | Los dos campos en el detalle y la lista |
| `IQuotationsBusinessCalendar` y `QuotationsBusinessCalendar` | Puerto en Application, adaptador en Bootstrapper | Días hábiles del tenant |
| `IProjectQuotationFollowUpStore` y su implementación | Puerto en Application, EF en Infrastructure | Candidatas y marca condicional |
| `ProjectQuotationFollowUpReader` y `ProjectQuotationFollowUpNotifier` | Application | Qué vence hoy; marcar y publicar un aviso |
| `ProjectQuotationFollowUpWorker` | Infrastructure, `PeriodicLoop` y `TenantSweep` | El barrido |
| Dos eventos y dos ramas en `ProjectsInAppConsumer` | Outbox de Quotations a Notifications | La campana del líder |

```csharp
// Q.Domain — ProjectApprovalLink (Issue pone FollowUp = true)
public static readonly TimeSpan ViewPrecision = TimeSpan.FromMinutes(1);
public DateTimeOffset? FirstViewedAt { get; private set; }
public DateTimeOffset? LastViewedAt { get; private set; }
public bool FollowUp { get; private set; }
public DateTimeOffset? AwaitingReplyNotifiedAt { get; private set; }
public DateTimeOffset? ExpiringNotifiedAt { get; private set; }

// Q.Domain — ProjectQuotationFollowUp.cs
public enum ProjectFollowUpNotice { AwaitingReply, Expiring }
public static class ProjectQuotationFollowUp
{
    public const int AwaitingReplyBusinessDays = 5;
    public const int ExpiringDays = 3;
    public static DateOnly ExpiringDueOn(DateOnly sentOn, DateOnly validUntil);   // max(validUntil - 3, sentOn + 1)
}

// Q.Domain — Quotation: con plan, Sent, sin ProjectApproval, sin ActiveProjectClientResponse() y sin IsPastValidity(today)
public bool IsWaitingForClient(DateOnly today);

// Q.Application
Task RecordViewAsync(Guid tenantId, Guid linkId, DateTimeOffset viewedAt, CancellationToken cancellationToken);
Task<IReadOnlyDictionary<Guid, ProjectQuotationViews>> ListViewsAsync(
    Guid tenantId, IReadOnlyCollection<QuotationId> quotationIds, CancellationToken cancellationToken);
public sealed record ProjectQuotationViews(DateTimeOffset? FirstViewedAt, DateTimeOffset? LastViewedAt);

public interface IQuotationsBusinessCalendar
{
    /// Por cada fecha, el días-ésimo día hábil estrictamente después. El país se lee una vez por llamada.
    Task<IReadOnlyDictionary<DateOnly, DateOnly>> AddBusinessDaysAsync(
        Guid tenantId, IReadOnlyCollection<DateOnly> from, int days, CancellationToken cancellationToken);
}

public sealed record ProjectFollowUpCandidate(
    Guid LinkId, Guid QuotationId, DateTimeOffset SentAt, DateOnly? ValidUntil, bool AwaitingReplyPending, bool ExpiringPending);
public sealed record ProjectFollowUpDue(
    Guid TenantId, Guid LinkId, Guid QuotationId, DateTimeOffset SentAt, DateOnly Today, ProjectFollowUpNotice Notice);

public interface IProjectQuotationFollowUpStore
{
    Task<IReadOnlyList<Guid>> ListTenantIdsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<ProjectFollowUpCandidate>> ListCandidatesAsync(
        Guid tenantId, Guid? afterLinkId, int take, CancellationToken cancellationToken);
    Task<bool> TryMarkAsync(ProjectFollowUpDue due, DateTimeOffset now, CancellationToken cancellationToken);
}

// ProjectQuotationFollowUpReader
public Task<IReadOnlyList<ProjectFollowUpDue>> ListDueAsync(
    Guid tenantId, DateTimeOffset now, IReadOnlyList<ProjectFollowUpCandidate> page, CancellationToken cancellationToken);
// ProjectQuotationFollowUpNotifier: true si esta llamada publicó
public Task<bool> NotifyAsync(ProjectFollowUpDue due, DateTimeOffset now, CancellationToken cancellationToken);

// IQuotationLifecycleEventPublisher
void PublishProjectAwaitingReply(Quotation quotation, Guid linkId, DateTimeOffset sentAt, DateTimeOffset occurredAt);
void PublishProjectExpiring(Quotation quotation, Guid linkId, DateTimeOffset occurredAt);
```

### Registrar la apertura (R1, R4, CA-1)

Las aperturas van en columnas del enlace. Como cada envío emite una fila nueva, «al reenviar vuelven a nulo» sale solo.

`LookupPublicProjectQuotationHandler` recibe además `IProjectApprovalLinkRepository`, `IClock` e `ILogger`. Orden:

1. `FindSettledAsync` y `ComposeAsync`, como hoy: los 404 y 409 no cambian y no registran nada.
2. Con la respuesta **ya armada**, si `link.IsOpenFor(quotation)`, llama a `RecordViewAsync`. Una página en sólo lectura (`Approved` o
   `Rejected`) no registra: ese enlace ya no está vigente.
3. Cualquier excepción se captura ahí, se registra con el id del enlace y el **tipo** de la excepción (nunca el token, el mensaje ni la
   IP) y se devuelve la respuesta.

`RecordViewAsync` es una sola sentencia `ExecuteUpdateAsync`, como `RevokeAsync`:

```sql
UPDATE quotations.project_approval_links
SET first_viewed_at = COALESCE(first_viewed_at, @at), last_viewed_at = @at
WHERE tenant_id = @tenant AND id = @link AND revoked_at IS NULL AND approved_at IS NULL
  AND (last_viewed_at IS NULL OR last_viewed_at <= @at - interval '1 minute')
```

- **Versión e `If-Match`:** no toca `quotations`, ni `version` ni `updated_at`. Abrir la página no le da un 412 al líder ni cierra el enlace.
- **Contra la aprobación:** aprobar, pedir cambios y revocar escriben otras columnas de la misma fila. A lo sumo una espera el commit de la
  otra. No hay interbloqueo, porque esta sentencia toma un solo candado.
- **`DbContext`:** nada queda rastreado, y es lo último que hace la petición.
- **Demora:** corre con un plazo propio de 2 segundos (`CancellationTokenSource`), no con el token de la petición: una base lenta no retiene
  la página, y cerrar la pestaña no pierde la apertura.
- **Costo:** la ruta admite 30 consultas por minuto por IP. El minuto de precisión deja, a lo sumo, una escritura por minuto y por enlace, desde
  cualquier IP. `lastViewedAt` sigue avanzando con cada visita posterior; su error es menor de un minuto. La misma condición impide que una
  petición atrasada lo devuelva. Ninguna columna de apertura va en un índice, así que la escritura es barata.

**Lectura.** `ListViewsAsync` trae el enlace **sin revocar** más reciente de cada cotización, en una sola consulta por página, por el índice
`IX_project_approval_links_tenant_quotation`. `ProjectQuotationComposer` la llama una vez en `ComposeAsync` y una en `ComposeRowsAsync`. «Vigente» es
aquí el del último envío: si la cotización se edita, se aprueba, se anula o vence, los campos se siguen viendo, como `clientResponse`. Un
borrador, o una con el correo rechazado (enlace revocado), los trae en nulo. Los ve todo lector, como `sentAt`.

### Cuándo sale cada aviso (R2, R3)

Todo se cuenta en días de la empresa: `sentOn` es la fecha local de `link.CreatedAt` y «hoy» sale del instante del tick y de su zona.

| Aviso | Sale cuando |
| --- | --- |
| `AwaitingReply` | hoy ≥ quinto día hábil estrictamente después de `sentOn` |
| `Expiring` | `ValidUntil` no es nulo y hoy ≥ el mayor entre `ValidUntil − 3` (calendario) y `sentOn + 1` |

Los dos exigen, además: enlace con `follow_up`, sin revocar ni aprobar y con esa marca de aviso en nulo; cotización `Sent`; ningún
`ClientChangesRequested` ni `ClientRejected` en el historial desde `link.CreatedAt`; y vigencia sin pasar. Es `≥` y no `=`: un día con el
proceso apagado se recupera, mientras la cotización no haya vencido.

| Caso | Resultado |
| --- | --- |
| `ValidUntil` nulo | Sólo puede salir `AwaitingReply` |
| Vence a menos de 3 días del envío | `Expiring` sale al día siguiente del envío, no a los 15 minutos |
| Vence el mismo día del envío | Ningún aviso |
| Vence antes del quinto día hábil | Sólo `Expiring` |
| Los dos el mismo día | Salen los dos: son hechos distintos y cada uno sale una vez |
| Se edita la cabecera sin reenviar | Salen igual, al líder que tenga en ese momento |
| El cliente respondió y luego se editó la cabecera | No salen: lo dice el historial aunque la columna se haya borrado |
| Se reenvía | El enlace viejo ya no cuenta; el nuevo empieza de cero |
| Se aprueba, se anula o vence | No salen |
| Borrador con el enlace revocado (correo rechazado) | No salen |

### Una vez por envío, con varias réplicas (CA-2)

`ProjectQuotationFollowUpNotifier.NotifyAsync` corre en su propio scope y transacción, como `ProjectsTimerRunningLongWorker.NotifyAsync`:

1. `TryMarkAsync`: un `UPDATE` que pone `awaiting_reply_notified_at` o `expiring_notified_at` **sólo si está en nulo** y se siguen cumpliendo
   las condiciones del enlace, del estado `Sent` y del historial. Cero filas: devuelve `false` y no publica.
2. Relee la cotización sin rastreo y pregunta `IsWaitingForClient(today)`. Si cambió entre el barrido y ahora, suelta la transacción: la marca
   no queda.
3. Publica con esa cotización, así que el líder es el de ese momento. `SaveChangesAsync` y commit: marca y evento juntos, o ninguno.

La segunda réplica espera la fila, la encuentra marcada y actualiza cero. En la campana, `dedupeKey` lleva el enlace, así que un mensaje repetido
tampoco duplica. Queda una ventana de milisegundos entre el paso 2 y el commit: un rechazo, una edición o una anulación que entre justo ahí deja un
aviso ya viejo. No se cierra con un candado sobre la cotización: el aviso siempre llega después, y bloquearla frenaría al cliente que responde.

### Sólo los envíos posteriores (CA-3)

`follow_up` nace en `false` para toda fila que exista o que inserte un pod viejo, y `Issue` la pone en `true`. El barrido sólo mira las que
la tienen. Una cotización vieja entra al seguimiento cuando se reenvía. Las aperturas sí se registran en enlaces viejos: es un dato, no un aviso.

### El barrido

`ProjectQuotationFollowUpWorker` corre con `PeriodicSchedule.Immediately` cada `Quotations:ProjectFollowUpSweepMinutes` (15).

- Los tenants salen de `ListTenantIdsAsync`, y `TenantSweep` con `ForModule(TenantModuleKeys.Projects.Value)` salta la eliminación pedida y el
  módulo apagado sin marcar nada. Una empresa que no está `Active` tampoco se toca, por lo que explica `ProjectsMilestoneDueWorker`.
- Dentro de la empresa recorre **todas** las páginas, de 200 enlaces, por `Id` ascendente después del último. No hay tope por pasada: taparía a los
  que siguen. `PageSize` es interno y ajustable en pruebas.
- El fallo de un aviso o de una empresa se registra con ids y tipo de excepción, sin nombres, y los demás siguen. Se reintenta en el tick siguiente.
- El calendario se pide una vez por página y sólo con las fechas que falten por avisar. Una empresa sin país configurado falla, no se adivina.
- No escribe historial ni auditoría: es una acción del sistema que no cambia la cotización, como el aviso del cronómetro.
- Nunca usa `IProjectQuotationEmail` ni otro canal hacia el cliente.

### Eventos y campana

- `quotations.project-quotation.awaiting-reply.v1`: `{ tenantId, quotationId, quotationNumber, name, leadMemberId, linkId, sentAt, occurredAt }`.
- `quotations.project-quotation.expiring.v1`: igual, con `validUntil` (`yyyy-MM-dd`) en vez de `sentAt`.

`linkId` es el id de la fila; no abre nada. El token y su hash no salen.

| Tipo | `data` | `dedupeKey` |
| --- | --- | --- |
| `ProjectQuotationAwaitingReply` | `name`, `quotationId`, `quotationNumber`, `sentAt` | `project-quotation:{quotationId}:awaiting-reply:{linkId}` |
| `ProjectQuotationExpiring` | `name`, `quotationId`, `quotationNumber`, `validUntil` | `project-quotation:{quotationId}:expiring:{linkId}` |

`resourceId` es la cotización. Los avisos no se resuelven solos. No llevan montos.

**Líder que ya no puede.** Antes de crear la entrada, `ProjectsInAppConsumer` pregunta a `IProjectHoursNoticeRecipients.CanReceiveAsync`
(membresía activa y `projects.read`), en un scope propio y sin `catch`: es el patrón vigente (`BuildHoursThresholdAsync`) y el que nombra la tarjeta
815 como código a imitar. Si no puede, el mensaje queda procesado sin entrada y sin reemplazo; no sale otro cuando cambie el líder. Lo que esa
tarjeta debe sigue igual: los dos avisos viejos sin comprobar, y el módulo que se apaga entre el evento y la campana.

### Migración y rollout

`AddApprovalLinkFollowUp`, una sola, en Quotations. **Aditiva: el `Up` no borra ni pisa datos.** En `quotations.project_approval_links`:

- `first_viewed_at`, `last_viewed_at`, `awaiting_reply_notified_at` y `expiring_notified_at`: `timestamptz NULL`.
- `follow_up boolean NOT NULL DEFAULT false`: default constante, Postgres no reescribe la tabla.
- `IX_project_approval_links_follow_up` sobre `(tenant_id, id)` con filtro `follow_up AND revoked_at IS NULL AND approved_at IS NULL`. Nace vacío.

El `Down` quita el índice y las cinco columnas.

Con un pod viejo vivo:

- Inserta enlaces sin nombrar las columnas: quedan sin seguimiento. Un envío que atienda él no avisa hasta que se reenvíe. Se acepta por lo corto.
- Atiende `lookup` sin registrar la apertura. Aprobar y revocar escriben sus columnas de siempre.
- No pide los eventos nuevos por nombre: esperan en el outbox a un pod nuevo.
- Leer un `kind` que no conoce le falla. El primer aviso posible es del día siguiente al primer envío nuevo, así que en un rollout normal no
  hay ninguno. Al **volver a la versión anterior** días después sí: la campana de quien tenga uno falla hasta avanzar otra vez, como con todo tipo nuevo.

### Desviaciones del contrato

1. **`Expiring` sale al día siguiente del envío si faltaban menos de 3 días.** El contrato no dice qué pasa cuando «3 días antes» ya pasó.
2. **`data` de la campana:** el contrato no nombra las claves. Se agregan las de la tabla de arriba; el frontend (QGBvcuqh) las necesita.
3. **`lastViewedAt` tiene precisión de un minuto.** El contrato no la fija.

### Decisiones tomadas

Decisión tomada: las aperturas van en columnas del enlace; alternativa: una tabla con cada visita, que guarda más de lo que se pide; se deshace con: el `Down` y quitar `RecordViewAsync`.

Decisión tomada: se escribe a lo sumo una vez por minuto por enlace; alternativa: escribir en cada consulta, que deja a cualquiera con un enlace escribir sin límite cambiando de IP; se deshace con: poner `ViewPrecision` en cero.

Decisión tomada: registrar tiene un plazo propio de 2 segundos y no depende de la petición; alternativa: el token de la petición, que retiene la página si la base está lenta; se deshace con: pasar `cancellationToken`.

Decisión tomada: una página en sólo lectura (aprobada o rechazada) no registra; alternativa: registrar toda consulta con 200; se deshace con: quitar la condición `IsOpenFor`.

Decisión tomada: editar, aprobar, anular o vencer conservan `firstViewedAt` y `lastViewedAt`; alternativa: nulos en cuanto el enlace deja de abrir, que borraría de la pantalla que el cliente sí la vio; se deshace con: un filtro en `ProjectQuotationComposer`.

Decisión tomada: si el cliente respondió se sabe por el historial; alternativa: `ProjectClientResponse`, que editar la cabecera borra; se deshace con: cambiar esa condición en el store.

Decisión tomada: editar la cabecera sin reenviar no frena los avisos; alternativa: exigir `IsOpenFor`, que apagaría el seguimiento en silencio al cambiar de líder; se deshace con: comparar `quotation_version` en el store.

Decisión tomada: los 3 días son de calendario; alternativa: hábiles, que el contrato sólo pide para el otro aviso; se deshace con: usar el puerto en `ExpiringDueOn`.

Decisión tomada: si los dos avisos caen el mismo día salen los dos; alternativa: sólo `Expiring`; se deshace con: una condición en `ProjectQuotationFollowUpReader`.

Decisión tomada: una columna `follow_up` marca los envíos posteriores; alternativa: rellenar las marcas de aviso en la migración, que diría que se avisó algo que nunca salió; se deshace con: el `Down`.

Decisión tomada: el barrido vive en Quotations, con su propio worker; alternativa: un paso dentro de `QuotationExpirationWorker`, que corre sin mirar el módulo y guarda todas las empresas en un solo guardado; se deshace con: quitar el registro del worker.

Decisión tomada: la campana reutiliza `IProjectHoursNoticeRecipients` sin renombrarlo; alternativa: un puerto nuevo con la misma pregunta; se deshace con: cambiar el puerto en esas dos ramas.

### Descartadas

- **Camino corto:** calcular los avisos al abrir la lista, sin worker ni marca. Sólo avisaría a quien ya entró a mirar.
- Registrar la apertura en la unidad de trabajo: un choque o un fallo ensuciaría la respuesta, y competiría con la aprobación.
- Una cola en memoria para las aperturas: se pierden al reiniciar el pod y no hay ese patrón en el módulo.
- Congelar las dos fechas al enviar: un fallo del calendario tumbaría el envío.
- Mover `ProjectDueSweep` a `BuildingBlocks`: depende de Tenancy, que `BuildingBlocks` no conoce. El recorrido por páginas va en el worker.

Risk: medio. Agrega una escritura a una ruta pública y un proceso que avisa solo. Lo delicado es que registrar no afecte la respuesta y que la
marca y el evento se confirmen juntos. La migración es aditiva.

## Código a imitar

| Pieza | Archivo |
| --- | --- |
| Escribir el enlace en su propia sentencia | `Q.Infrastructure/Persistence/ProjectApprovalLinkRepository.cs` (`RevokeAsync`) |
| Capturar ancho y registrar sin relanzar | `Q.Application/SendProjectQuotation.cs` (`LogReleaseFailed`) |
| Columna con default para el pod viejo | `Q.Infrastructure/Persistence/QuotationsDbContext.cs` (`ChangeRequestCount`) |
| Campos nuevos en el detalle y la fila | `Q.Application/ProjectQuotationComposer.cs` y `ProjectQuotationDtos.cs` (`ClientResponse`) |
| Worker, guardas, página inyectable y logs | `src/Modules/Projects/Modules.Projects.Infrastructure/ProjectsMilestoneDueWorker.cs` |
| Recorrido por páginas y empresa activa | `src/Modules/Projects/Modules.Projects.Infrastructure/ProjectDueSweep.cs` |
| Qué vence hoy en la zona de la empresa | `src/Modules/Projects/Modules.Projects.Application/ProjectDueMilestones.cs` (`ProjectDueMilestoneReader`) |
| Marca condicional | `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/TimerRunningLongStore.cs` |
| Marca y evento en una transacción | `src/Modules/Projects/Modules.Projects.Infrastructure/ProjectsTimerRunningLongWorker.cs` (`NotifyAsync`) |
| Puerto y adaptador de días hábiles | `src/Modules/Hr/Modules.Hr.Application/MedicalExams/IHrBusinessCalendar.cs`, `src/Bootstrapper/HrBusinessCalendarSource.cs` |
| Publicar un evento de la cotización | `Q.Infrastructure/Persistence/QuotationLifecycleEventPublisher.cs` (`PublishProjectClientResponded`) |
| Aviso a una persona que puede leerlo | `N.Infrastructure/InApp/ProjectsInAppConsumer.cs` (`BuildHoursThresholdAsync`) |
| Prueba del handler público | `TU/PublicProjectClientResponseHandlerTests.cs` (`World`) |
| Prueba del worker | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsMilestoneDueWorkerTests.cs` |
| Prueba de la migración | `TI/ProjectQuotationsMigrationTests.cs` (`TheChangeRequestCountMigrationOnlyAddsACounterToTheLinks`) |
| Prueba de la campana | `NI/InAppProjectHoursTests.cs`, `NI/InAppProjectsTests.cs` (`AClientResponseCreatesOneEntryForTheLead`) |

## Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal; el `Up` nunca borra datos; evento en la misma transacción; todo método de repositorio recibe
  `tenantId`; los `.cs` se editan con la herramienta de edición; sin integración en esta tarjeta; `docs/estado.md` sólo en `develop`.
- `.claude/rules/quotations-pos-catalog.md`: el enlace se cierra por la versión; el token no va a logs, eventos ni errores;
  `ActiveProjectClientResponse()` es la única lectura de la respuesta.
- `.claude/rules/projects.md`: la campana pregunta quién recibe por un puerto, en un scope propio, y sin `catch`; «hoy» es el de la empresa.
- `.claude/rules/build-y-despliegue.md`: expand/contract; todo worker periódico entra a `PeriodicWorkerGuardInventory` y a
  `MultiReplicaInventory`; la migración se genera con el factory de diseño, sin `--startup-project`.
- `.claude/rules/sql-entre-modulos.md`: no se agrega SQL entre módulos; el store sólo toca tablas de Quotations.
- `.claude/rules/pruebas-y-entorno-local.md`: se lee antes de escribir las de integración.
- `.claude/rules/infra-valkey-sesiones.md`: los payloads en vivo de la campana son ids; esta tarjeta no los cambia.

## Archivos

**Crear en `src`**

- `Q.Domain/ProjectQuotationFollowUp.cs`: los plazos, el enum del aviso y `ExpiringDueOn`.
- `Q.Application/IQuotationsBusinessCalendar.cs`: el puerto de días hábiles.
- `Q.Application/ProjectQuotationFollowUps.cs`: puerto del store, records, lector y notificador.
- `Q.Infrastructure/FollowUp/ProjectQuotationFollowUpWorker.cs`: el barrido.
- `Q.Infrastructure/Persistence/ProjectQuotationFollowUpStore.cs`: candidatas y marca.
- `Q.Infrastructure/Persistence/Migrations/<fecha>_AddApprovalLinkFollowUp.cs` y su `.Designer.cs`: generados.
- `src/Bootstrapper/QuotationsBusinessCalendar.cs`: el adaptador, sobre `SupportBusinessCalendar` y `SupportBusinessDays`.

**Modificar en `src`**

- `Q.Domain/ProjectApprovalLink.cs`: las propiedades, `ViewPrecision` y `FollowUp` en `Issue`.
- `Q.Domain/Quotation.cs`: `IsWaitingForClient`.
- `Q.Application/IProjectApprovalLinkRepository.cs`: los dos métodos y `ProjectQuotationViews`; el `<summary>` nombra la otra escritura fuera de la
  unidad de trabajo.
- `Q.Application/PublicProjectApproval.cs`: registrar en `LookupPublicProjectQuotationHandler`.
- `Q.Application/ProjectQuotationDtos.cs`: los dos campos al final del detalle y de la fila, con su nota BFF.
- `Q.Application/ProjectQuotationComposer.cs`: recibe el repositorio de enlaces y llena los campos.
- `Q.Application/ProjectQuotationEventNames.cs` e `IQuotationLifecycleEventPublisher.cs`: dos nombres y dos métodos.
- `Q.Infrastructure/Persistence/ProjectApprovalLinkRepository.cs`: `RecordViewAsync` y `ListViewsAsync`.
- `Q.Infrastructure/Persistence/QuotationLifecycleEventPublisher.cs`: los dos payloads.
- `Q.Infrastructure/Persistence/QuotationsDbContext.cs`: columnas e índice filtrado.
- `Q.Infrastructure/Persistence/Migrations/QuotationsDbContextModelSnapshot.cs`: regenerado por `dotnet ef`, nunca a mano.
- `Q.Infrastructure/QuotationsOptions.cs` y `QuotationsOptionsValidator.cs`: `ProjectFollowUpSweepMinutes`, mayor que cero.
- `Q.Infrastructure/QuotationsInfrastructureExtensions.cs`: el store y el worker.
- `src/Bootstrapper/Registration/QuotationsRegistration.cs`: calendario, lector y notificador.
- `src/Api/appsettings.json` y `src/Api/appsettings.example.json`: la opción nueva.
- `N.Domain/InAppNotificationKind.cs`: los dos valores, al final.
- `N.Application/ProjectQuotationEvents.cs`: la copia de los dos nombres.
- `N.Application/InApp/InAppNotificationMapper.cs`: las claves.
- `N.Application/InApp/IProjectHoursNoticeRecipients.cs`: el `<summary>` dice que también lo usan estos avisos.
- `N.Infrastructure/InApp/ProjectsInAppConsumer.cs`: los dos eventos y su entrada.

**Crear en pruebas**

- `TU/ProjectQuotationFollowUpTests.cs`: plazos, lector y notificador.
- `TU/ProjectQuotationFollowUpEventsTests.cs`: el JSON de los dos eventos.
- `BU/QuotationsBusinessCalendarTests.cs`: el adaptador.
- `TI/ProjectQuotationViewsApiTests.cs`: las aperturas por HTTP.
- `TI/ProjectQuotationFollowUpWorkerTests.cs`: el barrido contra Postgres.

**Modificar en pruebas**

- `TU/ProjectApprovalLinkTests.cs`, `TU/QuotationsDbContextMappingTests.cs`, `TU/QuotationsOptionsValidatorTests.cs`.
- `TU/PublicProjectClientResponseHandlerTests.cs`: `World` implementa los métodos nuevos; las pruebas de `lookup`.
- `TU/ProjectQuotationHandlerTests.cs` y `TU/DuplicateProjectQuotationHandlerTests.cs`: el composer recibe el repositorio; los campos.
- `TU/QuotationsTestDoubles.cs`: `RecordingQuotationLifecycleEventPublisher` y un doble de enlaces para el composer.
- `TI/PublicProjectClientResponseApiTests.cs`: `InterleavedLinkRepository` delega los métodos nuevos.
- `TI/ProjectQuotationsMigrationTests.cs`: la migración y las listas exactas de columnas e índices de `TheApprovalLinksMigrationOnlyCreatesItsTable`.
- `NU/InAppProjectsKindsTests.cs` y `NI/InAppProjectsTests.cs`: claves y entradas.
- `BU/ProjectQuotationEventParityTests.cs`: los dos nombres.
- `AT/PeriodicWorkerGuardInventory.cs`: una entrada, junto a `QuotationExpirationWorker`.
- `AT/MultiReplicaInventory.cs`: una entrada `Idempotent`, junto a `ProjectsTimerRunningLongWorker`.

Las dos últimas disparan **«Requiere autorización del owner»** en `test-feature.ps1`. No hay un camino igual de correcto que las evite:
`PeriodicWorkerGuardInventoryTests` y `MultiReplicaInventoryTests` exigen que todo worker nuevo se declare. Sólo se agrega una línea en cada
inventario; ninguna regla se afloja. `ValidationErrorKeys.snapshot.txt` no cambia.

**Documentos**

- `README.md`, § «Cotización de proyecto (envío y aprobación del cliente)»: los campos, la precisión, los avisos, la opción y la migración.
- `.claude/rules/quotations-pos-catalog.md`: las reglas del paso 12.

No se tocan: `docs/estado.md` ni su registro, `docs/glosario.md`, `src/Api/Program.cs` ni `src/Modules/Projects`.

## Pasos

Tres bloques, un implementador cada uno. La prueba va primero y se guarda la salida literal del RED y del GREEN. Un RED de compilación se evidencia
con el build. Las de integración se escriben y **deben compilar**; nadie las corre en esta tarjeta.

```powershell
dotnet test tests/Modules/Quotations/Modules.Quotations.UnitTests --filter "FullyQualifiedName~<Prueba>"
dotnet build tests/Modules/Quotations/Modules.Quotations.IntegrationTests
```

### Bloque A: las aperturas

1. **El enlace nuevo y su mapeo (CA-3, R1).** Unitarias:
   - `TU/ProjectApprovalLinkTests.cs`, `ANewLinkIsFollowedAndNobodyHasOpenedIt`: tras `Issue`, `FollowUp` es verdadero y las cuatro fechas son nulas.
   - `TU/QuotationsDbContextMappingTests.cs`, `TheFollowUpColumnsOfALinkDefaultToOff`: `follow_up` tiene default `false`; las cuatro columnas
     admiten nulo, con sus nombres literales; existe `IX_project_approval_links_follow_up` con el filtro literal.

   RED: no compila. Cambio: las propiedades y el mapeo.
2. **La migración.** Integración, `TI/ProjectQuotationsMigrationTests.cs`, `TheFollowUpMigrationOnlyAddsColumnsAndAnIndex`, con
   `LastMigrationBeforeFollowUp = "AddApprovalLinkChangeRequestCount"`: siembra una cotización y un enlace antes de migrar; después el enlace
   conserva sus columnas, `follow_up` es `false` y las fechas nulas; un `INSERT` que no nombra las columnas (el pod viejo) también queda en `false`;
   el `Down` las quita y deja las filas. Actualiza las listas de `TheApprovalLinksMigrationOnlyCreatesItsTable`. Cambio:

   ```powershell
   dotnet ef migrations add AddApprovalLinkFollowUp --project src/Modules/Quotations/Modules.Quotations.Infrastructure --context QuotationsDbContext -o Persistence/Migrations
   ```

   Lee el `Up`: cinco `AddColumn` y un `CreateIndex`. Si trae otra cosa, para y repórtalo.
   Commit de 1 y 2: `feat(quotations): store when an approval link was viewed and followed up (796)`.
3. **Registrar en `lookup` (CA-1, R1, R4).** Unitarias, `TU/PublicProjectClientResponseHandlerTests.cs`. `World.RecordViewAsync` anota la
   llamada, o lanza o espera lo que la prueba pida.
   - `LookingUpAnOpenLinkRecordsTheView`: responde `Open` y hay una anotación con el tenant, el enlace y la hora del reloj; la versión de la
     cotización no cambia. Con cambios pedidos sigue `Open` y también registra.
   - `IfTheViewCannotBeRecordedTheClientStillReadsTheQuotation`: con el registro lanzando `InvalidOperationException`, la respuesta es la
     misma que sin fallo, y el log tiene el id del enlace y el tipo, sin el token ni el mensaje de la excepción.
   - `ASlowRecordDoesNotHoldThePage`: el registro espera hasta que cancelen su token; `lookup` responde igual en menos de 10 segundos.
   - `AClosedApprovedOrRejectedLinkRecordsNothing`: revocado (409), aprobado y rechazado por el enlace (200): ninguna anotación.
   - `PreviewingApprovingAndAnsweringRecordNothing`: `approve`, `request-changes` y `reject` no anotan.

   Cambio: el puerto, `RecordViewAsync` y el handler.
4. **Leerlas en la consola (R1).** Unitarias, `TU/ProjectQuotationHandlerTests.cs`:
   - `TheDetailAndTheRowSayWhenTheClientOpenedIt`: con aperturas en el doble, el detalle y la fila traen los dos instantes, también con sólo
     `projects.read`.
   - `WithoutViewsBothFieldsAreNull`, y una página de dos filas pide las aperturas una sola vez con los dos ids: es una consulta a la base.

   Cambio: `ListViewsAsync`, el composer y los DTO.
   Commit de 3 y 4: `feat(quotations): record and show when the client opened a project quotation (796)`.
5. **De punta a punta.** Integración, `TI/ProjectQuotationViewsApiTests.cs`:
   - `OpeningTheLinkShowsInTheDetailAndTheList`: antes son nulos; tras `lookup`, los dos tienen el mismo instante; `version` y `updatedAt` no
     cambian y un `PUT` con el `If-Match` anterior a la apertura funciona.
   - `ASecondViewMovesOnlyTheLastOne`: con `last_viewed_at` atrasada dos minutos por SQL, otra consulta mueve sólo `lastViewedAt`; una más
     inmediata no escribe.
   - `ResendingStartsWithoutViews`: tras reenviar, los dos son nulos; el token viejo es 409 y no registra.
   - `TheConsolePreviewIsNotAView`: `GET …/client-view` y `quotation/preview` los dejan en nulo.
   - `ViewingWhileApprovingLosesNothing`: `lookup` y `approve` a la vez dejan la cotización aprobada, con su `approved_at`.
   - `TheViewOfAnotherTenantIsNotTouched`: `RecordViewAsync` con otro tenant no actualiza ninguna fila.

   Commit: `test(quotations): cover the views of an approval link over http (796)`.

### Bloque B: el barrido

6. **Los plazos y quién espera (R2, R3).** Unitarias, `TU/ProjectQuotationFollowUpTests.cs`:
   - `TheExpiringNoticeIsThreeDaysBeforeButNeverTheDayOfTheSend`, enviada el 2026-12-04: vigencia 12-20 da 12-17; 12-07, 12-05 y 12-04 dan 12-05.
   - `OnlyASentUnansweredAndValidQuotationWaitsForTheClient`: enviada, verdadero; el día de la vigencia, verdadero; al siguiente, falso; con cambios
     pedidos, rechazada, aprobada, anulada o en borrador, falso; con `ValidUntil` nulo, verdadero.

   Cambio: `ProjectQuotationFollowUp` e `IsWaitingForClient`.
7. **El calendario.** Unitarias, `BU/QuotationsBusinessCalendarTests.cs`:
   - `FiveBusinessDaysSkipWeekendsAndColombianHolidays`: desde el viernes 2026-12-04, Colombia da 2026-12-14 (el 8 es festivo) y Estados Unidos, 2026-12-11.
   - `SeveralDatesReadTheCountryOnce`: dos fechas, una sola lectura del directorio.
   - `ItFailsForATenantWithoutRegionalSettings`: `InvalidOperationException`.

   Cambio: el puerto, el adaptador y su registro.
8. **Qué vence hoy (R2).** Unitarias, `TU/ProjectQuotationFollowUpTests.cs`, con `FixedTenantClock` en Bogotá y un doble del calendario:
   - `TheDayIsTheOneOfTheCompany`: vence el 12-14; a las 04:59Z de ese día no hay nada, a las 05:00Z sale `AwaitingReply`. Un envío a las
     02:00Z cuenta como del día anterior en Bogotá.
   - `ADayWithTheProcessOffIsRecovered`: tres días después del plazo, y todavía vigente, sale.
   - `BothNoticesCanFallOnTheSameDay`: enviada el 12-04 con vigencia 12-17, el 12-14 salen los dos.
   - `ANoticeAlreadySentIsNotDueAgain`, `WithoutAValidityOnlyTheReplyIsDue` y `PastItsValidityNothingIsDue`.

   Cambio: `ProjectQuotationFollowUpReader`.
9. **Marcar y publicar (CA-2, R3).** Unitarias:
   - `TU/ProjectQuotationFollowUpTests.cs`, `OnlyTheOneThatMarksPublishes`: el store responde `true` y después `false`; hay un solo evento y un
     solo commit.
   - `AQuotationThatStoppedWaitingIsNotNotified`: marca ganada y la relectura trae una aprobada: ni evento ni commit.
   - `TheNoticeGoesToTheCurrentLead`: el evento lleva el `AdvisorId` de la relectura.
   - `TU/ProjectQuotationFollowUpEventsTests.cs`, `TheFollowUpEventsCarryTheirContract`: con el publicador real sobre un `QuotationsDbContext` sin
     conexión, el mensaje en `Outbox.Local` tiene el nombre y las claves literales de «Eventos y campana», y ninguna contiene `token` ni `hash`.

   Cambio: el notificador, los nombres y los métodos del publicador.
   Commit de 6 a 9: `feat(quotations): decide and publish the follow-up notices of a project quotation (796)`.
10. **El store, el worker y sus inventarios (CA-2, CA-3).** Primero las que corren hoy:
    - `TU/QuotationsOptionsValidatorTests.cs`, `ANonPositiveFollowUpSweepIsRejected`.
    - Agrega el worker y corre `ArchitectureTests`: el RED son `PeriodicWorkerGuardInventoryTests` y `MultiReplicaInventoryTests`, y
      `ConfigurationExampleTests` por la opción. Después agrega las entradas y la opción en el ejemplo:

    ```csharp
    new("Modules.Quotations.Infrastructure.FollowUp.ProjectQuotationFollowUpWorker", GuardAnswer.Sweep, GuardAnswer.Sweep),
    ```

    Integración, `TI/ProjectQuotationFollowUpWorkerTests.cs`, llamando `RunOnceAsync(now)` y leyendo el outbox:
    - `EachNoticeGoesOutOncePerSend`: antes del plazo nada; el día, un evento; otra pasada, ninguno; tras reenviar, vuelve a contar desde cero.
    - `TwoReplicasAtOnceLeaveOneEvent`: una conexión retiene la fila del enlace con `FOR UPDATE` hasta que las dos réplicas esperan; al soltar, un
      evento y ningún error.
    - `SendsBeforeTheDeployAreNeverNotified`: con `follow_up = false` por SQL, nada; al reenviar, sí.
    - `AnAnsweredQuotationIsNotNotifiedEvenAfterEditingItsHeader`, con cambios pedidos y con rechazo.
    - `EditingTheHeaderKeepsTheFollowUp`: cambia el líder y el evento lleva al nuevo.
    - `ApprovedVoidedExpiredOrRevertedSendsAreNotNotified`.
    - `ATenantBeingDeletedSuspendedOrWithProjectsOffIsNotMarked`: al prender el módulo dentro del plazo, sale.
    - `EveryPageIsRead`: con `PageSize` 2 y cinco enlaces, salen los cinco.
    - `OneFailureDoesNotStopTheOthers`.

    Cambio: store, worker, opción con su validador y registros. La evidencia de `MultiReplicaInventory` cita `TryMarkAsync` con su línea real.
    Commit: `feat(quotations): sweep the project quotations that wait for the client (796)`.

### Bloque C: la campana y los documentos

11. **Los dos avisos (R2, R3).** Unitarias:
    - `BU/ProjectQuotationEventParityTests.cs`, `TheFollowUpEventsHaveOneName`: las dos copias contra el literal.
    - `NU/InAppProjectsKindsTests.cs`, `TheFollowUpNoticesServeOnlyTheirKeys`: cada tipo sirve sus cuatro claves, y una clave de más guardada no sale.

    Integración, `NI/InAppProjectsTests.cs`:
    - `AFollowUpNoticeCreatesOneEntryForTheLead`, con los dos eventos: tipo, recurso, claves y `dedupeKey`; el mismo hecho en otro mensaje no
      duplica; otro `linkId` avisa de nuevo.
    - `ALeadWhoCannotReadProjectsGetsNoFollowUpNotice`: suspendido, retirado o sin permiso: sin entrada y con el mensaje procesado.
    - `IfThePermissionCannotBeReadTheFollowUpNoticeIsRetried`, con `AssertRetriedUntilThePortRecoversAsync`.

    Cambio: enum, nombres, claves y las dos ramas del consumidor, que comparten un solo método.
    Commit: `feat(notifications): tell the lead that a project quotation waits or is about to expire (796)`.
12. **Documentos.** Sin prueba: es texto. `README.md` según «Archivos». La regla dice: la apertura se escribe aparte, después de armar la
    respuesta, y nunca sube la versión; un aviso nuevo por envío lleva su marca en el enlace y se publica en la misma transacción; si el cliente
    respondió se mira en el historial, no en `ProjectClientResponse`; `follow_up` separa los envíos anteriores al despliegue.
    Commit: `docs(quotations): document the views and follow-up notices of a project quotation (796)`.
13. **Cierre.** `dotnet build` de la solución sin avisos nuevos, que también compila la integración; `TU`, `NU`, `BU` y `ArchitectureTests`
    completos; y `.\scripts\test-feature.ps1 -DryRun`. Reporta el `Up` revisado, los avisos literales, y «Integración no ejecutada; queda para
    https://trello.com/c/lAJvDrRN».

| Criterio | Pasos |
| --- | --- |
| CA-1 | 3 |
| CA-2 | 9, 10, 11 |
| CA-3 | 1, 2, 10 |
| R1 | 1, 3, 4, 5 |
| R2 | 6, 7, 8, 11 |
| R3 | 6, 9, 10, 11 |
| R4 | 3, 5 |

## Atajos prohibidos

- Registrar la apertura con la entidad rastreada y `SaveChangesAsync`, o subir `quotations.version` o `updated_at` al abrir.
- Registrar antes de armar la respuesta, o dejar que su excepción suba.
- Un `catch` vacío: el fallo se registra, sin el token.
- Guardar IP, navegador o cada visita.
- Deduplicar en memoria, con un `SELECT` previo o sólo con el `dedupeKey` de la campana.
- Publicar el evento fuera de la transacción de la marca.
- Copiar los festivos o la regla de lunes a viernes en Quotations, o contar días con UTC.
- Mirar sólo `ProjectClientResponse` para saber si el cliente respondió.
- Un tope de candidatas por pasada.
- Rellenar `follow_up` en `true` para las filas viejas, o editar a mano el snapshot de EF.
- Declarar el worker como `Gap` o `NotNeeded` para que pase la prueba de arquitectura, o meter el barrido en otro worker para no declararlo.
- Arreglar aquí lo de la tarjeta 815.
- Decir que la integración pasó: no se corre.

## Lo que queda al criterio del implementador

- La redacción de los `<summary>`, los mensajes de log, el README y la regla.
- Los nombres de los miembros privados, los dobles y los ayudantes de prueba.
- `ExecuteUpdateAsync` o SQL crudo en `TryMarkAsync`, mientras sea una sola sentencia condicional.
- Cómo se escribe «el enlace sin revocar más reciente» en LINQ, mientras sea una consulta por página.
- Partir `ProjectQuotationFollowUps.cs` en varios archivos si queda largo.
