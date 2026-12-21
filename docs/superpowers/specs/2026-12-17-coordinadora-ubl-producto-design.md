# Coordinadora: la configuración rechaza `ubl 0` con código de producto distinto de cero

- Tarjeta: 534 (Trello, Lulo CRM), viene de <https://trello.com/c/OW8ROKHy>.
- Rama: `feature/coordinadora-ubl-producto`, cortada de `develop` en `3ba85d1fd`.
- Fecha: 2026-12-17.

## 1. Qué y por qué

### Petición literal de la tarjeta

> 534 - [backend] Coordinadora: la configuración rechaza ubl 0 con código de producto distinto de cero
>
> Qué y por qué: con la guía real contra Coordinadora (2026-12-17, tenant QCode) el servidor rechazó `Guias.generarGuia` con «Exception: Error, El codigo de producto para la ubl cero debe de ser cero.» (guía Rejected, errorCode "-1"). El armador manda `ubl` = `PackagingType` (por defecto 0, automática) y `codigo_producto` = `ProductCode` tal como los guarda la configuración (`CoordinadoraGuideBuilder.cs` ~l.171 y ~l.218), sin comprobar la combinación, y el tenant la guardó mal. El owner confirmó que su cuenta usa `ubl 0`. Necesidad: ninguna. Viene de https://trello.com/c/OW8ROKHy.
>
> Contrato (validación; sin ruta ni campo nuevo):
> - `PUT` de la configuración de la conexión (`UpdateCoordinadoraSettings`): con `packagingType = 0` y `productCode` presente y distinto de `0`, responde 422 `validation.failed` con el mapa `errors` en el campo `productCode`. Con `packagingType = 1` no se restringe nada. Sin `productCode`, igual que hoy (la configuración queda incompleta).
> - El armador no cambia el valor guardado: no fuerza `codigo_producto = 0`; sólo la configuración impide guardar la combinación.
> - No cambian: rutas, DTO, estados y demás códigos.
>
> Requisitos:
> - Validador de FluentValidation en `UpdateCoordinadoraSettings` (el dominio ya da el código con DomainException; el validador da el campo, como pide el CLAUDE.md) y la misma comprobación en `CoordinadoraSettings` (dominio) con su código de error propio.
> - Prueba primero (RED): configuración con packagingType 0 y productCode "58" → 422 con errors.productCode; con "0" → 200.
> - Una configuración ya guardada con la combinación mala no se migra ni se borra: al leerla sigue igual y el armador manda lo guardado; sólo el siguiente PUT la rechaza (un `Up` nunca borra datos; esta tarjeta no lleva migración).
> - Documentar la regla en `.claude/rules/coordinadora.md` con el motivo y la fecha (2026-12-17).
>
> Decisiones pendientes del owner: ninguna.

### Criterio de «presente» y de «cero»

- **`productCode` presente** = no nulo y no en blanco tras recortar. Es el mismo criterio de `CoordinadoraSettings.Text`
  (`CoordinadoraSettings.cs` l.182-191), que guarda `null` para un texto vacío o en blanco. Ausente no se restringe: la
  configuración queda incompleta (`sender_incomplete` en `MissingForShipping`), igual que hoy.
- **«Es cero»** = el texto recortado es exactamente `"0"` (comparación ordinal). `" 0 "` vale (se guarda `"0"`).
  **`"00"`, `"000"` y similares no valen.** Motivo, sin inventar lo que Coordinadora acepta: el armador manda
  `codigo_producto` por `NumberOrText` (`CoordinadoraGuideBuilder.cs` l.193-194), que convertiría `"00"` en el número `0`,
  pero la cotización manda `producto` como el texto guardado tal cual (`QuoteBody`, l.206), y no hay evidencia (spec
  2026-12-17 de JSON-RPC, pruebas de Postman) de que el cotizador acepte `"00"`. Lo único verificado es el mensaje de
  Coordinadora («debe de ser cero») y que el valor `"0"` que usan el harness (`CoordinadoraShipmentWorld.SettingsBody`) y
  `CoordinadoraSettingsTests.CompleteInput` funciona. Exigir `"0"` exacto le cuesta al usuario escribir un carácter menos;
  aceptar `"00"` podría guardar algo que la cotización manda mal.

