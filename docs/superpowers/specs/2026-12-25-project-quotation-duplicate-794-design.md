# 794 - Cotización de proyecto: duplicar

Plan cerrado para implementar. Lo citado del código es de `develop` en `5477f6486`. Rama: `feat/project-quotation-duplicate-794`.

Rutas cortas: `Q.` = `src/Modules/Quotations/Modules.Quotations.`, `TU` = `tests/Modules/Quotations/Modules.Quotations.UnitTests`,
`TI` = `tests/Modules/Quotations/Modules.Quotations.IntegrationTests`.

Risk: bajo. Una ruta nueva que sólo inserta. No hay migración. Lo más delicado es mover el alta de la cotización de proyecto a un servicio
compartido sin cambiar lo que hace crear.

## 1. Qué y por qué

Pedido literal de la tarjeta (https://trello.com/c/FrbGkjHs):

> **Qué y por qué.** Muchas cotizaciones se parecen a una anterior. Hoy se parte de una plantilla de alcance o de cero; no se puede partir
> de una cotización que ya existe. Necesidad: https://trello.com/c/8WD1W2Sy. Rebanada 7 de 8.
>
> **Contrato** (propuesto; lo decidió el agente el 2026-12-25 con la autonomía que dio el owner):
> - `POST /api/v1/tenants/{tenantId}/projects/quotations/{id}/duplicate`, con el mismo permiso que crear una. Cuerpo
>   `{ clientRequestId, name, customerId }`; `name` y `customerId` opcionales: sin ellos se usan los del original. 201 con el detalle de la
>   nueva.
> - 404 si no existe; 422 en `customerId` si el cliente no existe o está inactivo; los demás errores, los de crear.
> - `allowedActions` gana `Duplicate`, en cualquier estado, también anulada.
>
> **Qué se copia:** encabezado, líder y estimador si siguen siendo elegibles, y el alcance con sus horas.
>
> **Qué no:** precio, plan de pagos, vista del cliente, enlace, tareas, comentarios, historial, fecha prometida ni vigencia.
>
> **Reglas:**
> - Nace en estimación, con número propio y versión 1.
> - El mismo `clientRequestId` devuelve la misma cotización: un doble clic no crea dos.
> - El historial de la nueva dice de cuál salió.
> - Un rol ya inactivo se copia con sus horas y se comporta como en una cotización vieja.
>
> **Términos:** ninguno.
>
> **Criterios de aceptación:**
> - Editar la copia no cambia el original.
> - Los ids de fases e ítems son nuevos.
>
> **Escenarios:** ninguno.
>
> **Fuera de esta rebanada:** duplicar un proyecto en ejecución.
>
> **Habilita:** https://trello.com/c/47tWYQdI.
>
> **Decisiones pendientes del owner:** ninguna.

Respuesta del owner en la tarjeta (2026-12-25):

> La idea es Que no se corran las pruebas de Integracion ni completas se hace al final cuando no se tengan más cards

> No crear video todo esto es del mismo módulo

Criterios y reglas, numerados para citarlos en los pasos:

- **CA-1** Editar la copia no cambia el original.
- **CA-2** Los ids de fases e ítems son nuevos.
- **R1** Nace en estimación, con número propio y versión 1.
- **R2** El mismo `clientRequestId` devuelve la misma cotización.
- **R3** El historial de la nueva dice de cuál salió.
- **R4** Un rol ya inactivo (archivado) se copia con sus horas y se comporta como en una cotización vieja.
- **R5** Se copia el encabezado, el líder y el estimador elegibles y el alcance con sus horas.
- **R6** No se copia nada de la lista «Qué no».
- **R7** `Duplicate` en cualquier estado, también anulada.

Prototipo: https://claude.ai/artifact/F6wH4V3FKp1Z6hUMaohwwQ, mesa `3-cotizacion`
Necesidad: https://trello.com/c/8WD1W2Sy (rebanada 7 de 8)
Evidencia: ninguna

## 2. Diseño

### 2.1 Lo verificado en el código

- **Crear no es idempotente hoy.** `CreateProjectQuotationRequest` no tiene `clientRequestId`: dos `POST` crean dos cotizaciones. El
  `clientRequestId` que existe en este terreno es el de las tareas, que vive en Soporte.
- **Quotations ya tiene una clave de idempotencia para una cotización:** `Quotation.ExternalKey` (128 caracteres), con el índice único
  parcial `IX_quotations_tenant_external_key` sobre `(tenant_id, external_key)`. `QuotationsUnitOfWork` traduce el choque a
  `ExternalQuotationErrors.ExternalKeyTaken`. Hoy la escribe sólo `ExternalQuotationService` (`ai:{jobId}`), y ningún lector la
  interpreta: sólo `FindByExternalKeyAsync` la busca.
- **El encabezado que se escribe** es `ProjectPlanHeader`: `Name`, `ClientRequest`, `EstimatorMemberId` y `PromisedOn`; más el cliente
  (`ClientId`) y el **Líder** (`AdvisorId`). Las tarjetas 777, 779, 790 y 792 no le agregaron campos: 777 agregó una columna calculada
  (`project_promised_on`) y datos de la fila, 779 y 790 son de Projects y 792 agregó `project_client_response`, que no es encabezado y no se copia.
- **El dominio no admite una cotización de proyecto sin líder ni sin estimador:** `CreateProjectPlan` pide un `MemberId` y
  `ProjectPlanHeader` un `Guid`.
- **`ReplaceProjectPlanScope` sube la versión.** Crear y después guardar el alcance dejaría la copia en versión 2: el alcance tiene que
  entrar en la fábrica.
- **Los precios viven también dentro del alcance:** `ProjectPlanPhase.Price`, `ProjectPlanItem.ServiceTypeId` y `ProjectPlanItem.Value`.
  Copiar el alcance tal cual copiaría precio.
- **Un rol archivado vale al guardar si ya estaba en el alcance guardado** (`ProjectPlanRoles.EnsureKnownAsync`). Si la copia nace con él,
  se comporta igual que en una vieja sin tocar nada más.
- **Crear publica** historial `Created` y auditoría `quotation.project.created` por el outbox, en el mismo guardado. No publica evento de
  ciclo de vida ni aviso en la campana.
- **Los errores del cliente no traen campo:** `QuotationCustomerEligibility.Ensure` lanza sólo el código. El contrato de
  esta tarjeta pide el campo `customerId`.
- **Una cotización con plan nunca se elimina** (`CanBeDeleted`), así que ni el original ni la copia desaparecen entre dos intentos.

### 2.2 Piezas

| Pieza | Capa y patrón | Qué hace |
| --- | --- | --- |
| `ProjectPlanScope.CopyForNewQuotation()` | Domain, value object | El mismo **Alcance** con ids nuevos y sin precios |
| `Quotation.CreateProjectPlan(…, scope)` (cambia) | Domain, fábrica del agregado | Acepta el alcance con que nace |
| `ProjectQuotationOpening` | Application, servicio como `ExternalQuotationService` | El alta única: cliente, moneda, retenciones, número, historial, auditoría y transacción. La usan crear y duplicar |
| `DuplicateProjectQuotationCommand`, su validador y su handler | Application, CQ propio y FluentValidation | Duplicar |
| `QuotationCustomerEligibility.Ensure` (cambia) | Application, regla compartida | Marca el campo si se lo dan |
| `QuotationChangeSummary.ProjectDuplicated` | Application, texto del historial | De cuál salió |
| `ProjectQuotationAction.Duplicate` | Application, enum | La acción nueva, al final |
| `POST /{quotationId:guid}/duplicate` | Api, `ProjectQuotationEndpoints` | La ruta |

```csharp
// Q.Domain
public ProjectPlanScope CopyForNewQuotation();                              // ProjectPlanScope
public static Quotation CreateProjectPlan(
    /* los parámetros de hoy, sin cambios */, ProjectPlanScope? scope = null);   // null: ProjectPlanScope.Empty

// Q.Application
public sealed record DuplicateProjectQuotationRequest(Guid? ClientRequestId, string? Name, Guid? CustomerId);
public sealed record DuplicateProjectQuotationCommand(Guid TenantId, Guid QuotationId, DuplicateProjectQuotationRequest Request)
    : ICommand<ProjectQuotationDto>;

/// De qué cotización sale la nueva y con qué clave se reconoce el reintento.
public sealed record ProjectQuotationSource(string QuotationNumber, string ExternalKey);
public sealed record ProjectQuotationOpeningInput(
    Guid TenantId, Guid ClientId, MemberId LeadId, ProjectPlanHeader Header, ProjectPlanScope Scope, MemberId CreatedBy);

public sealed class ProjectQuotationOpening(/* 2.4 */)
{
    public Task<Quotation> OpenAsync(ProjectQuotationOpeningInput input, CancellationToken cancellationToken);
    // null sólo si otra petición con la clave de source guardó primero.
    public Task<Quotation?> OpenCopyAsync(
        ProjectQuotationOpeningInput input, ProjectQuotationSource source, CancellationToken cancellationToken);
}

public static void Ensure(
    [NotNull] QuotationCustomerRef? customer, Guid tenantId, Guid clientId, string? field = null);   // QuotationCustomerEligibility
public static string ProjectDuplicated(string sourceNumber, string? clientName, string currency);    // QuotationChangeSummary
```

### 2.3 Orden del handler y errores

`DuplicateProjectQuotationHandler`, en este orden:

1. `ProjectQuotationAccess.EnsureManagerAsync`: 403 `authorization.denied` (otra empresa o sin `projects.manage`) y 403
   `tenancy.module_not_enabled`. Siempre antes que el 404.
2. El validador: 422 `validation.failed`.
3. `ProjectQuotationLoader.LoadUntrackedAsync`: 404 `quotation.quotation.not_found`. Es el mismo 404 para un id que no existe, uno de otra
   empresa, una cotización estándar y una del modelo de proyecto retirado.
4. Busca la copia por la clave. Si existe, la devuelve sin validar nada más y sin escribir: un cliente que quedó inactivo entre los dos
   clics no convierte el reintento en un error.
5. Resuelve quién duplica (`QuotationAdvisorResolver`) y qué personas quedan (2.6).
6. `ProjectQuotationOpening.OpenAsync`. Si devuelve `null`, relee a la ganadora por la clave.
7. `ProjectQuotationComposer.ComposeAsync` y 201.

| Caso | Respuesta |
| --- | --- |
| `clientRequestId` ausente o vacío | 422 `validation.failed`, `errors.clientRequestId` |
| `name` en blanco o de más de 200 caracteres | 422 `validation.failed`, `errors.name` |
| `customerId` igual a `Guid.Empty` | 422 `validation.failed`, `errors.customerId` |
| Cliente de otra empresa o inexistente | 422 `quotation.quotation.client_not_found`, `errors.customerId` |
| Cliente inactivo | 422 `quotation.quotation.client_inactive`, `errors.customerId` |
| Ficha incompleta o sin CUC | 422 `quotation.quotation.client_incomplete` o `client_cuc_missing`, `errors.customerId` |

Los códigos del cliente son los de crear; no hay ninguno nuevo. El campo va también cuando el cuerpo no trajo `customerId` y el que falla es
el del original: así la pantalla marca el selector con que se corrige.

No lleva `If-Match`: no cambia el original. Se copia lo que haya guardado en ese momento.

Si el cliente se borra o se fusiona justo durante el guardado, el candado de `QuotationsUnitOfWork` responde `client_not_found` sin
campo: `ProjectQuotationOpening` lo traduce a `errors.customerId` al duplicar, como `CreateProjectFromQuotationHandler` con su campo. Al
crear sigue sin el mapa `errors`.

### 2.4 El alta única

`ProjectQuotationOpening` recibe lo que hoy tiene `CreateProjectQuotationHandler`: repositorio, unidad de trabajo, auditoría, cliente, moneda
por defecto, retenciones, consecutivo, formato del número, reloj de la empresa y contexto. Tiene dos entradas sobre un mismo alta:
`OpenAsync` (crear) y `OpenCopyAsync` (duplicar), que sólo se distinguen en la clave externa, la acción de auditoría, el campo del cliente y
el texto del historial. Pasos:

1. Cliente: `FindAsync` y `Ensure`, con `field: "CustomerId"` sólo al duplicar.
2. Moneda por defecto de la empresa.
3. `KeyedQuotationCommit`, gemelo de `KeyedOrderCommit`: calendario de la empresa, formato del número, transacción, consecutivo, cotización
   (retenciones del cliente y `CreateProjectPlan`; al duplicar, `AssignExternalKey`), historial `Created`, auditoría y guardado; confirma.
4. Si el guardado lanza `ExternalKeyTaken` y hay clave: deshace la transacción (el consecutivo vuelve atrás), `DiscardPendingChanges` y
   devuelve `null`. Sin clave, la excepción se propaga.

`KeyedQuotationCommit` lo usa también `ExternalQuotationService`, que además descarta lo pendiente ante cualquier otro fallo, como antes.

`CreateProjectQuotationHandler` queda con autorización, validador, `ProjectPlanMembers.EnsureEligibleAsync`, resolver quién crea, abrir y
componer. Su contrato no cambia: mismos códigos, mismo historial y misma auditoría, y sus errores de cliente siguen sin mapa `errors`.
Resolver quién crea pasa antes de revisar el cliente; sólo se nota en alguien sin membresía activa, a quien la política ya frenó.

### 2.5 Idempotencia

La clave es `project-duplicate:{quotationId}:{clientRequestId}` en `Quotation.ExternalKey`: 91 caracteres de 128. La arma un solo método del
handler.

| Situación | Resultado |
| --- | --- |
| La misma petición otra vez, con el mismo cuerpo o con otro `name` o `customerId` | La copia que ya existe, como esté hoy (también editada o anulada); 201 |
| Dos a la vez | El índice deja una. La otra deshace su número y devuelve la ganadora |
| El mismo `clientRequestId` para duplicar otro original | Otra copia, de ese otro original |
| El mismo `clientRequestId` en otra empresa | Independiente: el índice y la búsqueda llevan el tenant |
| El mismo `clientRequestId` en una tarea | Independiente: la clave de las tareas vive en Soporte |

El reintento responde 201, como generar una tarea (`CreateTaskAsync`): quien reenvía recibe lo mismo que la primera vez. El `ETag` es la
versión actual de la copia.

`FindByExternalKeyAsync` no trae líneas ni partes, así que sirve sólo para hallar el id; la copia se lee con `LoadUntrackedAsync`.

### 2.6 Qué queda en la copia

| Dato | En la copia |
| --- | --- |
| Id, número, `createdAt`, versión | Propios; versión 1 |
| Cliente | `customerId`, o el del original |
| Nombre | `name` recortado, o el del original |
| Lo que pidió el cliente | El del original |
| **Líder** y **Estimador** | Cada uno el del original si sigue elegible (`IQuotationProjectMembers.FindEligibleAsync`); si no, quien duplica |
| **Fases**, **Fases opcionales**, **Ítems**, detalle, horas por **Rol**, supuestos y exclusiones | Los del original, con ids nuevos de fase e ítem |
| Etapa y estado | `Estimating` y `Draft` |
| Moneda | La que la empresa tenga por defecto hoy, como al crear: la del original la fija la cuenta de cobro, que es del precio |
| Retenciones y excedente de IVA | Los del cliente de la copia, a hoy |
| Precio de fase, tipo de servicio y valor de ítem, tarifas congeladas, plan de pagos, empresa facturadora, vista del cliente | Nada |
| Fecha prometida, vigencia, `sentAt`, aprobación, respuesta del cliente | Nada |
| **Enlace de aprobación**, **Tarea de estimación** y demás tareas, comentarios, archivos, historial, PDF, proyecto | Nada |

Quien duplica siempre es elegible: necesita `projects.manage`, que es una de las dos condiciones de la regla de miembros. No se vuelve a
validar. El detalle ya trae el nombre del líder y del estimador, así que la pantalla muestra el cambio.

`CopyForNewQuotation` pasa por `ProjectPlanScope.Create`, que revisa los topes (30 fases, 300 ítems, horas). El original ya los cumplía al
guardarse, y la copia no agrega nada. Un alcance vacío o con huecos se copia igual: `missing[]` los dice, como en cualquier borrador.

El original se carga sin rastreo: nada de este caso de uso puede escribirlo (CA-1).

### 2.7 Historial, auditoría y avisos

Van en la misma transacción que la cotización.

- **Historial de la copia:** una fila `Created` con «Cotización creada duplicando QUO-2026-0001, para Ferretería El Tornillo, en COP.». No
  hace falta un tipo nuevo ni una columna: la copia se creó, y el texto dice de cuál. El original no gana ninguna fila.
- **Auditoría:** `quotation.project.duplicated`, con el id de la nueva. No se publica además `quotation.project.created`.
- **Evento y campana:** ninguno, como al crear.

### 2.8 `allowedActions`

`Duplicate` va al final del vocabulario, después de `Send`, y se ofrece siempre que quien mira tiene `projects.manage`, sin mirar etapa ni
estado. Quien sólo lee, incluido el estimador con sólo `projects.read`, no la ve: es el mismo permiso que exige la ruta. La lista no trae
`allowedActions` y no cambia.

### 2.9 Migración, despliegue y snapshot

- **No hay migración.** La columna, el índice y la traducción del choque existen desde los agentes de IA.
- **Con un pod viejo vivo:** no tiene la ruta (404 de ruta) ni ofrece `Duplicate`. Lee, edita y cotiza la copia sin problema: todo lo
  guardado usa formas y valores que ya conoce. El frontend sale después del backend.
- **`tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` sí cambia:** tres líneas nuevas de
  `DuplicateProjectQuotationValidator` (`clientRequestId`, `customerId`, `name`). El aviso «Requiere autorización del owner» de
  `test-feature.ps1` va a salir: se registra en el comentario de cierre y no se evita. No cambia ninguna línea existente.
- `feat/project-update-800` toca el mismo snapshot. Si choca al traer `develop`, se regenera, no se mezcla a mano.

### 2.10 Desviaciones del contrato

1. **El `clientRequestId` vale por original.** El contrato dice «el mismo `clientRequestId` devuelve la misma cotización»; aquí vale dentro
   de `/{id}/duplicate`. Con otro original se crea la copia que se pidió. Devolver la copia de otra cotización sería un dato falso.
2. **Líder o estimador no elegible.** El contrato no dice qué queda; queda quien duplica, porque el dominio no admite el vacío.

### 2.11 Decisiones tomadas

Decisión tomada: la clave de idempotencia va en `Quotation.ExternalKey`, con prefijo propio; alternativa: una columna `client_request_id` con su índice y su migración; se deshace con: cambiar el método que arma la clave y agregar la columna.

Decisión tomada: la clave incluye el id del original, así que el mismo `clientRequestId` sobre otro original crea otra copia; alternativa: 422 en `clientRequestId`, que exige guardar el original en una columna nueva; se deshace con: quitar el id de la clave y agregar esa columna.

Decisión tomada: un líder o un estimador que ya no es elegible se reemplaza por quien duplica; alternativa: 422 `quotation.project.member_invalid`, que la pantalla no puede corregir porque el cuerpo no trae esos campos; se deshace con: llamar `ProjectPlanMembers.EnsureEligibleAsync` en el handler.

Decisión tomada: un reintento con otro `name` o `customerId` devuelve la copia guardada; alternativa: 422 si el cuerpo cambió; se deshace con: una comparación en el paso 4 del handler.

Decisión tomada: el reintento responde 201; alternativa: 200; se deshace con: devolver en el resultado si ya existía y elegir el estado en el endpoint.

Decisión tomada: `name` en blanco es 422 y sólo `null` o ausente usa el del original; alternativa: tratar el blanco como ausente; se deshace con: una condición en el validador y en el handler.

Decisión tomada: la copia nace en la moneda por defecto de la empresa; alternativa: la moneda del original; se deshace con: pasar la moneda en `ProjectQuotationOpeningInput`.

Decisión tomada: el historial usa `Created` con un texto que nombra el original; alternativa: un tipo `Duplicated`, que un pod viejo no sabe leer y obliga al frontend a otro texto; se deshace con: un valor al final de `QuotationHistoryEventType`.

Decisión tomada: la auditoría usa la acción propia `quotation.project.duplicated`; alternativa: `quotation.project.created`; se deshace con: cambiar el literal.

Decisión tomada: los errores del cliente marcan `customerId` sólo al duplicar; alternativa: marcar también `clientId` al crear, que cambia un contrato ajeno a la tarjeta; se deshace con: pasar `field` desde el alta.

### 2.12 Descartadas

- **Camino corto:** copiar el cuerpo de `CreateProjectQuotationHandler` en el handler nuevo. Dos altas se desincronizan en la numeración, las
  retenciones o la auditoría.
- Que el frontend llame crear y después guardar el alcance: no es atómico, deja la versión en 2, pierde un rol archivado (422
  `role_invalid`) y no puede decir de cuál salió.
- Despachar `CreateProjectQuotationCommand` y luego `SaveProjectScopeCommand` desde el handler: los mismos tres problemas.
- Pasar por una **Plantilla de alcance** temporal: es de Projects y deja un dato que nadie pidió.
- Una columna `duplicated_from_id`: nadie la lee hoy; el historial ya dice de cuál salió.
- Copiar el alcance dentro del handler: qué es precio y qué es alcance es regla del dominio.

Términos: ninguno.

## 3. Código a imitar

| Pieza | Archivo |
| --- | --- |
| Copia del alcance sin precios | `Q.Domain/ProjectPlan.cs` (`WithPricingOf`, `Create`) |
| Alta con clave, choque y relectura de la ganadora | `Q.Application/IExternalQuotationWriter.cs` (`ExternalQuotationService`), `Q.Application/KeyedOrderCommit.cs` |
| Armado de la clave con prefijo | `Q.Application/IStoreOrderGateway.cs` (`ExternalKeyFor`) |
| Servicio de alta compartido y su registro | `Q.Application/QuotationDraftBuilder.cs`, `src/Bootstrapper/Registration/QuotationsRegistration.cs` |
| Comando, orden de guardas y respuesta | `Q.Application/CreateProjectQuotation.cs`, `Q.Application/UpdateProjectQuotation.cs` |
| Validador con `clientRequestId` | `Q.Application/ProjectQuotationTasks.cs` (`CreateProjectTaskValidator`) |
| Error de dominio con campo | `Q.Application/ProjectPlanMembers.cs` |
| Ruta con 201, `Location` y `ETag` | `Q.Api/ProjectQuotationEndpoints.cs` (`CreateAsync`) |
| Pruebas de handler y sus dobles | `TU/ProjectQuotationHandlerTests.cs`, `TU/QuotationsTestDoubles.cs` |
| Pruebas HTTP | `TI/ProjectQuotationPlanApiTests.cs`, `TI/ProjectPricingSupport.cs` |
| Repetir la clave contra Postgres | `TI/ExternalQuotationServiceTests.cs` (`TheSameExternalKeyReturnsTheExistingQuotation`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal; no inventar; doble capa de autorización y 403 entre empresas; validador además del dominio;
  auditoría y outbox en la misma transacción; errores de base traducidos en Infrastructure por nombre de índice; BFF con el motivo en el
  DTO; editar los `.cs` con la herramienta de edición; `docs/estado.md` sólo en `develop`.
- `CLAUDE.md`, § Verificación, excepción temporal de Proyectos: build, unitarias de los módulos tocados, `ArchitectureTests` y
  `.\scripts\test-feature.ps1 -DryRun`. La integración se escribe y compila; corre en https://trello.com/c/lAJvDrRN.
- `.claude/rules/quotations-pos-catalog.md`: las rutas de Proyectos responden 404 a una cotización sin plan; el precio no está sólo en
  `project_plan_pricing`; el enlace y la respuesta del cliente son de cada cotización.
- `.claude/rules/ai-copiloto.md`: `external_key` y su índice, que ahora tienen un segundo uso.
- `.claude/rules/projects.md`: los roles sólo se archivan. Esta tarjeta no toca Projects.
- `.claude/rules/sql-entre-modulos.md`: no se agrega SQL entre módulos.
- `.claude/rules/pruebas-y-entorno-local.md`: se lee antes de escribir la integración.

## 5. Archivos

**Crear en `src`**

- `Q.Application/ProjectQuotationOpening.cs`: el servicio de alta, su entrada y `ProjectQuotationSource`.
- `Q.Application/KeyedQuotationCommit.cs`: el guardado con consecutivo y clave externa (revisión).
- `Q.Application/DuplicateProjectQuotation.cs`: comando y handler, con el método que arma la clave.

**Modificar en `src`**

- `Q.Domain/ProjectPlan.cs`: `ProjectPlanScope.CopyForNewQuotation`.
- `Q.Domain/Quotation.cs`: el parámetro `scope` de `CreateProjectPlan`, y el `<summary>` de `ExternalKey` (ya no es sólo de integraciones).
- `Q.Application/CreateProjectQuotation.cs`: el handler usa `ProjectQuotationOpening`.
- `Q.Application/QuotationCustomerEligibility.cs`: el parámetro `field`, `NotFound` y sus mensajes, neutros porque también los usan
  cambiar de cliente, enviar, marcar enviada y convertir (revisión).
- `Q.Application/IExternalQuotationWriter.cs`: `ExternalQuotationService` usa `KeyedQuotationCommit` (revisión).
- `Q.Application/QuotationChangeSummary.cs`: `ProjectDuplicated`.
- `Q.Application/ProjectQuotationDtos.cs`: `DuplicateProjectQuotationRequest`, con su nota BFF.
- `Q.Application/ProjectQuotationValidators.cs`: `DuplicateProjectQuotationValidator` y la regla del nombre compartida.
- `Q.Application/ProjectQuotationActions.cs`: `Duplicate`.
- `Q.Application/IQuotationRepository.cs`: el comentario de `FindByExternalKeyAsync` nombra el segundo uso.
- `Q.Api/ProjectQuotationEndpoints.cs`: la ruta y `DuplicateAsync`.
- `src/Bootstrapper/Registration/QuotationsRegistration.cs`: el servicio y el handler.

**Crear en pruebas**

- `TU/DuplicateProjectQuotationHandlerTests.cs`: el caso de uso.
- `TI/DuplicateProjectQuotationApiTests.cs`: la ruta contra Postgres.

**Modificar en pruebas**

- `TU/ProjectPlanScopeTests.cs`: la copia del alcance.
- `TU/ProjectPlanQuotationTests.cs`: nacer con alcance.
- `TU/QuotationCustomerEligibilityTests.cs`: el campo.
- `TU/QuotationChangeSummaryTests.cs`: el texto.
- `TU/ProjectQuotationValidatorsTests.cs`: el validador.
- `TU/ProjectQuotationActionsTests.cs`: `Duplicate` en los casos de quien gestiona.
- `TU/ProjectQuotationHandlerTests.cs`: el constructor de `CreateProjectQuotationHandler` (dos sitios) y la prueba que fija el alta.
- `TU/ExternalQuotationServiceTests.cs`: el alta sin sesión, antes de extraer el guardado (revisión).
- `TU/QuotationsTestDoubles.cs`: `StubQuotationRepository` guarda en `Added` lo que recibe `Add`, y busca por clave y por id en `Stored`,
  que cada prueba llena con lo ya confirmado; sin nada ahí, responde como hoy.
- `TI/ProjectQuotationPlanApiTests.cs`, `TI/ProjectQuotationScopeApiTests.cs` (la anulada), `TI/ProjectApprovalApiTests.cs` y
  `TI/ProjectQuotationApprovedApiTests.cs`: las listas exactas de `allowedActions` de quien gestiona ganan `Duplicate` al final.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: las tres líneas de 2.9.

**Documentos**

- `README.md`, la sección de la cotización de proyecto que describe las rutas: la fila de `POST /{id}/duplicate`, qué copia, la idempotencia,
  y `Duplicate` en el vocabulario.
- `.claude/rules/quotations-pos-catalog.md`: el alta de una cotización de proyecto pasa siempre por `ProjectQuotationOpening`; un campo nuevo
  de precio en una fase o un ítem se limpia en `CopyForNewQuotation`; los dos usos de `external_key`. Con el nombre de sus pruebas.

No se tocan: `docs/estado.md` ni su registro, `docs/glosario.md`, las migraciones, `src/Modules/Projects` ni Notifications. En
`Q.Infrastructure` y en `Q.Domain/ExternalQuotationErrors.cs` sólo cambian comentarios sobre la clave externa (revisión).

## 6. Pasos

Dos bloques, un implementador por bloque. La prueba va primero; un RED de compilación se evidencia con la salida del build. No se corre
integración, tampoco filtrada: se escribe y se compila.

```powershell
dotnet test tests/Modules/Quotations/Modules.Quotations.UnitTests --filter "FullyQualifiedName~<Prueba>"
dotnet build tests/Modules/Quotations/Modules.Quotations.IntegrationTests
```

### Bloque A: dominio y alta única

1. **Copiar el alcance (CA-2, R4, R6).** `TU/ProjectPlanScopeTests.cs`, `ACopyForANewQuotationHasNewIdsAndNoPrices`. Un alcance con una fase
   opcional de precio 5.000.000 y un ítem con detalle, dos roles (12,5 h y 4 h), tipo de servicio y valor; un ítem suelto con valor;
   supuestos y exclusiones. La copia conserva nombres, orden, `Optional`, textos, detalle, roles, horas, supuestos y exclusiones; ningún id
   de fase o ítem está en el original y no se repiten entre sí; `Price`, `ServiceTypeId` y `Value` son `null`; el original sigue igual a una
   foto tomada antes. `AnEmptyScopeCopiesEmpty`. Cambio: `CopyForNewQuotation`, que termina en `Create`.
2. **Nacer con alcance (R1).** `TU/ProjectPlanQuotationTests.cs`, `AProjectPlanCanBeBornWithItsScopeInVersionOne`: `CreateProjectPlan` con
   un alcance de 6 h da versión 1, `Draft`, `Estimating`, ese alcance, `ProjectPricing`, `ValidUntil`, `ProjectEstimationTaskId` y
   `BillingAccount` nulos y sin líneas. La prueba de hoy, `CreateProjectPlanIsBornDraftEstimatingWithoutScopeOrLines`, sigue en verde sin
   tocarla. Cambio: el parámetro `scope`.
   Commit de 1 y 2: `feat(quotations): copy a project scope for a new quotation (794)`.
3. **El campo del cliente.** `TU/QuotationCustomerEligibilityTests.cs`, `WithAFieldEachErrorMarksIt`, con los cuatro códigos y
   `field: "CustomerId"`: el código no cambia y `FieldErrors` trae sólo `CustomerId`. `WithoutAFieldThereAreNoFieldErrors`. Cambio: `field` y
   los mensajes en español: «El cliente no existe en tu empresa. Elige otro.», «Completa la ficha del cliente antes de cotizarle.», «El
   cliente no tiene CUC. Completa su ficha antes de cotizarle.» y «El cliente está inactivo. Elige otro.».
4. **El texto (R3).** `TU/QuotationChangeSummaryTests.cs`, `ADuplicatedQuotationNamesItsSource`: con cliente, «Cotización creada duplicando
   QUO-2026-0001, para Ferretería El Tornillo, en COP.»; sin nombre de cliente, «Cotización creada duplicando QUO-2026-0001, en COP.».
   Cambio: `ProjectDuplicated`, que pasa por `Trim`.
5. **El alta única.** Primero la red, en verde contra el código de hoy: `TU/ProjectQuotationHandlerTests.cs`,
   `CreatingLeavesOneQuotationWithItsHistoryAndAudit`: un guardado, una cotización en `Added` con versión 1 y sin clave externa, una fila
   `Created` con el texto de siempre y la auditoría `quotation.project.created`; y `AnInactiveClientOnCreateHasNoFieldErrors`. Necesita
   `Added` en `StubQuotationRepository`. Después se extrae `ProjectQuotationOpening` y las dos siguen en verde con sólo cambiar cómo se
   construye el handler.
   Commit de 3 a 5: `refactor(quotations): open project quotations in one place (794)`.

### Bloque B: duplicar, ruta y documentos

6. **El validador.** `TU/ProjectQuotationValidatorsTests.cs`, `DuplicatingNeedsAKeyAndAValidNameAndCustomer`: sin clave y con `Guid.Empty`
   falla `ClientRequestId`; `" "` y 201 caracteres fallan `Name`; `Guid.Empty` falla `CustomerId`; sólo con la clave pasa. Cambio: el cuerpo
   y `DuplicateProjectQuotationValidator`. La regla del nombre se extrae a un método de extensión que usan éste y
   `ProjectQuotationWriteValidator`, sin cambiar sus mensajes.
7. **Duplicar (CA-1, CA-2, R1, R3, R5, R6).** `TU/DuplicateProjectQuotationHandlerTests.cs`:
   - `TheCopyIsBornEstimatingWithTheHeaderAndTheScope`: desde un original con precio, fecha prometida y tarea de estimación. El número es
     otro, `Estimating`, `Draft`, versión 1, mismo nombre, pedido, cliente, líder y estimador, mismas horas por rol; `PromisedOn`,
     `ValidUntil`, `SentAt`, `EstimationTaskId` y `Approval` nulos; ninguna fase, ítem ni hito con precio.
   - `EditingTheCopyLeavesTheOriginalAlone`: después de duplicar, `ReplaceProjectPlanScope` y `UpdateProjectPlanHeader` en la copia; el
     original conserva alcance, nombre y versión.
   - `ANameAndACustomerReplaceThoseOfTheOriginal`: el nombre llega recortado, y con los dos nulos quedan los del original.
   - `TheHistoryNamesTheOriginalAndTheAuditSaysDuplicated`: una sola fila, `Created`, con el número del original; la única auditoría es
     `quotation.project.duplicated`.
   - `TheCopyUsesTheDefaultCurrencyOfTheTenant`: original en USD, empresa en COP: la copia queda en COP.

   Cambio: el comando y el handler.
8. **Personas (R5).** Mismo archivo, `ALeadOrEstimatorWhoIsNoLongerEligibleBecomesWhoDuplicates`, con tres casos: sin el líder, sin el
   estimador y sin ninguno. Quien sigue elegible se conserva. Cambio: el paso 5 del handler.
9. **Reintento y carrera (R2).** Mismo archivo:
   - `TheSameRequestReturnsTheSameCopyWithoutSaving`: la segunda vez con otro nombre y el cliente ya inactivo da el mismo id y número; un
     solo guardado y un solo consecutivo.
   - `LosingTheRaceReturnsTheWinner`: una unidad de trabajo de la prueba deja la ganadora en `Stored` y lanza `ExternalKeyTaken`; el
     handler devuelve la ganadora, y `DiscardPendingChanges` se llamó.
   - `TheSameKeyOnAnotherOriginalMakesItsOwnCopy`.

   Cambio: el paso 4, la clave y la relectura.
10. **Errores y orden.** Mismo archivo: `WithoutManageOrInAnotherTenantIsForbiddenBeforeAnything` (con un original sin plan, para
    demostrar que el 403 gana al 404), `WithTheModuleOffIsModuleNotEnabled`, `AQuotationWithoutAPlanIsNotFound` y
    `AnUnusableClientMarksCustomerId` (inexistente e inactivo, con el cliente del cuerpo y con el del original). En ninguno hay guardados.
11. **Rol archivado (R4).** Mismo archivo, `AnArchivedRoleIsCopiedAndCanStillBeSaved`: la copia trae sus horas y el nombre del rol en
    `progress.hoursByRole`; guardar el alcance de la copia con ese rol pasa, y con otro rol archivado que no estaba es
    `quotation.project.role_invalid`.
    Commit de 6 a 11: `feat(quotations): duplicate a project quotation (794)`.
12. **La acción (R7).** `TU/ProjectQuotationActionsTests.cs`: `Duplicate` al final de cada caso de quien gestiona en `Cases`, incluidos
    `approved` y `voided`; los de sólo lectura no cambian. `UpdateAndVoidAreOfferedInSentToWhoManagesAndSendIsTheLastAction` pasa a llamarse
    `UpdateAndVoidAreOfferedInSentToWhoManages` y ya no afirma cuál es la última. Cambio: el valor en el enum y su línea en `For`.
    Commit: `feat(quotations): offer duplicating in the allowed actions (794)`.
13. **La ruta.** `TI/DuplicateProjectQuotationApiTests.cs`, escrita y compilada, sin ejecutar:
    - `DuplicatingReturns201WithItsETagAndLocation`: 201, `ETag "1"`, `Location` de la nueva, y el `GET` devuelve lo mismo.
    - `TheOriginalIsTheSameAfterEditingTheCopy`: el JSON del original antes y después de duplicar y de editar el alcance de la copia.
    - `AVoidedOrApprovedQuotationCanBeDuplicated`: `allowedActions` trae `Duplicate` y la ruta responde 201.
    - `TwoRequestsAtOnceLeaveOneCopy`: dos `POST` en paralelo con la misma clave dan el mismo id, una fila en la base y el siguiente número
      sin hueco.
    - `ErrorsNameTheirField`: `errors.customerId` con cliente inactivo y con uno de otra empresa; `errors.clientRequestId` sin clave.
    - `AnotherTenantIs403AndAStandardQuotationIs404`, y 403 con sólo `projects.read`.
    - `NothingElseIsCopied`: sin comentarios, tareas ni enlaces, y un historial de una fila.

    Cambio: la ruta con `QuotationsPermissions.ProjectManage`, `Produces` 201, 403, 404 y 422, y el registro en Bootstrapper. Se actualizan
    las cuatro pruebas que fijan `allowedActions`.
14. **Snapshot.** `EveryValidatorRuleKeepsItsHttpKey` en rojo con las tres claves; se agregan las tres líneas de `ValidationErrorKeys.actual.txt`
    y ninguna otra. Correr `ArchitectureTests` completo.
    Commit de 13 y 14: `feat(quotations): expose the duplicate route of project quotations (794)`.
15. **Documentos.** README y la regla del módulo. Commit: `docs(quotations): document duplicating a project quotation (794)`.

Para cerrar: build de la solución, unitarias de Quotations y de Bootstrapper, `ArchitectureTests` y `.\scripts\test-feature.ps1 -DryRun`. El
comentario de cierre nombra el aviso del snapshot, las dos desviaciones de 2.10 y «Integración no ejecutada; queda para
https://trello.com/c/lAJvDrRN».

| Cubre | Pasos |
| --- | --- |
| CA-1 | 1, 7, 13 |
| CA-2 | 1, 7 |
| R1 | 2, 7, 13 |
| R2 | 9, 13 |
| R3 | 4, 7 |
| R4 | 1, 11 |
| R5 | 7, 8 |
| R6 | 1, 2, 7, 13 |
| R7 | 12, 13 |

## 7. Atajos prohibidos

- Copiar el alta de `CreateProjectQuotationHandler` en vez de extraerla.
- Crear y después llamar `ReplaceProjectPlanScope`, o fijar la versión a mano.
- Copiar el alcance con sus precios y confiar en que la etapa los tape.
- Cargar el original con rastreo.
- Resolver el doble clic sólo con la búsqueda previa: la carrera la cierra el índice.
- Discriminar el choque por `SqlState 23505` o atrapar `DbUpdateException` en Application.
- Poner la regla de precios, la de personas o el armado de la clave en el endpoint.
- Rechazar o borrar en silencio las horas de un rol archivado.
- Quitar una regla del validador, u ocultarla en el handler, para que el snapshot no cambie.
- Dejar en verde las pruebas de `allowedActions` cambiando la igualdad exacta por un `Contains`.
- Afirmar que la integración pasó: no se ejecuta en esta tarjeta.

## 8. Lo que queda al criterio del implementador

- Nombres de métodos privados y de los ayudantes de las pruebas.
- Cómo reparte los casos en `[Theory]` o `[Fact]`, si se conservan los nombres y lo que afirman.
- La forma de la unidad de trabajo de prueba que simula la carrera.
- Dónde vive el método de extensión de la regla del nombre dentro de `ProjectQuotationValidators.cs`.
- La redacción exacta del README y de la regla del módulo.
