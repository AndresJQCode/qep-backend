# 598 - La invitación de mayorista sólo la puede aceptar el correo invitado

Plan cerrado para implementar. Las líneas citadas son de la rama `fix/wholesale-invitation-email-598` sin cambios.

## 1. Qué y por qué

Decisión del owner (2026-12-21): «no debe permitir aceptar una invitación de un correo distinto al destinatario de la
invitación». El frontend ya lo va a bloquear en pantalla, pero una llamada directa a la API todavía acepta con otro correo.
Viene de <https://trello.com/c/BZ0Uz0ls>. Reemplaza la regla contraria de
`2026-11-19-onboarding-distribuidor-por-link-design.md` (objetivo 4, §6 y «Decisión del owner sobre el correo distinto»).

Criterios de aceptación (contrato y requisitos de la tarjeta):

- **CA1.** `403 wholesale.invitation.email_mismatch` cuando el correo de la cuenta no es el invitado, comparado con
  `InvitedEmailMatches` (sin mayúsculas ni espacios); una cuenta sin correo cuenta como distinta. En `accept`,
  `linkable-tenants`, `session` y `session-with-password`; en los dos últimos, antes de aprovisionar un usuario.
- **CA2.** En `accept` va después de 404, `409 already_accepted` y 410, y antes de cualquier escritura. Repetir una
  aceptación ya hecha por el mismo usuario sigue devolviendo el resultado.
- **CA3.** `email-code` sigue respondiendo 202, pero no emite código para otro correo.
- **CA4.** Lo que no cambia: rutas, cuerpos y el resto de códigos.
- **CA5.** Pruebas de integración por cada uno de los cuatro endpoints.
- **CA6.** Al desplegarse, avisar a `qep-frontend` para que mapee el código a la vista de «otra cuenta» (hoy cae en el 403
  genérico). No es código: lo hace quien cierra la rama (`qcode-dev-ai:entregar-al-otro-repo`).

Prototipo: ninguno

Necesidad: ninguna

Evidencia: API

### Lo verificado en el código, y lo que la tarjeta no dice

- Coincide con la tarjeta: ninguno de los cuatro endpoints compara el correo, el código está retirado
  (`WholesaleErrorCodes.cs:16`) y a `Distributor.InvitedEmailMatches` (`Distributor.cs:411`) sólo lo llama su prueba.
- **`accept` escribe antes de `AcceptAsync`.** Con `NewTenant`, el endpoint registra los términos
  (`EnsureTermsAsync` → `ITermsAcceptances.RecordAsync`, que confirma en su propia conexión) antes de llamar al servicio.
  Comparar sólo dentro de `AcceptAsync` dejaría esa escritura hecha en un 403.
- **En `session` el correo del token de Google puede no ser el de la cuenta.** Un `sub` ya vinculado abre su cuenta, que
  puede tener otro correo. Manda el de la cuenta.
- **`InvitedEmailMatches` iguala correos que Identity separa.** Usa `OrdinalIgnoreCase`; Identity y `Distributor.Email` usan
  `Trim().ToLowerInvariant()`. Comprobado en .NET 10: `ς`/`σ` y `µ`/`μ` son iguales con lo primero y distintos con lo
  segundo. `ProvesInvitedMailbox` ya evita ese caso; ahora que el método decide un acceso, también tiene que evitarlo.
- **El reemplazo del correo al aceptar queda inalcanzable** (ver Diseño, D-6).

## 2. Diseño

**D-1. Dominio (`Distributor.InvitedEmailMatches`).** Conserva firma y significado; pasa a comparar
`NormalizeEmail(email) == Email`, igual que `ProvesInvitedMailbox`. Nulo o en blanco sigue siendo `false`.

**D-2. La regla vive una sola vez, en Wholesale.Application.** Clase pública estática nueva `DistributorInvitedEmail`, con la
forma de `DistributorEmailProofs`, porque `WholesaleConflicts` es `internal` y la composición también la necesita:

```csharp
public static class DistributorInvitedEmail
{
    /// 403 email_mismatch si accountEmail no es el invitado; sin correo, también.
    public static void Ensure(Distributor invitation, string? accountEmail);
}
```

