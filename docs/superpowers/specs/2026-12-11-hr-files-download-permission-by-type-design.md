# `GET /hr/files/{fileId}` exige el permiso del tipo de documento

Tarjeta: <https://trello.com/c/fjSOQIbR> — «[backend] Hr: GET /hr/files/{fileId} firma cualquier documento de RRHH con sólo
hr.contract.read». Rama `fix/hr-file-permission-by-type`.

Pedido literal de la tarjeta: «El endpoint exige sólo `hr.contract.read` y entrega una URL firmada de cualquier `HrDocument`
del tenant, no sólo de contratos; incluye PDFs de exámenes médicos (datos sensibles). […] Arreglo propuesto: resolver de qué
tipo es el documento (contrato, examen médico…) y exigir el permiso de ese tipo antes de firmar; 403 si no lo tiene (regla de
doble capa de tenant/permiso; 403 nunca 404). Prueba pedida: un usuario con sólo `hr.contract.read` pide el fileId de un
examen médico → 403.»

## 1. Qué y por qué

Hoy `GetHrFileDownloadUrlHandler` (`src/Modules/Hr/Modules.Hr.Application/GetHrFileDownloadUrl.cs`) revalida tenant y
`hr.contract.read`, y `HrDocumentStore.CreateDownloadUrlAsync` (`src/Bootstrapper/HrDocumentStore.cs:65`) sólo comprueba que el
archivo sea un `HrDocument` `Available` del tenant. Los certificados de examen médico son también `HrDocument` del mismo tenant
(los abre `OpenMedicalExamUploadSessionHandler` con el mismo `IHrDocumentStore`), así que quien lee contratos puede firmar un
certificado médico si conoce su `fileId`, saltándose `hr.medical.read`, que es lo que protege los datos de salud (spec
2026-11-23; `GetMedicalExamDocumentHandler` lo exige con `hr.employee.read`).

Verificado en el código: los PDF de Hr los nombran cinco tablas (`HrDocumentUsage`, `Modules.Hr.Infrastructure`):
`employment_contracts`, `salary_records`, `assignment_records`, `contract_renewals` (las cuatro se escriben con
`hr.contract.manage` por `SetHrDocumentHandler` y se muestran con `hr.contract.read` en el detalle del empleado) y
`medical_exams` (se escribe con `hr.medical.manage` y se lee con `hr.employee.read` + `hr.medical.read`). El frontend usa
`/files/{fileId}` sólo desde `use-contract-actions.tsx` (`useOpenHrFile`), para los PDF ya adjuntos a un contrato o a sus
registros; los certificados se bajan por `GET /employees/{employeeId}/medical-exams/{examId}/document`
(`features/medical-exams/services/medical-exams.api.ts`). Ninguna pantalla pide por `/files/{fileId}` un PDF sin adjuntar.

Criterios de aceptación:

- **C1.** Un usuario con sólo `hr.contract.read` que pide `GET /api/v1/tenants/{tenantId}/hr/files/{fileId}` con el `fileId` del
  certificado de un examen médico recibe **403 `authorization.denied`** y no se firma ninguna URL.
- **C2.** Con `hr.contract.read` + `hr.employee.read` + `hr.medical.read`, la misma petición responde 200 con la URL firmada (la
  política de la ruta sigue siendo `hr.contract.read`; el permiso médico se suma, no lo reemplaza).
- **C3.** El PDF de un contrato, de un registro de salario, de un registro de cargo y lugar o de una prórroga se sigue firmando con
  sólo `hr.contract.read` (200), como hoy.
- **C4.** Un `fileId` que nombran a la vez un registro de contrato y un examen médico exige los permisos de **los dos** tipos: el
  más restrictivo gana (403 con sólo `hr.contract.read`).
- **C5.** Un `fileId` que es un `HrDocument` disponible del tenant pero que **ningún registro de Hr nombra** (huérfano: subido y
  nunca adjuntado, o ya soltado) responde **404 `hr.file.not_found`** y no se firma. Hoy responde 200 a cualquiera con
  `hr.contract.read` (`HrFilesApiTests.TheDownloadAnswersTheSignedUrl` siembra justamente un huérfano). Un `fileId` desconocido
  sigue en 404 `hr.file.not_found`, como hoy (`AnUnknownFileIs404FileNotFound`).
- **C6.** El orden de las comprobaciones no cambia lo que ya responde 403: tenant de la ruta distinto del activo, o falta de
  `hr.contract.read`, es 403 antes de mirar el archivo (doble capa: política de la ruta + `HrAuthorization` en el handler). Nunca
  se responde 404 por un archivo de otro tenant: la clasificación y el almacén se acotan al tenant ya autorizado.