### Criterios de aceptación

- **CA-1.** `PUT …/coordinadora/connections/{connectionId}/settings` con `packagingType = 0` y `productCode = "58"` responde
  **422**, `code = "validation.failed"`, y el mapa `errors` trae la clave `productCode` (y ninguna otra para ese cuerpo). La
  configuración no cambia: la versión sigue igual.
- **CA-2.** El mismo `PUT` con `packagingType = 0` y `productCode = "0"` (también `" 0 "`) responde **200** y guarda `"0"`.
- **CA-3.** Con `packagingType = 1` (mercancía) cualquier `productCode` válido de largo se guarda (p. ej. `"58"` → 200).
- **CA-4.** Sin `productCode` (nulo, vacío o en blanco) y `packagingType = 0` el `PUT` responde 200 como hoy, y `readiness`
  sigue reportando `sender_incomplete`.
- **CA-5.** El dominio (`CoordinadoraSettings.Update`) rechaza la misma combinación con `CoordinadoraDomainException` y un
  código propio, `coordinadora.settings.product_code_must_be_zero`, sin subir `Version`. Si el validador se salta, el
  mapeo central lo devuelve como 422 con ese código.
- **CA-6.** Una configuración **ya guardada** con `packaging_type = 0` y `product_code = '58'` no se migra ni se borra: el
  `GET` la devuelve tal cual (200, `productCode = "58"`), el armador manda `codigo_producto = 58` y `ubl = "0"` como hoy, y
  el siguiente `PUT` con esa combinación responde 422 (CA-1).
- **CA-7.** El armador (`CoordinadoraGuideBuilder`) no cambia: no fuerza `codigo_producto = 0` ni lee `PackagingType` para
  decidir el producto.
- **CA-8.** La regla queda en `.claude/rules/coordinadora.md`, con el motivo (rechazo real de Coordinadora del 2026-12-17) y
  la fecha.
- **CA-9.** No cambian rutas, DTO (`CoordinadoraSettingsDto`), estados, columnas ni los demás códigos. No hay migración.

Prototipo: ninguno

Necesidad: ninguna

Evidencia: API

(El contrato del `PUT` gana un caso 422 nuevo: «crea o cambia un endpoint o su contrato», `docs/evidencia.md` del plugin.
Los archivos se nombran en § Pasos y los deja `ApiEvidence.WriteAsync` de `tests/Shared/ApiEvidence.cs`.)

## 2. Diseño

Módulo **Coordinadora**. En el glosario (`docs/glosario.md`) no hay término para esta pieza; se usan los nombres del código
y del spec 2026-11-21: «configuración de la conexión» = `CoordinadoraSettings`, «tipo de empaque» = `PackagingType`
(`ubl`, `PackagingAutomatic = 0`, `PackagingGoods = 1`), «código de producto» = `ProductCode` (`codigo_producto` /
`producto`), «armador» = `CoordinadoraGuideBuilder`.

| Pieza | Capa | Patrón | Nombre en el código |
| --- | --- | --- | --- |
| Regla de la combinación | Domain | método estático puro del agregado, compartido con el validador | `CoordinadoraSettings.ProductCodeFitsPackaging(int packagingType, string? productCode)` (nuevo) y la constante `CoordinadoraSettings.AutomaticPackagingProductCode = "0"` (nueva) |
| Comprobación en el agregado | Domain | invariante en `Update`, `CoordinadoraDomainException` con código propio | `CoordinadoraSettings.Update` lanza `CoordinadoraErrorCodes.SettingsProductCodeMustBeZero` antes de `Version++` |
| Código de error | Domain | constante en `CoordinadoraErrorCodes`, formato `coordinadora.settings.<regla>` como `SettingsValueInvalid` | `SettingsProductCodeMustBeZero = "coordinadora.settings.product_code_must_be_zero"` (nuevo) |
| Campo del 422 | Application | regla de FluentValidation sobre `ProductCode`, condicionada a `PackagingType` | `UpdateCoordinadoraSettingsValidator` (regla nueva) → `ValidationException` → 422 `validation.failed` con `errors.productCode` (`ApiExceptionHandler`, `ErrorKeyCasing.ToCamelCasePath`) |
| Armador | Application | sin cambio | `CoordinadoraGuideBuilder` |

