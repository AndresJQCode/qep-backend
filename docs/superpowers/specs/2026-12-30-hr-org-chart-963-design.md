# 963 - Organigrama: a quién reporta cada cargo

- **Tarjeta:** 963 (`[backend]`), https://trello.com/c/VV741RY9 · **Clase:** compleja
- **Rama:** `feature/hr-org-chart-963` (sale de `develop` `23dc43d38`)
- **Rebanada:** 1 de 2. Habilita https://trello.com/c/dz0nIZ7G

## 1. Qué y por qué

El pedido, copiado de la tarjeta:

> Qué y por qué: guardar a qué cargo reporta cada cargo y servir el organigrama en una sola lectura. Hoy `Position` (Modules.Hr.Domain/Position.cs) sólo tiene nombre y ExamFrequencyMonths, así que la pantalla no tiene de dónde armar el árbol.
>
> Contrato (propuesto por el agente a partir del diseño; verificado contra develop 23dc43d38):
>
> 1. GET /api/v1/tenants/{tenantId}/hr/org-chart, permiso hr.employee.read.
>    `{ "canReadContract": true, "positions": [{ "id": "guid", "name": "Coordinador de bodega", "reportsToId": "guid | null", "examFrequencyMonths": 12, "archived": false, "version": 3, "holders": [{ "employeeId": "guid", "name": "Luz Adriana Mora", "site": "Sede Medellín" }] }] }`
>    - holders: empleados activos cuyo cargo vigente es ése, el mismo que muestra GET /hr/employees; ordenados por nombre. [] = nadie lo ocupa.
>    - Sin hr.contract.read, canReadContract es false y holders va en null en todos (enmascarado en el backend; la lista de empleados ya enmascara igual).
>    - positions ordenado por nombre. Sin paginar.
>    - Archivados: uno que todavía ocupa alguien va con archived: true (también sin hr.contract.read). Uno sin ocupantes no va, y los que le reportaban responden como reportsToId su ancestro visible más cercano, o null.
> 2. POST /hr/positions y PUT /hr/positions/{id}, permiso hr.settings.manage. Ya existen, cambian: el cuerpo acepta, además de name, reportsToId y examFrequencyMonths.
>    - En el PUT, clave ausente conserva, null borra, valor guarda. Un frontend anterior que sólo manda el nombre no borra nada.
>    - El diálogo guarda todo en una sola escritura atómica. El If-Match del PUT sigue igual.
>    - NamedSettingRequest lo comparten las áreas: los cargos necesitan su propio request; las áreas no cambian.
> 3. PositionDto (en GET /hr/settings y en la respuesta de las escrituras) suma reportsToId: guid | null al final.
> 4. DELETE /hr/positions/{id}: responde 409 hr.settings.in_use también si otro cargo le reporta, e inUse va en true en ese caso.
>
> Errores (con mapa errors.reportsToId): 422 hr.position.reports_to_invalid (no existe, es de otro tenant, o está archivado y no es el que ya tenía); 422 hr.position.reports_to_cycle (es él mismo o depende de él).
>
> Lo que no cambia: PUT /hr/positions/{id}/exam-frequency, archivar y desarchivar, y 409 hr.settings.name_taken.
>
> Fuera de esta rebanada: filtro por empresa, exportar, importar la estructura. Escenarios: ninguno. Decisiones pendientes del owner: ninguna.

Criterios de aceptación (la numeración es de este spec):

- **CA-1.** La migración sólo añade una columna que admite nulo. Los cargos existentes quedan sin jefe y no se borra ningún dato.
- **CA-2.** Un PUT con sólo name conserva jefe y periodicidad; con reportsToId: null quita el jefe.
- **CA-3.** Ponerse a sí mismo o a un cargo que depende de él, a cualquier profundidad, responde reports_to_cycle.
- **CA-4.** Dos cambios simultáneos que juntos forman un ciclo (A bajo B y B bajo A) no quedan guardados los dos.
- **CA-5.** Un cargo de otro tenant responde reports_to_invalid, sin revelar que existe.
- **CA-6.** GET /hr/org-chart no hace una consulta por cargo ni por persona.
- **CA-7.** Sin hr.contract.read, ninguna respuesta trae nombres de ocupantes.
- **CA-8.** Cambiar el jefe queda en la auditoría de configuración con el campo reportsToId.

Prototipo: https://claude.ai/artifact/AG5s3DUDPPepEdJgrYf9Md, mesas «Organigrama» y «En el celular».

Necesidad: https://trello.com/c/zIxTLwlb (rebanada 1 de 2).

Evidencia: ninguna

## 2. Diseño

Todo en el módulo Hr. Fuera de él sólo cambian el catálogo de candados (`BuildingBlocks`) y el registro (`Bootstrapper`). Sin permisos ni
referencias nuevas entre módulos.

### Términos

Van a `docs/glosario.md`:

- **Cargo** (`Position`): Puesto de trabajo de la empresa, que ocupan cero, una o varias personas. _Evitar:_ puesto, rol. nuevo
- **Organigrama** (`OrgChart`): Estructura de los **Cargos** según a cuál reporta cada uno. _Evitar:_ jerarquía, estructura organizacional. nuevo

### Piezas

| Capa | Pieza | Patrón |
| --- | --- | --- |
| Domain | `Position.ReportsToId`, `Position.Update` | Agregado con versión; `Update` cambia todo y sube la versión una sola vez |
| Domain | `PositionTree` | Reglas puras de árbol sobre la lista del tenant, como `ProductCategoryTree`: un cargo solo no ve a sus ancestros |
| Domain | `PositionReportsToErrors` | Un solo sitio que construye los dos 422 con su mapa `errors` |
| Application | `PositionRequest`, `PositionChoices` | «Ausente, `null` o valor» con `JsonFieldChoice` y `JsonFieldType` |
| Application | `CreatePositionHandler`, `UpdatePositionHandler` | CQ propio, un archivo por recurso, como `SaveWorkplace.cs` |
| Application | `GetOrgChartHandler`, puerto `IOrgChartReader` | Lector propio de la pantalla, como `IMedicalExamOverviewReader` |
| Application | `OrgChartComposer` | Armado puro del DTO: vigencia, visibles, enmascarado y orden |
| Infrastructure | columna, FK e índice; `OrgChartReader`; candado y traducción de FK en `HrUnitOfWork` | EF Core, unit of work, candado de dos claves |
| Api | una ruta nueva y dos cambiadas en `HrEndpoints` | Minimal API; el `If-Match` llega crudo al caso de uso |