- **C7.** La clasificación por tipo cubre las cinco tablas que nombran un `document_file_id`, y vive en el mismo lugar que
  `FindUsedAsync`: una sexta tabla tiene que declarar su tipo ahí (regla de `.claude/rules/rrhh.md` actualizada).

Prototipo: no aplica
Necesidad: no aplica (hallazgo de revisión, tarjeta fjSOQIbR)
Evidencia: API

La forma del contrato no cambia (mismo cuerpo `{ url }`, mismos códigos ya declarados en la ruta: 403 y 404). Cambia el
comportamiento: un 403 nuevo para certificados médicos y un 404 nuevo para huérfanos. El frontend no necesita cambios (sólo pide
`fileId` adjuntos a contratos y ya traduce 403/404 con `describeHrFailure`), así que no se crea tarjeta `[frontend]`.

## 2. Diseño

Todo queda dentro del módulo Hr; Bootstrapper y Storage no se tocan.

- **`HrDocumentKind` (Application, enum nuevo).** `Contract` (contrato, salario, cargo y lugar, prórroga: los cuatro se
  autorizan con permisos de contrato) y `MedicalExam`. Junto a `IHrDocumentUsage`, en `Modules.Hr.Application`.
- **`IHrDocumentUsage.FindKindsAsync(Guid tenantId, Guid fileId, CancellationToken)` (Application, puerto existente, método
  nuevo)** → `IReadOnlySet<HrDocumentKind>`: el conjunto de tipos de los registros del tenant que nombran ese `fileId`; vacío si
  ninguno. Se suma al puerto que ya responde «qué PDF nombra Hr» para que la lista de tablas viva en un solo lugar: quien agregue
  una sexta tabla toca la misma clase para las dos preguntas.
- **`HrDocumentUsage.FindKindsAsync` (Infrastructure, `Persistence/HrDocumentUsage.cs`).** LINQ sobre el mapeo de `HrDbContext`,
  con el mismo acotamiento por tenant que `FindUsedAsync` (contratos y registros por `employees.tenant_id`; exámenes por su
  `tenant_id`), sin SQL crudo. Dos preguntas `AnyAsync` (o una proyección equivalente): alguna de las cuatro tablas de contrato →
  `Contract`; `medical_exams` → `MedicalExam`. Usa los índices parciales `IX_<tabla>_document_file_id` que ya existen. Sin
  migración.
- **`HrDocumentKindPermissions` (Application, clase estática nueva)** → `string[] For(HrDocumentKind kind)`: `Contract` →
  `[hr.contract.read]`; `MedicalExam` → `[hr.employee.read, hr.medical.read]` (exactamente lo que pide
  `MedicalExamWrites.AuthorizeReadAsync`). Un `switch` exhaustivo que lanza `ArgumentOutOfRangeException` en el `default`, para
  que un tipo nuevo sin permisos falle en la prueba, no en producción con acceso abierto. Ningún permiso nuevo: los dos conjuntos
  existen hoy en `HrPermissions`.
- **`GetHrFileDownloadUrlHandler` (Application, CQ propio).** Recibe además `IHrDocumentUsage`. Orden:
  1. `HrAuthorization.EnsureAsync(..., HrPermissions.ContractRead)`: igual que hoy (tenant, permiso de la ruta, módulo `hr`).
  2. `usage.FindKindsAsync(tenantId, fileId)`; vacío → `throw HrNotFound.File(fileId)` (404 `hr.file.not_found`).
  3. Para cada tipo, `HrAuthorization.EnsureAsync(..., HrDocumentKindPermissions.For(kind))`: un permiso faltante → 403
     `authorization.denied` (`HrAuthorization.Denied`, mapeo central de `ApiExceptionHandler`). Equivale a exigir la unión.
  4. `store.CreateDownloadUrlAsync` como hoy; `null` (archivo purgado o no `Available`) → 404 `hr.file.not_found`.
  El `<summary>` del handler y el comentario de `MapFiles` en `HrEndpoints.cs` dicen la regla nueva.
- **Endpoint (`HrEndpoints.MapFiles`).** La política sigue en `hr.contract.read`: la ruta es la de los PDF de contrato y quien sólo
  ve exámenes tiene su propia ruta. No cambia `Produces`.

Alternativas descartadas:

- **Camino corto: preguntar sólo «¿lo nombra un examen médico?» y dejar lo demás igual.** Arregla el caso de la tarjeta pero deja
  que cualquier huérfano (o un PDF de una sexta tabla futura) se firme con `hr.contract.read` por omisión: el acceso queda abierto
  por defecto en vez de cerrado. No hay atajo aprobado en la tarjeta.
- **Validar sólo en el endpoint (filtro o política dinámica).** Rompe la doble capa: el handler es quien revalida tenant y permiso
  antes de tocar el almacén (CLAUDE.md, «Aislamiento de tenant»).
- **Puerto nuevo `IHrDocumentKinds` aparte de `IHrDocumentUsage`.** Dos listas de las mismas cinco tablas en dos clases: una tabla
  nueva entraría en una y no en la otra. Sumar el método al puerto existente es el patrón del repo (un puerto por pregunta de
  Infrastructure sobre las mismas tablas).
- **Que Storage guarde el subtipo del `HrDocument` (columna o `FileOwnerType` nuevo).** Migración y cambio en otro módulo para un
  dato que Hr ya conoce por sus tablas; Storage no sabe de permisos de Hr.
- **Clasificar por nombre o extensión del archivo.** El nombre lo elige quien sube; no es una fuente de autorización.
- **Retirar `/files/{fileId}` y pasar a rutas por registro (como la del examen).** Cambia el contrato y obliga trabajo en
  `qep-frontend`; es un rediseño, no el arreglo de la tarjeta.
- **Responder 404 al certificado médico sin permiso, para no revelar que existe.** La tarjeta y CLAUDE.md piden 403; el tenant ya
  está autorizado, así que el 403 no revela nada de otro tenant.

## 3. Código a imitar

- `HrDocumentKind` y `IHrDocumentUsage.FindKindsAsync`: `src/Modules/Hr/Modules.Hr.Application/IHrDocumentUsage.cs` (mismo
  puerto, misma documentación de tablas y tenant).
- `HrDocumentUsage.FindKindsAsync`: `src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/HrDocumentUsage.cs` (`FindUsedAsync`:
  joins por empleado del tenant, `AsNoTracking`).
- `HrDocumentKindPermissions`: `src/Modules/Hr/Modules.Hr.Application/HrPermissions.cs` y
  `src/Modules/Hr/Modules.Hr.Application/MedicalExams/MedicalExamWrites.cs` (`AuthorizeReadAsync`, el conjunto médico).
- Handler: `src/Modules/Hr/Modules.Hr.Application/MedicalExams/SetMedicalExamDocument.cs` (`GetMedicalExamDocumentHandler`:
  autoriza, resuelve el registro y después firma).
- Prueba unitaria del handler con puertos dobles: `tests/Modules/Hr/Modules.Hr.UnitTests/LegalParameterWriterTests.cs`
  (`FakeExecutionContext` y fakes de puertos dentro de la clase).
- Prueba de composición de la clasificación: `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrDocumentReferencesTests.cs`
  (`EachOfTheFiveTablesKeepsItsFile`: un PDF en cada tabla por los endpoints reales).
- Prueba HTTP y evidencia: `tests/Modules/Hr/Modules.Hr.IntegrationTests/MedicalExamDocumentApiTests.cs` (siembra de examen con
  `HrApiFixture`, `tenant.Client(...)` con permisos) y `tests/Modules/Wms/Modules.Wms.IntegrationTests/ProductDeletionWmsGuardApiTests.cs`
  (`ApiEvidence.WriteAsync` con `HttpRequestMessage`).

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones, «Aislamiento de tenant, doble capa»: política en la ruta **y** revalidación en el handler antes del
  repositorio; 403, nunca 404, para lo de otro tenant; todo método de repositorio recibe `tenantId`.
- `CLAUDE.md` § Convenciones: «Ningún status HTTP se arma a mano en un handler: el mapeo es central en
  `src/Api/ApiExceptionHandler.cs`» (`RequestForbiddenException`, `ResourceNotFoundException`).
- `CLAUDE.md` § Convenciones, «Un permiso nuevo necesita dos mitades»: no aplica porque no se crea permiso; si hiciera falta uno,
  es decisión del owner.
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (los permisos y tablas citados existen en el código).
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición, nunca `Set-Content` de PS 5.1; rutas absolutas del worktree.
- `.claude/rules/rrhh.md`: una tabla con `document_file_id` entra en `IHrDocumentUsage` y en `HrDocumentReferencesTests`; con este
  cambio también declara su `HrDocumentKind` en `FindKindsAsync`, y la regla se actualiza para decirlo.
