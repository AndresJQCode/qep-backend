# 950 - Hoja de vida: adjuntar, ver y quitar el PDF en la ficha del empleado

- **Tarjeta:** 950 (`[backend]`, https://trello.com/c/cacNxfNR) · **Rama:** `feature/employee-resume-950` (sale de `develop` `2268b3611`)
- **Rebanada:** 1 de 2. La 2 es la tarjeta 952 (`resumeFileId` en `POST /employees`).

## Qué y por qué

El pedido, copiado de la tarjeta:

> **Qué y por qué.** RRHH necesita guardar la hoja de vida de cada empleado como un PDF en su ficha. Hoy el módulo sólo guarda PDF ligados a
> contratos y exámenes, y las rutas del contrato exigen permisos de contrato, que no tiene quien sólo gestiona empleados. Necesidad:
> https://trello.com/c/6RrNWvVz. Rebanada 1 de 2.
>
> **Contrato aprobado por el owner** (2026-12-30, https://trello.com/c/6RrNWvVz), rutas bajo `/hr`:
> - Rutas:
>   - `POST /employees/resume/upload-session` (propuesto), con `hr.employee.read` y `hr.employee.manage`. Recibe `fileName`, `mimeType` y
>     `sizeBytes`; responde `fileId`, `uploadUrl` y `headers`, como las subidas actuales.
>   - `PUT /employees/{employeeId}/resume` (propuesto), con `hr.employee.read` y `hr.employee.manage`. Recibe `{ fileId }`; `null` la quita. Sin
>     `If-Match`; responde la ficha completa y sube la versión del empleado.
>   - `GET /employees/{employeeId}/resume` (propuesto), con `hr.employee.read`. Responde el enlace firmado `url`, válido 5 minutos.
> - Campos: `employee.resume` en la ficha (ya existe, cambia): `{ fileId, fileName }`, o `null` si no tiene.
> - Historial (propuesto): acción `ResumeUpdated`, categoría `Personal`, campo `resume` con el archivo anterior y el nuevo.
> - Errores (ya existen, no cambian): 422 `hr.file.invalid`, `hr.file.not_found` y `hr.file.rejected`; 404 `hr.employee.not_found`, y
>   `hr.file.not_found` al pedir una que no hay; 403 sin permiso.
> - Lo que no cambia: los demás PDF de RRHH, sus rutas y permisos; el listado y la importación por Excel.

Criterios de aceptación, copiados de la tarjeta (la numeración es de este spec):

- **CA-1.** Quien sólo tiene `hr.employee.read` la ve, y recibe 403 al adjuntar o quitar.
- **CA-2.** Un archivo inexistente, de otro espacio de trabajo o rechazado responde 422 y conserva la hoja de vida anterior.
- **CA-3.** Al quitarla o eliminar el empleado, el PDF se borra del almacenamiento; mientras esté en uso, nunca.
- **CA-4.** Se puede adjuntar y quitar en empleados retirados o desactivados, y tenerla no impide eliminar un empleado recién creado.
- **CA-5.** La migración sólo añade columnas opcionales.
- **CA-6.** El historial la muestra también sin permisos de contrato.

**CA-5 no se cumple a la letra.** El contrato pide la acción `ResumeUpdated`, y `hr.employee_activity` tiene un CHECK
(`CK_employee_activity_action`) con la lista de acciones. La migración añade dos columnas opcionales y su índice, y además amplía ese CHECK.
No borra ni cambia ningún dato y ninguna fila guardada lo incumple. Es lo mismo que hicieron `AddMedicalExamActivity` y `AddAssignmentEditActivity`.

Fuera: adjuntarla al crear (952). Aplazado: que el empleado suba la suya, versiones anteriores, Word y campos de estudios o experiencia.

Escenarios: ninguno. Decisiones pendientes del owner: ninguna. Habilita: https://trello.com/c/IkWb6vf1

Prototipo: no hay

Necesidad: https://trello.com/c/6RrNWvVz

Evidencia: ninguna

## Diseño

Todo en el módulo Hr, más su registro en Bootstrapper. Storage no cambia: el PDF sigue siendo un `HrDocument` y lo purga `HrDocumentPurge`. Sin
permisos, códigos de error ni validadores nuevos.

Lo que dice la tarjeta se verificó en `2268b3611` y es correcto. Una precisión: lo que «ya existe» es la ficha (`EmployeeDto`); el campo `resume` es nuevo.

Términos, copiados de la tarjeta:

- **Hoja de vida** (`Resume`): documento PDF con la trayectoria laboral y académica de un **Empleado**. _Evitar:_ currículum, CV. `nuevo`

### Piezas

| Capa | Pieza | Patrón |
| --- | --- | --- |
| Domain | `Employee.ResumeFileId`, `ResumeFileName`, `Resume` (calculada) y `SetResume` | `Payment` y `SetContractDocument` del mismo agregado; termina en `Touch` |
| Domain | `HrActivityAction.ResumeUpdated` | Un miembro al final del enum |
| Application | `OpenEmployeeResumeUploadSession`, `SetEmployeeResume`, `GetEmployeeResume` | Un archivo por caso de uso, con `HrAuthorization.EnsureAsync` antes de leer |
| Application | `HrDocumentAttachment.ResolveUnusedAsync` | Resuelve el archivo y rechaza el que ya tiene dueño; lo reutiliza la 952 |
| Application | `HrDocumentUploads.OpenAsync` | El cuerpo que hoy repiten los dos handlers de subida, extraído |
| Application | `HrDocumentKind.Resume` | Declara su permiso en `HrDocumentKindPermissions` |
| Infrastructure | Mapeo, migración `AddEmployeeResume`, `HrDocumentUsage`, `HrUnitOfWork` | Traducción de la base en Infrastructure, por nombre de índice |
| Api | `EmployeeResumeEndpoints` | `MedicalExamEndpoints` |
| Bootstrapper | `HrRegistration` | Los tres handlers, a mano |

### Base de datos

En `hr.employees`: `resume_file_id uuid NULL` y `resume_file_name varchar(260) NULL`. Índice único parcial `IX_employees_resume_file_id` sobre
`resume_file_id`, con `resume_file_id IS NOT NULL`. Sirve a las preguntas de `HrDocumentUsage` y garantiza que dos empleados no compartan archivo.

El nombre lleva 260 y no 255 como las otras tablas de Hr: Storage admite nombres de hasta 260 y uno más largo que la columna sería un 500.

### Adjuntar y quitar

Orden de `SetEmployeeResumeHandler`:

1. Autoriza: `hr.employee.read` y `hr.employee.manage`. Otro tenant en la ruta es 403, nunca 404.
2. Carga el empleado por tenant e id; si no está, 404 `hr.employee.not_found`. No mira su estado.
3. `HrDocumentAttachment.ResolveUnusedAsync`:
   - `null` devuelve `null`.
   - Si no es la hoja de vida actual de este empleado, pregunta a `IHrDocumentUsage.FindUsedAsync`. Uno que ya use cualquier registro de Hr es 422
     `hr.file.not_found`, sin llamar a Storage.
   - Lo demás lo decide `ResolveAsync`, como hoy: inexistente, ajeno o sin subir es 422 `hr.file.not_found`; rechazado, 422 `hr.file.rejected`.
4. `employee.SetResume(document, now)`: siempre sube la versión.
5. `documentReleases.PublishIfAny(HrReleasedFiles.Replaced(anterior, nuevo))`.
6. Historial, sólo si hay cambio; auditoría `hr.employee.resume_updated`, con nombres de campos y nunca el nombre del archivo.
7. Un solo `SaveChangesAsync`, y responde con `EmployeeDetailComposer`, enmascarado según `hr.contract.read`.

Todo lo que puede fallar por el archivo ocurre antes de mutar: la hoja de vida anterior queda intacta.

`ActivityChanges.ResumeUpdated` compara el **id** y no sólo el nombre: reemplazar `hoja.pdf` por otro `hoja.pdf` es un cambio y se lista. No va como
sensible, y la categoría `Personal` ya la ve quien sólo tiene `hr.employee.read`.

### Ver

`GetEmployeeResumeHandler` exige `hr.employee.read`, carga el empleado y firma **el archivo guardado en su ficha**; la ruta no recibe un `fileId`. Sin
hoja de vida, o si Storage ya no la tiene disponible, es 404 `hr.file.not_found`.

`GET /files/{fileId}` no cambia: su ruta sigue pidiendo `hr.contract.read`. Con una hoja de vida exige además `hr.employee.read`. Sin declarar el
tipo, respondería 404, o 500 si se declara sin permisos.

### Un archivo, un dueño

El riesgo: quien gestiona empleados sin leer contratos ni exámenes manda en el `PUT` el `fileId` de un contrato o de un certificado, y el `GET` se lo
firma. `IHrDocumentStore.CompleteAsync` no lo frena, porque todos los PDF de Hr tienen el mismo dueño en Storage. Lo frena el paso 3. Responde
`hr.file.not_found` y no un código propio, para no revelar que el archivo existe.

- **Dos empleados a la vez con el mismo archivo:** los dos pasan la consulta y el índice único rechaza al segundo. `HrUnitOfWork` lo traduce al mismo
  422.
- **Un contrato y una hoja de vida a la vez con el mismo archivo:** no hay índice entre tablas, así que queda una ventana. Exige conocer el `fileId`
  (un UUID que sólo ve quien lo subió) antes de que su contrato se confirme. Se acepta.
- **Al revés, ligar una hoja de vida a un contrato por las rutas de contrato:** sigue siendo posible, porque esas rutas no cambian. No abre nada
  indebido (pide permisos de contrato y de empleado) y la purga no lo borra mientras uno de los dos lo use.

### Carreras con la purga

- **Adjuntar mientras se purga el mismo archivo.** Sólo le pasa a uno ya soltado, o a una subida de más de 24 h sin guardar. Lo resuelve el protocolo de
  `HrDocumentPurge`: pregunta, marca `Deleted`, confirma y vuelve a preguntar. Un adjunto posterior a la marca recibe 422 `hr.file.not_found`; uno
  anterior lo devuelve a `Available`. Queda la ventana residual que el owner ya aceptó para todo PDF de Hr (spec 2026-11-26). No se abre otra.
- **Dos `PUT` a la vez sobre el mismo empleado, o un `PUT` y un `DELETE`.** `Employee.Version` es token de concurrencia: el segundo recibe 412
  `concurrency.conflict` y no publica nada. Es lo que ya hacen las escrituras sin `If-Match` del contrato. El archivo del perdedor, si nadie lo guardó,
  lo recoge el barrido diario.

### Despliegue: pods viejos

La migración es aditiva y no necesita corte. Backend primero, después el frontend. Durante el rollout, un pod viejo:

- **No borra la columna al escribir.** EF sólo actualiza lo que cambió.
- **No suelta la hoja de vida al eliminar un empleado.** El PDF queda huérfano y lo recoge el barrido diario.
- **No conoce la columna al purgar.** Su barrido sólo mira archivos de más de 24 h, y una hoja de vida se sube después de empezar el rollout, así que no
  la alcanza. Su consumidor de avisos sólo mira ids soltados: el único caso malo es soltar un archivo y volver a adjuntar ese mismo `fileId` dentro del
  rollout. La pantalla abre una subida nueva cada vez.
- **No conoce la acción `ResumeUpdated`.** El historial de un empleado con esa entrada puede fallar en un pod viejo hasta que termine el rollout, igual que
  con las acciones de cargo y lugar.

**El rollback sí es peligroso.** Volver a una versión sin la columna en `HrDocumentUsage`, con hojas de vida de más de 24 h, hace que el barrido (diez
minutos después de arrancar) las trate como huérfanas y las borre de R2 sin recuperación. Pasa con cualquier tabla nueva con PDF de Hr. Por eso el
bloque 1 (columna, migración y protección) va antes y sirve solo: **si hay que volver atrás, se vuelve al final del bloque 1, nunca más atrás**. Se
escribe en la regla de RRHH y en el README, y se avisa al owner en el comentario de cierre.

El `Up` no borra datos: dos `ADD COLUMN`, un índice y reemplazar un CHECK por uno más amplio. El `Down` quita las columnas y falla si ya hay entradas
`ResumeUpdated`, como sus precedentes.

### Decisiones

`Decisión tomada: la migración amplía además CK_employee_activity_action y crea un índice, aunque CA-5 dice sólo columnas opcionales; alternativa: registrar la acción como PersonalDataUpdated, sin tocar el CHECK; se deshace con: una migración que devuelva el CHECK, antes de que haya entradas ResumeUpdated; fuente: el contrato aprobado pide ResumeUpdated, y HrDbContext.ConfigureActivity limita la columna a los miembros del enum.`

`Decisión tomada: un archivo que ya usa cualquier registro de Hr responde 422 hr.file.not_found al adjuntarlo como hoja de vida; alternativa: permitirlo, como entre los PDF de contrato; se deshace con: llamar ResolveAsync en vez de ResolveUnusedAsync; fuente: HrDocumentStore.CompleteAsync acepta cualquier HrDocument del tenant, y el GET lo firmaría sin permisos de contrato ni médicos.`

`Decisión tomada: el índice de resume_file_id es único y su violación se traduce al mismo 422; alternativa: un índice simple como los de las otras cinco tablas; se deshace con: una migración que lo recree sin unicidad; fuente: la consulta previa no cubre dos escrituras a la vez, y MedicalExamUniqueIndex en HrUnitOfWork es el precedente.`

`Decisión tomada: el GET no vuelve a clasificar el archivo con FindKindsAsync; alternativa: exigir el permiso de cada tipo, como GET /files; se deshace con: agregar esa consulta en GetEmployeeResumeHandler; fuente: si alguien liga la hoja de vida a un contrato, quien sólo tiene hr.employee.read dejaría de verla, contra CA-1.`

`Decisión tomada: reenviar el mismo archivo, o quitar la que no hay, responde 200, sube la versión y no escribe historial; alternativa: no guardar nada; se deshace con: salir antes de SetResume; fuente: el contrato dice que el PUT sube la versión, y UpdateEmployeePaymentHandler hace lo mismo.`

`Decisión tomada: el historial compara el id del archivo y guarda los nombres; alternativa: comparar sólo los nombres, como DocumentAttached; se deshace con: quitar alwaysList; fuente: con el mismo nombre, Change devuelve null y el reemplazo no quedaría registrado.`

`Decisión tomada: la acción de auditoría es hr.employee.resume_updated, sobre el recurso employee; alternativa: reutilizar hr.employee.updated; se deshace con: cambiar la constante; fuente: HrAuditActions tiene una acción por escritura (payment_updated, document_updated) y el contrato no la nombra.`

`Decisión tomada: resume_file_name admite 260 caracteres; alternativa: 255, como las otras tablas de Hr; se deshace con: nada, sobra espacio; fuente: FileUploadPolicy y FileResource.Name admiten 260.`

`Decisión tomada: la hoja de vida sigue siendo FileOwnerType.HrDocument; alternativa: un dueño propio en Storage; se deshace con: un tipo nuevo y mover los archivos; fuente: la tarjeta pide declararla en HrDocumentUsage, y la purga, el barrido y la eliminación de la empresa ya cubren HrDocument.`

`Decisión tomada: el cuerpo repetido de abrir una subida se extrae y lo usan los tres handlers; alternativa: copiarlo por tercera vez; se deshace con: devolver el cuerpo a cada handler; fuente: OpenHrUploadSessionHandler y OpenMedicalExamUploadSessionHandler son iguales salvo los permisos.`

### Alternativas descartadas

- **Camino corto: reutilizar `/files/upload-session` y `PUT …/document`.** Exigen permisos de contrato, que es justo el problema.
- **Camino corto: relajar los permisos de `/files/*`.** Abriría los contratos a quien sólo ve empleados.
- **Camino corto: copiar el patrón de exámenes sin comprobar el dueño.** Deja abrir un contrato por la ruta de hoja de vida.
- **Una tabla `employee_documents`.** Sirve para versiones o varios documentos, que están aplazados.
- **Borrar el PDF de R2 desde Hr.** La regla de RRHH lo prohíbe: Hr avisa y Storage decide.
- **Un candado entre tablas para la carrera con contratos.** Obligaría a tocar las rutas de contrato, que no cambian.

### Lo que queda fuera

Leído en el código, sin reproducir. Quien coordina decide si abre tarjeta:

- `document_file_name` admite 255 en contratos y registros, y Storage hasta 260: un nombre de 256 a 260 sería un 500 ahí.
- `HrDocumentStore` no traduce `storage.file.name_invalid` ni `storage.file.name_too_long`: esas subidas responden 422 con el código de Storage y no con
  `hr.file.invalid`. La hoja de vida lo hereda.

## Código a imitar

| Pieza | Modelo |
| --- | --- |
| `Employee.SetResume` y `Resume` | `SetPayment` y `Payment` en `src/Modules/Hr/Modules.Hr.Domain/Employee.cs` |
| `SetEmployeeResume.cs` | `src/Modules/Hr/Modules.Hr.Application/UpdateEmployeePayment.cs` (historial, auditoría y respuesta) y `src/Modules/Hr/Modules.Hr.Application/MedicalExams/SetMedicalExamDocument.cs` (archivo y aviso) |
| `GetEmployeeResume.cs` | `GetMedicalExamDocumentHandler`, en ese mismo archivo |
| `OpenEmployeeResumeUploadSession.cs` | `src/Modules/Hr/Modules.Hr.Application/MedicalExams/OpenMedicalExamUploadSession.cs` |
| `EmployeeResumeEndpoints.cs` | `src/Modules/Hr/Modules.Hr.Api/MedicalExamEndpoints.cs` |
| Índice único y su traducción | `HrDbContext.MedicalExamUniqueIndex` en `src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/HrDbContext.cs` y `HrUnitOfWork.cs` |
| Migración | `src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/Migrations/20261127010945_AddAssignmentEditActivity.cs` |
| Rama de `HrDocumentUsage` | La de `MedicalExams`, que filtra por su propio `tenant_id` |
| Pruebas HTTP | `tests/Modules/Hr/Modules.Hr.IntegrationTests/MedicalExamDocumentApiTests.cs` y `HrDocumentReleaseApiTests.cs` |

## Reglas del repo que aplican

- `CLAUDE.md`: doble capa de tenant con 403, auditoría y outbox en la misma transacción, errores de base en Infrastructure, el `Up` no borra datos, TDD,
  tuteo y la línea `Session:`.
- `.claude/rules/rrhh.md`: una tabla con un PDF entra en `FindUsedAsync`, `FindKindsAsync` y `HrDocumentReferencesTests`; quien suelta un PDF publica
  `documents-released` y no lo borra; eliminar la empresa no pasa por ahí.
- `.claude/rules/storage-r2.md`: el barrido de huérfanos y las URL firmadas (`AbsoluteUri`).
- `.claude/rules/build-y-despliegue.md`: expand/contract y `dotnet ef` con el factory de diseño.
- `.claude/rules/sql-entre-modulos.md`: nadie lee `hr.employees.resume_file_id` por nombre desde fuera; Storage pregunta por el puerto.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre.
- `docs/atajos.md` del plugin `qcode-dev-ai`: la sección «Pruebas».

## Archivos

Producción, en `src/Modules/Hr/`:

- `Modules.Hr.Domain/Employee.cs`: las dos propiedades, `Resume` y `SetResume`.
- `Modules.Hr.Domain/HrActivityAction.cs`: `ResumeUpdated`, al final.
- `Modules.Hr.Application/OpenEmployeeResumeUploadSession.cs` (crear): abre la subida con permisos de empleado.
- `Modules.Hr.Application/SetEmployeeResume.cs` (crear): adjunta, reemplaza o quita.
- `Modules.Hr.Application/GetEmployeeResume.cs` (crear): firma el enlace.
- `Modules.Hr.Application/HrDocumentUploads.cs` (crear): el cuerpo común de abrir una subida.
- `Modules.Hr.Application/OpenHrUploadSession.cs` y `MedicalExams/OpenMedicalExamUploadSession.cs`: lo usan; mismos permisos y respuestas.
- `Modules.Hr.Application/HrDocumentAttachment.cs`: `ResolveUnusedAsync`.
- `Modules.Hr.Application/IHrDocumentUsage.cs`: `HrDocumentKind.Resume` y los comentarios que dicen «cinco tablas».
- `Modules.Hr.Application/HrDocumentKindPermissions.cs`: `Resume` exige `hr.employee.read`.
- `Modules.Hr.Application/HrReleasedFiles.cs`: `OfEmployee` incluye la hoja de vida. `DeleteEmployee.cs` no cambia: ya lo llama.
- `Modules.Hr.Application/ActivityChanges.cs`: `ResumeUpdated`.
- `Modules.Hr.Application/HrLabels.cs`: etiqueta `Hoja de vida`.
- `Modules.Hr.Application/HrAuditActions.cs`: `EmployeeResumeUpdated`.
- `Modules.Hr.Application/HrDtos.cs`: `EmployeeDto` suma `FileRefDto? Resume`, después de `Payment`.
- `Modules.Hr.Application/HrRequests.cs`: sólo el comentario de `DocumentRequest`, que el `PUT` reutiliza.
- `Modules.Hr.Application/EmployeeDetailComposer.cs`: la llena siempre, sin mirar `canReadContract`.
- `Modules.Hr.Infrastructure/Persistence/HrDbContext.cs`: columnas, índice y su constante; ignora `Resume`.
- `Modules.Hr.Infrastructure/Persistence/HrDocumentUsage.cs`: `employees` en `FindUsedAsync` y en `FindKindsAsync`.
- `Modules.Hr.Infrastructure/Persistence/HrUnitOfWork.cs`: traduce el índice.
- `Modules.Hr.Infrastructure/Persistence/Migrations/<fecha>_AddEmployeeResume.cs` y su `.Designer.cs` (crear), y `HrDbContextModelSnapshot.cs`.
- `Modules.Hr.Api/EmployeeResumeEndpoints.cs` (crear): las tres rutas.
- `Modules.Hr.Api/HrEndpoints.cs`: `group.MapEmployeeResume()`.

En `src/Bootstrapper/`:

- `Registration/HrRegistration.cs`: los tres handlers.

Pruebas, en `tests/Modules/Hr/`:

- `Modules.Hr.UnitTests/EmployeeLifecycleTests.cs`, `ActivityChangesTests.cs`, `HrLabelsTests.cs`, `HrReleasedFilesTests.cs`,
  `HrDocumentKindPermissionsTests.cs` y `GetHrFileDownloadUrlHandlerTests.cs`: los casos de la hoja de vida.
- `Modules.Hr.IntegrationTests/HrPersistenceTests.cs`: ida y vuelta, y el índice único.
- `Modules.Hr.IntegrationTests/HrDocumentReferencesTests.cs`: la sexta tabla; las pruebas con «Five» en el nombre pasan a «Six».
- `Modules.Hr.IntegrationTests/EmployeeResumeApiTests.cs` (crear): el contrato HTTP.
- `Modules.Hr.IntegrationTests/HrDocumentReleaseApiTests.cs`: qué se suelta.

Snapshots: sólo `HrDbContextModelSnapshot.cs`. `ValidationErrorKeys.snapshot.txt` no cambia (no hay validador nuevo) y el repo no guarda uno de OpenAPI.

Documentación:

- `README.md`: sección «RRHH: hoja de vida del empleado» y, en «PDF de RRHH liberados», las seis tablas.
- `.claude/rules/rrhh.md`: seis tablas, el nombre nuevo de la prueba, `SetEmployeeResumeHandler` entre quienes publican, el archivo con un solo dueño y
  hasta dónde se puede volver atrás.
- `docs/glosario.md` y `docs/estado.md` los actualiza quien cierra, no el implementador.

## Pasos

Dos bloques, un commit por tarea. RED y GREEN con evidencia literal; un RED de compilación no levanta contenedores. La integración se filtra por nombre de
prueba. Las clases tocadas corren completas una vez, al final de cada bloque.

### Bloque 1: guardar y proteger

Al terminar, ninguna ruta la escribe, pero la purga ya la respeta. Es el punto de rollback.

**Tarea 1. El empleado guarda su hoja de vida** (CA-4, CA-5)

1. Pruebas unitarias:
   - `EmployeeLifecycleTests.TheResumeIsSetReplacedAndRemoved`: con `hoja-1.pdf`, `hoja-2.pdf` y `null`. Afirma `Resume`, los dos campos y que la versión
     sube cada vez.
   - `EmployeeLifecycleTests.TheResumeCanChangeOnARetiredOrDeactivatedEmployee`, `Theory`: adjunta y quita; el estado no cambia.
   - `EmployeeLifecycleTests.ANewHireWithAResumeCanBeDeleted`: `CanDelete` es `true` y `EnsureDeletable` no lanza.
   - `EmployeeLifecycleTests.UpdatingTheProfileKeepsTheResume`.
   - `ActivityChangesTests.AResumeChangeIsVisibleAndNamesBothFiles`: de `hoja-1.pdf` a `hoja-2.pdf`. Un cambio `resume` con los dos nombres y `Sensitive`
     en `false`.
   - `ActivityChangesTests.ReplacingAResumeWithTheSameNameIsStillListed`: ids distintos, los dos `hoja.pdf`: un cambio.
   - `ActivityChangesTests.TheSameResumeListsNothing`: el mismo id, y `null` a `null`.
   - `HrLabelsTests`: `ResumeUpdated` es `Hoja de vida`.
2. Pruebas de persistencia, en `HrPersistenceTests`:
   - `TheResumeRoundTrips`: guarda un nombre de 260 caracteres y una entrada `ResumeUpdated`; al leer vuelven iguales.
   - `TwoEmployeesCannotShareAResumeFile`: el segundo guardado lanza `HrDomainException` con `hr.file.not_found`. Dos empleados sin hoja de vida se
     guardan.
3. RED: no compila. Cambio:

   ```csharp
   // Employee
   public Guid? ResumeFileId { get; private set; }
   public string? ResumeFileName { get; private set; }
   public DocumentRef? Resume => ResumeFileId is { } id ? new DocumentRef(id, ResumeFileName ?? string.Empty) : null;
   public void SetResume(DocumentRef? resume, DateTimeOffset now);

   // ActivityChanges
   public static IReadOnlyList<ActivityChange> ResumeUpdated(DocumentRef? before, DocumentRef? after) => Collect([
       Change("resume", before?.FileName, after?.FileName, alwaysList: before?.FileId != after?.FileId)]);

   // HrDbContext
   internal const string EmployeeResumeIndex = "IX_employees_resume_file_id";
   ```

   - El enum, el mapeo y la migración van en el mismo commit: separados, el modelo y la base no coinciden.
   - Genera la migración con `dotnet ef migrations add AddEmployeeResume --project src/Modules/Hr/Modules.Hr.Infrastructure --context HrDbContext -o Persistence/Migrations`.
     Lee el `Up`: dos `AddColumn` con `nullable: true`, un `CreateIndex` único con filtro, y quitar y volver a crear `CK_employee_activity_action`. Cualquier
     otra operación es un error del cambio.

Commit: `feat(hr): store the resume of an employee (950)`

**Tarea 2. La purga respeta la hoja de vida** (CA-3)

1. Pruebas unitarias:
   - `HrReleasedFilesTests.DeletingAnEmployeeReleasesItsResume`: con contrato y hoja de vida, los dos ids; sólo con hoja de vida, el suyo.
   - `HrDocumentKindPermissionsTests.ResumeNeedsEmployeeRead`: literal `["hr.employee.read"]`.
   - `GetHrFileDownloadUrlHandlerTests.AResumeFileAlsoNeedsEmployeeRead`: sólo con `hr.contract.read` es 403 y no firma; con los dos, firma.
2. Pruebas de integración, en `HrDocumentReferencesTests`. Todavía no hay ruta: adjunta con `IEmployeeRepository`, `SetResume` e `IHrUnitOfWork`.
   - `EachOfTheSixTablesKeepsItsFile`: el sexto id aparece como usado; desde otro tenant, ninguno.
   - `EachOfTheSixTablesHasItsKind`: `[Resume]`; desde otro tenant, vacío.
   - `TheSixIndexesExist`: suma `IX_employees_resume_file_id`, que no sigue el patrón `_document_file_id`.
3. Cambio: `HrDocumentKind.Resume`; en `HrDocumentUsage`, `employees` (ya filtrado por tenant) en el `Union` y en los tipos; el caso en
   `HrDocumentKindPermissions`; y `employee.ResumeFileId` en `HrReleasedFiles.OfEmployee`.

Commit: `feat(hr): keep the resume of an employee out of the purge (950)`

### Bloque 2: las rutas

Pruebas HTTP en `EmployeeResumeApiTests` (`IClassFixture<HrApiFixture>`), salvo donde se diga. «Lector» es un cliente con sólo `hr.employee.read`;
«gestor», con `hr.employee.read` y `hr.employee.manage`, sin contratos ni exámenes.

**Tarea 3. Abrir la subida** (CA-1)

1. Pruebas:
   - `TheManagerOpensAnUploadSession`: 200 con `fileId`, `uploadUrl` y `headers`.
   - `ANonPdfOrALargerFileIsFileInvalid`, `Theory`: `hoja.docx`; tipo `image/png`; 10.485.761 bytes; cuerpo `{}`. 422 `hr.file.invalid`, sin abrir nada en
     el almacén.
   - `OpeningNeedsReadAndManage`: el lector, y uno con sólo `hr.employee.manage`, reciben 403.
2. RED: 404, la ruta no existe. Cambio:

   ```csharp
   internal static class HrDocumentUploads
   {
       public static Task<HrUploadSessionDto> OpenAsync(
           IHrDocumentStore store, Guid tenantId, string fileName, string mimeType, long sizeBytes, CancellationToken cancellationToken);
   }

   public sealed record OpenEmployeeResumeUploadSessionCommand(Guid TenantId, string FileName, string MimeType, long SizeBytes)
       : ICommand<HrUploadSessionDto>;
   ```

   Los tres handlers autorizan y después llaman a `OpenAsync`. La ruta recibe `HrUploadSessionRequest`, como las otras dos. `HrFilesApiTests` y
   `MedicalExamDocumentApiTests` siguen verdes sin tocarlas.

Commit: `feat(hr): open the upload of an employee resume (950)`

**Tarea 4. Adjuntar, reemplazar y quitar** (CA-1 a CA-4, CA-6)

1. Pruebas en `EmployeeResumeApiTests`:
   - `AttachingAnswersTheWholeRecordAndBumpsTheVersion`: 200 con `employee.resume` igual a `{ fileId, fileName }` y la versión en 2. El `GET` de la ficha dice
     lo mismo, también para el lector.
   - `AnEmployeeWithoutAResumeAnswersNull`: `employee.resume` viaja como `null`, no ausente.
   - `RemovingLeavesItNull`: con `{ "fileId": null }`.
   - `AnInvalidFileIs422AndKeepsThePreviousOne`, `Theory`: inexistente, sin subir y rechazado. Afirma el código, la misma hoja de vida, la misma versión y
     ninguna entrada nueva en el historial.
   - `AFileOfAnotherRecordIs422`, `Theory`: el PDF del contrato, el certificado de un examen y la hoja de vida de otro empleado. 422 `hr.file.not_found`; la
     ficha sigue sin hoja de vida.
   - `ResendingTheSameFileChangesNothingElse`: 200, la versión sube, sin entrada nueva.
   - `ARetiredOrDeactivatedEmployeeAcceptsIt`, `Theory`: adjunta y quita.
   - `WritingNeedsReadAndManage`: el lector recibe 403 al adjuntar y al quitar; también quien sólo tiene `hr.employee.manage`.
   - `AnotherTenantInTheRouteIs403`: `authorization.denied`. Un empleado inexistente en el propio tenant es 404 `hr.employee.not_found`.
   - `TheManagerGetsAMaskedAnswer`: sin `hr.contract.read`, `contract` y `payment` van en `null` y `resume` no.
   - `TheActivityShowsItWithoutContractPermissions`: para el lector, `ResumeUpdated`, categoría `Personal` y el cambio `resume` con los dos nombres.
   - `TheWriteIsAudited`: una fila `hr.employee.resume_updated`.
2. Pruebas en `HrDocumentReleaseApiTests`:
   - `ReplacingAndRemovingTheResumeReleaseThePreviousFile`: dos avisos, cada uno con el id anterior. Quitar otra vez no publica.
   - `DeletingANewHireReleasesItsResume`: 204 y un aviso con su id.
   - `ARejectedResumeReleasesNothing`.
3. Cambio:

   ```csharp
   // HrDocumentAttachment
   public static Task<DocumentRef?> ResolveUnusedAsync(
       IHrDocumentStore store, IHrDocumentUsage usage, Guid tenantId, Guid? currentFileId, Guid? fileId, CancellationToken cancellationToken);

   public sealed record SetEmployeeResumeCommand(Guid TenantId, Guid EmployeeId, Guid? FileId) : ICommand<EmployeeDetailDto>;
   ```

   - El handler sigue el orden de «Adjuntar y quitar». El endpoint recibe `DocumentRequest` y declara 200, 403, 404, 412 y 422.
   - `EmployeeDto.Resume` y el compositor. `EmployeeListItemDto` no cambia.

El archivo de otro tenant lo decide el adaptador real, ya probado en `HrDocumentStoreTests.AFileOfAnotherTenantIsNotFound`; el doble de Hr no mira el tenant.
El borrado en R2 y que un archivo en uso se conserva los prueba `HrDocumentReleaseTests` de Storage (`AReleasedHrDocumentIsPurged`,
`AReferencedHrDocumentIsKept`); acá se prueba lo que Hr avisa y lo que responde como usado.

Commit: `feat(hr): attach, replace and remove the resume of an employee (950)`

**Tarea 5. Ver** (CA-1)

1. Pruebas:
   - `TheReaderGetsTheSignedUrl`: 200 con `https://files.test/{fileId}`.
   - `WithoutAResumeTheDownloadIs404`: `hr.file.not_found`, sin adjuntar y después de quitarla. Un empleado inexistente, `hr.employee.not_found`.
   - `TheDownloadNeedsEmployeeRead`: con sólo `hr.contract.read`, 403; otro tenant en la ruta, 403 `authorization.denied`.
2. Cambio: `GetEmployeeResumeQuery(Guid TenantId, Guid EmployeeId) : IQuery<HrDownloadUrlDto>`, su handler, la ruta y el registro.

Commit: `feat(hr): download the resume of an employee (950)`

**Tarea 6. Documentación y cierre del bloque**

1. `README.md` y `.claude/rules/rrhh.md`, con lo que dice «Archivos».
2. GREEN: `Modules.Hr.UnitTests` y `ArchitectureTests` completos; `EmployeeResumeApiTests`, `HrDocumentReferencesTests`, `HrDocumentReleaseApiTests`,
   `HrFilesApiTests` y `MedicalExamDocumentApiTests` completas; y `HrPersistenceTests` y `HrTenantDataPurgerTests`.

Commit: `docs(hr): document the resume of an employee (950)`

### Cobertura

| Criterio | Tareas |
| --- | --- |
| CA-1 | 3, `OpeningNeedsReadAndManage`; 4, `WritingNeedsReadAndManage`; 5, `TheReaderGetsTheSignedUrl` |
| CA-2 | 4, `AnInvalidFileIs422AndKeepsThePreviousOne`, `AFileOfAnotherRecordIs422` y la del adaptador que ya existe |
| CA-3 | 2, `EachOfTheSixTablesKeepsItsFile`; 4, las tres de `HrDocumentReleaseApiTests` |
| CA-4 | 1, las de `EmployeeLifecycleTests`; 4, `ARetiredOrDeactivatedEmployeeAcceptsIt` y `DeletingANewHireReleasesItsResume` |
| CA-5 | 1, la lectura del `Up` y `TheResumeRoundTrips`; con la salvedad de «Qué y por qué» |
| CA-6 | 1, `AResumeChangeIsVisibleAndNamesBothFiles`; 4, `TheActivityShowsItWithoutContractPermissions` |

## Atajos prohibidos

Ninguno está aprobado en la tarjeta. Los que ésta tienta:

- Adjuntar con `ResolveAsync` a secas, sin comprobar que el archivo no tiene dueño.
- Declarar la columna en `FindUsedAsync` y olvidar `FindKindsAsync`, o dejar las rutas antes que la protección.
- Borrar el PDF desde Hr, o publicar el aviso fuera del `SaveChanges` del cambio.
- Tocar los permisos de `/files/*`, o firmar en el `GET` un `fileId` que mande el cliente.
- Marcar el cambio como sensible, o usar la categoría `Contract`, por copiar `DocumentAttached`.
- Usar `PersonalDataUpdated` para no tocar el CHECK, o quitar el CHECK en vez de ampliarlo.
- Atrapar cualquier `23505` en vez de comparar el nombre del índice.
- Copiar por tercera vez el cuerpo de abrir una subida.
- Exigir que el empleado esté activo, o meter la hoja de vida en `CanDelete`.
- Una prueba que cuente llamadas al almacén o al repositorio en vez de mirar la respuesta, el historial o el aviso.
- Editar a mano el snapshot del modelo o el `.Designer.cs`.
- Adelantar la 952: `POST /employees` no recibe nada nuevo acá.

## Lo que queda al criterio del implementador

- Nombres de métodos privados, de ayudantes de prueba y cómo se arman los `Theory`, sin perder ningún caso.
- Si `SetEmployeeResume.cs` y `GetEmployeeResume.cs` comparten la carga del empleado.
- La redacción de comentarios, README y regla, en español y tuteando.

No queda a su criterio: las rutas, los permisos, los códigos, el orden de las comprobaciones, el índice único, el orden de los bloques ni las decisiones de
«Diseño».
