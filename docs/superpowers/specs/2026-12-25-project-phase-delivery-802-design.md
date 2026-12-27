# 802 - Proyectos: registrar la entrega de una fase

- Tarjeta: <https://trello.com/c/WhKbWaQE>. Rebanada 1 de 3.
- Rama: `feat/project-phase-delivery-802`, desde `develop` `92aaa8d82` (ya trae la 782, la 784, la 786 y la 800).
- Habilita: <https://trello.com/c/56GsornF> (frontend). Siguen la 804 (cerrar, cancelar y reabrir) y la 806 (soporte), que no se hacen acá.

En las rutas, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Pedido, literal de la tarjeta:

> **Qué y por qué.** Un hito de pago puede ser «por entrega de fase» (`ProjectMilestoneTrigger.PhaseDelivery`), pero no hay forma de registrar la
> entrega: alguien tiene que acordarse de cobrarlo a mano. `ProjectPhaseStatus` ya dice en su comentario que «Entregada» llega con esta entrega.
> Necesidad: https://trello.com/c/l0pZYDbq. Rebanada 1 de 3.
>
> **Contrato** (propuesto; lo decidió el agente el 2026-12-25 con la autonomía que dio el owner):
>
> - `POST /api/v1/tenants/{tenantId}/projects/{id}/epics/{epicId}/delivery`, permiso `projects.manage`, `If-Match`. Cuerpo
>   `{ acceptedOn, acceptedByName, note }`: fecha obligatoria y no futura, nombre obligatorio hasta 200 caracteres, nota opcional hasta 2000.
>   Responde el tablero.
>   - 422 `projects.epic.stories_open` si alguna historia dentro del alcance no está hecha; 409 `projects.epic.already_delivered`;
>     `projects.project.paused`; 404 `projects.epic.not_found`.
> - `DELETE …/epics/{epicId}/delivery`, mismo permiso. 409 `projects.epic.delivery_charged` si su hito ya tiene un cobro confirmado, facturado o
>   pagado.
> - `ProjectPhaseStatus` gana `Delivered`. `ProjectEpicDto` gana `delivery`: `{ acceptedOn, acceptedByName, note, recordedByName } | null` y
>   `allowedActions` (`RecordDelivery`, `RevertDelivery`).
> - El hito `PhaseDelivery` de esa fase queda cobrable solo, como los de fecha (tarjeta 640).
>
> **Términos:** **Entrega de fase** (`PhaseDelivery`): aceptación del cliente de una **Fase** terminada; deja cobrable su **Hito**. nuevo
>
> **Criterios de aceptación:**
>
> - Reintentar no crea dos cobros.
> - Revertir quita el cobro en borrador que se había creado; uno ya confirmado no se toca y bloquea.
> - Una épica que no viene de una fase cotizada también se puede entregar; no genera cobro.
> - Una historia nueva en una fase entregada queda fuera de alcance o se rechaza: el spec elige lo que ya hace el código con el alcance.
> - Una fase sin historias no se puede entregar.
>
> **Escenarios:** ninguno.
>
> **Fuera de esta rebanada:** que el cliente apruebe la entrega desde un enlace.
>
> **Habilita:** https://trello.com/c/56GsornF (frontend). **Decisiones pendientes del owner:** ninguna.

Necesidad: https://trello.com/c/l0pZYDbq
Evidencia: ninguna

Los criterios, con número para citarlos: (CA-1) reintentar; (CA-2) revertir; (CA-3) épica sin fase cotizada; (CA-4) historia nueva en una fase
entregada; (CA-5) fase sin historias.

Atajos aprobados por el owner: ninguno.

Decisión del owner (2026-12-25): en esta tarjeta no se corre integración, ni la filtrada. Se cierra con build, unitarias de los módulos tocados,
`ArchitectureTests` y `.\scripts\test-feature.ps1 -DryRun`. Las de integración se escriben y compilan; corren en <https://trello.com/c/lAJvDrRN>.

## 2. Diseño

**Entrega de fase** (`PhaseDelivery`): aceptación del cliente de una **Fase** terminada; deja cobrable su **Hito**. nuevo. Ya están en
`docs/glosario.md` **Épica** (`ProjectEpic`), **Fase**, **Hito**, **Cobro** (`ProjectCharge`) y **Fuera del alcance cotizado** (`OutOfScope`).

### 2.1 Lo verificado en el código

- **El cobro de un hito nunca es un borrador.** `ProjectCharge.Mark` lo crea en `Confirmed`, a mano y en el proceso por fecha de la 640. `Draft` es sólo
  de los cobros por horas (`Executed` y `OutOfScope`): vale 0, se calcula de horas reclamadas y hay uno por proyecto
  (`IX_project_charges_open_draft`). «Cobrable solo, como los de fecha» es, entonces, un cobro `Confirmed`.
- Un cobro de hito no se borra: se anula (`Voided`). Marcar a mano deja volver a cobrar uno anulado (`CanChargeAgain`); el proceso por fecha no.
- Anular un hito sin cobrarlo («este no se cobra») crea un cobro por `BornVoided`, con `VoidedAt` igual a `CreatedAt`. Es lo único que lo distingue
  de un cobro que se marcó y después se anuló.
- `ProjectsMilestoneDueWorker` sólo mira `Trigger == Date` (`ProjectDateMilestone.IsDue`): nunca toca un hito `PhaseDelivery`.
- El plan sale de `ProjectBillingPlanReader.ReadAsync`, que ya le une los hitos de las fases opcionales agregadas (`ProjectAddedMilestone`), sólo en
  cobro fijo. En `Executed` la cotización admite a lo sumo un hito, el de `Approval`.
- El id de un hito se puede repetir dentro de un plan: uno del líder puede traer el id de una fase opcional aceptada. Marcar y facturar toman el primero.
- Un proyecto en blanco no tiene plan, y sus historias nacen con `OutOfScope = false`. En uno cotizado toda historia agregada nace fuera del alcance.
- No hay ruta ni método que borre una épica. Toda escritura de historias y épicas sube `Project.Version`, que es el token de concurrencia.
- `ProjectPhaseStatus` tiene un solo consumidor, `ProjectProfitabilityCalculator`; de ahí sale por nombre en `GET …/profitability`.
- `ProjectEpicDto` se construye en un solo sitio, `ProjectBoardComposer.EpicOf`.
- Nadie fuera de Projects lee `projects.project_epics`. `ProjectsTenantDataPurger` borra la fila entera.

### 2.2 El dato

Cinco columnas nulas en `projects.project_epics`, sin tabla nueva: hay una sola entrega vigente por épica y la fila ya la garantiza.

| Columna | Tipo |
| --- | --- |
| `delivery_accepted_on` | `date` |
| `delivery_accepted_by_name` | `varchar(200)` |
| `delivery_note` | `varchar(2000)` |
| `delivery_recorded_by_member_id` | `uuid` |
| `delivery_recorded_at` | `timestamptz` |

