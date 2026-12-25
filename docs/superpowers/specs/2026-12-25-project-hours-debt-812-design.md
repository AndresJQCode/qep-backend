# 812 - Deuda: consumo de horas, alcance ilegible en la lista y aviso a un responsable sin permiso

- Tarjeta: <https://trello.com/c/nf3MT5jN>. Viene de <https://trello.com/c/OdUdpyHx> (790, merge `4dad49620`).
- Rama: `fix/project-hours-debt-812`, desde `develop` `5477f6486`.
- Spec de origen: `docs/superpowers/specs/2026-12-25-project-hours-consumption-790-design.md`.

En las rutas, `P` es `src/Modules/Projects/Modules.Projects`, `T` es `tests/Modules/Projects/Modules.Projects`, `N` es
`src/Modules/Notifications/Modules.Notifications` y `NT` es `tests/Modules/Notifications/Modules.Notifications` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Pedido, literal de la tarjeta:

> 812 - [backend] Deuda: consumo de horas, alcance ilegible en la lista y aviso a un responsable sin permiso.
>
> Viene de https://trello.com/c/OdUdpyHx (790, ya en develop, merge 4dad49620). Necesidad: https://trello.com/c/QsZy88pJ.
>
> Lo vio la revisión final leyendo el código; ninguno de los dos casos se reprodujo.
>
> Pendientes:
>
> 1. `GET /projects` lee `quoted_scope` de todos los proyectos para calcular el estimado. Uno solo con el alcance ilegible, o con horas que no caben
>    en un entero, haría fallar la lista de toda la empresa; antes sólo fallaba su tablero. Contradice «Una vista de toda la empresa no se cae por un
>    proyecto roto» (.claude/rules/projects.md) — src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsRepositories.cs
>    (`ListAsync`) y src/Modules/Projects/Modules.Projects.Application/ProjectReads.cs (`ListProjectsHandler`). Código a imitar:
>    `ProjectsBillingPlanSource.FindManyAsync` (src/Bootstrapper) y `ProjectBillingPlanReader.ReadManyAsync`.
> 2. El aviso de horas le llega al responsable del proyecto aunque ya no tenga `projects.read`: ve el nombre del proyecto y los minutos, sin dinero —
>    src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/ProjectsInAppConsumer.cs (`BuildHoursThreshold`). Código a imitar:
>    `IProjectBillingNoticeRecipients` (y src/Bootstrapper/ProjectBillingNoticeRecipients.cs con `ActiveMembersWithPermission`).

Prototipo: ninguno
Necesidad: https://trello.com/c/QsZy88pJ
Evidencia: ninguna

Criterios de aceptación (literales; el número es para citarlos):

- (CA-1) Con un proyecto de alcance ilegible, la lista responde 200, muestra los demás con sus horas, muestra ése sin estimado y registra el error con
  su id. No hace una consulta por proyecto en el camino normal.
- (CA-2) Un responsable activo sin `projects.read` no recibe el aviso; uno que sí lo tiene, lo recibe como hoy.

La tarjeta no trae `Términos` ni `Escenarios`. Decisiones pendientes del owner: ninguna. Atajos aprobados por el owner: ninguno.

## 2. Diseño

Términos del glosario, sin nuevos: **Alcance cotizado** (`QuotedScope`), **Consumo de horas** (`HoursStatus`) y **Responsable del proyecto**
(`ResponsibleMemberId`).

### 2.1 Lo verificado en el código

**La lista**

- `quoted_scope` es un `jsonb` con un `ValueConverter` (`ProjectsDbContext`), que lo lee con `JsonSerializer.Deserialize<QuotedScope>`. No es JSON
  propio de EF. Hay tres formas de estar roto, y fallan en dos sitios:

  | Dato guardado | Dónde falla | Excepción |
  | --- | --- | --- |
  | Un tipo que no corresponde (`"phases": "x"`) o un número que no cabe en `decimal` | Al materializar: cae el `ToListAsync` entero | `JsonException` |
  | JSON válido sin las listas (`{}`) | Materializa con `Phases` nulo; falla en `EstimatedMinutes()` | `ArgumentNullException` |
  | Horas que caben en `decimal` y no en minutos `int` | Materializa; falla en `QuotedEstimate.MinutesOf` | `OverflowException` |