### Persistencia

`hr.positions` suma `reports_to_id uuid NULL`, la FK `FK_positions_positions_reports_to_id` a la misma tabla con `RESTRICT` y el índice
`IX_positions_reports_to_id`. El `Up` tiene exactamente `AddColumn`, `CreateIndex` y `AddForeignKey`; no hay `Sql`, `AlterColumn`, `Drop`, `Delete`
ni `Update`. Los cargos existentes quedan en `NULL`.

La FK no mira el tenant, como las demás de Hr: el aislamiento lo da el caso de uso, que busca al jefe sólo en la lista del tenant.

### Reglas del jefe

`PositionTree.EnsureCanReportTo(tenantPositions, position, reportsToId)`, con `position` nula en el alta. En este orden:

1. Es él mismo: `reports_to_cycle`.
2. Es el jefe que ya tenía: pasa, aunque esté archivado.
3. No está en la lista del tenant, o está archivado: `reports_to_invalid`.
4. Subiendo desde el jefe se llega a él: `reports_to_cycle`. Un conjunto de visitados corta el recorrido si el dato ya trajera un ciclo.

Inexistente, archivado y de otro tenant responden el mismo código y el mismo texto, sin el id (CA-5).

| Código | Mensaje en `errors.reportsToId` |
| --- | --- |
| `hr.position.reports_to_invalid` | `El cargo al que reporta no existe o está archivado. Elige otro.` |
| `hr.position.reports_to_cycle` | `Un cargo no puede reportarse a sí mismo ni a uno que depende de él.` |

Los dos son 422: no entran en `HrErrorCodes.Conflicts`.

### El cuerpo

`PositionRequest(string? Name)` lleva `ReportsToId` y `ExamFrequencyMonths` como propiedades `JsonElement`, no como parámetros del constructor (un valor
por defecto ahí rompe `/openapi/v1.json`; lo documenta `UpdateTaxRateRequest`). `PositionChoices` las lee:

- `reportsToId` que no es un GUID (número, texto cualquiera): `hr.position.reports_to_invalid` con su clave. `Guid.Empty` cae en la regla 3.
- `examFrequencyMonths` que no es un entero de 1 a 36: el código que ya existe, `hr.settings.exam_frequency_invalid`, con la clave `examFrequencyMonths` y el
  mensaje `La periodicidad va de 1 a 36 meses.`. La ruta `exam-frequency` no cambia: su 422 sigue sin mapa.

En el `POST`, ausente y `null` son lo mismo: sin jefe, sin periodicidad.

### Orden de `UpdatePositionHandler`

1. Tenant, permisos (`hr.employee.read` y `hr.settings.manage`) y módulo: 403.
2. `If-Match`: 428.
3. Nombre y lectura de los dos campos: 422.
4. Sólo si `reportsToId` trae un valor: abre la transacción y toma el candado del árbol del tenant.
5. Carga el cargo (404) y compara la versión (412). **Siempre después del candado.**
6. Con valor: `ListPositionsAsync` y `PositionTree.EnsureCanReportTo`.
7. `Position.Update` con lo guardado en cada campo ausente; auditoría; `SaveChangesAsync`; `CommitAsync` si hay transacción.
8. Responde `PositionDto` de `HrSettingsComposer.PositionAsync`.

`CreatePositionHandler` hace lo mismo sin `If-Match`, sin candado y sin transacción: a un cargo que aún no existe nadie le reporta, así que no puede cerrar un ciclo.

### Concurrencia (CA-4)

La versión de cada cargo no alcanza: A bajo B y B bajo A tocan filas distintas. `IHrUnitOfWork.LockPositionTreeAsync` toma
`pg_advisory_xact_lock(AdvisoryLockNamespaces.HrPositionTree, hashtext('{tenantId}'))`. La transacción es `READ COMMITTED`, así que la lista leída después
del candado ya trae lo que confirmó la otra escritura, y la segunda responde `reports_to_cycle`.

Lo que no toma el candado, y por qué basta:

- **Un `PUT` sin jefe o con `null`:** conserva o quita una arista; nunca cierra un ciclo.
- **Archivar:** un jefe archivado con cargos debajo es un estado válido. Si la elección y el archivado se cruzan, queda como si se hubiera archivado después.
- **Eliminar:** decide la FK. Si gana el cambio de jefe, el borrado rompe el `RESTRICT` y sale 409 `hr.settings.in_use`. Si gana el borrado, el guardado rompe la misma
  FK desde el otro lado y sale 422 `hr.position.reports_to_invalid`. `HrUnitOfWork` distingue los dos por el nombre de la FK y por si hay una configuración en `Deleted`.

### En uso

`HrSettingsRepository.ListAsync` y `IsInUseAsync` suman «algún cargo le reporta», archivado o no, porque la FK cuenta a los dos. `DeleteSettingHandler` no cambia.

### `GET /hr/org-chart`

`IOrgChartReader.ReadAsync(tenantId)` hace dos consultas, sea cual sea el tamaño:

1. Los registros de cargo y lugar de los contratos `Active` de los empleados `Active` del tenant, con el nombre de la persona y el de la sede.
2. Los cargos del tenant.

En ese orden: un cargo con registros no se puede eliminar, así que todo cargo de la primera aparece en la segunda.

`OrgChartComposer.Compose(snapshot, today, canReadContract)`:

- **Ocupante:** por empleado, el registro de `EffectiveDated.CurrentOf(registros, today)`, la misma función de la lista de empleados. `today` es el del tenant.
- **Visible:** no archivado, o archivado con ocupantes. Se calcula antes de enmascarar.
- **`reportsToId`:** `PositionTree.NearestVisible`, que sube hasta el primer visible o `null`.
- **Enmascarado:** sin `hr.contract.read`, `holders` es `null` en todos.
- **Orden:** cargos y ocupantes por nombre, `StringComparer.CurrentCultureIgnoreCase`, y luego id. El nombre del ocupante es `{FirstName} {LastName}`.

### Auditoría

Las acciones de hoy, en la misma transacción. `hr.settings.created` lista `name` y, si traen valor, `reportsToId` y `examFrequencyMonths`. `hr.settings.updated`
lista sólo lo que cambió, con `HrSettingsSupport.Diff`. Nunca valores.

### Eliminación de la empresa