**Migración `AddEpicDelivery`:** su `Up` son cinco `AddColumn` nulas, sin valor por defecto, índice, `CHECK` ni SQL. **No borra ni pisa datos.** El
`Down` quita las columnas. Es aditiva y se despliega sin corte: un pod viejo no conoce las columnas y EF sólo escribe las que cambió.

**Cruce con la 788** (`feat/project-schedule-baseline-788`, migración `20261225145416_AddScheduleBaseline`). Las dos cambian
`ProjectsDbContextModelSnapshot.cs`. Si la 788 se mergea antes: se trae `develop`, se borran los dos archivos de `AddEpicDelivery`, se deja el snapshot
de `develop` y se genera otra vez la migración, con fecha posterior. No se resuelve el snapshot a mano. Si ésta se mergea antes, lo hace la 788. También
coinciden `Project.cs`, `ProjectsErrorCodes.cs`, `ProjectsDbContext.cs`, `ProjectsUserReferenceProbe.cs` (el conteo de columnas del comentario) y
`ProjectsMigrationTests.cs`: son agregados que conviven.
**Cruce con la 798:** sólo `ValidationErrorKeys.snapshot.txt`, en líneas distintas.

### 2.3 Domain

- `P.Domain/PhaseDelivery.cs`, nuevo:
  `public sealed record PhaseDelivery(DateOnly AcceptedOn, string AcceptedByName, string? Note, Guid? RecordedByMemberId, DateTimeOffset RecordedAt)`, con
  `AcceptedByNameMaxLength = 200` y `NoteMaxLength = 2000`.
- `ProjectEpic`: cinco propiedades con `private set` (`DeliveryAcceptedOn`, `DeliveryAcceptedByName`, `DeliveryNote`, `DeliveryRecordedByMemberId`,
  `DeliveryRecordedAt`); `PhaseDelivery? Delivery`, calculada, e `IsDelivered`, las dos con su `Ignore`; `internal void Deliver(PhaseDelivery)` e
  `internal void RevertDelivery()`.
- `Project`, después de `RenameEpic`:

```csharp
public bool CanDeliverEpic(ProjectEpic epic);
public void DeliverEpic(Guid epicId, DateOnly acceptedOn, string acceptedByName, string? note, Guid? actorMemberId, DateOnly today, DateTimeOffset now);
public bool RevertEpicDelivery(Guid epicId, DateTimeOffset now);
```

**`DeliverEpic`** falla antes de tocar nada, en este orden: `EnsureNotPaused`; ya entregada, `InvalidOperationException` (la red: el 409 lo da antes el
handler, como `AddOptionalPhase`); 422 `projects.epic.stories_open`, sin mapa `errors`; fecha posterior a `today`, 422 `validation.failed` en
`AcceptedOn`, con «La fecha de la entrega no puede ser posterior a hoy.». Recorta nombre y nota (vacía queda `null`) y llama a `Touch` una vez. No deja
actividad: esa tabla es de las historias.

**Corregido por la 832** ([`2026-12-27-phase-delivery-moved-stories-832-design.md`](2026-12-27-phase-delivery-moved-stories-832-design.md)): en una fase cotizada cuentan además las cotizadas que nacieron en ella, estén donde estén.

**Qué historias cuentan.** Las de la épica dentro del alcance. Si no tiene ninguna dentro: una fase de la cotización (`SourcePhaseId`, también una
opcional agregada) no se entrega, porque entregarla cobra su hito sin nada de lo cotizado; en una épica creada en el proyecto (`SourcePhaseId` nulo)
cuentan todas las suyas. Regla corregida y aprobada por el owner el 2026-12-26:

| Épica | ¿Se entrega? |
| --- | --- |
| Sin historias | No (CA-5): `stories_open`, con el mensaje «The epic has no stories to deliver.» |
| Alguna dentro del alcance sin hacer | No |
| Todas las de dentro hechas y una de fuera abierta | Sí: la de fuera no la frena, como en la rentabilidad |
| Fase cotizada sin ninguna dentro del alcance, aunque las de fuera estén hechas | No: cobraría el hito sin nada de lo cotizado. «The quoted phase has no quoted stories to deliver.» |
| Épica creada en el proyecto, todas fuera del alcance, alguna abierta | No: se daría por aceptado algo sin terminar |
| Épica creada en el proyecto, todas fuera del alcance y hechas | Sí (CA-3): es la épica creada en un proyecto cotizado |
| De un proyecto en blanco, todas hechas | Sí (CA-3) |

**`RevertEpicDelivery`**: `EnsureNotPaused`; sin entrega devuelve `false` sin tocar nada; con entrega borra las cinco propiedades, `Touch` y `true`.

**Corregido por la 832** ([`2026-12-27-phase-delivery-moved-stories-832-design.md`](2026-12-27-phase-delivery-moved-stories-832-design.md)): una historia que nació en la fase y está hecha puede volver a ella.

**Después de entregar:**

| Cambio | Qué pasa |
| --- | --- |
| Crear una historia en ella, proyecto cotizado | Se admite: nace fuera del alcance, como hoy (CA-4) |
| Crear una historia en ella, proyecto en blanco | 422 `projects.epic.already_delivered` en `epicId`: ahí nacería dentro (CA-4) |
| Pasar a ella con `PUT` una historia dentro del alcance | El mismo 422 |
| Pasar a ella una de fuera del alcance | Se admite |
| Guardar una historia que ya estaba en ella | Se admite: la regla sólo mira la entrada |
| Devolver una historia de Hecho, sacarla o borrarla | Se admite, con las reglas de hoy. La entrega sigue: es lo que el cliente aceptó. Deshacerla es revertir |
| Renombrar la épica, registrar tiempo, cambiar fechas | Como hoy |
| Borrar la épica | No existe |

La regla de entrada vive en `Project.EnsureEpicAcceptsStory(Guid? epicId, bool outOfScope)`, privada. La llaman `AddStory` y `EditStory` (sólo si cambia
la épica), justo después de comprobar que la épica existe y antes de tocar nada. Es 422 y no 409 porque es del agregado, marca un campo y las dos rutas
ya declaran 422, como `StoryEpicNotFound`.

**`ProjectCharge.CanChargeOnDelivery`**: `CanChargeAgain && !WasBornVoided`, con su `Ignore`. `ProjectCharge.WasBornVoided` (`VoidedAt == CreatedAt`) dice que el hito se anuló sin haberse cobrado. Verdadera en un cobro que se marcó y después se
anuló; falsa en uno vivo y en el que nació anulado.