- El handler (`UpdateCoordinadoraSettingsHandler`) no cambia: ya corre el validador antes de cargar y de llamar `Update`.
- `ProductCodeFitsPackaging` devuelve `true` si `packagingType` no es `PackagingAutomatic` (incluido un valor inválido
  como `2`, que ya rechaza su propia regla: así el cuerpo malo reporta sólo `packagingType`) o si `productCode` está ausente
  (nulo o en blanco); si no, compara el texto recortado con `AutomaticPackagingProductCode` (ordinal). Al ser una sola
  función, el validador y el dominio no pueden divergir.
- **Status:** `CoordinadoraDomainException` hereda de `DomainException`, que el mapeo central traduce a 422 con su código
  (`src/Api/ApiExceptionHandler.cs` l.226-227); el código nuevo no necesita mapeo propio.
- **Datos guardados:** EF materializa la fila por los setters privados, sin pasar por `Update`, así que una fila vieja con la
  combinación mala se lee sin error y el armador la manda tal cual (CA-6). No se agrega `CHECK` en la tabla.
- **Frontend:** el formulario ya lee el 422 `validation.failed` con `errors` por campo (`CLAUDE.md` § Convenciones). No
  cambia ningún DTO. Quien cierre la rama verifica en `qep-frontend` (rama `develop`) si el formulario pinta el error de
  `productCode` y, si hace falta un texto propio, crea la tarjeta `[frontend]` con `entregar-al-otro-repo`.
- **Riesgo de conflicto de merge (no se actúa sobre ellas):**
  - Tarjeta hermana **535** (nivel de servicio 1/22/26): toca la misma zona de `CoordinadoraSettings.Update`,
    `UpdateCoordinadoraSettingsValidator`, `CoordinadoraSettingsTests`, `SettingsBody` del harness y quizá la misma regla de
    `.claude/rules/coordinadora.md`. Quien mergee segundo resuelve; las dos reglas son independientes.
  - Rama **`feature/coordinadora-deuda-json-rpc`**: renombra `LabelFormat` → `LabelId` en C# y toca `CoordinadoraSettings`,
    `CoordinadoraSettingsInput`, `UpdateCoordinadoraSettings` y `SettingsBody(…, labelFormat)`. Este spec no toca
    `LabelFormat`; el conflicto sería textual (líneas vecinas y la firma de `SettingsBody`).

### Alternativas descartadas

- **Forzar `codigo_producto = 0` en el armador cuando `ubl = 0`** (el camino corto): la tarjeta lo prohíbe, esconde una
  configuración mala y manda algo distinto de lo que el tenant ve guardado.
- **Validar sólo en el validador:** el dominio quedaría sin la invariante, y `CLAUDE.md` pide las dos (el dominio da el
  código, el validador el campo).
- **Validar sólo en el dominio:** el 422 saldría sin `errors`, que es el único 422 que el formulario sabe pintar en el input.
- **`CHECK` en `coordinadora.settings` o migración que corrija las filas:** exige migración, fallaría sobre filas existentes o
  pisaría un valor guardado (un `UPDATE` que pisa un valor cuenta como borrar; regla dura del `Up`). La tarjeta dice que no
  lleva migración.
- **Reusar `coordinadora.settings.value_invalid`:** la tarjeta pide código propio, y el frontend traduce por código: un
  rango/largo y una combinación con la cuenta son mensajes distintos.