`HrTenantDataPurger` borra los cargos en una sentencia, y ahora se apuntan entre sí con `RESTRICT`. Antes del `DELETE` pone `reports_to_id` en `NULL`, como
`CatalogTenantDataPurger` con las categorías. Corre en la eliminación de una empresa, nunca en una migración.

### Despliegue

- Backend primero. Un pod viejo ignora `reportsToId` y `examFrequencyMonths` en el cuerpo y responde sin ellos: el frontend espera a que termine el rollout.
- Durante el rollout, un pod viejo que elimine un cargo con otros debajo responde 500 en vez de 409: no conoce la FK. No borra nada.
- Volver atrás de versión no pierde datos: la columna queda y el código viejo no la toca.
- La rama `fix/hr-pdf-debt-957` trae otra migración de Hr. La que se mergee segunda trae `develop`, borra su migración y la vuelve a generar, para que el snapshot
  y el orden queden bien.

### Lo que el código dice y la tarjeta no

- `hr.settings.exam_frequency_invalid` también puede salir de `POST` y `PUT /hr/positions`; la tarjeta no lo lista. Se avisa al frontend al cerrar.
- `NamedSettingRequest` ya no lo usan los cargos, y `NamedSettingKind` queda con un solo valor. Se quita (Tarea 6).

### Decisiones

`Decisión tomada: un candado de Postgres por tenant (HrPositionTree = 20261139) serializa los cambios de jefe; alternativa: transacción SERIALIZABLE con reintento, o subir la versión de todos los ancestros; se deshace con: quitar LockPositionTreeAsync y su constante; fuente: AdvisoryLockNamespaces, CatalogUnitOfWork.LockPriceListProvisioningAsync, y que ningún módulo usa SERIALIZABLE para esto. UpdateCategoryHandler no protege este caso, así que no se copia.`

`Decisión tomada: las reglas de árbol van en PositionTree, en Domain, sobre la lista del tenant; alternativa: un CTE recursivo en el repositorio; se deshace con: mover la regla a una consulta; fuente: ProductCategoryTree. Una regla de negocio en SQL quedaría fuera del dominio, y los cargos de un tenant son pocos.`

`Decisión tomada: el nombre se valida con el NamedSettingRequestValidator que ya existe, y los otros dos campos los lee PositionChoices; alternativa: un PositionRequestValidator nuevo, que marcaría nombre y campos en una sola respuesta; se deshace con: crear el validador y sumar sus claves a ValidationErrorKeys.snapshot.txt; fuente: la regla del nombre es la misma, UpdateTaxRateRequestMapping ya lee su JsonElement fuera del validador, y el contrato pide códigos hr.*, no validation.failed. Además no toca tests/ArchitectureTests, que dispara «Requiere autorización del owner».`

`Decisión tomada: un reportsToId que no es un GUID responde hr.position.reports_to_invalid con su clave; alternativa: 400 de binding o validation.failed; se deshace con: cambiar la excepción de PositionChoices.ReportsTo; fuente: OperationCityChoices, que da a un texto que no es GUID el mismo código que a un id inexistente.`

`Decisión tomada: en POST y PUT de cargos, una periodicidad inválida lleva el código que ya existe y la clave examFrequencyMonths; alternativa: dejarla sin mapa, como exam-frequency; se deshace con: quitar el mapa en PositionChoices.ExamFrequency; fuente: el diálogo tiene varios campos y ApiExceptionHandler sólo marca el input con el mapa errors.`

`Decisión tomada: elegirse a sí mismo es ciclo aunque el cargo esté archivado, y un jefe archivado que además depende de él es inválido; alternativa: mirar primero el archivado; se deshace con: reordenar EnsureCanReportTo; fuente: la tarjeta define el ciclo como «es él mismo o depende de él» y no dice cuál gana.`

`Decisión tomada: la vigencia se resuelve en memoria con EffectiveDated.CurrentOf sobre una proyección; alternativa: repetirla en SQL, como MedicalExamOverviewReader; se deshace con: mover el orden por fecha a la consulta; fuente: la tarjeta pide el mismo cargo que GET /hr/employees, que usa CurrentOf, y aquí no hay página que resolver en la base.`

`Decisión tomada: un IOrgChartReader propio; alternativa: reutilizar IHrSettingsRepository.ListAsync más IEmployeeRepository; se deshace con: componer desde esos dos; fuente: ListAsync hace ocho consultas y EmployeeRepository carga salarios y prórrogas que esta pantalla no usa.`

`Decisión tomada: las áreas quedan en SaveArea.cs con comandos tipados y se quita NamedSettingKind; alternativa: dejar el enum con un solo valor; se deshace con: revertir el commit de la Tarea 6; fuente: SaveSite.cs y SaveWorkplace.cs ya son un archivo por recurso. El HTTP de las áreas no cambia.`

`Decisión tomada: el purgador pone reports_to_id en NULL antes de borrar; alternativa: confiar en que un solo DELETE pase el RESTRICT; se deshace con: quitar la sentencia; fuente: CatalogTenantDataPurger hace lo mismo con product_categories.`

### Alternativas descartadas

- **Camino corto: sumar los dos campos a `NamedSettingRequest`.** Las áreas los aceptarían en silencio.
- **Camino corto: `Guid?` e `int?` en el cuerpo.** No distinguen ausente de `null`: un frontend anterior borraría el jefe y la periodicidad.
- **Camino corto: que el frontend arme el árbol con `/hr/settings` y `/hr/employees`.** La lista va por páginas y no trae el id del cargo.
- **Camino corto: que el diálogo llame a `PUT /positions` y después a `exam-frequency`.** Son dos escrituras, y la tarjeta pide una atómica.
- **Una ruta propia para el jefe, como `exam-frequency`.** Tampoco sería una sola escritura.
- **Una restricción de ciclo en la base (trigger).** El repo no pone reglas de negocio en triggers.
- **Una tabla de cierre o `ltree`.** Sobra para una lista que se lee entera.

## 3. Código a imitar