- `ListAsync` tiene un solo consumidor, `ListProjectsHandler`. `ProjectAdvanceReader.ListWaitingAsync` recibe esas filas y no mira el alcance.
- **Es la única lectura de empresa de `quoted_scope`.** Las otras dos son de un proyecto: `FindAsync` (tablero y escrituras) y `FindHoursFactsAsync`
  (aviso). `ListBillingRefsAsync` no trae la columna.
- La lista no pagina y ordena por `CreatedAt` e `Id`; `hoursStatus` se filtra en memoria.
- `HoursConsumption.Status` compara en `long`: no desborda. `SumInScopeMinutesByProjectAsync` suma en un `int`; pasarse exige cerca de un millón y
  medio de registros de 24 horas en un proyecto, y queda fuera.

**El aviso**

- `ProjectsInAppConsumer.BuildHoursThreshold` crea la entrada para `responsibleMemberId` sin preguntar nada.
- De fábrica sólo `admin` lleva `projects.read`. Ser responsable exige `projects.work` o `projects.manage`, no `projects.read`, así que un rol propio
  también puede dejar a un responsable sin leer proyectos.
- Una lista vacía de `BuildAsync` es «nadie a quien avisar»: `InAppOutboxConsumer` marca el mensaje como procesado, sin entrada. Una excepción deja
  vivo el reclamo y el mensaje se reintenta al vencer su plazo, hasta tres veces.
- `ActiveMembersWithPermission` sólo mira membresías `Active` de esa empresa. Una suspendida, retirada, inexistente o de otra empresa no sale.
- Los puertos de Notifications que adapta Bootstrapper se registran en `NotificationsRegistration.AddNotificationsModuleAdapters`. Ninguna prueba arma
  `ProjectsInAppConsumer` a mano: los hosts de integración usan el registro real, así que ningún otro host necesita un doble del puerto nuevo.

### 2.2 La lista

**Infrastructure, `ProjectRepository.ListAsync`** (repositorio; misma firma):

1. Una consulta trae las filas con los conteos, **sin** `quoted_scope`.
2. Otra trae `Id` y `QuotedScope` de las filas con `QuotationId`, por `tenantId` e ids. Sin ninguna, no consulta.
3. Cada fila recibe su alcance con `row with { QuotedScope = … }`. El orden es el de la primera.

Si la segunda falla con un `JsonException` (la excepción o su `GetBaseException()`), se relee **proyecto por proyecto** y sólo el que vuelve a fallar
queda con `QuotedScope` nulo y un `LogError`. Las fallas de base y la cancelación suben. Son dos consultas para cualquier tamaño; las lecturas de a una
sólo ocurren mientras haya un dato roto. Esa relectura vive en un solo sitio, `BuildingBlocks.Infrastructure.ReadableRows`, que también usan
`ProjectsBillingPlanSource`, `FindHoursFactsAsync` y `ListApprovedProjectPlansAsync` (§2.8).

**Application, `ListProjectsHandler`** (caso de uso): llama a `ProjectEstimate.MinutesOf`, la única pieza de Application que calcula el estimado
aislado. Es un cálculo puro, en memoria: lo que lance es un dato de ese proyecto, así que se registra y da `null`. La comparte con
`ProjectHoursWriter`. El handler gana un `ILogger<ListProjectsHandler>` obligatorio.

**Los dos registros** llevan el id del proyecto y el nombre del tipo de la excepción. Nunca el nombre del proyecto, el contenido, la excepción ni su
mensaje, que puede traer el dato. Cada proyecto roto deja uno por lectura de la lista.

**Cómo sale el proyecto roto:** `loggedMinutes` real, `estimatedMinutes` y `hoursStatus` en `null`, en su lugar de siempre. No sale con ningún valor de
`?hoursStatus=`, como los que no tienen estimado, y sí sin filtro. `waitingAdvance` no cambia. `null` gana un segundo significado; se escribe en el
comentario de `ProjectListItemDto` y en el README. El JSON no cambia.

**El tablero del proyecto roto sigue fallando:** quien mira un proyecto no debe ver un dato roto disfrazado. Es la misma diferencia que ya hay entre
`ReadAsync` y `ReadManyAsync`.

### 2.3 El aviso

**Application de Notifications**, puerto nuevo en `N.Application/InApp/IProjectHoursNoticeRecipients.cs`:

```csharp
public interface IProjectHoursNoticeRecipients
{
    Task<bool> CanReceiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken);
}
```

Verdadero si la membresía está activa en esa empresa y alguno de sus roles concede `projects.read`. Lanza si la lectura falla.

**Bootstrapper**, adaptador `ProjectHoursNoticeRecipients(TenancyDbContext, IRolePermissionChecker)`: `ActiveMembersWithPermission.ListAsync` con
`ProjectsPermissions.Read`, y mira si el miembro está. Se registra junto a `ProjectBillingNoticeRecipients`.

**Infrastructure de Notifications**, `ProjectsInAppConsumer`: `BuildHoursThreshold` pasa a `BuildHoursThresholdAsync`. Primero valida el `status` (uno
desconocido sigue lanzando), después pregunta por el responsable **en un scope propio por mensaje**, porque `TenantRoleCatalog` recuerda los roles
durante su scope. Si no puede, devuelve `[]`. Si puede, la entrada es la de hoy: mismo tipo, clave y datos.

- **No se busca un reemplazo.** El contrato de la 790 sólo nombra al responsable.
- **El aviso no se guarda para después.** Si recupera el permiso, le llega el siguiente cruce. `project_hours_notices` no cambia.
- El permiso se revisa al crear la entrada, no al leerla: las que ya están en la campana se quedan.
- La 790 (§2.6) decía que con la membresía inactiva la entrada se creaba igual. Esta tarjeta lo cambia.

### 2.4 Decisiones tomadas

Decisión tomada: la lista lee los alcances en una segunda consulta, separada de las filas; alternativa: dejarlos en la misma y, al fallar, releer las filas enteras con otra proyección repetida; se deshace con: devolver `project.QuotedScope` a la proyección de `ListAsync`.

Decisión tomada: ante un `JsonException` se relee proyecto por proyecto, como `FindManyAsync`; alternativa: leer la columna como texto con SQL y deserializar en memoria; se deshace con: revertir el commit de `ProjectRepository`.

Decisión tomada: el proyecto roto sale con estimado y estado en `null`, sin un campo que lo distinga de uno en blanco; alternativa: un campo nuevo en la respuesta, que cambia el contrato; se deshace con: agregar ese campo a `ProjectListItemDto`.

Decisión tomada: un puerto propio que pregunta por un miembro; alternativa: agregar un método a `IProjectBillingNoticeRecipients`, que es de quienes administran cobros; se deshace con: mover el método y borrar el puerto.

Decisión tomada: el adaptador reutiliza `ActiveMembersWithPermission` aunque lea todas las membresías activas de la empresa; alternativa: una lectura de un solo miembro como `HrBirthdayAccess`, que repite la regla; se deshace con: cambiar el cuerpo de `ProjectHoursNoticeRecipients`.

Decisión tomada: un responsable suspendido o retirado tampoco recibe el aviso; alternativa: mirar sólo los roles, sin el estado de la membresía; se deshace con: cambiar el adaptador.

### 2.5 Descartadas

- **El camino corto de la lista:** `try/catch` sólo alrededor de `EstimatedMinutes()`. No atrapa el `JsonException`, que ocurre antes.
- Un `ValueConverter` que devuelva `null` si no puede leer: el tablero mostraría un proyecto roto como en blanco, y guardarlo podría borrar su alcance.
- Leer siempre los alcances uno por uno: es la consulta por proyecto que el criterio prohíbe.
- Una columna `estimated_minutes`: hay que migrarla, rellenarla y mantenerla.
- Omitir el proyecto roto de la lista, como hace el plan de cobro: el criterio pide mostrarlo.
- **El camino corto del aviso:** preguntar en Projects antes de publicar. El permiso se revisa al entregar, y el evento es un hecho aunque nadie lo lea.
- Comparar el rol `admin`, o leer `tenancy.memberships` desde Notifications: deja por fuera los roles propios y cruza módulos.
- Filtrar al leer la campana: es otra regla para todos los avisos.

### 2.6 Lo que no cambia

Rutas, permisos, forma del JSON, códigos de error, evento, clave de la campana, candado y nivel del aviso. Sin migración, sin configuración, sin
referencias nuevas entre módulos y sin tocar `tests/ArchitectureTests`: el registro del adaptador lo comprueban las pruebas de la campana, que corren
con el host real.

