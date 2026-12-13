# Colores de la empresa: sección `appearance` en `/settings` (rebanada 1 de 3)

Tarjeta: `[backend] Colores de la empresa: sección «appearance» en /settings` (contrato aprobado por el owner el
2026-12-12). Rama `feature/company-appearance-settings`, desde `develop` `93e9db745`. Habilita
<https://trello.com/c/jdT6uB0z>.

## 1. Qué y por qué

Guardar los **Colores de la empresa** (color de marca y color de acción) de cada tenant como una sección nueva de
`/settings`, para que la card «Apariencia» del backoffice los configure. Es la rebanada 1 de 3: la herencia a los
usuarios por `/auth/preferences` (rebanada 2) y los colores personalizados (rebanada 3) quedan fuera.

Contrato aprobado (copia literal de la tarjeta):

- `GET /api/v1/tenants/{tenantId}/settings` (`tenancy.settings.read`) — ya existe, cambia: agrega `appearance` y
  `sectionETags.appearance` (`TenantSettingsSectionETagsResponse` suma `Appearance`).
- `PUT /api/v1/tenants/{tenantId}/settings/appearance` (`tenancy.settings.update`) — nuevo. Cuerpo
  `{ brandColor, actionColor }`. `If-Match` = `sectionETags.appearance` (como `MapSectionWrite` de `/identity`,
  `/regional`, `/customers`: un cambio en otra sección no da 412 acá). Responde lo mismo que esas secciones.
- Campos: `appearance: { brandColor: string|null, actionColor: string|null }` — `#RRGGBB`; los dos con valor o los dos
  `null`; los dos `null` = la empresa no configuró colores (el backoffice pinta Botánica).
- Errores: 422 `tenancy.appearance.brand_color_invalid` → campo `brandColor`; 422
  `tenancy.appearance.action_color_invalid` → campo `actionColor`; 422 `tenancy.appearance.colors_incomplete` (uno con
  valor y el otro `null`); 412/428 como las otras secciones.
- No cambia: secciones `identity`, `regional`, `customers` y sus etags; colores de la tienda (módulo Store); el
  `PUT /settings` viejo.
- Sin vista previa ni cálculo de contraste en el backend.

Criterios de aceptación:

1. `PUT …/settings/appearance` con dos hex válidos y el etag vigente guarda, y `GET /settings` los devuelve con un
   `sectionETags.appearance` nuevo.
2. Un hex inválido en `brandColor` responde 422 `tenancy.appearance.brand_color_invalid`; en `actionColor`, 422
   `tenancy.appearance.action_color_invalid`.
3. Un color con valor y el otro `null` responde 422 `tenancy.appearance.colors_incomplete`.
4. Los dos `null` guardan y `GET` devuelve `appearance: { brandColor: null, actionColor: null }`.
5. Un etag viejo responde 412; sin `If-Match`, 428.
6. Sin `tenancy.settings.update` responde 403.
7. Un tenant que nunca configuró devuelve los dos `null`.

Prototipo: no, decisión del owner (ver el Recorrido de la necesidad: card «Apariencia» de `/settings`).

Necesidad: https://trello.com/c/w9DBoWFQ

Evidencia: API

## 2. Diseño

Todo vive en el módulo **Tenancy**, calcado de las secciones por card del spec
`docs/superpowers/specs/2026-11-30-settings-por-seccion-design.md`. Los colores son dos columnas nuevas de
`tenancy.tenants` y parte del agregado `Tenant`, igual que `Language` o el logo: así el etag de la sección sale del
mismo agregado que ya cargan `TenantSettingsSectionWriter` y `GET /settings`, sin tabla ni consulta nuevas.

Términos (copiados de la tarjeta; van a `docs/glosario.md`):

- **Colores de la empresa** (`CompanyColors`): Color de marca y Color de acción que una **Empresa** define para su
  backoffice y que heredan sus usuarios. Nuevo.
- **Color de marca** (`brandColor`): Color del sidebar del backoffice. Nuevo.
- **Color de acción** (`actionColor`): Color de los botones principales, los enlaces y los elementos activos del
  backoffice. Evitar: color primario. Nuevo.

Piezas, por capa:

| Capa | Pieza | Término / nombre en código | Patrón del repo |
|---|---|---|---|
| `BuildingBlocks.Domain` | Forma `#RRGGBB` compartida | `HexColor.TryNormalize` (`BuildingBlocks.Domain/Colors/HexColor.cs`) | helper de valor compartido entre módulos, como `IanaTimeZone` y `SupportedLanguages` |
| `Modules.Store.Domain` | `StoreColor.TryParse` usa `HexColor.TryNormalize` para la forma; sin cambio de comportamiento | — | reutilizar el helper en vez de duplicarlo |
| `Modules.Tenancy.Domain` | Valor que valida los dos colores juntos | **Colores de la empresa** → `CompanyColors` (record con `BrandColor`, `ActionColor`) y `CompanyColors.From(string? brandColor, string? actionColor)` | valor de dominio con su código, como `CustomerFieldPolicy` |
| `Modules.Tenancy.Domain` | Estado del agregado | `Tenant.BrandColor`, `Tenant.ActionColor` (`string?`) y `Tenant.UpdateAppearance(...)` | método por card, como `UpdateRegional`/`UpdateCustomerRequirements`; mismo `TenantSettingsUpdatedDomainEvent` con `changedFields` |
| `Modules.Tenancy.Domain` | Error que marca el campo | `TenantDomainException` implementa `IHasFieldErrors` | calco de `HrDomainException` / `CatalogDomainException` |
| `Modules.Tenancy.Application` | Sección y su etag | `TenantSettingsSection.Appearance`; `TenantSettingsSectionETags.Of` suma el hash `"appearance"`; `TenantSettingsSectionETagsDto.Appearance` | etag por hash de contenido (spec 2026-11-30), sin columna de versión |
| `Modules.Tenancy.Application` | Caso de uso | `UpdateTenantAppearanceCommand`, `UpdateTenantAppearanceValidator`, `UpdateTenantAppearanceHandler` (usa `TenantSettingsSectionWriter`) | CQ propio + escritor de sección con reintento acotado, auditoría y outbox en la misma unidad de trabajo |
| `Modules.Tenancy.Application` | Lectura | `TenantAppearanceDto(string? BrandColor, string? ActionColor)` en `TenantSettingsDto.Appearance`; `TenantMappings.ToSettingsDto` lo llena | DTO de settings |
| `Modules.Tenancy.Infrastructure` | Persistencia | columnas `brand_color` y `action_color` `character varying(7) NULL`; migración aditiva `AddTenantCompanyColors` | mapeo en `TenancyDbContext`, migración con el factory de diseño |
| `Modules.Tenancy.Api` | Ruta | `PUT /settings/appearance` con `MapSectionWrite`; `UpdateTenantAppearanceRequest`; `TenantAppearanceResponse` en `TenantSettingsResponse.Appearance`; `TenantSettingsSectionETagsResponse.Appearance` | endpoints por sección, `IfMatchHeader.RequireETag`, `SettingsResult` |
| `Bootstrapper` | Registro | handler y validador en `QepServiceCollectionExtensions` | registro uno por uno, como `UpdateTenantCustomerRequirementsHandler` |

Reglas de la sección:

- **Forma:** `#` seguido de 6 dígitos hexadecimales ASCII, mayúsculas o minúsculas. Se guarda y se devuelve en
  mayúsculas (`#1a7f5a` → `#1A7F5A`), como guarda Store (`StoreColor.ToHex`). Cualquier otra cosa con valor (vacío,
  espacios, sin `#`, 3 dígitos, 8 dígitos) es inválida. Sólo `null` significa «sin color».
- **Orden de los códigos:** primero la forma de `brandColor`, luego la de `actionColor`, y por último la completitud.
  Así `{ brandColor: "rojo", actionColor: null }` responde `brand_color_invalid` (el campo que el usuario tiene que
  corregir), y `{ brandColor: "#1A7F5A", actionColor: null }` responde `colors_incomplete`.
- **Campo marcado:** `brand_color_invalid` lleva `errors: { "brandColor": [...] }` y `action_color_invalid`
  `errors: { "actionColor": [...] }` (`IHasFieldErrors`, el único 422 que el formulario sabe leer para marcar el
  input). `colors_incomplete` va sin mapa: no es de un campo. El mensaje nunca lleva el valor enviado.
- **Cuerpo:** una clave ausente vale `null` (como en el resto de los records de request). `{}` deja la empresa sin
  colores. A diferencia de `/customers`, `null` no conserva lo guardado: el contrato dice que los dos `null` son «no
  configuró».
- **Sin cambios** (mismos colores que los guardados): 200 con los mismos etags, sin commit, sin auditoría ni evento, como
  las otras secciones (`TenantSettingsSectionWriter`).
- **Con cambios:** sube `Version` (el If-Match de las rutas viejas), escribe `tenancy.settings.updated` con
  `changedFields` `["brandColor"]`, `["actionColor"]` o ambos, y el evento `tenancy.tenant-settings-updated.v1` con los
  mismos campos. No mueve los etags de `identity`, `regional` ni `customers`; ninguna de esas secciones ni el
  `PUT /settings` viejo mueve el de `appearance`.