**Códigos nuevos,** los del contrato: `EpicStoriesOpen`, `EpicAlreadyDelivered` y `EpicDeliveryCharged` en `ProjectsErrorCodes`.
`projects.epic.not_found` ya existe (`ProjectsNotFound.Epic`).

**Rentabilidad.** `ProjectPhaseStatus` gana `Delivered`, al final. Una épica con entrega es `Delivered` aunque después se reabra una historia, y la regla
del margen pasa a «`Done` o `Delivered`, con valor y sin minutos sin costo». La fila suelta no tiene épica y nunca es `Delivered`. Los números no cambian.

### 2.4 El cobro al entregar

**Se crea en la misma transacción que la entrega,** no en un proceso: la 640 usa uno porque nadie hace nada el día de la fecha; acá hay una persona. El
cobro nace `Confirmed`, con los montos congelados del plan, como al marcar a mano.

`P.Application/ProjectEpicDelivery.cs` trae `internal static class ProjectPhaseMilestones` con
`IReadOnlyList<ProjectsBillingMilestone> Of(ProjectsBillingPlan plan, Guid phaseId)`: quita los ids repetidos dejando el primero **del plan entero**, como
marcar, y **después** filtra `Trigger == PhaseDelivery && PhaseId == phaseId`. Una épica sin `SourcePhaseId` no lee el plan.

| Caso | Resultado |
| --- | --- |
| Un hito de la fase | Un cobro |
| Varios hitos de la misma fase | Un cobro por cada uno, todos o ninguno |
| Fase opcional agregada | El de su `ProjectAddedMilestone`: ya viene en el plan |
| Por lo ejecutado o en blanco | Ninguno: no hay hito de entrega |
| Fase cotizada sin hito | Ninguno |
| Un hito `PhaseDelivery` sin fase (dato viejo) | Ninguno: se marca a mano, como hoy |
| Anticipo pendiente | No frena la entrega ni el cobro: sólo bloquea entrar a «En progreso» |
| Ya cobrado a mano (`Confirmed`, `Invoiced` o `Paid`) | No crea otro |
| Cobro marcado y después anulado | Crea otro |
| Hito anulado sin cobrarlo | No crea: alguien decidió no cobrarlo. A mano se puede volver a marcar |

**Por qué un cobro anulado sí se vuelve a crear,** al revés que en la 640: para corregir una entrega registrada por error hay que anular su cobro y
revertir (§2.5). Con la regla de la 640, la entrega buena, semanas después, no cobraría nada y sin aviso. Entregar es un acto de una persona, no un
proceso que insiste cada 15 minutos.

**`ProjectChargeWriter` gana dos métodos internos:**

```csharp
internal Task SaveDeliveryAsync(
    Guid tenantId, Project project, IReadOnlyList<ProjectChargeTarget> targets, DateOnly acceptedOn, Guid? memberId, DateTimeOffset now, CancellationToken cancellationToken);
internal Task SaveDeliveryRevertAsync(
    Guid tenantId, Guid projectId, IReadOnlyCollection<Guid> milestoneIds, Action revert, CancellationToken cancellationToken);
```

`SaveDeliveryAsync`, sin hitos, sólo guarda. Con hitos:

1. Abre la transacción y toma `numbers.LockAsync` (no gasta número).
2. **Ya con el candado**, lee el más reciente de cada hito (`FindLatestOfMilestoneAsync`) y se queda con los que no tienen cobro o tienen uno con
   `CanChargeOnDelivery`.
3. Por cada uno, en el orden del plan: `NextAsync`; `ProjectCharge.Mark` con `memberId` y `TaxedBases`; `TakeMilestoneOrderAsync`;
   `GenerateIfRequiredAsync` (la prefactura, a nombre de la persona); `charges.Add`; auditoría `projects.charge.created` con los campos de siempre; y
   `PublishMilestoneDue` con `dueOn = acceptedOn`.
4. Un solo `SaveChangesAsync`, que guarda también la entrega, y commit.

El orden de candados es el del módulo: contador de cobros, contador de prefacturas y filas.

**El aviso.** Quien entrega tiene `projects.manage` y puede no cobrar; quien cobra se tiene que enterar. Se reutiliza `projects.milestone.due.v1`, que ya
avisa a quienes tienen `projects.billing.manage`, con la clave del cobro y sin montos. La campana dice «El hito «X» del proyecto «Y» está listo para
cobrar · Fecha del hito: …», que es cierto con la fecha de aceptación. No cambia Notifications ni el nombre del evento.

### 2.5 Revertir

Como el cobro del hito nace `Confirmed`, **no hay un borrador que quitar**. Vale la otra mitad del CA-2 y el 409 del contrato: con un cobro vivo, no se
toca y bloquea. Quien quiera revertir anula primero el cobro en «Cobros», con `projects.billing.manage` y su motivo, y después revierte.

- Bloquea **cualquier** cobro no anulado de un hito de esa fase, también el marcado a mano antes de entregar. Por eso no se guarda cuál cobro creó la
  entrega: revertir no borra ni anula ninguno.
- Un cobro anulado no bloquea.
- `SaveDeliveryRevertAsync`, sin hitos, llama a `revert` y guarda. Con hitos: transacción, `LockAsync`, `ListLiveMilestonesAsync`; si hay alguno,
  `ResourceConflictException` `projects.epic.delivery_charged` sin haber tocado nada; si no, `revert`, un `SaveChangesAsync` y commit.
- Revertir borra fecha, nombre y nota. Queda en la auditoría quién y cuándo.

`IProjectChargeRepository` gana `Task<IReadOnlySet<Guid>> ListLiveMilestonesAsync(Guid tenantId, Guid projectId, IReadOnlyCollection<Guid> milestoneIds,
CancellationToken cancellationToken)`: sin seguimiento, los de esos hitos con un cobro que no está `Voided`.

### 2.6 Las rutas

| Ruta | Éxito | Declara |
| --- | --- | --- |
| `POST …/projects/{id}/epics/{epicId}/delivery` | 200 con el tablero | 200, 403, 404, 409, 412, 422, 428 |
| `DELETE …/projects/{id}/epics/{epicId}/delivery`, sin cuerpo | 200 con el tablero | las mismas |

Las dos con la política `projects.manage`, que ya existe, `If-Match` con la versión del tablero y sin `ETag`, como pausar.

```json
{ "acceptedOn": "2026-12-22", "acceptedByName": "Marta Ruiz", "note": "Acta firmada" }
```

Orden de errores del `POST`:

1. 403 sin `projects.manage`, y 428 sin `If-Match` (endpoint).
2. 403 `authorization.denied` si la ruta es de otra empresa (nunca 404), o `tenancy.module_not_enabled`.
3. 422 `validation.failed`: `acceptedOn` ausente; `acceptedByName` vacío, de más de 200 o con el carácter NUL; `note` de más de 2000 o con NUL.
4. 404 `projects.project.not_found` y 404 `projects.epic.not_found`.
5. 412 `concurrency.conflict` y 422 `projects.project.paused` (`ProjectBoardWriteGate`).
6. 409 `projects.epic.already_delivered`.
7. 422 `projects.epic.stories_open` y después 422 `validation.failed` en `acceptedOn` por fecha futura.

