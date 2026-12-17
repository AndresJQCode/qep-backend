# Coordinadora: deuda del `ubl 0` con producto, prueba del 422 de dominio y evidencia con `"0"` exacto

- Tarjeta: 537 (Trello, Lulo CRM). Viene de la tarjeta 534 (ya en `develop`, merge `f614b4843`), cuyo spec es
  [`2026-12-17-coordinadora-ubl-producto-design.md`](2026-12-17-coordinadora-ubl-producto-design.md) (en adelante, «el spec padre»).
- Rama: `feature/coordinadora-deuda-ubl-producto`.
- Fecha: 2026-12-17.

## 1. Qué y por qué

### Petición literal de la tarjeta

> 537 - [backend] Deuda: Coordinadora, prueba del 422 de dominio de product_code_must_be_zero y evidencia con "0" exacto.
> Viene de la tarjeta 534 (ya en develop, merge f614b4843). Necesidad: ninguna. Prototipo: ninguno.
>
> Pendientes:
> - CA-5 del spec padre («si el validador se salta, el mapeo central lo devuelve como 422 con ese código»): el código de dominio
>   `coordinadora.settings.product_code_must_be_zero` sólo se prueba en unitarias (CoordinadoraDomainTests.cs); ninguna prueba
>   ejercita el camino dominio → mapeo central (ApiExceptionHandler.cs ~l.226-227) con la regla nueva. No se hizo porque alcanzar
>   el dominio sin pasar por el validador exige una costura de prueba nueva.
> - La evidencia `Coordinadora_configuracion_ubl0_producto0_200.json` quedó con productCode " 0 " (se guarda como "0"), no con el
>   "0" exacto; la prueba está en CoordinadoraSettingsApiTests.cs. Conviene que la evidencia muestre el caso de la tarjeta.
>
> Criterios de aceptación:
> - Hay una prueba que muestra el código de dominio coordinadora.settings.product_code_must_be_zero llegando como 422 por el
>   mapeo central cuando la regla de dominio se activa sin el validador.
> - La evidencia …producto0_200.json manda productCode: "0" exacto.
>
> Decisiones pendientes del owner: ninguna.

### Criterios de aceptación

- **CA-1.** Una prueba de integración hace el `PUT …/coordinadora/connections/{connectionId}/settings` con `packagingType = 0` y
  `productCode = "58"` contra un host **sin** `UpdateCoordinadoraSettingsValidator` (el `IValidator<UpdateCoordinadoraSettingsCommand>`
  reemplazado por uno sin reglas) y afirma: **422**, `code = "coordinadora.settings.product_code_must_be_zero"` (no
  `validation.failed`), sin mapa `errors`, y la configuración no cambió (el `GET` sigue en `ETag "0"`).
- **CA-2.** `Coordinadora_configuracion_ubl0_producto0_200.json` lo deja la prueba con `productCode: "0"` exacto en `peticion.cuerpo`.
  El caso `" 0 "` (se guarda `"0"`, CA-2 del spec padre) sigue cubierto en la misma prueba, fuera de la evidencia.
- **CA-3.** No cambia código de producción, rutas, DTO, códigos de error ni migraciones.

Prototipo: ninguno

Necesidad: ninguna

Evidencia: API

(El criterio 2 cambia un `.json` de evidencia; el archivo se nombra en § Pasos y lo deja `ApiEvidence.WriteAsync` de
`tests/Shared/ApiEvidence.cs`.)

## 2. Diseño

Módulo **Coordinadora**, sólo pruebas de integración (`Modules.Coordinadora.IntegrationTests`). **No se toca producción:** la costura
ya existe, porque `UpdateCoordinadoraSettingsHandler` recibe el validador por inyección (`IValidator<UpdateCoordinadoraSettingsCommand>
validator`, `UpdateCoordinadoraSettings.cs` l.109) y lo registra `AddValidatorsFromAssemblyContaining<UpdateCoordinadoraSettingsValidator>()`
(`src/Bootstrapper/Registration/CoordinadoraRegistration.cs` l.22). No hay otro punto que valide el comando (ni filtro de endpoint en
`Modules.Coordinadora.Api` ni comportamiento de validación en `BuildingBlocks`), así que con el validador vacío el comando llega a
`CoordinadoraSettings.Update`, que lanza `CoordinadoraDomainException(SettingsProductCodeMustBeZero, …)` (l.158-163), y
`ApiExceptionHandler.MapException` la traduce a 422 con su código (`DomainException value =>`, l.226-227). `CoordinadoraDomainException`
no implementa `IHasFieldErrors`, así que el problema sale sin `errors` (l.92-107).

