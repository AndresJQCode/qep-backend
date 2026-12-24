# Coordinadora: el nivel de servicio sólo acepta 1, 22 y 26

- Tarjeta: 535 (Trello, Lulo CRM), <https://trello.com/c/VGOzibcR>; viene de <https://trello.com/c/OW8ROKHy>.
- Rama: `feature/coordinadora-nivel-servicio`, cortada de `develop` en `f614b4843`.
- Fecha: 2026-12-17.

## 1. Qué y por qué

### Petición literal de la tarjeta

> 535 - [backend] Coordinadora: el nivel de servicio sólo acepta 1, 22 y 26
>
> El owner pide que el nivel de servicio de Coordinadora sea una lista cerrada. Hoy el backend acepta cualquier entero de 0 a 99 (`CoordinadoraSettings.ServiceLevelMax = 99`, `UpdateCoordinadoraSettings` l.44-46, dominio l.122-124) y lo manda como `nivel_servicio` en `Guias.generarGuia` y en el cotizador (`CoordinadoraGuideBuilder.cs` ~l.172 y ~l.210). Los valores salen del desplegable que el owner pegó en el chat (2026-12-17), no de la documentación de Coordinadora. Módulo Coordinadora en develop.
>
> Contrato (sin ruta ni campo nuevo): `serviceLevel` (entero, nulo = sin configurar) sigue igual de tipo. Sólo cambia lo que acepta el `PUT` de la configuración: `1` (Estándar), `22` (Recaudo contra entrega) y `26` (Entrega mismo día). Cualquier otro entero responde 422 `validation.failed` con el mapa `errors` en el campo `serviceLevel` (validador FluentValidation) y, en el dominio, un código propio de `CoordinadoraSettings`. Los nombres los pone el frontend; el backend no los devuelve. No cambia: rutas, DTO, estados, demás códigos.
>
> Requisitos: constante con los tres códigos en `CoordinadoraSettings` (dominio) y una sola fuente para dominio y validador; quitar `ServiceLevelMax` si ya nada lo usa. Prueba primero (RED): serviceLevel 1, 22 y 26 → 200; 0, 2 y 100 → 422 con `errors.serviceLevel`; nulo → igual que hoy. Una configuración ya guardada con otro valor no se migra ni se borra (un `Up` nunca borra datos): se lee igual, el armador manda lo guardado, y sólo el siguiente PUT la rechaza. Documentar en `.claude/rules/coordinadora.md` la lista y su origen. No inventar: no se asume la relación del nivel 22 con el interruptor de recaudo ni con `collect_on_delivery_unsupported`.
>
> Decisión pendiente del owner (no bloquea): si la lista completa de Coordinadora tiene más niveles que estos tres.

### Lo verificado en el código (develop, `f614b4843`)

- Las líneas de la tarjeta se movieron con la tarjeta 534: el rango vive hoy en `UpdateCoordinadoraSettings.cs` l.50-52
  (`InclusiveBetween(0, CoordinadoraSettings.ServiceLevelMax)` con `When` no nulo) y en `CoordinadoraSettings.cs` l.127-130
  (`Invalid("serviceLevel", …)` → `coordinadora.settings.value_invalid`). El armador lo manda en
  `CoordinadoraGuideBuilder.cs` l.172 (`nivel_servicio` número, guía) y l.210 (`nivel_servicio` lista de un número,
  cotización), con `settings.ServiceLevel!.Value`, sin validar.
- `ServiceLevelMax` sólo lo usan esas dos reglas (búsqueda en `src/` y `tests/`): se quita.
- La columna es `coordinadora.settings.service_level` (`integer`, nullable, sin `CHECK`; `CoordinadoraDbContext.cs` l.52 y
  migración `20261121182814_InitialCoordinadora`). Esta tarjeta **no cambia el modelo de EF ni la columna: no hay
  migración**.
- EF materializa la fila por los setters privados, sin pasar por `Update`: una fila guardada con otro nivel (p. ej. `5`) se
  lee sin error, `MissingForShipping` no la reporta (sólo mira `ServiceLevel is null`) y el armador la manda tal cual.
