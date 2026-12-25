# 792 - Cotización de proyecto: el cliente pide cambios o la rechaza desde el enlace

Plan cerrado para implementar. Lo citado del código es de `develop` en `137c73f36`. Rama: `feat/project-quotation-client-response-792`.

Rutas cortas: `Q.` = `src/Modules/Quotations/Modules.Quotations.`, `N.` = `src/Modules/Notifications/Modules.Notifications.`,
`TU` = `tests/Modules/Quotations/Modules.Quotations.UnitTests`, `TI` = `tests/Modules/Quotations/Modules.Quotations.IntegrationTests`,
`NU` y `NI` = `tests/Modules/Notifications/Modules.Notifications.UnitTests` e `.IntegrationTests`.

Risk: medio. Abre dos escrituras anónimas y cambia el reintento de aprobar por el enlace, que hoy da por cerrado todo choque. La
migración sólo agrega una columna nula y ensancha otra; ningún `Up` borra ni pisa datos.

## 1. Qué y por qué

Pedido literal de la tarjeta:

> El enlace público de una cotización de proyecto sólo permite aprobar. Si el cliente quiere algo distinto, responde por fuera y no queda
> registro. La prefactura pública ya resuelve lo mismo con `POST …/request-changes` (`PublicProjectPreInvoiceEndpoints.cs:60`): es el
> patrón a seguir.

Contrato (propuesto; lo decidió el agente el 2026-12-25 con la autonomía que dio el owner):

> - Dos rutas públicas nuevas junto a `quotation/lookup` y `quotation/approve`, con el token en el cuerpo y el mismo límite de peticiones:
>   - `POST …/quotation/request-changes` con `{ token, comment }`; `comment` obligatorio, hasta 2000 caracteres.
>   - `POST …/quotation/reject` con `{ token, reason }`; `reason` opcional, hasta 2000.
>   - Errores que ya existen: 404 `quotation.approval.not_found` y 409 `quotation.approval.closed`. 422 en el campo.
> - `PublicProjectQuotationDto` gana `clientResponse`.
> - El detalle y la lista de la consola ganan `clientResponse`: `{ answer: "ChangesRequested" | "Rejected", comment, at } | null`.
> - Campana al líder: `InAppNotificationKind.ProjectQuotationClientResponded`, nuevo al final.

Reglas:

> - **R1** Pedir cambios deja la cotización enviada y el enlace abierto: el cliente todavía puede aprobar o volver a comentar. Vale la
>   última respuesta; todas quedan en el historial.
> - **R2** Rechazar cierra el enlace. No crea un estado nuevo en `QuotationStatus`.
> - **R3** Editar o volver a enviar limpia `clientResponse`; el historial la conserva.
> - **R4** Aprobar después de pedir cambios gana.

Criterios de aceptación:

- **CA-1** El texto del cliente se guarda como texto plano y no va a los logs.
- **CA-2** Aprobar y rechazar a la vez deja una sola respuesta final.
- **CA-3** Un enlace revocado o vencido no acepta respuestas.

Escenarios: ninguno.
Prototipo: https://claude.ai/artifact/F6wH4V3FKp1Z6hUMaohwwQ, mesa `3-cotizacion`
Necesidad: https://trello.com/c/8WD1W2Sy (rebanada 6 de 8)
Evidencia: ninguna

Fuera de esta rebanada: adjuntar archivos y conversar por el enlace. Habilita: https://trello.com/c/yCDpqie1 (frontend 793).

## 2. Diseño

Términos:

- **Respuesta del cliente** (`ClientResponse`): lo que contesta el cliente desde el **Enlace de aprobación** sin aprobar: pide cambios o
  rechaza. nuevo

### 2.1 Lo verificado en el código

- **El enlace se cierra por versión.** `ProjectApprovalLink.IsOpenFor` exige `Sent`, sin revocar ni aprobar, y
  `quotation.Version == QuotationVersion`. Cualquier cambio que suba la versión lo cierra, también en un pod viejo.
- **`Quotation.Version` es el único token de concurrencia** de este terreno; `project_approval_links` no tiene uno. Todo lo que compite
  (aprobar, editar, reenviar, anular, vencer) escribe la cotización.
- **Aprobar por el enlace da por cerrado todo choque que no sea otra aprobación** (`ApprovePublicProjectQuotationHandler`, el `catch` de
  `RequestConcurrencyException`). Con R1 eso sería falso: un comentario que gana la carrera deja el enlace abierto.
- **`FindSettledAsync` relee sin rastreo** cuando el enlace parece cerrado. Hoy no importa, porque lo releído sólo se lee. Con R1 la
  relectura puede dar un enlace abierto, y aprobar una entidad sin rastreo guardaría historial y evento sin la cotización.
- **El historial no cabe.** `quotation_history.details` es `varchar(500)` y el comentario llega a 2000.
- **Una enviada sólo admite** editar la cabecera, reenviar, aprobar a mano, anular, comentar y el PDF. El precio y el alcance exigen
  borrador (`EnsureProjectPricingStageCore`, `EnsurePlanStage`, `ReturnProjectToEstimation`).
- **`InAppNotificationKind` se guarda y viaja por nombre** (`HasConversion<string>()`, `varchar(64)`), igual que
  `QuotationHistoryEventType` (`varchar(50)`).

### 2.2 Piezas