El `DELETE`: 1, 2, 4, 5 y 409 `projects.epic.delivery_charged`. Sin entrega responde 200 con la misma versión, sin auditar ni guardar, como quitar un pago
que no existe.

«Hoy» es `ITenantClock.GetAsync(...).Today`, el de la zona de la empresa, como en el pago: a las 22:00 en Bogotá ya es mañana en UTC. Si el plan de la
cotización falta o no se puede leer, el `POST` lanza y no guarda nada.

**Application**, en `ProjectEpicDelivery.cs`: `RecordEpicDeliveryRequest(DateOnly? AcceptedOn, string? AcceptedByName, string? Note)`;
`RecordEpicDeliveryValidator`; `RecordEpicDeliveryCommand(Guid TenantId, Guid ProjectId, Guid EpicId, long ExpectedVersion, RecordEpicDeliveryRequest Request)`
y su handler; `RevertEpicDeliveryCommand(Guid TenantId, Guid ProjectId, Guid EpicId, long ExpectedVersion)` y el suyo. Los dos responden `ProjectBoardDto`.
Textos: «Elige la fecha de la entrega.», «Escribe quién aceptó la entrega.», «El nombre admite hasta 200 caracteres.», «La nota admite hasta 2000
caracteres.» y, con `WithoutNullCharacter`, «… tiene un carácter no permitido.».

**Snapshot de `ArchitectureTests`.** El validador agrega tres líneas a `ValidationErrorKeys.snapshot.txt`, entre `ProjectEpicWriteValidator` y
`RemoveProjectChargeInvoiceValidator`. No cambia ninguna otra:

```
Modules.Projects.Application.RecordEpicDeliveryValidator | . | acceptedByName
Modules.Projects.Application.RecordEpicDeliveryValidator | . | acceptedOn
Modules.Projects.Application.RecordEpicDeliveryValidator | . | note
```

**Auditoría,** en el mismo `SaveChanges` y por `IProjectsAuditPublisher`, sobre el recurso `epic`: `projects.epic.delivery_recorded` y
`projects.epic.delivery_reverted`, con `["acceptedOn", "acceptedByName", "note"]`. Nombres de campos, nunca valores.

**Quién registró.** `ProjectsCaller.FindAsync`: sin membresía activa se puede entregar y queda `null`, como al pausar y al cobrar. El id entra a
`ProjectsUserReferenceProbe`, que retiene al usuario.

### 2.7 El tablero

- `ProjectEpicDto` gana al final `ProjectEpicDeliveryDto? Delivery` e `IReadOnlyList<string> AllowedActions`.
- `ProjectEpicDeliveryDto(DateOnly AcceptedOn, string AcceptedByName, string? Note, string? RecordedByName)`. `RecordedByName` es `null` si registró
  alguien sin membresía, y «Sin nombre» si la membresía ya no tiene. Una suspendida o quitada conserva su nombre: `FindNamesAsync` lo da en cualquier
  estado. Va en la **misma** llamada de nombres del tablero.
- `ProjectBoardAction` gana `RecordDelivery` y `RevertDelivery`, después de `RenameEpic`. `ProjectBoardActions.ForEpic(IExecutionContext, ProjectStatus,
  bool canDeliver, bool canRevert) : IReadOnlyList<string>` las ofrece con `projects.manage`; con el proyecto pausado, `[]`. No van en `allowedActions` del
  tablero.
- `RecordDelivery` sale si `Project.CanDeliverEpic`. `RevertDelivery`, si está entregada y ningún hito suyo tiene un cobro vivo: no se ofrece algo que
  respondería 409, como `RemovePayment` de un anticipo en uso.
- `ProjectBoardComposer` recibe `IProjectChargeRepository`. Hace **una** consulta de hitos vivos para todo el tablero, y sólo con `projects.manage`, el
  proyecto activo y alguna épica entregada con hito. El plan ya lo leía.
- El tablero sigue sin dinero. El motivo de cada campo va en el DTO.

### 2.8 Concurrencia e idempotencia

| Carrera | Qué pasa |
| --- | --- |
| Reintentar el `POST` con la misma versión | 412; no hay segundo cobro (CA-1) |
| Reintentar con la versión nueva | 409 `already_delivered` (CA-1) |
| Dos `POST` a la vez | El segundo espera el candado o choca al guardar: 412 por `projects.version`, y sus cobros se deshacen con la transacción |
| `POST` y marcar el hito a mano | El candado los pone en fila. Primero la mano: la entrega ve el cobro y no crea otro. Primero la entrega: la mano recibe 409 `projects.charge.milestone_already_charged` |
| `POST` y el proceso de los hitos por fecha | Nunca es el mismo hito; sólo comparten el contador, y uno espera al otro |
| `POST` y devolver una historia de Hecho | Las dos suben la versión: la segunda es 412 |
| `DELETE` y marcar a mano | En fila: si la mano gana, 409 `delivery_charged`; si gana revertir, la mano marca, como hoy en cualquier hito |
| `DELETE` y anular el cobro | Si revertir lo lee vivo, 409 y se reintenta. Anulado es final |

El cobro que «se confirma» en paralelo no existe: el de un hito nace confirmado. La red sigue siendo `IX_project_charges_live_milestone`.

### 2.9 Decisiones tomadas

- Decisión tomada: el cobro del hito nace `Confirmed` y revertir exige anularlo antes; alternativa: crear el cobro del hito en `Draft`; se deshace con: un commit que cambie `SaveDeliveryAsync` y `SaveDeliveryRevertAsync`.
- Decisión tomada: el cobro se crea en la transacción de la entrega; alternativa: que lo cree `ProjectsMilestoneDueWorker`; se deshace con: un commit que mueva la creación al proceso.
- Decisión tomada: entregar vuelve a cobrar un hito cuyo cobro se anuló, pero no uno anulado sin cobrarlo; alternativa: la regla de la 640, que no toca ninguno anulado; se deshace con: quitar `CanChargeOnDelivery`.
- Decisión tomada: una épica creada en el proyecto sin historias dentro del alcance se entrega con todas las suyas hechas; alternativa: no mirar las de fuera; se deshace con: cambiar la selección en `CanDeliverEpic`.
- Decisión del owner (2026-12-26): una fase cotizada exige al menos una historia dentro del alcance; alternativa: entregarla con las de fuera hechas, que cobraba el hito sin nada de lo cotizado; se deshace con: quitar la condición de `SourcePhaseId` en `StoriesBlockingDelivery`, de donde sale `CanDeliverEpic`.
- Decisión tomada: una historia dentro del alcance no entra a una fase entregada (422 en `epicId`); alternativa: marcarla fuera del alcance en un proyecto en blanco; se deshace con: quitar `EnsureEpicAcceptsStory`.
- Decisión tomada: devolver, sacar o borrar una historia no deshace la entrega; alternativa: bloquear esos cambios; se deshace con: una regla en `MoveStory`, `EditStory` y `RemoveStory`.
- Decisión tomada: se avisa con el evento `projects.milestone.due.v1`; alternativa: no avisar; se deshace con: quitar la llamada a `PublishMilestoneDue`.
- Decisión tomada: `RevertDelivery` no se ofrece con un cobro vivo; alternativa: ofrecerla siempre y responder 409; se deshace con: quitar la consulta del tablero.
- Decisión tomada: el `POST` responde 200; alternativa: 201 como al crear una épica; se deshace con: cambiar el resultado de la ruta.
- Decisión tomada: revertir sin entrega responde 200 sin cambios; alternativa: un código de error nuevo; se deshace con: un commit en el handler.