Lanza `WholesaleConflicts.InvitationEmailMismatch()`, una `RequestForbiddenException` con
`WholesaleErrorCodes.InvitationEmailMismatch = "wholesale.invitation.email_mismatch"`. `ApiExceptionHandler` ya la mapea a 403
con `code`. Su `Message` sale como `detail` y se guarda en `platform.request_failures`, así que es fijo y **sin correos**:
«Esta invitación es para otro correo. Entra con la cuenta del correo invitado.»

**D-3. `accept` y `linkable-tenants` (`DistributorInvitationService`).**

- `ListLinkableTenantsAsync`: `Ensure` justo después de `EnsurePending`.
- `AcceptAsync`: `Ensure` dentro del bucle, después del 410 y antes del paso 4 (`409 unavailable`). Dentro del bucle, porque si
  el mayorista cambia el correo entre la lectura y la marca, la relectura vuelve a compararlo.
- Método nuevo del puerto, para que `NewTenant` compare antes de registrar los términos:

  ```csharp
  /// El resumen de FindAsync; con la invitación pendiente exige además el correo invitado (403 email_mismatch).
  Task<InvitationSummaryDto> FindForAcceptanceAsync(string token, string? accountEmail, CancellationToken cancellationToken);
  ```

  El endpoint lo usa en vez de `FindAsync`. Si la invitación no está pendiente **no** compara: devuelve el resumen y
  `AcceptAsync` responde el resultado repetido, 409 o 410. Es una sola lectura: con dos (resumen y luego
  `RequirePendingAsync`), un doble clic podría recibir 409 en vez del resultado (D-16).

Orden final de `accept`: 401 → 422 de forma → 404 → repetida o `409 already_accepted` → 410 → **403 `email_mismatch`** →
422 de términos → `409 unavailable` → el resto igual. El 422 de forma (`Mode`, `TenantId`) ya iba primero, no lee la
invitación y no se mueve.

**D-4. `session` (`WholesaleInvitationGoogleSession`, Bootstrapper).** `OpenAsync` recibe la invitación:

```csharp
public Task<ProviderLinkOutcome> OpenAsync(
    Distributor invitation, string verifiedEmail, string subject, CancellationToken cancellationToken)
```

Dentro del lock y antes de vincular o aprovisionar, resuelve el correo de la cuenta y llama a `Ensure`: si
`IProviderIdentityResolver.ResolveUserIdAsync(Provider, subject)` da un usuario, `IUserDirectory.GetEmailAsync` de ese usuario;
si no, `verifiedEmail`. Los dos puertos ya existen y sólo leen; entran por el constructor. Resultado:

| `sub` de Google | Correo del token | Correo de la cuenta | Respuesta |
| --- | --- | --- | --- |
| sin vincular | otro | no hay | 403, sin vincular ni aprovisionar |
| vinculado | el invitado | otro | 403, sin sesión |
| vinculado | otro | el invitado | 200 |

El endpoint pasa lo que devuelve `RequirePendingAsync`. El orden previo no cambia: 404/410/409 → 401 sin `sub` → 403
`email_not_verified` (ése sigue sin `code`) → `email_mismatch`.

**D-5. `session-with-password` y `email-code` (`WholesaleInvitationEndpoints`).**

- `session-with-password`: `DistributorInvitedEmail.Ensure(invitation, email)` después de resolver `email` y antes de la
  prueba de buzón y de `passwordSession.OpenAsync`. Va antes que el 422 de contraseña y el 401. Sin `email` en el cuerpo
  sigue valiendo el invitado. Se agrega `.ProducesProblem(StatusCodes.Status403Forbidden)`.
- `email-code`: emite sólo si `invitation.InvitedEmailMatches(request.Email)`; si no, 202 igual. Usa el booleano y no
  `Ensure`: no hay error que atrapar.