- El harness (`CoordinadoraShipmentWorld.SettingsBody`) y `CoordinadoraSettingsTests.CompleteInput` ya usan `serviceLevel = 1`:
  ninguna prueba existente usa un nivel fuera de la lista.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` l.356 ya registra la clave `serviceLevel` de
  `UpdateCoordinadoraSettingsValidator`: la clave no cambia, el snapshot tampoco.

### Criterios de aceptación

- **CA-1.** `PUT …/coordinadora/connections/{connectionId}/settings` con `serviceLevel` `1`, `22` o `26` responde **200** y
  el `GET` devuelve ese valor en `serviceLevel`.
- **CA-2.** El mismo `PUT` con `serviceLevel` `0`, `2` o `100` responde **422**, `code = "validation.failed"`, y el mapa
  `errors` trae la clave `serviceLevel` y ninguna otra para ese cuerpo. La configuración no cambia (la versión sigue igual).
- **CA-3.** Con `serviceLevel` nulo el `PUT` responde 200 como hoy: guarda `null` y `readiness` reporta `sender_incomplete`.
- **CA-4.** La lista vive en **una sola fuente** del dominio, `CoordinadoraSettings`, y la usan el dominio y el validador; el
  dominio (`CoordinadoraSettings.Update`) rechaza un nivel fuera de la lista con `CoordinadoraDomainException` y un código
  propio, `coordinadora.settings.service_level_not_allowed`, sin subir `Version`. Si el validador se salta, el mapeo central
  lo devuelve como 422 con ese código.
- **CA-5.** `CoordinadoraSettings.ServiceLevelMax` desaparece (ya nada lo usa).
- **CA-6.** Una configuración **ya guardada** con un nivel fuera de la lista (p. ej. `service_level = 5`) no se migra ni se
  borra: el `GET` la devuelve tal cual (200, `serviceLevel = 5`, `readiness.complete = true`), la cotización manda
  `nivel_servicio = [5]` y la guía `nivel_servicio = 5`, y el siguiente `PUT` con ese valor responde 422 (CA-2).
- **CA-7.** El armador (`CoordinadoraGuideBuilder`) y el cotizador no validan al leer: `CoordinadoraGuideBuilder.cs` no cambia.
- **CA-8.** `.claude/rules/coordinadora.md` documenta la lista, su origen (desplegable que el owner pegó el 2026-12-17, no la
  documentación de Coordinadora), que no se asume relación del 22 con el recaudo, y la decisión pendiente; el README describe
  los tres valores aceptados en el contrato del `PUT`.
- **CA-9.** No cambian rutas, DTO (`CoordinadoraSettingsDto`, `UpdateCoordinadoraSettingsRequest`), estados, columnas, el
  modelo de EF ni los demás códigos. No hay migración. El backend no devuelve los nombres de los niveles.

Prototipo: ninguno

Necesidad: ninguna

Evidencia: API

(El contrato del `PUT` cambia lo que acepta `serviceLevel`: «crea o cambia un endpoint o su contrato», `docs/evidencia.md`
del plugin. Los archivos se nombran en § Pasos y los deja `ApiEvidence.WriteAsync` de `tests/Shared/ApiEvidence.cs`.)

### Decisión pendiente del owner (no bloquea)

- **DP-1.** Si la lista completa de niveles de servicio de Coordinadora tiene más valores que `1`, `22` y `26`. Hoy la lista
  sale sólo del desplegable que el owner pegó (2026-12-17). Si aparecen más, se agregan a
  `CoordinadoraSettings.AllowedServiceLevels` (y a la regla y al README); nada más cambia.

## 2. Diseño

Módulo **Coordinadora**. `docs/glosario.md` no tiene término para esta pieza; se usan los nombres del código: «configuración
de la conexión» = `CoordinadoraSettings`, «nivel de servicio» = `ServiceLevel` (`nivel_servicio`), «armador» =
`CoordinadoraGuideBuilder`.

| Pieza | Capa | Patrón | Nombre en el código |
| --- | --- | --- | --- |
| La lista cerrada | Domain | colección de sólo lectura pública del agregado, fuente única (como `AgentConfig.Tones`) | `public static readonly IReadOnlyList<int> AllowedServiceLevels = [1, 22, 26];` en `CoordinadoraSettings` (nuevo), con un `<summary>` que dice el origen y que los nombres los pone el frontend |
| La regla | Domain | método estático puro del agregado, compartido con el validador (como `ProductCodeFitsPackaging`) | `public static bool IsAllowedServiceLevel(int? serviceLevel)` (nuevo): `true` si es nulo o está en `AllowedServiceLevels` |
| Comprobación en el agregado | Domain | invariante en `Update`, `CoordinadoraDomainException` con código propio | `CoordinadoraSettings.Update` reemplaza el rango 0-99 (l.127-130) por `IsAllowedServiceLevel`, lanzando `CoordinadoraErrorCodes.SettingsServiceLevelNotAllowed` antes de `Version++` |
| Código de error | Domain | constante en `CoordinadoraErrorCodes`, formato `coordinadora.settings.<regla>` | `SettingsServiceLevelNotAllowed = "coordinadora.settings.service_level_not_allowed"` (nuevo) |
| Campo del 422 | Application | regla de FluentValidation con `Must` + `WithMessage` | `UpdateCoordinadoraSettingsValidator`: la regla de `ServiceLevel` pasa de `InclusiveBetween` a `Must(CoordinadoraSettings.IsAllowedServiceLevel)` con un mensaje armado desde `AllowedServiceLevels` (`string.Join`) → 422 `validation.failed` con `errors.serviceLevel` |
| Armador y cotizador | Application | sin cambio | `CoordinadoraGuideBuilder` |

- El handler (`UpdateCoordinadoraSettingsHandler`) no cambia: ya corre el validador antes de cargar y de llamar `Update`.
- **Status:** `CoordinadoraDomainException` hereda de `DomainException`, que `src/Api/ApiExceptionHandler.cs` (l.226-227)
  traduce a 422 con su código; el código nuevo no necesita mapeo propio.
- **No se nombran los niveles en el backend** (ni constantes `ServiceLevelStandard`/`…CashOnDelivery`): el contrato dice que
  los nombres los pone el frontend, y un nombre como «CashOnDelivery» en el código invitaría a atarlo al interruptor de
  recaudo, que la tarjeta prohíbe asumir. Las etiquetas del desplegable van sólo en el `<summary>` como origen.
- **Datos guardados:** sin `CHECK` ni migración (CA-6, CA-9). Una fila con otro nivel se lee igual y se manda igual; sólo el
  siguiente `PUT` la frena.
- **Frontend:** el formulario ya lee el 422 `validation.failed` con `errors` por campo. Si hoy el campo es un número libre,
  pasarlo a un desplegable con los tres nombres es trabajo de `qep-frontend`: quien cierre la rama verifica el formulario en
  `qep-frontend` (rama `develop`, comprobando la rama antes) y crea la tarjeta `[frontend]` con `entregar-al-otro-repo` con el
  contrato de CA-1/CA-2 y el código nuevo de CA-4.

### Alternativas descartadas

- **El camino corto: cambiar sólo el `InclusiveBetween` del validador por una lista literal** y dejar el rango 0-99 en el
  dominio: duplica la lista, deja al dominio sin la invariante y la tarjeta pide una sola fuente.
- **Validar sólo en el dominio:** el 422 saldría sin `errors`, el único que el formulario sabe pintar en el input.
- **Reusar `coordinadora.settings.value_invalid`:** la tarjeta pide código propio, y el frontend traduce por código.
- **Un `enum` de C# para el nivel:** cambiaría el tipo del DTO, el contrato (los enums viajan por nombre) y la columna; la
  tarjeta dice que `serviceLevel` sigue siendo entero.
- **`CHECK (service_level IN (1, 22, 26))` en la tabla o migración que corrija filas:** exige migración, fallaría sobre
  filas existentes o pisaría un valor guardado (un `UPDATE` que pisa un valor cuenta como borrar; regla dura del `Up`).
- **Validar al leer, en el armador o el cotizador** (p. ej. un faltante nuevo `service_level_not_allowed`): la tarjeta dice
  que el armador manda lo guardado, y agregaría un código de `readiness` que no existe.
- **Constantes con nombre por nivel en el backend:** ver arriba (los nombres son del frontend; no se ata el 22 al recaudo).

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| Lista cerrada en el dominio usada por el validador | `src/Modules/Ai/Modules.Ai.Domain/AgentConfig.cs` l.34 (`Tones`) y `src/Modules/Ai/Modules.Ai.Application/Agents.cs` l.102-103 (`Must(… Tones.Contains …).WithMessage($"… {string.Join(", ", …)}")`) |
| Regla estática compartida dominio/validador | `src/Modules/Coordinadora/Modules.Coordinadora.Domain/CoordinadoraSettings.cs` (`ProductCodeFitsPackaging`, l.210-219, y su uso en `Update`, l.150-155) |
| Constante de código de error con su `<summary>` | `src/Modules/Coordinadora/Modules.Coordinadora.Domain/CoordinadoraErrorCodes.cs` (`SettingsProductCodeMustBeZero`) |
| Regla del validador | `src/Modules/Coordinadora/Modules.Coordinadora.Application/Settings/UpdateCoordinadoraSettings.cs` (regla de `ProductCode` con `Must`, l.44-46) |
| Pruebas unitarias del dominio | `tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests/CoordinadoraDomainTests.cs` (`AnAutomaticPackagingWithAProductCodeOtherThanZeroIsRejected`, `AnAutomaticPackagingAcceptsZeroOrNoProductCode`) |
| Pruebas unitarias del validador | `tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests/UpdateCoordinadoraSettingsValidatorTests.cs` (`FailedProperties`) |
| Pruebas de integración del `PUT` con evidencia | `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraSettingsApiTests.cs` (`AnAutomaticPackagingWithAProductCodeOtherThanZeroIs422OnTheProductCodeField`, `AnAutomaticPackagingWithProductCodeZeroSavesAndGoodsAcceptsAnyCode`) |
| Caso nulo con `readiness` | `CoordinadoraSettingsApiTests.AnAutomaticPackagingWithoutProductCodeSavesAndTheSettingsStayIncomplete` |
| Fila vieja sembrada por SQL y lo que recibe el doble | `CoordinadoraSettingsApiTests.AStoredAutomaticPackagingWithAnotherProductCodeIsReadAsIsAndTheGuideSendsIt` (`ExecuteAsync`, `world.Coordinadora.Calls`) |
| Regla documentada | `.claude/rules/coordinadora.md` (viñeta de `ubl` automática, con motivo y fecha) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: el dominio da un código (`DomainException` → 422) y el validador da el campo
  (`ValidationException` → 422 `validation.failed` con `errors`); ningún status se arma a mano en un handler.
- `CLAUDE.md` § Convenciones del backend: BFF; el 422 de validación lleva `errors`; los enums viajan por nombre (por eso no
  se convierte `serviceLevel` en enum: cambiaría el contrato).
- `CLAUDE.md` § Reglas duras: **el `Up` de una migración nunca borra datos**, y un `UPDATE` que pisa un valor guardado cuenta:
  sin migración, sin tocar filas.
- `CLAUDE.md` § Reglas duras: TDD obligatorio (RED antes que GREEN, evidencia literal); no inventar (los niveles salen del
  desplegable del owner; no se asume nada del 22 con el recaudo; DP-1 registrada).
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador hace TDD con build, unitarias e integración
  **filtrada por nombre**; nunca corre `.\scripts\test-feature.ps1` ni la suite. RED por compilación sin contenedores.
  Integración con Kiri en Windows (`-e DOCKER_HOST=npipe://./pipe/kiri`), una corrida a la vez en la máquina.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición (nunca `Set-Content` de PowerShell 5.1);
  rutas absolutas del worktree y `Set-Location` al worktree; `dotnet build … | tail` no da el exit code; `Api.exe` corriendo
  bloquea las pruebas de integración.
