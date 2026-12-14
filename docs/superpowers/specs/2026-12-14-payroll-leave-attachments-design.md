# Incapacidades y licencias con soporte adjunto

Tarjeta: <https://trello.com/c/eUVl5CM4> · Rama: `feature/payroll-leave-attachments` · Clase: compleja · Fecha: 2026-12-14

Pedido literal (tarjeta): «El empleado reporta incapacidades y pide licencias con su soporte; al aprobar quedan como ausencias en
nómina».

Contrato aprobado por el owner (2026-12-13, <https://trello.com/c/ITycnRyH>):

- Rutas propuestas bajo `/api/v1/tenants/{tenantId}/payroll`: `POST /my/requests/upload-session`, `GET /my/requests/{id}/attachment`
  (`payroll.request.own`) y `GET /requests/{id}/attachment` (`payroll.request.manage`).
- Campos: `type` admite `GeneralIllness`, `WorkAccident`, `Maternity`, `Paternity`, `PaidLeave`, `UnpaidLeave`; `isExtension`; `fileId`
  (nulo = sin soporte).
- El empleado sólo marca «es prórroga»; quien aprueba elige de cuál incapacidad.
- Errores: 422 `payroll.request.attachment_required` en `fileId`, los `payroll.absence.*` al aprobar, más los de la solicitud.
- Arquitectura: tipo de archivo nuevo en Storage para el soporte; es dato de salud y su permiso de descarga es propio.

Comentario del owner en la tarjeta (2026-12-13): la pantalla necesita saber si la solicitud tiene soporte y el nombre del archivo, para
mostrarlo como botón en la revisión y «Soporte» en la lista del empleado (mesas `4`, `5`, `6`, `7a`). En la necesidad: «Asegúrate de
que la implementación quede como el mock-up».

## 1. Qué y por qué

Criterios de aceptación (copiados de la tarjeta):

1. Sin soporte en incapacidad, maternidad o paternidad responde 422; en licencia remunerada o no remunerada es opcional.
2. Solo el dueño y quien aprueba descargan el soporte; otro miembro recibe 403 o 404.
3. El tipo, la nota y el archivo no aparecen en logs, auditoría, eventos ni mensajes de error.
4. Aprobar crea la ausencia en nómina; anular la quita.
5. La eliminación de una empresa borra los soportes, y un archivo subido que ninguna solicitud nombra se purga.

Fuera de esta rebanada: compensadas (6), avisos (7). Habilita: <https://trello.com/c/jZYXgwYx>. Bloqueada por
<https://trello.com/c/GSVr05ME> (mergeada a `develop`, `c1a7b7e42`).

Prototipo: https://claude.ai/artifact/9aLugfXb6u3tkA2YrKqRcq, mesas `4-reportar-incapacidad`, `5-pedir-licencia`, `7a-anular-aprobada`.

Necesidad: https://trello.com/c/ITycnRyH. Rebanada 5 de 7.

Evidencia: API

## 2. Diseño

### Términos

| Término | En código | Nota |
|---|---|---|
| **Soporte de la incapacidad** | `attachment` (JSON), `LeaveAttachment` (dominio y puertos), `FileOwnerType.LeaveAttachment` (Storage) | Archivo que respalda una **Solicitud**. **Nuevo**: entra a `docs/glosario.md`. En pantalla «Soporte de la incapacidad» (P16 de la necesidad), también en licencias. |
| **Solicitud** | `LeaveRequest` | Ya está en el glosario; gana los seis tipos de ausencia. |
| **Empleado** | `employeeId` (ficha de Hr) | Ya está; es el dueño (`ownerId`) del archivo en Storage. |
| **Compañía** | `companyId` | Ya está. |

«Ausencia en nómina» = una `Absence` (`payroll.absences`), la misma que registra RRHH por `POST …/companies/{companyId}/employees/{employeeId}/absences`.
«Prórroga» = `Absence.ExtensionOf` (cadena de `AbsenceChain`, spec 2026-12-03).

### Lo verificado en el código (develop `c1a7b7e42`)

- **Solicitud.** `LeaveRequestType` sólo tiene `Vacation`; `CK_leave_requests_type` es `In<LeaveRequestType>("type")`, así que crece solo con
  el enum. `LeaveRequest` tiene `CreateVacation`, `Cancel`, `Approve(VacationId…)`, `Reject`, `Annul`, `CanBeApprovedBy`, `Overlaps`.
  `LeaveRequestDto.HasAttachment` y `LeaveRequestInboxItemDto/LeaveRequestDetailDto.HasAttachment` existen y van en `false` fijo
  (`MyRequestsComposer.ToDto`, `LeaveRequestReviewComposer.ItemsAsync`).
- **Alta.** `CreateLeaveRequestHandler`: `RequestOwn` → validador → `PayrollLinkedEmployees.RequireAsync` → `LeaveRequestRules.CheckVacationAsync`
  (rechaza `startDate < hoy`, `ResolveCompany` sobre contratos `Employee`) → `EnsureFreeDaysAsync` (409 `payroll.vacation.overlap`) →
  auditoría con nombres `type`, `companyId`, `startDate`, `endDate`, `notes`.
- **Saldo.** `VacationBalanceComposer` suma en `PendingDays` **todas** las solicitudes `Pending`, sin mirar el tipo.
- **Ausencias.** `AbsenceType` tiene los seis nombres del contrato (mismos literales). `CreateAbsenceHandler`: `AbsenceRules.CheckAsync`
  (compañía activa, empleado en la compañía, contrato vigente el primer día que cubre el último → 422 `payroll.absence.outside_contract`,
  liquidable en la quincena del inicio → 422 `payroll.employee.not_liquidable`; **sin** regla de «antes de hoy») →
  `AbsenceWrites.EnsureNoOverlap` (409 `payroll.absence.overlap`, también contra vacaciones) → `Absence.Create` →
  `AbsenceRules.EnsureChain` (422 `payroll.absence.extension_invalid`) → `AbsenceLocks.EnsureUnlockedAsync` (422 `payroll.period.not_editable`)
  → `Add` → `MarkReachedOutdatedAsync`. `DeleteAbsenceHandler`: compañía activa → `EnsureNoExtension` (422 `extension_invalid`) →
  `EnsureUnlockedAsync` → `Remove` → `MarkReachedOutdatedAsync`. La auditoría de ausencias nombra sólo `startDate`, `endDate`,
  `extensionOf`, `previousMonthIbc` (`AbsenceWrites.CreatedFields`): ni el tipo ni las notas, ni siquiera sus nombres de campo
  (`PayrollAbsencesApiTests.TheAuditNamesFieldsButNeverTheTypeOrTheNotes`).
- **Prórroga.** `AbsenceChain.CanExtend` = `GeneralIllness` o `WorkAccident`; `ExtensionProblem(type, start, previous)` exige mismo tipo, que
  empiece después y a lo sumo 30 días calendario de interrupción.
- **Archivos de dueño de sistema.** `HrDocumentStore` (Bootstrapper) sobre `IStorageSystemUploads`: `OpenAsync(tenant, ownerType, ownerId, …,
  maxSizeBytes)`, `CompleteAsync(tenant, fileId, ownerType, ownerId)`, `FindAvailableAsync` (trae `Name` y `CreatedAt`),
  `CreateDownloadUrlAsync` (URL de 5 min). Hr guarda el nombre en su propia tabla (`DocumentRef`). `SystemOwnedFiles` deja el archivo
  fuera de la consola de Storage. `FileOwnerType` se persiste por nombre en `varchar(20)`.
- **Barrido diario.** `UnreferencedFileSweepWorker` corre cada `IUnreferencedFileSweep`; `UnreferencedFileSweep` (base) lista con
  `IUnreferencedFileCandidates.ListStaleAsync` (más de 24 h, `Available`), pregunta al módulo dueño y suelta con `UnreferencedFileReleaser`
  (`SoftDelete`, auditoría `storage.file.deleted`): el objeto **se queda en R2**. El único barrido que purga de verdad es el de Hr
  (`HrDocumentPurge`: borra en R2 y pasa a `Purged`). `FileResource.PurgeUnclaimedSupportAttachment` es el precedente de «purga de un dueño
  concreto, `Available` → `Purged`, quien llama borra antes los objetos». `FileObjectPurge.DeleteAllObjectsAsync` borra todas las claves.
- **Ventana del barrido.** `TemplateHeaderImagePolicy.MaxUploadAge = 12 h`: una escritura no toma un archivo subido hace más de 12 h, así
  que un archivo que el barrido de 24 h mira nunca puede quedar nombrado por una escritura en vuelo.
- **Eliminar una empresa.** `StorageTenantDataPurger` borra **todas** las filas de `storage.file_resources` del tenant, de cualquier dueño
  y estado, primero de R2. No tiene prueba propia hoy.
- **Errores con campo.** `PayrollDomainException(code, message, fieldErrors)` sale 422 con su código **y** el mapa `errors`
  (`GenerateBankFile`, `bank_file.account_invalid`).
- **Fallas registradas.** `RequestFailureCapture` guarda el mensaje de la excepción de toda escritura fallida en `platform.request_failures`
  (`tenant_id`, `path`, `status_code`, `error_code`, …): ningún mensaje puede interpolar tipo, nota ni nombre de archivo.
- **Pruebas de Payroll.** `PayrollApiFixture` decora puertos en `QepApiFactory` (`StrippingHrDirectory`); Hr reemplaza su puerto de PDF
  por `FakeHrDocumentStore`. `ApiEvidence.WriteAsync` (tests/Shared) deja la evidencia. `HrDocumentStoreTests` prueba el adaptador de
  Bootstrapper con `FakeStorageSystemUploads`.

### Modelo: lo que suma `LeaveRequest`

`LeaveRequestType` suma `GeneralIllness`, `WorkAccident`, `Maternity`, `Paternity`, `PaidLeave`, `UnpaidLeave` (mismos nombres que
`AbsenceType`). Reglas puras en `LeaveRequestTypes` (Payroll.Domain, nuevo):

```csharp
public static class LeaveRequestTypes
{
    public static bool IsAbsence(LeaveRequestType type);               // todos menos Vacation
    public static AbsenceType AbsenceTypeOf(LeaveRequestType type);    // por nombre; Vacation → ArgumentException
    public static bool RequiresAttachment(LeaveRequestType type);      // GeneralIllness, WorkAccident, Maternity, Paternity
    public static bool CanBeExtension(LeaveRequestType type);          // IsAbsence && AbsenceChain.CanExtend(AbsenceTypeOf(type))
}

/// <summary>El soporte guardado: el id de Storage y el nombre que Storage verificó (no el declarado).</summary>
public sealed record LeaveAttachment(Guid FileId, string FileName);  // FileName 1..260 (tope de Storage), si no ArgumentException
```

| Propiedad | Tipo | Nota |
|---|---|---|
| `IsExtension` | `bool` | lo marca el empleado; sólo en `CanBeExtension` |
| `AttachmentFileId`, `AttachmentFileName` | `Guid?`, `string?` (260) | el soporte; los dos nulos o los dos puestos |
| `AbsenceId` | `AbsenceId?` | la `Absence` que creó la aprobación; nula si no está `Approved` o si RRHH la borró (FK `SET NULL`) |

Constante `public const int MaxAttachmentFileNameLength = 260;`. Métodos (todos suben `Version` donde cambian estado):

- `public static LeaveRequest CreateAbsence(LeaveRequestId id, Guid tenantId, Guid companyId, Guid employeeId, LeaveRequestType type, DateOnly startDate, DateOnly endDate, bool isExtension, LeaveAttachment? attachment, string? notes, DateTimeOffset now)`:
  `type` `Vacation` → `ArgumentException`; `isExtension && !CanBeExtension(type)` → `ArgumentException` (el validador ya respondió por
  campo); `EnsureAttachment(type, attachment is not null)`; `Days` = días calendario inclusive (como `Absence.Days`);
  `ExceedsBalance = false`; notas recortadas como `CreateVacation`.
- `public static void EnsureAttachment(LeaveRequestType type, bool hasAttachment)`: si `RequiresAttachment(type) && !hasAttachment` →
  `PayrollDomainException(RequestAttachmentRequired, "Adjunta el soporte para enviar el reporte.", { ["fileId"] = [mismo texto] })`.
  El texto es el del prototipo y no nombra el tipo (criterio 3). El caso de uso lo llama antes de tocar Hr o Storage.
- `CreateVacation` sigue igual (`IsExtension = false`, sin soporte).
- `public void ApproveAbsence(AbsenceId absenceId, PayrollActor reviewer, Guid? reviewerEmployeeId, DateTimeOffset now)`: tipo
  `Vacation` → `InvalidOperationException`; luego lo mismo que `Approve` (`not_pending`, `self_approval`) y fija `AbsenceId`.
- `Approve(VacationId…)` gana la guarda inversa: tipo distinto de `Vacation` → `InvalidOperationException`.
- `Annul` deja también `AbsenceId = null`.

Código nuevo en `PayrollErrorCodes` (422): `RequestAttachmentRequired = "payroll.request.attachment_required"` (del contrato). Y (404):
`RequestAttachmentNotFound = "payroll.request.attachment_not_found"` (desviación 1).

### Puerto del soporte: `ILeaveAttachmentStore` (Payroll.Application) y su adaptador (Bootstrapper)

Calco de `IHrDocumentStore`/`HrDocumentStore`. Payroll no referencia Storage (`PayrollLayerTests`):

```csharp
public sealed record LeaveAttachmentUploadSession(Guid FileId, Uri UploadUrl, IReadOnlyDictionary<string, string> Headers);
public enum LeaveAttachmentState { Available, NotFound, NotUploaded, Rejected }
/// <param name="FileName">El nombre que Storage guardó; sólo con Available.</param>
/// <param name="UploadedAt">Cuándo se abrió la sesión (SystemFileInfo.CreatedAt); sólo con Available.</param>
public sealed record LeaveAttachmentFile(LeaveAttachmentState State, string? FileName, DateTimeOffset? UploadedAt);

/// <summary>PDF o imagen de hasta 10 MB; una escritura no toma un archivo subido hace más de 12 h (ventana del barrido).</summary>
public static class LeaveAttachmentPolicy
{
    public const long MaxSizeBytes = 10_485_760;
    public static readonly TimeSpan MaxUploadAge = TimeSpan.FromHours(12);
    // .pdf application/pdf; .jpg/.jpeg image/jpeg; .png image/png; .webp image/webp (subconjunto de FileUploadPolicy).
    public static bool IsValidDeclaration(string? fileName, string? mimeType, long? sizeBytes);
}

/// <summary>El soporte sobre Storage (dueño LeaveAttachment, ownerId = employeeId). Todo filtra por tenant y empleado.</summary>
public interface ILeaveAttachmentStore
{
    Task<LeaveAttachmentUploadSession> OpenUploadAsync(
        Guid tenantId, Guid employeeId, string fileName, string mimeType, long sizeBytes, CancellationToken cancellationToken);
    Task<LeaveAttachmentFile> CompleteAsync(Guid tenantId, Guid employeeId, Guid fileId, CancellationToken cancellationToken);
    Task<Uri?> CreateDownloadUrlAsync(Guid tenantId, Guid employeeId, Guid fileId, CancellationToken cancellationToken);
}
```

`ownerId = employeeId` (no el tenant, como Hr): el par `(LeaveAttachment, employeeId)` que exige `IStorageSystemUploads` impide que un
empleado nombre o descargue, a través de su solicitud, un archivo que subió otro. `LeaveAttachmentStore` (Bootstrapper): `OpenUploadAsync`
revisa `IsValidDeclaration` y llama `uploads.OpenAsync(tenant, FileOwnerType.LeaveAttachment, employeeId, …, MaxSizeBytes)`; un
`StorageDomainException` `type_not_allowed`/`mime_mismatch`/`size_invalid` se traduce a `ValidationException` en `fileName` (mismo texto que
el validador). `CompleteAsync` como `HrDocumentStore.CompleteAsync` más `UploadedAt = info.CreatedAt`. `CreateDownloadUrlAsync` comprueba
antes `FindAvailableAsync` con el par.

`LeaveAttachments.ResolveAsync` (Payroll.Application, `internal static`, calco de `HrDocumentAttachment`):
`Task<LeaveAttachment?> ResolveAsync(ILeaveAttachmentStore store, Guid tenantId, Guid employeeId, Guid? fileId, DateTimeOffset now, CancellationToken)`:
nulo sin `fileId`; `Available` y `now - UploadedAt <= MaxUploadAge` → `LeaveAttachment(id, FileName)`; `Rejected` →
`ValidationException` `fileId` «El soporte no pasó la revisión de seguridad. Sube otro archivo.»; `Available` viejo → `fileId` «El soporte se
subió hace más de 12 horas. Súbelo de nuevo.»; lo demás → `fileId` «El soporte no existe o no terminó de subir.».

### Storage: tipo de archivo nuevo, barrido que purga y referencias

- `FileOwnerType.LeaveAttachment = 21` (15 caracteres, cabe en `varchar(20)`; sin migración, como los anteriores), en `SystemOwnedFiles`
  (la consola de Storage no lo lista, no lo crea ni lo firma: 404) y en `FileOwnerModules.ByOwnerType` → `TenantModuleKeys.Payroll`. **No**
  va en `ProcessedImageOwners`: el soporte se guarda tal cual.
- `ILeaveAttachmentReferences` (Storage.Application), calco de `IHrDocumentReferences`:
  `Task<IReadOnlySet<Guid>> FindReferencedAsync(Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken)`. Adaptador
  `LeaveAttachmentReferences` (Bootstrapper) sobre `ILeaveRequestRepository.FindNamedAttachmentsAsync` (nuevo, acotado al tenant, LINQ,
  `AsNoTracking`): toda solicitud que lo nombra lo usa, en cualquier estado (una rechazada o anulada conserva su soporte como registro).
- **Purga, no borrado lógico** (criterio 5: «se purga»; es dato de salud). `FileResource.PurgeUnreferencedLeaveAttachment(DateTimeOffset)`
  (sólo `LeaveAttachment` en cualquier estado vivo, incluido sin subir o en cuarentena → `Purged`, `DeletedAt`; otro dueño, `Deleted` o
  `Purged` → `StorageDomainException storage.file.invalid_state`). `UnreferencedFileReleaser.PurgeAsync(ownerType, tenantId, id, reason, stillReferenced, now, ct)`:
  el mismo reclamo bajo candado y la misma segunda pregunta que `ReleaseAsync`, pero `FileObjectPurge.DeleteAllObjectsAsync(resource)` →
  `PurgeUnreferencedLeaveAttachment(now)` → auditoría de sistema `storage.file.purged` con el motivo → `CommitAsync`. `UnreferencedFileSweep`
  gana `protected virtual bool PurgesObjects => false;` y llama `PurgeAsync` cuando es `true`; los barridos existentes no cambian.
- `LeaveAttachmentSweep : UnreferencedFileSweep` (Storage.Infrastructure/UnreferencedFiles), `OwnerType = LeaveAttachment`,
  `Reason = "leave_attachment_unreferenced"`, `PurgesObjects = true`, pregunta a `ILeaveAttachmentReferences`. Se registra como
  `ChatbotMediaSweep` (por su tipo y como `IUnreferencedFileSweep`). R2 antes que la base: si el guardado falla tras borrar, la fila queda
  viva sin objeto y el barrido siguiente la termina; ninguna escritura la puede nombrar entretanto porque tiene más de 24 h y Payroll
  no toma archivos de más de 12 h.
- Eliminar la empresa: `StorageTenantDataPurger` ya borra estos archivos (cualquier dueño). Se prueba, no se cambia.

### Reglas del alta de una ausencia

`LeaveRequestCreateRequest` suma `bool? IsExtension, Guid? FileId` (al final). Validador (`Custom`, como hoy): `type` válido entre los siete
(«Elige un tipo válido.»); fechas como `VacationDates` (máximo 366 días, igual que `AbsenceShape`); notas ≤ 500 sin `\0`;
`isExtension == true` con un tipo que no `CanBeExtension` → `isExtension` «Sólo una incapacidad puede ser prórroga.»; `fileId` con `Vacation`
→ `fileId` «Las vacaciones no llevan soporte.».

`CreateLeaveRequestHandler`, rama de ausencia (la de `Vacation` no cambia):
`RequestOwn` → validador → `RequireAsync` (404 `employee_not_linked`) → `LeaveRequest.EnsureAttachment(type, fileId is not null)` (422
`attachment_required`, criterio 1) → `LeaveRequestRules.CheckAbsenceAsync(tenantId, employee, companyId, type, start, end)` →
`EnsureFreeDaysAsync(…, type)` → `LeaveAttachments.ResolveAsync` → `LeaveRequest.CreateAbsence` → auditoría
`payroll.leave_request.created` con **sólo** `["companyId", "startDate", "endDate"]` (criterio 3, precedente de ausencias: sin `type`, `notes`,
`isExtension` ni `fileId`) → guardar → `MyRequestsDto`.

- `CheckAbsenceAsync`: `ResolveCompany` (los mismos contratos `Employee`, los únicos que la nómina liquida; el mensaje sin «vacaciones») y
  `AbsenceRules.CheckAsync` (422 `payroll.absence.outside_contract`, `payroll.employee.not_liquidable`, `payroll.company.inactive`). **Sin**
  regla de «antes de hoy»: una incapacidad se reporta después de empezar (prototipo: hoy 14/12, del 14 al 16), como el registro directo.
- `EnsureFreeDaysAsync(tenantId, companyId, employeeId, type, start, end)`: con `Vacation` lo de hoy; con una ausencia
  `AbsenceWrites.EnsureNoOverlap` (409 `payroll.absence.overlap`) y `EnsureNoPendingOverlap` con el código del tipo (`absence.overlap`).
  `EX_leave_requests_no_overlap` (dos `POST` a la vez) sigue traduciéndose a `vacation.overlap` en `PayrollUnitOfWork`: residual aceptado
  (la carrera de milisegundos no sabe el tipo).
- El preview (`POST /my/requests/preview`) sigue siendo sólo de vacaciones: su validador responde `type` «La vista previa sólo calcula
  vacaciones.» a otro tipo (hoy no hay otro; sin esto, una incapacidad correría la regla de días hábiles).
- `VacationBalanceComposer`: `PendingDays` suma sólo solicitudes `Pending` de tipo `Vacation`.

### Aprobar y anular una ausencia: `AbsenceRegistrar` (Payroll.Application, extraído)

Como `VacationRegistrar` en la rebanada 4: el cuerpo común de `CreateAbsenceHandler` y `DeleteAbsenceHandler` pasa a un servicio, sin cambio
de comportamiento, para que la aprobación haga **exactamente** lo mismo que el registro directo, en la misma transacción.

```csharp
public sealed record AbsenceDraft(
    Guid TenantId, Guid CompanyId, Guid EmployeeId, AbsenceId Id, AbsenceType Type, DateOnly Start, DateOnly End,
    AbsenceId? ExtensionOf, decimal? PreviousMonthIbc, string? Notes);

public sealed class AbsenceRegistrar(
    AbsenceRules rules, IAbsenceRepository absences, IVacationRepository vacations, AbsenceLocks locks,
    PeriodActors actors, PayrollCompanies companies)
{
    // CheckAsync → EnsureNoOverlap → Absence.Create → EnsureChain → EnsureUnlockedAsync → Add → MarkReachedOutdatedAsync. No guarda.
    public Task<Absence> RegisterAsync(AbsenceDraft draft, DateTimeOffset now, CancellationToken cancellationToken);

    // Compañía activa → EnsureNoExtension → EnsureUnlockedAsync sin ella → Remove → MarkReachedOutdatedAsync. No guarda.
    public Task RemoveAsync(Absence absence, DateTimeOffset now, CancellationToken cancellationToken);
}
```

`UpdateAbsenceHandler` no cambia. La ausencia aprobada nace con `PreviousMonthIbc: null` (RRHH lo teclea después si hace falta, por su
`PUT`) y `Notes: null` (la nota de la solicitud se queda en la solicitud: no se copia el texto libre de salud a otra tabla).

`ApproveLeaveRequestCommand` gana el cuerpo: `ApproveLeaveRequestCommand(Guid TenantId, Guid RequestId, LeaveRequestApproveRequest Request, string? IfMatch)`
con `public sealed record LeaveRequestApproveRequest(Guid? ExtensionOf);` (cuerpo anulable, el endpoint lo completa con `new(null)`, como
`reject`). `ApproveLeaveRequestHandler`: autorización → `If-Match` → `FindAsync` (404) → `EnsureVersion` → por tipo:

- `Vacation`: `ExtensionOf` no nulo → `ValidationException` `extensionOf` «Sólo una prórroga lleva la incapacidad que prorroga.»; si no, lo de hoy.
- Ausencia: `found.ApproveAbsence(AbsenceId.New(), actor, callerEmployeeId, now)` (422 `not_pending`, `self_approval`) → regla de prórroga:
  `IsExtension && ExtensionOf is null` → `extensionOf` «Elige la incapacidad que se prorroga.»; `!IsExtension && ExtensionOf is not null` →
  el texto de arriba → `absenceRegistrar.RegisterAsync(new AbsenceDraft(…, LeaveRequestTypes.AbsenceTypeOf(found.Type), found.StartDate,
  found.EndDate, ExtensionOf, null, null))` (409 `absence.overlap`, 422 `absence.outside_contract`, `absence.extension_invalid` —una
  `ExtensionOf` que no existe, de otro tipo o a más de 30 días—, `period.not_editable`, `employee.not_liquidable`, `company.inactive`) →
  auditorías `payroll.leave_request.approved` (`["status", "absenceId"]`) y `payroll.absence.created` (id de la ausencia,
  `AbsenceWrites.CreatedFields`) → guardar → detalle. Si algo falla antes de guardar, nada se escribe y la solicitud sigue `Pending`.

`AnnulLeaveRequestHandler`, rama de ausencia: `var absenceId = found.AbsenceId;` → `found.Annul` (422 `not_approved`) → si la ausencia
existe, `absenceRegistrar.RemoveAsync` (422 `extension_invalid` si otra la prorroga, `period.not_editable`, `company.inactive`) → auditorías
`payroll.absence.deleted` y `payroll.leave_request.annulled` (`["status", "absenceId"]`) → guardar. Si RRHH ya la borró (FK `SET NULL`),
sólo anula (como con vacaciones).

### Lectura: lo que suman los DTO

- `LeaveRequestDto` (Mis solicitudes): `IsExtension`, `AttachmentFileName` (nulo sin soporte); `HasAttachment` deja de ser fijo.
- `LeaveRequestInboxItemDto`: `IsExtension`; `HasAttachment` real.
- `LeaveRequestDetailDto`: `IsExtension`, `AttachmentFileName`, `ExtensionCandidates`
  (`IReadOnlyList<LeaveRequestExtensionCandidateDto>`), con
  `public sealed record LeaveRequestExtensionCandidateDto(Guid AbsenceId, DateOnly StartDate, DateOnly EndDate, int Days);`. Con un tipo de
  ausencia, `ReturnDate`, `AvailableDays` y `AvailableAfterDays` van nulos (el saldo y el regreso son de vacaciones; la mesa `7a` no los
  muestra).
- `ExtensionCandidates`: sólo en una `Pending` con `IsExtension`; si no, lista vacía. Son las ausencias del empleado en esa compañía para
  las que `AbsenceChain.ExtensionProblem(AbsenceTypeOf(type), StartDate, candidata)` es nulo y que ninguna otra ausencia prorroga ya, la más
  reciente primero. Lo arma `LeaveRequestReviewComposer` (suma `IAbsenceRepository`). BFF: quien aprueba tiene `request.manage`, no
  `period.read`, así que no puede listar ausencias por la ruta de nómina; y la pantalla no conoce la regla de los 30 días.
- `Days` de una ausencia son días calendario (la mesa `2` dice «3», no «3 hábiles»).

Notas BFF que van en los DTO: `AttachmentFileName` es el nombre que Storage verificó, para el botón de la mesa `7a` («incapacidad-eps.pdf»);
`HasAttachment` dibuja «Soporte» en la lista y la marca en la bandeja; `ExtensionCandidates` evita que la pantalla busque y filtre
ausencias.

### Contrato HTTP

Todas bajo `/api/v1/tenants/{tenantId}/payroll`, permiso en la ruta y en el handler (`PayrollAuthorization.EnsureAsync`), módulo `payroll`
activo.

```jsonc
// POST /my/requests/upload-session  (payroll.request.own) → 200
// cuerpo { "fileName": "incapacidad-eps.pdf", "mimeType": "application/pdf", "sizeBytes": 182044 }
{ "fileId": "…", "uploadUrl": "https://…", "headers": { "Content-Type": "application/pdf", "If-None-Match": "*" } }

// POST /my/requests  (payroll.request.own) → 201 MyRequestsDto
{ "type": "GeneralIllness", "companyId": null, "startDate": "2026-12-14", "endDate": "2026-12-16",
  "isExtension": false, "fileId": "…", "notes": null }

// GET /my/requests/{requestId}/attachment  (payroll.request.own) → 200   — sólo si la solicitud es de quien llama
// GET /requests/{requestId}/attachment     (payroll.request.manage) → 200
{ "url": "https://…" }   // firmada, 5 minutos

// POST /requests/{requestId}/approve  — If-Match, cuerpo opcional { "extensionOf": "<absenceId>" | null } → 200 LeaveRequestDetailDto
```

Validación del cuerpo de la sesión (422 `validation.failed`): `LeaveAttachmentUploadRequestValidator` sobre
`LeaveAttachmentUploadRequest(string? FileName, string? MimeType, long? SizeBytes)`, `Custom` como `LeaveRequestCreateRequestValidator`:
nombre vacío, de más de 260 o con ruta → `fileName`; extensión o tipo fuera de la política → `fileName` «Sube un PDF o una imagen (JPG, PNG o
WEBP).»; tamaño nulo, cero o mayor de 10 MB → `sizeBytes` «El soporte puede pesar hasta 10 MB.».

Códigos:

| Código | Estado | Cuándo |
|---|---|---|
| `payroll.request.attachment_required` | 422 (+ `errors.fileId`) | alta de `GeneralIllness`, `WorkAccident`, `Maternity` o `Paternity` sin `fileId` (criterio 1) — del contrato |
| `payroll.request.attachment_not_found` | 404 | descarga de una solicitud sin soporte, o cuyo archivo ya no está disponible — **nuevo** (desviación 1) |
| `payroll.request.not_found` | 404 | descarga del empleado de una solicitud ajena o inexistente; descarga del revisor de un id inexistente u otro tenant |
| `payroll.request.employee_not_linked` | 404 | sesión de subida, alta o descarga propia sin ficha vinculada |
| `validation.failed` | 422 | cuerpo de la sesión; `isExtension` o `fileId` que no corresponden; `fileId` inexistente, ajeno, sin subir, rechazado o de más de 12 h; `extensionOf` faltante o sobrante al aprobar |
| `payroll.absence.outside_contract`, `payroll.employee.not_liquidable`, `payroll.company.inactive` | 422 | alta y aprobación de una ausencia (las reglas del registro directo) |
| `payroll.absence.overlap` | 409 | alta (contra ausencias, vacaciones y solicitudes pendientes) y aprobación |
| `payroll.absence.extension_invalid` | 422 | aprobar con una `extensionOf` que no cumple la cadena; anular una ausencia que otra prorroga |
| `payroll.period.not_editable` | 422 | aprobar o anular sobre una quincena `Approved`/`Closed` |
| `payroll.request.not_pending`, `self_approval`, `not_approved`, 412, 428, 403 | — | los de la rebanada 4, sin cambio |

### Base de datos: migración `AddLeaveRequestAttachments`

Columnas nuevas en `payroll.leave_requests`: `is_extension boolean NOT NULL DEFAULT false`, `attachment_file_id uuid NULL`,
`attachment_file_name varchar(260) NULL`, `absence_id uuid NULL`.

- FK `FK_leave_requests_absences_absence_id` → `payroll.absences(id)` `ON DELETE SET NULL`, modelada en EF como la de vacaciones; índice
  único `IX_leave_requests_absence_id`. Sin FK a `storage.file_resources` (otro módulo; la consistencia la dan el barrido y el purgador).
- CK nuevos: `CK_leave_requests_absence` (`absence_id IS NULL OR status = 'Approved'`), `CK_leave_requests_attachment`
  (`(attachment_file_id IS NULL) = (attachment_file_name IS NULL)`), `CK_leave_requests_attachment_type`
  (`attachment_file_id IS NULL OR type <> 'Vacation'`), `CK_leave_requests_attachment_required`
  (`type NOT IN ('GeneralIllness','WorkAccident','Maternity','Paternity') OR attachment_file_id IS NOT NULL`),
  `CK_leave_requests_extension` (`NOT is_extension OR type IN ('GeneralIllness','WorkAccident')`). Las filas de las rebanadas 3 y 4 (todas
  `Vacation`, sin soporte, `is_extension` por defecto) los cumplen.
- `CK_leave_requests_type` se reemplaza por su versión con los siete tipos: EF genera `DropCheckConstraint` + `AddCheckConstraint` en el
  `Up`. Es ensanchar una restricción, **no** borrar datos (ninguna fila cambia ni se pierde); se informa igual en la revisión de `Up`.
- Todo lo genera `dotnet ef migrations add`. El `Up` sólo agrega columnas (la no anulable con `DEFAULT`), índices, FK y CK, y ensancha el CK
  de tipo. El `Down` quita lo agregado y vuelve al CK de un tipo.

### Piezas, capa y patrón

| Pieza | Módulo / capa | Patrón del repo |
|---|---|---|
| `LeaveRequestType` (+6), `LeaveRequestTypes`, `LeaveAttachment`, `LeaveRequest.CreateAbsence/EnsureAttachment/ApproveAbsence`, columnas | Payroll.Domain | Fábricas y transiciones con versión (`CreateVacation`, `Approve`); error con campo (`PayrollDomainException` + `fieldErrors`) |
| `PayrollErrorCodes.RequestAttachmentRequired/RequestAttachmentNotFound` | Payroll.Domain | Códigos centralizados |
| `AbsenceRegistrar` + `AbsenceDraft` | Payroll.Application | Servicio compartido extraído (`VacationRegistrar`) |
| `ILeaveAttachmentStore`, `LeaveAttachmentPolicy`, `LeaveAttachments.ResolveAsync` | Payroll.Application (puerto) | `IHrDocumentStore`, `HrDocumentPolicy`, `HrDocumentAttachment` |
| `LeaveAttachmentStore` | Bootstrapper | `HrDocumentStore` sobre `IStorageSystemUploads` |
| `LeaveRequestRules.CheckAbsenceAsync`, `EnsureFreeDaysAsync(type)` | Payroll.Application | Reglas compartidas, sin duplicar `AbsenceRules` |
| Validadores (`LeaveRequestCreateRequestValidator`, `LeaveRequestPreviewRequestValidator`, `LeaveAttachmentUploadRequestValidator`) | Payroll.Application | `LeaveRequestValidators.cs` |
| DTO (`LeaveRequestDto`, `LeaveRequestInboxItemDto`, `LeaveRequestDetailDto`, `LeaveRequestExtensionCandidateDto`, `LeaveAttachmentUploadRequest/SessionDto`, `LeaveAttachmentDownloadDto`, `LeaveRequestApproveRequest`) | Payroll.Application | DTO BFF con nota |
| `OpenLeaveAttachmentUpload.cs`, `GetLeaveAttachment.cs` (propio y del revisor), cambios en `CreateLeaveRequest.cs` y `ReviewLeaveRequest.cs` | Payroll.Application | `OpenMedicalExamUploadSession`, `GetHrFileDownloadUrl`, `CancelLeaveRequest` (dueño por ficha) |
| `ILeaveRequestRepository.FindNamedAttachmentsAsync` | Payroll.Application / Infrastructure | Repositorio acotado al tenant |
| Configuración EF y migración | Payroll.Infrastructure | `ConfigureLeaveRequest`, FK interna `HasOne<T>()` |
| Rutas | Payroll.Api `MapLeaveRequests` y `MapVacationBalance` (donde viven las de `/my/requests`) | `IfMatchOf`, cuerpo anulable de `reject` |
| `FileOwnerType.LeaveAttachment`, `SystemOwnedFiles`, `FileOwnerModules` | Storage.Domain / Application | Dueño de sistema (`HrDocument`) |
| `FileResource.PurgeUnreferencedLeaveAttachment`, `UnreferencedFileReleaser.PurgeAsync`, `UnreferencedFileSweep.PurgesObjects`, `LeaveAttachmentSweep` | Storage.Domain / Infrastructure | `PurgeUnclaimedSupportAttachment`, `ChatbotMediaSweep`, `FileObjectPurge` |
| `ILeaveAttachmentReferences` + `LeaveAttachmentReferences` | Storage.Application (puerto) / Bootstrapper | `IHrDocumentReferences` / `HrDocumentReferences` |
| Registros | Bootstrapper `PayrollRegistration`, `StorageRegistration`, `StorageInfrastructureExtensions` | Registro a mano |

Sin permiso nuevo (`payroll.request.own` y `payroll.request.manage` existen: el permiso de descarga es «propio» porque sólo lo dan esas dos
rutas, nunca `storage.file.read`), sin tabla nueva (el purgador de nómina ya borra `payroll.leave_requests`; la FK `SET NULL` interna no
cambia su orden), sin SQL crudo entre módulos y sin referencia directa entre módulos (los dos adaptadores viven en Bootstrapper).

### Alternativas descartadas

- **Camino corto: subir por `POST /files` de Storage con dueño `User`.** El soporte quedaría en la consola de Storage para cualquiera con
  `storage.file.read` (núcleo): rompe el criterio 2 y la decisión de arquitectura del contrato.
- **`ownerId = tenantId`, como Hr.** Un empleado podría nombrar en su solicitud un archivo que subió otro empleado del tenant; con
  `employeeId` el par lo impide en Storage.
- **Dejar el soporte en `Deleted` con el barrido genérico (`SoftDelete`).** El objeto se queda en R2 para siempre: el criterio pide purga y es
  dato de salud.
- **Reusar `HrDocumentPurge` (marca + dos preguntas).** Existe porque un PDF de Hr se suelta mientras otro registro lo puede tomar;
  el soporte nunca cambia de solicitud y la regla de 12 h cierra la ventana: la purga directa basta.
- **Copiar los pasos del alta y el borrado de ausencias en los handlers de revisión, o despachar `CreateAbsenceCommand`.** Dos copias de reglas
  divergen; el comando guarda en su propia transacción y exige `period.manage`. Se extrae `AbsenceRegistrar`, como `VacationRegistrar`.
- **Una tabla de adjuntos aparte.** Una solicitud lleva a lo sumo un soporte y nunca lo cambia: dos columnas bastan.
- **Que el empleado elija de cuál incapacidad es prórroga.** El owner decidió lo contrario (comentario APROBADO del 2026-12-13).
- **Que la pantalla liste ausencias por `GET …/absences` para elegir la prórroga.** Pide `period.read`, que quien aprueba puede no tener, y la
  pantalla tendría que conocer la regla de la cadena.
- **Copiar la nota de la solicitud a la ausencia.** Esparce texto libre de salud a otra tabla y otra pantalla sin que nadie lo pida.
- **Exigir `startDate >= hoy` también en las ausencias.** Una incapacidad se reporta después de empezar; el registro directo tampoco lo exige.
- **Auditar el nombre del campo `type`, `notes` o `fileId`.** El precedente de ausencias no los nombra; la tarjeta lo pide explícito.
- **Auditar cada descarga.** Ni Hr (`GetHrFileDownloadUrl`) ni Storage por `IStorageSystemUploads` lo hacen; sería un patrón nuevo.
- **Responder 404 `not_found` a una solicitud sin soporte.** Diría que la solicitud no existe; la pantalla no podría distinguirlo.

### Desviaciones del contrato aprobado (se registran en el comentario de cierre)

1. **Código nuevo** 404 `payroll.request.attachment_not_found` (descarga sin soporte o con el archivo ya no disponible): el contrato no lo nombra.
2. **Campo nuevo** `extensionOf` en el cuerpo de `approve` (y `ExtensionCandidates` en el detalle): es cómo «quien aprueba elige de cuál
   incapacidad» (decisión del owner) llega al backend.
3. **Campos aditivos de lectura:** `isExtension` y `attachmentFileName` en Mis solicitudes y en el detalle, `isExtension` en la bandeja
   (comentario del owner: «si la solicitud tiene soporte y el nombre del archivo»).
4. **Forma:** la sesión de subida recibe `{ fileName, mimeType, sizeBytes }` y responde `{ fileId, uploadUrl, headers }` (la de Hr); las
   descargas responden `{ url }` firmada de 5 minutos (`HrDownloadUrlDto`). Un `fileId` inexistente, rechazado o viejo es `validation.failed`
   en `fileId`, sin código propio.
5. **Reglas tomadas en el spec:** PDF o imagen (JPG, PNG, WEBP) de hasta 10 MB; un soporte subido hace más de 12 h no se acepta; las
   ausencias se pueden reportar con fecha pasada; los días de una ausencia son calendario; la ausencia aprobada nace sin nota ni IBC; el
   saldo pendiente sólo cuenta vacaciones; la ausencia no muestra regreso ni saldo; el preview sigue siendo sólo de vacaciones; la auditoría
   del alta de una ausencia nombra sólo `companyId`, `startDate`, `endDate`.
6. **Efecto en el registro directo de ausencias:** ninguno; `CreateAbsenceHandler` y `DeleteAbsenceHandler` pasan por `AbsenceRegistrar` sin
   cambio (las pruebas de `PayrollAbsencesApiTests` siguen verdes sin tocarlas).

Decisiones del owner abiertas: ninguna. No hay decisión de producto pendiente ni `Up` que borre datos (el reemplazo de
`CK_leave_requests_type` sólo ensancha la restricción).

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
|---|---|
| Fábrica y transición de la solicitud | `src/Modules/Payroll/Modules.Payroll.Domain/LeaveRequest.cs` (`CreateVacation`, `Approve`) |
| Error de dominio con campo | `src/Modules/Payroll/Modules.Payroll.Application/GenerateBankFile.cs` (`BankFileAccountInvalid` con `fieldErrors`) |
| Registrador extraído | `src/Modules/Payroll/Modules.Payroll.Application/VacationRegistrar.cs`; origen `SaveAbsence.cs` (`CreateAbsenceHandler`), `DeleteAbsence.cs` |
| Puerto del archivo y política | `src/Modules/Hr/Modules.Hr.Application/IHrDocumentStore.cs`; resolver al escribir `HrDocumentAttachment.cs` |
| Ventana de 12 h | `src/Modules/Messaging/Modules.Messaging.Application/TemplateHeaderImages.cs` (`TemplateHeaderImagePolicy.MaxUploadAge`) |
| Adaptador sobre Storage y su prueba | `src/Bootstrapper/HrDocumentStore.cs`; `tests/Bootstrapper/Bootstrapper.UnitTests/HrDocumentStoreTests.cs` |
| Sesión de subida con permiso propio | `src/Modules/Hr/Modules.Hr.Application/MedicalExams/OpenMedicalExamUploadSession.cs`; ruta en `MedicalExamEndpoints.cs` |
| Descarga con permiso propio | `src/Modules/Hr/Modules.Hr.Application/GetHrFileDownloadUrl.cs` |
| Solicitud del empleado por ficha (404 ajena) | `src/Modules/Payroll/Modules.Payroll.Application/CancelLeaveRequest.cs` |
| Dueño de sistema en Storage | `src/Modules/Storage/Modules.Storage.Domain/FileResourceEnums.cs` (`HrDocument`), `FileOwnerModules.cs`; pruebas `FileOwnerModulesTests.cs`, `FileOwnerModuleHandlersTests.cs`, `SystemOwnedFilesApiTests.cs` |
| Purga de un dueño concreto | `FileResource.PurgeUnclaimedSupportAttachment`; `src/Modules/Storage/Modules.Storage.Application/FileObjectPurge.cs` |
| Barrido diario | `src/Modules/Storage/Modules.Storage.Infrastructure/UnreferencedFiles/ChatbotMediaSweep.cs`, `UnreferencedFileReleaser.cs`; pruebas `tests/Modules/Storage/Modules.Storage.UnitTests/ChatbotMediaSweepTests.cs`, `tests/Modules/Storage/Modules.Storage.IntegrationTests/TemplateHeaderImageSweepTests.cs` |
| Referencias desde Bootstrapper y su prueba de composición | `src/Bootstrapper/HrDocumentReferences.cs`; `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrDocumentReferencesTests.cs` |
| Purgador de empresa probado | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollTenantDataPurgerTests.cs` (`TenantDataPurgerRows`) |
| Fake del puerto en el fixture | `tests/Modules/Hr/Modules.Hr.IntegrationTests/FakeHrDocumentStore.cs` y su registro en `HrApiSeeds.cs` |
| Auditoría sin tipo ni notas | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollAbsencesApiTests.cs` (`TheAuditNamesFieldsButNeverTheTypeOrTheNotes`, `AuditFieldsAsync`) |
| Nada sensible en `platform.request_failures` | `tests/Modules/Integrations/Modules.Integrations.IntegrationTests/ConnectionSecretLeakTests.cs` |
| Escena, revisor y evidencia | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollLeaveReviewApiTests.cs` (`NewLeaveSceneAsync`, `ApiEvidence.WriteAsync`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: BFF con el motivo en el DTO (`attachmentFileName`, `extensionCandidates`); aislamiento de tenant en doble capa
  (ruta + `PayrollAuthorization`; 403 otro tenant, 404 id ajeno); validador para el 422 con `errors`; ningún status a mano; auditoría en la
  misma transacción; ninguna prueba que mire sólo el status.
- `CLAUDE.md` § Reglas duras: el `Up` de `AddLeaveRequestAttachments` no borra datos (se revisa e informa antes del merge, incluido el
  reemplazo de `CK_leave_requests_type`); TDD con RED y GREEN literales; no inventar (código nuevo y campo nuevo van como desviaciones);
  commits con `Session:` y `Co-Authored-By:`; `docs/estado.md` no se toca en la rama; nunca imprimir secretos.
- `CLAUDE.md` § Gotchas: `.cs` con la herramienta de edición; rutas absolutas del worktree y `git status --short` en el checkout principal;
  `dotnet build | tail` esconde el exit code; `Api.exe` bloquea el build.
- `CLAUDE.md` § Verificación y § Ejecución por bloques: integración filtrada por nombre con `-e DOCKER_HOST=npipe://./pipe/kiri`, la clase
  completa una vez por bloque, el gate no lo corre el implementador; nunca dos corridas de integración a la vez.
- `.claude/rules/storage-r2.md`: el soporte sube por URL prefirmada al bucket privado (staging) por `IStorageSystemUploads`, nada nuevo de
  `PutObjectRequest`; la URL firmada se toma de `Uri.AbsoluteUri`, nunca `ToString()` (sesión y descarga).
- `.claude/rules/rrhh.md`: no aplica al soporte (no es un `HrDocument`, no entra en `IHrDocumentUsage`); se cita porque el diseño calca su
  puerto y para no tocar `FileResource.SoftDelete` de `HrDocument`.
- `.claude/rules/tenancy-y-servicios.md` § «Eliminar una empresa»: sin tabla nueva; los soportes los borra `StorageTenantDataPurger` (se
  prueba en B3); la FK `SET NULL` interna no cambia el orden de la purga de nómina (C9).
- `.claude/rules/pruebas-y-entorno-local.md`: reglas puras en `*.UnitTests`; Postgres sólo para HTTP y base; stub de auth con permisos
  explícitos; datos de seed.
- `.claude/rules/build-y-despliegue.md`: `dotnet ef migrations add AddLeaveRequestAttachments --project src/Modules/Payroll/Modules.Payroll.Infrastructure --context PayrollDbContext -o Persistence/Migrations`;
  aditiva (expand): un pod viejo no nombra las columnas nuevas y la no anulable tiene `DEFAULT`.
- `.claude/rules/sql-entre-modulos.md` y `.claude/rules/companies.md`: no se agrega SQL crudo entre módulos ni escritor nuevo de una tabla sin
  FK (`leave_requests.company_id` ya tiene FK); la FK nueva apunta a `payroll.absences`, dentro del módulo.
- `qcode-dev-ai` `docs/atajos.md` y `docs/evidencia.md`.

## 5. Archivos

Producción, Payroll:

- `src/Modules/Payroll/Modules.Payroll.Domain/LeaveRequestType.cs` — los seis tipos de ausencia.
- `src/Modules/Payroll/Modules.Payroll.Domain/LeaveRequestTypes.cs` (nuevo) — `IsAbsence`, `AbsenceTypeOf`, `RequiresAttachment`, `CanBeExtension`.
- `src/Modules/Payroll/Modules.Payroll.Domain/LeaveAttachment.cs` (nuevo) — el soporte guardado (id y nombre).
- `src/Modules/Payroll/Modules.Payroll.Domain/LeaveRequest.cs` — `IsExtension`, `AttachmentFileId/Name`, `AbsenceId`, `CreateAbsence`, `EnsureAttachment`, `ApproveAbsence`, guardas de tipo, `Annul` limpia `AbsenceId`.
- `src/Modules/Payroll/Modules.Payroll.Domain/PayrollErrorCodes.cs` — `RequestAttachmentRequired`, `RequestAttachmentNotFound`.
- `src/Modules/Payroll/Modules.Payroll.Application/AbsenceRegistrar.cs` (nuevo) — `AbsenceDraft`, `RegisterAsync`, `RemoveAsync`.
- `src/Modules/Payroll/Modules.Payroll.Application/SaveAbsence.cs` — `CreateAbsenceHandler` usa el registrador.
- `src/Modules/Payroll/Modules.Payroll.Application/DeleteAbsence.cs` — usa `RemoveAsync`.
- `src/Modules/Payroll/Modules.Payroll.Application/ILeaveAttachmentStore.cs` (nuevo) — puerto, estados y `LeaveAttachmentPolicy`.
- `src/Modules/Payroll/Modules.Payroll.Application/LeaveAttachments.cs` (nuevo) — `ResolveAsync` y la URL de descarga compartida.
- `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestDtos.cs` — `LeaveRequestCreateRequest` (+`IsExtension`, `FileId`), `LeaveRequestDto` (+`IsExtension`, `AttachmentFileName`), `LeaveAttachmentUploadRequest`, `LeaveAttachmentUploadSessionDto`, `LeaveAttachmentDownloadDto`.
- `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestReviewDtos.cs` — `LeaveRequestApproveRequest`, `IsExtension`, `AttachmentFileName`, `ExtensionCandidates`, `LeaveRequestExtensionCandidateDto`, notas BFF.
- `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestValidators.cs` — reglas nuevas del alta, preview sólo de vacaciones, `LeaveAttachmentUploadRequestValidator`.
- `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestRules.cs` — `CheckAbsenceAsync`, `EnsureFreeDaysAsync` con tipo.
- `src/Modules/Payroll/Modules.Payroll.Application/CreateLeaveRequest.cs` — rama de ausencia.
- `src/Modules/Payroll/Modules.Payroll.Application/OpenLeaveAttachmentUpload.cs` (nuevo) — comando y handler de la sesión.
- `src/Modules/Payroll/Modules.Payroll.Application/GetLeaveAttachment.cs` (nuevo) — consultas y handlers de las dos descargas.
- `src/Modules/Payroll/Modules.Payroll.Application/ReviewLeaveRequest.cs` — aprobar con cuerpo y rama de ausencia; anular ausencia.
- `src/Modules/Payroll/Modules.Payroll.Application/MyRequestsComposer.cs` — `HasAttachment`, `IsExtension`, `AttachmentFileName`.
- `src/Modules/Payroll/Modules.Payroll.Application/LeaveRequestReviewComposer.cs` — campos nuevos, candidatas, nulos de saldo y regreso en ausencias.
- `src/Modules/Payroll/Modules.Payroll.Application/VacationBalanceComposer.cs` — pendientes sólo de vacaciones.
- `src/Modules/Payroll/Modules.Payroll.Application/ILeaveRequestRepository.cs` — `FindNamedAttachmentsAsync`.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/LeaveRequestRepository.cs` — su implementación acotada al tenant.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollDbContext.cs` — columnas, CK, índice y FK en `ConfigureLeaveRequest`.
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/Migrations/<ts>_AddLeaveRequestAttachments.cs` y `.Designer.cs` (generados).
- `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/Migrations/PayrollDbContextModelSnapshot.cs` (generado).
- `src/Modules/Payroll/Modules.Payroll.Api/PayrollEndpoints.cs` — `upload-session`, las dos descargas, cuerpo opcional de `approve`.

Producción, Storage y Bootstrapper:

- `src/Modules/Storage/Modules.Storage.Domain/FileResourceEnums.cs` — `LeaveAttachment = 21` y `SystemOwnedFiles`.
- `src/Modules/Storage/Modules.Storage.Domain/FileResource.cs` — `PurgeUnreferencedLeaveAttachment`.
- `src/Modules/Storage/Modules.Storage.Application/FileOwnerModules.cs` — `LeaveAttachment` → `Payroll`.
- `src/Modules/Storage/Modules.Storage.Application/ILeaveAttachmentReferences.cs` (nuevo) — el puerto de uso.
- `src/Modules/Storage/Modules.Storage.Infrastructure/UnreferencedFiles/UnreferencedFileReleaser.cs` — `PurgeAsync`.
- `src/Modules/Storage/Modules.Storage.Infrastructure/UnreferencedFiles/UnreferencedFileSweep.cs` — `PurgesObjects`.
- `src/Modules/Storage/Modules.Storage.Infrastructure/UnreferencedFiles/LeaveAttachmentSweep.cs` (nuevo) — el barrido que purga.
- `src/Modules/Storage/Modules.Storage.Infrastructure/StorageInfrastructureExtensions.cs` — registra el barrido.
- `src/Bootstrapper/LeaveAttachmentStore.cs` (nuevo) — adaptador de `ILeaveAttachmentStore`.
- `src/Bootstrapper/LeaveAttachmentReferences.cs` (nuevo) — adaptador de `ILeaveAttachmentReferences`.
- `src/Bootstrapper/Registration/PayrollRegistration.cs` — `AbsenceRegistrar`, `ILeaveAttachmentStore`, handlers nuevos, validador.
- `src/Bootstrapper/Registration/StorageRegistration.cs` — `ILeaveAttachmentReferences` en `AddStorageModuleAdapters`.

Documentación:

- `docs/glosario.md` — término **Soporte de la incapacidad** (`attachment`), tras **Solicitud**.
- `README.md` — en «Nómina: solicitudes del empleado»: tipos, `isExtension`, `fileId`, sesión de subida, descarga propia, reglas y códigos; en
  «Nómina: revisión de solicitudes»: descarga del revisor, `extensionOf` al aprobar, candidatas, campos nuevos.

Pruebas:

- `tests/Modules/Payroll/Modules.Payroll.UnitTests/LeaveRequestTests.cs` — fábrica y transiciones de ausencia.
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/LeaveRequestTypesTests.cs` (nuevo) — reglas por tipo.
- `tests/Modules/Payroll/Modules.Payroll.UnitTests/LeaveRequestValidatorsTests.cs` — alta, preview y sesión (y compila con el record nuevo).
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` — línea del validador de la sesión.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollPersistenceTests.cs` — ida y vuelta, CK, FK `SET NULL`, `FindNamedAttachmentsAsync`.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/FakeLeaveAttachmentStore.cs` (nuevo) — el puerto en memoria.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollApiSeeds.cs` — registra el fake en `PayrollApiFixture`.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollLeaveAttachmentReferencesTests.cs` (nuevo) — composición del adaptador.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollLeaveAttachmentsApiTests.cs` (nuevo) — rutas, reglas, privacidad y evidencia.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollVacationBalanceApiTests.cs` — pendientes sin ausencias.
- `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollTenantDataPurgerTests.cs` — siembra además una incapacidad aprobada.
- `tests/Bootstrapper/Bootstrapper.UnitTests/LeaveAttachmentStoreTests.cs` (nuevo) — el adaptador.
- `tests/Modules/Storage/Modules.Storage.UnitTests/FileOwnerModulesTests.cs` — módulo y dueño de sistema.
- `tests/Modules/Storage/Modules.Storage.UnitTests/FileOwnerModuleHandlersTests.cs` — la lista de dueños de sistema.
- `tests/Modules/Storage/Modules.Storage.UnitTests/FileResourceTests.cs` — `PurgeUnreferencedLeaveAttachment`.
- `tests/Modules/Storage/Modules.Storage.UnitTests/LeaveAttachmentSweepTests.cs` (nuevo) — el barrido en unitario.
- `tests/Modules/Storage/Modules.Storage.IntegrationTests/LeaveAttachmentSweepTests.cs` (nuevo) — el barrido contra Postgres.
- `tests/Modules/Storage/Modules.Storage.IntegrationTests/StorageTenantDataPurgerTests.cs` (nuevo) — la empresa eliminada se lleva sus soportes.
- `tests/Modules/Storage/Modules.Storage.IntegrationTests/SystemOwnedFilesApiTests.cs` — `LeaveAttachment` en `SystemOwners` y sus ramas de `ownerId`.

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por paso. RED de compilación con la salida del build; la integración se corre
filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`, `-e DOCKER_HOST=npipe://./pipe/kiri`) y la clase completa una vez al final
del bloque. El gate no lo corre el implementador. Nombres de prueba sin guiones bajos (CA1707). Los valores esperados son literales
resueltos a mano, nunca calculados en la prueba.