- **Aceptar `"00"` como cero:** ver § 1, criterio de «cero».

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| Regla en `Update` con `CoordinadoraDomainException` | `src/Modules/Coordinadora/Modules.Coordinadora.Domain/CoordinadoraSettings.cs` (la comprobación de `packagingType`, l.140-143, y `Invalid`, l.193-194) |
| Constante de código de error con su `<summary>` (status y cuándo) | `src/Modules/Coordinadora/Modules.Coordinadora.Domain/CoordinadoraErrorCodes.cs` (`SettingsValueInvalid`) |
| Regla del validador con `Must` + `WithMessage` y `When` | `src/Modules/Coordinadora/Modules.Coordinadora.Application/Settings/UpdateCoordinadoraSettings.cs` (reglas de `PackagingType` y `ServiceLevel`, l.44-49) |
| Pruebas unitarias del dominio | `tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests/CoordinadoraDomainTests.cs` (`AValueLongerThanItsColumnIsRejectedWithTheField`, `APackagingTypeOutsideTheTwoKnownValuesIsRejected`) |
| Pruebas unitarias del validador | `tests/Modules/Store/Modules.Store.UnitTests/UpdateStoreSettingsValidatorTests.cs` (`FailedProperties` sobre `Validator.Validate(...)`) |
| Pruebas de integración del `PUT` | `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraSettingsApiTests.cs` (`ThePutRequiresIfMatchRejectsAStaleVersionAndAnswersTheNewETag`, helper `PutAsync`) |
| Afirmar `errors.<campo>` del 422 | `tests/Modules/Automations/Modules.Automations.IntegrationTests/ChatbotMediaApiTests.cs` l.65 (`GetProperty("errors").TryGetProperty("fileId", …)`) |
| Leer el cuerpo que recibió el doble de Coordinadora | `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraShipmentApiTests.cs` (`TheLiveLabelSendsTheConfiguredLabelId`, l.82-85) |
| Sembrar una fila «vieja» por SQL | `CoordinadoraApiHarness.ExecuteAsync` (`tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraApiHarness.cs` l.101) |
| Evidencia de API | `tests/Modules/ApiAccess/Modules.ApiAccess.IntegrationTests/ApiKeyAdminApiTests.cs` l.197 (`ApiEvidence.WriteAsync`) |
| Regla documentada | `.claude/rules/coordinadora.md` (viñetas con motivo y fecha) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: «Un caso de uso con texto libre lleva validador de FluentValidation aunque el
  dominio ya valide: el dominio da un código (`DomainException` → 422), el validador da el campo (`ValidationException` →
  422 `validation.failed`, con el mapa `errors`). Ningún status HTTP se arma a mano en un handler.»
- `CLAUDE.md` § Convenciones del backend: APIs como backend for frontend; el 422 de validación lleva `errors`, el único que
  el formulario sabe leer.
- `CLAUDE.md` § Reglas duras: **el `Up` de una migración nunca borra datos** (y un `UPDATE` que pisa un valor guardado
  cuenta): esta tarjeta no lleva migración ni toca filas guardadas.
- `CLAUDE.md` § Reglas duras: TDD obligatorio, RED antes que GREEN con evidencia literal; no inventar campos ni códigos (el
  código nuevo se declara aquí, CA-5).
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador hace TDD con build, unitarias e integración
  **filtrada por nombre**; nunca corre `.\scripts\test-feature.ps1`. RED por compilación sin contenedores.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición (nunca `Set-Content` de PowerShell 5.1);
  rutas absolutas del worktree; `dotnet build … | tail` no da el exit code; `Api.exe` corriendo bloquea las pruebas de
  integración.
- `CLAUDE.md` § Cómo se escriben los mensajes: la regla nueva en `.claude/rules/` y los comentarios de código tutean; el
  código de error y los identificadores quedan en inglés.
- `.claude/rules/coordinadora.md`: no inventar el contrato de Coordinadora (por eso «cero» es `"0"` exacto); el armador
  manda lo guardado; la configuración vive en el módulo, no en la conexión de Integrations.
- `docs/evidencia.md` del plugin `qcode-dev-ai` (0.36.0): evidencia `API` en `TestResults/evidencia/`, desde las pruebas,
  con datos de seed.

## 5. Archivos

