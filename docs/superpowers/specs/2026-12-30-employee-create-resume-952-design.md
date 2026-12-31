# 952 - Hoja de vida: adjuntarla al crear al empleado

- **Tarjeta:** 952 (`[backend]`) · **Rama:** `feature/employee-create-resume-952` (sale de `develop` `779b803af`)
- **Rebanada:** 2 de 2. La 1 es la tarjeta 950, ya mergeada: [`2026-12-30-employee-resume-950-design.md`](2026-12-30-employee-resume-950-design.md).

## 1. Qué y por qué

El pedido, copiado de la tarjeta:

> Qué y por qué. RRHH quiere adjuntar la hoja de vida en el mismo momento en que crea al empleado, sin tener que entrar después a la ficha. Necesidad: https://trello.com/c/6RrNWvVz. Rebanada 2 de 2.
> Contrato aprobado por el owner (2026-12-30), rutas bajo /hr:
> - Rutas: POST /employees (ya existe, cambia) acepta resumeFileId. Conserva sus permisos: los de ver y gestionar empleados y contratos. El archivo se sube antes con POST /employees/resume/upload-session, de la rebanada 1.
> - Campos: resumeFileId, id del archivo ya subido, opcional; null o ausente significa sin hoja de vida.
> - Errores: 422 hr.file.invalid, hr.file.not_found y hr.file.rejected (ya existen), con la clave resumeFileId en errors (propuesto) para distinguirlo del PDF del contrato.
> - Lo que no cambia: el resto del cuerpo y de la respuesta de POST /employees, y la importación por Excel.
> Verificado en el código: el cuerpo es CreateEmployeeRequest, en HrRequests.cs, y POST /employees exige hoy los cuatro permisos de empleados y contratos.
> Términos: Hoja de vida (Resume): documento PDF con la trayectoria laboral y académica de un Empleado. Evitar: currículum, CV. nuevo
> Criterios de aceptación:
> - CA-1 Crear sin resumeFileId funciona igual que hoy.
> - CA-2 Con un archivo inexistente, de otro espacio de trabajo o rechazado responde 422 con la clave resumeFileId, y no se crea ni el empleado ni el contrato.
> - CA-3 Con un archivo válido, la ficha del empleado creado trae resume.
> - CA-4 Un error del PDF del contrato no usa la clave resumeFileId.
> Escenarios: ninguno. Fuera de esta rebanada: adjuntar, ver y quitar en la ficha (rebanada 1). Habilita: https://trello.com/c/sI0yw8gN. Decisiones pendientes del owner: ninguna.
> Prototipo: ninguno.

Criterios de aceptación:

- **CA-1.** Crear sin `resumeFileId` funciona igual que hoy.
- **CA-2.** Con un archivo inexistente, de otro espacio de trabajo o rechazado responde 422 con la clave `resumeFileId`, y no se crea ni el empleado ni el contrato.
- **CA-3.** Con un archivo válido, la ficha del empleado creado trae `resume`.
- **CA-4.** Un error del PDF del contrato no usa la clave `resumeFileId`.

Prototipo: ninguno.

Necesidad: https://trello.com/c/6RrNWvVz

Evidencia: ninguna

## 2. Diseño

Todo en el módulo Hr. Sin migración, permisos, códigos, rutas ni validadores nuevos: columnas, índice único, purga y `employee.resume` ya existen por la 950.

Término, ya en `docs/glosario.md`:

- **Hoja de vida** (`Resume`): documento PDF con la trayectoria laboral y académica de un **Empleado**. _Evitar:_ currículum, CV.

### Piezas

| Capa | Pieza | Patrón |
| --- | --- | --- |
| Domain | `Employee.Hire` recibe `DocumentRef? resume`, después de `payment` | El pago del alta: el agregado nace completo y en versión 1 |
| Application | `CreateEmployeeRequest.ResumeFileId` | Campo anulable del cuerpo, sin tocar `EmployeeRequest`, que es también el del `PUT` |
| Application | `HrFileErrors.OnFieldAsync` | Traducción de una excepción en un solo sitio, como `HrConflicts.Run` |
| Application | `CreateEmployeeHandler` | Resuelve con `HrDocumentAttachment.ResolveUnusedAsync`, sin cambiarle la firma |

