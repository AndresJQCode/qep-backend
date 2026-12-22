# Proyectos: la creación que pierde la carrera responde 409, no 500

Tarjeta 682 `[backend]`. Rama `fix/two-creations-409-682`, desde `develop` `d6daf5dd5`.

Risk: bajo. No hay migración ni ruta nueva. Cambia una respuesta de error: un interbloqueo al guardar en Proyectos deja de ser 500.

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> Deuda. `TwoCreationsAtOnceLeaveOneProject` (tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsFromQuotationApiTests.cs:201)
> esperaba [Created, Conflict] y recibió [Created, InternalServerError] al correr el proyecto completo de integración de Projects
> (-- xUnit.MaxParallelThreads=4, bajo carga). Sola pasó 3/3. Hipótesis sin verificar: dos creaciones simultáneas del mismo proyecto chocan
> en un índice único bajo carga y la violación sale como 500 en vez de traducirse a 409; revisar el mapeo por nombre de índice en
> Infrastructure de Projects.

**Criterio de aceptación (copiado):**

> la prueba pasa estable en 10 corridas seguidas del proyecto completo, o el 500 se explica y se corrige (la segunda creación responde 409).

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna

**Cómo se cubre el criterio.** El implementador no corre el proyecto completo, ni una vez ni diez. Se cubre con las pruebas deterministas de
§6 y con **una** corrida del proyecto completo, que hace quien cierra la rama. Esa corrida no demuestra que la intermitencia desapareció
(ver «Lo que no está confirmado»).

### Lo que dice el código

**La hipótesis de la tarjeta no se sostiene: la traducción ya existe y va por nombre de índice.**

- El índice es `IX_projects_tenant_quotation`, único y parcial (`Migrations/20261219051958_AddProjects.cs:125-131`). La constante coincide:
  `ProjectsDbContext.ProjectQuotationIndex` (`ProjectsDbContext.cs:24`).
- `ProjectsUnitOfWork.cs:144-151` lo traduce a `ResourceConflictException` `projects.project.quotation_has_project`.
- `ProjectsFromQuotation.cs:173-183` relee al ganador y responde con su `projectId`. `ApiExceptionHandler.cs:210-211` lo vuelve 409.
- Los otros índices únicos que toca una creación (posición de épica, número de historia, orden de la actividad) llevan el id de un proyecto o
  de una historia recién creados con `Guid.CreateVersion7()`, así que dos creaciones no chocan en ellos. Además ya están traducidos
  (`ProjectsUnitOfWork.cs:77-83` y `115-123`). `audit.entries` no tiene índices únicos aparte de su llave.

Un 500 sólo sale del brazo `_` de `ApiExceptionHandler.cs:233-236`: una excepción que nadie tradujo. En el guardado de Proyectos queda una
clase de carrera sin traducir: **el interbloqueo (`40P01`) y la falla de serialización (`40001`)**. Npgsql los marca como transitorios, y su
estrategia de ejecución los envuelve en `InvalidOperationException`, así que ninguna rama de `DbUpdateException` los ve. Customers,
Automations y Ai sí los traducen (§3); Proyectos no.

### Lo que no está confirmado

La salida guardada de la corrida que falló (rama de la 631: 188 pasaron, 1 falló) sólo trae los dos códigos de estado. La prueba no
imprime el cuerpo del 500 y el contenedor, con su fila de `platform.request_failures`, ya no existe. **La causa de esa corrida no se puede
confirmar leyendo.** Quedan dos candidatas:

| Candidata | A favor | En contra |
| --- | --- | --- |
| Interbloqueo sin traducir | Es un hueco real: da 500 justo en ese guardado | No encontré un ciclo de bloqueos entre dos creaciones solas: las dos toman el candado del cliente en modo compartido y chocan en una sola llave |
| Falla transitoria de conexión con el contenedor | Pasó una vez, bajo carga | No hay registro que la muestre |

La primera se corrige aquí, porque es un defecto por sí misma. La segunda no se traduce: la base inalcanzable es un 500 legítimo, y
responder 409 sería mentir. El paso 1 deja la prueba diciendo la excepción completa, para que una nueva aparición se explique sola.

## 2. Diseño

**D-1. La carrera del índice se prueba forzándola.** Hoy la prueba depende de que las dos peticiones pasen la compuerta
(`ProjectQuotationGate`, `ProjectsFromQuotation.cs:27`) antes de que una guarde. La prueba nueva lo asegura: toma a mano el candado
**exclusivo** del cliente, manda las dos creaciones, espera a que las dos estén en cola con `AdvisoryLockQueue` y suelta. El alta toma ese
candado al guardar (`ProjectsUnitOfWork.cs:28-33`), después de la compuerta, así que el índice es lo único que las separa.

