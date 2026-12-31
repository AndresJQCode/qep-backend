# 957 - Deuda de los PDF de RRHH: un solo dueño en exámenes, nombres de 260 y errores de Hr

- **Tarjeta:** 957 (`[backend]`) · **Rama:** `fix/hr-pdf-debt-957` (sale de `develop` `779b803af`)
- **Origen:** 950, https://trello.com/c/cacNxfNR, spec [`2026-12-30-employee-resume-950-design.md`](2026-12-30-employee-resume-950-design.md).

## 1. Qué y por qué

El pedido, copiado de la tarjeta:

> Deuda. Viene de https://trello.com/c/cacNxfNR (950, hoja de vida en la ficha del empleado). Necesidad: https://trello.com/c/6RrNWvVz.
> Los tres son anteriores a la 950 y están leídos en el código, sin reproducir. La 950 ya los resuelve para la hoja de vida, salvo el tercero, que hereda.
> Pendientes:
> - Un examen médico acepta el PDF de otro registro — src/Modules/Hr/Modules.Hr.Application/MedicalExams/SetMedicalExamDocument.cs:28 resuelve el archivo con HrDocumentAttachment.ResolveAsync, que no mira si ya tiene dueño. Quien tenga hr.employee.read, hr.medical.read y hr.medical.manage, pero no hr.contract.read, podría ligar el PDF de un contrato a un examen y abrirlo por la ruta del examen, si conociera su fileId (un UUID que hoy ninguna respuesta le muestra). La 950 agregó ResolveUnusedAsync para la hoja de vida. No se hizo porque cambia las rutas de exámenes, que la 950 no toca.
> - Un nombre de archivo de 256 a 260 caracteres daría un 500 al adjuntar un PDF de contrato, examen u otro registro — document_file_name admite 255 en esas tablas (src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/HrDbContext.cs) y Storage admite 260 (FileUploadPolicy). La columna de la hoja de vida ya es de 260. No se hizo porque pide una migración de otras tablas.
> - Un nombre inválido o demasiado largo al abrir una subida responde 422 con el código de Storage (storage.file.name_invalid, storage.file.name_too_long) y no con hr.file.invalid — src/Bootstrapper/HrDocumentStore.cs no los traduce. Pasa en las tres subidas de RRHH. No se hizo porque cambia la respuesta de rutas que la 950 no toca.
> Criterios de aceptación:
> - CA-1 Adjuntar a un examen un archivo que ya usa otro registro de RRHH responde 422 hr.file.not_found y conserva el certificado anterior; reenviar el mismo sigue funcionando. Con prueba HTTP.
> - CA-2 Un nombre de 260 caracteres se guarda en todos los PDF de RRHH, con prueba. La migración sólo amplía columnas, sin borrar ni cambiar datos.
> - CA-3 Un nombre inválido o de más de 260 caracteres responde 422 hr.file.invalid en las tres subidas de RRHH, con prueba.
> Decisiones pendientes del owner: ninguna.
> Prototipo: ninguno. Escenarios: ninguno.

Criterios de aceptación:

- **CA-1.** Adjuntar a un examen un archivo que ya usa otro registro de RRHH responde 422 `hr.file.not_found` y conserva el certificado anterior;
  reenviar el mismo sigue funcionando. Con prueba HTTP.
- **CA-2.** Un nombre de 260 caracteres se guarda en todos los PDF de RRHH, con prueba. La migración sólo amplía columnas, sin borrar ni cambiar
  datos.
- **CA-3.** Un nombre inválido o de más de 260 caracteres responde 422 `hr.file.invalid` en las tres subidas de RRHH, con prueba.

Prototipo: ninguno.

Necesidad: https://trello.com/c/6RrNWvVz

Evidencia: ninguna

**Una corrección a la tarjeta.** El segundo pendiente incluye los exámenes, y no les pasa: `medical_exams` guarda sólo `document_file_id`, sin nombre
(`MedicalExam.SetDocument(Guid?)`). Las columnas de 255 son cuatro: contrato, salario, cargo y lugar, y prórroga.

## 2. Diseño

Sin rutas, permisos, códigos de error ni DTO nuevos.

### CA-1: el examen adjunta sólo un archivo sin dueño (Application)