- **Tenant suspendido:** `tenancy.tenant.not_active`, como las demás secciones (`EnsureActive`).
- **Validador de FluentValidation:** sólo `ExpectedETag` no vacío, como `UpdateTenantIdentityValidator`. La forma del
  color es regla de dominio con su propio código; un `MaximumLength` en el validador respondería `validation.failed`
  para un hex de 8 dígitos y rompería el criterio 2.

Despliegue: la migración es **aditiva** (dos columnas `NULL` sin default). Un pod viejo no las lee ni las escribe, y
un tenant existente queda con los dos `null` (criterio 7). No hace falta corte. El `Up` no borra datos.

Alternativas descartadas:

- **Camino corto: parsear el hex dentro de Tenancy con un `Regex` propio.** Duplica `StoreColor.TryParse`; el atajo
  «duplicar en vez de extraer el helper» de `atajos.md`.
- **Mover `StoreColor` entero a `BuildingBlocks.Domain`.** Arrastra luminancia, contraste y HSL, que el contrato excluye
  del backend, y cambia más de Store de lo necesario.
- **Tabla aparte (`tenancy.tenant_appearance`), como el redondeo de precios.** El redondeo no lleva If-Match; esta
  sección sí, y su etag sale del agregado que ya carga el escritor de secciones.
- **Agregar los colores a la firma de `Tenant.UpdateSettings`.** Obliga a tocar el `PUT /settings` viejo y sus
  llamadores, que el contrato dice que no cambia.
- **Un complex type opcional de EF para `CompanyColors`.** Dos columnas escalares bastan y siguen el mapeo de
  `Language`/`LogoFileId`; el valor se arma en el dominio.
- **Sólo el código de dominio, sin `errors`.** El formulario tendría que mapear códigos a campos a mano (como
  `DOMAIN_CODE_FIELDS` del registro); la regla BFF pide ahorrarle esa lógica.

## 3. Código a imitar

| Pieza nueva | Imitar |
|---|---|
| `HexColor.TryNormalize` | `src/BuildingBlocks/BuildingBlocks.Domain/TimeZones/IanaTimeZone.cs` (forma `TryNormalize`) y la forma de `src/Modules/Store/Modules.Store.Domain/StoreColor.cs` (`TryParse`) |
| `HexColorTests` | `tests/Bootstrapper/Bootstrapper.UnitTests/TimeZones/IanaTimeZoneTests.cs` |
| `CompanyColors` | `src/Modules/Tenancy/Modules.Tenancy.Domain/CustomerFieldPolicy.cs` (valor con su código) |
| `Tenant.UpdateAppearance` | `Tenant.SetLogo` y `Tenant.UpdateSettings` en `src/Modules/Tenancy/Modules.Tenancy.Domain/Tenant.cs` (`EnsureActive`, `TrackChange`, `Version++`, `TenantSettingsUpdatedDomainEvent`) |
| `TenantDomainException : IHasFieldErrors` | `src/Modules/Hr/Modules.Hr.Domain/HrDomainException.cs` |
| `CompanyColorsTests` | `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantLanguageTests.cs` y `CustomerFieldPolicyTests.cs` |
| Sección `Appearance` y su etag | `src/Modules/Tenancy/Modules.Tenancy.Application/TenantSettingsSectionETags.cs` |
| Pruebas del etag | `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantSettingsSectionETagsTests.cs` |
| Comando, validador y handler | `UpdateTenantCustomerRequirementsCommand`/`UpdateTenantIdentityValidator`/`UpdateTenantCustomerRequirementsHandler` en `src/Modules/Tenancy/Modules.Tenancy.Application/UpdateTenantSettingsSections.cs` |
| Pruebas del handler y del validador | `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantSettingsSectionHandlerTests.cs` y `TenantSettingsSectionValidatorTests.cs` |
| `TenantAppearanceDto` | `TenantLogoDto` en `src/Modules/Tenancy/Modules.Tenancy.Application/TenantSettingsDto.cs` |
| Mapeo EF y migración | propiedad `Language` en `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenancyDbContext.cs`; `Persistence/Migrations/20261008171330_AddTenantRegionalSettings.cs` |
| Ruta, request y response | `UpdateCustomerRequirementsAsync`, `UpdateTenantCustomerRequirementsRequest`, `TenantLogoResponse` y `SettingsResult` en `src/Modules/Tenancy/Modules.Tenancy.Api/TenantSettingsEndpoints.cs` |
| Registro DI | líneas de `UpdateTenantCustomerRequirementsHandler` en `src/Bootstrapper/QepServiceCollectionExtensions.cs` |
| Pruebas HTTP con evidencia | `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantSettingsSectionsApiTests.cs` (casos) y `tests/Modules/Companies/Modules.Companies.IntegrationTests/CompanyWriteApiTests.cs` (`ApiEvidence.WriteAsync` con la petición a mano) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: el `Up` de una migración nunca borra datos (aquí sólo `AddColumn`); TDD con RED y GREEN
  literales; no inventar; commits con `Session:` y `Co-Authored-By:`; comprobar la rama antes de commitear.