Escenas de API: reloj `2026-12-13T15:00Z` (domingo), `NewLeaveSceneAsync` con alta 2025-06-13, contrato `Employee` en la compañía de la
siembra, la quincena que cubre del 1 al 15 de diciembre. Revisor `scene.Tenant.Client("payroll.request.manage")`, RRHH `scene.Tenant.Payroll`.
Soportes del fake: `incapacidad-eps.pdf` (`application/pdf`) y `licencia.jpg` (`image/jpeg`), nombres de seed. Fechas: del 14 al 16 de
diciembre son 3 días calendario; del 9 al 11, 3; del 7 al 11, 5.

### Bloque A — dominio, validación y registrador

**A1. Tipos y reglas puras.**
RED: `LeaveRequestTypesTests`:
- `EachAbsenceTypeMapsToTheAbsenceOfTheSameName` (Theory de los seis → el `AbsenceType` del mismo nombre) y
  `AVacationIsNotAnAbsence` (`IsAbsence(Vacation)` false; `AbsenceTypeOf(Vacation)` → `ArgumentException`).
- `TheAttachmentIsRequiredForIllnessesAndBirths` (Theory: `GeneralIllness`, `WorkAccident`, `Maternity`, `Paternity` → true; `PaidLeave`,
  `UnpaidLeave`, `Vacation` → false).
