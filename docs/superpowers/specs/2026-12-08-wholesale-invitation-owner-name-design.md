# Invitación mayorista: nombre del dueño al crear el tenant

Tarjeta: <https://trello.com/c/EgsbSiuQ>. Rama: `feature/wholesale-owner-name`. Verificado contra `develop` en `2a495abdf`.

## 1. Qué y por qué

Pedido, copia de la tarjeta:

> Título: [backend] Invitación mayorista: recibir el nombre del dueño al crear el tenant
>
> Qué y por qué: al aceptar una invitación mayorista creando empresa nueva (`/wholesale-invitations/{token}`), el miembro
> owner nace sin nombre. El owner pide que la pantalla exija «nombre de la empresa» y «nombre del dueño», y que el
> identificador se arme solo desde el nombre. `accept` no tiene hoy dónde recibir el nombre del dueño. Viene de
> https://trello.com/c/HjAsAnUM
>
> Verificado en el código: `AcceptWholesaleInvitationRequest(Mode, TenantId, TermsVersion, DisplayName, Slug)` en
> `src/Api/WholesaleInvitationEndpoints.cs`; `AcceptNewTenantAsync` llama
> `RegistrationEndpoints.ToRegistrationData(displayName, slug, null, null, null)` (ya admite `ownerName`); `register-tenant`
> ya lo resuelve con `ownerName` y `Membership.EnsureValidOwnerDisplayName`.
>
> Contrato:
> - Ruta: `POST /api/v1/wholesale-invitations/{token}/accept` (misma autorización).
> - Campo nuevo `ownerName`, `string?`, opcional, se recorta, máximo 150. Nulo o vacío: como hoy (miembro sin nombre). Sólo
>   se usa con mode `NewTenant`; con `LinkTenant` se ignora. Termina como nombre del miembro owner del tenant nuevo.
> - Errores: 422 `tenancy.membership.display_name_invalid` (mismo código que `register-tenant`).
> - No cambia: respuesta, `slug` opcional (sin él se usa la sugerencia con reintentos), `displayName` opcional.
>
> Requisitos: repetir una aceptación ya hecha sigue devolviendo el mismo resultado. No exigir `ownerName` en el servidor.
>
> Decisiones pendientes: ninguna.

`Prototipo:` ninguno.
`Necesidad:` no aplica: la tarjeta no enlaza una necesidad de la skill `necesidad`; viene de la tarjeta
<https://trello.com/c/HjAsAnUM>.

### Criterios de aceptación

- **CA-1.** `accept` con `mode: "NewTenant"` y `ownerName` con texto crea el tenant y deja ese nombre, recortado, como
  `display_name` de la membresía owner (`tenancy.memberships`) del usuario de la sesión en el tenant nuevo.
- **CA-2.** `ownerName` ausente, nulo, vacío o en blanco: el tenant se crea como hoy y la membresía owner queda sin nombre
  (`display_name` nulo). El servidor no exige el campo.
- **CA-3.** `ownerName` de más de 150 caracteres (después de recortar) con `NewTenant` y la invitación pendiente responde
  `422` con código `tenancy.membership.display_name_invalid`; no crea el tenant, no pone la marca `acceptance_started_at` y la
  invitación sigue `pending`.
- **CA-4.** Con `mode: "LinkTenant"`, `ownerName` se ignora: ni se valida (uno de 151 caracteres no da 422) ni cambia el
  nombre de ninguna membresía del tenant vinculado.
- **CA-5.** Repetir una aceptación ya hecha por el mismo usuario devuelve el mismo resultado (mismo `tenantId`, `200`), mande
  el `ownerName` que mande (también uno inválido), y no cambia el nombre que quedó en la primera.
- **CA-6.** Lo demás del contrato no cambia: respuesta `AcceptedInvitationDto`, `displayName` y `slug` opcionales con sus
  reglas y reintentos de hoy, los demás códigos de error.

### Verificado en el código (camino de `ownerName` hasta la membresía)

- `WholesaleInvitationEndpoints.AcceptAsync` (`src/Api/WholesaleInvitationEndpoints.cs:298-337`) arma `displayName` y `slug` y
  llama `AcceptNewTenantAsync`, que construye `new NewTenantChoice(RegistrationEndpoints.ToRegistrationData(displayName, slug,
  null, null, null))` (línea 385): hoy `OwnerName` siempre es `null`.