- `CLAUDE.md` § Cómo se escriben los mensajes: la regla de `.claude/rules/` y los comentarios tutean; código de error e
  identificadores en inglés.
- `CLAUDE.md` § `docs/estado.md`: la rama de feature no lo toca; se actualiza en `develop` al mergear.
- `.claude/rules/coordinadora.md`: no inventar el contrato de Coordinadora; el armador manda lo guardado; el recaudo nace
  apagado y `collect_on_delivery_unsupported` no se toca aquí.
- `docs/evidencia.md` del plugin `qcode-dev-ai` (0.36.0): evidencia `API` en `TestResults/evidencia/`, desde las pruebas,
  con datos de seed.

## 5. Archivos

- `src/Modules/Coordinadora/Modules.Coordinadora.Domain/CoordinadoraErrorCodes.cs` — agrega
  `SettingsServiceLevelNotAllowed = "coordinadora.settings.service_level_not_allowed"` con su `<summary>` (422, cuándo).
- `src/Modules/Coordinadora/Modules.Coordinadora.Domain/CoordinadoraSettings.cs` — agrega `AllowedServiceLevels` e
  `IsAllowedServiceLevel`, quita `ServiceLevelMax` y cambia la comprobación de `Update`.
- `src/Modules/Coordinadora/Modules.Coordinadora.Application/Settings/UpdateCoordinadoraSettings.cs` — la regla de
  `ServiceLevel` del validador pasa a `IsAllowedServiceLevel`; actualiza el `<summary>` del validador.