| Pieza | Modelo |
| --- | --- |
| `PositionTree` y sus pruebas | `src/Modules/Catalog/Modules.Catalog.Domain/ProductCategoryTree.cs` y `tests/Modules/Catalog/Modules.Catalog.UnitTests/ProductCategoryTreeTests.cs` |
| Error de dominio con mapa | `src/Modules/Hr/Modules.Hr.Domain/MedicalExam.cs` |
| `PositionRequest` | `UpdateTaxRateRequest` en `src/Modules/Catalog/Modules.Catalog.Application/CatalogDtos.cs` |
| `PositionChoices` | `src/Modules/Quotations/Modules.Quotations.Application/OperationCityChoices.cs` |
| Handlers de cargos y de áreas | `src/Modules/Hr/Modules.Hr.Application/SaveWorkplace.cs` |
| Transacción y candado | `src/Modules/Catalog/Modules.Catalog.Application/ICatalogUnitOfWork.cs`, `PriceListProvisioningLock` en `src/Modules/Catalog/Modules.Catalog.Application/BasePriceListProvisioning.cs` y `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/CatalogUnitOfWork.cs` |
| Las dos causas de una misma FK | `IsCategoryParentViolation` en `CatalogUnitOfWork.cs` |
| FK a la propia tabla | `ProductCategory.ParentId` en `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/CatalogDbContext.cs` |
| `GetOrgChart.cs` y `OrgChartReader` | `src/Modules/Hr/Modules.Hr.Application/MedicalExams/GetMedicalExamOverview.cs` y `src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/MedicalExamOverviewReader.cs` |
| Enmascarado de `OrgChartComposer` | `ComposePageAsync` en `src/Modules/Hr/Modules.Hr.Application/EmployeeDetailComposer.cs` |
| Purga | `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/CatalogTenantDataPurger.cs` |
| Prueba del candado | `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/BasePriceListProvisioningLockTests.cs` |
| Prueba del número de consultas | `CostQueryCounter` en `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductListVariantCostsApiTests.cs` |
| Prueba de la migración | `tests/Modules/Hr/Modules.Hr.IntegrationTests/EmployeeBankCodeMigrationTests.cs` |
| Pruebas HTTP | `tests/Modules/Hr/Modules.Hr.IntegrationTests/MedicalExamPersistenceApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el `Up` nunca borra datos; doble capa de tenant con 403; Backend for Frontend, con el motivo escrito en el DTO; mapeo de errores central; errores de base
  en Infrastructure, por nombre, y `23001` además de `23503`; auditoría en la misma transacción; TDD; tuteo; la línea `Session:`; ejecución por bloques.
- `.claude/rules/build-y-despliegue.md`: expand/contract, y la migración se genera con el factory de diseño.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica nueva va en unitarias; la espera sobre `pg_locks` filtra por `current_database()`.
- `.claude/rules/rrhh.md`: se lee antes de tocar el módulo. Aquí no hay PDF ni fechas de contrato.
- `AdvisoryLockNamespaces`: todo namespace de dos claves vive en ese catálogo, y el módulo declara un alias.
- `docs/glosario.md`: «Empleado», y los dos términos nuevos.
- `docs/atajos.md` del plugin `qcode-dev-ai`: la sección «Pruebas».

## 5. Archivos

Producción, en `src/Modules/Hr/`:

- `Modules.Hr.Domain/Position.cs`: `ReportsToId`, `Create` con los dos campos y `Update`; se quita `Rename`.
- `Modules.Hr.Domain/PositionTree.cs` (crear): puede reportar a, y ancestro visible más cercano.
- `Modules.Hr.Domain/PositionReportsToErrors.cs` (crear): los dos 422 con su clave.
- `Modules.Hr.Domain/HrErrorCodes.cs`: los dos códigos.
- `Modules.Hr.Application/HrSettingsRequests.cs`: `PositionRequest`; `NamedSettingRequest` queda sólo para áreas.
- `Modules.Hr.Application/PositionChoices.cs` (crear): lee los dos campos del cuerpo.
- `Modules.Hr.Application/SavePosition.cs` (crear): alta y edición de cargos.
- `Modules.Hr.Application/SaveNamedSetting.cs`: pierde los cargos en la Tarea 3 y pasa a ser `SaveArea.cs` en la 6.
- `Modules.Hr.Application/HrSettingsDtos.cs`: `PositionDto.ReportsToId`, al final.
- `Modules.Hr.Application/HrSettingsComposer.cs`: llena `ReportsToId` en sus dos armados.
- `Modules.Hr.Application/IHrSettingsRepository.cs`: `ListPositionsAsync`, y el comentario de `InUse`.
- `Modules.Hr.Application/IHrUnitOfWork.cs`: transacción, candado e `IHrTransaction`.
- `Modules.Hr.Application/PositionTreeLock.cs` (crear): alias del namespace.
- `Modules.Hr.Application/GetOrgChart.cs` (crear): consulta, DTO, puerto y handler.
- `Modules.Hr.Application/OrgChartComposer.cs` (crear): arma el organigrama.
- `Modules.Hr.Infrastructure/Persistence/HrDbContext.cs`: columna, FK e índice.
- `Modules.Hr.Infrastructure/Persistence/Migrations/<fecha>_AddPositionReportsTo.cs`, su `.Designer.cs` y `HrDbContextModelSnapshot.cs`: generados.
- `Modules.Hr.Infrastructure/Persistence/HrSettingsRepository.cs`: lista de cargos y «en uso» por el organigrama.
- `Modules.Hr.Infrastructure/Persistence/HrUnitOfWork.cs`: transacción, candado y las dos causas de la FK.
- `Modules.Hr.Infrastructure/Persistence/HrTenantDataPurger.cs`: suelta el jefe antes de borrar.
- `Modules.Hr.Infrastructure/Persistence/OrgChartReader.cs` (crear): las dos consultas.
- `Modules.Hr.Infrastructure/HrInfrastructureExtensions.cs`: registra el lector.
- `Modules.Hr.Api/HrEndpoints.cs`: `GET /org-chart`, y `POST` y `PUT /positions` con su propio cuerpo.

Fuera del módulo:

- `src/BuildingBlocks/BuildingBlocks.Application/AdvisoryLockNamespaces.cs`: `HrPositionTree = 20261139`.
- `src/Bootstrapper/Registration/HrRegistration.cs`: los handlers nuevos, y los de áreas con su nombre nuevo.

Pruebas:

- `tests/Modules/Hr/Modules.Hr.UnitTests/PositionTreeTests.cs` (crear): reglas del árbol.
- `tests/Modules/Hr/Modules.Hr.UnitTests/PositionChoicesTests.cs` (crear): ausente, `null`, valor e inválido.
- `tests/Modules/Hr/Modules.Hr.UnitTests/OrgChartComposerTests.cs` (crear): ocupantes, archivados, enmascarado y orden.
- `tests/Modules/Hr/Modules.Hr.UnitTests/OrganizationTests.cs`: `Update` en vez de `Rename`, y su versión.
- `tests/Modules/Hr/Modules.Hr.UnitTests/LegalParameterWriterTests.cs`: su doble de `IHrUnitOfWork` implementa los métodos nuevos.
- `tests/Modules/Hr/Modules.Hr.IntegrationTests/PositionReportsToApiTests.cs` (crear): escrituras, errores, candado, auditoría y «en uso».
- `tests/Modules/Hr/Modules.Hr.IntegrationTests/OrgChartApiTests.cs` (crear): la lectura por HTTP y su número de consultas.
- `tests/Modules/Hr/Modules.Hr.IntegrationTests/PositionReportsToMigrationTests.cs` (crear): la migración sobre un cargo existente.
- `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrPersistenceTests.cs`: las dos causas de la FK.
- `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrTenantDataPurgerTests.cs`: la siembra suma un cargo que reporta a otro.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/OpenApiRequestFieldsTests.cs`: las dos filas de `PositionRequest`.