### 2.7 Visto y fuera de esta tarjeta

- El aviso de respuesta del cliente y el de «Pasar a precio» tampoco revisan el permiso del líder.

### 2.8 Ampliación de la revisión

La revisión de la rama sumó cuatro puntos. Dos estaban antes fuera de la tarjeta (registrar tiempo con el alcance roto y
`quotationsWithoutProject`) y quedan resueltos aquí; los otros dos quitan duplicación.

- **Relectura de a una:** `ReadableRows.ReadAsync` (ids, consulta por lote y un aviso con el id y el tipo de la excepción). El predicado de «ilegible»
  vive sólo ahí.
- **Pruebas de la campana:** el interruptor de fallo (`SwitchablePort`) y el ciclo «falla, vence el plazo, reintenta» viven en `InAppTestSupport`.
- **Registrar tiempo con el alcance roto:** sin estimado calculable (`{}`, horas que desbordan) o con el jsonb ilegible al leer
  `FindHoursFactsAsync`, `ProjectHoursWriter` registra el id y el tipo de la excepción, guarda el tiempo y no avisa. Con el jsonb ilegible siguen
  fallando, como el tablero, los casos de uso que cargan el proyecto entero (`FindAsync`): registrar, editar y borrar un registro y arrancar el
  cronómetro en ese proyecto. Detenerlo no lo carga y funciona, también cuando lo detiene arrancar en otro proyecto.
- **Agregar una fase opcional con un estimado que no se calcula** sigue rechazándose sin guardar: `AddProjectOptionalPhaseHandler` calcula el
  estimado del proyecto justo después de agregar, sin tolerancia, porque el tablero de la respuesta lo necesita. Si sólo lo hiciera el tablero, la
  fase quedaría guardada detrás de un 500.
- **`quotationsWithoutProject`:** `ListApprovedProjectPlansAsync` trae los ids en orden y después las entidades; una cotización ilegible se omite y se
  registra con su id.

## 3. Código a imitar