- `src/Modules/Coordinadora/Modules.Coordinadora.Domain/CoordinadoraErrorCodes.cs` — agrega
  `SettingsProductCodeMustBeZero = "coordinadora.settings.product_code_must_be_zero"` con su `<summary>` (422, cuándo).
- `src/Modules/Coordinadora/Modules.Coordinadora.Domain/CoordinadoraSettings.cs` — agrega `AutomaticPackagingProductCode`
  y `ProductCodeFitsPackaging`, y la comprobación en `Update` (después de validar `packagingType`, antes de `Version++`).
- `src/Modules/Coordinadora/Modules.Coordinadora.Application/Settings/UpdateCoordinadoraSettings.cs` — regla nueva de
  `UpdateCoordinadoraSettingsValidator` sobre `ProductCode` que usa `ProductCodeFitsPackaging`; actualiza el `<summary>`.
- `tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests/CoordinadoraDomainTests.cs` — pruebas del dominio en
  `CoordinadoraSettingsTests`.
- `tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests/UpdateCoordinadoraSettingsValidatorTests.cs` (nuevo) —
  pruebas del validador.
- `tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests/CoordinadoraGuideBuilderTests.cs` — sólo para que siga
  pasando: `AnAccountOrProductCodeThatIsNotANumberTravelsAsTextForCoordinadoraToReject` (l.117) guarda `ProductCode = "007"`
  con el `PackagingAutomatic` de `CompleteInput`; pasa a `PackagingType = CoordinadoraSettings.PackagingGoods` sin cambiar
  lo que afirma.
- `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraShipmentWorld.cs` — `SettingsBody` gana
  `string? productCode = "0"` y `int packagingType = 0` opcionales (los demás llamadores no cambian).
- `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraSettingsApiTests.cs` — pruebas del `PUT`
  (422, 200, mercancía, fila vieja) y la evidencia.
- `.claude/rules/coordinadora.md` — viñeta nueva con la regla, el motivo y la fecha.

## 6. Pasos

Un solo bloque, un implementador, un commit por paso (o por par RED/GREEN). Las corridas de integración van filtradas por
nombre (`--filter "FullyQualifiedName~<Nombre>"`), una a la vez en la máquina, y con el motor que indica
`CLAUDE.md` § Verificación (Kiri en Windows: `-e DOCKER_HOST=npipe://./pipe/kiri`). El gate no lo corre el implementador.

1. **RED de integración (lo pide la tarjeta: prueba primero).** En `CoordinadoraShipmentWorld.SettingsBody` agrega los
   parámetros opcionales `productCode` y `packagingType`. En `CoordinadoraSettingsApiTests` escribe
   `AnAutomaticPackagingWithAProductCodeOtherThanZeroIs422OnTheProductCodeField`: `ArrangeAsync(configure: false)`, `PUT`
   con `If-Match "0"` y `SettingsBody(cityId, productCode: "58", packagingType: 0)`; afirma 422, `code` =
   `validation.failed`, que `errors` tiene la clave `productCode` y sólo esa, y que el `GET` siguiente sigue en `ETag "0"`.
   Al final llama `ApiEvidence.WriteAsync("Coordinadora_configuracion_ubl0_producto58_422.json", request, body, response)`
   (`.json` con el contrato `{ prueba, peticion, respuesta }` de `docs/evidencia.md`; sólo datos del harness).
   Corre la prueba filtrada: RED esperado, 200 en vez de 422. Guarda la salida literal. (CA-1)