**No filtra si un correo tiene cuenta.** En los dos anónimos se compara el correo escrito con el invitado antes de consultar
Identity: con cuenta o sin ella, otro correo da el mismo 403. Decir que no es el invitado no revela nada nuevo, porque el `GET`
del mismo token ya lo muestra (D-20). Estas rutas no llevan tenant: la regla «403, nunca 404» no cambia.

**D-6. Se retira el reemplazo del correo.** Con la comparación, el correo de la cuenta siempre es `distributor.Email`, así que
el reemplazo nunca corre. Se quitan `DistributorInvitationService.ReplaceEmail`, `EmailChangedFields` y el parámetro
`eventPublisher` (sin otro uso ahí); `Distributor.ReplaceEmail`; `IWholesaleEventPublisher.DistributorEmailChanged` con su
implementación, constante y payload; y `WholesaleAuditActions.DistributorEmailChanged`. La empresa y el cliente reciben
`distributor.Email`. **Se conservan** los dos `WholesaleEmailChanged*DeliveryWorker` de Notifications y su plantilla: puede
haber eventos sin entregar en el outbox, y durante el despliegue los pods viejos todavía los publican. Retirarlos es otra
tarjeta, después del despliegue.

**D-7. Con la aceptación a medias, el correo del distribuidor queda cerrado** (hallazgo grave de la revisión; aprobado por el
owner el 2026-12-22). Sin esto, el `PUT` cambia el correo, quien empezó recibe `email_mismatch` y la cuenta nueva
`not_tenant_owner`: nadie termina la aceptación. En `UpdateDistributorHandler`, invitado y con cambio de correo:

| Estado de la aceptación | Correo nuevo | Respuesta |
| --- | --- | --- |
| sin marca y sin tenant reservado creado | cualquiera | pasa, como hoy |
| tenant reservado creado (con o sin marca) | el de la cuenta dueña de ese tenant | pasa: es la salida de una aceptación vieja |
| tenant reservado creado (con o sin marca) | otro, o un correo sin cuenta | `409 wholesale.distributor.acceptance_in_progress` |
| marca sin tenant reservado (vinculaba uno existente) | cualquiera distinto | `409 wholesale.distributor.acceptance_in_progress` |

- El código ya existe: hoy sale al cambiar el documento. El documento sigue cerrado **siempre** con la aceptación a medias, también
  si en el mismo `PUT` el correo es el permitido. Mismo lugar en el orden: después de `EnsureProfileValidAsync`, antes de escribir.
- «Dueña» es lo mismo que exige `AcceptAsync`: el tenant reservado está en `ITenantOwnership.ListOwnedActiveTenantsAsync` del
  usuario. El usuario sale de un método nuevo de `IWholesaleMemberDirectory`, que su adaptador resuelve con
  `IUserDirectory.FindUserIdByEmailAsync`: Wholesale no referencia Identity.
- `DistributorProfile.ChangedFields` compara el correo con `Distributor.InvitedEmailMatches` y no con `OrdinalIgnoreCase`: si no,
  un correo parecido (`ς`/`σ`) cambia sin contar como cambio y se salta esta regla y la auditoría.
- El mensaje del 409 hoy habla sólo del documento; se generaliza a documento y correo.

**Efecto en invitaciones vivas** (consecuencia de la decisión, no pide otra): quien empezó a aceptar con otro correo y quedó a
medias recibe 403 al reintentar. Si alcanzó a crear el tenant reservado, sale cuando el mayorista pone en el distribuidor el
correo de esa cuenta (D-7). Si vinculaba un tenant existente, acepta la cuenta del correo invitado, o el mayorista elimina la
invitación y crea otra. No hay migración ni cambio de datos.

Alternativas descartadas:

- **Camino corto: comparar en cada endpoint y devolver `Results.Problem(403)`.** Repite la regla, arma el status a mano y deja
  sin proteger la relectura de `AcceptAsync`.
- **Comparar sólo dentro de `AcceptAsync`.** Los términos ya quedaron registrados.
- **Pedir los términos dentro de `DistributorInvitationService`.** Wholesale pasaría a depender de Identity.
- **En `session`, comparar sólo el correo del token.** Dejaría abrir sesión a una cuenta con otro correo y rechazaría a la
  cuenta invitada que cambió su dirección en Google.