- `tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests/CoordinadoraDomainTests.cs` — pruebas del dominio en
  `CoordinadoraSettingsTests`.
- `tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests/UpdateCoordinadoraSettingsValidatorTests.cs` — `Command` gana
  un `int? serviceLevel = 1` opcional; pruebas del validador.
- `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraShipmentWorld.cs` — `SettingsBody` gana
  `int? serviceLevel = 1` opcional (los demás llamadores no cambian).
- `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraSettingsApiTests.cs` — pruebas del `PUT`
  (200, 422, nulo, fila vieja con cotización y guía) y la evidencia.
- `.claude/rules/coordinadora.md` — viñeta nueva con la lista, su origen, lo que no se asume y DP-1.
- `README.md` — en § Coordinadora, «Conexión» (l.~6731): `serviceLevel` dice que acepta `1`, `22` o `26` (422 con otro).

## 6. Pasos

Un solo bloque, un implementador, un commit por paso (o por par RED/GREEN). Las corridas de integración van filtradas por
nombre, una a la vez en la máquina, con Kiri:

```powershell
Set-Location "<worktree>"
dotnet test tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests -e DOCKER_HOST=npipe://./pipe/kiri --filter "FullyQualifiedName~<NombreDeLaPrueba>"
dotnet test tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests --filter "FullyQualifiedName~<Clase o prueba>"
```