- `.claude/rules/storage-r2.md`: la URL prefirmada se toma de `Uri.AbsoluteUri` (ya lo hace el handler; no se cambia).
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica nueva con puertos dobles va en `*.UnitTests`; un host con Postgres sólo
  para lo que toca la base o el HTTP; `$env:Seed__Enabled = "false"` en las corridas de integración en esta máquina; motor Kiri
  con `-e DOCKER_HOST=npipe://./pipe/kiri` en corridas a mano.
- `.claude/rules/tenancy-y-servicios.md`: no aplica directamente (no hay permiso, rol ni capacidad nuevos).
- `CLAUDE.md` § Verificación: el implementador no corre el gate; integración filtrada por nombre; nunca dos corridas de
  integración a la vez.

## 5. Archivos

- `src/Modules/Hr/Modules.Hr.Application/IHrDocumentUsage.cs` — modificar: enum `HrDocumentKind` y método `FindKindsAsync` con su
  documentación.
- `src/Modules/Hr/Modules.Hr.Application/HrDocumentKindPermissions.cs` — crear: qué permisos exige cada `HrDocumentKind`.
- `src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/HrDocumentUsage.cs` — modificar: implementar `FindKindsAsync` sobre las
  cinco tablas, acotado al tenant.
- `src/Modules/Hr/Modules.Hr.Application/GetHrFileDownloadUrl.cs` — modificar: clasificar, 404 al huérfano, exigir los permisos de
  cada tipo antes de firmar; `<summary>` con la regla.
- `src/Modules/Hr/Modules.Hr.Api/HrEndpoints.cs` — modificar sólo el comentario de `MapFiles` (la política no cambia).
- `.claude/rules/rrhh.md` — modificar: una tabla nueva con `document_file_id` también declara su tipo en `FindKindsAsync`.
- `tests/Modules/Hr/Modules.Hr.UnitTests/HrDocumentKindPermissionsTests.cs` — crear: los permisos de cada tipo, con literales.
- `tests/Modules/Hr/Modules.Hr.UnitTests/GetHrFileDownloadUrlHandlerTests.cs` — crear: el handler con `IExecutionContext`,
  `ITenantModules`, `IHrDocumentUsage` e `IHrDocumentStore` dobles (403, 404 y firma según tipos y permisos).
- `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrDocumentReferencesTests.cs` — modificar: prueba de composición de
  `FindKindsAsync` con un PDF en cada una de las cinco tablas.
- `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrFileDownloadPermissionApiTests.cs` — crear: los criterios por HTTP con
  `HrApiFixture`, y los dos archivos de evidencia.
- `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrFilesApiTests.cs` — modificar: `TheDownloadAnswersTheSignedUrl` siembra un
  huérfano y esperaba 200; pasa a afirmar el 404 del huérfano (C5).

## 6. Pasos

Un solo bloque (cambio chico y encadenado sobre los mismos archivos), un commit por paso. Corridas de integración filtradas por
nombre, por ejemplo:

```powershell
Set-Location "C:\Users\andre\OneDrive\Documentos2\repositories\QCode\templates\qep\qep-backend-worktrees\hr-file-permission-by-type"
$env:Seed__Enabled = "false"
dotnet test tests/Modules/Hr/Modules.Hr.IntegrationTests -e DOCKER_HOST=npipe://./pipe/kiri --filter "FullyQualifiedName~HrFileDownloadPermissionApiTests"
```

Antes de lanzar una corrida de integración, mirar que no haya otra (`Get-Process testhost, dotnet -ErrorAction SilentlyContinue`)
y esperar si la hay. RED de compilación: la evidencia es la salida del build, sin contenedores.

1. **Permisos por tipo (C1, C2, C3; unitaria).**
   - RED: `HrDocumentKindPermissionsTests.ContractNeedsContractRead` (afirma `["hr.contract.read"]`, literal) y
     `HrDocumentKindPermissionsTests.MedicalExamNeedsEmployeeReadAndMedicalRead` (afirma `["hr.employee.read", "hr.medical.read"]`,
     literales). Falla por compilación: no existen `HrDocumentKind` ni `HrDocumentKindPermissions`.
   - GREEN: enum `HrDocumentKind` en `IHrDocumentUsage.cs` y `HrDocumentKindPermissions.cs` con el `switch` exhaustivo.
   - Commit `feat(hr): permissions required by each hr document kind`.