- `DistributorInvitationService.AcceptAsync` (`src/Modules/Wholesale/Modules.Wholesale.Application/DistributorInvitationService.cs:132-197`):
  una invitación que ya no está `Invited` sale por `RepeatedAsync` **antes** de mirar la elección (CA-5 se cumple sin tocar
  nada mientras el endpoint no valide `ownerName` por su cuenta). Con la invitación pendiente, `PlanTargetAsync` (líneas
  311-361) toma `newTenant.Data with { Country = distributor.Country }`, que **conserva** `OwnerName`, y llama
  `ITenantRegistration.EnsureRegistrableAsync` **antes** de `Distributor.StartAcceptance`.
- `TenantRegistrationService.EnsureRegistrableAsync` (`src/Modules/Tenancy/Modules.Tenancy.Application/TenantRegistrationService.cs:41-62`)
  ya llama `Membership.EnsureValidOwnerDisplayName(data.OwnerName)` (línea 56): un nombre de más de 150 tira
  `TenantDomainException("tenancy.membership.display_name_invalid")` antes de escribir. El `catch (TenantDomainException)` de
  `PlanTargetAsync` sólo termina sobre el tenant reservado si otra pestaña ya lo creó y es de este usuario; si no, relanza:
  sale el 422 y no hay marca (CA-3). El reintento por `tenancy.slug.taken` de `AcceptNewTenantAsync` filtra por código, así
  que no atrapa este error.
- El alta del tenant del distribuidor **no** es `RegisterOwnerTenantAsync` sino `RegisterInvitedTenantAsync` (líneas
  119-157), que pasa `data.OwnerName` a `AddOwnedTenant` → `Membership.CreateActive(..., ownerDisplayName)` →
  `EnsureValidOwnerDisplayName` (recorta; vacío es `null`) (`src/Modules/Tenancy/Modules.Tenancy.Domain/Membership.cs:209-252`).
  No ignora `OwnerName`: Tenancy no se toca.
- El 422 lo arma `ApiExceptionHandler` para `TenantDomainException` con su código, como ya lo prueba
  `RegistrationApiTests.RegisterWithATooLongOwnerNameIs422AndCreatesNoUser`.
- Con la invitación pendiente, `EnsureTermsAsync` registra los términos del cuerpo antes de la validación del nombre. Es lo
  mismo que hoy pasa con un `slug` tomado o un `displayName` inválido: el registro de términos es idempotente y no lo cambia
  esta tarjeta.
- Casos D-17 y Review Focus 1 (el tenant reservado ya existe y es de este usuario): `OverExistingReservedTenant` no escribe en
  Tenancy, así que `ownerName` no se valida ni se guarda: el tenant ya nació en el intento anterior con el nombre que traía.
  Es coherente con CA-5.

## 2. Diseño

Una sola pieza de código, en la raíz de composición (`src/Api`), que es donde vive hoy el contrato de `accept`:

- **`AcceptWholesaleInvitationRequest`** (record del cuerpo, `src/Api/WholesaleInvitationEndpoints.cs`): se agrega
  `string? OwnerName = null` **al final** (posicional opcional, para no romper a quien construye el record). El comentario del
  record dice que sólo se usa con `NewTenant` y que viaja crudo: lo recorta y valida el dominio.
- **`AcceptAsync`**: en la rama `NewTenant` pasa `request.OwnerName` tal cual a `AcceptNewTenantAsync`. La rama `LinkTenant`
  no lo lee (CA-4). Sin recorte en el endpoint: `register-tenant` pasa `request.OwnerName` crudo y el recorte vive en
  `Membership.EnsureValidOwnerDisplayName`.
- **`AcceptNewTenantAsync`**: recibe `string? ownerName` y lo pasa por nombre:
  `RegistrationEndpoints.ToRegistrationData(displayName, slug, null, null, null, ownerName: ownerName)`, el mismo helper y la
  misma forma que `RegistrationEndpoints.RegisterAsync` y `PasswordAuthEndpoints`.
- **Validación:** la hace el dominio por el camino que ya existe (`EnsureRegistrableAsync` dentro de `PlanTargetAsync`, antes de
  la marca), con el código del contrato. No se agrega regla al `AcceptWholesaleInvitationValidator`.
- **Wholesale y Tenancy no cambian.** `NewTenantChoice` ya lleva `TenantRegistrationData` completo y `RegisterInvitedTenantAsync`
  ya guarda `OwnerName`.