| Pieza | Capa y patrón | Qué hace |
| --- | --- | --- |
| `ProjectClientAnswer`, `ProjectClientResponse` | Domain, enum y record | Qué contestó, el texto, cuándo y por cuál enlace |
| `Quotation.RecordProjectClientResponse`, `ActiveProjectClientResponse` | Domain, agregado | Escribir la respuesta y leer la vigente |
| `ProjectApprovalLink.KeepOpenFor`, `Rejected` | Domain | Seguir abierto tras pedir cambios; mostrar el rechazo |
| `PublicProjectClientResponses` | Application, servicio como `PublicProjectPreInvoices` | El paso común de las dos respuestas, con su reintento |
| Dos comandos, sus validadores y sus handlers | Application, CQ propio y FluentValidation | Pedir cambios y rechazar |
| `PublicProjectApprovals` y el handler de aprobar (cambian) | Application | Relectura con rastreo y reintento |
| `ProjectClientResponseDto` | Application, DTO | La misma forma en la página, el detalle y la lista |
| `quotations.project_client_response` | Infrastructure, `jsonb` con `Jsonb<T>` | Dónde se guarda |
| `quotations.project-quotation.client-responded.v1` | Outbox de Quotations a la campana de Notifications | El aviso al líder |

```csharp
// Q.Domain
public enum ProjectClientAnswer { ChangesRequested, Rejected }

public sealed record ProjectClientResponse(ProjectClientAnswer Answer, string? Comment, DateTimeOffset At, Guid LinkId)
{
    public const int CommentMaxLength = 2000;
}

public ProjectClientResponse? ProjectClientResponse { get; private set; }                    // Quotation
public void RecordProjectClientResponse(ProjectClientAnswer answer, string? comment, Guid linkId, DateTimeOffset occurredAt);
public ProjectClientResponse? ActiveProjectClientResponse();                                 // método: EF no lo mapea

public void KeepOpenFor(Quotation quotation);                                                // ProjectApprovalLink
public bool Rejected(Quotation quotation);

// Q.Application
public sealed record RequestPublicProjectQuotationChangesCommand(string? TenantSlug, string? Token, string? Comment)
    : ICommand<PublicProjectQuotationDto>;
public sealed record RejectPublicProjectQuotationCommand(string? TenantSlug, string? Token, string? Reason)
    : ICommand<PublicProjectQuotationDto>;
public sealed record PublicProjectChangesRequest(string? Token, string? Comment);
public sealed record PublicProjectRejectRequest(string? Token, string? Reason);
public sealed record ProjectClientResponseDto(string Answer, string? Comment, DateTimeOffset At);

void PublishProjectClientResponded(Quotation quotation, DateTimeOffset occurredAt);          // IQuotationLifecycleEventPublisher
```

### 2.3 Dónde se guarda y cuándo está vigente

La respuesta vive en la cotización, en su propia columna `jsonb` nula, por el mismo motivo que `project_approval`: un pod anterior que
reescriba el plan no la pierde. No va dentro del enlace: ahí no compartiría el token de concurrencia con la aprobación a mano.

`RecordProjectClientResponse` exige plan y `Sent` (si no, `quotation.quotation.not_sent`, que ya existe), recorta el texto, convierte el
vacío en nulo y rechaza con `ArgumentException` pedir cambios sin texto o un texto que pase el tope: son la red, el 422 lo da el validador.
Reemplaza la respuesta anterior, pone `UpdatedAt` y sube la versión una vez. No llama `Touch`: no cambió nada del documento, así que no
recalcula totales ni toca `UpdatedBy` (como `Expire`).

`ActiveProjectClientResponse()` es la única lectura de la consola y de la página. Devuelve la guardada si se cumplen las dos:

1. No hay `ProjectApproval`: aprobar gana (R4), a mano o por el enlace.
2. `At >= SentAt`: una respuesta anterior al último envío contesta otra versión (R3).

| Camino | Qué pasa con la respuesta |
| --- | --- |
| `UpdateProjectPlanHeader` (el `PUT` de la cabecera, aunque no cambie ningún campo) | Se borra de la columna |
| `SendProject` (reenviar) | Deja de estar vigente por la fecha del envío |
| `RevertProjectSend` (el proveedor rechazó el correo) | Vuelve a estar vigente sola, porque vuelve el `SentAt` anterior |
| `ApproveProject` | Deja de estar vigente por la aprobación |
| `Void` y `Expire` | Sigue: explica por qué terminó así |
| `ReassignEstimator` (la tarea cambió de responsable en Soporte) | Sigue: nadie editó la propuesta; el enlace sí se cierra, como hoy |

No hay más caminos: el resto de las ediciones exige borrador o la corta `ProjectQuotationGuard`, y una con respuesta nunca vuelve a
borrador (si el cliente contesta mientras el primer correo sale, el guardado C pierde por versión y queda enviada).

### 2.4 El enlace después de responder

- **Pedir cambios:** después de subir la versión, `KeepOpenFor(quotation)` pone `QuotationVersion` en la nueva. Exige que el enlace no esté
  revocado ni aprobado, que sea de esa cotización y que siga `Sent`. El contenido que el cliente recibió no cambió, así que el enlace sigue
  siendo de lo mismo. También abre en un pod viejo.
- **Rechazar:** el enlace no se mueve y queda cerrado por la versión, también en un pod viejo. No hace falta columna `rejected_at`.
- **`Rejected(quotation)`:** la cotización sigue `Sent`, la respuesta vigente es `Rejected` y su `LinkId` es este enlace.

Qué ve el cliente después de rechazar por ese enlace:

| Petición | Respuesta |
| --- | --- |
| `lookup` | 200, `state: "Rejected"`, con `clientResponse` y `approval: null`, en sólo lectura |
| `reject` otra vez, con el mismo motivo u otro | 200 con lo guardado; no escribe nada: vale el primero |
| `approve`, `preview`, `request-changes` | 409 `quotation.approval.closed` |
| Cualquiera, tras editar, reenviar, anular, aprobar a mano o vencer | 409 `quotation.approval.closed` |

`state` es `Open`, `Approved` o `Rejected`. Con cambios pedidos sigue en `Open` y trae la última respuesta. Es el patrón de la prefactura,
que muestra lo respondido y rechaza una respuesta nueva.