- `OnlyAnIllnessOrAWorkAccidentCanBeAnExtension` (Theory de los siete).
RED = no compila. GREEN: enum y `LeaveRequestTypes`.

**A2. Fábrica y transiciones de ausencia (criterios 1 y 4, en unitario).**
RED: en `LeaveRequestTests`:
- `CreatingAnIllnessWithItsAttachmentLeavesItPending`: del 14 al 16, soporte `("…", "incapacidad-eps.pdf")` → `Pending`, `Days 3`,
  `ExceedsBalance false`, `AttachmentFileId`/`AttachmentFileName` puestos, `IsExtension false`, `Version 1`.
- `CreatingWithoutTheRequiredAttachmentThrowsAttachmentRequired` (Theory: los cuatro tipos que lo exigen) → `PayrollDomainException`
  `Code == "payroll.request.attachment_required"`, `FieldErrors` con la sola clave `fileId`, y el mensaje no contiene el nombre del tipo.
- `ALeaveWithoutAttachmentIsAllowed` (Theory: `PaidLeave`, `UnpaidLeave`) → sin soporte, `Pending`.
- `AnExtensionOfAPaidLeaveIsRejected` → `ArgumentException`; `CreateAbsenceRejectsAVacation` → `ArgumentException`.
- `ALongerFileNameThanStorageAllowsIsRejected` (261 caracteres en `LeaveAttachment`) → `ArgumentException`.
- `ApprovingAnIllnessSetsItsAbsence`: `ApproveAbsence` → `Approved`, `AbsenceId`, `Reviewed*`, `Version 2`; `ApprovingYourOwnIllnessThrowsSelfApproval`.
- `ApprovingAVacationAsAnAbsenceOrTheOtherWayThrows` (dos casos, `InvalidOperationException`).
- `AnnullingAnApprovedIllnessClearsItsAbsence`: `AbsenceId null`, `Annulled`, `Version 3`.
RED = no compila. GREEN: § Modelo y los dos códigos.