Documentación:

- `docs/glosario.md`: «Cargo» y «Organigrama», en su orden alfabético.
- `README.md`: sección «RRHH: organigrama», después de la hoja de vida, con rutas, reglas, códigos y despliegue.
- `.claude/rules/rrhh.md`: todo camino nuevo que escriba `reports_to_id` con un valor toma `LockPositionTreeAsync` antes de leer.

No se tocan: `MedicalExams/SetPositionExamFrequency.cs`, `ArchiveSetting.cs`, `DeleteSetting.cs`, `HrSettingsValidators.cs` ni nada de `tests/ArchitectureTests/`.
`docs/estado.md` lo actualiza quien mergea.

## 6. Pasos

Dos bloques, un implementador y una revisión por bloque, un commit por tarea. RED y GREEN con evidencia literal; el RED de compilación no levanta contenedores. La
integración se filtra por nombre de prueba. Las pruebas HTTP usan `HrApiFixture` y un tenant propio (`NewTenantAsync`).

### Bloque 1: guardar a quién reporta

**Tarea 1. El cargo sabe a quién reporta** (CA-3)

1. Pruebas, en `PositionTreeTests`:
   - `APositionCannotReportToItself`: `hr.position.reports_to_cycle`, con `reportsToId` como única clave. También con el cargo archivado.
   - `APositionCannotReportToOneThatDependsOnIt`, `Theory` con profundidad 1, 2 y 5: `reports_to_cycle`.
   - `AnUnknownBossIsInvalid` y `AnArchivedBossIsInvalid`: `hr.position.reports_to_invalid`, con el mismo mensaje literal los dos.
   - `TheArchivedBossItAlreadyHadIsKept`: no lanza.
   - `ANewPositionCanReportToAnyActiveOne`: con `position` nula, no lanza; con jefe archivado, `reports_to_invalid`.
   - `ASiblingBranchIsAllowed`: pasar a otra rama no lanza.
   - `AStoredCycleDoesNotHangTheCheck`: con X e Y apuntándose entre sí, poner a Z bajo X termina sin lanzar.
   - `TheNearestVisibleSkipsHiddenOnes`: sube dos ocultos y da el visible; sin ninguno, `null`; con un ciclo de ocultos, `null`.

   Y en `OrganizationTests`:
   - `UpdatingAPositionChangesEverythingInOneVersion`: nombre, jefe y periodicidad cambian y la versión pasa de 1 a 2.
   - `APositionIsBornWithItsBossAndFrequencyAtVersionOne`.
   - `APositionRejectsAFrequencyOutOfRange`: con 0 y 37, `Create` y `Update` lanzan `hr.settings.exam_frequency_invalid`.
   - `ArchivingAndRenamingBumpTheVersion` pasa a usar `Update`.
2. RED: no compila. Cambio:

   ```csharp
   // Position
   public PositionId? ReportsToId { get; private set; }
   public static Position Create(
       PositionId id, Guid tenantId, string name, DateTimeOffset now, PositionId? reportsToId = null, int? examFrequencyMonths = null);
   public void Update(string name, PositionId? reportsToId, int? examFrequencyMonths, DateTimeOffset now);

   public static class PositionTree
   {
       public static void EnsureCanReportTo(IReadOnlyCollection<Position> tenantPositions, Position? position, PositionId reportsToId);
       public static PositionId? NearestVisible(
           IReadOnlyDictionary<PositionId, Position> positions, IReadOnlySet<PositionId> visible, PositionId? reportsToId);
   }

   public static class PositionReportsToErrors
   {
       public const string Field = "reportsToId";
       public static HrDomainException Invalid();
       public static HrDomainException Cycle();
   }

   // HrErrorCodes, 422
   public const string PositionReportsToInvalid = "hr.position.reports_to_invalid";
   public const string PositionReportsToCycle = "hr.position.reports_to_cycle";
   ```

   - `Create`, `Update` y `SetExamFrequency` comprueban el rango en un mismo método privado.
   - `SaveNamedSetting` llama a `Update` conservando jefe y periodicidad, hasta la Tarea 3.
   - La propiedad nueva se ignora en el modelo de EF hasta la Tarea 2, para que este commit no deje un cambio de modelo sin migración.
3. GREEN: `Modules.Hr.UnitTests`.

Commit: `feat(hr): let a position report to another one (963)`

**Tarea 2. La columna, la FK y la purga** (CA-1)

1. Pruebas:
   - `PositionReportsToMigrationTests.TheMigrationKeepsEveryPositionWithoutABoss`: baja a `20261230190304_AddEmployeeResume`, inserta por SQL un cargo activo con periodicidad 12 y
     uno archivado, sube, y afirma que los dos conservan nombre, periodicidad, `archived_at` y versión, con `reports_to_id` nulo.
   - `HrPersistenceTests.APositionKeepsItsBoss`: se guarda y se vuelve a leer en otro scope.
   - `HrPersistenceTests.DeletingAPositionThatAnotherJustStartedReportingToIsTheInUseConflict`: el cargo se carga y se marca para borrar, otro scope guarda uno que le reporta, y el guardado
     lanza `ResourceConflictException` con `hr.settings.in_use`.
   - `HrPersistenceTests.ReportingToAPositionThatWasJustDeletedIsInvalid`: guardar un cargo con un jefe que no existe lanza `HrDomainException` con `hr.position.reports_to_invalid` y la clave.
   - `HrTenantDataPurgerTests`: `SeedAsync` suma «Auxiliar», que reporta a «Analista»; la prueba que ya existe cubre el resto.