2. **El handler exige el permiso del tipo (C1–C6; unitaria).** En `GetHrFileDownloadUrlHandlerTests`, con dobles de los cuatro
   puertos (el de Storage registra si se firmó; es el borde):
   - `AMedicalExamFileWithOnlyContractReadIsDenied`: tipos `{MedicalExam}`, permisos `[hr.contract.read]` → lanza
     `RequestForbiddenException` con código `authorization.denied` y el almacén no firmó.
   - `AMedicalExamFileWithMedicalPermissionsIsSigned`: mismos tipos, permisos `[hr.contract.read, hr.employee.read, hr.medical.read]`
     → devuelve la URL del almacén.
   - `AContractFileWithContractReadIsSigned`: tipos `{Contract}`, permisos `[hr.contract.read]` → URL.
   - `AFileOfBothKindsNeedsTheMedicalPermissions`: tipos `{Contract, MedicalExam}`, permisos `[hr.contract.read]` → 403 sin firmar.
   - `AFileNamedByNoRecordIsFileNotFound`: tipos vacíos → `ResourceNotFoundException` `hr.file.not_found`, sin firmar.
   - `AnotherTenantIsDeniedBeforeLookingAtTheFile`: tenant activo distinto del de la consulta → 403 y el doble de
     `IHrDocumentUsage` no recibió la pregunta (es lo que impide un 404 que revele otro tenant; C6).
   - RED: compilación (el constructor del handler no recibe `IHrDocumentUsage`; `FindKindsAsync` no existe en el puerto).
   - GREEN: `FindKindsAsync` en `IHrDocumentUsage` (con un `NotImplementedException` provisional en `HrDocumentUsage` sólo si hace
     falta para compilar; se reemplaza en el paso 3, en el mismo bloque) y el orden del handler de § 2.
   - Commit `fix(hr): require the document kind permission before signing an hr file`.

3. **La clasificación sobre las cinco tablas (C7; integración de composición).**
   - RED: `HrDocumentReferencesTests.EachOfTheFiveTablesHasItsKind`: siembra un PDF en cada tabla como
     `EachOfTheFiveTablesKeepsItsFile` y, resolviendo `IHrDocumentUsage` del host, afirma `{Contract}` para los PDF de contrato,
     salario, cargo y lugar y prórroga; `{MedicalExam}` para el del examen; vacío para un id desconocido y para el PDF del examen
     preguntado con otro `tenantId`. Falla con la excepción provisional (o por compilación si el paso 2 no la dejó).
   - GREEN: `HrDocumentUsage.FindKindsAsync` con LINQ acotado al tenant.
   - Filtro: `--filter "FullyQualifiedName~HrDocumentReferencesTests"`.
   - Commit `feat(hr): classify an hr document by the records that name it`.

4. **Los criterios por HTTP y la evidencia (C1–C5; integración).** Clase `HrFileDownloadPermissionApiTests : IClassFixture<HrApiFixture>`;
   siembra con `NewTenantAsync`, `SeedSetupAsync`, `HireAsync(..., documentFileId: contractFile)` y un examen con su certificado
   (`PUT .../medical-exams/{examId}/document`), como `MedicalExamDocumentApiTests`. Las peticiones de evidencia van con
   `HttpRequestMessage` y `ApiEvidence.WriteAsync`.
   - `AMedicalExamFileWithOnlyContractReadIs403`: cliente `tenant.Client(HrPermissions.ContractRead)`, `GET {tenant.Url}/files/{examFile}`
     → 403, `code` `authorization.denied`. Deja `TestResults/evidencia/HrFiles_examen_medico_solo_contract_read_403.json`.
   - `AMedicalExamFileWithMedicalReadIsSigned`: cliente con `ContractRead`, `EmployeeRead`, `MedicalRead` → 200 y
     `url` = `https://files.test/{examFile}`.
   - `AContractFileWithContractReadIsSigned`: cliente con `ContractRead`, el PDF del contrato → 200 con su URL. Deja
     `TestResults/evidencia/HrFiles_contrato_contract_read_200.json`.
   - `AnAvailableFileNamedByNoRecordIs404`: `_fixture.Documents.Seed()` sin adjuntar → 404 `hr.file.not_found`.
   - En `HrFilesApiTests`, `TheDownloadAnswersTheSignedUrl` pasa a `AnAvailableFileNamedByNoRecordIs404FileNotFound` (el mismo
     huérfano sembrado, ahora 404 `hr.file.not_found`), porque esa clase no adjunta PDF a registros.
   - Estas pruebas pasan en verde ya con los pasos 2 y 3 (el RED de C1 por HTTP se registra corriendo
     `AMedicalExamFileWithOnlyContractReadIs403` sobre el commit del paso 1, o en `develop`: 200 en vez de 403; y el de
     `HrFilesApiTests` con la expectativa nueva sobre el mismo commit: 200 en vez de 404).
   - Filtros: `--filter "FullyQualifiedName~HrFileDownloadPermissionApiTests"` y luego `--filter "FullyQualifiedName~HrFilesApiTests"`
     (una corrida a la vez). Al final del bloque, una sola corrida de las clases tocadas: `HrFileDownloadPermissionApiTests`,
     `HrFilesApiTests`, `HrDocumentReferencesTests` y `MedicalExamDocumentApiTests` (esta última sin cambios, para confirmar que la
     ruta del examen sigue igual).
   - Commit `test(hr): hr file download permission by document kind over http`.