| Pieza | Archivo que ya lo hace |
| --- | --- |
| Releer de a uno ante un `JsonException`, `IsUnreadable` y el registro | `src/Bootstrapper/ProjectsBillingPlanSource.cs`, `RowsOfAsync` |
| Aislar un cálculo puro por fila | El mismo archivo, `FindManyAsync` |
| `LoggerMessage` con el id del proyecto en Application | `P.Application/ProjectBillingPlanReader.cs`, `LogNoPlan` |
| Lectura por ids que no consulta si están vacíos | `P.Infrastructure/Persistence/ProjectsRepositories.cs`, `SumInScopeMinutesByProjectAsync` |
| Puerto `IProjectHoursNoticeRecipients` | `N.Application/InApp/IProjectBillingNoticeRecipients.cs` |
| Adaptador `ProjectHoursNoticeRecipients` | `src/Bootstrapper/ProjectBillingNoticeRecipients.cs` |
| Preguntar en un scope por mensaje | `N.Infrastructure/InApp/ProjectsInAppConsumer.cs`, `BuildForBillingAsync` |
| Prueba de un dato roto en la lista | `T.IntegrationTests/ProjectAdvanceApiTests.cs`, `AnUnreadablePlanDoesNotBreakTheListButItsOwnBillingFails` |
| Interceptor de comandos en Projects | `T.IntegrationTests/ProjectPersistenceTests.cs`, `ActivityReadInterceptor` |
| Pruebas de destinatarios y de reintento | `NT.IntegrationTests/InAppProjectMilestoneDueTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: TDD con RED y GREEN literales; no inventar.
- `CLAUDE.md`, «Convenciones del backend»: `tenantId` en todo método de repositorio; el motivo de un campo se escribe en el DTO.
- `CLAUDE.md`, «Gotchas generales»: `.cs` con la herramienta de edición; rutas absolutas del worktree.
- `CLAUDE.md`, «Verificación» y «Ejecución de planes: por bloques». La excepción temporal de Proyectos no incluye la 812: lleva el gate de siempre.
- `.claude/rules/projects.md`: «Una vista de toda la empresa no se cae por un proyecto roto»; «El consumo de horas tiene una sola regla»; los
  destinatarios salen del permiso, en un scope propio, sin `catch`, y su prueba no usa un doble del puerto.
- `.claude/rules/pruebas-y-entorno-local.md`: lo nuevo en unitarias; integración sólo para base o HTTP; una prueba negativa puede quedar verde porque el
  rol sembrado no concede nada.
- `.claude/rules/sql-entre-modulos.md` no aplica: ningún SQL cruza módulos. El adaptador usa LINQ sobre `TenancyDbContext`.
- `.claude/rules/build-y-despliegue.md` no aplica: no hay migración.

## 5. Archivos

**Crear en `src`**

- `N.Application/InApp/IProjectHoursNoticeRecipients.cs`: el puerto que dice si un miembro puede recibir el aviso.
- `src/Bootstrapper/ProjectHoursNoticeRecipients.cs`: el adaptador, con `projects.read`.

**Modificar en `src`**

- `src/BuildingBlocks/BuildingBlocks.Infrastructure/ReadableRows.cs` (nuevo): la relectura de a una (§2.8).
- `src/Bootstrapper/ProjectsBillingPlanSource.cs`: la usa, sin cambiar su comportamiento.
- `P.Application/ProjectHours.cs`: `ProjectEstimate` y `ProjectHoursWriter` sin rechazar el tiempo.
- `P.Application/ProjectOptionalPhases.cs`: rechaza antes de guardar un estimado que no se calcula (pruebas en
  `AddProjectOptionalPhaseHandlerTests.cs` y `ProjectOptionalPhasesApiTests.cs`).
- `src/Modules/Quotations/.../QuotationRepository.cs` e `IQuotationRepository.cs`: omite y registra la cotización aprobada ilegible.
- `P.Infrastructure/Persistence/ProjectsRepositories.cs`: `ProjectRepository` recibe su logger; `ListAsync` lee los alcances aparte y aísla el ilegible.
- `P.Application/ProjectReads.cs`: `ListProjectsHandler` aísla y registra el estimado que no se puede calcular.
- `P.Application/ProjectsPorts.cs`: comentarios de `ProjectListRow` e `IProjectRepository.ListAsync` (dos consultas, y cuándo el alcance es nulo).
- `P.Application/ProjectBoardDtos.cs`: comentario de `ProjectListItemDto`, el segundo motivo del `null`.
- `N.Infrastructure/InApp/ProjectsInAppConsumer.cs`: pregunta antes de crear la entrada; actualiza su comentario de la 790.
- `src/Bootstrapper/Registration/NotificationsRegistration.cs`: registra el adaptador.

**Modificar en pruebas**

- `T.UnitTests/ProjectReadsHandlerTests.cs`: el estimado que desborda y el logger del handler.
- `T.UnitTests/ListProjectsValidatorTests.cs` y `ProjectAdvanceHandlerTests.cs`: sólo el argumento nuevo, con `NullLogger`.
- `T.IntegrationTests/ProjectHoursPersistenceTests.cs`: el alcance ilegible en el repositorio y las consultas constantes.
- `T.IntegrationTests/ProjectHoursApiTests.cs`: CA-1 por HTTP.
- `NT.IntegrationTests/InAppProjectHoursTests.cs`: el responsable con permiso, sin él y el reintento.
- `NT.IntegrationTests/InAppTestSupport.cs` e `InAppProjectMilestoneDueTests.cs`: el interruptor y el reintento compartidos.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ReadableRowsTests.cs`: el helper.
- `T.UnitTests/ProjectHoursWriterTests.cs` y `ProjectsTestDoubles.cs`: el writer con un estimado roto.
- `T.IntegrationTests/ProjectsReadApiTests.cs`: la cotización ilegible por HTTP.
- `Modules.Quotations.IntegrationTests`: `ApprovedProjectPlansReadTests.cs` y `ProjectQuotationsMigrationTests.cs` (el argumento nuevo).

**Documentos**

- `README.md`, «Proyectos (consumo de horas)»: el segundo motivo del `null` en la lista y quién recibe la campana.
- `.claude/rules/projects.md`: el adaptador nuevo en `paths` y dos reglas (paso 4).

`docs/estado.md` no se toca en la rama. `docs/glosario.md` no cambia.

## 6. Pasos