- **En `session`, comparar después de `OpenAsync`.** Ya habría vinculado o aprovisionado.
- **Dejar `ReplaceEmail` «por si acaso».** Código muerto que contradice la regla nueva.

## 3. Código a imitar

| Pieza | Archivo |
| --- | --- |
| `DistributorInvitedEmail` | `DistributorEmailProofs`, en `src/Modules/Wholesale/Modules.Wholesale.Application/` |
| `InvitationEmailMismatch()` y su código | `NotTenantOwner()` en `WholesaleConflicts.cs`; `InvitationNotTenantOwner` en `WholesaleErrorCodes.cs` |
| Comparación normalizada | `Distributor.ProvesInvitedMailbox`; prueba `ProvesInvitedMailboxRejectsALookalikeThatIdentityKeepsApart` (`DistributorTests.cs`) |
| `FindForAcceptanceAsync` | `FindAsync` y `RequirePendingAsync` del mismo servicio |
| Lectura de la cuenta por `sub` | `src/Bootstrapper/Authentication/ExternalClaimsTransformation.cs` (usa `IProviderIdentityResolver`) |
| Unitarias del servicio | `ABillingMemberCannotLinkItAndGetsNotTenantOwner` y `AssertNothingWritten` (`DistributorInvitationServiceTests.cs`) |
| Unitarias de Google | `WholesaleInvitationGoogleSessionTests.cs` y su `FakeIdentity` |
| Integración | `InvitationAcceptanceApiTests.cs` con `SharedWholesaleHost` y `WholesaleApiHarness` |
| Evidencia | `PutWithoutIfMatchReturns428` en `CustomerApiTests.cs`, con `tests/Shared/ApiEvidence.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia de RED y GREEN; ningún status HTTP a mano en un handler; no inventar códigos; español
  colombiano tuteando; editar los `.cs` con la herramienta de edición; el implementador no corre el gate; `docs/estado.md` no se
  toca en la rama; cada commit termina con `Session:`.
- `.claude/rules/mayorista-compras.md`:
  - La viñeta «El link de la invitación por sí solo no prueba el buzón, y el correo no tiene que coincidir» dice «No lo vuelvas
    a exigir». Esta tarjeta la revierte por decisión del owner y **se reescribe en la rama**.
  - Una validación nueva de `accept` va antes de la marca `AcceptanceStartedAt`; la invitación se consume en el último commit.
  - `ownerName` y lo demás no se validan antes de reconocer la repetición: el 403 tampoco.
  - Las invariantes de `IEmailChallenges` y las tres anulaciones de `emailProof` no se tocan.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica nueva va en unitarias; el host con Postgres, para HTTP y base.
- `.claude/rules/tenancy-y-servicios.md`: se carga al tocar Identity o Tenancy; aquí sólo se consumen puertos que ya existen.

## 5. Archivos

Producción:

- `src/Modules/Wholesale/Modules.Wholesale.Domain/Distributor.cs`: `InvitedEmailMatches` normalizado; quitar `ReplaceEmail` y
  corregir el comentario de `Email`.
- `src/Modules/Wholesale/Modules.Wholesale.Domain/WholesaleErrorCodes.cs`: `InvitationEmailMismatch`; quitar la nota de retiro.
- `src/Modules/Wholesale/Modules.Wholesale.Application/WholesaleConflicts.cs`: `InvitationEmailMismatch()`.
- `src/Modules/Wholesale/Modules.Wholesale.Application/DistributorInvitedEmail.cs` (nuevo): la regla y su 403.
- `src/Modules/Wholesale/Modules.Wholesale.Application/DistributorInvitationService.cs`: comparación, `FindForAcceptanceAsync`,
  retiro del reemplazo y comentarios («con cualquier correo», «ya no se compara», orden fijo).
- `src/Modules/Wholesale/Modules.Wholesale.Application/Ports.cs`: quitar `DistributorEmailChanged`.
- `src/Modules/Wholesale/Modules.Wholesale.Application/WholesaleAuditActions.cs`: quitar `DistributorEmailChanged`.
- `src/Modules/Wholesale/Modules.Wholesale.Infrastructure/Persistence/WholesaleEventPublisher.cs`: quitar el evento, su constante
  y su payload.
- `src/Bootstrapper/WholesaleInvitationGoogleSession.cs`: la invitación en `OpenAsync` y el correo de la cuenta.
- `src/Bootstrapper/WholesaleInvitationPasswordSession.cs`: sólo el comentario de `email` («puede no ser el invitado»).
- `src/Api/WholesaleInvitationEndpoints.cs`: los cinco endpoints, el `ProducesProblem` y los comentarios de orden.

Pruebas:

- `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/DistributorTests.cs`: correos parecidos; quitar las tres de `ReplaceEmail`.
- `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/DistributorInvitationServiceTests.cs`: comparación, orden y relectura.
- `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/DistributorFakes.cs`: quitar `PublishedEmailChange` y `EmailChanges`.
- `tests/Bootstrapper/Bootstrapper.UnitTests/WholesaleInvitationGoogleSessionTests.cs`: la tabla de D-4.
- `tests/Modules/Wholesale/Modules.Wholesale.IntegrationTests/InvitationAcceptanceApiTests.cs`: los cuatro endpoints, `email-code`
  y la evidencia.
- `tests/Modules/Wholesale/Modules.Wholesale.IntegrationTests/DistributorApiTests.cs`: un caso de
  `AnEmailProofIsVoidedByCopyResendAndAnEmailChange`.

Documentos:

- `.claude/rules/mayorista-compras.md`: la viñeta de § 4, y las menciones a «el correo de la cuenta» y al commit que
  «reemplaza el del distribuidor».
- `README.md`: la sección de la invitación (~2968-3011): el correo tiene que ser el invitado, `email-code`, `session`,
  `accept` y el código en la lista de errores.
- `docs/superpowers/specs/2026-11-19-onboarding-distribuidor-por-link-design.md`: una línea arriba que diga que este spec
  reemplaza el objetivo 4, §6 y la decisión del correo distinto. El resto no se reescribe.

## 6. Pasos

Tres bloques, un commit por paso. Unitarias:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Clase>"`. Integración: filtrada por el nombre de la prueba. Las pruebas
que afirmaban la regla vieja se cambian en el mismo paso que las rompe.