**A3. Validadores.**
RED: en `LeaveRequestValidatorsTests`:
- `AnyOfTheSevenTypesIsValid` (Theory) y `AnUnknownTypeFailsOnType` (`"Sick"`).
- `OnlyAnIllnessCanBeAnExtension` (`PaidLeave` con `isExtension: true` → error `IsExtension`; `GeneralIllness` sin error).
- `AVacationCannotCarryAnAttachment` (`Vacation` con `fileId` → error `FileId`).
- `ThePreviewOnlyTakesVacations` (`GeneralIllness` en el preview → error `Type`).
- `TheUploadSessionAcceptsAPdfOrAnImageUpToTenMegabytes` (Theory: `a.pdf`/`application/pdf`/10 485 760; `b.jpg`/`image/jpeg`; `c.png`;
  `d.webp`) y `TheUploadSessionRejectsTheRest` (Theory: `a.docx` con su MIME → `FileName`; `a.pdf` con `image/png` → `FileName`; `""` →
  `FileName`; `../a.pdf` → `FileName`; 10 485 761 bytes → `SizeBytes`; 0 → `SizeBytes`; nulo → `SizeBytes`).
RED = no compila. GREEN: validadores (§ Reglas del alta y § Contrato). Correr `ValidationErrorKeyTests.EveryValidatorRuleKeepsItsHttpKey`: RED
con la línea que falta (salida literal); GREEN agregando `Modules.Payroll.Application.LeaveAttachmentUploadRequestValidator | . | <sin nombre>`.