### Cómo sale el error

`HrDomainException` ya implementa `IHasFieldErrors`, y `ApiExceptionHandler` responde esos errores con su `code` propio **y** el mapa `errors`. No hay que
tocar `src/Api`. La respuesta es 422 con `code: "hr.file.not_found"` y `errors: { "resumeFileId": ["…"] }`.

No sirve `HrFieldErrors.Throw`: lanza `ValidationException`, y su código es `validation.failed`. El contrato pide `hr.file.*`, y el frontend
decide por `code` (`new-contract-errors.ts` lleva hoy todo `hr.file.*` al PDF del contrato: la clave es lo que le permite distinguirlos).

`HrFileErrors.OnFieldAsync(field, action)` corre la acción y, si lanza `HrDomainException` con `hr.file.not_found` o `hr.file.rejected`, la relanza con el
mismo código, el mismo mensaje y la clave. Cualquier otra excepción pasa intacta. Mensajes de la clave:

| Código | Mensaje en `errors.resumeFileId` |
| --- | --- |
| `hr.file.not_found` | `No encontramos el PDF. Vuelve a adjuntarlo.` |
| `hr.file.rejected` | `El archivo no pasó la revisión de seguridad. Adjunta otro.` |

`hr.file.invalid` no puede salir de `POST /employees`: lo lanza sólo la apertura de la subida (`HrDocumentUploads` y `HrDocumentStore.OpenUploadAsync`).
Completar la subida responde disponible, inexistente, sin subir o rechazado.

### Orden de `CreateEmployeeHandler`

1. Como hoy: permisos, validador, configuración, ciudad, miembro, fecha, país, contrato (con su PDF) y nóminas congeladas.
2. **Hoja de vida**, dentro de `OnFieldAsync("resumeFileId", …)`:
   - Nula: no hay nada que resolver.
   - La misma que el PDF del contrato de esta petición (`contract.Document?.FileId`): `hr.file.not_found`.
   - Lo demás, `ResolveUnusedAsync` con `currentFileId: null`: un archivo que ya usa cualquier registro de Hr, inexistente, ajeno o sin subir es
     `hr.file.not_found`; rechazado, `hr.file.rejected`.
3. `Employee.Hire` con la hoja de vida, y `employees.Add`.
4. Historial y auditoría.
5. `SaveChangesAsync`, también dentro de `OnFieldAsync("resumeFileId", …)`.
6. La respuesta de hoy. `EmployeeDetailComposer` ya llena `resume`.

Todo lo rechazable por el archivo ocurre antes de crear el agregado, y hay un solo `SaveChanges`: empleado, contrato, historial y auditoría se guardan juntos o
ninguno. Si fallan el PDF del contrato y la hoja de vida, responde el del contrato, sin la clave (CA-4).

### Casos que el código deja abiertos

- **El mismo archivo como PDF del contrato y hoja de vida.** El contrato aún no está guardado, así que `FindUsedAsync` no lo ve, y no hay índice entre tablas.
  Aceptarlo dejaría que quien sólo tiene `hr.employee.read` abra el contrato por `GET /employees/{id}/resume`. Por eso se compara en el handler.
- **Carrera por el mismo archivo.** Dos escrituras pasan la consulta y `IX_employees_resume_file_id` rechaza a la segunda. `HrUnitOfWork` ya lo traduce a
  `hr.file.not_found`, sin clave, porque lo comparte con el `PUT`, cuyo campo se llama `fileId`. La clave la pone el handler. En esta ruta ese código
  sólo puede venir de ese índice.
- **Carrera con un contrato de otra petición.** Queda la ventana que aceptó la 950 («Un archivo, un dueño»). No se abre otra.
- **`Guid.Empty`.** Es un id que nadie tiene: Storage responde «no existe» y sale `hr.file.not_found` con la clave. Ni 500 ni regla de validador.
- **El alta falla después de completar la subida** (documento repetido, por ejemplo). El PDF queda disponible en Storage: reenviar el mismo `resumeFileId` funciona,
  porque completar es idempotente. Si nadie lo guarda, lo recoge el barrido de huérfanos de más de 24 h.