| Pieza | Capa | Patrón | Nombre |
| --- | --- | --- | --- |
| Host sin validador | prueba (integración) | host derivado por prueba con `WithWebHostBuilder` + `ConfigureTestServices`: quita el registro y agrega el reemplazo | helper privado `WithoutTheSettingsValidator(QepApiFactory factory)` en `CoordinadoraSettingsApiTests`, que hace `services.RemoveAll<IValidator<UpdateCoordinadoraSettingsCommand>>()` y `services.AddScoped<IValidator<UpdateCoordinadoraSettingsCommand>>(_ => new InlineValidator<UpdateCoordinadoraSettingsCommand>())` |
| Cliente sobre ese host | prueba | `CoordinadoraApiHarness.CreateClient(WebApplicationFactory<Program>, …)` (ya acepta el host derivado) | con `world.Tenant.OwnerUserId`, `world.TenantId`, `ManagerPermissions` |
| Evidencia con `"0"` | prueba | `ApiEvidence.WriteAsync` sobre el primer `PUT` | `AnAutomaticPackagingWithProductCodeZeroSavesAndGoodsAcceptsAnyCode` |

- El host derivado hereda el `ConfigureWebHost` de `QepApiFactory` (base del contenedor, doble de Coordinadora, settings fijados) y
  comparte la base del mundo, así que ve el tenant, la conexión y la configuración de `ArrangeAsync(configure: false)`.
- El reemplazo **no** es un doble del comportamiento que se prueba: se quita la primera capa (el validador) para que se vea la segunda
  (dominio → mapeo central), que es justo lo que pide CA-5 del spec padre. El repo ya reemplaza servicios propios por prueba con
  `WithWebHostBuilder` (`CityOperatorApiTests.RowBumpedBeforeSaving`, `PasswordAuthApiTests.ANonSlugFailureCreatingTheTenantLeavesNoUserBehind`),
  y la regla de pruebas acepta «cambiar servicios scoped por préstamo» (`pruebas-y-entorno-local.md`).
- La prueba no va en `RentAsync`/host compartido: Coordinadora levanta host propio por prueba (`ArrangeAsync` crea su `QepApiFactory`), y
  `WithWebHostBuilder` exige host propio de todas formas (`pruebas-y-entorno-local.md`).
- No se escribe evidencia para el 422 de dominio: es un host modificado, no el contrato que ve la pantalla (la pantalla siempre recibe el
  422 `validation.failed` del validador, que ya tiene su evidencia `…producto58_422.json`). La tarjeta sólo pide la de `producto0`.

### Alternativas descartadas

- **Prueba unitaria del handler con puertos dobles:** no pasa por `ApiExceptionHandler`, que es lo que la tarjeta pide ejercitar.
- **Prueba unitaria de `ApiExceptionHandler` con una `CoordinadoraDomainException` armada a mano:** no muestra que la regla de dominio se
  active desde el `PUT`; la tarjeta pide el camino dominio → mapeo central.
- **Una costura en producción** (bandera de configuración para saltar el validador, o validar en un decorador): toca producción y
  agrega un interruptor que nadie más usa; la inyección del `IValidator<T>` ya es la costura.
- **Sembrar por SQL una fila mala y leerla:** el `GET` no pasa por `Update`, así que no dispara la regla (CA-6 del spec padre ya lo prueba).
- **Validador que sólo apague la regla de `productCode`** (subclase de `UpdateCoordinadoraSettingsValidator`): `ProductCode` tiene dos
  `RuleFor` y no hay forma limpia de quitar uno; el validador vacío es más simple y el cuerpo es por lo demás válido.

## 3. Código a imitar