`SetMedicalExamDocumentHandler` cambia `HrDocumentAttachment.ResolveAsync` por `ResolveUnusedAsync`, con `exam.DocumentFileId` como `currentFileId`.
Recibe `IHrDocumentUsage`, que ya está registrado; `HrRegistration` no cambia.

- Un archivo que usa cualquier registro de Hr del tenant (contrato, salario, cargo y lugar, prórroga, otro examen u hoja de vida) es 422
  `hr.file.not_found`, sin llamar a Storage. Es el mismo código de un archivo inexistente, para no revelar que existe.
- Ocurre antes de mutar: ni el certificado, ni la versión, ni el historial, ni los avisos a Storage cambian.
- Reenviar el actual no consulta el uso: responde 200 y sube la versión, como hoy. `null` lo quita, como hoy.

**Es el único camino.** Crear, editar e importar exámenes no reciben archivo (`RecordMedicalExamHandler`, `UpdateMedicalExamHandler`,
`ImportMedicalExams`). No hay más escrituras de `DocumentFileId` en exámenes.

**El sentido contrario no se toca.** Ligar el certificado de un examen a un contrato sigue siendo posible y no abre nada: el PDF de un contrato se baja
por `GET /files/{fileId}`, que clasifica el archivo y exige también los permisos médicos (`HrDocumentKindPermissions`).

**Carreras:**

| Dos escrituras a la vez | Qué pasa |
| --- | --- |
| Dos `PUT` sobre el mismo examen | `MedicalExam.Version` es token de concurrencia: el segundo recibe 412 `concurrency.conflict` y no publica nada. Igual que hoy |
| El mismo archivo en dos exámenes | Las dos consultas pueden pasar y los dos quedan con el archivo. No abre nada: ambos piden los mismos permisos médicos |
| El mismo archivo en un examen y en un contrato u hoja de vida | Queda una ventana. Exige conocer el `fileId`, que sólo tiene quien lo subió, antes de que el otro registro se confirme |

En los tres casos la purga sigue siendo segura: no borra un archivo mientras algún registro lo nombre. La ventana entre tablas es la que la 950 ya aceptó.

### CA-2: las cuatro columnas pasan a 260 (Domain e Infrastructure)

`DocumentRef` gana la constante `FileNameMaxLength = 260`. La usan las cuatro columnas `document_file_name` y `employees.resume_file_name`, que hoy
repite el literal. Es el patrón de `ClientPurchaseOrder.FileNameMaxLength`. No hace falta validar el largo en el dominio: el nombre sale siempre de
Storage (`HrDocumentStore.CompleteAsync`), que ya lo limita. No hay validadores de nombre de PDF en Hr que ajustar.

No entra `legal_parameter_changes.file_name` (255): es el Excel de parámetros legales, no un PDF, y `LegalParameterChange` recorta a 255.
Tampoco el historial (`employee_activity.changes`): es `jsonb`, sin tope.

**Migración `WidenHrDocumentFileNames`.** El `Up` son cuatro `AlterColumn` de `character varying(255)` a `character varying(260)`, y nada más.

Verificado en PostgreSQL 18.7 sobre el esquema migrado de las pruebas, en un contenedor desechable:

- **El `Up` no reescribe nada:** las 4 tablas y sus 18 índices conservan su `pg_relation_filenode`. Sólo cambia el catálogo. Toma un
  `ACCESS EXCLUSIVE` breve por tabla.
- **Ninguna vista usa columnas de `hr`,** así que PostgreSQL no lo rechaza por dependencias. Ningún índice incluye `document_file_name`.
- **El `Down` sí reescribe** la tabla y sus índices. Con un nombre de más de 255 falla con `value too long for type character varying(255)`: no
  recorta ni pierde datos. Se deja como lo genera EF, sin `UPDATE` ni `DELETE`.

**Despliegue.** Es aditiva y no necesita corte: un pod viejo lee y escribe igual contra 260. Volver atrás de versión no obliga a correr el `Down`.

### CA-3: los códigos de nombre se traducen en el adaptador (Bootstrapper)