Patrón: el mismo de `register-tenant` (cuerpo opcional → `ToRegistrationData(ownerName:)` → validación de dominio en
`EnsureRegistrableAsync` → `Membership.CreateActive`).

### Alternativas descartadas

- **Regla `MaximumLength(150)` en `AcceptWholesaleInvitationValidator`** (lo que pide en general la regla «texto libre lleva
  validador» del `CLAUDE.md`). Descartada: el contrato de la tarjeta pide el código de dominio
  `tenancy.membership.display_name_invalid`, no `validation.failed`; el validador corre antes de saber si la aceptación es una
  repetición, así que una repetición con un nombre largo daría 422 en vez del mismo resultado (rompe CA-5); y duplicaría el
  150 de `Membership.DisplayNameMaxLength`. Se sigue el precedente de `register-tenant`, que tampoco tiene validador y responde
  el código de dominio (gotcha del `CLAUDE.md` del workspace), y el de `displayName` en este mismo cuerpo, que tampoco tiene
  regla en el validador. **Desviación registrada** de la regla general del `CLAUDE.md`: el frontend mapea el código al campo,
  como ya hace con `register-tenant`.
- **Validar en el endpoint con `Membership.EnsureValidOwnerDisplayName` antes de llamar al servicio.** Descartada: también
  corre antes de saber si es repetición (rompe CA-5) y duplica la validación que ya hace `EnsureRegistrableAsync` en el lugar
  que la regla de `mayorista-compras` manda («una validación nueva va en `PlanTargetAsync` o antes» de la marca).
- **Camino corto: no tocar `accept` y que la pantalla, después de aceptar, cambie el nombre del miembro con la edición de
  membresías.** Descartado: son dos llamadas no atómicas (si la segunda falla, el owner queda sin nombre, que es el bug), la
  edición pide permisos de miembros que el flujo no necesita y la lógica del alta se va al cliente, en contra de la regla BFF.
  No está aprobado en la tarjeta.
- **Recibir `ownerName` también en `LinkTenant` para nombrar la membresía existente.** Descartada: el contrato dice que se
  ignora, y cambiar el nombre de una membresía ya existente es otra funcionalidad.

## 3. Código a imitar

- Pasar `ownerName` del cuerpo al alta: `src/Api/RegistrationEndpoints.cs` (`RegisterAsync`, `ToRegistrationData(...,
  ownerName: request.OwnerName)`, y el campo `string? OwnerName = null` al final de `RegisterTenantRequest`).
- Prueba de integración de nombre guardado y de 422: `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/RegistrationApiTests.cs`
  (`RegisterWithoutSlugGeneratesItFromTheNameAndStoresTheOwnerName`, `RegisterWithATooLongOwnerNameIs422AndCreatesNoUser`).
- Forma de las pruebas de `accept`: `tests/Modules/Wholesale/Modules.Wholesale.IntegrationTests/InvitationAcceptanceApiTests.cs`
  (`ANewTenantUsesTheNameAndSlugTheDistributorEdited` para el NewTenant con cuerpo editado,
  `ATakenEditedSlugIs422AndTheInvitationStaysPending` y `AnAcceptRejectedByValidationLeavesTheDocumentEditable` para el 422
  sin marca, `LinkTenantDoesNotChangeTheCountryOfTheLinkedTenant` para LinkTenant,
  `AnotherAccountAcceptsAndTheInvitationIsConsumedOnlyOnce` para la repetición).

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (el código `tenancy.membership.display_name_invalid`
  y el máximo 150 existen en `Membership.cs`); commits con `Session:` y `Co-Authored-By:`; antes de commitear,
  `git branch --show-current`.
- `CLAUDE.md` § Convenciones del backend: APIs como BFF (el dato del alta viaja en la misma llamada); «Un caso de uso con texto
  libre lleva validador de FluentValidation aunque el dominio ya valide» (**desviación registrada** en § 2: el contrato pide el
  código de dominio y la idempotencia lo exige; precedente `register-tenant`); ningún status HTTP a mano: el 422 lo da
  `src/Api/ApiExceptionHandler.cs`.
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición, nunca con `Set-Content`; rutas absolutas del
  worktree; `dotnet build ... | tail` no da el exit code real.
