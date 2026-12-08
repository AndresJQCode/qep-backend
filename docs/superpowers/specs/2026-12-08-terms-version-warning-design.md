# Aviso cuando falta la versión de los términos

Tarjeta: <https://trello.com/c/KEtRC6ic>. Rama: `feature/terms-version-warning`.

## 1. Qué y por qué

Pedido, copia literal de la tarjeta:

> **Qué y por qué.** El owner invitó a un distribuidor (2026-12-08); el invitado entró con Google y encontró «Crear una
> empresa nueva» y «Aceptar» deshabilitados. Causa probable: el backend de ese ambiente no tiene `Terms:CurrentVersion`. No
> se confirmó contra la invitación real. Nada avisa que falta: el servicio arranca igual.
> **Contrato** (verificado): `GET /api/v1/wholesale-invitations/{token}` (anónima) devuelve `termsVersion`
> (`string | null`); null cuando `Terms:CurrentVersion` está vacío (src/Api/WholesaleInvitationEndpoints.cs, GetAsync). Sin
> versión, crear la cuenta o el tenant falla cerrado con `identity.terms.unavailable`. Hoy sólo se configura en
> k8s/prod-configMap.yaml (`Terms__CurrentVersion: "#{TERMS_CURRENT_VERSION}#"`, grupo Backend-<env> de Azure DevOps).
> Ningún appsettings*.json versionado la define. No cambia el contrato HTTP ni el fallo cerrado; el frontend no cambia.
> **Requisitos:**
> 1. Definir una versión para desarrollo local (appsettings.Development.json y/o appsettings.Local.json), para probar el
>    flujo sin user-secrets.
> 2. Avisar al arrancar (log de advertencia) cuando la clave esté vacía, o conserve el placeholder `#{…}#` sin reemplazar.
>    Sin ValidateOnStart: no tumbar la API (así está decidido en IdentityInfrastructureExtensions).
> 3. Verificar qué hace el pipeline cuando TERMS_CURRENT_VERSION no existe: si deja el placeholder literal, se publicaría
>    como una versión de términos válida. Si es así, tratarlo como vacío.
> 4. Documentar en el README la variable como requisito de despliegue.
> **Acción del owner (no del agente):** crear TERMS_CURRENT_VERSION (sugerido 2026-11) en Backend-<env> y redesplegar.
> **Decisiones pendientes del owner:** ninguna bloquea. Valor para desarrollo: recomendado `2026-11`.

`Prototipo:` no aplica (sin pantalla). `Necesidad:` no aplica (tarjeta de diagnóstico, no salió de la skill `necesidad`).

### Lo que dice el requisito 3, verificado

El reemplazo de tokens no vive en este repo: `azure-pipelines.yml` delega el despliegue en la plantilla
`k8s/deploy.yml@k8sTemplates` (repo `devops/pipeline-templates`), que no está versionada acá. Lo que sí está versionado
dice, tres veces, que **un token sin variable llega literal**:

- `.claude/rules/build-y-despliegue.md`: «Un token del pipeline sin resolver llega literal, no vacío. Si la variable no está
  en el grupo `Backend-prod`, la plantilla deja `#{NOMBRE}#` en el ConfigMap o el Secret».
- `src/Bootstrapper/Seeding/QepSeedRunner.cs:166` y `SeedOptions.IsUnreplacedPipelineToken`: el mismo caso con
  `#{SEED_OPERATOR_OWNER_EMAIL}#`, observado en producción.
- `ShopifyAppOptionsValidator`, `MetaAppOptions`, `ValkeyConnection`, `StartupLockConnectionString` y otros diez tratan
  `#{…}#` como ausente por la misma razón.

Consecuencia hoy, con `TERMS_CURRENT_VERSION` ausente del grupo: `Terms:CurrentVersion` vale `"#{TERMS_CURRENT_VERSION}#"`,
`TermsAcceptanceService.CurrentVersion()` lo da por válido (sólo mira vacío), el `GET` lo publica como `termsVersion` y la
aceptación lo registra en `identity.terms_acceptances` como si fuera una versión real. **Eso no deja los botones
deshabilitados**: el `termsVersion` no es `null`. Si el síntoma del 2026-12-08 vino de esta clave, la variable existe vacía
(entonces sí sale `null`); si la variable no existe, la causa del síntoma es otra. En los dos casos este cambio arregla lo
que la tarjeta pide: el placeholder pasa a valer lo mismo que vacío (falla cerrado) y el arranque lo advierte.