Cada paso deja su commit, con RED y GREEN literales. Si el fallo esperado es de compilación, el RED es la salida del build. Mientras iteras, filtra por
nombre: `dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>"`; la integración en Windows lleva además
`-e DOCKER_HOST=npipe://./pipe/kiri`. Los esperados son literales.

### Bloque A: la lista (CA-1)

1. **El estimado que no se puede calcular.** Unitaria, `ProjectReadsHandlerTests.AProjectWhoseEstimateOverflowsStaysInTheListWithoutIt`, teoría con un
   ítem de `40_000_000m` horas (no caben en minutos `int`) y otro de `decimal.MaxValue` (desborda al multiplicar). Con ese proyecto y 60 minutos, más
   `WithHoursScope()` con 1440:
   - la lista trae los dos: el roto con 60, `null` y `null`; el sano con 1440, 1920 y `AtRisk`;
   - con `hoursStatus=AtRisk` sale sólo el sano, y con `OnTrack`, ninguno;
   - tras una sola lectura hay un registro `Error` con el id del proyecto roto y sin su nombre.

   RED: sale `OverflowException`. Para verlo en ejecución, agrega primero el parámetro del logger.
   Cambio: `ListProjectsHandler` y los constructores de las otras dos clases de prueba.

2. **El alcance que no se puede leer.** Integración.
   - `ProjectHoursPersistenceTests.AnUnreadableScopeIsLeftOutOfItsRowAndLogged`: tres proyectos con `SaveNewProjectAsync`; al del medio se le pone por SQL
     `quoted_scope = '{"phases": "x"}'`. `ListAsync` devuelve los tres, del más nuevo al más viejo; el del medio con `QuotedScope` nulo y sus conteos,
     los otros con `ProjectPersistenceTests.SampleScope()`. Hay un solo error en `CapturingLogger<ProjectRepository>`, con su id y sin su nombre. RED:
     `JsonException`.
   - `ProjectHoursPersistenceTests.TheListReadsTheScopesInOneQueryForAnySize`, teoría con 1 y 3 proyectos sanos: un interceptor cuenta un solo comando con
     `quoted_scope`. Es de caracterización: su RED se ve leyendo un momento de a uno.
   - `ProjectHoursApiTests.AnUnreadableScopeDoesNotBreakTheListButItsOwnBoardFails`: un host con cuatro proyectos y 1440 minutos en el sano y 30 en cada
     uno de los otros. Por SQL quedan rotos tres: `{"phases": "x"}`, `{}` y las horas del ítem suelto en `40000000` (`jsonb_set` en
     `{items,0,estimates,0,hours}`). Registra los minutos **antes** de romperlos. `GET /projects` es 200 con los cuatro: el sano 1440, 1920 y `AtRisk`;
     los rotos 30, `null` y `null`. `?hoursStatus=AtRisk` trae sólo el sano. El tablero del primero es 500.

   `ExecuteSqlAsync` pasa por `ExecuteSqlRawAsync`: las llaves del SQL van dobles.
   Cambio: `ProjectRepository`, con una consulta privada de alcances por ids que usan los dos caminos, y los comentarios del puerto y del DTO.

   Al cerrar el bloque: `Modules.Projects.UnitTests` completo y las clases `ProjectHoursPersistenceTests`, `ProjectHoursApiTests`,
   `ProjectsReadApiTests` y `ProjectAdvanceApiTests`.

### Bloque B: el aviso (CA-2)

3. **Sólo a quien puede leer proyectos.** Integración, en `InAppProjectHoursTests`, con el adaptador real. El rol se siembra con
   `SeedRoleAsync(…, "proyectos", "projects.read")` y se asigna con `SetMembershipAsync`.
   - `AResponsibleWhoCannotReadProjectsGetsNothing`: un mensaje por cada responsable: activo con `advisor`, suspendido con `proyectos`, retirado con
     `proyectos`, un id que no existe y el dueño de otra empresa. Ninguno deja entrada ni aviso en vivo en ninguna de las dos empresas, tampoco para el
     dueño de la empresa, que sí tiene el permiso, y los cinco mensajes quedan procesados. RED: aparecen entradas.
   - `TheResponsibleGetsOneEntryPerNotice`: el responsable pasa a tener `proyectos`; lo demás que afirma no cambia. Sin ese rol queda en rojo con el
     cambio puesto: hoy se siembra como `advisor`.
   - `IfThePermissionCannotBeReadTheMessageIsRetriedAndNothingIsLost`: el adaptador real detrás de un interruptor, como `SwitchableRecipients`. Con la
     falla no hay entrada y el mensaje sigue sin procesar; al vencer el plazo, con la lectura sana, hay una entrada. RED: no compila sin el puerto.

   Cambio: el puerto, el adaptador, su registro y `BuildHoursThresholdAsync`.