- `CLAUDE.md` § Verificación: el implementador corre la integración **filtrada por nombre**, nunca el gate.
- `.claude/rules/mayorista-compras.md`: la aceptación no es atómica e idempotente por el tenant reservado (no cambiar a
  «consumir primero»); «una validación nueva va en `PlanTargetAsync` o antes» de `Distributor.StartAcceptance` (la de
  `ownerName` ya cae en `EnsureRegistrableAsync`, dentro de `PlanTargetAsync`); «`NewTenant` sí lee nombre y slug del cuerpo»
  (se amplía con `ownerName`).
- `.claude/rules/tenancy-y-servicios.md`: Tenancy no se modifica; el registro de tenant y sus reglas de membresía son de ese
  módulo y se reutilizan tal cual.
- `CLAUDE.md` del workspace, gotcha «`register-tenant` no tiene validador de FluentValidation: su 422 llega como código de
  dominio»: mismo comportamiento aquí.
- `CLAUDE.md` § Cómo se escriben los mensajes: comentarios nuevos en español colombiano con tuteo.
- `docs/estado.md` **no** se toca en la rama (se actualiza en `develop` al mergear).

## 5. Archivos

| Archivo | Cambio |
| ------- | ------ |
| `src/Api/WholesaleInvitationEndpoints.cs` | `AcceptWholesaleInvitationRequest` gana `string? OwnerName = null` al final, con su comentario; `AcceptAsync` lo pasa en la rama `NewTenant`; `AcceptNewTenantAsync` recibe `string? ownerName` y lo manda a `ToRegistrationData(..., ownerName: ownerName)`. Se corrige el comentario de `AcceptAsync` y del record para nombrar `ownerName`. |
| `tests/Modules/Wholesale/Modules.Wholesale.IntegrationTests/InvitationAcceptanceApiTests.cs` | Cuatro pruebas nuevas (§ 6) y un helper privado que lee el `display_name` de la membresía de un usuario en un tenant. |
| `README.md` | § de invitaciones de mayorista (viñeta de `accept`, línea ~2925, y la de errores, ~2940): `accept` recibe `ownerName?` con `NewTenant`, recortado, máximo 150, queda como `displayName` de la membresía owner; se ignora con `LinkTenant`; `422 tenancy.membership.display_name_invalid` explícito en la lista de errores. |
| `.claude/rules/mayorista-compras.md` | Viñeta «`NewTenant` sí lee nombre y slug del cuerpo»: suma `ownerName` (sólo `NewTenant`, lo valida `EnsureRegistrableAsync` antes de la marca, sin regla en el validador para no romper la repetición) y corrige la referencia de líneas vieja (`:323-327`) por el nombre del método (`AcceptAsync`). |

No cambian: `src/Modules/Wholesale/**`, `src/Modules/Tenancy/**`, `src/Api/RegistrationEndpoints.cs`, `docs/estado.md`.

## 6. Pasos

Todas las pruebas son de integración en `InvitationAcceptanceApiTests` (`SharedWholesaleHost`). Ninguna falla por compilación:
el cuerpo se manda como objeto anónimo y el binder hoy ignora `ownerName`, así que el RED corre con contenedor, filtrado por
nombre:

```powershell
Set-Location C:\Users\andre\OneDrive\Documentos2\repositories\QCode\templates\qep\qep-backend-worktrees\wholesale-owner-name
dotnet test tests/Modules/Wholesale/Modules.Wholesale.IntegrationTests -e DOCKER_HOST=npipe://./pipe/kiri --filter "FullyQualifiedName~InvitationAcceptanceApiTests.ANewTenantStoresTheOwnerName|FullyQualifiedName~InvitationAcceptanceApiTests.ATooLongOwnerName|FullyQualifiedName~InvitationAcceptanceApiTests.LinkTenantIgnoresTheOwnerName|FullyQualifiedName~InvitationAcceptanceApiTests.ARepeatedAcceptKeepsTheFirstOwnerName"
```

### Paso 1 — helper de lectura

Helper privado en la clase de pruebas (no es prueba; lo usan las de abajo):

```csharp
private async Task<string?> MemberNameAsync(Guid tenantId, Guid userId) =>
    (await WholesaleApiHarness.RowsAsync<string?>(
        Factory,
        $"""SELECT display_name AS "Value" FROM tenancy.memberships WHERE tenant_id = {tenantId} AND user_id = {userId}""")).Single();
```

Si `RowsAsync<string?>` no admite el nulo, usa `coalesce(display_name, '<null>')` y compara con ese literal. Leer la tabla es
el criterio de la tarjeta (el nombre del miembro guardado), como en `RegistrationApiTests`.

### Paso 2 — CA-1 y CA-2: el nombre llega a la membresía owner (RED)

