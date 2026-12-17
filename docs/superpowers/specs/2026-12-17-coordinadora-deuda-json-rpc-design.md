# Coordinadora: deuda del cliente JSON-RPC de guías — diseño

Tarjeta: [532 - [backend] Coordinadora: deuda del cliente JSON-RPC](https://trello.com/c/5VDAQu5n) (clase compleja, tipo Deuda).
Rama: `feature/coordinadora-deuda-json-rpc` (desde `develop` 3ba85d1fd). Viene de la revisión de la tarjeta 531, cuyo spec es
[`2026-12-17-coordinadora-guias-json-rpc-design.md`](2026-12-17-coordinadora-guias-json-rpc-design.md) (en adelante, «el spec
origen»). Este spec corrige su CA-4 (un `error` con 5xx ya no es rechazo) y su paso 10 (la prueba `TheRecipientNitKeepsItsDigitsOrZero`).

## 1. Qué y por qué

La tarjeta 531 pasó el cliente de guías a JSON-RPC y su revisión final dejó diez deudas. La más seria es de plata: un `error`
JSON-RPC que llega con HTTP 5xx hoy es `Rejected` y libera el pedido; si Coordinadora alcanzó a crear la guía antes de fallar, el
siguiente «Generar guía» crea otra y Coordinadora cobra las dos. Las demás son de higiene del texto externo (código sin limpiar,
PDF sin comprobar, enmascarado que ensucia el mensaje, número de guía sin validar que va al nombre del archivo), de estructura
(dos clasificadores casi iguales, un campo muerto en un puerto, comentarios viejos), de pruebas que faltan y de nombre
(`LabelFormat` guarda el `id_rotulo`).

Prototipo: no aplica: sin UI
Necesidad: ninguna
Evidencia: ninguna — no cambian rutas, cuerpos ni nombres JSON hacia `qep-frontend` (`labelFormat` se conserva; tarjeta 533 del
frontend). Lo único distinto que el frontend puede ver son valores dentro de campos que ya existen: una guía con 5xx y `error`
queda `Unknown` (ya la pinta con «Resolver»), un `errorCode` externo sucio llega como `error`, `/label` con 5xx y `error` responde
`503 coordinadora.unavailable` en vez de `422 coordinadora.carrier_rejected`, y un `labelFormat` viejo que no es el número del
rótulo responde el `422 coordinadora.settings.value_invalid` que hoy ya sale sin `labelFormat`.

### Criterios de aceptación

Copiados de la tarjeta (pendientes y criterios), uno por CA:

- **CA-1 — 5xx con `error` no libera el pedido.** Un `error` JSON-RPC con HTTP 5xx hoy es `Rejected` y libera el pedido
  (`CreateGuideAsync`); antes un Fault de servidor quedaba `Unknown`. Si Coordinadora creó la guía y contesta 5xx con `error`,
  saldría una segunda guía cobrada. Decidir si los códigos reservados de servidor de JSON-RPC 2.0 (-32603 y -32000 a -32099) o
  todo 5xx con `error` quedan `Unknown`; hoy es regla en `.claude/rules/coordinadora.md` (l.24-25), cambiarlo cambia la regla.
- **CA-2 — el código externo se limpia.** `error.code` externo llega sin limpiar a `error_code`, al DTO, a la auditoría y al detalle
  del 422 del rótulo (`GuideRejected`, `LabelRejected`): pasarlo por el mismo `SafeCode`/recorte (en JSON-RPC `code` es un número).
- **CA-3 — el PDF es un PDF.** `DecodePdf` ya no comprueba que sea PDF: volver a exigir el prefijo `%PDF`.
- **CA-4 — el enmascarado no ensucia.** `CleanMessage` enmascara `credentials.GuidesUser` en todo el mensaje (usuario corto/común
  deja `error_detail` lleno de `***`) y compara el hash sólo en minúsculas: enmascarar el hash en mayúsculas y que un usuario corto
  no vuelva ilegible el mensaje.
- **CA-5 — el número de guía se valida.** El número de guía de la respuesta no se valida con `^[0-9A-Za-z-]+$` como el `/resolve`
  manual y va al nombre del archivo (`LabelFileName`, Content-Disposition): validarlo antes de usarlo.
- **CA-6 — un solo clasificador.** `PrintLabelAsync` repite la clasificación de `CreateGuideAsync` y `GuideRejected`/`LabelRejected`
  son casi iguales: un solo clasificador de respuestas JSON-RPC.
- **CA-7 — sin `Today`.** `CoordinadoraShipmentInput.Today` (`CoordinadoraPorts.cs`) sin uso en el armador; lo llena un adaptador
  de Bootstrapper/Quotations: quitarlo en esos módulos; nada lo llena.
- **CA-8 — comentarios al día.** Comentarios con `Guias_generarGuia` en `CoordinadoraDtos.cs:86` y `CreateCoordinadoraShipment.cs:31`:
  ponerlos al día; ningún comentario de `src/` dice `Guias_generarGuia`.
- **CA-9 — pruebas que faltan.** Falta prueba HTTP (integración) del 422 `not_ready` del `POST` y del `ready: false` del `preview`
  con contraentrega y recaudo prendido, y la prueba `TheRecipientNitKeepsItsDigitsOrZero` que nombra el paso 10 del spec origen
  (el comportamiento ya está cubierto en `CoordinadoraGuideBuilderTests.cs:73` y `:245`).
- **CA-10 — `LabelFormat` se llama como lo que guarda.** `LabelFormat`/`labelFormat`/columna `label_format` ahora guarda el
  `id_rotulo` de `Guias.imprimirRotulos`. Renombrar el concepto o migrar sin perder datos; `LabelFormat` se llama como lo que
  guarda, sin perder datos de tenants existentes.

Decisiones pendientes del owner (tarjeta): ninguna; el renombre y la política del 5xx se deciden aquí (§2).

## 2. Diseño

Todo queda en el módulo `Coordinadora`, más el retiro de `Today` del puerto de Quotations (CA-7). **No hay migración nueva**
(decisión D-3). No cambia ninguna ruta, ningún nombre JSON, ningún código de error ni el contrato de `QuoteAsync` (AGS).

### D-1. Política del 5xx (CA-1): todo 5xx de guías es `Unknown`, con o sin `error`

**Decisión:** en el servidor de guías, una respuesta con HTTP 5xx es «sin respuesta utilizable» **siempre**, traiga o no un `error`
JSON-RPC: `generarGuia` → `Transient("http_<status>")` → fila `Unknown`, pedido retenido, una sola llamada; `imprimirRotulos` →
`503 coordinadora.unavailable`. Un `error` (objeto) con HTTP 2xx o 4xx sigue siendo rechazo, y también `result.error: true`.

**Por qué:** un 5xx dice que el servidor falló, y puede haber fallado **después** de crear la guía; la regla del módulo es «nunca
reenviar» porque Coordinadora no tiene idempotencia y cobra cada guía. Dejar `Unknown` un rechazo de verdad cuesta un clic de
«Resolver»; liberar una guía creada cuesta dinero. La señal es el status HTTP, que no depende de cómo numere sus códigos el
servidor PHP de Coordinadora.

**Descartado:** usar sólo los códigos reservados de JSON-RPC 2.0 (-32603, -32000 a -32099). No hay evidencia de qué códigos manda
Coordinadora (el único visto es `0`, con HTTP 200, en la prueba del owner) y un 5xx con `code: 0` volvería a liberar el pedido.
Tampoco se trata como `Unknown` un -32603 con HTTP 200: la tarjeta deja el 2xx/4xx con `error` como rechazo y no hay evidencia
de que Coordinadora lo use.

**Dónde:** en el clasificador de guías (D-6), **no** en `SendAsync`. `SendAsync` (transporte) no cambia, y con él `QuoteAsync`,
que sigue leyendo un 5xx con `error` como rechazo de la cotización (lectura sin costo, fuera de la tarjeta). La regla
`.claude/rules/coordinadora.md` (viñeta «No hay reenvío de una guía»), el README § Integración con Coordinadora (l.6755) y el CA-4
del spec origen se corrigen en el bloque C.

### D-2. Higiene del texto externo (CA-2 a CA-5), en `CoordinadoraApiClient` (Infrastructure)

- **Código (CA-2):** el `code` del `error` (o el literal `error` de `result.error`) pasa por `SafeCode` (ya existe, l.160:
  `^[A-Za-z0-9_.-]{1,32}$` o el literal `error`) **antes** de construir `CoordinadoraGuideOutcome.Rejected` y antes del mensaje de
  `CoordinadoraDomainException(CarrierRejected, …)` del rótulo. Un `code` numérico (`-32602`) entra tal cual porque `JsonText` lo
  da como texto. Así `error_code`, `CoordinadoraShipmentDto.ErrorCode`, la auditoría (`CoordinadoraShipmentSupport.Audit` lee la
  fila) y el detalle del 422 reciben el mismo valor que el log. `MarkRejected` sigue recortando a 100.
- **PDF (CA-3):** `DecodePdf` (l.401) devuelve los bytes sólo si decodifican y empiezan con `%PDF` (los bytes `25 50 44 46`). Lo
  demás es `null`: en `generarGuia` la guía queda `Created` sin rótulo guardado (como hoy con base64 roto); en `imprimirRotulos`
  es `503 coordinadora.unavailable` («sin PDF»), como hoy sin `rotulos`.
- **Enmascarado (CA-4):** `CleanMessage` (l.379) cambia en dos cosas.
  - El hash de la `clave` se reemplaza **sin distinguir mayúsculas** (`StringComparison.OrdinalIgnoreCase`).
  - `GuidesUser` se reemplaza **sólo como palabra entera**: una aparición cuyo carácter anterior y siguiente no es letra, dígito,
    `.`, `_`, `-` ni `@` (o es el borde del texto), sin distinguir mayúsculas. «ana» enmascara «para ana» y no «Mañana».
  - La contraseña de guías, el `apikey` y la clave del AGS siguen reemplazándose como subcadena (`Ordinal`): son secretos y un
    `***` de más es preferible a uno de menos. El orden sigue siendo hash primero.
- **Número de guía (CA-5):** el `codigo_remision` sólo deja la guía `Created` si cumple la misma regla que el `/resolve`
  (`ResolveCoordinadoraShipmentValidator`, l.107-111: no vacío, hasta `GuideNumberMaxLength` = 30, `^[0-9A-Za-z-]+$`). Si no la
  cumple es `Transient("invalid_response")` → `Unknown`: la guía pudo crearse y no se reenvía; una persona la resuelve con un número
  válido. No se recorta (hoy `MarkCreated` recortaría a 30 un número más largo y guardaría otro número). Se usa `invalid_response`,
  un valor que ya existe, para no darle al frontend un `errorCode` nuevo.
  - La regla vive una vez, en el dominio: `CoordinadoraShipment.GuideNumberPattern` (`"^[0-9A-Za-z-]+$"`) y
    `CoordinadoraShipment.IsValidGuideNumber(string?)` (patrón y largo). El validador del `/resolve` pasa a
    `.Matches(CoordinadoraShipment.GuideNumberPattern)`, sin cambiar su clave ni su mensaje.
  - `LabelFileName` no cambia: sus dos escritores (`MarkCreated` desde el cliente y `ResolveExists` desde el `/resolve`) ya validan.

### D-3. Renombre de `LabelFormat` (CA-10): el concepto sí, la columna y el JSON no

**Decisión:** el concepto pasa a llamarse **`LabelId`** (el `id_rotulo`) en todo el código C#; el nombre JSON `labelFormat`, la
clave `labelFormat` del mapa `errors` del 422 y la columna `label_format` se conservan. **Sin migración.**

| Pieza | Hoy | Queda |
| --- | --- | --- |
| Dominio `CoordinadoraSettings` | `LabelFormat`, `LabelFormatMaxLength` | `LabelId`, `LabelIdMaxLength` (50) |
| `CoordinadoraSettingsInput` (Domain) | `LabelFormat` | `LabelId` |
| `UpdateCoordinadoraSettingsCommand` (Application) | `LabelFormat` | `LabelId` |
| Validador | `RuleFor(c => c.LabelFormat)` | `RuleFor(c => c.LabelId)….OverridePropertyName("labelFormat")` |
| `CoordinadoraSettingsDto` (Application) | `LabelFormat` | `[property: JsonPropertyName("labelFormat")] string? LabelId` |
| `CoordinadoraSettingsRequest` (Api) | `LabelFormat` | `[property: JsonPropertyName("labelFormat")] string? LabelId` |
| `CoordinadoraDbContext` | `HasColumnName("label_format")` | igual, sobre `LabelId`, con un comentario de por qué |
| Mensajes de `Invalid(...)` | `'labelFormat'` | igual: nombran el campo que la pantalla manda |

El motivo de cada atributo se escribe en el DTO y en el request (regla BFF del `CLAUDE.md`): «el JSON conserva `labelFormat` porque
es el contrato con la pantalla (tarjeta 533); el valor es el `id_rotulo`». El precedente de `[property: JsonPropertyName(…)]` en un
DTO es `src/Modules/Hr/Modules.Hr.Application/HrDtos.cs:111`.

**Por qué no se renombra la columna:** `.claude/rules/build-y-despliegue.md` exige expand/contract porque durante el rollout pods
viejos atienden contra el esquema nuevo. Un `RenameColumn` en un solo `Up` deja a los pods viejos leyendo `label_format`, que ya no
existe: la pantalla de configuración y cada guía (`CoordinadoraShipmentSupport.LoadAsync` lee la configuración) darían 500 hasta
que termine el rollout, o habría que desplegar con corte. Hacerlo bien son dos versiones (agregar y copiar, luego quitar), con un
`UPDATE` de copia que el owner tiene que revisar, para un nombre que ningún consumidor ve: el mapeo `HasColumnName` ya lo aísla.
Si algún día el owner quiere la columna renombrada, va con su propio spec de expand/contract.

**Sin migración, y si EF pide una:** el renombre de la propiedad no cambia tabla, columna, tipo ni largo, así que se espera que
`CoordinadoraInfrastructureTests.TheModelHasNoChangesPendingAMigration` siga en verde. Si se pone en rojo, el implementador genera
la migración con el comando de la regla de build y la mira: si su `Up` y su `Down` están vacíos (sólo cambia el snapshot), se
conserva con el nombre `RenameLabelFormatPropertyToLabelId` y se lista en el comentario de cierre para que el owner revise el `Up`
antes del merge; si trae **cualquier** operación, no se commitea y se reporta. Nunca se edita el snapshot a mano.

**Valores guardados que no son un `id_rotulo` (p. ej. `PDF`, del tiempo en que el campo era `formato_impresion`):** no se tocan
(un `Up` nunca pisa datos). Se frenan al usarlos: el dominio gana `CoordinadoraSettings.LabelIdForPrinting()`, que devuelve el
`id_rotulo` si es sólo dígitos y si no (vacío o no numérico) lanza
`CoordinadoraDomainException(CoordinadoraErrorCodes.SettingsValueInvalid, …)` con un mensaje que nombra `labelFormat` y dice que
debe ser el número del rótulo de la cuenta. `GetCoordinadoraLabelHandler` (l.106-116) reemplaza su comprobación de vacío por esa
llamada: es el mismo 422 que hoy sale sin `labelFormat` (el código no cambia) y no se llama a Coordinadora. «Sólo dígitos» sale de
la única evidencia del contrato (`"58"` en la prueba del owner); si la tarjeta 179 muestra un `id_rotulo` con letras, la regla se
ensancha.

**Descartado:**

- **Validar el formato en el `PUT` de la configuración.** Daría el error en el campo, pero un tenant con `PDF` guardado no podría
  guardar ningún otro cambio de la pantalla hasta borrarlo, y el `PUT` cambiaría de comportamiento mientras corre la tarjeta 533
  del frontend. Se deja anotado para el cierre (§8).
- **`RenameColumn` en un `Up`.** Rompe pods viejos (arriba).
- **Cambiar el nombre JSON a `labelId`.** Contrato con el frontend; la tarjeta 533 dice que no cambia.
- **Un `UPDATE … SET label_format = NULL WHERE label_format !~ '^[0-9]+$'`.** Pisa valores guardados: prohibido en un `Up`.

### D-4. Retiro de `Today` (CA-7)

`Today` sale de `CoordinadoraShipmentInput` (`Modules.Coordinadora.Application/CoordinadoraPorts.cs:78`), del adaptador
`CoordinadoraOrderSource.Translate` (`src/Bootstrapper/CoordinadoraAdapters.cs:89`) y del contrato de Quotations
`ExternalShippingOrder` (`Modules.Quotations.Application/IExternalOrderShipping.cs:37`), que sólo lo llenaba para Coordinadora.
`ExternalOrderShippingService` deja de pedir `ITenantClock` (su único uso era `calendar.Today`, l.78 y l.86); el registro
`AddScoped<IExternalOrderShipping, ExternalOrderShippingService>()` (`QuotationsRegistration.cs:182`) no cambia. Los comentarios
`<paramref name="Today"/>` de los dos records salen. `SiigoOrderSource` usa otro contrato (`IExternalOrderInvoicing`) y no se toca.

### D-5. Comentarios (CA-8)

`CoordinadoraDtos.cs:86` dice «el `params` de `Guias.generarGuia` sin credenciales» y `CreateCoordinadoraShipment.cs:31-32` dice
`Guias.generarGuia`, y que un 5xx (con o sin `error`) es `Unknown` (D-1). Comprobación: una búsqueda de `Guias_` en `src/` sin
resultados.

### D-6. Un solo clasificador JSON-RPC de guías (CA-6), en `CoordinadoraApiClient`

Hoy `CreateGuideAsync` (l.183-229) y `PrintLabelAsync` (l.249-285) repiten la lectura de `error`/`result`, y `GuideRejected`
(l.139) y `LabelRejected` (l.288) repiten el log y la limpieza. Queda:

- **Un clasificador privado** que recibe el `Reply` y la operación y devuelve una de tres respuestas (un tipo privado del cliente;
  la forma exacta es del implementador, §8):
  - **sin respuesta** con su motivo: transitorio de `SendAsync`, **status 5xx (D-1)**, cuerpo que no es JSON (`invalid_response`
    en 2xx, `http_<status>` si no), raíz que no es objeto, o `result` que no es objeto;
  - **rechazo** con el código ya pasado por `SafeCode` y el mensaje ya limpio (`CleanMessage`): un `error` que es un objeto JSON, o
    `result.error: true` con `result.errorMessage`;
  - **resultado**: el objeto `result` (una copia que sobreviva al `JsonDocument`, o un `JsonNode`).
- **Un solo punto de log por desenlace**: el rechazo escribe `LogCallRejected` (código seguro, longitud del mensaje limpio) y la
  falla `LogCallFailed`, con la operación como argumento. `GuideRejected`, `GuideFailed` y `LabelRejected` desaparecen o se
  reducen a mapear la respuesta clasificada al tipo de cada operación, sin repetir limpieza ni log.
- Cada operación sólo hace lo suyo: `generarGuia` lee `codigo_remision` (D-2) y `pdf_rotulo`; `imprimirRotulos` lee `rotulos`
  (`no_label` → 503 si no hay PDF). El mapeo de errores al exterior no cambia, salvo lo que fijan D-1 y D-2.
- `QuoteAsync` **no** pasa por este clasificador: el AGS tiene otra semántica (un 4xx sin JSON es rechazo, V-4 sigue abierta) y la
  tarjeta no lo pide.

**Descartado (camino corto):** cambiar `5xx` y `SafeCode` en los dos métodos por separado y dejar la duplicación. Es el atajo de
copiar un cuerpo de clasificador a otro: la próxima regla (como D-1) se volvería a aplicar en uno solo. Tampoco se mueve la regla
del 5xx a `SendAsync`: cambiaría la cotización sin que nadie lo pidiera.

### D-7. Pruebas que faltan (CA-9)

- `CoordinadoraGuideBuilderTests.TheRecipientNitKeepsItsDigitsOrZero` (teoría) reemplaza a `AMissingIdentificationTravelsAsZero`
  (l.240): `"900123456-7"` → `"900123456"`, `null` → `"0"`. La aserción de l.73 en `AReadyOrderBuildsTheGuideWithTheContractFieldsOnly`
  se queda.
- Dos pruebas de integración en `CoordinadoraShipmentApiTests`, con un mundo que prende `collectOnDelivery` por el `PUT` real y
  crea el pedido con `paymentMode = "CashOnDelivery"` (`CreateOrderRequest.PaymentMode`, `OrdersDtos.cs:255`): el `POST` responde
  `422 coordinadora.shipment.not_ready` con `collect_on_delivery_unsupported` en `details.missing` y sin llamar; el `preview`
  responde `ready: false` con ese código. Prender el recaudo en una prueba es la excepción que ya admite la regla del módulo
  («ninguna prueba ni seed lo prende salvo la que prueba el bloqueo»): sólo en la base del contenedor y sin llamar a Coordinadora.

### Lo que no cambia

Rutas, DTO JSON, estados, códigos de error, `CreateCoordinadoraShipmentHandler` (ya guarda `Transient` como `Unknown`), las
auditorías, el candado, `QuoteAsync`, `SendAsync`, `TrackAsync`/`CancelGuideAsync` (V-5) y las columnas de la base.

## 3. Código a imitar

| Pieza | Archivo del repo que ya hace lo mismo |
| --- | --- |
| Código externo filtrado para el log | `src/Modules/Coordinadora/Modules.Coordinadora.Infrastructure/Api/CoordinadoraApiClient.cs` (`SafeCode`, l.160) |
| Lectura de `error`/`result` JSON-RPC y log sin texto libre | `CoordinadoraApiClient.CreateGuideAsync` (l.166-230) y `[LoggerMessage]` (l.151-164) |
| Regla del número de guía | `src/Modules/Coordinadora/Modules.Coordinadora.Application/Shipments/CoordinadoraShipmentWrites.cs` (`ResolveCoordinadoraShipmentValidator`, l.107-111) |
| Constantes y regla en el dominio del envío | `src/Modules/Coordinadora/Modules.Coordinadora.Domain/CoordinadoraShipment.cs` (`GuideNumberMaxLength`, `ErrorDetailMaxLength`) |
| 422 de configuración con el código que ya existe | `src/Modules/Coordinadora/Modules.Coordinadora.Domain/CoordinadoraSettings.cs` (`Invalid` → `SettingsValueInvalid`) |
| Nombre JSON distinto del nombre C# en un DTO | `src/Modules/Hr/Modules.Hr.Application/HrDtos.cs:111` (`[property: JsonPropertyName("short")]`) |
| Clave del 422 distinta del nombre de la propiedad | `UpdateCoordinadoraSettings.cs` (`CoordinadoraPackageInputValidator`, `OverridePropertyName`) |
| Guarda de las claves del mapa `errors` | `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeyTests.cs` (`EveryValidatorRuleKeepsItsHttpKey`) y su `ValidationErrorKeys.snapshot.txt` (l.349) |
| Guarda de «el modelo no pide migración» | `tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests/CoordinadoraInfrastructureTests.cs` (`TheModelHasNoChangesPendingAMigration`) |
| Prueba del cliente con handler falso y logger capturador | `tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests/CoordinadoraApiClientTests.cs` (`CoordinadoraHttpStub`, `CapturingLogger`, `AssertNoSecrets`) |
| Respuesta JSON-RPC de error con status | `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/FakeCoordinadoraApi.cs` (`JsonRpcError(code, message, status)`) |
| Prueba de punta a punta de `Unknown` sin reenvío | `CoordinadoraShipmentApiTests.A5xxLeavesTheGuideUnknownWithoutResendingAndResolveExistsCreatesIt` |
| 422 `not_ready` con `details.missing` | `CoordinadoraShipmentApiTests.AnOrderThatIsNotReadyAnswers422WithEveryMissingCodeAndNoCall` |
| Configuración guardada por el `PUT` real en el mundo | `CoordinadoraShipmentWorld.SaveLabelFormatAsync` y `SettingsBody` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: **el `Up` de una migración nunca borra ni pisa datos** (D-3: sin migración; los valores viejos no se
  reescriben). **No inventar** (el `id_rotulo` sin valor por defecto; la regla de dígitos dice de dónde sale). **La autoridad es el
  código** (el spec origen, la regla y el README se corrigen). **TDD** con evidencia literal de RED y GREEN. **Commits** con
  `Session:` y `Co-Authored-By:`. **Nunca imprimir un secreto.**
- `CLAUDE.md` § Convenciones del backend: **BFF** (el nombre JSON no cambia y el motivo se escribe en el DTO); **ningún status HTTP a
  mano**: el 422, el 503 y el 409 salen de excepciones con códigos que ya existen, mapeadas en `src/Api/ApiExceptionHandler.cs`;
  **un caso de uso con texto libre lleva validador** (el `labelFormat` conserva su clave).
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición; rutas absolutas del worktree y `Set-Location`;
  `dotnet build | tail` esconde el exit code; `Api.exe` bloquea el build de integración.
- `.claude/rules/coordinadora.md`: **no hay reenvío de una guía** (D-1 la endurece y la reescribe); **`error_detail` lleva datos del
  destinatario y el log sólo la longitud** (D-2, D-6); **el recaudo nace apagado** (D-7 lo prende sólo en la prueba del bloqueo);
  **el `id_rotulo` no se inventa** (D-3).
- `.claude/rules/build-y-despliegue.md`: **toda migración es expand/contract** (motivo de no renombrar la columna, D-3); **las
  migraciones se generan con el factory de diseño** (si EF pidiera una); **un log nuevo con argumento calculado rompe el build**
  (`CA1873`: el código seguro y la longitud van en variables locales antes del `Log…`).
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica nueva va en unitarias; la integración sólo para lo que cruza HTTP y base
  (D-7, el `labelFormat` viejo, el 5xx de punta a punta, el nombre JSON); en Windows la integración lleva
  `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `.claude/rules/sql-entre-modulos.md`: no aplica: ningún adaptador lee `label_format` ni las columnas de Quotations por nombre (el
  retiro de `Today` es de un record en memoria, no de SQL).
- `CLAUDE.md` § Verificación y § Ejecución de planes por bloques: el implementador corre build, unitarias e integración **filtrada
  por nombre**, nunca `.\scripts\test-feature.ps1`; nunca dos corridas de integración a la vez.
- `docs/estado.md` y su registro **no se tocan en la rama**.

## 5. Archivos

Producción:

- `src/Modules/Coordinadora/Modules.Coordinadora.Infrastructure/Api/CoordinadoraApiClient.cs` — clasificador único (D-6), 5xx sin
  respuesta (D-1), `SafeCode` en el código del rechazo (D-2), `%PDF` en `DecodePdf`, `CleanMessage` con hash sin mayúsculas y usuario
  por palabra, número de guía validado; comentario de la clase al día.
- `src/Modules/Coordinadora/Modules.Coordinadora.Domain/CoordinadoraShipment.cs` — `GuideNumberPattern` e `IsValidGuideNumber`.
- `src/Modules/Coordinadora/Modules.Coordinadora.Application/Shipments/CoordinadoraShipmentWrites.cs` — el validador del `/resolve`
  usa `CoordinadoraShipment.GuideNumberPattern`.
- `src/Modules/Coordinadora/Modules.Coordinadora.Domain/CoordinadoraSettings.cs` — `LabelId`, `LabelIdMaxLength`,
  `CoordinadoraSettingsInput.LabelId` y `LabelIdForPrinting()`.
- `src/Modules/Coordinadora/Modules.Coordinadora.Application/Settings/UpdateCoordinadoraSettings.cs` — comando `LabelId` y
  validador con `OverridePropertyName("labelFormat")`.
- `src/Modules/Coordinadora/Modules.Coordinadora.Application/Settings/CoordinadoraSettingsSupport.cs` — `ToDtoAsync` pasa `LabelId`.
- `src/Modules/Coordinadora/Modules.Coordinadora.Application/CoordinadoraDtos.cs` — `CoordinadoraSettingsDto.LabelId` con
  `JsonPropertyName("labelFormat")` y su motivo; comentario de l.86 (CA-8).
- `src/Modules/Coordinadora/Modules.Coordinadora.Api/CoordinadoraEndpoints.cs` — `CoordinadoraSettingsRequest.LabelId` con
  `JsonPropertyName("labelFormat")` y el paso al comando.
- `src/Modules/Coordinadora/Modules.Coordinadora.Infrastructure/Persistence/CoordinadoraDbContext.cs` — `LabelId` mapeado a
  `label_format`, con el comentario de D-3.
- `src/Modules/Coordinadora/Modules.Coordinadora.Application/Shipments/CoordinadoraShipmentReads.cs` — `GetCoordinadoraLabelHandler`
  usa `LabelIdForPrinting()`.
- `src/Modules/Coordinadora/Modules.Coordinadora.Application/Shipments/CreateCoordinadoraShipment.cs` — comentario de l.31-32.
- `src/Modules/Coordinadora/Modules.Coordinadora.Application/CoordinadoraPorts.cs` — `CoordinadoraShipmentInput` sin `Today`.
- `src/Bootstrapper/CoordinadoraAdapters.cs` — `Translate` sin `order.Today`.
- `src/Modules/Quotations/Modules.Quotations.Application/IExternalOrderShipping.cs` — `ExternalShippingOrder` sin `Today`;
  `ExternalOrderShippingService` sin `ITenantClock`.

Pruebas:

- `tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests/CoordinadoraApiClientTests.cs` — pruebas de D-1, D-2 y D-6; la teoría
  `AJsonRpcErrorOnCreateIsARejectionWithItsMessage` pasa de 200/500 a 200/400; `ARejectionThatRepeatsTheRecipientNeverPutsItInTheLog`
  afirma además `Rejected.Code == "error"`.
- `tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests/CoordinadoraDomainTests.cs` — `IsValidGuideNumber`, `LabelId` (renombre
  en l.64-68) y `LabelIdForPrinting`.
- `tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests/CoordinadoraGuideBuilderTests.cs` — `TheRecipientNitKeepsItsDigitsOrZero`;
  el helper `Order(...)` sin la fecha.
- `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraShipmentApiTests.cs` — 5xx con `error` de punta a
  punta, `labelFormat` viejo, contraentrega con recaudo en `POST` y `preview`.
- `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraSettingsApiTests.cs` — el valor viaja como
  `labelFormat` en el `PUT` y el `GET`, y su 422 de largo lleva la clave `labelFormat`.
- `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraShipmentWorld.cs` — `ArrangeAsync` y
  `CreateOrderAsync` aceptan contraentrega y recaudo; `SettingsBody` acepta `collectOnDelivery`.
- `tests/Bootstrapper/Bootstrapper.UnitTests/CoordinadoraOrderSourceTests.cs` — sin `Today` (l.20 y l.35).
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ExternalOrderShippingServiceTests.cs` — sin `Today` (l.57-58) ni
  `FixedTenantClock` en `Service(...)`.

Documentación (bloque C):

- `.claude/rules/coordinadora.md` — viñeta «No hay reenvío» (5xx con o sin `error` → `Unknown`), y en la primera viñeta que
  `labelFormat` es `LabelId` en el código y debe ser numérico.
- `README.md` § Integración con Coordinadora — l.6732 (`labelFormat` numérico, valor viejo → 422) y l.6755 (5xx con `error`).
- `docs/superpowers/specs/2026-12-17-coordinadora-guias-json-rpc-design.md` — nota en CA-4 y en el paso 10 que enlaza este spec.
- `docs/superpowers/specs/2026-11-21-integracion-coordinadora-design.md` — §5.4 paso 5 (l.220-223), nota que enlaza este spec.

## 6. Pasos

Tres bloques, un implementador por bloque (`CLAUDE.md` § Ejecución de planes por bloques); cada paso es un commit. RED de
compilación cuando la prueba usa una firma que no existe (evidencia: la salida del build). Las unitarias se filtran por nombre
(`dotnet test tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests --filter "FullyQualifiedName~<Prueba>"`); la integración,
también por nombre, una corrida a la vez (`Get-Process testhost, dotnet` antes), con `-e DOCKER_HOST=npipe://./pipe/kiri`. Nunca
`.\scripts\test-feature.ps1`.

### Bloque A — el cliente (Infrastructure y dominio del envío, unitarias)

1. **Clasificador único y 5xx (CA-1, CA-6).** RED:
   - `AServerErrorWithAJsonRpcErrorOnCreateIsUnknownAndNothingIsResent` (teoría: 500 con `{"code":-32603,"message":"Internal error"}`,
     503 con `{"code":0,"message":"Ciudad de destino no valida"}`, 502 con `{"code":-32000}`): `Transient` con `http_<status>`, una
     sola petición, una entrada de log `Warning` de falla (contiene el motivo, no `rejected` ni el mensaje).
   - `ALabelServerErrorWithAJsonRpcErrorIsUnavailable` (500 con `error`): `ServiceUnavailableException` `Unavailable`, no
     `CoordinadoraDomainException`.
   - `AJsonRpcErrorOnCreateIsARejectionWithItsMessage` pasa a `[InlineData(OK)]` y `[InlineData(BadRequest)]`.

   **GREEN:** el clasificador de D-6 con la regla del 5xx; `CreateGuideAsync` y `PrintLabelAsync` lo usan; `GuideRejected` y
   `LabelRejected` dejan de repetir limpieza y log. Todas las pruebas de `CoordinadoraApiClientTests` siguen en verde, incluidas las
   de la cotización (`QuoteAsync` y `SendAsync` sin cambios).
2. **Código seguro (CA-2).** RED `AnExternalErrorCodeIsKeptOnlyWhenItIsAShortIdentifier` (teoría sobre `CreateGuideAsync`): `code`
   `0` → `"0"`, `-32602` → `"-32602"`, `"E_CIUDAD"` → `"E_CIUDAD"`, `"Pedro Perez 3189023450"` → `"error"`, 33 letras → `"error"`;
   y `ALabelRejectionNamesOnlyASafeCode`: un `error` con `code` `"Pedro Perez"` da `CarrierRejected` cuyo mensaje contiene `(error)`
   y no `Pedro`. `ARejectionThatRepeatsTheRecipientNeverPutsItInTheLog` afirma además `Rejected.Code == "error"`. **GREEN:**
   `SafeCode` en el rechazo del clasificador.
3. **`%PDF` (CA-3).** RED `ALabelPdfThatIsNotAPdfIsNotKept` (`pdf_rotulo` = base64 de `"hola mundo"` → `Created` con el número y
   `LabelPdf` `null`) y una fila nueva en la teoría `ALabelWithoutReadableRotulosIsUnavailable` (`rotulos` = base64 de
   `"<html>error</html>"` → 503). **GREEN:** `DecodePdf` exige el prefijo.
4. **Enmascarado (CA-4).** RED, con credenciales locales de usuario `ana`:
   - `AShortGuidesUserIsMaskedOnlyAsAWholeWord`: mensaje `"Mañana no hay cupo para ana"` → `"Mañana no hay cupo para ***"`;
   - `TheUppercasePasswordHashIsMasked`: el hash en mayúsculas dentro del mensaje sale como `***`;
   - `ARejectionMessageNeverCarriesTheCredentials` sigue en verde (`usuario.guias` sigue enmascarado como palabra entera).

   **GREEN:** `CleanMessage` de D-2.
5. **Número de guía (CA-5).** RED en `CoordinadoraDomainTests`: `AGuideNumberIsLettersDigitsOrDashesUpToItsColumn` (teoría:
   `"12345678901"` y `"AB-12"` válidos; `null`, `""`, `"12 34"`, `"../x"`, `"guía"` y 31 caracteres no) — RED de compilación por
   `IsValidGuideNumber`. En el cliente, `AGuideNumberThatCannotBeUsedLeavesTheGuideUnknown` (teoría con los mismos inválidos como
   `codigo_remision`): `Transient` `invalid_response`, una petición, log de falla. **GREEN:** `GuideNumberPattern` e
   `IsValidGuideNumber` en el dominio, el cliente los usa y el validador del `/resolve` usa la constante; su clave en
   `EveryValidatorRuleKeepsItsHttpKey` (`ArchitectureTests`, filtrada) no cambia.

### Bloque B — renombre, `Today`, comentarios e integración

6. **Caracterización del contrato de `labelFormat` (antes del renombre, CA-10).** Integración en `CoordinadoraSettingsApiTests`:
   `TheLabelIdTravelsAsLabelFormatInThePutAndTheGet` — el `PUT` con `labelFormat` `"58"` responde y el `GET` devuelve `labelFormat`
   `"58"` y ninguna propiedad `labelId`; un `PUT` con 51 caracteres responde `422 validation.failed` con la clave `labelFormat` en
   `errors`. Pasa ya con el código de hoy: la evidencia es el GREEN, y protege el paso 7.
7. **Renombre (CA-10).** RED de compilación en `CoordinadoraDomainTests`:
   - `TextsAreTrimmedAndEmptyOnesBecomeNull` pasa a usar `LabelId`;
   - nueva `OnlyANumericLabelIdCanPrint` (teoría): `"58"` → `"58"`; `null`, `"PDF"`, `"58a"` → `CoordinadoraDomainException`
     `SettingsValueInvalid` cuyo mensaje contiene `labelFormat`.

   **GREEN:** el renombre de la tabla de D-3 y `LabelIdForPrinting()`. Verde también, filtradas: `TheModelHasNoChangesPendingAMigration`
   (si se pone roja, se sigue D-3 y se para si trae operaciones), `EveryValidatorRuleKeepsItsHttpKey` (snapshot sin cambios) y la
   prueba del paso 6.
8. **`labelFormat` viejo en el rótulo (CA-10).** RED integración `TheLiveLabelWithALegacyLabelFormatIs422AndNothingIsSent`: con
   `labelFormat` `"PDF"` guardado por el `PUT` real y una guía `Created` sin rótulo, `/label` responde
   `422 coordinadora.settings.value_invalid` y `CallsTo(PrintLabels)` es 0 (hoy llama con `"PDF"`). **GREEN:**
   `GetCoordinadoraLabelHandler` usa `LabelIdForPrinting()`. `TheLiveLabelSendsTheConfiguredLabelId` y
   `TheLiveLabelWithoutLabelFormatIs422AndNothingIsSent` siguen en verde.
9. **Sin `Today` (CA-7).** RED de compilación: `CoordinadoraOrderSourceTests.TheAdapterCopiesEveryFieldOfTheOrderAndTheRecipient`,
   `ExternalOrderShippingServiceTests` (helper `Service` sin reloj y sin la aserción de l.57-58) y el helper `Order(...)` de
   `CoordinadoraGuideBuilderTests` se escriben sin `Today`. **GREEN:** se quita de los dos records, del adaptador y del servicio.
   Corren filtradas `CoordinadoraOrderSourceTests` (`Bootstrapper.UnitTests`), `ExternalOrderShippingServiceTests`
   (`Modules.Quotations.UnitTests`) y `CoordinadoraGuideBuilderTests`.
10. **Comentarios (CA-8).** Sin prueba: es texto. Evidencia: una búsqueda de `Guias_` en `src/` sin resultados y el build verde.
11. **Pruebas que faltan (CA-9).**
    - `TheRecipientNitKeepsItsDigitsOrZero` reemplaza a `AMissingIdentificationTravelsAsZero` (D-7).
    - Integración `ACashOnDeliveryOrderWithCollectOnIs422NotReadyAndNothingIsSent` y
      `ThePreviewOfACashOnDeliveryOrderWithCollectOnIsNotReady`, con el mundo de D-7.

    El comportamiento ya existe: si pasan al primer intento, la evidencia es el GREEN y quedan como regresión.
12. **5xx de punta a punta (CA-1).** Integración `AServerErrorWithAJsonRpcErrorLeavesTheGuideUnknownAndDoesNotResend`: el doble
    contesta `JsonRpcError(-32603, "Internal error", HttpStatusCode.InternalServerError)`; el `POST` responde `Unknown`, un segundo
    `POST` devuelve la misma fila y `CallsTo(CreateGuide)` es 1. Ya en verde por el bloque A: la evidencia es el GREEN. Cierra el
    bloque una corrida completa de `CoordinadoraShipmentApiTests` y otra de `CoordinadoraSettingsApiTests`, una tras otra.

### Bloque C — documentación

13. En un commit `docs(coordinadora): …`: `.claude/rules/coordinadora.md`, el README § Integración con Coordinadora, la nota en el CA-4
    y el paso 10 del spec origen y la del §5.4 del spec de 2026-11-21, según §5. Verificación: ninguno de los cuatro dice que un
    `error` «con cualquier status HTTP» es rechazo, y la regla dice que `labelFormat` es `LabelId` en el código, numérico, en la
    columna `label_format`.

Cobertura: CA-1 → 1, 12, 13; CA-2 → 2; CA-3 → 3; CA-4 → 4; CA-5 → 5; CA-6 → 1; CA-7 → 9; CA-8 → 10; CA-9 → 11; CA-10 → 6, 7, 8.

## 7. Atajos prohibidos

- **Copiar el cuerpo de un clasificador a otro en vez de extraer uno**: aplicar la regla del 5xx o `SafeCode` en `CreateGuideAsync`
  y en `PrintLabelAsync` por separado.
- **Reescribir valores guardados en una migración**: un `UPDATE`/`DELETE` de `label_format`, o «limpiar» los `PDF` viejos en un `Up`.
- **`RenameColumn` de `label_format`** en esta tarjeta, o editar a mano el snapshot de EF.
- **Cambiar el nombre JSON `labelFormat`** o la clave `labelFormat` del mapa `errors` (regenerar `ValidationErrorKeys.snapshot.txt`
  para que pase).
- **Un código de error o un `errorCode` nuevo** hacia el frontend (`guide_number_invalid`, `label_id_invalid`…): se usan
  `invalid_response` y `coordinadora.settings.value_invalid`.
- **Mover la regla del 5xx a `SendAsync`**: cambia la cotización, que la tarjeta no pide.
- **Recortar o «limpiar» un número de guía inválido** para dejarlo `Created`: si no se puede usar, es `Unknown`.
- **Liberar el pedido o reenviar** ante un 5xx, con o sin `error`.
- **Bajar el enmascarado de la contraseña o de las claves del AGS** a palabra entera para «limpiar» el mensaje: sólo el usuario.
- **Un `id_rotulo` por defecto** cuando el guardado no es numérico.
- **Validar `labelFormat` en el `PUT`** en esta tarjeta (D-3, descartado).
- **Pruebas tautológicas**: el hash en mayúsculas sale de `GuidesPasswordHash(...).ToUpperInvariant()` sobre un literal, pero el
  esperado del mensaje se escribe a mano; los casos inválidos del número de guía son literales, no generados con el mismo patrón.
- **Un doble de `ICoordinadoraApi`** en la integración: el doble es de red (`FakeCoordinadoraApi`).
- **Tocar `docs/estado.md`** en la rama.

## 8. Lo que queda al criterio del implementador

- La forma del tipo privado que devuelve el clasificador (records anidados, un `enum` más campos, una tupla) y si `result` viaja
  como `JsonElement.Clone()` o `JsonNode`, siempre que el log y la limpieza vivan en un solo lugar.
- Si la palabra entera de `GuidesUser` se busca con un `Regex` compilado por llamada (`Regex.Escape`) o con un recorrido a mano, y
  su tiempo límite si es `Regex`.
- El texto en inglés del mensaje de `LabelIdForPrinting()`, siempre que nombre `labelFormat` y no lleve el valor guardado.
- Si `IsValidGuideNumber` usa `[GeneratedRegex]` o una comprobación por caracteres, siempre que el validador del `/resolve` use la
  misma constante de patrón.
- Los parámetros nuevos del mundo de integración (`ArrangeAsync(…, collectOnDelivery, cashOnDelivery)` u otro helper), si el
  pedido contraentrega necesita algo más que `paymentMode` para crearse.

**Para el cierre (no es del implementador):** no hace falta tarjeta `[frontend]`: no cambia ningún contrato. Si el owner quiere que
la pantalla rechace un `labelFormat` no numérico al guardar, es una decisión aparte (validación en el `PUT`, D-3 descartado), que
conviene coordinar con la tarjeta 533. No hay migración que revisar salvo el caso de reserva de D-3.