### Criterios de aceptación

1. **CA1 (req. 1).** Con `ASPNETCORE_ENVIRONMENT=Development` y sin user-secrets de `Terms`, `Terms:CurrentVersion` vale
   `2026-11` (sale de `src/Api/appsettings.Development.json`).
2. **CA2 (req. 2).** Al arrancar, en cualquier ambiente, si `Terms:CurrentVersion` está ausente, vacía o en blanco, queda una
   advertencia (`LogLevel.Warning`) que nombra `Terms:CurrentVersion` y dice que el alta de distribuidores falla cerrado. La
   API arranca igual (sin `ValidateOnStart`).
3. **CA3 (req. 2 y 3).** Si `Terms:CurrentVersion` es un token sin resolver (`#{…}#`, con espacios alrededor o sin ellos),
   queda una advertencia distinta que muestra el token y dice que la variable del pipeline no existe. La API arranca igual.
4. **CA4 (req. 3).** Un token sin resolver vale lo mismo que vacío en los tres lugares que leen la versión:
   `TermsAcceptanceService` (`identity.terms.unavailable` en `RecordAsync` y `HasAcceptedCurrentAsync`),
   `WholesaleInvitationPasswordSession` (`identity.terms.unavailable` antes de aprovisionar) y el `GET` de la invitación
   (`termsVersion: null`).
5. **CA5.** Con una versión real (`"2026-11"`, `" 2026-11 "`) no hay advertencia y todo sigue como hoy, recortando espacios.
6. **CA6 (req. 4).** El README documenta `Terms:CurrentVersion` en la tabla de configuración y `TERMS_CURRENT_VERSION` como
   requisito de despliegue (qué pasa sin ella, la advertencia y el orden: la variable antes del despliegue).
7. **CA7.** El contrato HTTP no cambia (mismo `WholesaleInvitationResponse`, mismos códigos).

## 2. Diseño

Tres piezas, todas en el módulo Identity salvo los dos llamadores que ya existen en `Api` y `Bootstrapper`.

**a. `TermsOptions` decide qué es «una versión configurada»** (`Modules.Identity.Application`, `ITermsAcceptances.cs`). Hoy
la regla «vacío o en blanco = sin versión» está copiada en tres lugares (`TermsAcceptanceService.CurrentVersion`,
`WholesaleInvitationEndpoints.GetAsync` y `WholesaleInvitationPasswordSession.EnsureCurrentTermsVersion`). Se mueve a la
clase de options, con el token del pipeline incluido, igual que `MetaAppOptions.ResolvedWebhookOverrideCallbackUrl()`:

```csharp
/// <summary>La versión vigente recortada, o null si no hay: ausente, en blanco, o el token #{…}# que deja el pipeline
/// cuando la variable no está en el grupo. Método y no propiedad, como MetaAppOptions.</summary>
public string? ResolvedCurrentVersion();

/// <summary>Lo que el pipeline deja cuando una variable no existe: #{NOMBRE}# literal (recortado).</summary>
public static bool IsUnresolvedPipelineToken(string? value);
```

`IsUnresolvedPipelineToken` usa la regla de `MetaAppOptions.IsUnresolvedPipelineToken` (recortado, empieza por `#{` y
termina en `}#`); es pública y estática porque la usa el aviso, que vive en otro ensamblado (mismo motivo que
`SeedOptions.IsUnreplacedPipelineToken`). Los tres llamadores pasan a usar `ResolvedCurrentVersion()`, sin otro cambio de
comportamiento.

