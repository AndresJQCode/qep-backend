# Colores personalizados en `/auth/preferences` (rebanada 3 de 3)

Tarjeta: `[backend] Colores personalizados en /auth/preferences (custom + customColors)`
(<https://trello.com/c/edw872Qx>). Rama `feature/custom-colors-preferences`, desde `develop` `b14ca1e8e` (con las
rebanadas 1 y 2 ya mergeadas). Habilita <https://trello.com/c/gBgkgy9b>.

## 1. Qué y por qué

Copia literal del pedido (tarjeta):

> Qué y por qué. Que cada persona pueda guardar sus Colores personalizados (sus propios color de marca y color de
> acción) en lugar de los Colores de la empresa. Necesidad: https://trello.com/c/w9DBoWFQ. Rebanada 3 de 3.

Contrato aprobado por el owner (2026-12-12, <https://trello.com/c/w9DBoWFQ>), copia de la tarjeta:

- Rutas: `GET`/`PUT /api/v1/auth/preferences` (todo miembro) — ya existe, cambia: `colorScheme` acepta `custom`; cuerpo
  y respuesta suman `customColors`.
- Campos: `customColors: { brandColor: string, actionColor: string } | null` — `#RRGGBB`. `null` = nunca guardó
  personalizados. Ausente en el `PUT` = conserva lo guardado (regla «campo ausente conserva»). Se conservan aunque la
  persona pase a otra paleta, para poder volver. `colorScheme: 'custom'` exige `customColors` en el mismo `PUT` o ya
  guardados.
- Errores: 422 `identity.preference.custom_colors.invalid` (algún hex inválido o falta uno de los dos); 422
  `identity.preference.custom_colors.required` (`custom` sin colores enviados ni guardados).
- Lo que no cambia: `company` y `companyColors` de la rebanada 2, `mode`, `messageSound`, `language`,
  `identity.preference.scheme.invalid`.

Criterios de aceptación:

1. `PUT { colorScheme: 'custom', customColors: {…} }` guarda y `GET` los devuelve.
2. `PUT { colorScheme: 'company' }` deja `customColors` guardados; un `PUT { colorScheme: 'custom' }` sin
   `customColors` vuelve a usarlos.
3. `custom` sin colores enviados ni guardados responde 422 `identity.preference.custom_colors.required`.
4. Un hex inválido responde 422 `identity.preference.custom_colors.invalid`.
5. Un usuario sin personalizados recibe `customColors: null`.

Prototipo: no, decisión del owner (ver Recorrido de la necesidad: «Personalizados» de /profile).

Necesidad: https://trello.com/c/w9DBoWFQ

Evidencia: API

## 2. Diseño

Todo vive en Identity y en la capa Api; Tenancy no cambia. Los Colores personalizados son de la persona en un tenant,
igual que el resto de `UserPreference` (identidad `(UserId, TenantId)`).

Términos: **Colores personalizados** (`customColors`, nuevo), **Color de marca** (`brandColor`), **Color de acción**
(`actionColor`), **Colores de la empresa** (`CompanyColors`).

| Capa | Pieza | Término / nombre en código | Patrón del repo |
|---|---|---|---|
| `Modules.Identity.Domain` | Valor | `CustomColors(string BrandColor, string ActionColor)` con `static CustomColors From(string? brandColor, string? actionColor)`: normaliza con `HexColor.TryNormalize` (mayúsculas) y lanza `IdentityDomainException("identity.preference.custom_colors.invalid", …)` si falta uno o alguno no tiene la forma | `CompanyColors.From` de Tenancy (record + `From` que valida), sin referenciar Tenancy |
| `Modules.Identity.Domain` | Agregado | `UserPreference.CustomColorScheme = "custom"`; propiedad `CustomColors? CustomColors`; `Create` y `Change` reciben `CustomColors? customColors` (no opcional en `Change`, como `language`) y, si el esquema normalizado es `custom` y `customColors` es `null`, lanzan `identity.preference.custom_colors.required` antes de tocar nada | validación dentro de `Create`/`Change`, antes de asignar |
| `Modules.Identity.Infrastructure` | Persistencia | columnas `custom_brand_color` y `custom_action_color`, `varchar(7)`, nulas, mapeadas como owned/complex de `CustomColors` (o dos propiedades privadas; ver § 8). Migración aditiva `AddUserCustomColors` | `HasMaxLength` como `language`; migración con `dotnet ef` |
| `Modules.Identity.Application` | Servicio | `IUserPreferenceService.SaveAsync` suma `string? customBrandColor, string? customActionColor` (o un `CustomColorsInput?`; ver § 8); `UserPreferenceDto` suma `CustomColorsDto? CustomColors` como último parámetro | regla «campo ausente conserva» de `SaveAsync` |
| `Api` | Contrato | `UserPreferenceRequest` suma `CustomColorsRequest? CustomColors = null` (`string? BrandColor, string? ActionColor`); `UserPreferenceResponse` suma `CustomColorsResponse? CustomColors` como último parámetro; `ToResponseAsync` lo copia del DTO | records `*Request`/`*Response` de la capa Api, campo que viaja aunque sea `null` (`CompanyColors`) |

Reglas:

- **Campo ausente conserva.** `customColors` ausente (o `null` en el JSON: el binding no los distingue) conserva lo
  guardado. No hay forma de borrar los Colores personalizados: el contrato no la pide y se conservan para poder volver.
- **Se valida lo que llega, aunque el esquema no sea `custom`.** Un `PUT { colorScheme: 'ocean', customColors: {…} }`
  guarda los colores y deja `ocean`: la persona puede preparar sus colores sin cambiar de paleta. Un `PUT` sólo con
  `customColors` es válido (cuenta para `identity.preference.empty`).
- **Orden de los errores:** primero la forma de lo que llega (`scheme.invalid`, `mode.invalid`, `language.invalid`,
  `custom_colors.invalid`), después la regla entre campos (`custom_colors.required`). Así el código dice qué corregir.
- **`custom_colors.invalid`** cubre: `brandColor` o `actionColor` ausente, vacío o sin la forma `#RRGGBB`. Sin mapa
  `errors` (el `IdentityDomainException` de hoy no lo lleva y `/auth/preferences` no tiene validador); el frontend mapea
  por código, como con `scheme.invalid`.
- **`customColors` viaja siempre** en `GET` y en la respuesta del `PUT`, también `null` y con cualquier `colorScheme`
  (regla BFF, igual que `companyColors`): la muestra de «Personalizados» en `/profile` se dibuja sin otra petición. Va en
  el XML doc de `UserPreferenceResponse`.
- **`custom` es el único esquema con significado para el backend**, porque el contrato le pone una regla. Los demás
  siguen validando sólo forma.
- **`/auth/me` y `POST /auth/session` no cambian.**

Migración `AddUserCustomColors`: **aditiva** (dos `AddColumn` nulas, sin default ni backfill). El `Up` no borra ni
pisa nada; el `Down` hace los dos `DropColumn` (permitido). Pods viejos durante el rollout: no conocen las columnas y
las ignoran; un `PUT` de un pod viejo no las toca (EF sólo actualiza lo que cambió), así que lo guardado se conserva.

Alternativas descartadas:

- **Guardar los colores en `color_scheme` (`custom:#RRGGBB:#RRGGBB`).** Rompe la regla de forma y mezcla dos datos en
  una columna.
- **Reutilizar `CompanyColors` de Tenancy.** Identity no referencia Tenancy (`ArchitectureTests`) y son términos
  distintos del glosario.
- **Validar con FluentValidation y mapa `errors`.** Los códigos del contrato son de dominio y la ruta no tiene
  validador; meter uno sólo para este campo cambia la forma del 422 de los demás.
- **Borrar los colores al pasar a otra paleta.** El contrato pide conservarlos.
- **Permitir `customColors: null` explícito para borrar.** El contrato no lo pide y el binding no lo distingue de
  ausente.

## 3. Código a imitar

| Pieza nueva o cambiada | Imitar |
|---|---|
| `CustomColors` y su prueba | `src/Modules/Tenancy/Modules.Tenancy.Domain/CompanyColors.cs` y `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/CompanyColorsTests.cs` |
| Regla en `Create`/`Change` y sus pruebas | `src/Modules/Identity/Modules.Identity.Domain/UserPreference.cs` (`NormalizeLanguage`) y `tests/Modules/Identity/Modules.Identity.UnitTests/UserPreferenceTests.cs` |
| Columnas nulas | `language` en `IdentityDbContext` (`HasMaxLength`) |
| `SaveAsync` con campo que conserva | `language` en `UserPreferenceService.SaveAsync` |
| Campo en request/response | `Language` en `UserPreferenceRequest` y `CompanyColorsResponse` en `src/Api/AuthPreferenceEndpoints.cs` |
| Pruebas HTTP con evidencia | `tests/Modules/Identity/Modules.Identity.IntegrationTests/UserPreferenceApiTests.cs` (`PutWithCompanySavesItAndReturnsTheCompanyColors`, `ApiEvidence.WriteAsync`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: el `Up` nunca borra datos (aquí sólo `AddColumn`); TDD con RED y GREEN literales; no
  inventar; commits con `Session:` y `Co-Authored-By:`; comprobar la rama antes de commitear.
- `CLAUDE.md` § Convenciones del backend: BFF (campo que viaja siempre, motivo en el XML doc); el tenant sale del claim;
  ningún status armado a mano (el 422 sale de `IdentityDomainException` por `ApiExceptionHandler`).
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición; `git diff --cached` sin mojibake;
  rutas absolutas del worktree; `dotnet build` sin pipe.
- `.claude/rules/build-y-despliegue.md`: expand/contract (migración aditiva); generar con
  `dotnet ef migrations add AddUserCustomColors --project src/Modules/Identity/Modules.Identity.Infrastructure --context IdentityDbContext -o Persistence/Migrations`.
- `.claude/rules/pruebas-y-entorno-local.md`: lo de dominio en unitarias, el host con Postgres sólo para HTTP.
- `C:\Users\andre\.claude\plugins\cache\qcode-dev-ai\qcode-dev-ai\0.33.0\docs\atajos.md` y `docs\evidencia.md`.

## 5. Archivos

Crear:

- `src/Modules/Identity/Modules.Identity.Domain/CustomColors.cs`.
- `src/Modules/Identity/Modules.Identity.Infrastructure/Persistence/Migrations/<timestamp>_AddUserCustomColors.cs` y su
  `.Designer.cs`.
- `tests/Modules/Identity/Modules.Identity.UnitTests/CustomColorsTests.cs`.

Modificar:

- `src/Modules/Identity/Modules.Identity.Domain/UserPreference.cs` — `CustomColorScheme`, `CustomColors`, regla en
  `Create`/`Change`.
- `src/Modules/Identity/Modules.Identity.Infrastructure/Persistence/IdentityDbContext.cs` — las dos columnas.
- `src/Modules/Identity/Modules.Identity.Infrastructure/Persistence/Migrations/IdentityDbContextModelSnapshot.cs` — lo
  reescribe `dotnet ef`.
- `src/Modules/Identity/Modules.Identity.Application/IUserPreferenceService.cs` — firma de `SaveAsync`,
  `UserPreferenceDto`, `CustomColorsDto`, XML doc con los dos códigos nuevos.
- `src/Modules/Identity/Modules.Identity.Infrastructure/Persistence/UserPreferenceService.cs` — conserva, valida y
  guarda.
- `src/Api/AuthPreferenceEndpoints.cs` — `CustomColorsRequest`, `CustomColorsResponse`, los campos y su XML doc.
- Otros llamadores de `UserPreference.Create`/`Change` o de `IUserPreferenceService.SaveAsync` que dejen de compilar
  (sólo para pasar el argumento nuevo; ninguno cambia de comportamiento).
- `tests/Modules/Identity/Modules.Identity.UnitTests/UserPreferenceTests.cs` — la regla `custom`.
- `tests/Modules/Identity/Modules.Identity.IntegrationTests/UserPreferenceApiTests.cs` — los cinco criterios, con
  evidencia.
- `README.md` § Configuración del tenant (junto al párrafo de la herencia de la rebanada 2) — párrafo de los Colores
  personalizados.

No se toca: `docs/estado.md` y `docs/glosario.md` (se actualizan al cerrar la rama), Tenancy, `SessionEstablisher`.

## 6. Pasos

Dos bloques, un implementador por bloque, un commit por tarea. RED por compilación se evidencia con la salida del
build; la integración corre filtrada por nombre con `-e DOCKER_HOST=npipe://./pipe/kiri`. El implementador no corre el
gate.

### Bloque 1 — Identity: dominio, persistencia y servicio

**Tarea 1. `CustomColors` y la regla `custom`** — commit `feat(identity): add custom colors to the user preference`.

- RED (unitarias, falla por compilación):
  - `CustomColorsTests`: `From("#1a7f5a", "#ff6600")` → `CustomColors("#1A7F5A", "#FF6600")`; `From` con un `null`,
    con `""`, con `"1A7F5A"`, con `"#12345"` o con `"#GGGGGG"` en cualquiera de los dos → `IdentityDomainException` con
    `Code == "identity.preference.custom_colors.invalid"`.
  - `UserPreferenceTests`: `Create(..., "custom", ..., customColors: valor)` guarda los colores;
    `Create(..., "custom", ..., customColors: null)` → `identity.preference.custom_colors.required`;
    `Change` a `"ocean"` con los colores guardados los conserva si se le pasan; `Change("custom", …, null)` → `required`
    y la preferencia queda intacta; `Create(..., "  Custom ", …, valor)` normaliza a `custom`.
- GREEN: `CustomColors`, `CustomColorScheme`, propiedad y regla en `Create`/`Change`; ajustar los llamadores para que
  compilen.

**Tarea 2. Columnas, migración y servicio** — commit `feat(identity): store custom colors in user preferences`.

- `IdentityDbContext`: `custom_brand_color` y `custom_action_color`, `varchar(7)`, nulas. Migración
  `AddUserCustomColors` con el comando de § 4; comprobar que el `Up` sólo trae los dos `AddColumn` y el `Down` los dos
  `DropColumn`.
- `SaveAsync`: `customColors` ausente conserva `current.CustomColors`; presente → `CustomColors.From(...)` (lanza
  `invalid`); el chequeo de vacío cuenta `customColors`; `Create`/`Change` reciben el efectivo. `UserPreferenceDto` y
  `ToDto` llevan `CustomColorsDto?`.
- RED: las pruebas HTTP de la tarea 3 cubren este camino; aquí el RED es el build de la firma nueva.
- GREEN: implementar.

Revisión del bloque 1 (una sola).

### Bloque 2 — `/auth/preferences` y documentación

**Tarea 3. `customColors` en `/auth/preferences`** — commit `feat(api): accept and return custom colors in /auth/preferences`.

- Firmas:
  - `public sealed record CustomColorsRequest(string? BrandColor, string? ActionColor);`
  - `UserPreferenceRequest(string? ColorScheme, string? Mode, bool? MessageSound, string? Language = null, CustomColorsRequest? CustomColors = null)`.
  - `public sealed record CustomColorsResponse(string BrandColor, string ActionColor);`
  - `UserPreferenceResponse(..., CompanyColorsResponse? CompanyColors, CustomColorsResponse? CustomColors)`, XML doc:
    viaja siempre, `null` = nunca guardó personalizados, se conservan con cualquier esquema.
- RED (`UserPreferenceApiTests`, fallan por la propiedad ausente o por el 422 que no llega). Cada prueba con evidencia
  usa `HttpRequestMessage` y `ApiEvidence.WriteAsync`, con datos de seed (`SubjectId`/`TenantId` de la clase, colores
  `#1A7F5A`/`#FF6600` y `#123ABC`/`#ABC123`):

| Prueba | Qué afirma | Criterio | Evidencia |
|---|---|---|---|
| `PutWithCustomColorsSavesThemAndGetReturnsThem` | `PUT { colorScheme: "custom", customColors: { brandColor: "#123abc", actionColor: "#abc123" } }` → 200 con `colorScheme` `"custom"` y `customColors` en mayúsculas; `GET` posterior → lo mismo | 1 | `Preferences_put_custom_guarda_customColors.json` |
| `SwitchingAwayKeepsTheCustomColorsAndCustomUsesThemAgain` | tras guardar personalizados, `PUT { colorScheme: "company" }` → `customColors` siguen; `PUT { colorScheme: "custom" }` sin `customColors` → 200 con `custom` y los mismos colores | 2 | `Preferences_put_custom_sin_colores_reusa_los_guardados.json` |
| `CustomWithoutColorsSentOrSavedIsRejected` | usuario sin personalizados, `PUT { colorScheme: "custom" }` → 422 `identity.preference.custom_colors.required`; un `GET` posterior no cambió el esquema | 3 | `Preferences_put_custom_sin_colores_devuelve_422.json` |
| `AnInvalidCustomColorIsRejected` | `PUT { colorScheme: "custom", customColors: { brandColor: "#12345", actionColor: "#ABC123" } }` → 422 `identity.preference.custom_colors.invalid`; también con `actionColor` ausente | 4 | `Preferences_put_customColors_invalido_devuelve_422.json` |
| `SomeoneWithoutCustomColorsGetsNull` | usuario sin fila → la propiedad `customColors` existe y es `JsonValueKind.Null` | 5 | `Preferences_get_sin_personalizados_devuelve_null.json` |
| `CustomColorsCanBeSavedWithoutSwitchingScheme` | `PUT { colorScheme: "ocean", customColors: {…} }` → 200 con `ocean` y los colores | regla «se valida lo que llega» | — |

- GREEN: implementar. Correr filtrado por `FullyQualifiedName~UserPreferenceApiTests` y, al final del bloque, la clase
  completa una vez. Confirmar los cinco `.json` en `TestResults/evidencia/` de la raíz del worktree.

**Tarea 4. Documentación** — commit `docs: document custom colors in /auth/preferences`.

- `README.md`: un párrafo después del de la herencia: `colorScheme: custom` y `customColors` en `GET`/`PUT
  /auth/preferences`, `null` sin personalizados, ausente conserva, se conservan con cualquier esquema, los dos 422
  nuevos y la migración aditiva `AddUserCustomColors`. Enlace a este spec.

Revisión del bloque 2 (una sola). La revisión fuerte y el gate los corre la sesión que cierra la rama.

Cobertura: 1 → T3 `PutWithCustomColorsSavesThemAndGetReturnsThem`; 2 → T3
`SwitchingAwayKeepsTheCustomColorsAndCustomUsesThemAgain`; 3 → T1 + T3 `CustomWithoutColorsSentOrSavedIsRejected`;
4 → T1 + T3 `AnInvalidCustomColorIsRejected`; 5 → T3 `SomeoneWithoutCustomColorsGetsNull`.

## 7. Atajos prohibidos

- Evidencia tomada a mano o con datos reales: sólo la que dejan las pruebas, con datos de seed.
- Un `Up` con algo más que los dos `AddColumn` (default, backfill, `UPDATE`, `DROP`).
- Validar la regla `custom` sólo en el servicio o en el endpoint: va en el dominio (`Create`/`Change`).
- Validar `colorScheme` contra un catálogo cerrado (sólo `custom` tiene regla).
- Borrar o poner en `null` los Colores personalizados al cambiar de esquema.
- Omitir `customColors` cuando es `null` o cuando el esquema no es `custom`; exponer el record de dominio en el JSON.
- Referenciar Tenancy desde Identity o reutilizar `CompanyColors`.
- Armar el 422 a mano en el endpoint.
- Simular `IUserPreferenceService` en las pruebas HTTP.

## 8. Lo que queda al criterio del implementador

- El mapeo de `CustomColors` en EF (`ComplexProperty`, `OwnsOne` nullable o dos propiedades privadas con un getter que
  arma el valor), mientras las columnas sean las de § 2 y un usuario sin colores lea `null`.
- La forma del parámetro nuevo de `SaveAsync` (dos `string?` más un indicador de presencia, o un `CustomColorsInput?`),
  mientras ausente conserve.
- El texto de los XML doc y comentarios (tuteo, sin voseo).
- El timestamp de la migración (lo pone `dotnet ef`).