2. **RED/GREEN del dominio.** En `CoordinadoraSettingsTests` (`CoordinadoraDomainTests.cs`):
   - `AnAutomaticPackagingWithAProductCodeOtherThanZeroIsRejected` (Theory `"58"`, `"00"`, `" 7 "`): `Update` con
     `CompleteInput() with { ProductCode = … }` lanza `CoordinadoraDomainException` con
     `CoordinadoraErrorCodes.SettingsProductCodeMustBeZero`, el mensaje nombra `productCode` y `Version` sigue en 0.
   - `AnAutomaticPackagingAcceptsZeroOrNoProductCode` (Theory `"0"`, `" 0 "`, `null`, `"   "`): no lanza y `ProductCode`
     queda `"0"` o `null`.
   - `GoodsPackagingAcceptsAnyProductCode`: con `PackagingType = PackagingGoods` y `"58"`, `ProductCode` queda `"58"`.
   RED por compilación (`SettingsProductCodeMustBeZero` no existe): la evidencia es la salida de `dotnet build`, sin
   contenedores. GREEN: constante en `CoordinadoraErrorCodes`, `AutomaticPackagingProductCode` y
   `ProductCodeFitsPackaging` en `CoordinadoraSettings`, y la comprobación en `Update`. Ajusta la l.117 de
   `CoordinadoraGuideBuilderTests` a `PackagingGoods`. Corre el proyecto `Modules.Coordinadora.UnitTests`. (CA-4 en el
   dominio, CA-5)
3. **RED/GREEN del validador.** Crea `UpdateCoordinadoraSettingsValidatorTests` (estilo de
   `UpdateStoreSettingsValidatorTests`, con `FailedProperties` que devuelve los `PropertyName`):
   - `AnAutomaticPackagingWithAProductCodeOtherThanZeroFailsOnProductCode` (Theory `"58"`, `"00"`): falla sólo
     `ProductCode`.
   - `AnAutomaticPackagingWithZeroOrNoProductCodePasses` (Theory `"0"`, `" 0 "`, `null`, `""`): sin errores.
   - `GoodsPackagingDoesNotRestrictTheProductCode`: `PackagingType = 1`, `"58"` → sin errores.
   - `AnUnknownPackagingTypeReportsOnlyPackagingType`: `PackagingType = 2`, `"58"` → sólo `PackagingType`.
   RED: las dos primeras fallan por aserción (unitarias, sin contenedores). GREEN: la regla en
   `UpdateCoordinadoraSettingsValidator` con `Must((command, code) => CoordinadoraSettings.ProductCodeFitsPackaging(command.PackagingType, code))`
   y un `WithMessage` que nombre `productCode` y `packagingType`. Vuelve a correr filtrada la prueba del paso 1: GREEN, y
   deja `TestResults/evidencia/Coordinadora_configuracion_ubl0_producto58_422.json`. (CA-1, CA-4)
4. **Guardas del 200.** En `CoordinadoraSettingsApiTests` escribe
   `AnAutomaticPackagingWithProductCodeZeroSavesAndGoodsAcceptsAnyCode`: `PUT` con `productCode: "0"`, `packagingType: 0`
   → 200, `productCode` `"0"`, `ETag "1"`, y escribe `ApiEvidence.WriteAsync("Coordinadora_configuracion_ubl0_producto0_200.json", …)`
   con ese intercambio; luego `PUT` con `If-Match "1"`, `productCode: "58"`, `packagingType: 1` → 200 y el `GET` devuelve
   `productCode` `"58"` y `packagingType` 1. Es una guarda de regresión: puede salir verde desde el principio, y así se
   reporta. Agrega a la misma prueba, o a otra, el caso sin `productCode` (`null`) con `packagingType: 0` → 200 y
   `readiness` con `sender_incomplete`. Corre filtrada. (CA-2, CA-3, CA-4)
5. **La fila vieja no cambia.** En `CoordinadoraSettingsApiTests` escribe
   `AStoredAutomaticPackagingWithAnotherProductCodeIsReadAsIsAndTheGuideSendsIt`: `ArrangeAsync()` (configurada), luego
   `ExecuteAsync(world.ConnectionString, "UPDATE coordinadora.settings SET product_code = '58' WHERE connection_id = @id", ("id", world.ConnectionId))`
   (siembra de prueba, no migración); el `GET` responde 200 con `productCode` `"58"` y `packagingType` 0; el `POST` de la
   guía llega al doble con `codigo_producto` = 58 (número) y `detalle[0].ubl` = `"0"` (leído del cuerpo de
   `FakeCoordinadoraCall`, como `TheLiveLabelSendsTheConfiguredLabelId`); y un `PUT` con la misma combinación y el `ETag`
   vigente responde 422 con `errors.productCode`. Comprueba el esquema y el nombre de la tabla en `CoordinadoraDbContext`
   antes de escribir el SQL. Corre filtrada. Debe salir verde sin tocar el armador: si sale roja, es un hallazgo, no se
   «arregla» en el armador. (CA-6, CA-7)