- `CLAUDE.md` § Convenciones del backend: BFF (la colección `appearance` viaja siempre, incluso con los dos `null`, y el
  motivo va en el XML doc del response); aislamiento de tenant en doble capa (403, nunca 404:
  `TenantSettingsSectionWriter.EnsureAuthorized`); ningún status armado a mano (mapeo central en
  `src/Api/ApiExceptionHandler.cs`, que ya publica `IHasFieldErrors` como `errors`); validador de FluentValidation en el
  caso de uso aunque el dominio valide; auditoría y outbox en la misma transacción.
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición (nunca `Set-Content`); revisar
  `git diff --cached` sin mojibake; rutas absolutas del worktree y `git status --short` también en el checkout
  principal; `dotnet build` sin pipe que esconda el exit code.
- `.claude/rules/build-y-despliegue.md`: migración expand/contract (esta es aditiva y se dice en el cierre); generarla con
  `dotnet ef migrations add AddTenantCompanyColors --project src/Modules/Tenancy/Modules.Tenancy.Infrastructure --context TenancyDbContext -o Persistence/Migrations`.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica nueva va en unitarias; el host con Postgres sólo para lo que
  toca HTTP o base; Tenancy usa el pool (`host.Factory()` / `RentAsync()`), y una prueba no edita filas sembradas.
- `.claude/rules/tenancy-y-servicios.md`: sin tabla nueva con `tenant_id`, así que no hay purgador nuevo
  (`TenantDeletionCoverageTests`); el evento reutiliza `tenancy.tenant-settings-updated.v1`, sin consumidor nuevo.
- `C:\Users\andre\.claude\plugins\cache\qcode-dev-ai\qcode-dev-ai\0.33.0\docs\atajos.md` y `docs\evidencia.md`.

## 5. Archivos

Crear:

- `src/BuildingBlocks/BuildingBlocks.Domain/Colors/HexColor.cs` — valida y normaliza `#RRGGBB` (mayúsculas).
- `src/Modules/Tenancy/Modules.Tenancy.Domain/CompanyColors.cs` — los Colores de la empresa, sus tres códigos y la
  regla «los dos o ninguno».
- `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/Migrations/<timestamp>_AddTenantCompanyColors.cs` y
  su `.Designer.cs` — dos columnas `NULL`; el `Down` las quita.
- `tests/Bootstrapper/Bootstrapper.UnitTests/Colors/HexColorTests.cs` — forma y normalización.
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/CompanyColorsTests.cs` — `CompanyColors.From` y
  `Tenant.UpdateAppearance`.

Modificar:

- `src/Modules/Store/Modules.Store.Domain/StoreColor.cs` — `TryParse` usa `HexColor.TryNormalize` para la forma.
- `src/Modules/Tenancy/Modules.Tenancy.Domain/Tenant.cs` — `BrandColor`, `ActionColor`, `UpdateAppearance`.
- `src/Modules/Tenancy/Modules.Tenancy.Domain/TenantDomainException.cs` — implementa `IHasFieldErrors` con un
  parámetro opcional `fieldErrors`.
- `src/Modules/Tenancy/Modules.Tenancy.Application/TenantSettingsSectionETags.cs` — `Appearance` en el enum, el DTO y
  el hash.
- `src/Modules/Tenancy/Modules.Tenancy.Application/TenantSettingsDto.cs` — `TenantAppearanceDto` y el campo
  `Appearance`.
- `src/Modules/Tenancy/Modules.Tenancy.Application/TenantMappings.cs` — llena `Appearance`.
- `src/Modules/Tenancy/Modules.Tenancy.Application/UpdateTenantSettingsSections.cs` — comando, validador y handler de
  `appearance`; el comentario del escritor pasa de «las tres escrituras» a «las escrituras por sección».
- `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenancyDbContext.cs` — mapeo de las dos columnas.
- `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/Migrations/TenancyDbContextModelSnapshot.cs` —
  regenerado por `dotnet ef`.
- `src/Modules/Tenancy/Modules.Tenancy.Api/TenantSettingsEndpoints.cs` — `PUT /appearance` con `MapSectionWrite`,
  `UpdateTenantAppearanceRequest`, `TenantAppearanceResponse`, `Appearance` en `TenantSettingsResponse` y en
  `TenantSettingsSectionETagsResponse`.
- `src/Bootstrapper/QepServiceCollectionExtensions.cs` — registra handler y validador.
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantSettingsSectionETagsTests.cs` — el etag de `appearance`.
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantSettingsSectionHandlerTests.cs` — el handler de `appearance`.
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantSettingsSectionValidatorTests.cs` — el validador.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantSettingsSectionsApiTests.cs` — casos HTTP y evidencia;
  `Sections` suma `appearance` y `GetReturnsTheThreeSectionETags` pasa a `GetReturnsTheFourSectionETags`.
- `README.md` § Configuración del tenant — fila `PUT …/settings/appearance`, la sección en el párrafo de rutas por
  sección y un párrafo con el cuerpo, la forma y los tres códigos.
- `docs/glosario.md` — los tres términos, en orden alfabético.

No se toca: `docs/estado.md` (se actualiza en `develop` al mergear), el `PUT /settings` viejo, `/logo`, Store salvo
`StoreColor.TryParse`.

## 6. Pasos

Dos bloques, un implementador por bloque, un commit por tarea. RED por compilación se evidencia con la salida del
build; la integración corre filtrada por nombre (`--filter "FullyQualifiedName~TenantSettingsSectionsApiTests.Appearance"`
y similares) y con `-e DOCKER_HOST=npipe://./pipe/kiri`. El implementador no corre el gate.