**A4. `AbsenceRegistrar` (sin cambio de comportamiento).**
Prueba que protege: `PayrollAbsencesApiTests` y `PayrollAbsencesPeriodsApiTests` enteras, sin tocarlas. Antes del refactor se corren y se
guarda el resumen; después, el mismo resultado. Cambio: `AbsenceDraft`, `RegisterAsync`, `RemoveAsync`; `CreateAbsenceHandler` y
`DeleteAbsenceHandler` lo usan; registro en `PayrollRegistration`.
Al final del bloque: `Modules.Payroll.UnitTests` completo y `ValidationErrorKeyTests`.

### Bloque B — Storage, persistencia y puertos

**B1. Dueño de sistema nuevo.**
RED: en `FileOwnerModulesTests`, `ALeaveAttachmentBelongsToPayroll` y `ALeaveAttachmentIsSystemOwned` (y la de las claves = enum y
`TheOwnerTypeNameFitsItsColumn` siguen); en `FileOwnerModuleHandlersTests`, la lista esperada suma `LeaveAttachment`; en
`SystemOwnedFilesApiTests`, `SystemOwners` suma `LeaveAttachment` y sus ramas de `ownerId` (líneas de `MessageTemplate or ChatbotMedia or
HrDocument`) lo tratan como dueño atado a un id. RED = no compila. GREEN: enum, `SystemOwnedFiles`, `FileOwnerModules`.