El gate (`.\scripts\test-feature.ps1`) y la suite no los corre el implementador.

1. **RED de integración (la tarjeta pide la prueba primero).** En `CoordinadoraShipmentWorld.SettingsBody` agrega
   `int? serviceLevel = 1` y úsalo en el cuerpo. En `CoordinadoraSettingsApiTests` escribe la Theory
   `AServiceLevelOutsideTheClosedListIs422OnTheServiceLevelField` (`[InlineData(0)]`, `[InlineData(2)]`,
   `[InlineData(100)]`): `ArrangeAsync(configure: false)`, `PUT` con `If-Match "0"` y
   `SettingsBody(cityId, serviceLevel: level)`; escribe la evidencia con
   `ApiEvidence.WriteAsync($"Coordinadora_configuracion_nivel_servicio_{level}_422.json", request, body, response)`; afirma
   422, `code = validation.failed`, que `errors` tiene sólo la clave `serviceLevel` y que el `GET` siguiente sigue en
   `ETag "0"`. Corre filtrada: RED esperado para `0` y `2` (200 en vez de 422: los dos caben en el rango 0-99 de hoy);
   `100` ya sale 422 y verde, y así se reporta. Guarda la salida literal. (CA-2)
2. **RED/GREEN del dominio.** En `CoordinadoraSettingsTests` (`CoordinadoraDomainTests.cs`):
   - `AServiceLevelOutsideTheClosedListIsRejected` (Theory `0`, `2`, `21`, `99`, `100`, `-1`): `Update` con
     `CompleteInput() with { ServiceLevel = level }` lanza `CoordinadoraDomainException` con
     `CoordinadoraErrorCodes.SettingsServiceLevelNotAllowed`, el mensaje nombra `serviceLevel` y `Version` sigue en 0.
   - `TheServiceLevelsOfTheClosedListAndNullAreSaved` (Theory `1`, `22`, `26`, `null`): no lanza, `ServiceLevel` queda con el
     valor y `Version` en 1.
   RED por compilación (`SettingsServiceLevelNotAllowed` no existe): la evidencia es la salida de `dotnet build`, sin
   contenedores. GREEN: constante en `CoordinadoraErrorCodes`; `AllowedServiceLevels` e `IsAllowedServiceLevel` en
   `CoordinadoraSettings`; en `Update`, `if (!IsAllowedServiceLevel(input.ServiceLevel)) throw new CoordinadoraDomainException(CoordinadoraErrorCodes.SettingsServiceLevelNotAllowed, …)`
   en lugar del rango. Todavía no quites `ServiceLevelMax` (lo usa el validador). Corre `Modules.Coordinadora.UnitTests`
   filtrado por `CoordinadoraSettingsTests`. (CA-4)