### Bloque 1: Wholesale

**Paso 1. El correo se compara como lo guarda Identity (CA1).**

- RED en `DistributorTests`: `InvitedEmailMatchesRejectsALookalikeThatIdentityKeepsApart(string invited, string typed)`,
  `[Theory]` con `("nikosσ@x.com", "nikosς@x.com")` y `("μ@x.com", "µ@x.com")` (la segunda con U+03BC invitada y U+00B5
  escrita); afirma `false`.
- GREEN: D-1. `EmailMatchIgnoresCaseAndSurroundingSpaces` sigue verde sin cambios.

**Paso 2. `linkable-tenants` y `accept` rechazan otro correo en el servicio (CA1, CA2).**

- RED en `DistributorInvitationServiceTests`:
  - `ListLinkableWithAnotherEmailIs403EmailMismatch`, con `"otra@distri.co"`, `null` y `" "`. Reemplaza
    `ListLinkableAcceptsAnyAccountEmail`.
  - `AcceptWithAnotherEmailIs403AndWritesNothing`, con los mismos tres correos y en los dos modos (`NewTenantChoice`,
    `LinkTenantChoice`): `RequestForbiddenException`, código `wholesale.invitation.email_mismatch`, `AssertNothingWritten()` y
    un `Message` que no contiene `@`. Reemplaza `AcceptWithADifferentEmailReplacesItAndPublishesTheEvent`,
    `...DoesNotChangeItIfTheCommitFails`, `...DoesNotChangeItIfAnEarlierStepFails` y
    `AcceptWithoutAnAccountEmailKeepsTheInvitedOne`.
  - `AnotherEmailOnAnUnavailableWholesalerIsStillEmailMismatch`: el 403 gana al `409 unavailable`.
  - `AnotherEmailKeepsTheAnswerOfANonPendingInvitation`: vencida, `invitation.expired`; aceptada por otro usuario,
    `already_accepted`; en `AcceptAsync` y en `ListLinkableTenantsAsync`.
  - `RepeatingAnAcceptanceIgnoresTheAccountEmail`: el mismo usuario repite con otro correo y recibe el mismo tenant, con
    `Created` en `false`.
  - `AnEmailChangedWhileStartingIsComparedAgain`: con la forma de `ALostStartRaceRevalidatesAndRejectsWithoutWriting`, la
    relectura trae otro correo: 403 y ninguna escritura en otro módulo.