**B2. Purga del soporte huérfano (criterio 5, segunda mitad).**
RED: en `FileResourceTests`, `AnAvailableLeaveAttachmentIsPurged` (→ `Purged`, `DeletedAt`) y `PurgingALeaveAttachmentRejectsOtherOwnersOrStates`
(Theory: un `ChatbotMedia` disponible; un `LeaveAttachment` `Deleted`) → `storage.file.invalid_state`.
`LeaveAttachmentSweepTests` (unitario, dobles de `UnreferencedFileTestDoubles.cs`/`ChatbotMediaSweepTests`):
- `AnUnnamedLeaveAttachmentOlderThanADayIsPurgedWithItsObjects`: uno de hace 2 días sin referencias, uno de hace 23 h y un `ChatbotMedia` de
  hace 2 días → 1 purgado: `Purged`, su clave final y la de staging en las borradas de R2, auditoría `storage.file.purged` motivo
  `leave_attachment_unreferenced`; los otros dos intactos y nunca preguntados.
- `ANamedOneIsKept` y `ItIsKeptWhenTheSecondQuestionFindsItNamed` (la segunda pregunta bajo candado responde que sí → sin borrar en R2,
  `Available`).
- `AFailingReferenceQuestionKeepsEveryFileOfThatTenant`.
`UnreferencedFileSweepWorkerTests` y `ChatbotMediaSweepTests`/`TemplateHeaderImageSweepTests` siguen verdes (los barridos existentes siguen
con `SoftDelete`). RED = no compila. GREEN: § Storage (método de dominio, `PurgeAsync`, `PurgesObjects`, `LeaveAttachmentSweep`, registro).
Integración: `LeaveAttachmentSweepTests` (Storage.IntegrationTests, como `TemplateHeaderImageSweepTests`):
`AStaleUnnamedLeaveAttachmentIsPurgedAndARecentOrNamedOneIsKept` — tres soportes abiertos y completados por `IStorageSystemUploads`
(`LeaveAttachment`, `ownerId` un empleado), dos envejecidos con `UPDATE … created_at = now() - interval '2 days'`, uno de ellos nombrado por el
doble de referencias → el no nombrado `Purged` y fuera de `factory.ObjectStorage`; los otros `Available`; una sola auditoría
`storage.file.purged`.

**B3. La empresa eliminada se lleva sus soportes (criterio 5, primera mitad).**
RED: `StorageTenantDataPurgerTests.ThePurgeDeletesTheLeaveAttachmentsOfTheTenantAndKeepsTheOtherOne` — en dos tenants, un soporte
`LeaveAttachment` disponible cada uno (por `IStorageSystemUploads`); el purgador `storage` sobre el primero → ninguna fila de
`storage.file_resources` del primero, su objeto fuera de `factory.ObjectStorage`; el del segundo intacto (fila y objeto); una segunda
corrida devuelve 0. Si pasa a la primera (el purgador ya cubre todo dueño), el RED es la prueba con el purgador sustituido por uno que no
borra (salida literal) y se deja constancia en el commit.

**B4. Columnas, CK, FK y lectura de referencias.**
RED: en `PayrollPersistenceTests`:
- `AnIllnessRoundTripsItsAttachmentAndExtension`: una solicitud `GeneralIllness` con soporte e `isExtension` vuelve igual; aprobada con una
  `Absence` guardada vuelve con `AbsenceId`.
- `DeletingTheAbsenceOfAnApprovedIllnessLeavesItWithoutAbsence` (FK `SET NULL`).
- `AnIllnessWithoutAttachmentViolatesTheCheck` (`INSERT` crudo → `CK_leave_requests_attachment_required`),
  `AHalfAttachmentViolatesTheCheck` (id sin nombre → `CK_leave_requests_attachment`), `AVacationWithAttachmentViolatesTheCheck`,
  `AnExtensionOfAPaidLeaveViolatesTheCheck`, `AnAbsenceOnAPendingRequestViolatesTheCheck`.
- `FindNamedAttachmentsGivesOnlyThoseOfTheTenant`: dos soportes nombrados en el tenant (uno en una rechazada), uno en otro tenant y un id
  suelto → los dos del tenant.