### 2.5 El paso común y la concurrencia

`PublicProjectClientResponses.RespondAsync` recorre, en cada intento:

1. `FindSettledAsync` con rastreo: 404 `quotation.approval.not_found` si no hay enlace.
2. Si rechaza y `link.Rejected(quotation)`, devuelve la página sin escribir. `ComposeAsync` conserva el 409 de la vigencia pasada.
3. `EnsureOpenAsync`: 409 si está cerrado o venció. Da el calendario de la empresa, cuyo `UtcNow` es el instante de la respuesta.
4. El validador: 422 en `comment` o `reason`. Va después del estado: no se marca un campo de algo que ya cerró.
5. Si pide cambios y la vigente ya es `ChangesRequested`, del mismo enlace y con el mismo texto recortado, devuelve la página sin escribir.
6. La cotización registra la respuesta; si pide cambios, `KeepOpenFor`. Luego historial, evento y auditoría, en el mismo guardado.
7. Si el guardado choca (`RequestConcurrencyException`): `DiscardPendingChanges` y vuelve al paso 1. Tras tres choques con el enlace todavía
   abierto sale el 412 `concurrency.conflict`: decir «cerrada» sería falso. Es lo que hace la prefactura.

Todo compite por `Quotation.Version`, así que gana uno y el resto decide otra vez encima de lo que quedó:

| A la vez | Resultado |
| --- | --- |
| Rechazar y aprobar por el enlace | Gana una; la otra es 409 |
| Rechazar y aprobar a mano | Gana una; la otra es 409 (página) o 412 (consola) |
| Pedir cambios y aprobar por el enlace | Si gana aprobar, el comentario es 409; si gana el comentario, aprobar reintenta y queda aprobada |
| Dos comentarios iguales | Queda uno: el segundo reintenta y encuentra el mismo texto |
| Responder y editar, reenviar, anular o vencer | Gana uno; si pierde la página es 409, si pierde la consola es 412 |

Dos arreglos en lo que ya existe, sin los cuales R1 y R4 fallan:

- **`FindSettledAsync`** relee con el mismo `tracked` que recibió y, si es con rastreo, llama antes a `DiscardPendingChanges`: EF
  devolvería la instancia vieja del `ChangeTracker`. `PublicProjectApprovals` recibe `IQuotationsUnitOfWork`. «Asentado» incluye
  `Rejected`.
- **`ApprovePublicProjectQuotationHandler`** reintenta como el paso 7 en vez de dar por cerrado el choque. Otra aprobación por este enlace
  sigue devolviendo la aprobada.

### 2.6 Validación, límites y texto

- `comment`: obligatorio (vacío o sólo espacios es 422). `reason`: opcional; vacío se guarda como nulo.
- Los dos: hasta 2000 caracteres medidos sin los espacios de los extremos, y sin el carácter nulo, que Postgres no guarda ni en `text` ni en
  `jsonb` y daría un 500. Los saltos de línea valen. La regla del texto se escribe una sola vez para los dos validadores.
- El token no se valida: mal formado es el 404 uniforme.
- Texto plano: se guarda y se devuelve tal cual, sin interpretar HTML ni Markdown; quien lo dibuja lo escapa.
- El tope de 16 KB del grupo alcanza para 2000 caracteres escapados como `\uXXXX` (12 KB).
- **Límite de peticiones:** las dos rutas usan `RateLimiterPolicies.ProjectPublicApprove` y comparten su cupo con aprobar: 10 por minuto
  por IP entre las tres, como aceptar y pedir cambios en la prefactura. `Program.cs` no cambia; el parámetro `approvePolicy` pasa a
  `respondPolicy`. El `no-store`, el `Retry-After` y CSRF ya los da el prefijo `ProjectPublicPaths.Prefix`.

### 2.7 Historial, auditoría, evento y campana

Los tres primeros van en el mismo guardado que la respuesta.

- **Historial:** `QuotationHistoryEventType.ClientChangesRequested` y `ClientRejected`, al final, sin miembro. Textos:
  «El cliente pidió cambios: {comentario}», «El cliente rechazó la cotización: {motivo}» y «El cliente rechazó la cotización.». Van
  completos: `details` pasa a `varchar(2100)` (`QuotationHistoryEntry.DetailsMaxLength`) y estos textos no pasan por el recorte a 500, que
  sigue igual para los demás resúmenes.
- **Auditoría:** `PublishBySystem` con `quotation.project.client_changes_requested` o `quotation.project.client_rejected`. Sin el texto.
- **Evento** `quotations.project-quotation.client-responded.v1`: `{ tenantId, quotationId, quotationNumber, name, leadMemberId, answer,
  version, occurredAt }`. Sin el comentario: la pantalla lo lee en la cotización.
- **Campana:** `ProjectsInAppConsumer` crea una entrada para `leadMemberId`, el **Líder** (`Quotation.AdvisorId` al responder). Datos: `answer`,
  `name`, `quotationId`, `quotationNumber`. `resourceId` es la cotización y `dedupeKey`
  `project-quotation:{quotationId}:client-responded:{version}`: cada respuesta avisa una vez y un mensaje repetido no duplica.
- **Logs:** ninguna clase nueva recibe un `ILogger`, y ningún mensaje de error incluye el texto.

**Choque con otras ramas.** `feat/project-hours-consumption-790` agrega `ProjectHoursAtRisk` y `ProjectHoursOver` al final del mismo enum, y
ramas en `ProjectsInAppConsumer`, `InAppNotificationMapper` e `InAppProjectsKindsTests`. El enum se guarda por nombre, así que el orden no
cambia ningún dato: el conflicto es sólo de texto y se resuelve dejando los tres valores, sin números explícitos.
`feat/project-schedule-782` sólo coincide en `ValidationErrorKeys.snapshot.txt`: se regenera, no se mezcla a mano.