- **Importación por Excel.** No usa este handler: `ImportEmployeesHandler` llama a `Employee.Hire` por su cuenta y pasa `null`. Su comportamiento no cambia.

### Historial y auditoría

Una sola entrada, `EmployeeCreated`, que suma el cambio `resume` (de nada al nombre del archivo) reutilizando `ActivityChanges.ResumeUpdated(null, resume)`. No es
sensible y la categoría `Lifecycle` la ve quien sólo tiene `hr.employee.read`. La auditoría sigue siendo `hr.employee.created` y su lista de campos suma
`resume`, nunca el nombre del archivo. El alta no suelta ningún PDF: no publica `documents-released`.

### Despliegue

Backend primero, después el frontend. Un pod viejo ignora `resumeFileId` y crea al empleado sin hoja de vida; por eso el frontend espera a que termine el rollout.
El límite de rollback es el de la 950.

### Decisiones

`Decisión tomada: la clave resumeFileId viaja en HrDomainException.FieldErrors, con el código hr.file.*; alternativa: HrFieldErrors.Throw, que responde validation.failed; se deshace con: quitar HrFileErrors.OnFieldAsync del handler; fuente: ApiExceptionHandler publica code y errors de todo IHasFieldErrors, y ContractRules.EnsureWorkplaceOfCompany ya lo hace así.`

`Decisión tomada: la clave la pone el alta, no HrDocumentAttachment ni HrUnitOfWork; alternativa: ponerla donde nace la excepción; se deshace con: pasar el campo por parámetro a esas piezas; fuente: el PUT de la hoja de vida comparte las dos y su campo es fileId, su contrato no cambia, y la tarjeta 957 usa ResolveUnusedAsync en paralelo.`

`Decisión tomada: un resumeFileId igual al PDF del contrato de la misma petición responde 422 hr.file.not_found con la clave resumeFileId; alternativa: aceptarlo; se deshace con: quitar la comparación en CreateEmployeeHandler; fuente: la regla «un archivo de Hr tiene un solo dueño» de .claude/rules/rrhh.md, y FindUsedAsync no ve un contrato sin guardar.`

`Decisión tomada: un archivo que ya usa otro registro de Hr responde 422 hr.file.not_found también en el alta; alternativa: exigir sólo que exista; se deshace con: llamar ResolveAsync; fuente: ResolveUnusedAsync, que la 950 dejó para esta tarjeta.`

`Decisión tomada: OnFieldAsync no traduce hr.file.invalid, aunque la tarjeta lo lista; alternativa: incluirlo como rama que nunca corre; se deshace con: sumar el código al filtro; fuente: HrDocumentStore.CompleteAsync sólo responde Available, NotUploaded, Rejected o NotFound, y hr.file.invalid nace al abrir la subida.`

`Decisión tomada: la hoja de vida entra por Employee.Hire y el empleado nace en versión 1; alternativa: Hire y después SetResume, que lo deja en versión 2; se deshace con: quitar el parámetro y llamar SetResume; fuente: el pago del alta entra por Hire, y la tarjeta pide que el resto de la respuesta no cambie.`

`Decisión tomada: el historial del alta es una sola entrada EmployeeCreated con el cambio resume; alternativa: una segunda entrada ResumeUpdated; se deshace con: un AppendAsync aparte; fuente: el pago del alta va dentro de EmployeeCreated, e ImportEmployees concatena cambios igual.`

`Decisión tomada: si fallan los dos archivos se responde el del contrato; alternativa: juntar los dos errores; se deshace con: resolver la hoja de vida antes de NewContractFactory.BuildAsync; fuente: el handler corta en el primer error de dominio, y CA-4 pide que el del contrato no use la clave.`

`Decisión tomada: Guid.Empty responde hr.file.not_found, sin regla en el validador; alternativa: MustBeAnId, que respondería validation.failed; se deshace con: sumar la regla a CreateEmployeeRequestValidator; fuente: el PUT de la 950 lo trata igual, y StorageSystemUploads.CompleteAsync responde NotFound a un id que no carga.`

### Alternativas descartadas