| Pieza nueva | Archivo del repo que ya hace lo mismo |
| --- | --- |
| Host derivado que quita un registro y agrega el reemplazo con `ConfigureTestServices` | `tests/Modules/Geography/Modules.Geography.IntegrationTests/CityOperatorApiTests.cs` (`RowBumpedBeforeSaving`, l.855-870) |
| `RemoveAll<T>()` en `ConfigureTestServices` | `tests/Modules/ApiAccess/Modules.ApiAccess.IntegrationTests/ApiKeyTouchGateTests.cs` (l.91) |
| Host derivado con `await using` y su cliente | `tests/Modules/Identity/Modules.Identity.IntegrationTests/PasswordAuthApiTests.cs` (`ANonSlugFailureCreatingTheTenantLeavesNoUserBehind`, l.121-126) |
| `InlineValidator<T>` | `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeyTests.cs` (`Toy`, l.145-147) |
| `PUT` con `If-Match`, 422 y `ETag` sin cambio | `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraSettingsApiTests.cs` (`AnAutomaticPackagingWithAProductCodeOtherThanZeroIs422OnTheProductCodeField`, l.74-91) |
| Leer el `code` del problema | mismo archivo, l.87-88 (`ReadFromJsonAsync<JsonElement>` y `GetProperty("code")`) |
| Evidencia de API | mismo archivo, l.198-202 (`ApiEvidence.WriteAsync`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: el dominio da el código (`DomainException` → 422) y el validador el campo; el status sale del
  mapeo central `src/Api/ApiExceptionHandler.cs`, nunca de un handler (lo que esta prueba demuestra).
- `CLAUDE.md` § Reglas duras: TDD con evidencia literal de RED y GREEN; no inventar (el código y los nombres citados existen); la
  autoridad es el código.
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador corre la integración **filtrada por nombre**, nunca
  `.\scripts\test-feature.ps1`; nunca dos corridas de integración a la vez (`Get-Process testhost, dotnet` antes).
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición; rutas absolutas del worktree y `Set-Location`;
  `Api.exe` corriendo bloquea las pruebas de integración.
- `.claude/rules/pruebas-y-entorno-local.md`: `WithWebHostBuilder` exige host propio (Coordinadora ya lo tiene); en Windows la
  integración lleva `-e DOCKER_HOST=npipe://./pipe/kiri`; `$env:Seed__Enabled = "false"` en esta máquina.
- `.claude/rules/coordinadora.md`: la regla del `ubl 0` y su código (viñeta del 2026-12-17); no cambia.
- `docs/evidencia.md` del plugin `qcode-dev-ai` (0.36.0): evidencia en `TestResults/evidencia/`, desde las pruebas, con datos de seed,
  contrato `{ prueba, peticion, respuesta }`.
- `docs/estado.md` no se toca en la rama.

## 5. Archivos

- `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraSettingsApiTests.cs` — prueba nueva del 422 de dominio
  con su helper privado `WithoutTheSettingsValidator`, y la evidencia de `AnAutomaticPackagingWithProductCodeZeroSavesAndGoodsAcceptsAnyCode`
  con `"0"` exacto (más un `PUT` aparte con `" 0 "`).

Ningún archivo de `src/` cambia.

## 6. Pasos

Un solo bloque, un implementador. Las corridas de integración, filtradas por nombre y una a la vez:
`dotnet test tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests -e DOCKER_HOST=npipe://./pipe/kiri --filter "FullyQualifiedName~<Prueba>"`.
El gate no lo corre el implementador.

1. **El 422 de dominio sin validador (CA-1).** En `CoordinadoraSettingsApiTests` escribe:
   - `private static WebApplicationFactory<Program> WithoutTheSettingsValidator(QepApiFactory factory)` — `factory.WithWebHostBuilder(builder =>
     builder.ConfigureTestServices(services => { services.RemoveAll<IValidator<UpdateCoordinadoraSettingsCommand>>();
     services.AddScoped<IValidator<UpdateCoordinadoraSettingsCommand>>(_ => new InlineValidator<UpdateCoordinadoraSettingsCommand>()); }))`,
     con un comentario de una línea de por qué (CA-5 del spec padre: se quita la primera capa para ver la segunda).
   - `[Fact] WithoutTheValidatorTheDomainRuleAnswers422WithItsOwnCode`: `ArrangeAsync(configure: false)`;
     `await using var host = WithoutTheSettingsValidator(world.Factory)`; `using var client = CreateClient(host, world.Tenant.OwnerUserId,
     world.TenantId, ManagerPermissions)`; `PUT world.SettingsRoute` con `If-Match "0"` y
     `CoordinadoraShipmentWorld.SettingsBody(cityId, productCode: "58", packagingType: 0)`. Afirma: `422`;
     `code == "coordinadora.settings.product_code_must_be_zero"` (literal, no la constante: el esperado sale de la tarjeta);
     `problem.TryGetProperty("errors", out _)` es `false`; y `world.Client.GetAsync(world.SettingsRoute)` sigue en `ETag "0"`.

   **RED:** la regla de dominio ya está en `develop`, así que la prueba sale verde al primer intento. Para mostrar que protege algo,
   el implementador, sólo en el worktree y sin commitear, comenta el `if (!ProductCodeFitsPackaging(…))` de `CoordinadoraSettings.Update`
   (l.158-163), corre la prueba filtrada y guarda la salida literal (esperado: 200 en vez de 422); luego
   `git checkout -- src/Modules/Coordinadora/Modules.Coordinadora.Domain/CoordinadoraSettings.cs` y comprueba `git diff --stat -- src` vacío.
   **GREEN:** la misma prueba filtrada en verde con el dominio intacto. Commit `test(coordinadora): …`.

2. **Evidencia con `"0"` exacto (CA-2).** En `AnAutomaticPackagingWithProductCodeZeroSavesAndGoodsAcceptsAnyCode` el primer `PUT`
   (`If-Match "0"`, el que escribe `Coordinadora_configuracion_ubl0_producto0_200.json`) pasa a `productCode: "0"`; afirma 200, `ETag "1"` y
   `productCode` `"0"`. Agrega después un `PUT` con `If-Match "1"` y `productCode: " 0 "` → 200, `ETag "2"`, `productCode` `"0"` (conserva
   el CA-2 del spec padre fuera de la evidencia), y el `PUT` de mercancía pasa a `If-Match "2"` sin cambiar lo que afirma.

   **RED:** no aplica una aserción nueva (es un cambio del dato de la prueba, no de comportamiento; una aserción sobre el cuerpo que la
   misma prueba arma sería tautológica). La evidencia es el GREEN de la prueba filtrada y el contenido del archivo: en
   `TestResults/evidencia/Coordinadora_configuracion_ubl0_producto0_200.json`, `peticion.cuerpo.productCode` es `"0"` y
   `respuesta.status` es `200`; el implementador lo copia literal en su reporte. Commit `test(coordinadora): …`.

3. **Cierre del bloque.** La clase `CoordinadoraSettingsApiTests` completa una vez (`--filter "FullyQualifiedName~CoordinadoraSettingsApiTests"`);
   `git diff develop --stat` sólo con `CoordinadoraSettingsApiTests.cs` (y este spec); `git status --short` también en el checkout principal.

**Archivos de evidencia** (en `TestResults/evidencia/`, contrato `.json` de `docs/evidencia.md`, escritos por `ApiEvidence.WriteAsync`):

- `Coordinadora_configuracion_ubl0_producto0_200.json` — prueba `AnAutomaticPackagingWithProductCodeZeroSavesAndGoodsAcceptsAnyCode`
  (paso 2), con `productCode: "0"` exacto.

Cobertura: CA-1 → 1; CA-2 → 2; CA-3 → 1 (RED revertido) y 3.

## 7. Atajos prohibidos

- Probar sólo en unitarias (otra prueba de `CoordinadoraDomainTests` o del handler con puertos dobles): no pasa por el mapeo central.
- Probar `ApiExceptionHandler` con una excepción armada a mano en vez de dispararla desde el `PUT`.
- Mockear o reemplazar el handler, el repositorio, `CoordinadoraSettings` o `ApiExceptionHandler`: sólo se reemplaza el validador.
- Agregar en producción un interruptor, una bandera de configuración o un `#if` para saltar el validador.
- Dejar commiteada la regla de dominio comentada del RED, o cualquier cambio en `src/`.
- Afirmar sólo el status: la prueba afirma el `code` exacto, la ausencia de `errors` y que la versión no cambió.
- Comparar el `code` contra `CoordinadoraErrorCodes.SettingsProductCodeMustBeZero`: el esperado es el literal de la tarjeta.
- Perder el caso `" 0 "` al cambiar la evidencia.
- Evidencia tomada a mano (un `curl`, Postman, o editar el `.json`): la deja la prueba.
- Datos reales en una captura o un `.json`: sólo datos de seed del harness (`SettingsBody`).
- Correr `.\scripts\test-feature.ps1` o la integración sin filtro.

## 8. Lo que queda al criterio del implementador

- Si el helper `WithoutTheSettingsValidator` devuelve `WebApplicationFactory<Program>` o el cliente ya armado, y su comentario.
- Si el validador vacío es `InlineValidator<UpdateCoordinadoraSettingsCommand>` o una clase privada `AbstractValidator<…>` sin reglas.
- Si la prueba de dominio va con `[Fact]` sola o con una línea en el `<summary>` de la clase; los nombres de variables locales.