### Bloque 1 — dominio, aplicación y persistencia (unitarias)

**Tarea 1. `HexColor` compartido** — commit `feat(building-blocks): add shared #RRGGBB hex color normalization`.

- Firma: `public static class HexColor { public static bool TryNormalize(string? value, [NotNullWhen(true)] out string? normalized); }`.
- RED: `HexColorTests` (Theory):
  - `ValidHexIsNormalizedToUppercase`: `"#1a7f5a"` → `"#1A7F5A"`; `"#FFFFFF"` → `"#FFFFFF"`; `"#000000"` →
    `"#000000"`.
  - `AnythingElseIsRejected`: `null`, `""`, `" "`, `"1A7F5A"`, `"#FFF"`, `"#1A7F5AFF"`, `"#GGGGGG"`, `" #1A7F5A"`,
    `"#1A7F5A "` → `false`.
- GREEN: implementar. Luego `StoreColor.TryParse` usa `HexColor.TryNormalize` para la forma (el parseo a bytes sigue
  igual). `tests/Modules/Store/Modules.Store.UnitTests/StoreColorTests.cs` y el resto de `Modules.Store.UnitTests`
  quedan en verde **sin tocarlos**: es la prueba de que Store no cambió.

**Tarea 2. `CompanyColors`, el agregado, el error con campo y la migración** — commit
`feat(tenancy): store company colors on the tenant`.

- Firmas:
  - `public sealed record CompanyColors(string BrandColor, string ActionColor)` con constantes
    `BrandColorInvalidCode = "tenancy.appearance.brand_color_invalid"`,
    `ActionColorInvalidCode = "tenancy.appearance.action_color_invalid"`,
    `IncompleteCode = "tenancy.appearance.colors_incomplete"` y
    `public static CompanyColors? From(string? brandColor, string? actionColor)` (devuelve `null` si los dos son
    `null`; lanza `TenantDomainException` en el orden de § 2).
  - `public string? BrandColor { get; private set; }`, `public string? ActionColor { get; private set; }` en `Tenant`.
  - `public bool UpdateAppearance(string? brandColor, string? actionColor, DateTimeOffset occurredAt)` en `Tenant`.
  - `public sealed class TenantDomainException : DomainException, IHasFieldErrors` con
    `(string code, string message, IReadOnlyDictionary<string, string[]>? fieldErrors = null)`; los llamadores actuales
    compilan sin cambios.
- RED (`CompanyColorsTests`, falla por compilación):
  - `TwoValidColorsAreNormalized`: `From("#1a7f5a", "#ff6600")` → `BrandColor "#1A7F5A"`, `ActionColor "#FF6600"`.
  - `BothNullMeansNoColors`: `From(null, null)` → `null`.
  - `AnInvalidBrandColorIsItsCodeAndMarksTheField` (Theory `"rojo"`, `""`, `"#12345"`): código
    `tenancy.appearance.brand_color_invalid`, `FieldErrors` con la única clave `brandColor`, y el mensaje no contiene el
    valor enviado.
  - `AnInvalidActionColorIsItsCodeAndMarksTheField`: ídem con `actionColor` y `tenancy.appearance.action_color_invalid`.
  - `TheBrandColorIsCheckedBeforeCompleteness`: `From("rojo", null)` → `brand_color_invalid`.
  - `OnlyOneColorIsIncomplete` (Theory `("#1A7F5A", null)`, `(null, "#FF6600")`): código
    `tenancy.appearance.colors_incomplete` y `FieldErrors` vacío.
  - `ANewTenantHasNoColors`: `Tenant.Create(...)` → `BrandColor` y `ActionColor` `null`.
  - `UpdateAppearanceStoresTheColorsAndRaisesTheSettingsEvent`: tras `UpdateAppearance("#1A7F5A", "#FF6600", now)`
    devuelve `true`, `Version` sube en 1 y `PullDomainEvents()` trae un `TenantSettingsUpdatedDomainEvent` con
    `ChangedFields` `["brandColor", "actionColor"]`.
  - `ChangingOneColorReportsOnlyThatField`: de `("#1A7F5A", "#FF6600")` a `("#1A7F5A", "#000000")` →
    `["actionColor"]`.
  - `TheSameColorsAreNoChange`: repetir los guardados (también en minúsculas) → `false`, `Version` igual, sin eventos.
  - `ClearingTheColorsIsAChange`: de dos colores a `(null, null)` → `true`, los dos `null`, `["brandColor", "actionColor"]`.
  - `ASuspendedTenantCannotChangeItsColors`: tras `Suspend` → `tenancy.tenant.not_active`.