`HrDocumentStore.OpenUploadAsync` suma `storage.file.name_invalid` y `storage.file.name_too_long` a los códigos que traduce a `HrErrorCodes.FileInvalid`.
Las tres subidas (`/files/upload-session`, `/medical-exams/upload-session` y `/employees/resume/upload-session`) pasan por ahí, vía
`HrDocumentUploads.OpenAsync`.

El `detail` pasa a decir qué se acepta, también para el nombre: `The file must be a PDF of up to 10 MB with a simple name of up to 260 characters.`

Quién decide qué nombre es inválido sigue siendo `FileUploadPolicy`: uno con ruta, o de más de 260 después de recortar espacios. No se crea la fila ni se
firma nada.

**Quién lee estos códigos.** En `qep-frontend` (`develop`, `a7d82060b`) RRHH y exámenes no leen ningún `storage.file.*`: sólo conocen `hr.file.*`
(`src/features/hr/services/hr.api.ts`). Las pantallas que sí los leen son de otros módulos y no usan estas rutas. El cambio las acerca a su contrato. El
texto de `hr.file.invalid` allá es «Adjunta un PDF de hasta 10 MB.», que no menciona el nombre: quien cierre decide si crea la tarjeta `[frontend]`.
`qep-android` no los usa.

### Relación con la 952

La 952 agrega `resumeFileId` a `POST /employees`. Ningún CA de acá exige tocar `CreateEmployee` ni su request. Tampoco cambian las firmas de
`HrDocumentAttachment`, que la 952 usa. Las dos pueden rozarse en el README y en la regla de RRHH.

### Decisiones

`Decisión tomada: el examen usa ResolveUnusedAsync, con el archivo actual como excepción; alternativa: clasificar el archivo al descargar, como GET /files; se deshace con: volver a llamar ResolveAsync; fuente: CA-1 pide el 422 al adjuntar, y SetEmployeeResumeHandler ya lo hace así.`

`Decisión tomada: se acepta la ventana de dos escrituras a la vez con el mismo archivo, sin índice único en medical_exams; alternativa: volver único IX_medical_exams_document_file_id y traducirlo en HrUnitOfWork, como la hoja de vida; se deshace con: una migración aparte que lo recree único; fuente: CA-2 limita la migración a ampliar columnas, crear el índice fallaría al arrancar si ya hay dos exámenes con el mismo archivo, y dos exámenes piden los mismos permisos.`

`Decisión tomada: se amplían cuatro columnas y no la de exámenes; alternativa: agregar document_file_name a medical_exams; se deshace con: nada, no existe; fuente: ConfigureMedicalExam y MedicalExam.SetDocument sólo guardan el id.`

`Decisión tomada: el largo vive en DocumentRef.FileNameMaxLength y lo usan las cinco columnas; alternativa: cambiar el literal 255 por 260 en cuatro líneas; se deshace con: volver a los literales; fuente: ClientPurchaseOrder.FileNameMaxLength y LeaveRequest.MaxAttachmentFileNameLength hacen lo mismo en sus módulos.`

`Decisión tomada: el Down queda como lo genera EF y falla si hay nombres de más de 255; alternativa: borrar o recortar esas filas antes, como WidenMessageTemplateKind; se deshace con: editar el Down; fuente: probado en PostgreSQL 18.7, falla sin perder datos, y volver de versión no necesita correrlo.`

`Decisión tomada: los nombres inválidos se traducen en HrDocumentStore y no se valida el nombre en HrDocumentPolicy; alternativa: copiar la regla de nombre en Hr, como ProjectCommentAttachmentRules; se deshace con: quitar los dos códigos del filtro; fuente: Storage ya decide, el adaptador ya traduce los otros tres códigos, y las tres subidas pasan por él.`

`Decisión tomada: CA-3 se prueba por HTTP con el HrDocumentStore real; alternativa: sólo la prueba unitaria del adaptador; se deshace con: quitar esa prueba; fuente: FakeHrDocumentStore no valida nombres, y StorageSystemUploads.OpenAsync valida la declaración antes de tocar R2.`

### Alternativas descartadas