2. RED: la columna no existe. La siembra se hace con `Position.Create`, no por HTTP, que todavía no acepta el campo.
3. Cambio:
   - `ConfigurePosition`: `reports_to_id` con `PositionIdConverter`, `HasOne<Position>().WithMany().HasForeignKey(value => value.ReportsToId).OnDelete(DeleteBehavior.Restrict)` y
     `IX_positions_reports_to_id`.
   - `dotnet ef migrations add AddPositionReportsTo --project src/Modules/Hr/Modules.Hr.Infrastructure --context HrDbContext -o Persistence/Migrations`.
     Se lee el `Up` línea por línea: sólo `AddColumn` (`nullable: true`), `CreateIndex` y `AddForeignKey`. Con cualquier otra operación se para y se avisa.
   - `HrUnitOfWork`: `FK_positions_positions_reports_to_id` entra en `SettingReferenceForeignKeys`; después de esa rama, otra para la misma FK sin nada en `Deleted`, que lanza
     `PositionReportsToErrors.Invalid()`.
   - `HrTenantDataPurger`: `UPDATE hr.positions SET reports_to_id = NULL WHERE tenant_id = … AND reports_to_id IS NOT NULL`, antes del `DELETE`.
4. GREEN: esas pruebas. Si la de la purga pasa sin el `UPDATE`, se dice en la evidencia y el `UPDATE` va igual.

Commit: `feat(hr): store who each position reports to (963)`

**Tarea 3. `POST` y `PUT /hr/positions` aceptan el jefe y la periodicidad** (CA-2, CA-3, CA-5, CA-8)

1. Pruebas unitarias, en `PositionChoicesTests`:
   - `AnAbsentFieldKeepsWhatIsStored`, `ANullClearsIt` y `AValueIsRead`, para los dos campos.
   - `ABossThatIsNotAnIdIsInvalid`, `Theory` (`5`, `"abc"`, `{}`, `"\ud800"`): `hr.position.reports_to_invalid` con la clave `reportsToId`.
   - `AFrequencyThatIsNotBetween1And36IsInvalid`, `Theory` (`"12"`, `1.5`, `0`, `37`): `hr.settings.exam_frequency_invalid` con la clave `examFrequencyMonths`.
2. Pruebas HTTP, en `PositionReportsToApiTests`:
   - `CreatingWithABossAndAFrequencyAnswersBoth`: 201, versión 1, y `GET /hr/settings` dice lo mismo.
   - `CreatingWithOnlyANameHasNoBoss`: `reportsToId` y `examFrequencyMonths` en `null`.
   - `UpdatingOnlyTheNameKeepsBossAndFrequency`, y la versión sube en 1.
   - `ANullBossClearsItAndKeepsTheFrequency`, y `ANullFrequencyClearsItAndKeepsTheBoss`.
   - `UpdatingEverythingBumpsTheVersionOnce`: los tres campos en un `PUT`, de 1 a 2.
   - `ReportingToItselfOrToADescendantIsACycle`: 422 `hr.position.reports_to_cycle`, `errors` sólo con `reportsToId`, y nada cambió, tampoco la versión.
   - `ABossOfAnotherTenantAnswersLikeAnUnknownOne`: los dos responden 422 `hr.position.reports_to_invalid`; `code`, `detail` y `errors` son iguales y ninguno trae el id.
   - `AnArchivedBossIsRejectedUnlessItIsTheCurrentOne`: elegirlo es 422; reenviar el que ya tenía, 200.
   - `ARejectedBossSavesNothing`: un `PUT` con nombre nuevo y jefe inválido deja el nombre anterior.
   - `ThePutStillNeedsIfMatch`: 428 sin él y 412 con uno viejo, también con jefe en el cuerpo.
   - `AnotherTenantWriteIs403`: con otro tenant en la ruta y sin `If-Match`, 403.
   - `ATakenNameIsStill409`: con jefe en el cuerpo, `hr.settings.name_taken`.
   - `ChangingTheBossIsAudited`: los `changed_fields` de `hr.settings.updated` son exactamente `["reportsToId"]`, y no traen el id. Reenviar el mismo jefe con otro nombre audita sólo `name`.
   - Las dos filas de `PositionRequest` en `OpenApiRequestFieldsTests`: `reportsToId` (`string`, `uuid`) y `examFrequencyMonths` (`integer`, `int32`), no obligatorios.
3. RED: las unitarias no compilan; por HTTP los campos se ignoran. `UpdatingOnlyTheNameKeepsBossAndFrequency`, `ThePutStillNeedsIfMatch`, `AnotherTenantWriteIs403` y `ATakenNameIsStill409` pueden
   nacer en verde: protegen lo que no cambia, y se dice así.
4. Cambio:

   ```csharp
   public sealed record PositionRequest(string? Name)
   {
       [JsonFieldType(typeof(Guid))]
       public JsonElement ReportsToId { get; init; }

       [JsonFieldType(typeof(int))]
       public JsonElement ExamFrequencyMonths { get; init; }
   }

   internal static class PositionChoices
   {
       public static JsonFieldChoice<Guid> ReportsTo(JsonElement value);
       public static JsonFieldChoice<int> ExamFrequency(JsonElement value);
   }

   public sealed record CreatePositionCommand(Guid TenantId, PositionRequest Request) : ICommand<PositionDto>;
   public sealed record UpdatePositionCommand(Guid TenantId, Guid Id, PositionRequest Request, string? IfMatch) : ICommand<PositionDto>;

   // IHrSettingsRepository: sin seguimiento, archivados incluidos
   Task<IReadOnlyList<Position>> ListPositionsAsync(Guid tenantId, CancellationToken cancellationToken);

   public sealed record PositionDto(
       Guid Id, string Name, bool Archived, bool InUse, long Version, int? ExamFrequencyMonths = null, Guid? ReportsToId = null);
   ```

   - Los handlers siguen el orden de «Diseño», todavía sin transacción ni candado: los trae la Tarea 4 con su prueba.
   - El nombre se valida con `IValidator<NamedSettingRequest>` sobre `new NamedSettingRequest(request.Name)`.
   - Los handlers nuevos se registran en `HrRegistration`: sin eso responden 500.
   - `HrEndpoints` declara `Accepts<PositionRequest>`; los códigos HTTP declarados no cambian.
5. GREEN: las pruebas nuevas y las de `PutPositionWithOnlyNameKeepsExamFrequency`.