### 2.10 Desviaciones del contrato

Ninguna frena el merge. Van en el comentario de cierre.

| Desviación o precisión | Motivo |
| --- | --- |
| **El CA-2 no quita ningún cobro.** Con cobro vivo siempre es 409; se anula a mano y después se revierte | El cobro de un hito nunca es borrador en el código, y el contrato prohíbe tocar el confirmado |
| Una épica sin historias responde `projects.epic.stories_open` | El contrato no trae otro código |
| En una épica creada en el proyecto, con todas las historias fuera del alcance, sí cuentan las de fuera | Sin eso se entregaría una épica sin nada hecho |
| Una fase cotizada sin historias dentro del alcance responde `projects.epic.stories_open` | El contrato no trae otro código; sin la regla se cobraba el hito sin nada de lo cotizado |
| Fecha futura: 422 `validation.failed` en `acceptedOn` | El contrato no trae código; es el del pago |
| `POST /stories` y `PUT /stories/{storyId}` responden 422 `projects.epic.already_delivered` en `epicId` | Es la mitad «se rechaza» del CA-4 |
| `recordedByName` puede ser `null` | Se puede registrar sin membresía activa |
| El `DELETE` pide `If-Match`, responde el tablero y también da `projects.project.paused` | Es lo que hace toda escritura del tablero |
| Entregar avisa en la campana | «Como los de fecha» incluye el aviso de la 641 |

### 2.11 Alternativas descartadas

- **El camino corto:** que la pantalla llame a la entrega y después a `POST …/milestones/{id}/charge`. Son dos transacciones, y quien entrega puede no
  tener `projects.billing.manage`.
- **Cobro del hito en `Draft`.** Chocaría con el único borrador abierto por proyecto, valdría 0 y su confirmación pide horas: otro ciclo de vida.
- **Anular el cobro al revertir.** El contrato dice que uno confirmado no se toca, y sería anular dinero sin el permiso de cobros.
- **Guardar en el cobro que lo creó la entrega.** Sin borrador que quitar, nadie lo leería.
- **Una tabla de entregas con historial.** Hay una vigente por épica; el historial es la auditoría.
- **Un estado guardado en la épica,** o «Entregada» como columna del tablero. Se deduce de la fecha.
- **Llamar a `CreateUnderNumberLockAsync` una vez por hito.** Cada llamada abre su transacción: podría quedar la entrega sin uno de sus cobros.

## 3. Código a imitar