- GREEN: implementar; mapear `brand_color`/`action_color` (`HasMaxLength(7)`, opcionales) en `TenancyDbContext`;
  generar la migración con el comando de § 4 y revisar que el `Up` sólo tenga dos `AddColumn` `nullable: true` sin
  default. `TenancyDbContextMappingTests.TheModelHasNoChangesPendingAMigration` (ya existe) queda en verde: protege
  que la migración cubra el modelo.

**Tarea 3. La sección `appearance` en la aplicación** — commit
`feat(tenancy): add the appearance settings section and its handler`.

- Firmas:
  - `TenantSettingsSection.Appearance`; `TenantSettingsSectionETagsDto(string Identity, string Regional, string Customers, string Appearance)`;
    `Of(tenant, Appearance) => Hash("appearance", tenant.BrandColor ?? string.Empty, tenant.ActionColor ?? string.Empty)`.
  - `public sealed record TenantAppearanceDto(string? BrandColor, string? ActionColor);` y
    `TenantSettingsDto.Appearance` (último parámetro).
  - `public sealed record UpdateTenantAppearanceCommand(TenantId TenantId, string? BrandColor, string? ActionColor, string ExpectedETag, string CorrelationId) : ICommand<TenantSettingsDto>;`
  - `public sealed class UpdateTenantAppearanceValidator : AbstractValidator<UpdateTenantAppearanceCommand>` (sólo
    `ExpectedETag` no vacío).
  - `public sealed class UpdateTenantAppearanceHandler(...) : ICommandHandler<UpdateTenantAppearanceCommand, TenantSettingsDto>`
    con los mismos colaboradores que `UpdateTenantCustomerRequirementsHandler`, que llama a
    `TenantSettingsSectionWriter.WriteAsync(..., TenantSettingsSection.Appearance, ..., tenant => tenant.UpdateAppearance(command.BrandColor, command.ActionColor, clock.UtcNow), ...)`.
- RED (falla por compilación):
  - `TenantSettingsSectionETagsTests.TheColorsMoveOnlyTheAppearanceETag`: tras `UpdateAppearance`, cambia el etag de
    `Appearance` y los de `Identity`, `Regional`, `Customers` quedan iguales.
  - `TenantSettingsSectionETagsTests.OtherSectionsDoNotMoveTheAppearanceETag`: `UpdateIdentity`, `UpdateRegional`,
    `UpdateCustomerRequirements` y `SetLogo` no mueven el etag de `Appearance`.
  - `TenantSettingsSectionETagsTests.EachETagIsOpaqueUrlSafeAndStable` (existe): se ajusta a cuatro etags distintos.
  - `TenantSettingsSectionHandlerTests.AppearanceWithTheCurrentETagUpdatesAndAuditsOnlyTheColors`: comando con
    `"#1A7F5A"`, `"#FF6600"` y el etag vigente → `settings.Appearance` con esos valores, un commit, auditoría
    `tenancy.settings.updated` con `["brandColor", "actionColor"]`, un evento con los mismos campos y
    `settings.SectionETags` igual a `TenantSettingsSectionETags.All(_tenant)`.
  - `TenantSettingsSectionHandlerTests.AStaleAppearanceETagIsAConflictWithoutCommitting`: etag tomado antes de otro
    `UpdateAppearance` → `RequestConcurrencyException` `concurrency.conflict`, sin commit ni auditoría.
  - `TenantSettingsSectionHandlerTests.AnInvalidColorIsTheDomainCodeWithoutCommitting`: `brandColor "rojo"` →
    `TenantDomainException` `tenancy.appearance.brand_color_invalid`, sin commit.
  - `TenantSettingsSectionHandlerTests.AppearanceWithoutUpdatePermissionIsForbidden`: contexto sin
    `tenancy.settings.update` → `RequestForbiddenException`.
  - `TenantSettingsSectionValidatorTests.AppearanceRequiresTheETagAndNotTheColors`: etag vacío falla en `ExpectedETag`;
    colores `null` con etag pasan.