### 2.8 Consola

- `clientResponse` va al final de `ProjectQuotationDto` y de `ProjectQuotationListItemDto`, desde `ActiveProjectClientResponse()`. Viaja a
  todo lector, como `approval` y `clientRequest`, y sale de la fila ya cargada: ninguna consulta más por página.
- `allowedActions` no cambia. Una rechazada sigue `Sent`, así que quien gestiona puede:

| Acción | Con una rechazada |
| --- | --- |
| Reenviar (`Send`) | Sí: emite un enlace nuevo y la respuesta deja de estar vigente |
| Editar la cabecera (`Update`) | Sí: borra la respuesta; el enlace sigue cerrado hasta reenviar |
| Aprobar a mano (`Approve`) | Sí: el cliente pudo cambiar de opinión por teléfono |
| Anular, comentar, exportar el PDF | Sí, como cualquier enviada |
| Convertir en pedido | No: `ProjectQuotationGuard`, como toda cotización con plan |
| Vencer | Sí: el barrido la pasa a `Expired` y la respuesta se sigue viendo |

**Límite que ya existía y no se toca:** ni el alcance ni el precio se editan en una enviada. Si el cliente pide otro precio, el líder ve
el comentario pero hoy tiene que hacer otra cotización. Reabrir una enviada no está en la tarjeta; el comentario de cierre lo dice.

### 2.9 Aislamiento de tenant

El tenant sale del slug (`ProjectPublicResolver`), el enlace se busca por hash filtrado por tenant y la cotización por tenant e id. El token
de otra empresa es el mismo 404. Ningún handler lee la sesión. El evento lleva el tenant de la cotización.

### 2.10 Migración y rollout

`AddProjectClientResponse`, una sola, en Quotations. **Aditiva.** El `Up`:

1. `ADD COLUMN project_client_response jsonb NULL` en `quotations.quotations`, sin default ni relleno.
2. `ALTER COLUMN details TYPE varchar(2100)` en `quotations.quotation_history`. Sólo ensancha: Postgres cambia el catálogo sin reescribir la
   tabla y ninguna fila cambia.

El `Down` quita la columna y vuelve a `varchar(500)` con `USING left(details, 500)`, escrito a mano: el generado fallaría con un texto largo.

Con un pod viejo vivo:

- No tiene las rutas nuevas (404 de ruta). El frontend 793 sale después del backend.
- Si reenvía o aprueba, la respuesta deja de estar vigente igual, porque eso se decide al leer. Si edita la cabecera no la borra: se sigue
  viendo hasta la siguiente edición o envío. Se acepta por lo corto del rollout.
- Leer un `event_type` o un `kind` que no conoce le falla, como con cada valor nuevo anterior de esos dos enums; se cura al terminar.
- El evento espera en el outbox: el pod viejo no lo pide por nombre.

### 2.11 Desviaciones del contrato

1. **`state: "Rejected"` en la página.** El contrato no lo nombra. Sin él, quien rechaza y recarga vería `Open`, que es falso, o un 409 que
   no dice que su respuesta llegó.
2. **412 `concurrency.conflict`** en `request-changes`, `reject` y ahora en `approve`, sólo tras tres choques seguidos con el enlace todavía
   abierto. Es el código de la prefactura.
3. **Dos tipos nuevos en el historial:** `ClientChangesRequested` y `ClientRejected`. El contrato pide que quede en el historial sin decir
   cómo; el frontend 793 necesita sus textos.

### 2.12 Decisiones tomadas

Decisión tomada: un enlace que rechazó sigue abriendo en sólo lectura con `state: "Rejected"`; alternativa: 409 también en `lookup`; se deshace con: quitar la rama `Rejected` de `ComposeAsync` y `FindSettledAsync`.

Decisión tomada: rechazar otra vez devuelve lo guardado con 200, sin cambiar el motivo; alternativa: 409, como la prefactura; se deshace con: quitar el paso 2 de `RespondAsync`.

Decisión tomada: repetir el mismo comentario por el mismo enlace no deja otra fila ni otro aviso; alternativa: registrar cada envío; se deshace con: quitar el paso 5 de `RespondAsync`.

Decisión tomada: la respuesta va en una columna `jsonb` de la cotización y sube su versión; alternativa: columnas en `project_approval_links`, que no compiten con la aprobación a mano; se deshace con: el `Down` y volver a leer del enlace.

Decisión tomada: reenviar y aprobar dejan la respuesta sin vigencia al leer, y sólo editar la borra; alternativa: borrarla en los tres, que obliga a devolverla si el correo falla y deja una vieja para siempre si aprueba un pod anterior; se deshace con: asignar `null` en `SendProject` y `ApproveProject`.

Decisión tomada: reasignar el estimador desde Soporte no borra la respuesta; alternativa: tratarlo como edición; se deshace con: una línea en `ReassignEstimator`.

Decisión tomada: anular y vencer conservan `clientResponse`; alternativa: nulo fuera de `Sent`; se deshace con: una condición en `ActiveProjectClientResponse`.

Decisión tomada: `clientResponse` viaja a todo lector con `projects.read`; alternativa: sólo a `projects.manage`; se deshace con: una condición en el composer.

Decisión tomada: `allowedActions` no cambia con una respuesta; alternativa: ocultar `Approve` en una rechazada; se deshace con: una condición en `ProjectQuotationActions`.

Decisión tomada: las tres respuestas comparten el cupo de 10 por minuto por IP; alternativa: una política aparte; se deshace con: una política nueva en `RateLimiterPolicies` y `Program.cs`.

Decisión tomada: el texto completo va en `details`, ensanchada a 2100; alternativa: recortarlo a 500, que pierde lo que R1 y R3 mandan conservar; se deshace con: el `Down` y volver al recorte.