- **Camino corto: recortar el nombre a 255 al guardarlo.** Incumple CA-2 y muestra un nombre distinto del que se subió.
- **Camino corto: bajar a 255 el tope de Storage.** Cambia a todos los módulos.
- **Camino corto: atrapar cualquier `StorageDomainException` en `HrDocumentStore`.** Esconde errores que no son de la declaración.
- **Volver `ResolveAsync` estricto para todos.** Los PDF de contrato pueden compartir archivo entre sí (regla de RRHH).
- **Un candado entre tablas para la carrera.** Obliga a tocar las rutas de contrato por una ventana que exige conocer el UUID.

### Lo que queda fuera

Leído en el código, sin reproducir. Quien coordina decide si abre tarjeta:

- `src/Bootstrapper/LeaveAttachmentStore.cs` (nómina) tampoco traduce los dos códigos de nombre.
- `FileUploadPolicy` no rechaza un nombre con el carácter nulo (`\u0000`), que PostgreSQL no puede guardar. Sería de Storage, para todos los módulos.
- `Path.GetFileName` trata `\` como separador sólo en Windows: `a\b.pdf` es inválido en local y válido en producción (Linux). Por eso las pruebas usan `/`.

## 3. Código a imitar

| Pieza | Modelo |
| --- | --- |
| Llamada a `ResolveUnusedAsync` | `src/Modules/Hr/Modules.Hr.Application/SetEmployeeResume.cs` |
| Constante de largo | `src/Modules/Projects/Modules.Projects.Domain/ClientPurchaseOrder.cs` y su uso en `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsDbContext.cs` |
| Migración | El `Up` de `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/Migrations/20261117053443_WidenMessageTemplateKind.cs`; su `Down` no, porque borra |
| Traducción de códigos | `src/Bootstrapper/ProjectCommentAttachmentStorage.cs` |
| Prueba HTTP de CA-1 | `AFileOfAnotherRecordIs422` en `tests/Modules/Hr/Modules.Hr.IntegrationTests/EmployeeResumeApiTests.cs` |
| Prueba HTTP de CA-2 | `ADocumentCanBeAttachedToARecordLater` en `tests/Modules/Hr/Modules.Hr.IntegrationTests/EmployeeRecordsApiTests.cs` |
| Prueba HTTP de CA-3 | `ANonPdfOrALargerFileIsFileInvalid` en `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrFilesApiTests.cs` |
| Prueba del adaptador | `AStorageDeclarationRejectionIsFileInvalid` en `tests/Bootstrapper/Bootstrapper.UnitTests/HrDocumentStoreTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el `Up` no borra datos y se revisa antes del merge, TDD con evidencia literal, 403 y no 404 para otro tenant, tuteo y la línea `Session:`.
- `.claude/rules/rrhh.md`: un archivo de Hr tiene un solo dueño cuando se lee con menos permisos; quien suelta un PDF avisa y no lo borra.
- `.claude/rules/build-y-despliegue.md`: expand/contract, y `dotnet ef` con el factory de diseño, sin `--startup-project`.
- `.claude/rules/storage-r2.md`: el PDF sigue siendo de Storage; acá no cambian ni la subida ni la firma.
- `.claude/rules/sql-entre-modulos.md`: ningún adaptador lee `document_file_name` por nombre; no se renombra nada.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre de prueba.
- `docs/atajos.md` del plugin `qcode-dev-ai`: la sección «Pruebas».

`docs/glosario.md` no cambia: no hay términos nuevos.

## 5. Archivos

Producción:

- `src/Modules/Hr/Modules.Hr.Application/MedicalExams/SetMedicalExamDocument.cs`: usa `ResolveUnusedAsync`; su comentario dice que un archivo con dueño
  también es 422.
- `src/Modules/Hr/Modules.Hr.Domain/DocumentRef.cs`: `FileNameMaxLength`.
- `src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/HrDbContext.cs`: las cinco columnas usan la constante; el comentario «260 y no 255» de la hoja de
  vida se ajusta, porque ya no es la excepción.
- `src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/Migrations/<fecha>_WidenHrDocumentFileNames.cs` y su `.Designer.cs` (crear): amplían las cuatro
  columnas.
- `src/Modules/Hr/Modules.Hr.Infrastructure/Persistence/Migrations/HrDbContextModelSnapshot.cs`: lo regenera EF.
- `src/Bootstrapper/HrDocumentStore.cs`: traduce los dos códigos de nombre.

Pruebas:

- `tests/Modules/Hr/Modules.Hr.IntegrationTests/MedicalExamDocumentApiTests.cs`: CA-1.
- `tests/Modules/Hr/Modules.Hr.IntegrationTests/EmployeeRecordsApiTests.cs`: CA-2.
- `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrFilesApiTests.cs`: CA-3 por HTTP, con el adaptador real.
- `tests/Bootstrapper/Bootstrapper.UnitTests/HrDocumentStoreTests.cs`: CA-3 en el adaptador, y el límite exacto de 260.

Documentación:

- `.claude/rules/rrhh.md`: la entrada «Un archivo de Hr tiene un solo dueño…» suma los exámenes, y dice que ahí no hay índice único y por qué.
- `README.md`: en «RRHH: hoja de vida del empleado», `hr.file.invalid` incluye el nombre inválido o de más de 260. Las rutas de exámenes y de contrato no
  tienen sección propia; no se crea una.
- `docs/estado.md` lo actualiza quien cierra, no el implementador.

## 6. Pasos

Un solo bloque, un commit por tarea. RED y GREEN con evidencia literal; la integración se filtra por nombre de prueba. Las clases tocadas corren completas
una vez, al final.

### Tarea 1. El examen rechaza un archivo con dueño (CA-1)

1. Pruebas en `MedicalExamDocumentApiTests`:
   - `AFileOfAnotherRecordIs422AndKeepsTheCertificate`, `Theory` con `contract`, `exam` y `resume`. El examen ya tiene un certificado; el archivo pedido
     es el PDF del contrato, el certificado de otro examen (otro tipo o fecha) o la hoja de vida del empleado. Lo pide un cliente con sólo
     `hr.employee.read`, `hr.medical.read` y `hr.medical.manage`. Afirma 422 `hr.file.not_found`; que `GET …/document` sigue firmando el certificado
     anterior (`https://files.test/{anterior}`); y que la `version` del examen no cambió.
   - `ResendingTheSameCertificateStillWorks`: el mismo `fileId` dos veces, 200 las dos, y el `GET` lo sigue firmando.
2. RED: el `Theory` responde 200. La segunda prueba ya pasa hoy: protege la excepción del archivo actual. Demuéstralo en GREEN pasando `null` como
   `currentFileId` por un momento: tiene que fallar con 422. Deshazlo con Edit.
3. Cambio:

   ```csharp
   public sealed class SetMedicalExamDocumentHandler(
       MedicalExamWrites writes, IHrDocumentStore documents, IHrDocumentUsage documentUsage, IHrDocumentReleases documentReleases)

   var document = await HrDocumentAttachment.ResolveUnusedAsync(
       documents, documentUsage, command.TenantId, exam.DocumentFileId, command.FileId, cancellationToken);
   ```

4. Actualiza la entrada de `.claude/rules/rrhh.md` en el mismo commit.

Commit: `fix(hr): reject a medical exam certificate that another record uses (957)`

### Tarea 2. Los nombres de 260 caben en todos los PDF (CA-2)

1. Prueba en `EmployeeRecordsApiTests`:
   - `ADocumentNameOf260CharactersIsSaved`, `Theory` con `contract`, `salary`, `assignment` y `renewal`. Siembra el archivo con
     `new string('c', 256) + ".pdf"` y lo adjunta por su ruta `PUT …/document`; para `renewal`, primero crea una prórroga. Afirma 200 y que, al volver a leer
     la ficha, `document.fileName` de ese registro es el nombre completo.
   - La hoja de vida ya la cubre `HrPersistenceTests.TheResumeRoundTrips`, con 260. El examen no guarda nombre.
2. RED: 500 en los cuatro casos.
3. Cambio:

   ```csharp
   public sealed record DocumentRef(Guid FileId, string FileName)
   {
       /// <summary>El tope de Storage (<c>FileUploadPolicy</c>) y el de las columnas que guardan el nombre de un PDF de Hr.</summary>
       public const int FileNameMaxLength = 260;
   }
   ```

   Mapea las cinco columnas con `HasMaxLength(DocumentRef.FileNameMaxLength)` y genera la migración:

   ```powershell
   dotnet ef migrations add WidenHrDocumentFileNames --project src/Modules/Hr/Modules.Hr.Infrastructure --context HrDbContext -o Persistence/Migrations
   ```