- GREEN: implementar; `ToSettingsDto` llena `Appearance`; registrar handler y validador en
  `QepServiceCollectionExtensions` junto a los de `customers`.

Revisión del bloque 1 (una sola).

### Bloque 2 — ruta HTTP, integración con evidencia y documentación

**Tarea 4. `PUT /settings/appearance` y `appearance` en el GET** — commit
`feat(tenancy): expose PUT /settings/appearance and appearance in GET /settings`.

- Firmas:
  - `MapSectionWrite(group.MapPut("/appearance", UpdateAppearanceAsync)).Accepts<UpdateTenantAppearanceRequest>("application/json");`
  - `public sealed record UpdateTenantAppearanceRequest(string? BrandColor = null, string? ActionColor = null);`
  - `public sealed record TenantAppearanceResponse(string? BrandColor, string? ActionColor);` con XML doc: viaja
    siempre, también con los dos `null`, que significan «sin colores» (el backoffice pinta Botánica); regla BFF.
  - `TenantSettingsResponse(..., TenantAppearanceResponse Appearance)` y
    `TenantSettingsSectionETagsResponse(string Identity, string Regional, string Customers, string Appearance)`.
- RED: pruebas nuevas en `TenantSettingsSectionsApiTests` (fallan con 404/405 o por la propiedad ausente). Cada una deja
  su evidencia con `ApiEvidence.WriteAsync(<archivo>, request, body, response)` en `TestResults/evidencia/`, con el
  contrato `{ prueba, peticion, respuesta }` de `evidencia.md` (`ApiEvidence` ya lo cumple y filtra las cabeceras del
  stub). Para tener la petición, la prueba arma su `HttpRequestMessage` como `CompanyWriteApiTests.PutRequest` o el
  helper `PutSectionAsync` pasa a devolverla. Datos de seed del harness, siempre.

| Prueba | Qué afirma | Criterio | Evidencia |
|---|---|---|---|
| `AppearanceOfATenantThatNeverConfiguredIsNull` | `GET` de un tenant recién sembrado → `appearance.brandColor` y `actionColor` `null` (la propiedad existe) y `sectionETags.appearance` con `^[A-Za-z0-9_-]+$` | 7 | `Appearance_get_tenant_sin_configurar_devuelve_null.json` |
| `PutAppearanceWithTwoValidColorsSavesThem` | `PUT` con `{ brandColor: "#1a7f5a", actionColor: "#FF6600" }` y el etag vigente → 200, `appearance` `#1A7F5A`/`#FF6600`, `sectionETags.appearance` distinto del anterior y los otros tres iguales | 1 | `Appearance_put_colores_validos_devuelve_200.json` |
| `GetAfterPuttingAppearanceReturnsTheColors` | tras el `PUT` anterior, `GET` devuelve los mismos colores y el mismo `sectionETags.appearance` nuevo que respondió el `PUT` | 1 | `Appearance_get_devuelve_colores_guardados.json` |
| `PutAppearanceWithBothNullClearsTheColors` | con colores guardados, `PUT { brandColor: null, actionColor: null }` → 200 y `GET` devuelve `appearance: { brandColor: null, actionColor: null }` | 4 | `Appearance_put_dos_null_devuelve_200.json` |
| `PutAppearanceWithAnInvalidBrandColorIs422` | `{ brandColor: "rojo", actionColor: "#FF6600" }` → 422 `tenancy.appearance.brand_color_invalid` y `errors` con la clave `brandColor` | 2 | `Appearance_put_brand_color_invalido_devuelve_422.json` |
| `PutAppearanceWithAnInvalidActionColorIs422` | `{ brandColor: "#1A7F5A", actionColor: "#FF66" }` → 422 `tenancy.appearance.action_color_invalid` y `errors` con la clave `actionColor` | 2 | `Appearance_put_action_color_invalido_devuelve_422.json` |
| `PutAppearanceWithOnlyOneColorIs422` | `{ brandColor: "#1A7F5A", actionColor: null }` → 422 `tenancy.appearance.colors_incomplete` y nada guardado (`GET` sigue en `null`) | 3 | `Appearance_put_colores_incompletos_devuelve_422.json` |
| `PutAppearanceWithAStaleETagIs412` | segundo `PUT` con el etag ya usado → 412 `concurrency.conflict` | 5 | `Appearance_put_etag_viejo_devuelve_412.json` |
| `PutAppearanceWithoutIfMatchIs428` | sin `If-Match` → 428 `precondition.if_match_required` | 5 | `Appearance_put_sin_if_match_devuelve_428.json` |
| `PutAppearanceWithoutUpdatePermissionIs403` | cliente con `X-Permissions: tenancy.settings.read` → 403 | 6 | `Appearance_put_sin_permiso_devuelve_403.json` |
| `AChangeInAnotherSectionDoesNotStaleAppearance` | con el etag de `appearance` cargado, guardar `regional` y luego `appearance` con ese etag → 200 | contrato (otra sección no da 412) | — |
| `PutAppearanceAuditsAndPublishesOnlyTheColors` (con `RentAsync()`, como `PutRegionalAuditsAndPublishesOnlyTheRegionalFields`) | la última entrada `tenancy.settings.updated` y el último `tenancy.tenant-settings-updated.v1` del tenant contienen `brandColor` y no `displayName` | auditoría y outbox | — |

  Además: `Sections` suma `"appearance"` y `GetReturnsTheThreeSectionETags` pasa a `GetReturnsTheFourSectionETags`
  (cuatro valores distintos).