Decisión tomada: ni el evento ni la campana llevan el texto del cliente; alternativa: incluirlo para mostrarlo en el aviso; se deshace con: un campo en el payload y en `InAppNotificationMapper`.

### 2.13 Descartadas

- **Camino corto:** guardar la respuesta como un comentario del hilo o sólo en el historial. No daría `clientResponse` ni una respuesta
  vigente, y el hilo exige un miembro como autor.
- No subir la versión al pedir cambios, para no tocar el enlace: dos escrituras a la vez no chocarían y la consola aprobaría sin ver el
  comentario.
- Quitar la versión de `IsOpenFor`: es la regla que cierra el enlace en todos los caminos.
- Un `QuotationStatus.Rejected`: lo prohíbe R2.
- Una tabla de respuestas: el historial ya las conserva todas y la vigente es una sola.
- Llevar `WithoutNullCharacter` de Projects a `BuildingBlocks`: hoy no referencia FluentValidation y sumarlo mueve los lock files de toda la
  solución. Un módulo no referencia la Application de otro.

## 3. Código a imitar

| Pieza | Archivo |
| --- | --- |
| Rutas públicas | `src/Modules/Projects/Modules.Projects.Api/PublicProjectPreInvoiceEndpoints.cs` |
| Comandos, validador, `RespondAsync` y orden de errores | `src/Modules/Projects/Modules.Projects.Application/PublicProjectPreInvoices.cs` |
| Regla del texto y del carácter nulo | `src/Modules/Projects/Modules.Projects.Application/ProjectPreInvoices.cs` (`ProjectPreInvoiceCommentRules`), `ProjectWriteRules.cs` |
| Historial, evento y auditoría sin persona | `Q.Application/PublicProjectApproval.cs` (`ApprovePublicProjectQuotationHandler`) |
| Cambio de la cotización sin `Touch` | `Q.Domain/Quotation.cs` (`Expire`, `RevertProjectSend`) |
| Reglas del enlace | `Q.Domain/ProjectApprovalLink.cs` (`IsOpenFor`, `Approved`) |
| Columna `jsonb` | `Q.Infrastructure/Persistence/QuotationsDbContext.cs` (`ConfigureProjectPlan`, `Jsonb<T>`) |
| Ancho del historial como constante | `Q.Domain/OrderHistoryEntry.cs` (`DetailsMaxLength`) |
| Publicar el evento | `Q.Infrastructure/Persistence/QuotationLifecycleEventPublisher.cs` (`PublishProjectScopeSubmitted`) |
| Campana | `N.Infrastructure/InApp/ProjectsInAppConsumer.cs` (la rama de `ScopeSubmitted`), `N.Application/InApp/InAppNotificationMapper.cs` |
| Choque provocado en una prueba | `tests/Modules/Projects/Modules.Projects.IntegrationTests/PublicProjectPreInvoiceApiTests.cs` (`Collisions`, `CollidingUnitOfWork`) |
| Texto que no sale a los logs | `TI/SendProjectQuotationApiTests.cs` (`TheTokenIsNowhereButInTheEmail`) |
| Migración que sólo agrega | `TI/ProjectQuotationsMigrationTests.cs` (`TheApprovalMigrationOnlyAddsANullableColumn`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal; el `Up` nunca borra datos; auditoría y outbox en la misma transacción; validador además del
  dominio; BFF con el motivo en el DTO; editar los `.cs` con la herramienta de edición; el implementador no corre el gate; `docs/estado.md`
  sólo en `develop`.
- `.claude/rules/quotations-pos-catalog.md`: el enlace se cierra por la versión; el token no sale del correo y del cuerpo; una aprobada no se
  recalcula; toda columna `jsonb` del proyecto usa `Jsonb<T>`; un valor de enum desconocido dentro del `jsonb` rompe la lectura.
- `.claude/rules/projects.md`: la página pública de la prefactura, que es el patrón. Esta tarjeta no cambia nada de Projects.
- `.claude/rules/sql-entre-modulos.md`: no se agrega SQL crudo entre módulos.
- `.claude/rules/build-y-despliegue.md`: expand/contract; la migración se genera con el factory de diseño; el handoff dice que es aditiva.
- `.claude/rules/pruebas-y-entorno-local.md`: se lee antes de escribir integración; Kiri con `-e DOCKER_HOST=npipe://./pipe/kiri`.

## 5. Archivos

**Crear en `src`**

- `Q.Domain/ProjectClientResponse.cs`: el enum y el record.
- `Q.Application/PublicProjectClientResponse.cs`: comandos, regla del texto, validadores, `PublicProjectClientResponses` y handlers.
- `Q.Infrastructure/Persistence/Migrations/<fecha>_AddProjectClientResponse.cs` y su `.Designer.cs`.

**Modificar en `src`**

- `Q.Domain/Quotation.cs`: la propiedad, los dos métodos y el borrado en `UpdateProjectPlanHeader`.
- `Q.Domain/ProjectApprovalLink.cs`: `KeepOpenFor`, `Rejected` y el `<summary>` de cuándo está abierto.
- `Q.Domain/QuotationHistoryEventType.cs`: los dos tipos, al final.
- `Q.Domain/QuotationHistoryEntry.cs`: `DetailsMaxLength`.
- `Q.Application/PublicProjectApproval.cs`: `FindSettledAsync`, `ComposeAsync` y el reintento de aprobar.
- `Q.Application/PublicProjectQuotationDtos.cs`: `ClientResponse` en la página y los dos cuerpos.
- `Q.Application/ProjectQuotationDtos.cs`: `ProjectClientResponseDto` y el campo en el detalle y la fila, con su nota BFF.
- `Q.Application/ProjectQuotationComposer.cs`: llena los dos.
- `Q.Application/QuotationChangeSummary.cs`: los textos, sin recorte.
- `Q.Application/IQuotationLifecycleEventPublisher.cs` y `Q.Application/ProjectQuotationEventNames.cs`: método y nombre del evento.
- `Q.Infrastructure/Persistence/QuotationLifecycleEventPublisher.cs`: el payload.
- `Q.Infrastructure/Persistence/QuotationsDbContext.cs`: la columna y el ancho de `details`.
- `Q.Infrastructure/Persistence/Migrations/QuotationsDbContextModelSnapshot.cs`: regenerado por `dotnet ef`, nunca a mano.
- `Q.Api/PublicProjectQuotationEndpoints.cs`: las dos rutas, `respondPolicy` y el 412 declarado en las tres.
- `src/Bootstrapper/Registration/QuotationsRegistration.cs`: el servicio y los dos handlers.
- `N.Domain/InAppNotificationKind.cs`: `ProjectQuotationClientResponded`, al final.
- `N.Application/ProjectQuotationEvents.cs`: la copia del nombre del evento.
- `N.Application/InApp/InAppNotificationMapper.cs`: las cuatro claves.
- `N.Infrastructure/InApp/ProjectsInAppConsumer.cs`: el evento y su entrada.

**Crear en pruebas**

- `TU/ProjectClientResponseTests.cs`: la respuesta en el agregado.
- `TU/PublicProjectClientResponseValidatorsTests.cs`: los dos validadores.
- `TI/PublicProjectClientResponseApiTests.cs`: las rutas, las carreras, la consola y los logs.

**Modificar en pruebas**

- `TU/ProjectApprovalLinkTests.cs`, `TU/QuotationChangeSummaryTests.cs` y `TU/QuotationsDbContextMappingTests.cs`.
- `TU/QuotationsTestDoubles.cs`: `RecordingQuotationLifecycleEventPublisher` implementa el método nuevo. Es el único doble que rompe:
  `StoreOrderGatewayTests` usa `ThrowingProxy`.
- `TU/ProjectQuotationHandlerTests.cs`: la respuesta en el detalle y en la fila.
- `TI/ProjectQuotationsMigrationTests.cs`: la migración.
- `NU/InAppProjectsKindsTests.cs` y `NI/InAppProjectsTests.cs`: las claves y la entrada.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectQuotationEventParityTests.cs`: el nombre del evento en las dos copias.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: dos líneas, `comment` y `reason`.

**Documentos**

- `README.md`, § «Cotización de proyecto (envío y aprobación del cliente)»: las dos rutas, `state`, `clientResponse`, el cupo compartido, el
  412, el evento, la campana y la migración aditiva.
- `.claude/rules/quotations-pos-catalog.md`: la regla del enlace cambia (pedir cambios sube la versión y mueve el enlace; rechazar no lo
  mueve), y `ActiveProjectClientResponse` es la única lectura, con sus pruebas.
- `docs/glosario.md`: **Respuesta del cliente**, en su orden alfabético.

No se tocan: `docs/estado.md` ni su registro, `src/Api/Program.cs`, `ProjectQuotationActions.cs`, `SendProjectQuotation.cs` ni nada de
`src/Modules/Projects`.

## 6. Pasos

Tres bloques, un implementador por bloque. La prueba va primero; un RED de compilación se evidencia con la salida del build, sin levantar
contenedores. El implementador corre sólo unitarias e integración filtrada por nombre; nunca el gate.

```powershell
dotnet test tests/Modules/Quotations/Modules.Quotations.UnitTests --filter "FullyQualifiedName~<Prueba>"
dotnet test tests/Modules/Quotations/Modules.Quotations.IntegrationTests --filter "FullyQualifiedName~<Prueba>" -e DOCKER_HOST=npipe://./pipe/kiri
```

### Bloque A: dominio y base

1. **Registrar.** `TU/ProjectClientResponseTests.cs`, `AResponseIsKeptTrimmedAndRaisesTheVersionOnce`. Una enviada, con
   `"  Quitar la app móvil\n "`: `Comment` es `"Quitar la app móvil"`, `Status` sigue `Sent`, la versión sube 1, `Total` y `UpdatedBy` no
   cambian. Una segunda respuesta reemplaza a la primera (R1). Rechazar con `"   "` deja `Comment` nulo.
   `OnlyASentQuotationTakesAResponse`: borrador, aprobada, anulada y vencida dan `quotation.quotation.not_sent`; pedir cambios sin texto y
   2001 caracteres dan `ArgumentException`. Cambio: `ProjectClientResponse.cs` y `RecordProjectClientResponse`.
2. **Vigencia (R3, R4).** Mismo archivo, `EditingResendingOrApprovingLeavesNoActiveResponse`: con cambios pedidos,
   `UpdateProjectPlanHeader`, `SendProject` un minuto después y `ApproveProject` dan `ActiveProjectClientResponse()` nulo.
   `ARejectedResendBringsTheResponseBack`: `SendProject` y luego `RevertProjectSend` la devuelven igual.
   `VoidingExpiringOrReassigningTheEstimatorKeepsIt`. Cambio: `ActiveProjectClientResponse` y el borrado en la cabecera.
   Commit de 1 y 2: `feat(quotations): keep the client response in the project quotation (792)`.
3. **El enlace (R1, R2).** `TU/ProjectApprovalLinkTests.cs`. `AskingForChangesKeepsTheLinkOpenOnTheNewVersion`: abierto tras
   `KeepOpenFor` y cerrado tras una edición posterior; con un enlace revocado, aprobado o de otra cotización, `KeepOpenFor` lanza
   `InvalidOperationException`. `RejectingClosesTheLinkAndOnlyThatLinkShowsIt`: `IsOpenFor` falso y `Rejected` verdadero en el enlace que
   rechazó; `Rejected` falso en otro enlace de la misma cotización, y en el mismo tras editar, reenviar o vencer. Cambio: los dos métodos.
   Commit: `feat(quotations): keep the approval link open after the client asks for changes (792)`.
4. **El historial completo.** `TU/QuotationChangeSummaryTests.cs`, `TheTextOfTheClientIsNeverCut`: con 2000 caracteres el resumen termina
   en el texto entero y cabe en `QuotationHistoryEntry.DetailsMaxLength`; sin motivo dice «El cliente rechazó la cotización.». Cambio: los dos
   textos, los dos tipos de evento y la constante.
5. **La columna.** `TU/QuotationsDbContextMappingTests.cs`: un caso más en `TheProjectJsonbColumnsKeepTheirTypeAndCompareByContent`, con
   `"answer":"Rejected"` en el JSON.
   `TI/ProjectQuotationsMigrationTests.cs`, `TheClientResponseMigrationOnlyAddsAColumnAndWidensTheHistory`: migra hasta
   `AddQuotationPromisedOn`, siembra una cotización vieja, una con plan y una fila de historial de 500 caracteres; al terminar, todo es igual, la
   columna es `jsonb`, anulable y nula, y `details` mide 2100. Después guarda un texto de 2000, corre el `Down` y la fila queda en 500 sin
   error. Cambio: `QuotationsDbContext` y la migración:

   ```powershell
   dotnet ef migrations add AddProjectClientResponse --project src/Modules/Quotations/Modules.Quotations.Infrastructure --context QuotationsDbContext -o Persistence/Migrations
   ```

   Lee el `Up` generado: un `AddColumn` y un `AlterColumn` que ensancha. Si trae otra cosa, para y repórtalo.
   Commit de 4 y 5: `feat(quotations): store the client response and its whole text in the history (792)`.

### Bloque B: las rutas públicas

6. **Validadores.** `TU/PublicProjectClientResponseValidatorsTests.cs`. `AskingForChangesNeedsAText`: nulo, vacío y espacios fallan en
   `Comment`. `ARejectionMayComeWithoutAReason`: nulo y vacío pasan. `BothTextsHaveTheSameLimitAndNoNullCharacter`: 2000 más espacios a los
   lados pasa, 2001 falla, `"a\0b"` falla, con salto de línea pasa. Cambio: comandos, regla y validadores. Agrega las dos líneas al snapshot y
   corre la prueba de arquitectura que lo compara.
7. **Pedir cambios (R1).** `TI/PublicProjectClientResponseApiTests.cs`, `AskingForChangesKeepsTheLinkOpenAndTheLastAnswerCounts`. Primer
   comentario: 200, `state: "Open"`, `clientResponse.answer: "ChangesRequested"`, con el texto y `at`. Segundo comentario: vale el
   segundo. `lookup` lo muestra, la cotización sigue `Sent`, el historial tiene los dos textos completos (uno de 2000 caracteres), y hay dos
   eventos y dos auditorías, ninguno con el texto. Cambio: `PublicProjectClientResponses`, handler, ruta, registro, evento con su
   publicador y el doble, y `ClientResponse` en la página.
8. **Repetir.** Mismo archivo, `RepeatingTheSameCommentLeavesOne`: el mismo texto con espacios de más responde 200 y deja un historial, un
   evento y la misma versión.
9. **Rechazar (R2).** `RejectingClosesTheLinkAndStillShowsTheAnswer`: con motivo, 200 y `state: "Rejected"`, y la cotización sigue `Sent`.
   Después `lookup` es 200 con la respuesta; `reject` con otro motivo es 200 con el primero y no escribe; `approve`, `preview` y
   `request-changes` son 409 `quotation.approval.closed`. Sin motivo, `comment` es nulo. Cambio: handler, ruta y la rama `Rejected` de
   `ComposeAsync` y `FindSettledAsync`.
   Commit de 6 a 9: `feat(quotations): let the client ask for changes or reject from the link (792)`.
10. **Aprobar gana (R4).** `ApprovingAfterAskingForChangesWins`: pide cambios y aprueba por el mismo enlace; 200, `state: "Approved"`,
    `clientResponse` nulo en la página, y el historial conserva el comentario.
11. **Aprobar contra un comentario.** `AnApprovalThatCollidesWithACommentIsRetried`, con una unidad de trabajo que deja entrar otra petición
    justo antes de guardar: el comentario gana la carrera, aprobar reintenta y la cotización guardada queda `Approved`, con un solo evento de
    aprobación. `AnApprovalThatReadsTheLinkBeforeACommentStillSavesTheQuotation`, con un decorador de `IProjectApprovalLinkRepository` que
    deja entrar el comentario entre las dos lecturas: 200 y la cotización **guardada** en `Approved`. Primero míralas fallar. Cambio:
    la relectura con rastreo y el reintento de aprobar.
12. **Choques seguidos.** `ThreeCollisionsWithTheLinkStillOpenAre412`: tres choques dan 412 `concurrency.conflict` y no escriben nada; con
    dos, el tercer intento guarda. En `request-changes` y en `approve`. Un choque que además cerró el enlace es 409.
13. **Una sola respuesta final (CA-2).** `ApprovingAndRejectingAtOnceLeavesOne`: por el enlace, a la vez, queda un 200 y un 409, y la
    cotización guardada tiene la aprobación o el rechazo vigente, nunca los dos, con un solo evento de los dos. Los dos órdenes también se
    fuerzan con el choque provocado. Contra la aprobación a mano, el perdedor es 409 o 412.
    Commit de 10 a 13: `fix(quotations): retry a link approval that collides with a client comment (792)`.
14. **Cerrados (CA-3).** `ALinkThatIsNoLongerOpenTakesNoAnswer`: reenviada (el enlace viejo está revocado), editada, anulada, aprobada a
    mano, con la vigencia en ayer sin barrido y ya `Expired`; las dos rutas dan 409 y no dejan historial ni evento. `EveryUnknownTokenIsTheSame404`:
    mal formado, inexistente, de otra empresa y empresa sin `projects`, en las dos rutas.
15. **Errores y cupo.** `TheErrorsOfAnAnswerComeInOrder`: cerrado y sin comentario es 409; abierto y sin comentario, 422 con
    `errors.comment`; 2001 en `reason`, 422 con `errors.reason`; sin `X-Qep-Client`, 403. `TheThreeAnswersShareTheirLimit`: diez entre
    aprobar, pedir cambios y rechazar, la siguiente es 429 con `no-store`, y otra IP sigue.
16. **Los logs (CA-1).** `TheTextOfTheClientIsPlainAndNowhereElse`, con host propio y todo el log en `Trace`. Con
    `<b>7f3a-cambios</b> & "más"`: la página lo devuelve idéntico, está en la cotización y en el historial, y no aparece en ningún log, en el
    outbox, en la auditoría ni en `platform.request_failures`. También con uno de más de 2000 caracteres, que da 422.
    Commit de 14 a 16: `test(quotations): cover closed links, limits and logs of the client answer (792)`.

### Bloque C: consola, campana y documentos

17. **Consola.** `TU/ProjectQuotationHandlerTests.cs`, `TheDetailAndTheRowCarryTheActiveClientResponse`: con `Rejected`, el detalle y la fila
    traen `answer`, `comment` y `at`, también sin `projects.manage`; sin respuesta y ya aprobada, `null`; `allowedActions` de la rechazada es la
    misma lista que la de una enviada. Cambio: DTOs y composer.
18. **De punta a punta (R3).** `TI/PublicProjectClientResponseApiTests.cs`, `EditingOrResendingClearsTheAnswerAndTheHistoryKeepsIt`: tras
    pedir cambios, el detalle y la lista la muestran; el `PUT` de la cabecera la deja en `null`. En otra, rechazada, reenviar la deja en `null` y
    el enlace nuevo abre sin ella; si el proveedor rechaza el correo, vuelve. El historial las conserva. Otra empresa no ve nada.
    Commit de 17 y 18: `feat(quotations): show the client response in the console (792)`.
19. **Campana.** `ProjectQuotationEventParityTests`, `TheClientResponseEventHasOneName`: las dos copias son
    `quotations.project-quotation.client-responded.v1`. `NU/InAppProjectsKindsTests.cs`, `ClientRespondedServesOnlyItsFourKeys`: `answer`, `name`,
    `quotationId`, `quotationNumber`, aunque lo guardado traiga `comment`. `NI/InAppProjectsTests.cs`,
    `AClientResponseCreatesOneEntryForTheLead`: una entrada sólo para el líder; el mismo hecho en otro mensaje no duplica; otra versión avisa de
    nuevo. Cambio: el tipo, el nombre, las claves y la rama del consumidor.
    Commit: `feat(notifications): tell the lead that the client answered a project quotation (792)`.
20. **Documentos.** `README.md`, la regla y el glosario. Sin prueba: es texto. Commit:
    `docs(quotations): document the client response of a project quotation (792)`.
21. **Cierre.** Una vez, por clase: `PublicProjectClientResponseApiTests`, `PublicProjectApprovalApiTests`,
    `PublicProjectQuotationPreviewApiTests`, `SendProjectQuotationApiTests`, `ProjectQuotationsMigrationTests`, `ProjectQuotationListApiTests` e
    `InAppProjectsTests`; el proyecto `TU`, y `dotnet build src/Api/Api.csproj` sin avisos nuevos. Reporta la salida de
    `.\scripts\test-feature.ps1 -DryRun` y el `Up` revisado.

| Regla o criterio | Pasos |
| --- | --- |
| R1 | 1, 3, 7, 8, 11 |
| R2 | 3, 9 |
| R3 | 2, 18 |
| R4 | 2, 10, 11 |
| CA-1 | 7, 16 |
| CA-2 | 11, 12, 13 |
| CA-3 | 3, 14 |

## 7. Atajos prohibidos

- Aprobar o responder sobre una entidad leída sin rastreo, o quitar `FindSettledAsync` para que pase el paso 11.
- Relajar la versión en `IsOpenFor`, o no subirla al pedir cambios.
- Convertir todo choque en 409, o tragarlo y responder 200 sin haber guardado.
- Leer `ProjectClientResponse` directo en un DTO en vez de `ActiveProjectClientResponse()`.
- Recortar el comentario a 500, o rechazar más de 500 para no tocar la columna.
- Poner el texto en el evento, la campana, la auditoría, un mensaje de error o un log.
- Escribir la regla del texto dos veces, una por validador.
- Rellenar o tocar filas en el `Up`, editar a mano el snapshot de EF, o dejar el `Down` generado, que falla con textos largos.
- Un `QuotationStatus` nuevo, o marcar la rechazada como anulada.
- Probar las carreras sólo con `Task.WhenAll`: el orden que importa se provoca.
- Simular el repositorio o la unidad de trabajo en vez de decorar los reales.

## 8. Lo que queda al criterio del implementador

- Cómo comparten el reintento aprobar y responder: un ayudante o dos ciclos, mientras el límite de tres esté en un solo sitio.
- Dónde vive el mapeo a `ProjectClientResponseDto`, mientras sea uno solo.
- Los mensajes de los 422, en español con tuteo, y la redacción del README, de la regla y de los comentarios.
- Los ayudantes privados de `PublicProjectClientResponseApiTests`; los de `PublicProjectApprovalApiTests` ya son `internal`.
- Partir un commit en dos si queda más claro, sin mezclar formato con cambios funcionales.