**D-2. `ProjectsUnitOfWork` traduce el interbloqueo y la serialización a `RequestConcurrencyException("concurrency.conflict")`.** Es una rama
nueva al final del `try` de `SaveChangesAsync`, `catch (Exception exception) when (IsWriteRace(exception))`, con `IsWriteRace` recorriendo
toda la cadena de `InnerException`. Es 412 y no 409 porque la unidad de trabajo sirve a todos los casos de uso y no sabe si ya hay un ganador.
Va al final para no tapar las ramas por nombre de índice.

**D-3. La creación desde cotización convierte ese 412 en 409 si ya hay ganador.** `CreateProjectFromQuotationHandler` atrapa también
`RequestConcurrencyException`, relee con `FindIdForQuotationAsync` y lanza `ProjectQuotationHasProjectException(winner, conflict)`. Sin
ganador relanza el 412: no existe un proyecto que nombrar, y quien llama puede reintentar. Las dos ramas comparten la relectura.

**D-4. La prueba original explica un 500.** `TwoCreationsAtOnceLeaveOneProject` conserva sus peticiones y sus afirmaciones. Sólo cambia el
mensaje de la afirmación de los estados: incluye los dos cuerpos y el `detail` de `platform.request_failures` con `status_code >= 500`.
`ApiExceptionHandler.RecordAsync` guarda ahí la excepción entera antes de responder.

**Contrato.** `POST /projects/from-quotation` puede responder 412 `concurrency.conflict`; antes, ese caso era 500. El 409 no cambia. Las demás
escrituras que guardan por `ProjectsUnitOfWork` también pasan de 500 a 412 ante un interbloqueo. No hay códigos nuevos.

**Fuera de alcance.** `ProjectChargeNumberGenerator` corre su `UPDATE` fuera de `SaveChangesAsync`, así que un interbloqueo ahí sigue en 500.
No participa en crear un proyecto.

## 3. Código a imitar

| Para | Imita |
| --- | --- |
| `IsWriteRace` y la rama final | `src/Modules/Automations/Modules.Automations.Infrastructure/Persistence/AutomationsUnitOfWork.cs:104-126`, y `AiUnitOfWork.cs` del módulo Ai |
| Por qué se recorre la cadena | El resumen de `CustomersWriteRaces` (Modules.Customers.Infrastructure/Persistence) |
| Traducción por nombre de índice (ya hecha, no se toca) | `ProjectsUnitOfWork.cs:144-151`; mismo criterio que `CatalogUnitOfWork` |
| Relectura del ganador | `ProjectsFromQuotation.cs:173-183` |
| Candado exclusivo a mano y peticiones en cola | `ProjectsCustomerReferencesApiTests.cs`: `HoldExclusiveAsync` y `CreatingABlankProjectWhileItsCustomerIsMergedFails` |
| Interceptor que se dispara una vez | `ActivityReadInterceptor` en `ProjectPersistenceTests.cs:338` y `CompetitorInterceptor` en `ProductImportRaceApiTests.cs:184` (Catalog) |
| Unitarias del handler con carrera | `ProjectFromQuotationHandlerTests.cs:186-228` |
| Qué cuenta como carrera, sin base | `AiUnitOfWorkTests.cs:16-26` |

## 4. Reglas del repo que aplican

- **Traducir errores de base va en Infrastructure, por nombre de índice** (`CLAUDE.md`, «Convenciones del backend»).
  `Modules.Projects.Application` no referencia EF Core ni Npgsql, y `ArchitectureTests` lo verifica: el handler sólo ve
  `RequestConcurrencyException`.
- **Ningún status HTTP se arma en un handler.** El mapeo es de `ApiExceptionHandler`, que no se toca.
- **Los módulos no se ven entre sí:** `IsWriteRace` se replica en Proyectos, no se referencia el de Customers.
- **TDD con evidencia literal** de RED y GREEN. El implementador filtra por nombre de prueba y no corre el gate ni el proyecto completo.
- **Pruebas** (`.claude/rules/pruebas-y-entorno-local.md`): `$env:Seed__Enabled = "false"` y, en Windows,
  `-e DOCKER_HOST=npipe://./pipe/kiri`. Lo que no toca la base va en unitarias.