Prueba `ANewTenantStoresTheOwnerNameInTheOwnerMembership`:

- Invitación con `InvitedAsync(Factory, NewEmail())`, usuario con `PasswordSessionAsync(Factory, token, Password)`, sesión con
  `CreateSession(Factory, userId)`.
- `POST {InvitationUrl(token)}/accept` con `new { mode = "NewTenant", ownerName = "  Ana Pérez  " }`.
- Afirma `200`, y `MemberNameAsync(accepted.TenantId, userId)` es `"Ana Pérez"` (literal recortado a mano, no calculado con
  `Trim()`).

Prueba `ANewTenantWithABlankOwnerNameLeavesTheOwnerUnnamed` (`[Theory]` con `null` y `"   "`; con `null`, el cuerpo es
`new { mode = "NewTenant", ownerName = (string?)null }`):

- Afirma `200` y `MemberNameAsync(...)` nulo.
- **Ya pasa hoy** (el campo se ignora): no es RED, protege CA-2 para que el cambio no convierta el vacío en `""` ni en error.
  En la evidencia de RED se reporta verde, con este motivo.

RED esperado: `ANewTenantStoresTheOwnerNameInTheOwnerMembership` falla con `Assert.Equal() Failure` (esperado `Ana Pérez`,
real nulo).

GREEN: en `src/Api/WholesaleInvitationEndpoints.cs`:

```csharp
public sealed record AcceptWholesaleInvitationRequest(
    string? Mode, Guid? TenantId, string? TermsVersion, string? DisplayName = null, string? Slug = null,
    string? OwnerName = null);
```

`AcceptAsync`, rama `NewTenant`:
`AcceptNewTenantAsync(token, userId, email, displayName, slug, request.OwnerName, httpContext, scopeFactory, cancellationToken)`.

`AcceptNewTenantAsync(string token, Guid userId, string? email, string displayName, string? requestedSlug, string? ownerName,
HttpContext httpContext, IServiceScopeFactory scopeFactory, CancellationToken cancellationToken)` con
`RegistrationEndpoints.ToRegistrationData(displayName, slug, null, null, null, ownerName: ownerName)`.

### Paso 3 — CA-3: nombre demasiado largo, 422 sin marca (RED)

Prueba `ATooLongOwnerNameIs422AndTheInvitationStaysPending`:

- Invitación con `businessName` único (`$"Distri Largo {Guid.NewGuid():N}"[..30]` o similar), usuario y sesión como arriba.
- `POST .../accept` con `new { mode = "NewTenant", ownerName = new string('a', 151) }`.
- Afirma `422`, `WholesaleApiHarness.CodeOfAsync(response)` es `"tenancy.membership.display_name_invalid"`; el resumen anónimo
  (`GET InvitationUrl(token)`) sigue en `"pending"`; `wholesale.distributors` del invitado con `acceptance_started_at IS NULL`
  (como `AnAcceptRejectedByValidationLeavesTheDocumentEditable`); `count(*)` de `tenancy.tenants` con ese `display_name` es 0.
- Caso borde dentro de la misma prueba o en una segunda llamada: `ownerName = new string('a', 150)` sobre la misma invitación
  después del 422 responde `200` (el límite es 150 inclusive y la invitación sirve tras el rechazo).

RED esperado: hoy responde `200` (el campo se ignora), falla el primer `Assert.Equal(UnprocessableEntity, ...)`.

GREEN: el cambio del paso 2 basta: `EnsureRegistrableAsync` ya valida. Si no queda verde, la causa está en el paso del valor,
no en agregar una regla al validador (ver § 7).

### Paso 4 — CA-4: LinkTenant ignora el nombre

Prueba `LinkTenantIgnoresTheOwnerName`:

- Como `LinkTenantDoesNotChangeTheCountryOfTheLinkedTenant`: `mine = NewTenantAsync(Factory)`, invitación al correo de `mine`,
  sesión de `mine` en su tenant. Lee `before = MemberNameAsync(mine.TenantId, mine.SubjectId)`.
- `POST .../accept` con `new { mode = "LinkTenant", tenantId = mine.TenantId, ownerName = new string('a', 151) }`.
- Afirma `200` y `MemberNameAsync(mine.TenantId, mine.SubjectId)` igual a `before`.
- **Ya pasa hoy**: protege que nadie valide `ownerName` para todos los modos (en el validador o al inicio de `AcceptAsync`).
  Se reporta verde en el RED con este motivo.