| Pieza | Archivo que ya lo hace |
| --- | --- |
| Columnas en el agregado y objeto calculado | `P.Domain/Project.cs` (`PausedAt`) y `P.Domain/ProjectPreInvoice.cs` (`BillingAccount`) |
| `Project.DeliverEpic` y `RevertEpicDelivery` | `P.Domain/Project.cs`, `AddOptionalPhase` y `RenameEpic` |
| Fecha futura en el agregado | `P.Domain/ProjectCharge.cs`, `SetPayment` |
| `EnsureEpicAcceptsStory` | `P.Domain/Project.cs`, el 422 `StoryEpicNotFound` de `AddStory` y `EditStory` |
| `CanChargeOnDelivery` | `P.Domain/ProjectCharge.cs`, `CanChargeAgain` |
| Handler con 409 y tablero de respuesta | `P.Application/ProjectOptionalPhases.cs`, `AddProjectOptionalPhaseHandler` |
| Validador | `P.Application/ProjectChargeInvoicePayment.cs`, `SetProjectChargePaymentValidator` |
| `SaveDeliveryAsync` | `P.Application/ProjectCharges.cs`, `MarkAsync` y `ChargeDueMilestoneAsync` |
| Candado sin gastar número | `P.Application/ClientPurchaseOrderWriter.cs`, `LockAndReadAsync` |
| `ListLiveMilestonesAsync` | `P.Infrastructure/Persistence/ProjectChargeRepository.cs`, `ListTouchedMilestonesAsync` |
| `ForEpic` | `P.Application/ProjectStories.cs`, `ForSchedule` |
| Rutas | `P.Api/ProjectsEndpoints.cs`, `RenameEpicAsync` y `AddOptionalPhaseAsync` |
| Migración y su prueba | `P.Infrastructure/Persistence/Migrations/20261220015429_AddProjectPause.cs`; `T.IntegrationTests/ProjectsMigrationTests.cs`, `TheStoryStartDateUpOnlyAddsANullableColumn` |
| Pruebas de los handlers y del escritor | `T.UnitTests/AddProjectOptionalPhaseHandlerTests.cs` y `ProjectChargesHandlerTests.cs` (`Writer`, `SeedPlan`) |
| Pruebas HTTP | `T.IntegrationTests/ProjectOptionalPhaseMilestoneApiTests.cs` y `ProjectEpicsApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: TDD con RED y GREEN literales; no inventar; el `Up` nunca borra datos.
- `CLAUDE.md`, «Convenciones del backend»: backend for frontend con el motivo en el DTO; 403 y nunca 404 entre empresas; validador para texto libre;
  auditoría y outbox en la misma transacción.
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición; rutas absolutas del worktree.
- `CLAUDE.md`, «Verificación», excepción de las tarjetas de Proyectos; «Ejecución de planes: por bloques».
- `.claude/rules/projects.md`: el dinero sale sólo por `ProjectBillingPlanReader` y de lo congelado; el cobro del hito se lee después del candado; las
  acciones salen de las propiedades `Can…`, con su `Ignore`; la rentabilidad se calcula en un solo sitio; el aviso no lleva montos; «hoy» es el de la
  empresa; el tablero no muestra dinero.
- `.claude/rules/build-y-despliegue.md`: expand/contract, y la migración se genera con el factory de diseño.
- `.claude/rules/pruebas-y-entorno-local.md`: lo nuevo va en unitarias.
- `.claude/rules/sql-entre-modulos.md`: no aplica; nadie lee `project_epics` por SQL y no se renombra nada.
- `docs/glosario.md`: lo actualiza quien cierra la rama.

## 5. Archivos

**Crear en `src`**

- `P.Domain/PhaseDelivery.cs`: la entrega y sus topes.
- `P.Application/ProjectEpicDelivery.cs`: cuerpo, validador, los dos comandos con su handler y `ProjectPhaseMilestones`.
- `P.Infrastructure/Persistence/Migrations/<fecha>_AddEpicDelivery.cs` y su `.Designer.cs`: generados.

**Modificar en `src`**

- `P.Domain/ProjectEpic.cs`: las cinco propiedades, `Delivery`, `IsDelivered` y sus dos métodos internos.
- `P.Domain/Project.cs`: `CanDeliverEpic`, `DeliverEpic`, `RevertEpicDelivery`, `EnsureEpicAcceptsStory` y sus dos llamadas.
- `P.Domain/ProjectCharge.cs`: `CanChargeOnDelivery`.
- `P.Domain/ProjectProfitability.cs`: `Delivered`, `StatusOf`, el margen y los comentarios que hablan de «Entregada».
- `P.Domain/ProjectsErrorCodes.cs`: los tres códigos.
- `P.Application/ProjectCharges.cs`: `SaveDeliveryAsync` y `SaveDeliveryRevertAsync`.
- `P.Application/ProjectsPorts.cs`: `ListLiveMilestonesAsync`.
- `P.Application/ProjectBoardDtos.cs`: `ProjectEpicDeliveryDto` y los dos campos de `ProjectEpicDto`.
- `P.Application/ProjectReads.cs`: el compositor del tablero.
- `P.Application/ProjectStories.cs`: las dos acciones y `ForEpic`.
- `P.Application/ProjectsAuditActions.cs`: las dos acciones de auditoría.
- `P.Application/ProjectsEventNames.cs` e `IProjectChargeEventPublisher.cs`: el comentario de `MilestoneDue`; `dueOn` también es la fecha de aceptación.
- `P.Application/ProjectProfitability.cs`: el comentario del estado, si nombra los tres valores.
- `P.Infrastructure/Persistence/ProjectsDbContext.cs`: `ConfigureEpic` y los `Ignore`.
- `P.Infrastructure/Persistence/ProjectChargeRepository.cs`: `ListLiveMilestonesAsync`.
- `P.Infrastructure/Persistence/ProjectsUserReferenceProbe.cs`: la columna nueva y el conteo del comentario.
- `P.Infrastructure/Persistence/Migrations/ProjectsDbContextModelSnapshot.cs`: generado.
- `P.Api/ProjectsEndpoints.cs`: las dos rutas.
- `src/Bootstrapper/Registration/ProjectsRegistration.cs`: los dos handlers.
- Sólo comentario: `P.Application/ClientPurchaseOrderWriter.cs` y, en Notifications, `IProjectBillingNoticeRecipients.cs`, `ProjectMilestoneEvents.cs` e
  `InAppNotificationKind.cs`: el hito también queda cobrable al entregar la fase.

**Crear en pruebas**

- `T.UnitTests/ProjectEpicDeliveryTests.cs`: el agregado.
- `T.UnitTests/ProjectPhaseMilestonesTests.cs`: qué hitos son de una fase.
- `T.UnitTests/RecordEpicDeliveryValidatorTests.cs`.
- `T.UnitTests/ProjectEpicDeliveryHandlerTests.cs`: los dos handlers con sus cobros.
- `T.IntegrationTests/ProjectEpicDeliveryApiTests.cs`: por HTTP y las carreras. Se escribe y compila; no se corre acá.

**Modificar en pruebas**

- `T.UnitTests/ProjectsTestDoubles.cs`: `ListLiveMilestonesAsync` y su contador en `FakeProjectChargeRepository`; los hitos avisados en
  `FakeProjectChargeEventPublisher`; el parámetro de cobros en `TestBoardComposer`.
- `T.UnitTests/ProjectAdvanceHandlerTests.cs` y `ProjectReadsHandlerTests.cs`: el constructor del compositor y los casos del tablero.
- `T.UnitTests/ProjectChargeTests.cs`: `CanChargeOnDelivery`.
- `T.UnitTests/ProjectProfitabilityCalculatorTests.cs`: `Delivered`.
- `T.UnitTests/ProjectsRoutesTests.cs`: las dos rutas.
- `T.IntegrationTests/ProjectsMigrationTests.cs`, `ProjectPersistenceTests.cs`, `ProjectChargePersistenceTests.cs` y `ProjectsUserReferenceProbeTests.cs`.
- `T.IntegrationTests/ProjectsAccessApiTests.cs`: las dos rutas en otra empresa y con el módulo apagado.
- `T.IntegrationTests/ProjectPauseApiTests.cs`: las dos rutas en `EveryEpicAndPhaseWriteOnAPausedProjectIs422Paused`.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: las tres líneas de §2.6.

**Documentos**

- `README.md`: las dos rutas en la tabla de épicas, sus errores y la migración; el 422 nuevo de las historias; `Delivered` en la rentabilidad; y, en el § de la
  640, que el hito de entrega se cobra al entregar.
- `.claude/rules/projects.md`: una viñeta.

`docs/estado.md` y `docs/glosario.md` no se tocan en la rama.

## 6. Pasos

Cada paso deja su commit, con RED y GREEN literales. Si el fallo esperado es de compilación, el RED es la salida del build. Filtro:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>"`. Los esperados son literales.

### Bloque A: el agregado y la base

1. **Entregar y revertir (CA-3, CA-5).** `ProjectEpicDeliveryTests`. Hoy es 2026-12-22.
   - `ADoneEpicIsDelivered`: fase de dos historias hechas, con `"  Marta Ruiz  "` y nota `"  Acta firmada  "` → `Delivery` con 2026-12-22, «Marta Ruiz», «Acta
     firmada», el miembro y la hora; la versión sube en 1; sin actividad. Nota `"   "` → `null`.
   - `WhichStoriesHoldTheDelivery`, teoría con las siete filas de la primera tabla de §2.3: afirma `CanDeliverEpic` y que `DeliverEpic` lanza
     `projects.epic.stories_open` cuando es `false`, sin tocar versión ni `Delivery`.
   - `AFutureDateIsRejected`: 2026-12-23 → `validation.failed` con la única clave `AcceptedOn`; con una historia abierta gana `stories_open`.
   - `APausedProjectNeitherDeliversNorReverts`: `projects.project.paused`.
   - `RevertingClearsTheDelivery`: `true`, `Delivery` nula, versión más 1; otra vez, `false` y misma versión; después se puede volver a entregar.

   Cambio: `PhaseDelivery`, `ProjectEpic`, `Project` y los códigos.