3. **RED/GREEN del validador.** En `UpdateCoordinadoraSettingsValidatorTests` agrega `int? serviceLevel = 1` a `Command` (y
   al helper `FailedProperties`, sin cambiar lo que afirman las pruebas existentes):
   - `AServiceLevelOutsideTheClosedListFailsOnServiceLevel` (Theory `0`, `2`, `100`): falla sólo `ServiceLevel`.
   - `AServiceLevelOfTheClosedListOrNullPasses` (Theory `1`, `22`, `26`, `null`): sin errores.
   RED: `0` y `2` fallan por aserción (unitarias). GREEN: la regla de `ServiceLevel` pasa a
   `Must(CoordinadoraSettings.IsAllowedServiceLevel).WithMessage($"'serviceLevel' must be one of {string.Join(", ", CoordinadoraSettings.AllowedServiceLevels)}.")`
   (sin `When`: el nulo ya pasa). Quita `ServiceLevelMax` (CA-5) y confirma con una búsqueda que nada lo nombra. Vuelve a
   correr filtrada la Theory del paso 1: GREEN, y deja los tres `.json` de 422. (CA-2, CA-4, CA-5)
4. **Los tres niveles y el nulo se guardan.** En `CoordinadoraSettingsApiTests`:
   - Theory `TheServiceLevelsOfTheClosedListSave` (`[InlineData(1)]`, `[InlineData(22)]`, `[InlineData(26)]`):
     `ArrangeAsync(configure: false)`, `PUT` con `If-Match "0"` y `SettingsBody(cityId, serviceLevel: level)`; escribe
     `ApiEvidence.WriteAsync($"Coordinadora_configuracion_nivel_servicio_{level}_200.json", …)`; afirma 200, `ETag "1"` y que
     el `GET` devuelve `serviceLevel = level`.
   - `AServiceLevelNullSavesAndTheSettingsStayIncomplete`: `PUT` con `serviceLevel: null` → 200, `serviceLevel` nulo en la
     respuesta y `readiness.missingCodes` contiene `sender_incomplete`.
   Son guardas de regresión: pueden salir verdes desde el principio (`22` y `26` ya cabían en 0-99), y así se reporta.
   Corre filtradas. (CA-1, CA-3)
5. **La fila vieja se lee y se manda igual.** En `CoordinadoraSettingsApiTests` escribe
   `AStoredServiceLevelOutsideTheListIsReadAsIsAndTheQuoteAndTheGuideSendIt`: `ArrangeAsync()` (configurada); siembra de
   prueba (no migración) con
   `ExecuteAsync(world.ConnectionString, "UPDATE coordinadora.settings SET service_level = 5 WHERE connection_id = @id", ("id", world.ConnectionId))`;
   el `GET` responde 200 con `serviceLevel = 5` y `readiness.complete = true`; `POST {ShipmentRoute}/quote` llega al doble
   como `Cotizador.cotizar` con `params.p.nivel_servicio = [5]` (afirma sólo el cuerpo que recibió el doble, no el status
   de la cotización: su respuesta no está verificada, V-4); `POST {ShipmentRoute}` llega como `Guias.generarGuia` con
   `params.nivel_servicio = 5` (número); y un `PUT` con `serviceLevel: 5` y el `ETag` vigente responde 422 con
   `errors.serviceLevel`. Debe salir verde sin tocar el armador: si sale roja, es un hallazgo, no se «arregla» en el armador.
   Corre filtrada. (CA-6, CA-7)