### Paso 5 — CA-5: la repetición devuelve lo mismo y conserva el primer nombre (RED)

Prueba `ARepeatedAcceptKeepsTheFirstOwnerNameAndAnswersTheSame`:

- Invitación, usuario y sesión. Primer `accept` con `new { mode = "NewTenant", ownerName = "Ana Pérez" }`; segundo con
  `new { mode = "NewTenant", ownerName = new string('b', 151) }`; tercero con `new { mode = "NewTenant", ownerName = "Otro Nombre" }`.
- Afirma los tres `200`, el mismo `TenantId` en los tres `AcceptedInvitationDto`, y `MemberNameAsync(tenantId, userId)` es
  `"Ana Pérez"`.

RED esperado: falla la afirmación del nombre (real nulo). Después del paso 2 debe quedar verde sin más cambios: la repetición
sale por `RepeatedAsync` antes de `PlanTargetAsync`.

### Paso 6 — CA-6, documentación y cierre

- Corre otra vez, filtradas por nombre, las vecinas que tocan el mismo camino:
  `ANewTenantWithoutNameOrSlugUsesTheBusinessNameAndASuggestedSlug`, `ANewTenantUsesTheNameAndSlugTheDistributorEdited`,
  `ATakenEditedSlugIs422AndTheInvitationStaysPending`, `AnAcceptWithoutModeIs422WithTheField`,
  `AnotherAccountAcceptsAndTheInvitationIsConsumedOnlyOnce`, `TwoAcceptancesRacingForTheSameSlugBothEndUpWithATenant`. Deben
  seguir verdes (CA-6). Al final del bloque, la clase `InvitationAcceptanceApiTests` completa una vez.
- `dotnet build src/Api` sin pipe, exit code 0.
- Actualiza `README.md` y `.claude/rules/mayorista-compras.md` según § 5, en un commit `docs:` aparte del `feat:`.
- Commits: `test:`/`feat(wholesale): accept the owner name when a wholesale invitation creates a tenant` (o RED y GREEN en
  un solo `feat` con la evidencia en el cuerpo, como prefiera quien coordina) y `docs: ...`, con las líneas `Session:` y
  `Co-Authored-By:` que pase quien lanza.

## 7. Atajos prohibidos

- Agregar `RuleFor(r => r.OwnerName).MaximumLength(150)` (o cualquier regla de `OwnerName`) en
  `AcceptWholesaleInvitationValidator`: cambia el código a `validation.failed` y rompe CA-5.
- Validar o recortar `ownerName` en el endpoint con un `if` propio o llamando a `Membership.EnsureValidOwnerDisplayName` antes
  del servicio: duplica la regla y corre antes de reconocer la repetición.
- Escribir `display_name` con SQL o con un paso aparte después de aceptar, o tocar `TenantRegistrationService`,
  `DistributorInvitationService` o `NewTenantChoice`: el valor ya viaja por `TenantRegistrationData`.
- Construir `TenantRegistrationData` a mano en vez de `RegistrationEndpoints.ToRegistrationData(..., ownerName:)`, o pasar
  `ownerName` posicional (el parámetro que sigue a `dateFormat` es `language`).
- Leer `ownerName` en la rama `LinkTenant`.
- Pruebas que simulen `IDistributorInvitationService` o `ITenantRegistration`: las de `accept` son de punta a punta con el
  host compartido, como sus vecinas. Valores esperados calculados con `Trim()`: van como literal.
- Correr la clase completa o el gate mientras se itera; `Set-Content`/`Out-File` sobre `.cs`.

## 8. Lo que queda al criterio del implementador

- El texto exacto de los comentarios nuevos (en español colombiano, tuteo) y si `AcceptAsync` documenta el campo en su
  comentario o sólo en el del record.
- Si el borde de 150 caracteres va dentro de `ATooLongOwnerNameIs422AndTheInvitationStaysPending` o en una prueba aparte.
- Si `ANewTenantWithABlankOwnerNameLeavesTheOwnerUnnamed` es `[Theory]` o dos `[Fact]`.
- La forma del helper `MemberNameAsync` (con `coalesce` o con `string?`), según lo que admita `WholesaleApiHarness.RowsAsync`.
- La redacción de las líneas del README y de la regla, mientras digan lo de § 5.
- Si RED y GREEN van en commits separados o en uno, con la evidencia literal de ambos en el comentario de la tarjeta.