**b. `TermsVersionStartupWarning`, servicio hospedado que sólo advierte** (`Modules.Identity.Infrastructure`), copia del
patrón de `OperatorTenantStartupWarning` (Tenancy): `IHostedService` con `IOptions<TermsOptions>` y
`ILogger<TermsVersionStartupWarning>`; en `StartAsync` mira la clave y registra una de dos advertencias con
`LoggerMessage.Define` y `EventId` propio; `StopAsync` no hace nada. Advierte en **todos** los ambientes (a diferencia del
operador, que sólo en `Production`): el síntoma apareció en un ambiente desplegado sin saber cuál, y en `Development` la
clave ya viene puesta por CA1. Se registra con `services.AddHostedService<TermsVersionStartupWarning>()` en
`IdentityInfrastructureExtensions`, junto al `AddOptions<TermsOptions>()`. Como es un servicio hospedado nuevo, entra en
`MultiReplicaInventory` como `PerPod` en el mismo commit.

Mensajes (en inglés, como los demás logs):

- Ausente o en blanco: `Terms:CurrentVersion is not configured: distributor sign-up and new tenants from an invitation fail
  closed with identity.terms.unavailable.`
- Token: `Terms:CurrentVersion is the unresolved pipeline token {Token}: the pipeline variable does not exist, so it counts
  as not configured and distributor sign-up fails closed with identity.terms.unavailable.`

`EventId`: los siguientes libres de la serie 41xx de arranque (hoy el más alto es `4111`, `NewTenantProvisioningLog`); el
implementador confirma con `grep` que no chocan.

**c. Configuración y documentación.** `"Terms": { "CurrentVersion": "2026-11" }` en `src/Api/appsettings.Development.json`
(los dos perfiles de `launchSettings.json` usan `Development`; `appsettings.Local.json` sólo se carga con
`ASPNETCORE_ENVIRONMENT=Local`, que nada usa, así que no se toca). `"Terms": { "CurrentVersion": "" }` en
`appsettings.example.json`, que es la documentación de las claves (`ConfigurationExampleTests` no lo exige porque
`TermsOptions` vive en Application, pero el archivo existe para eso). README: fila en la tabla de § Configuración y
párrafo de despliegue en § Mayorista (invitación).

Los hosts de prueba arrancan en `Development`, así que ahora heredan `2026-11`. Ninguna prueba depende de la clave vacía:
las que prueban el fallo cerrado construyen `TermsOptions` a mano (`TermsAcceptanceServiceTests`,
`WholesaleInvitationPasswordSessionTests`), y `WholesaleApiHarness` fija `Terms:CurrentVersion` con `UseSetting`, que gana
sobre los `appsettings*.json` (el mismo harness confía en eso para `Seed:Enabled`).

**Alternativas descartadas:**

- `ValidateOnStart` con un validador: lo prohíbe la tarjeta y el comentario de `IdentityInfrastructureExtensions` (rompería
  los hosts de prueba que no fijan la clave).
- Advertir desde `Program.cs` o desde un validador que sólo loguea: `OperatorTenantStartupWarning` ya fijó que el aviso es
  un servicio hospedado, para que el validador no dependa del host.
- Un helper compartido de «token sin resolver» en BuildingBlocks: cada módulo tiene el suyo (Meta, Shopify, Seed,
  Notifications, Siigo…); extraerlo es un refactor aparte que esta tarjeta no pide.
- Sólo advertir y dejar que el token valga: publicaría y registraría `#{TERMS_CURRENT_VERSION}#` como versión aceptada
  (requisito 3).
- Poner la versión en `appsettings.json`: valdría también en producción y escondería la falta de la variable, que es justo
  lo que la tarjeta quiere ver.

## 3. Código a imitar