- GREEN: código, `InvitationEmailMismatch()`, `DistributorInvitedEmail` y las dos llamadas de D-3.
- `TheCompanyGetsTheAccountEmailAndTheNoticePhone` pasa a `TheCompanyGetsTheInvitedEmailAndTheNoticePhone`: acepta con
  `" Ana@Distri.CO "` y el borrador lleva `ana@distri.co`.

**Paso 3. El resumen para aceptar (CA2).**

- RED: `FindForAcceptanceWithAnotherEmailIs403OnlyWhilePending`: pendiente con otro correo o sin correo, 403; pendiente con el
  invitado, `Status` `pending`; vencida y aceptada con otro correo, su resumen sin lanzar.
- GREEN: `FindForAcceptanceAsync`, compartiendo con `FindAsync` el armado del DTO.

### Bloque 2: sesiones y endpoints

**Paso 4. Google (CA1).**

- RED en `WholesaleInvitationGoogleSessionTests` (`FakeIdentity` implementa además `IProviderIdentityResolver` e
  `IUserDirectory`; la invitación sale de `Distributor.Invite`):
  - `AnUnlinkedSubjectWithAnotherEmailIs403AndNothingIsLinkedOrProvisioned`: `Provisioned` vacío, `UserForSubject` nulo, cero
    commits; también cuando ese otro correo ya tiene usuario. Reemplaza
    `GoogleOpensTheSessionForTheVerifiedEmailEvenIfItIsNotTheInvitedOne`.
  - `ASubjectLinkedToAnAccountWithAnotherEmailIs403`, con el token en el correo invitado. Reemplaza
    `ASubjectLinkedToAnAccountWithAnotherEmailOpensThatAccount`.
  - `ASubjectLinkedToTheInvitedAccountOpensItEvenIfGoogleReportsAnotherEmail`: `Linked` con esa cuenta.
  - `TheInvitedEmailWithoutAUserIsProvisionedAndLinked`: conserva el caso feliz que cubría la prueba reemplazada.
- RED en integración: `AGoogleSessionWithAnotherEmailIs403AndCreatesNoUser` (CA5): 403 con el código, sin `Set-Cookie`,
  `CountUsersAsync(otro) == 0`; deja `Wholesale_session_otro_correo_devuelve_403.json`.
  `AGoogleSessionNeedsAVerifiedEmailButNotTheInvitedOne` pasa a `AGoogleSessionNeedsTheVerifiedInvitedEmail`: sin verificar,
  403; invitado con mayúsculas y espacios, 200.
- GREEN: D-4 y el endpoint.

**Paso 5. `session-with-password` (CA1, CA5).**

- RED: `APasswordSessionWithAnotherEmailIs403WhetherOrNotItHasAnAccount`: un correo sin cuenta y otro con cuenta y contraseña
  correcta dan el mismo status, `code` y `detail`; sin `Set-Cookie`, y el que no tenía cuenta sigue sin usuario. Deja
  `Wholesale_session_with_password_otro_correo_devuelve_403.json` (el caso sin cuenta).