- **Camino corto: que el frontend cree y después llame al `PUT` de la hoja de vida.** Son dos escrituras: el empleado puede quedar creado sin ella.
- **Camino corto: `ResolveAsync` a secas.** Deja ligar el PDF de un contrato o de un examen y abrirlo con menos permisos.
- **Camino corto: que el handler despache `SetEmployeeResumeCommand` después de guardar.** No es atómico y contradice CA-2.
- **`resumeFileId` en `EmployeeRequest`.** Lo aceptaría también `PUT /employees/{id}`, que no cambia.
- **Un código nuevo para el archivo repetido.** El contrato aprobado no lo tiene.
- **Un candado entre tablas para la carrera con contratos.** Ya se descartó en la 950.

## 3. Código a imitar

| Pieza | Modelo |
| --- | --- |
| Parámetro `resume` de `Hire` | `payment` en `src/Modules/Hr/Modules.Hr.Domain/Employee.cs` |
| `HrFileErrors.cs` | Forma: `src/Modules/Hr/Modules.Hr.Application/HrConflicts.cs`. Código con mapa: `EnsureWorkplaceOfCompany` en `src/Modules/Hr/Modules.Hr.Application/ContractRules.cs` |
| Resolución en el handler | `src/Modules/Hr/Modules.Hr.Application/SetEmployeeResume.cs` |
| Cambios concatenados del historial | `Hire` en `src/Modules/Hr/Modules.Hr.Application/ImportEmployees.cs` |
| Pruebas HTTP | `tests/Modules/Hr/Modules.Hr.IntegrationTests/EmployeeResumeApiTests.cs` |
| Prueba de la carrera | `AResumeWriteThatLosesTheRaceChangesAndReleasesNothing` en `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrDocumentReleaseApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: doble capa de tenant con 403, mapeo de errores central en `ApiExceptionHandler`, errores de base en Infrastructure, auditoría en la misma
  transacción, TDD, tuteo y la línea `Session:`.
- `.claude/rules/rrhh.md`: un archivo de Hr tiene un solo dueño, y quien no suelta un PDF no publica.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre.
- `docs/glosario.md`: «Hoja de vida».
- `docs/atajos.md` del plugin `qcode-dev-ai`: la sección «Pruebas».

## 5. Archivos

Producción, en `src/Modules/Hr/`:

- `Modules.Hr.Domain/Employee.cs`: `Hire` recibe y guarda la hoja de vida.
- `Modules.Hr.Application/HrRequests.cs`: `ResumeFileId` en `CreateEmployeeRequest`.
- `Modules.Hr.Application/HrFileErrors.cs` (crear): pone un error `hr.file.*` en su campo.
- `Modules.Hr.Application/CreateEmployee.cs`: resuelve, crea, registra y marca el error.
- `Modules.Hr.Application/ImportEmployees.cs`: pasa `null` a `Hire`; nada más.

Pruebas, en `tests/Modules/Hr/`:

- `Modules.Hr.UnitTests/EmployeeLifecycleTests.cs`: el alta con hoja de vida.
- `Modules.Hr.UnitTests/HrTestData.cs`: `Hire` acepta `resume`, opcional.
- `Modules.Hr.IntegrationTests/EmployeeResumeApiTests.cs`: el contrato HTTP del alta.
- `Modules.Hr.IntegrationTests/HrPersistenceTests.cs`, `HrMemberPhonesTests.cs` y `HrUserReferenceProbeTests.cs`: sólo el argumento nuevo de `Hire`.

Documentación:

- `README.md`, «RRHH: hoja de vida del empleado»: `POST /employees` con `resumeFileId`, sus errores con la clave, el historial y el orden de despliegue.
- `.claude/rules/rrhh.md`, «Un archivo de Hr tiene un solo dueño»: el alta también compara contra el PDF del contrato de la misma petición.

No se tocan: `HrDocumentStore.cs`, `HrDocumentAttachment.cs`, `MedicalExams/`, `HrDbContext.cs`, `HrUnitOfWork.cs`, `HrRequestValidators.cs`,
`ValidationErrorKeys.snapshot.txt` ni `HrEndpoints.cs`, que ya declara el 422. `docs/estado.md` lo actualiza quien mergea.

## 6. Pasos

Un bloque, un commit por tarea. RED y GREEN con evidencia literal; el RED de compilación no levanta contenedores. La integración se filtra por nombre de prueba.

**Tarea 1. El empleado nace con su hoja de vida** (CA-3)

1. Prueba, en `EmployeeLifecycleTests`: `HiringWithAResumeKeepsItAtVersionOne`. Con `hoja.pdf`: `Resume` es ese archivo, la versión es 1 y `CanDelete` es `true`.
   Sin él, `Resume` es `null` y la versión también es 1.
2. RED: no compila. Cambio:

   ```csharp
   public static Employee Hire(
       EmployeeId id, Guid tenantId, EmployeeProfile profile, PaymentDetails? payment, DocumentRef? resume,
       NewContract contract, SalaryFloor floorAtStart, DateTimeOffset now);
   ```

   - `Hire` y `SetResume` asignan las dos columnas por un mismo método privado, como `ApplyPayment`.
   - Los llamadores de producción pasan `null` en este commit; los de prueba también, salvo el ayudante de `HrTestData`.
3. GREEN: `Modules.Hr.UnitTests`, y compila `Modules.Hr.IntegrationTests`.

Commit: `feat(hr): hire an employee with a resume (952)`

**Tarea 2. `POST /employees` acepta `resumeFileId`** (CA-1 a CA-4)

1. Pruebas, en `EmployeeResumeApiTests`. Parten de `HireBody` y agregan la clave `resumeFileId` al cuerpo; `HireBody` no cambia, así las demás pruebas siguen
   mandándola ausente.
   - `HiringWithAResumeAnswersItAtVersionOne`: 201, `employee.resume` igual a `{ fileId, fileName }` y versión 1. El `GET` de la ficha dice lo mismo, también para el lector.
   - `HiringWithANullResumeAnswersNull`: con `resumeFileId: null`, 201 y `resume` en `null`. El caso ausente ya lo cubre `AnEmployeeWithoutAResumeAnswersNull`.
   - `HiringWithAnInvalidResumeIs422OnItsFieldAndCreatesNothing`, `Theory`: inexistente, sin subir, rechazado y `Guid.Empty`. Afirma el código literal
     (`hr.file.not_found` o `hr.file.rejected`), que `errors` tiene una sola clave, `resumeFileId`, y que `GET /employees` da `total` 0. Después, el mismo cuerpo sin
     el archivo responde 201: el documento no quedó tomado.
   - `HiringWithAFileOfAnotherRecordIs422OnItsField`, `Theory`: el PDF de otro contrato, el certificado de un examen y la hoja de vida de otro empleado. 422
     `hr.file.not_found` con la clave, y `total` sigue en 1.
   - `HiringWithTheContractFileAsTheResumeIs422OnItsField`: el mismo id en `contract.contract.documentFileId` y en `resumeFileId`. 422 `hr.file.not_found` con la
     clave y `total` 0.
   - `AResumeTakenWhileHiringIs422OnItsField`: `Documents.BeforeCompleting(file, …)` adjunta ese archivo por `PUT` a otro empleado, entre la consulta y el guardado.
     422 `hr.file.not_found` con la clave; `total` sigue en 1 y el otro empleado conserva su hoja de vida.
   - `AContractFileErrorDoesNotUseTheResumeKey`, `Theory`: PDF del contrato inexistente y rechazado, cada uno con una hoja de vida válida y con una inválida. El
     código es el del contrato y la respuesta no trae `errors`.
   - `TheCreationActivityShowsTheResumeWithoutContractPermissions`: para el lector, una sola entrada, `EmployeeCreated`, con el cambio `resume` de `null` a
     `hoja.pdf`.
2. RED: hoy el campo se ignora. Las que esperan 422 reciben 201, y las que esperan `resume` reciben `null`. `HiringWithANullResumeAnswersNull` y
   `AContractFileErrorDoesNotUseTheResumeKey` nacen en verde: protegen CA-1 y CA-4, y se dice así en la evidencia.
3. Cambio:

   ```csharp
   // CreateEmployeeRequest
   /// <summary>La hoja de vida ya subida; nulo o ausente ⇒ sin hoja de vida.</summary>
   public Guid? ResumeFileId { get; init; }

   internal static class HrFileErrors
   {
       public static Task<T> OnFieldAsync<T>(string field, Func<Task<T>> action);
       public static Task OnFieldAsync(string field, Func<Task> action);
   }

   // CreateEmployeeHandler: recibe además IHrDocumentStore documents e IHrDocumentUsage documentUsage
   private Task<DocumentRef?> ResolveResumeAsync(
       Guid tenantId, Guid? resumeFileId, Guid? contractFileId, CancellationToken cancellationToken);
   ```

   - El handler sigue el orden de «Diseño». Los cambios del historial son
     `[.. ActivityChanges.EmployeeCreated(…), .. ActivityChanges.ResumeUpdated(null, resume)]`, y de esa lista salen los campos de la auditoría.
   - El registro no cambia: los dos puertos ya están en el contenedor.
4. GREEN: las pruebas nuevas, por nombre.

El archivo de otro espacio de trabajo lo decide el adaptador real, ya probado en `HrDocumentStoreTests.AFileOfAnotherTenantIsNotFound`: llega a Hr como inexistente. El
doble de Hr no mira el tenant.

Commit: `feat(hr): accept the resume when creating an employee (952)`

**Tarea 3. Documentación y cierre**

1. `README.md` y `.claude/rules/rrhh.md`, con lo que dice «Archivos». Sin prueba: es documentación.
2. GREEN: `Modules.Hr.UnitTests` y `ArchitectureTests` completos; y las clases `EmployeeResumeApiTests`, `EmployeeApiTests`, `EmployeeImportApiTests`,
   `HrPersistenceTests`, `HrMemberPhonesTests` y `HrUserReferenceProbeTests`.
3. `.\scripts\test-feature.ps1 -DryRun`, y se reportan sus avisos.

Commit: `docs(hr): document the resume in the employee creation (952)`

### Cobertura

| Criterio | Pruebas |
| --- | --- |
| CA-1 | `HiringWithANullResumeAnswersNull`, `AnEmployeeWithoutAResumeAnswersNull` y las de `EmployeeApiTests`, sin cambios |
| CA-2 | `HiringWithAnInvalidResumeIs422OnItsFieldAndCreatesNothing`, las tres del archivo con dueño y la del adaptador que ya existe |
| CA-3 | `HiringWithAResumeKeepsItAtVersionOne`, `HiringWithAResumeAnswersItAtVersionOne` |
| CA-4 | `AContractFileErrorDoesNotUseTheResumeKey` |

## 7. Atajos prohibidos

Ninguno está aprobado en la tarjeta. Los que ésta tienta:

- Resolver con `ResolveAsync` a secas, o saltarse la comparación con el PDF del contrato.
- Responder con `HrFieldErrors.Throw`: cambia el código a `validation.failed`.
- Poner la clave en `HrUnitOfWork` o en `HrDocumentAttachment`: cambia la respuesta del `PUT`.
- Envolver todo el handler en `OnFieldAsync`: marcaría como hoja de vida un error del PDF del contrato.
- Atrapar cualquier `HrDomainException` en vez de los dos códigos.
- Olvidar el `SaveChanges`: la carrera saldría sin la clave.
- Guardar primero al empleado y adjuntar después, en dos `SaveChanges`.
- Armar el 422 a mano en el endpoint, o tocar `ApiExceptionHandler`.
- Copiar la comprobación de «ya usado» en vez de llamar `ResolveUnusedAsync`.
- Una prueba que cuente llamadas al almacén, o que compare con el mensaje calculado por el propio código.
- Adelantar la 957: exámenes médicos, `document_file_name` y los códigos de Storage al abrir subidas.

## 8. Lo que queda al criterio del implementador

- Nombres de métodos privados y de ayudantes de prueba, y cómo se arman los `Theory`, sin perder ningún caso.
- Si el armado del «archivo de otro registro» se extrae y lo comparte con `AFileOfAnotherRecordIs422`.
- La redacción de comentarios, README y regla, en español y tuteando.

No queda a su criterio: el campo, los códigos, la clave y sus mensajes, el orden de las comprobaciones, la versión 1, la entrada única del historial ni las
decisiones de «Diseño».