6. **Documentar.** En `.claude/rules/coordinadora.md` agrega una viñeta: el nivel de servicio (`serviceLevel`,
   `nivel_servicio`) es una lista cerrada `1`, `22`, `26` (`CoordinadoraSettings.AllowedServiceLevels`, una sola fuente para
   `Update` y el validador; código `coordinadora.settings.service_level_not_allowed`); sale del desplegable que el owner pegó
   el 2026-12-17, no de la documentación de Coordinadora; los nombres (Estándar, Recaudo contra entrega, Entrega mismo día)
   los pone el frontend; no se asume relación del `22` con `collectOnDelivery` ni con `collect_on_delivery_unsupported`; una
   fila vieja con otro nivel no se migra y el armador la manda; DP-1 abierta. En `README.md` (§ Coordinadora, «Conexión»)
   di que `serviceLevel` acepta `1`, `22` o `26`. Commit `docs:`. (CA-8)
7. **Cierre del bloque.** `dotnet build` de `src/Api` sin errores `CS****`; `Modules.Coordinadora.UnitTests` completo; la
   clase `CoordinadoraSettingsApiTests` una vez completa (filtrada por clase); `git diff develop --stat` sin migraciones ni
   cambios en `CoordinadoraGuideBuilder.cs`, `CoordinadoraDtos.cs`, `CoordinadoraEndpoints.cs`, `CoordinadoraDbContext.cs`
   ni `ValidationErrorKeys.snapshot.txt` (CA-7, CA-9); `git status --short` también en el checkout principal.

**Archivos de evidencia** (en `TestResults/evidencia/` de la raíz del worktree, contrato `{ prueba, peticion, respuesta }`
de `docs/evidencia.md`, escritos por `ApiEvidence.WriteAsync`, sólo datos del harness):

- `Coordinadora_configuracion_nivel_servicio_0_422.json`, `Coordinadora_configuracion_nivel_servicio_2_422.json`,
  `Coordinadora_configuracion_nivel_servicio_100_422.json` — Theory
  `AServiceLevelOutsideTheClosedListIs422OnTheServiceLevelField` (pasos 1 y 3).
- `Coordinadora_configuracion_nivel_servicio_1_200.json`, `Coordinadora_configuracion_nivel_servicio_22_200.json`,
  `Coordinadora_configuracion_nivel_servicio_26_200.json` — Theory `TheServiceLevelsOfTheClosedListSave` (paso 4).

## 7. Atajos prohibidos

- Cambiar sólo el validador con una lista literal y dejar el rango 0-99 en el dominio, o escribir la lista dos veces
  (dominio y validador, o un literal en el `WithMessage`).
- Validar sólo en el dominio (422 sin `errors`).
- Reusar `coordinadora.settings.value_invalid` en vez del código propio.
- Validar, corregir o «normalizar» el nivel al leer: en el armador, en el cotizador, en `MissingForShipping` o en el DTO.
- Migrar, corregir o borrar configuraciones guardadas, o agregar un `CHECK` a `coordinadora.settings`.
- Cambiar el tipo de `serviceLevel` (enum, texto) o devolver los nombres de los niveles.
- Atar el nivel `22` a `collectOnDelivery` o a `collect_on_delivery_unsupported`, o nombrarlo así en el código.
- Probar sólo el status HTTP: el 422 afirma `code = validation.failed`, la clave `errors.serviceLevel` y que la versión no
  cambió; la fila vieja afirma lo que recibió el doble.
- Una prueba tautológica: los valores esperados son los literales de la tarjeta (`1`, `22`, `26`; `0`, `2`, `100`), no
  `AllowedServiceLevels` leído en la prueba.
- Estubar una respuesta de `Cotizador.cotizar` con una forma inventada para que la cotización salga 200 (V-4 abierta).
- Evidencia tomada a mano (un `curl`, Postman o una captura del agente): la dejan las pruebas.
- Datos reales en una captura o un `.json`: sólo datos de seed del harness.

## 8. Lo que queda al criterio del implementador

- El texto en inglés del mensaje de la excepción y del `<summary>` del código nuevo (que nombren `serviceLevel` y los
  valores aceptados, armados desde `AllowedServiceLevels`).
- Si `IsAllowedServiceLevel` usa `Contains` sobre la lista o un `switch`/patrón, siempre que la lista siga siendo la única
  fuente.
- Si el caso nulo del paso 4 va en la Theory de los 200 o en una prueba aparte.
- Los nombres de los helpers privados de las pruebas, siguiendo los vecinos.