| Pieza nueva o cambiada | Imitar |
| --- | --- |
| `TermsOptions.ResolvedCurrentVersion()` e `IsUnresolvedPipelineToken` | `src/Modules/Integrations/Modules.Integrations.Infrastructure/Meta/MetaAppOptions.cs` (`ResolvedWebhookOverrideCallbackUrl`, `IsUnresolvedPipelineToken`) |
| `TermsVersionStartupWarning` | `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/OperatorTenantStartupWarning.cs` |
| Dos advertencias según vacío o token | `src/Bootstrapper/Seeding/QepSeedRunner.cs` (`LogOperatorOwnerEmailMissing` / `LogOperatorOwnerEmailPlaceholder`) |
| Registro del servicio | `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/TenancyInfrastructureExtensions.cs:73` |
| Entrada en el inventario | `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs:228-229` (la de `OperatorTenantStartupWarning`) |
| Pruebas del aviso (`RecordingLogger`) | `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/OperatorTenantOptionsTests.cs:73-131` |
| Pruebas de la versión resuelta | `tests/Modules/Identity/Modules.Identity.UnitTests/TermsAcceptanceServiceTests.cs` |
| Referencia nueva de un proyecto de pruebas a Infrastructure | `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/Modules.Tenancy.UnitTests.csproj:17` y el commit `ca2eddc02` (lock files) |
| Documentar un token que vale como ausente | `README.md` § Tenant operador (`Seed__OperatorOwnerEmail`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición, nunca con `Set-Content` (mojibake en las
  tildes); `dotnet build ... | tail` esconde el exit code; `dotnet format --verify-no-changes` no sirve como gate.
- `.claude/rules/build-y-despliegue.md`:
  - «Un token del pipeline sin resolver llega literal, no vacío» (base del requisito 3).
  - «Un hosted service o un singleton con estado nuevo se clasifica en `MultiReplicaInventory`, en el mismo commit».
  - «Un log nuevo con argumento calculado rompe el build»: `CS9113` si el `ILogger` queda sin leer y `CA1873` si el
    argumento del log es una llamada (`value.Trim()`): guarda el token en una variable local antes de loguear. El RED del
    log no puede ser «parámetro sin usar».
  - «Cambiar `Directory.Packages.props` sin regenerar los lock files… rompe el `docker build`»: lo mismo vale para una
    `ProjectReference` nueva; `dotnet restore --force-evaluate` y commitear el `packages.lock.json` del proyecto de pruebas.
- `.claude/rules/tenancy-y-servicios.md`: «Los términos se aceptan por usuario y la versión sale de `Terms:CurrentVersion`…
  nunca se acepta una versión inventada» (el token es una versión inventada).
- `.claude/rules/pruebas-y-entorno-local.md`: los hosts de prueba arrancan en `Development`; lo que fijan con `UseSetting`
  gana sobre los `appsettings*.json`.
- `src/Modules/Identity/Modules.Identity.Infrastructure/IdentityInfrastructureExtensions.cs:33-35`: sin `ValidateOnStart`
  para `TermsOptions`, a propósito.

## 5. Archivos

| Archivo | Acción | Responsabilidad |
| --- | --- | --- |
| `src/Modules/Identity/Modules.Identity.Application/ITermsAcceptances.cs` | modificar | `TermsOptions.ResolvedCurrentVersion()` e `IsUnresolvedPipelineToken`; `TermsAcceptanceService.CurrentVersion()` usa la versión resuelta; doc de `TermsOptions` menciona el token y el aviso |
| `src/Modules/Identity/Modules.Identity.Infrastructure/TermsVersionStartupWarning.cs` | crear | Servicio hospedado que advierte al arrancar (CA2, CA3) |
| `src/Modules/Identity/Modules.Identity.Infrastructure/IdentityInfrastructureExtensions.cs` | modificar | `AddHostedService<TermsVersionStartupWarning>()` y el comentario del bloque de términos |
| `src/Api/WholesaleInvitationEndpoints.cs` | modificar | `GetAsync` devuelve `termsOptions.ResolvedCurrentVersion()` (CA4) |
| `src/Bootstrapper/WholesaleInvitationPasswordSession.cs` | modificar | `EnsureCurrentTermsVersion` usa `ResolvedCurrentVersion()` (CA4) |
| `src/Api/appsettings.Development.json` | modificar | `Terms:CurrentVersion = "2026-11"` (CA1) |
| `src/Api/appsettings.example.json` | modificar | Documenta la sección `Terms` |
| `README.md` | modificar | Fila de `Terms:CurrentVersion` en § Configuración; requisito de despliegue de `TERMS_CURRENT_VERSION` en § Mayorista (CA6) |
| `tests/Modules/Identity/Modules.Identity.UnitTests/TermsOptionsTests.cs` | crear | Casos de `ResolvedCurrentVersion` e `IsUnresolvedPipelineToken` |
| `tests/Modules/Identity/Modules.Identity.UnitTests/TermsAcceptanceServiceTests.cs` | modificar | El token falla cerrado (CA4) |
| `tests/Modules/Identity/Modules.Identity.UnitTests/TermsVersionStartupWarningTests.cs` | crear | Las dos advertencias y su ausencia (CA2, CA3, CA5) |
| `tests/Modules/Identity/Modules.Identity.UnitTests/Modules.Identity.UnitTests.csproj` | modificar | `ProjectReference` a `Modules.Identity.Infrastructure` |
| `tests/Modules/Identity/Modules.Identity.UnitTests/packages.lock.json` | regenerar | Por la referencia nueva |
| `tests/Bootstrapper/Bootstrapper.UnitTests/WholesaleInvitationPasswordSessionTests.cs` | modificar | El token falla cerrado antes de aprovisionar (CA4) |
| `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` | modificar | `TermsVersionStartupWarning` como `PerPod` |

## 6. Pasos

Un solo bloque, un implementador. Cada paso es un commit (`test:` + `feat:`/`fix:` juntos si se prefiere, pero con el RED
registrado antes del GREEN). Todo en `C:\Users\andre\OneDrive\Documentos2\repositories\QCode\templates\qep\qep-backend-worktrees\terms-version-warning`.

**Paso 1. La versión resuelta en `TermsOptions` (CA4, CA5).**

- RED: `TermsOptionsTests` (nuevo, `Modules.Identity.UnitTests`):
  - `[Theory] ResolvedCurrentVersionIsNullWithoutARealVersion(string? configured)` con `null`, `""`, `"   "`,
    `"#{TERMS_CURRENT_VERSION}#"`, `"  #{TERMS_CURRENT_VERSION}#  "`: `Assert.Null(new TermsOptions { CurrentVersion = configured }.ResolvedCurrentVersion())`.
  - `[Theory] ResolvedCurrentVersionTrimsARealVersion` con `("2026-11", "2026-11")` y `(" 2026-11 ", "2026-11")`.
  - `[Theory] IsUnresolvedPipelineToken` con `("#{TERMS_CURRENT_VERSION}#", true)`, `(" #{X}# ", true)`, `("2026-11", false)`,
    `("#{sin-cierre", false)`, `(null, false)`, `("", false)`.
  - Falla por compilación (los métodos no existen): la evidencia es la salida del `dotnet build` del proyecto de pruebas.
- GREEN: los dos métodos en `TermsOptions`, según § 2a.

**Paso 2. El servicio y los dos llamadores usan la versión resuelta (CA4).**

- RED:
  - `TermsAcceptanceServiceTests.WithoutAConfiguredVersionNothingIsAccepted`: agregar `[InlineData("#{TERMS_CURRENT_VERSION}#")]`.
    Hoy falla: `RecordAsync(userId, "2026-11-19")` lanza `version_mismatch` en vez de `unavailable`. Agregar además un
    `[Fact] AnUnresolvedPipelineTokenIsNeverAcceptedAsAVersion`: con `CurrentVersion = "#{TERMS_CURRENT_VERSION}#"`,
    `RecordAsync(userId, "#{TERMS_CURRENT_VERSION}#")` lanza `identity.terms.unavailable` y `acceptances.Stored` queda
    vacío (hoy lo guarda: es el defecto del requisito 3).
  - `WholesaleInvitationPasswordSessionTests`: `[Fact] AnUnresolvedPipelineTokenFailsClosedLikeAMissingVersion`, copia de
    `WithoutAConfiguredTermsVersionANewUserFailsClosed` con `_terms = new TermsOptions { CurrentVersion = "#{TERMS_CURRENT_VERSION}#" }`
    y `OpenAsync(Email, Password, Code, "#{TERMS_CURRENT_VERSION}#")`: `identity.terms.unavailable` y
    `_identity.Provisioned` vacío. Hoy aprovisiona.
  - Correr filtrado: `--filter "FullyQualifiedName~TermsAcceptanceServiceTests|FullyQualifiedName~WholesaleInvitationPasswordSessionTests"`.
- GREEN: `TermsAcceptanceService.CurrentVersion()` y `WholesaleInvitationPasswordSession.EnsureCurrentTermsVersion` leen
  `options.ResolvedCurrentVersion()`; `WholesaleInvitationEndpoints.GetAsync` pasa `termsOptions.ResolvedCurrentVersion()`
  como último argumento de `WholesaleInvitationResponse`. El `GetAsync` no lleva prueba propia: es una llamada directa al
  método cubierto en el paso 1, y su caso con versión real lo siguen cubriendo las pruebas de
  `Modules.Wholesale.IntegrationTests` que ya leen la invitación.

**Paso 3. El aviso al arrancar (CA2, CA3, CA5).**

- Preparación: `ProjectReference` de `Modules.Identity.UnitTests` a `Modules.Identity.Infrastructure`, y
  `dotnet restore tests/Modules/Identity/Modules.Identity.UnitTests --force-evaluate`; el `packages.lock.json` va en el mismo
  commit (o en un `chore:` aparte, como `ca2eddc02`).
- RED: `TermsVersionStartupWarningTests` (nuevo), con un `RecordingLogger<T>` como el de `OperatorTenantOptionsTests` que
  guarde también el `EventId`:
  - `[Theory] WithoutAVersionStartupWarnsThatSignUpFailsClosed(string? configured)` con `null`, `""`, `"  "`: una sola
    entrada, `LogLevel.Warning`, mensaje que contiene `Terms:CurrentVersion` e `identity.terms.unavailable`.
  - `[Fact] AnUnresolvedPipelineTokenWarnsWithTheToken`: con `" #{TERMS_CURRENT_VERSION}# "`, una sola entrada `Warning`,
    mensaje que contiene `#{TERMS_CURRENT_VERSION}#` y `pipeline`, y `EventId` distinto del caso vacío.
  - `[Theory] NoWarningWithARealVersion` con `"2026-11"` y `" 2026-11 "`: `Assert.Empty(logger.Entries)`.
  - `[Fact] StartupNeverThrows`: con cualquiera de los casos de arriba, `StartAsync` termina (`Task.CompletedTask`) sin
    excepción. Si sobra porque las otras ya lo cubren, se omite.
  - El RED es de compilación (la clase no existe). No vale un RED de «parámetro sin usar» (`CS9113`).
- GREEN: `TermsVersionStartupWarning` según § 2b; el token se guarda en una variable local antes de pasarlo al log
  (`CA1873`).

**Paso 4. Registro del servicio e inventario de réplicas.**

- RED: con el `AddHostedService` agregado y sin tocar el inventario, `MultiReplicaInventoryTests` queda en rojo nombrando
  `Modules.Identity.Infrastructure.TermsVersionStartupWarning` (correr filtrado
  `--filter "FullyQualifiedName~MultiReplicaInventoryTests"`, en `tests/ArchitectureTests`; mira el contenedor de DI de
  `AddQepPlatform`, no Docker).
- GREEN: la entrada `PerPod` en `MultiReplicaInventory.cs`, junto a la de `OperatorTenantStartupWarning`, con evidencia
  `Modules/Identity/Modules.Identity.Infrastructure/TermsVersionStartupWarning.cs:<líneas de StartAsync> — sólo advierte en el log al arrancar`.
  Actualizar también el comentario de `IdentityInfrastructureExtensions` (sin `ValidateOnStart`, pero con aviso).

**Paso 5. Configuración local (CA1).**

- Prueba: no hay prueba unitaria que lea `appsettings.Development.json` sin acoplarse al archivo; la evidencia es
  manual y queda en el comentario de cierre: levantar `src/Api` en `Development` y comprobar que **no** sale la
  advertencia del paso 3 y que `GET /api/v1/wholesale-invitations/{token}` de una invitación local devuelve
  `"termsVersion": "2026-11"`. Si no se puede levantar, se dice en «No probado».
- Cambio: `"Terms": { "CurrentVersion": "2026-11" }` en `src/Api/appsettings.Development.json`, y
  `"Terms": { "CurrentVersion": "" }` en `src/Api/appsettings.example.json`.
- Comprobar que nada se rompe: `dotnet build` de la solución y la integración filtrada de mayorista que toca términos
  (`--filter "FullyQualifiedName~InvitationAcceptanceApiTests"`), que fija su propia versión con `UseSetting`.

**Paso 6. README (CA6, CA7).**

- § Configuración, tabla de claves: fila `Terms:CurrentVersion` — valor local `2026-11` (`appsettings.Development.json`);
  la versión de los términos que se publica en `GET /wholesale-invitations/{token}` y que el invitado acepta; ausente,
  vacía o con el token `#{…}#` sin resolver cuenta como sin versión: el alta falla cerrado con `identity.terms.unavailable`
  y el arranque lo advierte (con los `EventId` elegidos); sin `ValidateOnStart`.
- § Mayorista: listas de precios, distribuidores e invitación: párrafo «Despliegue» con `TERMS_CURRENT_VERSION` en el grupo
  `Backend-<env>` como requisito (el ConfigMap trae `Terms__CurrentVersion: "#{TERMS_CURRENT_VERSION}#"`), que **se crea
  antes de desplegar este cambio**: hasta hoy un token sin resolver se publicaba y se aceptaba como versión; desde este
  cambio falla cerrado. Mencionar que cambiar el valor obliga a los usuarios a aceptar la versión nueva
  (`HasAcceptedCurrentAsync`), y que las aceptaciones ya guardadas con el token, si existen, quedan como una versión vieja
  (no se borran).
- Commit `docs:`.

Cierre del bloque: `dotnet build` de `src/Api` sin pipe al `tail`, unitarias de `Modules.Identity.UnitTests` y
`Bootstrapper.UnitTests` completas (son rápidas), `MultiReplicaInventoryTests` y la integración filtrada del paso 5. El gate
(`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama, no el implementador.

## 7. Atajos prohibidos

- Comparar con `"#{TERMS_CURRENT_VERSION}#"` exacto en vez de la regla general del token.
- Copiar la regla del token en cada llamador en vez de usar `TermsOptions.ResolvedCurrentVersion()`.
- `ValidateOnStart`, un validador que lance o cualquier cosa que impida arrancar la API.
- Poner la versión en `appsettings.json` (valdría en producción) o en `appsettings.Local.json` en lugar de
  `appsettings.Development.json`.
- Registrar el aviso fuera de un servicio hospedado (en `Program.cs` o en un validador).
- Agregar el servicio hospedado sin su entrada en `MultiReplicaInventory`, o marcarlo de otra forma que `PerPod`.
- Probar el aviso con un mock de `ILogger` que afirma cuántas veces se llamó a un método interno: se afirma lo que se
  registró (nivel, mensaje, `EventId`), como `OperatorTenantOptionsTests`.
- Simular `TermsOptions` o `TermsAcceptanceService`: son clases propias, se construyen de verdad.
- Pruebas tautológicas: los valores esperados son literales (`"2026-11"`, `null`, `identity.terms.unavailable`), no
  recalculados con la misma regla.
- Tocar el contrato HTTP (`WholesaleInvitationResponse`), los códigos de error o el frontend.
- Editar `.cs` o `.json` con `Set-Content`/`Out-File`.
- Leer valores de variables de Azure DevOps o de user-secrets para verificar nada.

## 8. Lo que queda al criterio del implementador

- Los números de `EventId` (dos libres de la serie 41xx, verificados con `grep`) y la redacción exacta de los mensajes,
  siempre que nombren `Terms:CurrentVersion`, `identity.terms.unavailable` y, en el caso del token, el token.
- `LoggerMessage.Define` (como `OperatorTenantStartupWarning`) o `[LoggerMessage]` con método parcial; lo que compile limpio.
- Si `RecordingLogger` se copia en el archivo de pruebas o se extrae a un doble compartido de `Modules.Identity.UnitTests`.
- La posición exacta de la fila en la tabla del README y del párrafo de despliegue dentro de § Mayorista.
- Si los commits de los pasos 1 y 2 se juntan, mientras cada RED quede registrado antes de su GREEN.