5. **Regla y comentarios (C7).** `.claude/rules/rrhh.md`: la viñeta de `IHrDocumentUsage` suma que una tabla nueva también declara
   su `HrDocumentKind` en `FindKindsAsync` y su caso en `EachOfTheFiveTablesHasItsKind`; comentario de `MapFiles` en
   `HrEndpoints.cs`. Sin prueba (documentación). Commit `docs(hr): hr document kinds in the rrhh rule`.

Evidencia esperada en `TestResults/evidencia/`: `HrFiles_examen_medico_solo_contract_read_403.json` y
`HrFiles_contrato_contract_read_200.json`.

## 7. Atajos prohibidos

- Ocultar el certificado médico con 404 en vez de 403, o responder 404 antes de haber autorizado el tenant.
- Validar el tipo sólo en el endpoint (filtro, política dinámica, `RequireAuthorization` con el permiso médico) sin que el handler
  lo revalide; o al revés, quitar `HrAuthorization.EnsureAsync(ContractRead)` del handler porque «ya lo hace la política».
- Clasificar por nombre, extensión o MIME del archivo, o por la ruta por la que se subió.
- Mirar sólo `medical_exams` y dejar los huérfanos y las tablas futuras firmándose con `hr.contract.read` (acceso abierto por
  defecto).
- Crear un permiso nuevo (`hr.document.read` u otro) o cambiar el conjunto médico sin decisión del owner.
- Un segundo puerto o una consulta SQL cruda con la lista de tablas duplicada fuera de `HrDocumentUsage`.
- Leer las tablas de Hr desde Bootstrapper o desde Storage, o tocar `HrDocumentStore` para esto.
- Un `default` del `switch` de permisos que devuelva un conjunto vacío (deja pasar un tipo nuevo sin permiso).
- En las pruebas: simular `HrDocumentUsage` en las pruebas de integración (la clasificación real es lo que protege), afirmar
  cuántas veces se llamó un puerto interno salvo el borde de Storage (firmó / no firmó) y el «no preguntó» de C6, o borrar
  `TheDownloadAnswersTheSignedUrl` sin reemplazar su caso.
- Correr el gate, o dos corridas de integración a la vez.

## 8. Lo que queda al criterio del implementador

- Si `FindKindsAsync` hace dos `AnyAsync` o una sola proyección con `Union`; y si el enum vive en `IHrDocumentUsage.cs` o en su
  propio archivo de Application.
- Extraer o no un ayudante de siembra compartido entre `EachOfTheFiveTablesKeepsItsFile` y `EachOfTheFiveTablesHasItsKind`.
- Si los dobles del test unitario son clases privadas dentro de la clase de prueba (como `LegalParameterWriterTests`) o
  reutilizan alguno ya existente en `Modules.Hr.UnitTests`.
- El texto del `<summary>` del handler y de los comentarios, en español con tuteo.

Fuera de alcance, para que lo vea el owner (no bloquea esta tarjeta): `SetHrDocumentHandler` adjunta a un contrato cualquier
`HrDocument` disponible del tenant, incluido el certificado de un examen, si quien tiene `hr.contract.manage` conoce su `fileId`.
Con la regla de C4 ese PDF sigue exigiendo el permiso médico mientras el examen lo nombre, pero si el examen lo suelta, queda
como PDF de contrato. El `fileId` del certificado no viaja en el DTO del examen (`hasDocument`), así que el riesgo es bajo;
cerrarlo (rechazar en `SetHrDocument` un archivo que ya nombra otro tipo) es una tarjeta aparte.