4. **Los documentos.** Sin prueba: es un commit `docs:`.
   - README, lo de §5.
   - `projects.md`: `src/Bootstrapper/ProjectHoursNoticeRecipients.cs` en `paths`; en «Una vista de toda la empresa…», que la lista aísla el alcance
     ilegible en `ProjectRepository.ListAsync` y el estimado que no se calcula en `ListProjectsHandler`, y que el tablero sigue fallando; en «El consumo
     de horas…», que la campana pregunta a `IProjectHoursNoticeRecipients` (`projects.read`, membresía activa), sin reemplazo y sin `catch`.

   Al cerrar el bloque: `Modules.Notifications.UnitTests`, `Bootstrapper.UnitTests`, `ArchitectureTests`, y las clases `InAppProjectHoursTests` e
   `InAppProjectMilestoneDueTests`. El gate lo corre la sesión que cierra la rama.

### Bloque C: la revisión (§2.8)

5. **Relectura compartida.** Unitarias `ReadableRowsTests` (RED: no compila). Commit `refactor:`.
6. **Reintento compartido en las pruebas de la campana,** sin perder ningún assert. Commit `test:`.
7. **Registrar tiempo con el alcance roto.** `ProjectHoursWriterTests.AnEstimateThatOverflowsSavesTheChangeWithoutANotice` y, en
   `ProjectHoursApiTests`, `TimeOnAScopeWithoutAComputableEstimateIsSavedWithoutNotice` y `AnUnreadableScopeDoesNotStopTheTimerFromSavingItsTime`.
   RED: `OverflowException` y 500. Commit `fix:`.
8. **Cotización aprobada ilegible.** `ProjectsReadApiTests.AnUnreadableApprovedQuotationIsLeftOutOfTheListInsteadOfBreakingIt` (RED: 500) y
   `ApprovedProjectPlansReadTests` (RED: no compila sin el logger). Commit `fix:`.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 1, 2 |
| CA-2 | 3 |

## 7. Atajos prohibidos

- Atrapar sólo el cálculo y dejar que el `JsonException` tumbe la consulta, o al revés.
- Volver tolerante el converter de `quoted_scope`, `QuotedEstimate.MinutesOf` o `QuotedScope.EstimatedMinutes`: taparía el error en el tablero, la
  rentabilidad y el aviso.
- Topar el estimado en `int.MaxValue` o mostrar 0: un dato roto no es una cifra.
- Atrapar cualquier excepción en el repositorio: una falla de base o una cancelación suben.
- Leer los alcances de a uno en el camino normal, u ocultar el proyecto roto.
- Registrar el nombre del proyecto, el contenido o el mensaje de la excepción, o no registrar nada.
- Un `catch` alrededor del puerto del aviso, o devolver `false` si la lectura falla: pierde el aviso sin rastro.
- Resolver el puerto en el scope del lote, comparar nombres de rol o consultar Tenancy desde Notifications.
- Probar los destinatarios con un doble del puerto que responda verdadero o falso.
- Arreglar `TheResponsibleGetsOneEntryPerNotice` con el rol `admin` para no sembrar el permiso: no probaría un rol propio.
- Resolver de paso lo de §2.7 (lo de §2.8 ya no está fuera).

## 8. Lo que queda al criterio del implementador

- Los nombres de los métodos privados, de los ayudantes de prueba y del tipo de la proyección de alcances.
- El texto exacto de los dos registros, en inglés como los vecinos, mientras lleven el id y el tipo de la excepción.
- Si el interceptor que cuenta es privado de la clase o se comparte dentro del proyecto de pruebas.
- La redacción de los comentarios, el README y la regla, mientras digan lo de §2.

Risk: bajo. No hay migración ni cambia el contrato. La lista pasa de una a dos consultas de proyectos, y un responsable sin `projects.read` deja de recibir un aviso que hoy recibe.