2. **Las historias de una fase entregada (CA-4).** Misma clase.
   - `ANewStoryInADeliveredPhaseIsOutOfScope`: cotizado → se crea, con `OutOfScope` `true`, y la épica sigue entregada.
   - `ABlankProjectRejectsANewStoryInADeliveredEpic`: `projects.epic.already_delivered` con la única clave `EpicId`; ni historia, ni versión, ni número gastado.
   - `AnInScopeStoryDoesNotMoveIntoADeliveredPhase`: el mismo error por `EditStory`, sin cambiar el título que venía en el mismo guardado; una de fuera del
     alcance sí entra; editar el título de una que ya estaba, también.
   - `LaterChangesKeepTheDelivery`: devolver una historia de `Done` a `InProgress`, sacarla y renombrar la épica → sigue entregada con los mismos datos.

   Cambio: `EnsureEpicAcceptsStory`.

3. **Qué cobro anulado se vuelve a cobrar.** `ProjectChargeTests.OnlyAChargeVoidedAfterBeingMarkedIsChargedOnDelivery`, teoría: `Confirmed`, `Invoiced` y `Paid` →
   `false`; marcado el 22 y anulado el 23 → `true`; `BornVoided` → `false`. La anulación usa otra hora: con la misma, los dos casos serían iguales.
   Cambio: `CanChargeOnDelivery`.

4. **La rentabilidad.** `ProjectProfitabilityCalculatorTests`:
   - `ADeliveredPhaseKeepsItsMargin`: los datos de `APhaseHasNoMarginUntilEveryStoryIsDone`, entregada → `Delivered` y 435.000; con una historia devuelta a
     `InProgress`, lo mismo.
   - `ADeliveredPhaseWithUncostedMinutesHasNoMargin`: `Delivered` y margen `null`.

   Las pruebas de hoy no cambian. Cambio: el enum, `StatusOf` y el margen.

5. **La base.** Se escriben y compilan; corren en <https://trello.com/c/lAJvDrRN>.
   - `ProjectsMigrationTests.TheEpicDeliveryUpOnlyAddsNullableColumns`: cinco `AddColumnOperation` en `projects.project_epics`, nulas y sin valor por defecto, con
     los nombres, tipos y largos de §2.2.
   - `ProjectPersistenceTests.TheDeliveryOfAnEpicRoundTrips`: guarda, relee, revierte y relee.
   - `ProjectsUserReferenceProbeTests.WhoRecordedADeliveryIsRetained`: calco de `WhoPausedAProjectIsRetained`.

   Cambio: `ConfigureEpic`, el probe y la migración. Si el modelo queda desfasado, va en un solo commit con el paso 1.

   ```powershell
   dotnet ef migrations add AddEpicDelivery --project src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext -o Persistence/Migrations
   ```

### Bloque B: los casos de uso y las rutas

6. **Los hitos de una fase.** `ProjectPhaseMilestonesTests`:
   - `OnlyTheDeliveryMilestonesOfThePhaseAreTaken`: un plan con `Approval`, `Closing`, `Date`, dos `PhaseDelivery` de la fase, uno de otra y uno sin fase → los dos, en
     el orden del plan.
   - `ARepeatedIdIsTheFirstOfThePlan`: un `PhaseDelivery` de la fase A con el id de la fase B, y el de B con ese mismo id → A da el suyo y B, ninguno.
   - `AnAddedOptionalPhaseBringsItsMilestone`: el plan de `ProjectAddedMilestonePlan.Merge` → el agregado.

7. **El tablero.** `ProjectReadsHandlerTests`:
   - `TheBoardCarriesTheDeliveryOfEachEpic`: una entregada con sus cuatro datos y otra con `null`; sin membresía, `RecordedByName` `null`; con una sin nombre, «Sin
     nombre».
   - `TheEpicActionsFollowTheirState`, teoría con `projects.manage`: hecha → `["RecordDelivery"]`; con una abierta → `[]`; entregada sin cobro → `["RevertDelivery"]`;
     con cobro `Confirmed` → `[]`; con el cobro anulado → `["RevertDelivery"]`; pausado → `[]`. Con sólo `projects.work` o `projects.read` → `[]`.
   - `TheLiveMilestonesAreAskedOnceAndOnlyWhenNeeded`: tres épicas entregadas con hito → una consulta; sin entregas, sin `projects.manage` o pausado → ninguna.
   - `TheBoardAsksTheSameNumberOfQueriesForAnySize` sigue en verde, con su constructor al día.

   Cambio: los DTO, `ForEpic`, el puerto y el compositor.

8. **El validador.** `RecordEpicDeliveryValidatorTests`: `{}` → `AcceptedOn` y `AcceptedByName`; `"   "` → `AcceptedByName`; 200 caracteres con espacios en los bordes
   pasan y 201 no; nota de 2000 pasa y 2001 no; nota `null` pasa; NUL en el nombre y en la nota → su campo. `ValidationErrorKeyTests.EveryValidatorRuleKeepsItsHttpKey` sale
   roja y nombra las tres líneas de §2.6, que se agregan en este commit.

9. **El `POST` (CA-1, CA-3).** `ProjectEpicDeliveryHandlerTests`, con el plan de `ProjectChargesHandlerTests` y la fase «Descubrimiento» hecha:
   - `DeliveringAPhaseChargesItsMilestone`: un cobro `Milestone` `Confirmed`, «Entrega de Descubrimiento», base 5.000.000 e IVA 950.000, con autor; auditoría
     `projects.charge.created` y `projects.epic.delivery_recorded`; un aviso con `dueOn` igual a la fecha de aceptación; un guardado y un commit; el tablero trae `delivery`.
   - `RetryingDoesNotChargeTwice`: con la versión vieja, 412; con la nueva, 409 `projects.epic.already_delivered`; sigue un cobro (CA-1).
   - `EveryMilestoneOfThePhaseIsCharged`: dos hitos → dos cobros con números seguidos y un solo guardado.
   - `WhatWasDoneToTheMilestoneBeforeDecides`, teoría: `Confirmed`, `Invoiced`, `Paid` → ninguno nuevo; anulado después de marcado → uno nuevo; anulado sin cobrar →
     ninguno. En todos la fase queda entregada.
   - `AnEpicWithoutAQuotedPhaseIsNotCharged`: en blanco y en un cotizado con sólo historias de fuera hechas → entregada, sin cobros, sin transacción y sin leer el plan en
     el handler (CA-3).
   - `AProjectBilledByHoursIsNotCharged`, y `AnUnpaidAdvanceDoesNotHoldTheDelivery`.
   - `TheDayIsTheOneOfTheCompany`: a las 2026-12-23T02:00Z en Bogotá, 2026-12-23 → `validation.failed` en `AcceptedOn`; 2026-12-22 pasa.
   - `TheErrorsComeInTheOrderOfTheContract`: sin `projects.manage`, y con el permiso en otra empresa → 403 `authorization.denied`; cuerpo vacío en un proyecto que no existe →
     `ValidationException`; proyecto y épica que no existen → sus 404; versión vieja y pausado → 412; pausado → `projects.project.paused`; entregada con una historia reabierta →
     409. En todos, 0 guardados, sin cobros ni auditoría.

   Cambio: el handler, `SaveDeliveryAsync` y su registro.