4. Lee el `Up`: exactamente cuatro `AlterColumn`, en `employment_contracts`, `salary_records`, `assignment_records` y `contract_renewals`, de 255 a 260 y con
   `nullable: true` antes y después. Cualquier otra operación es un error del cambio. El mapeo, la migración y el snapshot van en el mismo commit.

Commit: `fix(hr): widen the file name of the hr documents to 260 (957)`

### Tarea 3. Un nombre inválido es `hr.file.invalid` (CA-3)

1. Pruebas unitarias en `HrDocumentStoreTests`:
   - `AStorageDeclarationRejectionIsFileInvalid` suma `carpeta/contrato.pdf`, y un caso con 257 letras más `.pdf` (261). Afirma `hr.file.invalid` y que no
     se abrió nada.
   - `ANameOf260CharactersOpens`: 256 letras más `.pdf` abre la sesión con el nombre completo. Afirma también `260 == DocumentRef.FileNameMaxLength`:
     junto con el caso de 261, amarra el tope de Hr al de Storage.
2. Prueba HTTP en `HrFilesApiTests`:
   - `AnInvalidNameIsFileInvalidInTheThreeUploads`, `Theory`: las tres rutas por los dos nombres (`carpeta/contrato.pdf` y el de 261), seis casos. 422
     `hr.file.invalid`.
   - Va contra una `QepApiFactory` **sin** reemplazar `IHrDocumentStore`, sobre el mismo contenedor de `World`: el adaptador real rechaza el nombre antes de
     tocar R2. El cliente lleva los permisos de cada ruta: `hr.contract.read` y `hr.contract.manage`; `hr.employee.read`, `hr.medical.read` y
     `hr.medical.manage`; `hr.employee.read` y `hr.employee.manage`.
3. RED: las unitarias lanzan `StorageDomainException`; la HTTP responde 422 con `storage.file.name_invalid` o `storage.file.name_too_long`.
4. Cambio en `HrDocumentStore.OpenUploadAsync`:

   ```csharp
   catch (StorageDomainException exception) when (exception.Code is
       "storage.file.name_invalid" or "storage.file.name_too_long" or "storage.file.type_not_allowed"
       or "storage.file.mime_mismatch" or "storage.file.size_invalid")
   ```

   Ajusta el comentario: el caso de uso filtra la extensión, el tipo y el tamaño; el nombre lo decide Storage. Actualiza la línea de errores del README.

Commit: `fix(hr): answer hr.file.invalid for an invalid file name (957)`

### Al final

- Build de la solución, `ArchitectureTests`, y las cuatro clases tocadas completas, más `HrDocumentReleaseApiTests` y `HrFileDownloadPermissionApiTests`,
  que adjuntan certificados. Ninguna prueba de hoy adjunta a un examen un archivo ya usado: si una falla por eso, es una regresión.
- El comentario de cierre nombra los dos cambios de respuesta (CA-1 y CA-3), la revisión del `Up` y lo que queda fuera.

## 7. Atajos prohibidos

- Copiar en `SetMedicalExamDocumentHandler` la consulta de uso en vez de llamar a `ResolveUnusedAsync`.
- Responder un código nuevo, o uno que delate que el archivo existe.
- Recortar el nombre, o atrapar el error de la base, para evitar el 500.
- Editar una migración ya aplicada, o agregar al `Up` un índice, un `UPDATE` o un `Sql(...)`.
- Poner en `HrDocumentStore` un `catch` sin filtro de códigos.
- Hacer que `FakeHrDocumentStore` rechace nombres para que pase CA-3: probaría el doble y no el adaptador.
- Dar CA-3 por probado con una sola ruta.
- Tocar `CreateEmployee` o su request: son de la 952.

## 8. Al criterio del implementador

- Cómo expone `World` la segunda fábrica en `HrFilesApiTests`, mientras no levante otro contenedor y la libere.
- Los helpers privados de las pruebas y cómo se arma cada caso de los `Theory`.
- La redacción exacta de los comentarios, de la regla y de la línea del README.
- El orden de las tres tareas: son independientes, salvo que la 3 usa la constante de la 2.