- GREEN: `Ensure` en el endpoint y el `ProducesProblem`.
- Pruebas que cambian:
  - `AnEmailProofWithAnotherEmailOrAWrongProofIs401AndCreatesNoUser`: el otro correo es 403 `email_mismatch`; la prueba errada
    sigue en 401. Se renombra a `AnEmailProofWithAnotherEmailIs403AndAWrongProofIs401`.
  - `SessionWithPasswordDoesNotTellWhetherAnEmailHasAPassword`: usa dos invitaciones, una a un correo sin cuenta y otra a uno con
    contraseña; cada una con su correo invitado, y el mismo 401.
  - `TheEmailProofNeverAppearsInAuditOrRequestLogs`: `anotherEmail` es 403; sigue sin dejar fila (403 anónimo).
  - `DistributorApiTests.AnEmailProofIsVoidedByCopyResendAndAnEmailChange`: con `previousEmail`, 403 `email_mismatch` y sin
    usuario; con `changedEmail` sigue el 401.

**Paso 6. `email-code` (CA3).**

- RED: `EmailCodeAlwaysAnswers202` pide el código en la invitación pendiente para el invitado y para otro correo. Los dos dan
  202; `LatestEmailCodeAsync` da seis dígitos para el invitado y `null` para el otro. La vencida se pide con **su** correo
  invitado, para que el `null` pruebe el vencimiento.
- GREEN: la condición de D-5.

**Paso 7. `linkable-tenants` y `accept` por HTTP (CA1, CA2, CA5).**

- RED:
  - `AcceptingWithAnotherAccountIs403AndWritesNothing`: una cuenta de `NewTenantAsync` manda `NewTenant` **con**
    `termsVersion` y luego `LinkTenant` a su propio tenant; las dos dan 403 `email_mismatch`. Después: cero filas en
    `identity.terms_acceptances` para ese usuario, `acceptance_started_at` nulo, el tenant reservado no existe, el detalle
    conserva el correo y sigue `Invited`; y la cuenta invitada acepta con 200. Deja
    `Wholesale_accept_otro_correo_devuelve_403.json` (el `NewTenant`). Falla antes del cambio por los términos aunque el paso 2
    ya esté. Reemplaza `ADifferentEmailReplacesTheWholesalersRecordAndNotifiesBoth`.
  - `LinkableTenantsWithAnotherAccountIs403`: 403 con el código y sin lista. Deja
    `Wholesale_linkable_tenants_otro_correo_devuelve_403.json`. Por el paso 2 nace verde: su RED es la unitaria de ese paso, y
    así se declara en la evidencia del TDD.
- GREEN: `AcceptAsync` del endpoint usa `FindForAcceptanceAsync`.
- Pruebas que cambian:
  - `AnotherAccountAcceptsAndTheInvitationIsConsumedOnlyOnce` pasa a `TheInvitationIsConsumedOnlyOnce`: se invita a
    `EmailOf(first)`. La segunda cuenta, con otro correo, sigue recibiendo 409 en `accept` y `linkable-tenants`: fija el orden.
  - `TheTokenNeverAppearsInAuditOrRequestLogs`: el desconocido recibe 403, que se guarda por tener sesión.

### Bloque 4: correo cerrado con la aceptación a medias (D-7)

**Paso 10.** Va después de los demás, ya cerrados.

- RED en `DistributorHandlersTests`: un caso por fila de la tabla de D-7 (los `409` afirman que no se escribe nada, como
  `UpdateOfTheDocumentAfterTheAcceptanceStartedIs409AndWritesNothing`), más: el documento sigue en `409` aunque el correo sea el
  permitido; reenviar el mismo correo con mayúsculas y espacios no es un cambio; un correo parecido (`ς`/`σ`) sí lo es.
  `UpdateOfOtherFieldsAfterTheReservedTenantExistsPassesWithoutAskingTenancy` deja de cambiar el correo.
- RED en `InvitationAcceptanceApiTests`: una aceptación `NewTenant` que falla a mitad (`CustomersDown`) deja el tenant reservado;
  el `PUT` con otro correo es `409` y deja `Wholesale_put_correo_aceptacion_a_medias_devuelve_409.json`; la cuenta invitada
  sigue sin recibir `email_mismatch` al reintentar.
- GREEN: `UpdateDistributor.cs`, `DistributorProfile.cs`, `WholesaleConflicts.cs`, `Ports.cs` y
  `src/Bootstrapper/WholesaleMemberDirectory.cs`. Documentos: regla del módulo y README («Editar un distribuidor»).

