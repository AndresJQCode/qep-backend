# Colores de la empresa: herencia en `/auth/preferences` (rebanada 2 de 3)

Tarjeta: `[backend] Colores de la empresa: herencia en /auth/preferences (company + companyColors)`
(<https://trello.com/c/yiAF7KBx>). Rama `feature/company-colors-preferences`, desde `develop` `255373258` (con la
rebanada 1 ya mergeada). Habilita <https://trello.com/c/jvaJMQOX>.

## 1. Qué y por qué

Copia literal del pedido (tarjeta):

> Qué y por qué: que todo miembro herede los Colores de la empresa por defecto: colorScheme acepta `company` (nuevo
> valor por defecto) y la respuesta de preferencias trae `companyColors`, resueltos por el backend. Un cajero no tiene
> tenancy.settings.read, por eso los colores viajan por /auth/preferences y no por /settings. Necesidad:
> https://trello.com/c/w9DBoWFQ. Rebanada 2 de 3.

Contrato aprobado por el owner (2026-12-12, <https://trello.com/c/w9DBoWFQ>), copia de la tarjeta:

- Rutas: `GET`/`PUT /api/v1/auth/preferences` (todo miembro, sin permiso extra) — ya existe, cambia: `colorScheme`
  acepta `company`; la respuesta suma `companyColors`.
- Campos: `colorScheme`: `company` pasa a ser el valor por defecto (`UserPreference.DefaultColorScheme`): quien no tiene
  fila responde `company`. Sigue validando forma (`^[a-z0-9-]{1,32}$`), no catálogo. `companyColors:
  { brandColor: string, actionColor: string } | null` — lo resuelve el backend desde Tenancy (appearance de la rebanada
  1, ya mergeada), igual que `effectiveLanguage` sale de `GetRegionalSettingsAsync` en
  `AuthPreferenceEndpoints.ToResponseAsync`. `null` = la empresa no configuró colores. Va en `GET` y en la respuesta del
  `PUT`.
- Migración: las filas de preferencias con `color_scheme = 'botanical'` pasan a `'company'` (decisión del owner P9,
  respuesta literal «si» a «¿Quien tiene botanical guardado pasa a Colores de la empresa; Índigo/Océano/Grafito se
  conservan?»: botanical se guardaba sin que nadie lo eligiera); `indigo`, `ocean` y `graphite` se conservan.
- Errores: ninguno nuevo; `identity.preference.scheme.invalid` sigue igual.
- Lo que no cambia: `mode`, `messageSound`, `language`/`effectiveLanguage`, preferencias de tabla, la regla «campo
  ausente conserva».
- Fuera: `custom` y `customColors` (rebanada 3).

Criterios de aceptación:

1. Un usuario sin preferencia guardada recibe `colorScheme: 'company'`.
2. Con la empresa configurada, `GET /auth/preferences` trae `companyColors` con sus dos hex; sin configurar,
   `companyColors: null`.
3. Un miembro sin `tenancy.settings.read` (cajero) también recibe `companyColors`.
4. `PUT` con `colorScheme 'company'` guarda y responde `companyColors`.
5. Tras la migración, una fila con `botanical` queda en `company` y una con `indigo` queda igual.

Prototipo: no, decisión del owner (ver Recorrido de la necesidad: «Esquema de color» de /profile).

Necesidad: https://trello.com/c/w9DBoWFQ

Evidencia: API

## 2. Diseño

Tres módulos, cada uno en su capa, sin referencias nuevas entre módulos:

- **Identity** cambia el valor por defecto del esquema y migra los datos guardados. No ve Tenancy, igual que hoy con el
  idioma.
- **Tenancy** publica los Colores de la empresa por el puerto de lectura que ya usa `/auth/preferences`
  (`ITenantDirectory.GetRegionalSettingsAsync`), sumando un campo con default a `TenantRegionalSettings`.
- **Api** (`AuthPreferenceEndpoints.ToResponseAsync`, la primera capa que ve Identity y Tenancy) arma `companyColors`
  con la misma lectura de la que ya sale `effectiveLanguage`: cero consultas nuevas por petición.

Términos (glosario vigente, sin términos nuevos): **Colores de la empresa** (`CompanyColors`), **Color de marca**
(`brandColor`), **Color de acción** (`actionColor`), **Empresa** (`Tenant`).

| Capa | Pieza | Término / nombre en código | Patrón del repo |
|---|---|---|---|
| `Modules.Identity.Domain` | Valor por defecto del esquema | `UserPreference.DefaultColorScheme = "company"` (antes `"botanical"`); su XML doc pasa a explicar que `company` es «heredar los Colores de la empresa» y que el catálogo sigue siendo del frontend | constante de dominio que usan `CreateDefault` y el inicializador de la propiedad |
| `Modules.Identity.Infrastructure` | Migración de datos | `MigrateBotanicalColorSchemeToCompany` (`migrationBuilder.Sql`), sin cambio de modelo | migración con SQL de datos generada con el factory de diseño, como `20261027175259_AddEmailVerifiedAt` (backfill) |
| `Modules.Tenancy.Application` | Puerto de lectura | `TenantRegionalSettings` suma `CompanyColors? CompanyColors = null` como último parámetro | campo con default en el record que lee `/auth/*` sin `tenancy.settings.read`, como `Language` y `AllowMemberWorkspaceCreation` («viaja acá por la misma razón: todo miembro lo necesita») |
| `Modules.Tenancy.Infrastructure` | Proyección | `TenantDirectory.GetRegionalSettingsAsync` proyecta `BrandColor`/`ActionColor` del agregado a `CompanyColors` (o `null` si no hay colores) | proyección `Select` de una sola consulta, como los demás campos del record |
| `Api` | Respuesta | `CompanyColorsResponse(string BrandColor, string ActionColor)`; `UserPreferenceResponse` suma `CompanyColorsResponse? CompanyColors` como último parámetro; `ToResponseAsync` lo llena desde `regional?.CompanyColors` | BFF: valor resuelto por el backend (`EffectiveLanguage`), el campo viaja siempre aunque sea `null` (`UserTablePreferenceResponse.Columns`) y el motivo va en el XML doc |

Reglas:

- **`company` no es un valor especial para el backend.** Sigue la regla de forma y nada más: el backend no decide qué se
  pinta. `companyColors` viaja **siempre**, sea cual sea el `colorScheme` guardado (también con `ocean`): así la pantalla
  de perfil puede mostrar la muestra de «Colores de la empresa» sin pedir otra cosa, y el cliente no tiene que saber
  cuándo pedirlo. Va en el XML doc de `UserPreferenceResponse`.
- **`companyColors: null`** cuando la empresa no configuró colores **o** cuando el tenant no tiene fila en Tenancy (el
  tenant del stub). Es el mismo `null` que ya da `GetRegionalSettingsAsync` para el idioma del tenant del stub.
- **Sin permiso extra:** la ruta sigue con `RequireAuthorization()` y el tenant del claim; un cajero (sin
  `tenancy.settings.read`) recibe los colores. No se toca `/settings` ni su política.
- **No cambia `/auth/me`** ni `POST /auth/session`: `SessionEstablisher` arma su respuesta campo por campo y no lee el
  campo nuevo del record.

Migración (decisión del owner P9; la regla dura «el `Up` nunca borra datos» de `CLAUDE.md` cuenta un `UPDATE` que pisa
un valor guardado, y este está **aprobado explícitamente** por el owner):

| | Detalle |
|---|---|
| Tabla | `identity.user_preferences` |
| Columna | `color_scheme` |
| `Up` | `UPDATE identity.user_preferences SET color_scheme = 'company' WHERE color_scheme = 'botanical';` |
| Qué se sobrescribe | sólo el valor `'botanical'` de esa columna, en todas las filas (todos los usuarios y tenants) que lo tengan; se pierde la distinción «guardó botanical», que según el owner nunca fue una elección. No toca `mode`, `message_sound`, `language` ni `updated_at` (no es un cambio de la persona), ni ninguna otra fila |
| Se conservan | `indigo`, `ocean`, `graphite` y cualquier otro valor bien formado |
| `Down` | `UPDATE identity.user_preferences SET color_scheme = 'botanical' WHERE color_scheme = 'company';` |

Por qué ese `Down` (no estaba fijado): un rollback vuelve a una versión cuyo catálogo no conoce `company` y cuyo
valor por defecto es `botanical`. Devolver `company` a `botanical` deja los datos dentro del catálogo de esa versión y
reproduce lo que veía la persona antes del despliegue (botánica), en vez de depender de que el cliente viejo degrade un
identificador desconocido. Lo que se pierde en el rollback es la distinción entre una fila migrada y alguien que eligió
`company` después del despliegue, que en la versión vieja no significa nada. La regla dura admite `UPDATE` en el
`Down`: sólo corre en un rollback manual. Alternativa descartada: `Down` vacío (dejaría `company` guardado en una
versión que no lo conoce y no se podría distinguir de un dato corrupto).

Despliegue: no hay cambio de esquema (sólo datos), así que es compatible con pods viejos durante el rollout: `company`
cumple la regla de forma que valida el código viejo. Límite conocido y aceptado: mientras un pod viejo atiende, quien no
tiene fila sigue recibiendo `botanical` de ese pod, y una fila que un pod viejo guarde con `botanical` después de la
migración se queda así (la persona la puede cambiar en su perfil). No requiere corte. El cierre de la rama lo informa al
owner como manda `CLAUDE.md` («Antes de cada merge con migraciones … se revisan todos los `Up` nuevos»).

Alternativas descartadas:

- **Camino corto: leer `brand_color`/`action_color` con SQL crudo desde el endpoint o desde Identity.** Salta el puerto
  `ITenantDirectory` y acopla Identity/Api a columnas de Tenancy (`sql-entre-modulos`); atajo «saltarse la abstracción».
- **Un método nuevo `ITenantDirectory.GetCompanyColorsAsync`.** Segunda consulta por petición y ~25 dobles de prueba que
  implementan `ITenantDirectory` a tocar sólo para que compilen; el record ya existe para «lo que todo miembro necesita
  del tenant» y tiene el precedente de `Language` y `AllowMemberWorkspaceCreation`.
- **Llamar a `GET /settings` o a un handler de Tenancy desde el endpoint.** Exige `tenancy.settings.read`, que el cajero
  no tiene (criterio 3).
- **Resolver `companyColors` dentro de Identity (`IUserPreferenceService`).** Identity no ve Tenancy (lo verifica
  `ArchitectureTests`); el idioma efectivo ya fijó que se resuelve en la capa que ve los dos.
- **Mandar `companyColors` sólo cuando `colorScheme == "company"`.** Obliga al cliente a pedirlo de otro lado para la
  vista previa del perfil y vuelve el campo condicional (regla BFF: viaja siempre).
- **Exponer el record de dominio `CompanyColors` en la respuesta.** Los contratos HTTP del repo son records `*Response`
  de la capa Api; un cambio en el dominio no debe mover el JSON.
- **Hacer el `UPDATE` al vuelo (leer `botanical` como `company` en el código).** Dejaría dos autoridades y un valor
  muerto en la base para siempre; el owner pidió migrar.

## 3. Código a imitar

| Pieza nueva o cambiada | Imitar |
|---|---|
| Constante `DefaultColorScheme` y su prueba | `src/Modules/Identity/Modules.Identity.Domain/UserPreference.cs` (la propia) y `tests/Modules/Identity/Modules.Identity.UnitTests/UserPreferenceTests.cs` (`CreateDefaultUsesBotanicalAndLight`) |
| Migración de datos | `src/Modules/Identity/Modules.Identity.Infrastructure/Persistence/Migrations/20261027175259_AddEmailVerifiedAt.cs` (SQL de datos en el `Up`) |
| Prueba de la migración | `tests/Modules/Identity/Modules.Identity.IntegrationTests/IdentityMigrationTests.cs` (`EmailVerifiedAtIsBackfilledFromTheFirstProviderLink`: `IMigrator` a la migración anterior, filas por SQL, migrar, afirmar) |
| Campo con default en `TenantRegionalSettings` | `Language` y `AllowMemberWorkspaceCreation` en `src/Modules/Tenancy/Modules.Tenancy.Application/ITenantDirectory.cs` |
| Proyección | `GetRegionalSettingsAsync` en `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenantDirectory.cs` |
| Prueba del puerto | `TheRegionalSettingsCarryThePolicy` en `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantSettingsApiTests.cs`, con `SaveColorsAsync` de `TenantSettingsSectionsApiTests.cs` |
| `CompanyColorsResponse` y el campo en la respuesta | `EffectiveLanguage` y `TableColumnResponse`/`UserTablePreferenceResponse` (campo que viaja aunque sea `null`) en `src/Api/AuthPreferenceEndpoints.cs` |
| Pruebas HTTP con evidencia | `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantSettingsSectionsApiTests.cs` (`HttpRequestMessage` + `ApiEvidence.WriteAsync`, cliente con `X-Permissions: tenancy.settings.read`) y los casos de `tests/Modules/Identity/Modules.Identity.IntegrationTests/UserPreferenceApiTests.cs` |
| Sembrar el tenant en la prueba de Identity | `SeedTenantAsync` de `TenantSettingsSectionsApiTests.cs` (`TenancyDbContext` + `Tenant.Create`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: el `Up` nunca borra ni pisa datos **salvo aprobación del owner** (aquí P9, declarada en
  § 2 con tabla, columna y alcance); el `Down` sí puede; TDD con RED y GREEN literales; no inventar; commits con
  `Session:` y `Co-Authored-By:`; comprobar la rama antes de commitear.
- `CLAUDE.md` § Convenciones del backend: BFF (valor resuelto por el backend, campo que viaja siempre, motivo en el XML
  doc del DTO); aislamiento de tenant (el tenant sale del claim, nunca de la ruta); ningún status armado a mano.
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición; `git diff --cached` sin mojibake;
  rutas absolutas del worktree y `git status --short` también en el checkout principal; `dotnet build` sin pipe.
- `.claude/rules/build-y-despliegue.md`: expand/contract (esta migración sólo cambia datos y el código viejo los acepta;
  se dice en el cierre); generar con
  `dotnet ef migrations add MigrateBotanicalColorSchemeToCompany --project src/Modules/Identity/Modules.Identity.Infrastructure --context IdentityDbContext -o Persistence/Migrations`.
- `.claude/rules/pruebas-y-entorno-local.md`: lo de dominio en unitarias, el host con Postgres sólo para HTTP, base o
  migración; las de migración usan `StartEmptyDatabaseAsync` y vuelven a la última versión si después llaman a la API;
  el stub concede sólo permisos de tenancy por defecto (el cajero se simula con `X-Permissions`); Tenancy usa el pool
  (`host.Factory()`), y una prueba no edita filas sembradas.
- `.claude/rules/tenancy-y-servicios.md`: el idioma efectivo se resuelve en un solo lugar
  (`SupportedLanguages.Effective`); los colores siguen el mismo camino (`ToResponseAsync`), sin armar la regla en otro.
- `.claude/rules/sql-entre-modulos.md`: no aplica si se sigue el diseño (nadie lee columnas de otro módulo por nombre);
  es el motivo de descartar el camino corto.
- `C:\Users\andre\.claude\plugins\cache\qcode-dev-ai\qcode-dev-ai\0.33.0\docs\atajos.md` y `docs\evidencia.md`.

## 5. Archivos

Crear:

- `src/Modules/Identity/Modules.Identity.Infrastructure/Persistence/Migrations/<timestamp>_MigrateBotanicalColorSchemeToCompany.cs`
  y su `.Designer.cs` — el `UPDATE` de § 2 en el `Up` y su inverso en el `Down`.

Modificar:

- `src/Modules/Identity/Modules.Identity.Domain/UserPreference.cs` — `DefaultColorScheme = "company"` y su XML doc.
- `src/Modules/Identity/Modules.Identity.Infrastructure/Persistence/Migrations/IdentityDbContextModelSnapshot.cs` — sólo
  si `dotnet ef` lo reescribe; no debe cambiar su contenido (no hay cambio de modelo).
- `src/Modules/Tenancy/Modules.Tenancy.Application/ITenantDirectory.cs` — `CompanyColors? CompanyColors = null` en
  `TenantRegionalSettings` y una línea en su XML doc.
- `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenantDirectory.cs` — proyecta los colores.
- `src/Api/AuthPreferenceEndpoints.cs` — `CompanyColorsResponse`, `CompanyColors` en `UserPreferenceResponse`,
  `ToResponseAsync` lo llena; XML doc de la clase y del response (por qué viaja siempre y por qué por aquí y no por
  `/settings`).
- `tests/Modules/Identity/Modules.Identity.UnitTests/UserPreferenceTests.cs` — el default es `company`.
- `tests/Modules/Identity/Modules.Identity.IntegrationTests/IdentityMigrationTests.cs` — la migración y su `Down`.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantSettingsSectionsApiTests.cs` — el puerto lleva los
  colores.
- `tests/Modules/Identity/Modules.Identity.IntegrationTests/UserPreferenceApiTests.cs` — default `company`,
  `companyColors` con y sin colores, cajero, `PUT company`, con evidencia.
- `README.md` § Configuración del tenant (junto al párrafo de `PUT .../settings/appearance`) — párrafo de la herencia:
  `colorScheme` por defecto `company`, `companyColors` en `GET`/`PUT /auth/preferences`, `null` sin colores, sin permiso
  extra, y la migración de `botanical`.

No se toca: `docs/estado.md` (se actualiza en `develop` al mergear), `docs/glosario.md` (sin términos nuevos),
`SessionEstablisher`, `/settings`, los dobles de `ITenantDirectory` (el parámetro nuevo tiene default), las pruebas que
usan `botanical` como un valor bien formado cualquiera (`UserPreferenceLanguageTests`, `ExportEmailLanguageTests`,
`InvalidBodyIsRejected`).

## 6. Pasos

Dos bloques, un implementador por bloque, un commit por tarea. RED por compilación se evidencia con la salida del
build; la integración corre filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`) con
`-e DOCKER_HOST=npipe://./pipe/kiri`. El implementador no corre el gate.

### Bloque 1 — Identity: valor por defecto y migración

**Tarea 1. `company` es el valor por defecto** — commit `feat(identity): default the color scheme to company colors`.

- RED (`UserPreferenceTests`, falla en ejecución): `CreateDefaultUsesBotanicalAndLight` pasa a
  `CreateDefaultUsesCompanyAndLight`: `UserPreference.CreateDefault(...)` → `ColorScheme == "company"`,
  `Mode == ThemeMode.Light`. Nueva `CompanyIsAWellFormedScheme`: `UserPreference.Create(..., "company", "light", ...)`
  → `ColorScheme == "company"` (protege que nadie lo agregue a un catálogo cerrado). `CreateNormalizesColorScheme` no se
  toca (sigue normalizando `"  Botanical "`).
- GREEN: `public const string DefaultColorScheme = "company";` y su XML doc (qué significa `company`, decisión del owner
  2026-12-12 en <https://trello.com/c/w9DBoWFQ>, el catálogo sigue en el frontend). Criterio 1 (dominio).

**Tarea 2. Migración `botanical` → `company`** — commit `feat(identity): migrate saved botanical color schemes to company`.

- RED (`IdentityMigrationTests`, falla en ejecución porque sin migración `botanical` se queda): constante
  `private const string BeforeCompanyColorScheme = "20261203004354_AddUserTablePreferences";` y:
  - `BotanicalColorSchemesBecomeCompanyAndTheOthersAreKept`: `MigrateAsync(BeforeCompanyColorScheme)`; insertar por SQL un
    usuario en `identity.users` (FK) y cinco filas de `identity.user_preferences` con tenants distintos:
    `botanical`/`Dark`/`message_sound false`/`language 'es-ES'`, `botanical`/`Light`, `indigo`, `ocean`, `graphite`, todas
    con un `updated_at` fijo; `MigrateAsync()`; afirmar que las dos `botanical` quedan `company` con su `mode`,
    `message_sound`, `language` y `updated_at` intactos, y que `indigo`, `ocean` y `graphite` quedan iguales. Criterio 5.
  - `RollingBackReturnsCompanyToBotanical`: tras el caso anterior (o sembrando `company` y `ocean` después de migrar),
    `MigrateAsync(BeforeCompanyColorScheme)` → `company` vuelve a `botanical` y `ocean` queda igual; al final
    `MigrateAsync()` para dejar la base en la última versión.
- GREEN: generar la migración con el comando de § 4; escribir el `Up` y el `Down` de § 2 con `migrationBuilder.Sql`.
  Comprobar que el `Up` sólo tiene ese `UPDATE` (ningún `AlterColumn`, `DropColumn` ni otro `Sql`) y que el snapshot no
  cambió de contenido.

Revisión del bloque 1 (una sola).

### Bloque 2 — Tenancy publica los colores y `/auth/preferences` los devuelve

**Tarea 3. El puerto lleva los Colores de la empresa** — commit `feat(tenancy): carry company colors in the regional settings port`.

- Firma: `TenantRegionalSettings(..., bool AllowMemberWorkspaceCreation = false, CompanyColors? CompanyColors = null)`.
  En `TenantDirectory`:
  `tenant.BrandColor != null && tenant.ActionColor != null ? new CompanyColors(tenant.BrandColor, tenant.ActionColor) : null`
  dentro de la misma proyección (o la forma equivalente que EF traduzca; ver § 8).
- RED (`TenantSettingsSectionsApiTests`, falla por compilación: la propiedad no existe):
  - `TheRegionalSettingsCarryTheCompanyColors`: `SeedTenantAsync`, `SaveColorsAsync(client, "#1A7F5A", "#FF6600")`,
    resolver `ITenantDirectory` del scope y `GetRegionalSettingsAsync` → `CompanyColors == new CompanyColors("#1A7F5A", "#FF6600")`.
  - `TheRegionalSettingsOfATenantWithoutColorsHaveNone`: tenant recién sembrado → `CompanyColors` `null`.
- GREEN: implementar. Los dobles de `ITenantDirectory` compilan sin cambios (default del parámetro).

**Tarea 4. `companyColors` en `/auth/preferences`** — commit `feat(api): return company colors in /auth/preferences`.

- Firmas:
  - `public sealed record CompanyColorsResponse(string BrandColor, string ActionColor);`
  - `public sealed record UserPreferenceResponse(string ColorScheme, string Mode, bool MessageSound, string? Language, string EffectiveLanguage, CompanyColorsResponse? CompanyColors);`
    con XML doc: viaja siempre (también `null`, que es «la empresa no configuró colores» o el tenant no tiene fila), con
    cualquier `colorScheme`; se resuelve aquí porque un cajero no tiene `tenancy.settings.read` y no puede leer
    `/settings`.
  - `ToResponseAsync`: `regional?.CompanyColors is { } colors ? new CompanyColorsResponse(colors.BrandColor, colors.ActionColor) : null`.
- Ayudantes de prueba en `UserPreferenceApiTests`: `SeedTenantAsync(QepApiFactory factory)` que inserta en
  `TenancyDbContext` un `Tenant.Create(new TenantId(Guid.Parse(TenantId)), …)` con el `TenantId` del stub de la clase
  (calco de `TenantSettingsSectionsApiTests.SeedTenantAsync`), y `SaveCompanyColorsAsync(client, brand, action)` que lee
  `sectionETags.appearance` de `GET /api/v1/tenants/{TenantId}/settings` y hace el `PUT .../settings/appearance` real con
  el stub por defecto (que trae los permisos de tenancy). Datos de seed: el `SubjectId`/`TenantId` fijos de la clase y
  los colores `#1A7F5A`/`#FF6600`.
- RED (fallan por la propiedad ausente o por `botanical`). Cada prueba con evidencia arma su `HttpRequestMessage`
  (`JsonContent.Create(body)` en el `PUT`) y llama `ApiEvidence.WriteAsync(<archivo>, request, body, response)`, que deja
  `TestResults/evidencia/<archivo>` en la raíz del worktree con el contrato `{ prueba, peticion, respuesta }` de
  `evidencia.md` y sin las cabeceras del stub:

| Prueba | Qué afirma | Criterio | Evidencia |
|---|---|---|---|
| `GetReturnsTheDefaultForSomeoneWhoNeverChose` (existe; cambia el valor esperado y suma evidencia) | usuario sin fila, tenant sembrado sin colores → 200, `colorScheme` `"company"`, `mode` `"light"` | 1 | `Preferences_get_sin_preferencia_devuelve_company.json` |
| `ACompanyWithColorsSendsThemInThePreferences` | tenant con colores guardados por `PUT /appearance` → `companyColors` `{ brandColor: "#1A7F5A", actionColor: "#FF6600" }` | 2 | `Preferences_get_empresa_con_colores_devuelve_companyColors.json` |
| `ACompanyWithoutColorsSendsNull` | tenant sembrado sin colores → la propiedad `companyColors` existe y es `JsonValueKind.Null` | 2 | `Preferences_get_empresa_sin_colores_devuelve_null.json` |
| `AMemberWithoutSettingsReadAlsoGetsTheCompanyColors` | colores guardados con el cliente por defecto; un cliente con `X-Permissions: pos.sale.read,pos.sale.create` recibe 403 en `GET /api/v1/tenants/{TenantId}/settings` (prueba que es un cajero de verdad) y 200 con `companyColors` `#1A7F5A`/`#FF6600` en `GET /auth/preferences` | 3 | `Preferences_get_cajero_sin_settings_read_recibe_companyColors.json` |
| `PutWithCompanySavesItAndReturnsTheCompanyColors` | tenant con colores; `PUT { colorScheme: "ocean" }` y luego `PUT { colorScheme: "company" }` → 200 con `colorScheme` `"company"` y `companyColors` con los dos hex; un `GET` posterior devuelve `company` | 4 | `Preferences_put_company_devuelve_companyColors.json` |
| `CompanyColorsTravelWhateverTheSavedScheme` | tenant con colores y `PUT { colorScheme: "ocean" }` → la respuesta del `PUT` trae `colorScheme` `"ocean"` y `companyColors` con los dos hex | regla «viaja siempre» | — |

  Las demás pruebas de la clase no cambian: sus records ignoran la propiedad nueva, y su tenant del stub sin fila sigue
  dando `companyColors: null`.
- GREEN: implementar. Correr filtrado por `FullyQualifiedName~UserPreferenceApiTests` y, al final del bloque, la clase
  completa una vez. Confirmar que los cinco `.json` de la tabla quedaron en `TestResults/evidencia/` de la raíz del
  worktree.

**Tarea 5. Documentación** — commit `docs: document company colors inheritance in /auth/preferences`.

- `README.md`: un párrafo después del de `PUT .../settings/appearance`: `GET`/`PUT /auth/preferences` traen
  `companyColors: { brandColor, actionColor } | null` resuelto desde la empresa, para todo miembro y sin permiso extra;
  `colorScheme` vale `company` por defecto (sigue validando forma, no catálogo); `null` = la empresa no configuró
  colores; la migración `MigrateBotanicalColorSchemeToCompany` pasó `botanical` a `company`. Enlace a este spec.
- Sin prueba: es documentación. `git diff --cached` sin mojibake.

Revisión del bloque 2 (una sola). La revisión fuerte de toda la rama y el gate (`.\scripts\test-feature.ps1`) los corre
la sesión que cierra la rama.

Cobertura de criterios: 1 → T1 + T4 `GetReturnsTheDefaultForSomeoneWhoNeverChose`; 2 → T3 + T4
`ACompanyWithColorsSendsThemInThePreferences` y `ACompanyWithoutColorsSendsNull`; 3 → T4
`AMemberWithoutSettingsReadAlsoGetsTheCompanyColors`; 4 → T4 `PutWithCompanySavesItAndReturnsTheCompanyColors`; 5 →
T2 `BotanicalColorSchemesBecomeCompanyAndTheOthersAreKept`.

## 7. Atajos prohibidos

- Evidencia tomada a mano (un `curl`, un `.json` escrito por el agente): sólo la que dejan las pruebas.
- Datos reales en una captura o un `.json`: sólo datos de seed.
- Leer `tenancy.tenants` con SQL crudo o con `TenancyDbContext` desde `Api` o Identity: los colores llegan por
  `ITenantDirectory`.
- Un método nuevo en `ITenantDirectory` o una segunda consulta en `ToResponseAsync` para los colores.
- Pedir `tenancy.settings.read` (o cualquier permiso) en `/auth/preferences`, o leer `/settings` por dentro.
- Un `UPDATE` más ancho que `WHERE color_scheme = 'botanical'` en el `Up`, tocar `updated_at` u otras columnas, o
  cualquier `DELETE`/`ALTER` en esa migración.
- Validar `colorScheme` contra un catálogo (`company`, `indigo`…) en el backend.
- Exponer el record de dominio `CompanyColors` directo en el JSON, u omitir `companyColors` cuando es `null` o cuando el
  esquema no es `company`.
- Sembrar los colores escribiendo `brand_color`/`action_color` por SQL en la prueba HTTP: se guardan por
  `PUT /settings/appearance`.
- Simular `ITenantDirectory` o `IUserPreferenceService` en las pruebas HTTP: corren contra el host y la base reales,
  como las vecinas.
- Afirmar el cajero sin comprobar que de verdad no puede leer `/settings` (la prueba quedaría verde por el motivo
  equivocado).

## 8. Lo que queda al criterio del implementador

- La forma exacta de la proyección de `CompanyColors` en `TenantDirectory` (condicional en el `Select`, o leer los dos
  `string?` y armar el valor tras `SingleOrDefaultAsync`), mientras sea una sola consulta.
- Si `CompanyColorsResponse` se arma con un `From(CompanyColors?)` estático o en línea.
- El texto de los XML doc y de los comentarios (tuteo, sin voseo).
- Si la prueba del `Down` es un caso aparte o la continuación del de `Up`, mientras afirme los dos sentidos y termine en
  la última migración.
- Los `tenant_id` de las filas sembradas en la prueba de migración (Guid nuevos o fijos).
- El timestamp del nombre de la migración (lo pone `dotnet ef`).