RED = no compila. GREEN: `ConfigureLeaveRequest`, `dotnet ef migrations add AddLeaveRequestAttachments …`, revisar que el `Up` sólo agregue
y ensanche `CK_leave_requests_type`; `FindNamedAttachmentsAsync`. Correr también `ALeaveRequestRoundTripsItsFields` y
`AReviewedRequestRoundTripsItsReview`.

**B5. Puertos y adaptadores.**
RED: `LeaveAttachmentStoreTests` (Bootstrapper.UnitTests, como `HrDocumentStoreTests`):
- `OpenCreatesALeaveAttachmentOwnedByTheEmployeeWithTheTenMegabyteCap` (`(TenantId, LeaveAttachment, EmployeeId)`, tope 10 485 760).
- `WhenStorageRejectsTheDeclarationItIs422OnFileName` (Theory: `type_not_allowed`, `mime_mismatch`, `size_invalid`) → `ValidationException`
  con `fileName`.
- `CompleteGivesTheStoredNameAndWhenItWasUploaded` (`Available`, nombre guardado distinto del declarado, `UploadedAt` = `CreatedAt`).
- `CompleteOfAnotherEmployeesFileIsNotFound` y `TheDownloadUrlIsOnlyForAnAvailableFileOfThatEmployee`.
`PayrollLeaveAttachmentReferencesTests` (Payroll.IntegrationTests, como `HrDocumentReferencesTests`): `TheHostResolvesTheBootstrapperAdapter`
(`"Bootstrapper.LeaveAttachmentReferences"`) y `ANamedAttachmentIsReferencedAndAForeignOrLooseOneIsNot` (la empleada reporta una incapacidad
con soporte por la API → el id está; un id suelto y el mismo id preguntado con otro tenant, no).
RED = no compila. GREEN: `ILeaveAttachmentStore` y política, `LeaveAttachmentStore`, `ILeaveAttachmentReferences`, `LeaveAttachmentReferences`,
registros; `FakeLeaveAttachmentStore` (sesiones abiertas, sembrar `Available`/`Rejected`/`NotUploaded` con nombre, empleado y `UploadedAt`;
descarga `https://files.test/{fileId}`) registrado en `PayrollApiFixture` como `FakeHrDocumentStore` en `HrApiSeeds`. (La prueba de referencias
necesita el alta del bloque C: si el implementador del bloque B no la tiene, la deja escrita y en rojo por ruta y la cierra C2.)
Al final del bloque: `Modules.Storage.UnitTests`, `LeaveAttachmentSweepTests`, `StorageTenantDataPurgerTests`, `SystemOwnedFilesApiTests`,
`PayrollPersistenceTests` y `Bootstrapper.UnitTests` completas.

### Bloque C — casos de uso, rutas, evidencia y documentación

Clase nueva `PayrollLeaveAttachmentsApiTests` con helpers privados: `UploadSessionAsync`, `ReportAsync(type, start, end, fileId, isExtension,
notes)` (siempre por `POST /my/requests`, nunca SQL), `ApproveAsync(id, version, extensionOf)`, `AnnulAsync`, `RegisterHrAbsenceAsync`
(RRHH por `POST …/absences`).

**C1. Sesión de subida.**
RED: `OpensAnUploadSessionForTheLinkedEmployee` — la empleada pide `{ "fileName": "incapacidad-eps.pdf", "mimeType": "application/pdf",
"sizeBytes": 182044 }` → 200 con `fileId`, `uploadUrl`, `headers`; el fake registró una apertura con el tenant y el `employeeId` de la escena.
Evidencia `PayrollLeaveAttachments_sesion_de_subida.json`. Compila y falla por ruta (salida literal).
GREEN: `OpenLeaveAttachmentUploadCommand/Handler`, ruta `group.MapPost("/my/requests/upload-session", …).RequireAuthorization(PayrollPermissions.RequestOwn).Accepts<LeaveAttachmentUploadRequest>("application/json").Produces<LeaveAttachmentUploadSessionDto>().ProducesProblem(403).ProducesProblem(404).ProducesProblem(422)`.
Casos: `AWordFileIs422OnFileName` (`.docx`, sin apertura en el fake); `WithoutALinkedFileTheSessionIs404` (`employee_not_linked`);
`WithoutRequestOwnTheSessionIs403`.

**C2. Reportar y pedir (criterio 1).**
RED: `ReportingAnIllnessWithItsAttachmentCreatesAPendingRequest` — soporte sembrado `incapacidad-eps.pdf` de la empleada; `GeneralIllness`
del 14 al 16 → 201; en `requests` la nueva con `type "GeneralIllness"`, `status "Pending"`, `days 3`, `hasAttachment true`,
`attachmentFileName "incapacidad-eps.pdf"`, `isExtension false`, `exceedsBalance false`; el saldo `pendingDays 0`. Evidencia
`PayrollLeaveAttachments_reporta_incapacidad.json`. Compila y falla (422 de tipo, salida literal).
GREEN: § Reglas del alta (rama de ausencia, `CheckAbsenceAsync`, `EnsureFreeDaysAsync(type)`, `ResolveAsync`, auditoría) y `MyRequestsComposer`.
Casos uno a uno:
- `AnIllnessWithoutAttachmentIs422AttachmentRequired` (Theory: `GeneralIllness`, `WorkAccident`, `Maternity`, `Paternity`) → 422
  `payroll.request.attachment_required`, `errors.fileId`, sin solicitud creada. Evidencia (la de `GeneralIllness`)
  `PayrollLeaveAttachments_incapacidad_sin_soporte_422.json`.
- `ALeaveWithoutAttachmentIsAccepted` (Theory: `PaidLeave`, `UnpaidLeave`; del 11 al 12 de enero de 2027) → 201, `hasAttachment false`.
  Evidencia (la de `PaidLeave`) `PayrollLeaveAttachments_licencia_sin_soporte.json`.
- `APaidLeaveWithAnImageAttachmentKeepsIt` (`licencia.jpg`).
- `AnIllnessCanStartBeforeToday` (del 9 al 11 → 201, `days 3`).
- `AnAttachmentOfAnotherEmployeeIs422OnFileId` (sembrado con otro `employeeId`), `ARejectedAttachmentIs422OnFileId`,
  `AnAttachmentUploadedMoreThanTwelveHoursAgoIs422OnFileId` (`UploadedAt` = reloj − 13 h).
- `AnIllnessOverARegisteredAbsenceIs409` (RRHH registra `PaidLeave` del 15 al 15 → `payroll.absence.overlap`) y
  `AnIllnessOverAPendingRequestIs409`.
- `AnIllnessOutsideTheContractIs422` (del 14 de diciembre de 2024 al 16 → `payroll.absence.outside_contract`).
- `AnExtensionOfAPaidLeaveIs422OnIsExtension`.

**C3. Saldo sin ausencias.**
RED: en `PayrollVacationBalanceApiTests` (o `PayrollLeaveAttachmentsApiTests`), `APendingIllnessDoesNotCountAsPendingVacation`: vacaciones
pendientes del 21 al 22 de diciembre (2 hábiles) y una incapacidad pendiente del 14 al 16 → `pendingDays 2`. GREEN: filtro en
`VacationBalanceComposer`.

**C4. Descargas (criterio 2).**
RED: `TheOwnerDownloadsTheAttachment` — reportada con soporte; `GET /my/requests/{id}/attachment` de la empleada → 200
`{ "url": "https://files.test/<fileId>" }`. Evidencia `PayrollLeaveAttachments_descarga_empleado.json`. Compila y falla por ruta.
GREEN: `GetMyLeaveAttachmentQuery/Handler`, `GetLeaveAttachmentQuery/Handler`, `LeaveAttachments` (URL compartida), rutas
`MapGet("/my/requests/{requestId:guid}/attachment")` (`RequestOwn`, 403/404) y `MapGet("/requests/{requestId:guid}/attachment")`
(`RequestManage`, 403/404).
Casos:
- `TheReviewerDownloadsTheAttachment` → 200. Evidencia `PayrollLeaveAttachments_descarga_revisor.json`.
- `AnotherEmployeeCannotDownloadIt`: un segundo empleado vinculado (`HireLinkedAsync`) pide la ruta propia con el id → 404
  `payroll.request.not_found`. Evidencia `PayrollLeaveAttachments_descarga_otro_miembro_404.json`.
- `AMemberWithoutTheReviewPermissionCannotUseTheReviewRoute` (sólo `payroll.request.own` → 403) y `AnotherTenantIs403`.
- `ARequestWithoutAttachmentIs404AttachmentNotFound` (las dos rutas; una `PaidLeave` sin soporte y una de vacaciones).
- `AnAttachmentNoLongerAvailableIs404AttachmentNotFound` (el fake deja de tenerlo disponible).

**C5. Bandeja y detalle.**
RED: `TheDetailShowsTheAttachmentAndTheExtensionCandidates` — RRHH registra `GeneralIllness` del 7 al 11; la empleada reporta
`GeneralIllness` del 14 al 16 con `isExtension: true` y soporte → detalle 200 con `isExtension true`, `hasAttachment true`,
`attachmentFileName "incapacidad-eps.pdf"`, `extensionCandidates [{ absenceId: <la de RRHH>, startDate "2026-12-07", endDate "2026-12-11",
days 5 }]`, `returnDate null`, `availableDays null`, `availableAfterDays null`, `days 3`. Evidencia
`PayrollLeaveAttachments_detalle_con_soporte.json`. Compila y falla (falta el campo, salida literal).
GREEN: DTO y `LeaveRequestReviewComposer`.
Casos: `TheInboxMarksTheAttachment` (`hasAttachment true`, `isExtension`); `ANonExtensionHasNoCandidates` (lista vacía);
`ACandidateAlreadyExtendedOrOfAnotherTypeIsLeftOut` (RRHH registra además `WorkAccident` del 7 al 8, y una prórroga ya encadenada a otra
`GeneralIllness` → no salen).

**C6. Aprobar una ausencia (criterio 4, primera mitad).**
RED: `ApprovingAnIllnessRegistersTheAbsence` — reportada del 14 al 16 sin prórroga; `approve` con `If-Match: "1"` y sin cuerpo → 200
`status "Approved"`, `version 2`, `can.annul true`; RRHH `GET …/absences` → una `GeneralIllness` del 14 al 16, `extensionOf null`, `notes null`;
auditoría `payroll.leave_request.approved` = 1 (id de la solicitud) y `payroll.absence.created` = 1 (id de la ausencia). Evidencia
`PayrollLeaveAttachments_aprueba_incapacidad.json`. Compila y falla (`InvalidOperationException` de `Approve`, salida literal).
GREEN: `LeaveRequestApproveRequest`, command con cuerpo, rama de ausencia del handler, `AbsenceRegistrar` en el handler, ruta con cuerpo
anulable (`Accepts<LeaveRequestApproveRequest>`) completado con `new(null)`.
Casos uno a uno:
- `ApprovingAnExtensionChainsItToTheChosenIllness`: el escenario de C5; `approve` con `{ "extensionOf": <la de RRHH> }` → 200; RRHH ve la
  nueva con `extensionOf` = la de RRHH. Evidencia `PayrollLeaveAttachments_aprueba_prorroga.json`.
- `ApprovingAnExtensionWithoutChoosingIs422OnExtensionOf` y `ChoosingAnExtensionForANonExtensionIs422OnExtensionOf` (también en una de
  vacaciones); en los dos sigue `Pending`.