- **Una prueba que toca los interceptores o DDL lleva host propio.** En Proyectos cada prueba ya abre el suyo con `OpenAsync`.
- **Regla del módulo** (`.claude/rules/projects.md`): el candado del cliente y la traducción de `customer_not_found` no se tocan.
- **Los `.cs` se editan con la herramienta de edición,** nunca con `Get-Content`/`Set-Content`.
- **`docs/estado.md` no se toca en la rama;** lo actualiza quien mergea.

## 5. Archivos

**Producción**

- `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsUnitOfWork.cs`: `IsWriteRace` y su rama (D-2).
- `src/Modules/Projects/Modules.Projects.Application/ProjectsFromQuotation.cs`: el handler y su `<summary>` (D-3).
- `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs`: `.ProducesProblem(StatusCodes.Status412PreconditionFailed)` en
  `/from-quotation` (línea 67).

**Pruebas**

- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsApiHarness.cs`: recibe `HoldExclusiveAsync` y el lector de fallas 500.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsCustomerReferencesApiTests.cs`: usa el `HoldExclusiveAsync` compartido.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsFromQuotationApiTests.cs`: dos pruebas nuevas y el mensaje de la original.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectPersistenceTests.cs`: qué cuenta como carrera.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectFromQuotationHandlerTests.cs`: dos pruebas nuevas.

**Documentación**

- `.claude/rules/projects.md`: una viñeta.

No hay migraciones, permisos ni cambios de `csproj`.

## 6. Pasos

Un solo bloque y un commit por paso. Cada corrida se filtra por nombre:

```powershell
Set-Location "<ruta absoluta del worktree>"
$env:Seed__Enabled = "false"
dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests -e DOCKER_HOST=npipe://./pipe/kiri --filter "FullyQualifiedName~<NombreDeLaPrueba>"
```

**Paso 1. El índice separa dos creaciones y responde 409** (criterio: «la segunda creación responde 409»; D-1 y D-4).

1. Mueve `HoldExclusiveAsync` a `ProjectsApiHarness` sin cambiarlo.
2. Escribe primero `TwoCreationsPastTheGateAreSeparatedByTheIndex`:
   - `SetUpApprovedAsync`; toma el candado exclusivo de `setup.CustomerId`.
   - Primer `POST`; `AdvisoryLockQueue.WaitAsync(cadena, CustomerReferenceLock.KeyFor(tenant, cliente), 1, primero)`.
   - Segundo `POST`; la misma espera con `2` y el segundo. Suelta el candado con `CommitAsync`.
   - Afirma un 201 y un 409 `projects.project.quotation_has_project`, con `projectId` igual al id del creado.
3. **Esta prueba caracteriza, no trae un RED obligado:** según §1 pasa con el código de hoy. Pega su salida; es la evidencia que descarta la
   hipótesis de la tarjeta. **Si falla, detente:** §1 está mal. Lee la excepción en el mensaje, repórtala a quien coordina y no sigas.
   Para probar que ejercita el índice, comenta un momento la rama `ProjectQuotationIndex` de la unidad de trabajo, pega el fallo con el 500 y
   restáurala antes de commitear.
4. Agrega el mensaje de D-4 a `TwoCreationsAtOnceLeaveOneProject` y a la prueba nueva, con un mismo ayudante del harness. Compruébalo con la
   mutación del punto anterior: el mensaje tiene que nombrar `IX_projects_tenant_quotation`.

**Paso 2. Un interbloqueo al guardar es 412, no 500** (criterio: «el 500 se explica y se corrige»; D-2).

1. Escribe primero `ADeadlockWhileCreatingIsAConflictAndNotA500`, con un interbloqueo **real** de Postgres:
   - Abre el host con un `SaveChangesInterceptor` sobre `ProjectsDbContext`, armado sólo después de `SetUpApprovedAsync` y que se dispara una
     vez (`Interlocked.Exchange`).
   - Una conexión aparte, la rival, abre transacción, corre `SET LOCAL deadlock_timeout = '60s'` e inserta por SQL un proyecto con la misma
     `quotation_id`, sin confirmar (columnas: `InsertBlankProjectAsync` del harness).
   - Manda el `POST`. `SavingChangesAsync` corre cuando el alta ya tiene el candado compartido del cliente. Ahí el interceptor lanza, **sin
     esperarla**, la petición de la rival por el candado exclusivo de ese cliente, y espera a verla en cola con `AdvisoryLockQueue.WaitAsync`.
   - El alta sigue, choca con la fila de la rival y el ciclo queda cerrado: cada una espera a la otra. Postgres aborta el alta al segundo,
     porque la rival tiene un `deadlock_timeout` de 60 s.
   - Termina la petición de la rival y revierte su transacción **después** de recibir la respuesta.
   - Afirma 412 `concurrency.conflict` y que no quedó ningún proyecto de esa cotización.
2. **RED esperado:** 500 `server.unexpected`, con `40P01` en el mensaje de D-4. Es el síntoma de la tarjeta, reproducido. Otro código u otra
   excepción no vale como RED: corrige el montaje.
3. Escribe la teoría sin base `ADeadlockOrSerializationFailureIsAWriteRace` (`40P01` y `40001`, envueltas en `InvalidOperationException`) y
   `AUniqueViolationIsNotAWriteRace`. Su RED es de compilación.
4. **GREEN:** `IsWriteRace` y la rama final en `ProjectsUnitOfWork`, y el 412 declarado en la ruta.

**Paso 3. Con un ganador guardado, la perdedora recibe 409** (criterio: «la segunda creación responde 409»; D-3).

1. Escribe primero las unitarias, con `FakeProjectsUnitOfWork.OnSave` lanzando `RequestConcurrencyException`:
   - `WhenAWriteRaceLeavesAWinnerTheLoserGetsItsId`: `OnSave` deja al ganador en el repositorio. Espera
     `ProjectQuotationHasProjectException` con el id del ganador y el conflicto como `InnerException`.
   - `AWriteRaceWithoutAWinnerStaysAConcurrencyConflict`: `OnSave` vacía el repositorio. Espera la misma `RequestConcurrencyException`.
2. **RED:** la primera recibe `RequestConcurrencyException`. La segunda ya pasa y queda como guarda contra un 409 sin proyecto.
3. **GREEN:** la rama nueva del handler y su `<summary>`.

**Paso 4. La regla del módulo.** Agrega a `.claude/rules/projects.md` una viñeta: el choque de dos creaciones ya se traduce por nombre de
índice; un interbloqueo al guardar es 412, y 409 en la creación desde cotización si hay ganador; la causa del 500 del 2026-12-22 no se
confirmó; si reaparece, el mensaje de `TwoCreationsAtOnceLeaveOneProject` trae la excepción. No lleva prueba: es documentación.

**Al terminar el bloque,** corre juntas, por nombre, las pruebas nuevas, `TwoCreationsAtOnceLeaveOneProject`, `CreatingTwiceIs409` y las de
`ProjectsCustomerReferencesApiTests` que usan el ayudante movido, más las unitarias de Proyectos.

**Quien cierra la rama** corre una vez el proyecto completo de integración de Proyectos, con `-- xUnit.MaxParallelThreads=4`, además de su
gate. Si el 500 reaparece, la excepción del mensaje decide: si es una carrera sin traducir, vuelve a la rama; si es una falla de conexión, se
anota en la tarjeta con su texto. El comentario de cierre dice que la causa original no se confirmó y nombra el 412 nuevo.

## 7. Atajos prohibidos

- Reintentar la creación, activar `EnableRetryOnFailure` o subir tiempos de espera.
- Bajar el paralelismo, aislar la clase, marcar la prueba como omitida o reintentarla.
- Aflojar `TwoCreationsAtOnceLeaveOneProject`: aceptar un 500 o un 412, o quitarle una afirmación. Sólo cambia su mensaje.
- Atrapar `Exception` o `DbUpdateException` sin filtro, o traducir toda excepción transitoria: una conexión caída no es un conflicto.
- Mapear cualquier `23505` a 409 sin mirar el índice.
- Traducir en `ApiExceptionHandler` o en Application, o referenciar Npgsql fuera de Infrastructure.
- Referenciar `CustomersWriteRaces` desde Proyectos, o mover el predicado a `BuildingBlocks` en esta rama.
- Responder 409 `quotation_has_project` sin un proyecto guardado que nombrar.
- Quitar la comprobación previa, el índice único o el candado del cliente.
- Simular el interbloqueo con una excepción fabricada en la prueba de integración del paso 2.
- Declarar confirmada la causa de la corrida original porque las pruebas nuevas pasan.

## 8. Lo que queda al criterio del implementador

- Los nombres de los ayudantes, del interceptor y de las variables, y si el interceptor es una clase anidada de la prueba.
- Si la relectura del ganador se extrae a un método privado o las dos ramas del handler se unen en un solo filtro.
- El formato del mensaje de D-4, mientras traiga los dos cuerpos y el `detail` de cada 500.
- La redacción del mensaje en inglés de la excepción nueva y de los comentarios, en español y tuteando.
- El lugar de las pruebas nuevas dentro de su archivo.

Todo lo demás está cerrado. Una desviación se consulta con quien coordina y se anota en este spec con su motivo.