10. **El `DELETE` (CA-2).** Misma clase:
    - `RevertingWithoutAChargeClearsTheDelivery`: épica sin hito → `delivery` `null`, versión más 1 y una entrada `projects.epic.delivery_reverted`.
    - `ALiveChargeBlocksTheRevert`, teoría: el que creó la entrega, uno marcado a mano antes, uno facturado y uno pagado → 409 `projects.epic.delivery_charged`; el cobro
      conserva estado y versión, y la entrega sigue.
    - `AfterVoidingTheChargeItRevertsAndTheNextDeliveryChargesAgain`: entregar, anular, revertir y entregar → un cobro `Voided` y uno `Confirmed`.
    - `OneLiveMilestoneOfTwoBlocksTheRevert`.
    - `RevertingWhatIsNotDeliveredChangesNothing`: misma versión, 0 guardados y sin auditoría.
    - `TheRevertErrorsComeInOrder`: 403, 404, 404, 412 y `projects.project.paused`.

11. **Las rutas.** `ProjectsRoutesTests.TheDeliveryRoutesDeclareTheirPolicyAndTheirAnswers`: `POST` y `DELETE`, `projects.manage` y 200, 403, 404, 409, 412, 422 y 428.
    `CompositionRootTests` sale roja si falta un registro.

### Bloque C: HTTP, carreras y documentos

12. **La integración.** Acá la evidencia es que compila; corre en <https://trello.com/c/lAJvDrRN>. `ProjectEpicDeliveryApiTests`, sobre la siembra de cobro fijo:
    - `DeliveringAPhaseChargesItsMilestoneAndNotifies`: 200, el cobro en `GET …/billing`, una fila `projects.milestone.due.v1` en el outbox, y los nombres exactos de `delivery`.
    - `TheChargeIsBornWithItsPreInvoiceAndItsPurchaseOrder`.
    - `TwoDeliveriesAtOnceLeaveOneCharge`: 200 y 412 (o 409), un cobro y un evento.
    - `DeliveringAndMarkingByHandAtOnceLeaveOneCharge`: reteniendo la fila del contador, como `TwoClicksAtOnceLeaveOneCharge`.
    - `ALiveChargeBlocksTheRevertUntilItIsVoided`.
    - `AStoryIntoADeliveredEpicOfABlankProjectIs422OnEpicId`.
    - `TheHeadersAndTheBodyAreChecked`: 428, 412 y `errors.acceptedOn`, `errors.acceptedByName`, `errors.note`.
    - `ProjectChargePersistenceTests.OnlyTheMilestonesWithALiveChargeAreListed`: los cinco estados, otro proyecto y otra empresa.
    - `ProjectsAccessApiTests` y `ProjectPauseApiTests`: las dos rutas.

13. **Cierre,** en un commit `docs:`. README y la viñeta de `projects.md`, que dice: el cobro del hito nace `Confirmed` con la entrega, bajo el candado y en la misma transacción;
    revertir nunca anula un cobro; entregar vuelve a cobrar uno anulado, al revés que el proceso por fecha, pero no el que nació anulado; los hitos de una fase salen sólo de
    `ProjectPhaseMilestones.Of`; `Delivered` no se quita al reabrir una historia; y `EnsureEpicAcceptsStory` es la única regla de entrada.

    Después corren completos `Modules.Projects.UnitTests` y `ArchitectureTests`, y compilan `src/Api` y `Modules.Projects.IntegrationTests`. Quien cierra la rama corre
    `.\scripts\test-feature.ps1 -DryRun` leyendo sus avisos. **No se corre integración.**

| Criterio | Pasos |
| --- | --- |
| CA-1 | 9, 12 |
| CA-2 | 10, 12 |
| CA-3 | 1, 9 |
| CA-4 | 2, 12 |
| CA-5 | 1 |

## 7. Atajos prohibidos

- Crear el cobro en otra petición, en otra transacción o después del commit de la entrega.
- Leer el cobro del hito antes de `LockAsync`, o confiar sólo en el índice único.
- Reutilizar `ChargeDueMilestoneAsync` para la entrega: audita como el sistema y no vuelve a cobrar un anulado.
- Crear el cobro del hito en `Draft`, o anular o borrar un cobro al revertir.
- Leer `ProjectPricing.Milestones`, la tabla de hitos agregados o Cotizaciones directamente, en vez de `ProjectBillingPlanReader`.
- Filtrar por fase antes de quitar los ids repetidos, o comparar el disparador como texto.
- Comparar `Status` del cobro en el handler o en el compositor, en vez de `CanChargeOnDelivery` y `ListLiveMilestonesAsync`.
- Preguntar por los cobros épica por épica al armar el tablero.
- Repetir en el compositor o en el handler cuáles historias cuentan, en vez de `CanDeliverEpic`.
- Usar la fecha UTC o la de la máquina como «hoy».
- Atrapar el 412 o el 409 para responder 200 en el reintento.
- Meter la regla del margen o de `Delivered` en el DTO o en el handler de la rentabilidad.
- Poner montos en el aviso, en la auditoría o en el tablero.
- Editar a mano la migración o su snapshot, o rellenar entregas de proyectos viejos.
- Correr integración para tener un GREEN, o afirmar en una unitaria con dobles que el candado funciona.

## 8. Lo que queda al criterio del implementador

- Los nombres de los métodos privados y de los ayudantes de prueba.
- Si los dos handlers comparten un ayudante de carga (proyecto, épica, versión y pausa), como `ProjectPauseFlow`.
- Cómo se parte `SaveDeliveryAsync` por dentro, mientras conserve el orden de §2.4 y un solo guardado.
- Si los casos de orden de errores van en una teoría o en pruebas separadas, mientras no falte ninguno.
- Los mensajes en inglés de las excepciones y el texto de los comentarios, del README y de la viñeta, mientras digan lo de §2.

Risk: medio. La migración es aditiva y sin datos. Lo delicado es que registrar una entrega crea un cobro confirmado: lo cubren el candado, la versión del proyecto y los pasos 9 y
10, y la parte con base sólo corre en <https://trello.com/c/lAJvDrRN>. El cobro es interno: ni la prefactura ni la factura salen solas.