6. **Documentar la regla.** En `.claude/rules/coordinadora.md` agrega una viñeta: con `ubl` automática (`packagingType = 0`)
   el `codigo_producto` tiene que ser `"0"` exacto; Coordinadora rechazó `Guias.generarGuia` el 2026-12-17 (tenant QCode)
   con «El codigo de producto para la ubl cero debe de ser cero» (guía `Rejected`, `errorCode` `-1`); la validan el
   validador (campo) y `CoordinadoraSettings.Update` (`coordinadora.settings.product_code_must_be_zero`) con
   `ProductCodeFitsPackaging`; el armador no corrige ni fuerza el valor; una fila vieja con la combinación mala no se
   migra; `"00"` no cuenta como cero mientras no se verifique con Coordinadora. Commit `docs:`. (CA-8)
7. **Cierre del bloque.** `dotnet build` de `src/Api` sin errores `CS****`; `Modules.Coordinadora.UnitTests` completo; las
   clases `CoordinadoraSettingsApiTests` y `CoordinadoraShipmentApiTests` una vez cada una (filtradas por clase, en fila);
   `git diff develop --stat` sin migraciones ni cambios en `CoordinadoraGuideBuilder.cs` ni en DTO (CA-7, CA-9);
   `git status --short` también en el checkout principal. El gate lo corre la sesión que cierra la rama.

**Archivos de evidencia** (en `TestResults/evidencia/`, contrato `.json` de `docs/evidencia.md`, escritos por
`ApiEvidence.WriteAsync`):

- `Coordinadora_configuracion_ubl0_producto58_422.json` — prueba
  `AnAutomaticPackagingWithAProductCodeOtherThanZeroIs422OnTheProductCodeField` (paso 1/3).
- `Coordinadora_configuracion_ubl0_producto0_200.json` — prueba
  `AnAutomaticPackagingWithProductCodeZeroSavesAndGoodsAcceptsAnyCode` (paso 4).

## 7. Atajos prohibidos

- Forzar `codigo_producto = 0` (o cambiar `ubl`) en `CoordinadoraGuideBuilder` cuando la combinación es mala.
- Validar sólo en el validador (sin la invariante del dominio) o sólo en el dominio (422 sin `errors`).
- Duplicar la regla en el validador y en el dominio en vez de compartir `ProductCodeFitsPackaging`.
- Migrar, corregir o borrar las configuraciones ya guardadas, o agregar un `CHECK` a `coordinadora.settings`.
- Reusar `coordinadora.settings.value_invalid` en vez del código propio.
- Probar sólo el status HTTP: la prueba del 422 afirma `code = validation.failed` **y** la clave `errors.productCode`, y que
  la versión no cambió.
- Cambiar lo que afirma `AnAccountOrProductCodeThatIsNotANumberTravelsAsTextForCoordinadoraToReject` para que pase: sólo
  cambia el `PackagingType` del arreglo.
- Aceptar `"00"` como cero por suposición sobre Coordinadora.
- Evidencia tomada a mano (un `curl`, Postman o una captura del agente): la dejan las pruebas.
- Datos reales en una captura o un `.json`: sólo datos de seed del harness.

## 8. Lo que queda al criterio del implementador

- El texto en inglés del `WithMessage` del validador y del mensaje de la excepción (que nombren `productCode` y
  `packagingType`), y el `<summary>` del código nuevo.
- Dónde exactamente va la comprobación dentro de `Update`, siempre que corra después de validar `packagingType` y antes de
  `Version++`.
- Si el caso sin `productCode` del paso 4 va en la misma prueba o en una aparte.
- Los nombres de helpers privados de las pruebas, siguiendo los vecinos.
