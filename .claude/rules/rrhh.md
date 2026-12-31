---
paths:
  - "src/Modules/Hr/**"
  - "src/Bootstrapper/HrDocumentReferences.cs"
  - "tests/Modules/Hr/**"
  - "src/Modules/Storage/Modules.Storage.Domain/FileResource.cs"
  - "src/Modules/Storage/Modules.Storage.Infrastructure/HrDocuments/**"
---

# RRHH (empleados, contratos y sus PDF)

Reglas de `qep-backend` que no se deducen leyendo el código. Se cargan solas al leer o editar un
archivo que coincide con `paths` (arriba). Las reglas generales están en [`CLAUDE.md`](../../CLAUDE.md).

- **Una tabla de Hr que guarde un `document_file_id` entra en `IHrDocumentUsage` y en `HrDocumentReferencesTests`, o Storage
  purga un PDF que todavía se usa.** Al eliminar un registro de cargo y lugar, Hr publica `hr.employee.documents-released.v1` y
  Storage (`storage.hr-document-release`) borra el archivo de R2 si `IHrDocumentReferences` dice que nadie lo nombra. Esa respuesta
  sale de `HrDocumentUsage` (`Modules.Hr.Infrastructure`), que hoy mira seis tablas: `employment_contracts`, `salary_records`,
  `assignment_records`, `contract_renewals`, `medical_exams` y `employees` (la hoja de vida, `resume_file_id`). Una séptima tabla que no se sume ahí compila y pasa todas las
  pruebas de su feature, y el PDF que guarda se purga en cuanto otro registro suelte el mismo `fileId`. La purga es inmediata y
  no tiene gracia: lo borrado no se recupera. `HrDocumentReferencesTests` (composición, con un PDF en cada tabla) tiene que
  sumar la tabla nueva. Una tabla nueva (o una columna, como la hoja de vida) también fija hasta dónde se puede volver atrás de
  versión: una que no la mire trata sus archivos de más de 24 h como huérfanos y los borra de R2. Con la hoja de vida (950), el
  rollback llega como mucho al commit `keep the resume of an employee out of the purge`, nunca antes. Spec [`2026-11-26-hr-editar-eliminar-cargo-lugar-design.md`](../../docs/superpowers/specs/2026-11-26-hr-editar-eliminar-cargo-lugar-design.md),
  «Referencias». **La misma clase decide qué permisos exige descargar el PDF:** `GET /hr/files/{fileId}` clasifica el archivo con
  `IHrDocumentUsage.FindKindsAsync` (`HrDocumentKind`: `Contract`, `MedicalExam` o `Resume`) y exige los permisos de cada tipo
  (`HrDocumentKindPermissions`); un archivo que ningún registro nombra es 404. Una séptima tabla declara también su tipo en
  `FindKindsAsync` y su caso en `HrDocumentReferencesTests.EachOfTheSixTablesHasItsKind`; sin eso su PDF quedaría como 404 en la
  descarga. Spec [`2026-12-11-hr-files-download-permission-by-type-design.md`](../../docs/superpowers/specs/2026-12-11-hr-files-download-permission-by-type-design.md).