Commit: `feat(hr): accept the boss and the exam frequency when saving a position (963)`

**Tarea 4. Dos cambios a la vez no forman un ciclo** (CA-4)

1. Prueba, en `PositionReportsToApiTests`: `TwoSimultaneousChangesCannotCloseACycle`.
   - Una conexión propia abre una transacción, toma `pg_advisory_xact_lock(PositionTreeLock.Namespace, hashtext(tenant))` y pone A bajo B, sin confirmar.
   - Se lanza el `PUT` de B bajo A. Se espera, con tope, a verlo en `pg_locks` sin conceder, filtrando por `current_database()`; si termina antes, la prueba falla.
   - La conexión confirma. El `PUT` responde 422 `hr.position.reports_to_cycle`, y `GET /hr/settings` muestra A bajo B y B sin jefe.

   Y `SavingWithoutABossDoesNotWaitForTheTree`: con el candado tomado, un `PUT` con sólo el nombre responde 200.
2. RED: `PositionTreeLock` no existe; con sólo el alias, el `PUT` termina sin esperar y queda guardado el ciclo. La segunda nace en verde.
3. Cambio:

   ```csharp
   public interface IHrUnitOfWork
   {
       Task SaveChangesAsync(CancellationToken cancellationToken);
       Task<IHrTransaction> BeginTransactionAsync(CancellationToken cancellationToken);
       /// Exige una transacción abierta: el candado se suelta con ella.
       Task LockPositionTreeAsync(Guid tenantId, CancellationToken cancellationToken);
   }

   public interface IHrTransaction : IAsyncDisposable
   {
       Task CommitAsync(CancellationToken cancellationToken);
   }

   public static class PositionTreeLock
   {
       public const int Namespace = AdvisoryLockNamespaces.HrPositionTree;
   }
   ```

   - `LockPositionTreeAsync` lanza `InvalidOperationException` sin transacción.
   - En `UpdatePositionHandler`, el candado va antes de `FindPositionAsync`.
   - El comentario de `HrPositionTree` dice su segunda clave y que sigue la serie que no es fecha.
4. GREEN: las dos, y `AdvisoryLockNamespaceTests`.

Commit: `feat(hr): serialize the boss changes of a tenant (963)`

**Tarea 5. Un cargo con otros debajo está en uso** (punto 4 del contrato)

1. Pruebas, en `PositionReportsToApiTests`:
   - `DeletingAPositionThatAnotherReportsToIs409`: 409 `hr.settings.in_use`, y el cargo sigue. También si el que le reporta está archivado. Al quitarle el jefe, 204.
   - `APositionThatAnotherReportsToIsInUse`: `inUse` en `true` en `GET /hr/settings` y en la respuesta de su `PUT`; el de abajo sigue en `false`.
   - `ArchivingAPositionThatAnotherReportsToIsAllowed`: 200, y el de abajo conserva su `reportsToId` en `/hr/settings`.
2. RED: `inUse` llega en `false`. El 409 ya sale por la FK de la Tarea 2 y el archivado ya pasa: se dice en la evidencia.
3. Cambio: `ListAsync` suma los `ReportsToId` de los cargos ya cargados, sin otra consulta; `IsInUseAsync` suma una pregunta sobre `Positions`.
4. GREEN: las tres, y `UsageMarksSettingsInUse`.

Commit: `feat(hr): mark a position in use when another one reports to it (963)`

**Tarea 6. Las áreas en su propio archivo**

1. Sin prueba nueva: es un refactor. Lo cubren las de áreas de `HrSettingsApiTests` (crear, repetido, `If-Match`, 403, auditoría), en verde antes y después.
2. Cambio: `SaveNamedSetting.cs` pasa a `SaveArea.cs`, con `CreateAreaCommand(Guid TenantId, NamedSettingRequest Request)` y
   `UpdateAreaCommand(Guid TenantId, Guid Id, NamedSettingRequest Request, string? IfMatch)`, los dos `ICommand<AreaDto>`. Se quitan `NamedSettingKind`, `CreateNamedAsync` y `UpdateNamedAsync`.
   `NamedSettingRequest` y su validador conservan el nombre: el snapshot de claves no cambia.
3. GREEN: la clase `HrSettingsApiTests`, y las de la Tarea 3.

Commit: `refactor(hr): save the areas with their own commands (963)`

### Bloque 2: leer el organigrama

**Tarea 7. El armado del organigrama** (CA-7)

1. Pruebas, en `OrgChartComposerTests`, con «hoy» 2026-11-20:
   - `EachPositionListsItsCurrentHoldersByName`: tres personas en desorden salen ordenadas, con `{nombre} {apellido}` y sede; un cargo vacío trae `[]`.
   - `AHolderIsInThePositionInForceToday`: con un registro pasado y uno futuro, sale en el vigente y una sola vez; con un contrato que aún no empieza, en el primero.
   - `AnArchivedPositionWithHoldersIsShownArchived`.
   - `AnArchivedPositionWithoutHoldersIsSkippedAndItsReportsClimb`: con dos archivados seguidos, el de abajo responde el visible de arriba; sin ninguno, `null`.
   - `WithoutContractReadHoldersAreNullEverywhere`: `canReadContract` en `false`, `holders` nulo en todos, y el archivado con ocupantes sigue saliendo.
   - `PositionsAreSortedByNameIgnoringCase`.
2. RED: no compila. Cambio:

   ```csharp
   public sealed record OrgChartHolderDto(Guid EmployeeId, string Name, string Site);
   public sealed record OrgChartPositionDto(
       Guid Id, string Name, Guid? ReportsToId, int? ExamFrequencyMonths, bool Archived, long Version, IReadOnlyList<OrgChartHolderDto>? Holders);
   public sealed record OrgChartDto(bool CanReadContract, IReadOnlyList<OrgChartPositionDto> Positions);

   public sealed record OrgChartAssignment(
       EmployeeId EmployeeId, string FirstName, string LastName, PositionId PositionId, string SiteName, DateOnly EffectiveDate) : IEffectiveDated;
   public sealed record OrgChartSnapshot(IReadOnlyList<Position> Positions, IReadOnlyList<OrgChartAssignment> Assignments);

   internal static class OrgChartComposer
   {
       public static OrgChartDto Compose(OrgChartSnapshot snapshot, DateOnly today, bool canReadContract);
   }
   ```

   Los DTO llevan escrito por qué `reportsToId` es el ancestro visible (la pantalla no tiene que conocer los ocultos) y qué distingue `[]` de `null`.