### Bloque 3: limpieza y documentos

**Paso 8. Retirar el reemplazo del correo (D-6).** Sin comportamiento nuevo, no lleva RED: la red son las pruebas de los pasos 2
y 7. Se quitan `ReplaceEmailNormalizesAndReportsTheChange`, `ReplaceEmailOnAnAcceptedDistributorIsRejected` y
`ReplaceEmailVoidsTheEmailProofOnlyWhenTheEmailChanges` (la anulación por edición la cubre
`AnEmailProofIsVoidedByCopyResendAndAnEmailChange`), y las aserciones sobre `EmailChanges`. En integración se conservan
`EmailChangesAsync` y `AnExistingAccountLinksWithoutTouchingAnythingIfTheEmailMatches`. Verificar con
`dotnet build src/Api/Api.csproj`, las unitarias de Wholesale, Bootstrapper y Notifications, y
`rg "DistributorEmailChanged|ReplaceEmail" src tests` sin resultados.

**Paso 9. Documentos.** Regla, README y nota en el spec 2026-11-19 (§ 5), en un commit `docs:`.

Evidencia que se sube, en `TestResults/evidencia`, escrita con `ApiEvidence.WriteAsync`:

| Archivo | Prueba |
| --- | --- |
| `Wholesale_accept_otro_correo_devuelve_403.json` | `AcceptingWithAnotherAccountIs403AndWritesNothing` |
| `Wholesale_linkable_tenants_otro_correo_devuelve_403.json` | `LinkableTenantsWithAnotherAccountIs403` |
| `Wholesale_session_otro_correo_devuelve_403.json` | `AGoogleSessionWithAnotherEmailIs403AndCreatesNoUser` |
| `Wholesale_session_with_password_otro_correo_devuelve_403.json` | `APasswordSessionWithAnotherEmailIs403WhetherOrNotItHasAnAccount` |
| `Wholesale_put_correo_aceptacion_a_medias_devuelve_409.json` | la de integración del paso 10 |

La ruta y el `instance` de esos archivos llevan el token de la invitación, y la redacción del plugin no lo tapa. Es un token de
seed cuya base muere con el contenedor de la prueba. Nunca se genera esta evidencia contra otro ambiente.

## 7. Atajos prohibidos

- Dejar la comparación sólo en el frontend.
- Comparar a mano (`ToLower`, `==`, `OrdinalIgnoreCase`) en un endpoint o en Bootstrapper, en vez de `InvitedEmailMatches`.
- Armar el 403 con `Results.Problem`, o repetir la regla en cada endpoint.
- Comparar después de escribir: tras registrar los términos, la marca, vincular el `sub` o aprovisionar.
- Alterar el orden de `accept`: el 403 no va antes de 404, 409 `already_accepted` ni 410, ni rompe la repetición.
- Consultar Identity antes de comparar en `session-with-password`, o dar otra respuesta según si el correo tiene cuenta.
- Responder algo distinto de 202 en `email-code`, o escribir correos en el `detail`, el log o la auditoría.
- Tratar una cuenta sin correo como si coincidiera.
- Arreglar una prueba vieja debilitando su aserción o borrándola sin su reemplazo.
- Evidencia tomada a mano.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- El texto exacto de los comentarios, y el del `detail` si conserva el sentido, tutea y no lleva correos.
- Cómo comparten código `FindAsync` y `FindForAcceptanceAsync`, y si el correo de la cuenta en Google es un método privado.
- Ayudantes privados de las pruebas y si un caso va como `[Theory]` o como varios `[Fact]`, sin perder ninguno.

Decisiones pendientes del owner: ninguna. Para después del despliegue quedan dos tarjetas: la `[frontend]` de CA6, y retirar de
Notifications los workers y la plantilla del correo cambiado (D-6). En `qep-frontend` (`develop`), la prueba
`emailMismatchHasNoViewOfItsOwnAnymore` de `wholesale-failures.test.ts` afirma que el código está retirado: la tarjeta la nombra.