- **Un `HrDocument` sólo pasa a `Deleted` por la marca de `HrDocumentPurge`; `FileResource.SoftDelete` lo rechaza
  (`storage.file.invalid_state`).** Para un `HrDocument`, `Deleted` significa «marcado para purgar»: la purga lo confirma antes
  de la segunda pregunta y de R2, y un reintento que lo encuentra así retoma la purga. Por eso un camino nuevo que suelte un PDF
  de Hr (reemplazarlo, quitarlo, borrar un examen médico; <https://trello.com/c/HguYDih9>) no lo borra por su cuenta: publica
  `hr.employee.documents-released.v1` con `{ tenantId, fileIds }` en la misma transacción (`IHrDocumentReleases`) y deja que
  Storage decida. Lo publican `RemoveAssignment`, `SetHrDocumentHandler`, `SetMedicalExamDocumentHandler`, `SetEmployeeResumeHandler`, `DeleteMedicalExamHandler` y `DeleteEmployeeHandler` (los ids salen de `HrReleasedFiles`; un camino que no suelta nada no publica). Los PDF que quedaron huérfanos antes los recoge `HrDocumentOrphanSweep` de Storage, un barrido más de `UnreferencedFileSweepWorker` (más de 24 h, `Available`, que Hr no nombra) que llama a la misma `HrDocumentPurge`; spec `2026-11-28-hr-pdf-soltados-se-purgan-design.md`.
- **Un archivo de Hr tiene un solo dueño cuando lo que se escribe se lee con menos permisos que el resto.** Todos los PDF de Hr son
  `HrDocument` del tenant en Storage, así que `CompleteAsync` acepta el de un contrato o un examen. Un camino nuevo de ese tipo
  adjunta con `HrDocumentAttachment.ResolveUnusedAsync` (422 `hr.file.not_found` si ya lo usa cualquier registro), no con
  `ResolveAsync`; la hoja de vida además tiene el índice único `IX_employees_resume_file_id`, que `HrUnitOfWork` traduce al mismo
  422. El certificado de un examen (`PUT …/medical-exams/{id}/document`, 957) también la usa, con el archivo actual del examen
  como excepción para que reenviarlo siga funcionando. Ahí **no** hay índice único: dos escrituras a la vez con el mismo archivo
  pueden pasar las dos consultas, y es una ventana aceptada (exige conocer el `fileId` antes de que el otro registro se confirme).
  Entre dos exámenes los permisos son los mismos, pero la ventana también cruza tipos (un examen con un contrato o una hoja de
  vida), donde sí difieren; crear el índice fallaría al arrancar si ya hay dos exámenes con el mismo archivo.
  Los PDF de contrato no la usan: pueden compartir archivo entre sí. El «ya usado» no ve lo que la petición todavía no guardó: el alta, que recibe el PDF del
  contrato y la hoja de vida a la vez, además los compara entre sí (`CreateEmployeeHandler`).
- **Si la referencia aparece después de la marca y el objeto ya no está en R2, el archivo queda `Purged` con un `Error` en el
  log** (decisión del owner): devolverlo a `Available` dejaría una fila sin objeto. Es la ventana residual del spec; ese `Error`
  («used by Hr but its object was already deleted from R2») es la única señal de un registro que nombra un PDF purgado.
- **Eliminar la empresa no pasa por `documents-released`** (spec 2026-12-10 §2.8). `HrTenantDataPurger` borra las filas de Hr sin
  publicar `hr.employee.documents-released.v1` ni llamar a R2, y ningún `HrDocument` pasa por `FileResource.SoftDelete`: los PDF son
  filas de `storage.file_resources` y los borra `StorageTenantDataPurger`, en cualquier estado, primero de R2, sin preguntar a
  `IHrDocumentReferences` (en la eliminación no queda nadie que los use). Un evento publicado desde el purgador lo consumiría Storage
  sobre filas ya borradas. Fuera de la eliminación, la regla de arriba sigue igual.
- **Todo camino nuevo que escriba `positions.reports_to_id` con un valor toma `IHrUnitOfWork.LockPositionTreeAsync` antes de leer el
  cargo y la lista, dentro de una transacción.** La versión de cada cargo no alcanza: A bajo B y B bajo A tocan filas distintas, y los
  dos pasan `PositionTree.EnsureCanReportTo` si cada uno leyó antes de que el otro confirmara. Conservar el jefe o quitarlo no lo
  necesita, ni el alta (a un cargo que aún no existe nadie le reporta). Spec
  [`2026-12-30-hr-org-chart-963-design.md`](../../docs/superpowers/specs/2026-12-30-hr-org-chart-963-design.md), «Concurrencia».
- **Un camino nuevo que agregue días de contrato pasa por `ContractPayrollGuard.EnsureExtendingFreeAsync`, que mira las quincenas
  congeladas de la compañía con o sin resultado del empleado; uno que quite días o edite registros usa las del empleado
  (`ListForEmployeeAsync`).** Mezclarlos bloquea de más o deja pasar una quincena pagada sin la persona. Hoy agregan días el alta,
  la importación (su analizador usa `ListForCompaniesAsync` y `AssignmentPayrollGuard.Reaches`), renovar, convertir a indefinido,
  reincorporar y convertir de tipo cuando el contrato nuevo pasa del fin del vigente; miran sólo las quincenas con resultado cerrar
  el contrato (terminar, convertir de tipo, desactivar) y los registros de salario y cargo. **Convertir de tipo hace las dos
  cosas:** cierra el vigente y, si pasa de su fin, agrega días (un término fijo que llega a su fin sin resultado en la quincena). Spec [`2026-12-13-frozen-period-hr-dates-design.md`](../../docs/superpowers/specs/2026-12-13-frozen-period-hr-dates-design.md).