3. GREEN: `Modules.Hr.UnitTests`.

Commit: `feat(hr): compose the org chart (963)`

**Tarea 8. `GET /hr/org-chart`** (CA-6, CA-7)

1. Pruebas, en `OrgChartApiTests`:
   - `TheOrgChartAnswersPositionsBossesAndHolders`: el JSON completo de dos cargos, uno bajo el otro, con una persona contratada; afirma todos los nombres de campo del contrato.
   - `TheHolderIsInTheSamePositionAsTheEmployeeList`: tras agregar un registro de cargo que ya rige, el cargo del organigrama es el `position` de `GET /hr/employees`, y también la sede.
   - `OnlyActiveEmployeesAreHolders`: un retirado y un desactivado no salen.
   - `WithoutContractReadNoHolderNameTravels`: con sólo `hr.employee.read`, 200, `canReadContract` en `false`, `holders` en `null` y el cuerpo no contiene el nombre de la persona.
   - `AnArchivedPositionStillHeldIsShownWithoutContractReadToo`.
   - `TheOrgChartRunsTheSameQueriesForAnySize`: con un interceptor sobre `HrDbContext`, por header, el número de comandos es mayor que cero e igual con 1 cargo y 1 persona que con 6 cargos y
     4 personas.
   - `ReadingNeedsEmployeeReadAndTheOwnTenant`: 403 sin el permiso y 403 con otro tenant en la ruta.
   - `AnotherTenantNeverShowsUp`: con dos tenants sembrados, cada uno ve sólo lo suyo.
2. RED: la ruta no existe, 404.
3. Cambio:

   ```csharp
   public sealed record GetOrgChartQuery(Guid TenantId) : IQuery<OrgChartDto>;

   public interface IOrgChartReader
   {
       Task<OrgChartSnapshot> ReadAsync(Guid tenantId, CancellationToken cancellationToken);
   }
   ```

   - El handler exige `hr.employee.read` con `HrAuthorization`, toma `today` de `ITenantClock` y `canReadContract` de `executionContext.HasPermission(HrPermissions.ContractRead)`.
   - `OrgChartReader`: `AsNoTracking`, el `tenantId` en las dos consultas, y primero los registros.
   - La ruta va con `RequireAuthorization(HrPermissions.EmployeeRead)`, cuya política ya existe. El handler y el lector se registran.
4. GREEN: las pruebas nuevas, por nombre.

Commit: `feat(hr): serve the org chart in one read (963)`

**Tarea 9. Documentación y cierre**

1. `docs/glosario.md`, `README.md` y `.claude/rules/rrhh.md`, con lo que dice «Archivos». Sin prueba: es documentación.
2. GREEN: `Modules.Hr.UnitTests` y `ArchitectureTests` completos; y las clases `PositionReportsToApiTests`, `OrgChartApiTests`, `PositionReportsToMigrationTests`, `HrSettingsApiTests`, `HrPersistenceTests`,
   `HrTenantDataPurgerTests`, `MedicalExamPersistenceApiTests` y `OpenApiRequestFieldsTests`.
3. `.\scripts\test-feature.ps1 -DryRun`, y se reportan sus avisos. No debe salir «Requiere autorización del owner»; si sale, se para y se avisa.

Commit: `docs(hr): document the org chart (963)`

### Cobertura

| Criterio | Pruebas |
| --- | --- |
| CA-1 | `TheMigrationKeepsEveryPositionWithoutABoss`, y la lectura del `Up` en la Tarea 2 |
| CA-2 | `UpdatingOnlyTheNameKeepsBossAndFrequency`, `ANullBossClearsItAndKeepsTheFrequency` |
| CA-3 | `APositionCannotReportToItself`, `APositionCannotReportToOneThatDependsOnIt`, `ReportingToItselfOrToADescendantIsACycle` |
| CA-4 | `TwoSimultaneousChangesCannotCloseACycle` |
| CA-5 | `ABossOfAnotherTenantAnswersLikeAnUnknownOne` |
| CA-6 | `TheOrgChartRunsTheSameQueriesForAnySize` |
| CA-7 | `WithoutContractReadHoldersAreNullEverywhere`, `WithoutContractReadNoHolderNameTravels` |
| CA-8 | `ChangingTheBossIsAudited` |

## 7. Atajos prohibidos

Ninguno está aprobado en la tarjeta. Los que ésta tienta:

- Sumar los campos a `NamedSettingRequest`, o usar `Guid?` e `int?` y perder la diferencia entre ausente y `null`.
- Confiar en `If-Match` para el ciclo, o tomar el candado después de leer el cargo o la lista.
- Comprobar sólo el jefe directo, o poner un tope de profundidad que la tarjeta no pide.
- Buscar al jefe por id sin el tenant, o responder distinto cuando es de otro tenant.
- Copiar en SQL la regla de vigencia, o en el lector la de los archivados.
- Una consulta por cargo o por persona, o cargar los empleados con todo su historial.
- Enmascarar en el frontend, u ocultar los archivados con ocupantes a quien no lee contratos.
- Poner `ON DELETE SET NULL` para que el borrado pase: el contrato pide 409.
- Escribir a mano la migración, o meterle un `Sql` que asigne jefes.
- Atrapar `DbUpdateException` en el handler, o discriminar sólo por `SqlState`.
- Tocar `ValidationErrorKeys.snapshot.txt` o cualquier otra prueba de arquitectura.
- Probar la carrera con dos `PUT` lanzados a la vez y esperar que se crucen, o con una espera fija.
- Un valor esperado calculado con `OrgChartComposer` o `PositionTree` dentro de la prueba.
- Adelantar el filtro por empresa, la exportación o la importación.

## 8. Lo que queda al criterio del implementador

- Nombres de métodos privados y de ayudantes de prueba, y cómo se arman los `Theory`, sin perder ningún caso.
- La forma de las dos consultas de `OrgChartReader`, mientras sean dos y en ese orden.
- Si `CreatePositionHandler` y `UpdatePositionHandler` comparten un método privado o una clase interna para resolver al jefe.
- Dónde vive el contador de consultas dentro del proyecto de pruebas.
- La redacción de comentarios, README y regla, en español y tuteando.

No queda a su criterio: los campos y su orden en los DTO, los códigos, las claves y sus mensajes, el orden de las comprobaciones, el candado y su lugar, el contenido del `Up` ni las
decisiones de «Diseño».