- GREEN: implementar `UpdateAppearanceAsync` (calco de `UpdateCustomerRequirementsAsync`: `IfMatchHeader.RequireETag`,
  comando, `SettingsResult`) y sumar `Appearance` en `SettingsResult`. Correr las pruebas filtradas por
  `FullyQualifiedName~TenantSettingsSectionsApiTests` y, al final del bloque, la clase completa una vez. Confirmar que
  los diez `.json` de la tabla quedaron en `TestResults/evidencia/` de la raíz del worktree.

**Tarea 5. Documentación** — commit `docs: document the appearance settings section and the company colors terms`.

- `README.md` § Configuración del tenant: fila de la tabla, `appearance` en la lista de rutas por sección y un párrafo
  con el cuerpo `{ brandColor, actionColor }`, la forma `#RRGGBB` (se devuelve en mayúsculas), «los dos o ninguno» y los
  tres códigos 422.
- `docs/glosario.md`: **Colores de la empresa** (`CompanyColors`), **Color de acción** (`actionColor`, con «Evitar: color
  primario») y **Color de marca** (`brandColor`), con las definiciones de § 2.
- Sin prueba: es documentación. `git diff --cached` sin mojibake.

Revisión del bloque 2 (una sola). La revisión fuerte de toda la rama y el gate (`.\scripts\test-feature.ps1`) los corre
la sesión que cierra la rama.

Cobertura de criterios: 1 → T3 handler + T4 `PutAppearanceWithTwoValidColorsSavesThem` y
`GetAfterPuttingAppearanceReturnsTheColors`; 2 → T2 + T4 dos 422; 3 → T2 + T4 `PutAppearanceWithOnlyOneColorIs422`;
4 → T2 + T4 `PutAppearanceWithBothNullClearsTheColors`; 5 → T3 + T4 412 y 428; 6 → T3 + T4 403; 7 → T2 + T4
`AppearanceOfATenantThatNeverConfiguredIsNull`.

## 7. Atajos prohibidos

- Evidencia tomada a mano (un `curl`, un `.json` escrito por el agente): sólo la que dejan las pruebas.
- Datos reales en una captura o un `.json`: sólo datos de seed.
- Validar el hex con un `Regex` o un parser propio dentro de Tenancy en vez de `HexColor`.
- Armar el 422 o el mapa `errors` en el endpoint o en el handler: lo hace `ApiExceptionHandler` con
  `TenantDomainException`/`IHasFieldErrors`.
- Un `MaximumLength`/`Matches` en el validador para los colores (cambia el código a `validation.failed`).
- Comprobar el etag de `appearance` contra `Version`, o una columna de versión nueva: el etag es el hash de la sección.
- Tocar `Tenant.UpdateSettings` o el `PUT /settings` viejo para los colores.
- Un `Up` con algo distinto de `AddColumn` nullable, o editar a mano el snapshot.
- Simular `Tenant`, `TenantSettingsSectionWriter` o `CompanyColors` en las pruebas: los dobles son los de borde que ya
  usan las pruebas vecinas (unidad de trabajo, auditoría, outbox, reloj, storage).
- Cambiar `StoreColorTests` para que pase el refactor de `StoreColor.TryParse`.

## 8. Lo que queda al criterio del implementador

- Los textos de los mensajes de las excepciones y de `errors` (en inglés, como los demás de `Tenant`, sin el valor
  enviado).
- Si `HexColor` expone además un `IsValid`, y cómo `StoreColor.TryParse` lo reutiliza, mientras el comportamiento de
  Store no cambie.
- Cómo obtener el `HttpRequestMessage` para `ApiEvidence` (helper que lo devuelve o petición armada en cada prueba).
- El timestamp del nombre de la migración (lo pone `dotnet ef`).
- Si `TenantAppearanceDto`/`TenantAppearanceResponse` se construyen con un `From(...)` estático o en línea.