- `ApprovingAnExtensionOfAnIllnessTooFarAwayIs422ExtensionInvalid` (RRHH registra del 1 al 2 de octubre de 2026 → `payroll.absence.extension_invalid`).
- `ApprovingOverARegisteredAbsenceIs409AndStaysPending` (RRHH registra `PaidLeave` el 15 después de pedir → `payroll.absence.overlap`).
- `ApprovingInAnApprovedQuincenaIs422AndStaysPending` (RRHH liquida y aprueba la del 1 al 15 → `payroll.period.not_editable`; la lista de
  ausencias de RRHH sigue vacía).
- `ApprovingYourOwnIllnessIs422SelfApproval`.
- `ApprovingAVacationStillRegistersTheVacation` (sin cuerpo: lo de la rebanada 4 no cambia).

**C7. Anular una ausencia (criterio 4, segunda mitad).**
RED: `AnnullingAnApprovedIllnessRemovesTheAbsence` — aprobada; `annul` con `If-Match: "2"` → 200 `status "Annulled"`, `version 3`; RRHH ve la
lista de ausencias vacía; auditoría `payroll.absence.deleted` = 1 y `payroll.leave_request.annulled` = 1. Evidencia
`PayrollLeaveAttachments_anula_incapacidad.json`. Compila y falla (la ausencia sigue, salida literal).
GREEN: rama de ausencia de `AnnulLeaveRequestHandler`.
Casos: `AnnullingAnIllnessThatAnotherExtendsIs422ExtensionInvalid` (RRHH registra después la prórroga de la aprobada → 422, sigue `Approved`,
la ausencia sigue); `AnnullingInAnApprovedQuincenaIs422AndChangesNothing`; `AnnullingAfterHrDeletedTheAbsenceOnlyAnnuls`.

**C8. Privacidad (criterio 3).**
RED: `TheAuditAndTheFailuresNeverCarryTheTypeTheNotesOrTheFile` — la empleada reporta `GeneralIllness` con nota «Reposo indicado» y
soporte `incapacidad-eps.pdf`, intenta además un `Maternity` sin soporte (422) y un alta solapada (409); el revisor aprueba la primera.
Luego: el texto de `changed_fields` y `outcome` de todas las filas de `audit.entries` del tenant, y de las filas de `platform.request_failures`
del tenant (como `ConnectionSecretLeakTests`), no contiene `GeneralIllness`, `Maternity`, `Reposo indicado`, `incapacidad-eps.pdf`, ni las
palabras de campo `type`, `notes`, `isExtension`, `fileId`; el `detail` de los dos cuerpos de error tampoco nombra el tipo, la nota ni el
archivo. Payroll no publica eventos de outbox (su auditoría es atómica, `PayrollAuditPublisher`): no hay otra superficie que mirar.
GREEN: ya debería estar (auditoría de § Reglas del alta y mensajes estáticos); si falla, se corrige el mensaje o la lista de campos, no la prueba.

**C9. Purga de nómina con una incapacidad aprobada.** En `PayrollTenantDataPurgerTests.SeedAsync`, la empleada reporta además una incapacidad
con soporte y el revisor la aprueba; `ThePurgeLeavesNoPayrollRowOfTheTenantAndKeepsTheOtherOne` sigue verde (la FK `SET NULL` a ausencias no
frena el orden) y `before["absences"]` sube a 3. Si falla, se corrige el purgador, no la prueba.

**C10. Documentación.** `docs/glosario.md` (término nuevo) y `README.md` (§ 5).
Al final del bloque: `PayrollLeaveAttachmentsApiTests`, `PayrollLeaveReviewApiTests`, `PayrollLeaveRequestsApiTests`,
`PayrollVacationBalanceApiTests`, `PayrollAbsencesApiTests`, `PayrollLeaveAttachmentReferencesTests` y `PayrollTenantDataPurgerTests`
completas.

Evidencia (once archivos, cada uno con `ApiEvidence.WriteAsync(nombre, response.RequestMessage!, cuerpo, response)` —cuerpo `null` en los
`GET` y en `approve`/`annul` sin cuerpo—, contrato `{ prueba, peticion, respuesta }` de `docs/evidencia.md`, en `TestResults/evidencia`,
sólo datos de seed del fake y de la escena; las URL son `https://r2.test/…` y `https://files.test/…` del fake):

| Archivo | Prueba que lo deja |
|---|---|
| `PayrollLeaveAttachments_sesion_de_subida.json` | `PayrollLeaveAttachmentsApiTests.OpensAnUploadSessionForTheLinkedEmployee` |
| `PayrollLeaveAttachments_reporta_incapacidad.json` | `PayrollLeaveAttachmentsApiTests.ReportingAnIllnessWithItsAttachmentCreatesAPendingRequest` |
| `PayrollLeaveAttachments_incapacidad_sin_soporte_422.json` | `PayrollLeaveAttachmentsApiTests.AnIllnessWithoutAttachmentIs422AttachmentRequired` |
| `PayrollLeaveAttachments_licencia_sin_soporte.json` | `PayrollLeaveAttachmentsApiTests.ALeaveWithoutAttachmentIsAccepted` |
| `PayrollLeaveAttachments_descarga_empleado.json` | `PayrollLeaveAttachmentsApiTests.TheOwnerDownloadsTheAttachment` |
| `PayrollLeaveAttachments_descarga_revisor.json` | `PayrollLeaveAttachmentsApiTests.TheReviewerDownloadsTheAttachment` |
| `PayrollLeaveAttachments_descarga_otro_miembro_404.json` | `PayrollLeaveAttachmentsApiTests.AnotherEmployeeCannotDownloadIt` |
| `PayrollLeaveAttachments_detalle_con_soporte.json` | `PayrollLeaveAttachmentsApiTests.TheDetailShowsTheAttachmentAndTheExtensionCandidates` |
| `PayrollLeaveAttachments_aprueba_incapacidad.json` | `PayrollLeaveAttachmentsApiTests.ApprovingAnIllnessRegistersTheAbsence` |
| `PayrollLeaveAttachments_aprueba_prorroga.json` | `PayrollLeaveAttachmentsApiTests.ApprovingAnExtensionChainsItToTheChosenIllness` |
| `PayrollLeaveAttachments_anula_incapacidad.json` | `PayrollLeaveAttachmentsApiTests.AnnullingAnApprovedIllnessRemovesTheAbsence` |

Cobertura de criterios: 1 → A2 (`CreatingWithoutTheRequiredAttachmentThrowsAttachmentRequired`, `ALeaveWithoutAttachmentIsAllowed`) y C2
(`AnIllnessWithoutAttachmentIs422AttachmentRequired`, `ALeaveWithoutAttachmentIsAccepted`); 2 → B1 (`SystemOwnedFilesApiTests`), B5
(`TheDownloadUrlIsOnlyForAnAvailableFileOfThatEmployee`) y C4 (`TheOwnerDownloadsTheAttachment`, `TheReviewerDownloadsTheAttachment`,
`AnotherEmployeeCannotDownloadIt`, `AMemberWithoutTheReviewPermissionCannotUseTheReviewRoute`); 3 → A2 (mensaje sin tipo) y C8
(`TheAuditAndTheFailuresNeverCarryTheTypeTheNotesOrTheFile`); 4 → A2 (`ApprovingAnIllnessSetsItsAbsence`,
`AnnullingAnApprovedIllnessClearsItsAbsence`), C6 (`ApprovingAnIllnessRegistersTheAbsence`) y C7
(`AnnullingAnApprovedIllnessRemovesTheAbsence`); 5 → B3 (`ThePurgeDeletesTheLeaveAttachmentsOfTheTenantAndKeepsTheOtherOne`) y B2
(`AnUnnamedLeaveAttachmentOlderThanADayIsPurgedWithItsObjects`, `AStaleUnnamedLeaveAttachmentIsPurgedAndARecentOrNamedOneIsKept`).

## 7. Atajos prohibidos

- Subir el soporte por `POST /files` o con un dueño que la consola de Storage vea, o atar el archivo al tenant en vez de al empleado.
- Descargar sin pasar por la solicitud (por `fileId` directo) o saltarse `PayrollAuthorization` en el handler porque la ruta ya pide el permiso.
- Dejar el huérfano en `Deleted` con el objeto en R2, cambiar el comportamiento de los barridos existentes, o duplicar el recorrido de
  `UnreferencedFileSweep` en vez de extenderlo.
- Despachar `CreateAbsenceCommand`/`DeleteAbsenceCommand` desde la revisión, copiar sus pasos en vez de extraer `AbsenceRegistrar`, o cambiar
  el registro directo al extraerlo.
- Guardar la solicitud y la ausencia en dos `SaveChangesAsync`, o cambiar el estado antes de que pasen las reglas y el bloqueo.
- Validar `attachment_required` sólo en el validador (`validation.failed`) o sólo en la pantalla: es el código del contrato, desde el dominio.
- Interpolar tipo, nota o nombre de archivo en un mensaje de excepción, un log o la auditoría; nombrar `type`, `notes`, `isExtension` o `fileId`
  en la auditoría de una ausencia.
- Armar 404, 409, 412, 422 o 428 a mano en vez de `PayrollNotFound`, `PayrollDomainException`, `ValidationException`, `EnsureVersion` y
  `PayrollIfMatch`.
- Escribir la migración, la FK o los CK a mano en vez de `dotnet ef`, o un `Up` que borre o reescriba datos.
- Que la pantalla calcule las candidatas de prórroga, el saldo o los días de una ausencia.
- Adelantar compensadas (rebanada 6) o avisos (rebanada 7).
- Pruebas tautológicas: días, fechas, candidatas y nombres esperados son literales de § 6; dobles fuera del borde (sólo el puerto de Storage,
  `ILeaveAttachmentStore`/`IStorageSystemUploads`, y el de referencias en las pruebas de Storage).
- Sembrar solicitudes, aprobaciones o ausencias con SQL en las pruebas de API (el `INSERT` crudo sólo en las pruebas de CK).
- Probar sólo el status HTTP: cada caso afirma estado, versión, ausencia en nómina, soporte y auditoría según corresponda.
- Evidencia tomada a mano (un `curl` o una captura del agente).
- Datos reales en un `.json`: sólo datos de seed (nunca un soporte o una nota de salud real).
- Editar `.cs` con `Set-Content`/`Out-File`, o tocar `docs/estado.md` en la rama.

## 8. Lo que queda al criterio del implementador

- Textos de comentarios, `<summary>` y mensajes en español tuteando (los de validación pueden ajustarse manteniendo el campo de `errors` y
  sin nombrar tipo, nota ni archivo), y el mensaje en inglés de las excepciones internas.
- Si `LeaveAttachments` expone la URL de descarga como método estático o como servicio, siempre usado por las dos consultas.
- Si las candidatas de prórroga se arman en `LeaveRequestReviewComposer` o en un método puro aparte (con prueba unitaria propia), siempre con
  `AbsenceChain.ExtensionProblem`.
- Cómo se guarda el resumen de `PayrollAbsencesApiTests` antes y después del refactor de A4 (salida literal en el commit).
- Nombres de helpers privados de las pruebas y del fake, sin duplicar lo que ya esté en `PayrollApiSeeds`/`PayrollApiHarness` ni en
  `UnreferencedFileTestDoubles`.
- El orden de las líneas nuevas en `PayrollRegistration`, `StorageInfrastructureExtensions`, `PayrollErrorCodes` y las rutas, respetando el
  de los vecinos.
