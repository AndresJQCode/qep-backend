# Anular una guía de Coordinadora (`Guias.anularGuia`)

Tarjeta 595 (<https://trello.com/c/uXtk2WI3>): `[backend] Deuda: Coordinadora, contrato de cotización, rastreo y anulación (V-4 y V-5)`.
Rama `feature/coordinadora-cancel-guide-595`, parte de `develop` `c79bd2284`. Viene de <https://trello.com/c/PKyLfM2O>.

Risk: medio. El cambio es chico, pero un falso «anulada» libera el pedido y permite pagar una segunda guía. Lo mitigan un éxito definido
por lo único verificado (`result: true` con 2xx) y las pruebas de cada respuesta que no lo es.

## 1. Qué y por qué

Pedido de la tarjeta, literal en lo que toca a este spec:

> V-5: implementar rastrear y anular guías; hoy `/track` y `/cancel` responden 503 y la fila no cambia.
> `/track` y `/cancel` funcionan según el contrato verificado, con pruebas.
> No usar producción de Coordinadora para probar sin permiso del owner: cada guía se cobra.

Contrato que entregó el owner en la tarjeta (2026-12-21), literal. Es la **única** fuente de este spec:

```
request anular guía:
{
    "jsonrpc": "2.0",
    "id": {{id_cliente}},
    "method": "Guias.anularGuia",
    "params": {
        "codigo_remision": "73940115716",
        "usuario" : "{{usuarioWs}}",
        "clave" : "{{usuarioClaveSha256}}"
    }
}
response ok
{
    "jsonrpc": 2,
    "id": 26200,
    "error": null,
    "result": true
}
```

**Alcance: sólo la anulación.** Quedan fuera, porque nadie ha entregado su contrato, y la tarjeta sigue debiéndolos:

- **V-4** (`Cotizador.cotizar`: que acepte `params: {"p": {…}}` y la forma de su `result`). `QuoteAsync` no se toca.
- **El rastreo** (`Guias.rastreoSimple`, la otra mitad de V-5). `/track` sigue en 503 sin llamar. No se deduce de `anularGuia`.

Criterios de aceptación de este spec:

- **CA-1** `/cancel` manda `Guias.anularGuia` con el cuerpo exacto del contrato y, con `result: true`, la fila pasa a `Cancelled`, se audita y
  el pedido queda libre para otra guía.
- **CA-2** Un rechazo de Coordinadora responde `422 coordinadora.shipment.cancel_rejected` y la fila sigue `Created`.
- **CA-3** Sin respuesta utilizable (red, timeout, 5xx, 3xx, cuerpo ilegible, un `result` que no es `true`) responde
  `503 coordinadora.unavailable`, la fila sigue `Created` y nada se reintenta solo.
- **CA-4** Si la persona cierra la pantalla mientras Coordinadora contesta, la anulación se guarda igual.
- **CA-5** `/track` se comporta igual que hoy: 503 que nombra V-5, sin llamar.
- **CA-6** Ninguna prueba llama a Coordinadora, y ni las credenciales ni el texto libre de Coordinadora llegan al log.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: API

## 2. Diseño

Todo queda en el módulo `Coordinadora`. Sin migración, sin tabla, sin permiso, sin ruta y sin código de error nuevos: la ruta, el DTO, el
estado `Cancelled`, `MarkCancelled`, la acción `coordinadora.shipment.cancelled` y los códigos ya existen y sólo faltaba la llamada.

### 2.1 Cliente (`Infrastructure`, adaptador del puerto `ICoordinadoraApi`)

`CoordinadoraApiClient.CancelGuideAsync` conserva su firma y deja de devolver `contract_pending`:

- `POST` a `GuidesUri()` con `JsonRpcBody(CancelGuideMethod, clientId, params)`; `CancelGuideMethod = "Guias.anularGuia"`.
- `id` = el `id_cliente` de la conexión, **como número** (igual que `imprimirRotulos`).
- `params` lleva **exactamente tres campos**: `codigo_remision` (texto, `guideNumber.Trim()`), `usuario` y `clave`
  (`GuidesPasswordHash`). No lleva `id_cliente` dentro de `params`.
- Con un `ClientId` que no es numérico no se llama: `LogCallNotSent` y `ResourceConflictException` `409 coordinadora.connection_unavailable`,
  como `PrintLabelAsync`. No es `Rejected`: Coordinadora no rechazó nada, y el 422 diría que sí.

### 2.2 Qué es éxito, rechazo y sin respuesta

El owner sólo entregó la respuesta de éxito. Las demás **no están verificadas con Coordinadora para este método**: se clasifican con la
regla ya escrita en `.claude/rules/coordinadora.md`, en el mismo clasificador de las guías y el rótulo.

| Respuesta | Resultado | HTTP de `/cancel` | Fila |
| --- | --- | --- | --- |
| 2xx, sin `error` objeto, `result` exactamente `true` | `Cancelled` | 200 con el DTO | `Cancelled` |
| `error` objeto con 2xx o 4xx | `Rejected(code, message)` | 422 `cancel_rejected` | `Created` |
| `result.error: true` con 2xx o 4xx (la forma de `imprimirRotulos`) | `Rejected("error", errorMessage)` | 422 `cancel_rejected` | `Created` |
| `result: false`, `null`, ausente, `"true"`, `1` u objeto sin `error: true`, con 2xx | `Transient("invalid_response")` | 503 `unavailable` | `Created` |
| `result: true` con 4xx | `Transient("http_4xx")` | 503 `unavailable` | `Created` |
| Todo 5xx (con o sin `error`), 3xx, 4xx sin JSON | `Transient("http_<status>")` | 503 `unavailable` | `Created` |
| 2xx con cuerpo ilegible | `Transient("invalid_response")` | 503 `unavailable` | `Created` |
| Timeout, red | `Transient("timeout")`, `Transient("network")` | 503 `unavailable` | `Created` |

- **`result: false` no es un rechazo.** Es la lectura tentadora, pero no está verificada, y la regla del repo sólo admite como rechazo un
  `error` objeto o un `result.error: true`. En los dos casos la fila no cambia; sólo varía el mensaje.
- **Un `error` que no es objeto (`false`, `""`, `0`) se ignora**, como en las demás operaciones.
- **`jsonrpc` llega como el número `2`** y el `id` como número: el cliente no mira ninguno de los dos y así se queda.

El clasificador hoy exige que `result` sea un objeto y el éxito de anular es un booleano. `ClassifyGuidesReply` recibe un parámetro más, qué
`result` sirve:

```csharp
private GuideReply ClassifyGuidesReply(
    CoordinadoraCredentials credentials, string operation, Reply reply, Func<JsonElement, bool> isUsable)
```

Orden: `TransientReason` → 5xx → JSON ilegible o raíz que no es objeto → `error` objeto (rechazo) → sin `result` (sin respuesta) → `result`
objeto con `error: true` (rechazo) → `!isUsable(result)` (sin respuesta, con el mismo `invalid` de hoy) → `Answered`. Crear y rótulo pasan
`result => result.ValueKind == JsonValueKind.Object` y **no cambian de comportamiento**. Anular pasa que `reply.Status` sea 2xx y
`result.ValueKind == JsonValueKind.True`.

### 2.3 Caso de uso (`Application`, `CancelCoordinadoraShipmentHandler`)

Se conserva el flujo (autorización doble, miembro activo, fila viva, `EnsureCreated`, credenciales, llamada, `MarkCancelled`, auditoría en
el mismo guardado). Desde el miembro activo en adelante corre dentro de una transacción con `LockOrderAsync`: la fila se lee con el candado
ya tomado y el commit va después de guardar. Un rechazo o una falla salen sin commit. Cambian además dos cosas:

1. **La llamada y el guardado corren con `CancellationToken.None`**, como en `CreateCoordinadoraShipmentHandler`: anular es irreversible
   afuera, y con el token del request una pestaña cerrada dejaría la guía anulada en Coordinadora y `Created` en QEP. El tope lo pone el
   timeout de 30 s del cliente HTTP. Todo lo anterior a la llamada sigue con el token del request.
2. **Se borra la rama `Transient { Reason: "contract_pending" }`**: ya nadie la produce.

### 2.4 Lo que no se resuelve y queda dicho

- **Una anulación sin respuesta pudo haberse hecho.** La fila sigue `Created` y la persona puede volver a intentar: repetir no genera otra
  guía. Si Coordinadora contesta `true` también a la segunda, se corrige sola. Si contesta un error, es un 422 y la fila queda `Created` sin
  camino a `Cancelled`, porque `/resolve` sólo sale de `Unknown`. Qué contesta no está verificado: ver DP-1.
- **Dos `/cancel` simultáneos llaman una sola vez.** La llamada corre dentro del candado del pedido, como el sellado de `Invoicing`: el
  segundo espera, relee, no ve una guía viva y responde `404 coordinadora.shipment.not_found`, como cualquier `/cancel` posterior. Si el
  primero terminó en rechazo o sin respuesta, la fila sigue `Created` y el segundo sí llama. El costo: una conexión de base retenida mientras
  Coordinadora contesta (30 s como mucho), y un «Generar guía» del mismo pedido espera ese mismo tiempo.
- **El texto de un rechazo no sale de QEP.** El mensaje de la excepción llega al log y a `platform.request_failures`, así que el `detail` del
  422 de anular, del rótulo y de la cotización lleva sólo el código seguro (`qep-frontend` decide por `code`, nunca por `detail`).
- **No se audita el rechazo ni la falla**, como hoy: la fila no cambia. Queda el `Warning` del cliente.

### 2.5 Contrato HTTP y arquitectura

- **Contrato:** `POST /api/v1/tenants/{tenantId}/orders/{orderId}/coordinadora-shipment/cancel` cambia de comportamiento, no de forma: antes
  siempre 503 con una guía `Created`; ahora 200, 422 `coordinadora.shipment.cancel_rejected`, 409 `coordinadora.connection_unavailable` o
  503 `coordinadora.unavailable`. Todos esos status ya están declarados en `CoordinadoraEndpoints`. `qep-frontend` ya tiene el botón, el
  diálogo y el texto de esos códigos (leído en `src/features/coordinadora`), así que no necesita tarjeta.
- **Arquitectura:** no cambia. Ninguna referencia nueva entre módulos ni prueba de `ArchitectureTests` modificada.

### 2.6 Alternativas descartadas

- **Un clasificador aparte para anular.** Duplica la regla de 5xx, rechazo, limpieza y log que hoy vive en un solo lugar.
- **Que el clasificador acepte cualquier `result` y cada llamador valide.** Cambia el motivo que registran crear y rótulo ante un `result`
  que no es objeto, sin necesidad.
- **Pasar la fila a `Unknown` si no hubo respuesta.** `Unknown` significa «no se sabe si se creó» y su `/resolve` ofrece `exists` y
  `missing`; usarlo para la anulación cambia su significado y es decisión de producto (DP-1).
- **Implementar el rastreo por analogía.** Prohibido por la regla del módulo.

### 2.7 Decisiones pendientes del owner (ninguna frena esta implementación)

- **DP-1** ¿Qué contesta Coordinadora al anular una guía ya anulada, y una que no se puede anular (por ejemplo, ya recogida)? Con esas
  respuestas se decide si hace falta una salida manual de `Created` a `Cancelled`.
- **DP-2** Contrato de `Guias.rastreoSimple` (resto de V-5) y respuesta real de `Cotizador.cotizar` (V-4).
- **DP-3** La primera anulación real la hace el owner, o la autoriza: es una acción sobre producción.

## 3. Código a imitar

| Pieza | Ruta |
| --- | --- |
| Llamada, `id` numérico, 409 sin `ClientId` numérico | `src/Modules/Coordinadora/Modules.Coordinadora.Infrastructure/Api/CoordinadoraApiClient.cs`, `PrintLabelAsync` |
| Traducción de `GuideReply` a un resultado cerrado | mismo archivo, `CreateGuideAsync` |
| `CancellationToken.None` después de lo irreversible | `src/Modules/Coordinadora/Modules.Coordinadora.Application/Shipments/CreateCoordinadoraShipment.cs`, `HandleAsync` |
| Pruebas del cliente | `tests/Modules/Coordinadora/Modules.Coordinadora.UnitTests/CoordinadoraApiClientTests.cs`: `TheLabelGoesByJsonRpcWithTheClientIdAsIdAndTheLabelId`, `AFailureWithoutAnswerOnCreateIsTransientAndNothingIsResent`, `ARejectionIsLoggedWithItsMessageAndWithoutSecretsOrBodies` |
| Respuestas del doble de red | `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/FakeCoordinadoraApi.cs`, `LabelPrinted` y `JsonRpcError` |
| Pruebas por HTTP | `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraShipmentApiTests.cs`: `ARejectedGuideShowsCoordinadorasMessageAndFreesTheOrder`, `TwoSimultaneousPostsLeaveASingleGuide` (respuesta retenida) |
| Evidencia `.json` | `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraSettingsApiTests.cs`, uso de `ApiEvidence.WriteAsync` (`tests/Shared/ApiEvidence.cs`) |

## 4. Reglas del repo que aplican

- `.claude/rules/coordinadora.md`: JSON-RPC 2.0; no inventar contratos; qué es rechazo y qué es sin respuesta; `CancellationToken.None`;
  qué puede llevar el log; `SafeCode` y la limpieza del mensaje; el pedido no cambia por tener guía.
- `CLAUDE.md` § Reglas duras: TDD con evidencia literal, no inventar, commits con la línea `Session:`, `docs/estado.md` sólo al mergear.
- `CLAUDE.md` § Convenciones del backend: 403 y nunca 404 entre tenants; el status sale de `ApiExceptionHandler`; auditoría en la misma
  transacción.
- `CLAUDE.md` § Cómo se escriben los mensajes: español tuteando en documentos y comentarios; los códigos no se traducen.
- `CLAUDE.md` § Verificación: el implementador corre integración filtrada por nombre y nunca el gate; en Windows, Kiri.
- `.claude/rules/pruebas-y-entorno-local.md`: harness y entorno de las pruebas de integración.
- `docs/glosario.md`: no trae «guía» ni «anulación». Se usan los nombres del código (`CoordinadoraShipment`, `Cancelled`); no se agregan
  términos en esta tarjeta.

## 5. Archivos

Prefijos: `M` = `src/Modules/Coordinadora`, `T` = `tests/Modules/Coordinadora`.

| Archivo | Acción | Responsabilidad |
| --- | --- | --- |
| `M/Modules.Coordinadora.Infrastructure/Api/CoordinadoraApiClient.cs` | modificar | `CancelGuideMethod`, `CancelGuideAsync` real, `isUsable` en `ClassifyGuidesReply`; comentarios de la clase, del clasificador y de `TrackAsync` (sólo el rastreo sigue sin contrato) |
| `M/Modules.Coordinadora.Application/ICoordinadoraApi.cs` | modificar | Sólo comentarios: `CoordinadoraCancelOutcome` y `CancelGuideAsync` ya llaman; el 409 por `id_cliente` no numérico |
| `M/Modules.Coordinadora.Application/Shipments/CoordinadoraShipmentWrites.cs` | modificar | Handler de `/cancel`: `CancellationToken.None`, sin la rama `contract_pending`; comentario del comando |
| `T/Modules.Coordinadora.UnitTests/CoordinadoraApiClientTests.cs` | modificar | Pruebas del cliente (pasos 1 a 3) |
| `T/Modules.Coordinadora.IntegrationTests/FakeCoordinadoraApi.cs` | modificar | Constante `CancelGuide` y respuesta `GuideCancelled()` con la forma literal del contrato |
| `T/Modules.Coordinadora.IntegrationTests/CoordinadoraShipmentApiTests.cs` | modificar | Pruebas por HTTP y evidencia (pasos 4 a 6) |
| `.claude/rules/coordinadora.md` | modificar | V-5 a medias: el contrato de `anularGuia`, su éxito (`result: true` con 2xx), que `result: false` no es rechazo, y que `rastreoSimple` y V-4 siguen abiertas |
| `README.md` § Integración con Coordinadora | modificar | Párrafo «Contrato», fila `/cancel` de la tabla de rutas y fila V-5 (sólo rastreo) |
| `docs/superpowers/specs/2026-11-21-integracion-coordinadora-design.md` | modificar | §3, §5.5 y §9: `anularGuia` ya tiene contrato (enlace a este spec); el rastreo no |

No se tocan `docs/estado.md` ni su registro (se actualizan en `develop`, al mergear), ni `Domain`, `Api`, `Persistence` o migraciones.

## 6. Pasos

Cada paso va RED antes que GREEN, con la salida literal de ambos. Las pruebas unitarias usan `CoordinadoraHttpStub` y las de integración
`FakeCoordinadoraApi`: sólo la red es de mentira. Un commit por bloque de pasos: 1 a 3, 4 a 6 y 7.

**Paso 1. La llamada y el éxito (CA-1, CA-6).** En `CoordinadoraApiClientTests` se quita
`CancellingIsNotSentUntilItsContractExists` (afirmaba lo contrario) y entran:

- `TheCancellationGoesByJsonRpcWithTheContractBody`: el stub contesta el texto literal
  `{"jsonrpc":2,"id":26200,"error":null,"result":true}`; se llama con la guía `" 73940115716 "`. Afirma `Cancelled`; una sola petición a
  `https://guias.test/ws/guias/1.6/server.php` con `application/json`; `jsonrpc` `"2.0"`, `method` `"Guias.anularGuia"`, `id` numérico `777`;
  los nombres de `params` son exactamente `codigo_remision`, `usuario`, `clave`; `codigo_remision` es texto `"73940115716"`; `usuario` es
  `"usuario.guias"`; `clave` es el SHA-256 en minúscula de `secreto-guias`, escrito como **literal** en la prueba; el cuerpo no contiene la
  contraseña ni el `apikey`; y el log queda vacío.
- `ACancellationWithANonNumericClientIdIsAConnectionConflictWithoutCalling`: con `ClientId = "abc"` lanza `ResourceConflictException` con
  `coordinadora.connection_unavailable`, sin peticiones y con un `Warning` que lleva `Guias.anularGuia` y `client_id_invalid`, y no `abc`.

Cambio: `CancelGuideMethod`, `CancelGuideAsync` y el parámetro `isUsable`, con la firma del § 2.2:

```csharp
public async Task<CoordinadoraCancelOutcome> CancelGuideAsync(
    CoordinadoraCredentials credentials, string guideNumber, CancellationToken cancellationToken)
```

**Paso 2. El rechazo (CA-2, CA-6).**

- `ACancellationErrorIsARejectionWithItsMessage` (`Theory`): `error` objeto `{"code":7,"message":"Guia no anulable"}` con 200 y con 400 →
  `Rejected("7", "Guia no anulable")`; `{"result":{"error":true,"errorMessage":"Guia no anulable"},"error":null}` con 200 →
  `Rejected("error", "Guia no anulable")`. El texto es inventado para la prueba, y un comentario lo dice.
- `ACancellationRejectionIsLoggedWithoutSecretsNorItsMessage`: el mensaje repite la contraseña y su hash. `Rejected.Message` los trae como
  `***`; el único `Warning` lleva `Guias.anularGuia`, la conexión y `code 7`, y pasa `AssertNoSecrets` sin el texto del mensaje.

**Paso 3. Sin respuesta utilizable (CA-3).** `ACancellationWithoutAUsableAnswerIsTransientAndIsNotResent` (`Theory` con el patrón
`kind, status, body, reason`). Afirma el motivo y una sola petición:

| Caso | Motivo |
| --- | --- |
| red; timeout | `network`; `timeout` |
| 500 con `error` objeto; 502 HTML; 500 con `result: true` | `http_500`; `http_502`; `http_500` |
| 302 vacío; 403 en texto | `http_302`; `http_403` |
| 404 con `{"jsonrpc":2,"error":null,"result":true}` | `http_404` |
| 200 con HTML; con `[1,2]`; sin `result`; con `result` `null`, `false`, `"true"`, `1` y `{}` | `invalid_response` |

Las pruebas existentes de crear y rótulo quedan en verde **sin editarlas**: son la prueba de que el parámetro nuevo no cambió nada.

**Paso 4. `/cancel` de punta a punta (CA-1).** En `FakeCoordinadoraApi`: `CancelGuide = "Guias.anularGuia"` y
`GuideCancelled()` → 200 `{ jsonrpc = 2, id = 26200, error = null, result = true }`. No se registra por defecto en el constructor: una prueba
que no lo pida recibe el 404 `no stub`. En `CoordinadoraShipmentApiTests`:

- `ACancelledGuideFreesTheOrderAndIsAudited`: crea la guía y llama `/cancel`. Afirma 200, `status` `Cancelled`, `cancelledAt` con valor,
  `hasLabel` `false` y el mismo `guideNumber`; la llamada llevó `codigo_remision` = `FakeCoordinadoraApi.GuideNumber` e `id` `12345`; hay
  exactamente una fila en `audit.entries` con `coordinadora.shipment.cancelled` y el id de la guía (`ScalarAsync<long>`); el `GET` devuelve
  `Cancelled`; un segundo `/cancel` es `404 coordinadora.shipment.not_found` sin otra llamada; y un nuevo `POST` crea otra guía, con filas
  `Cancelled` y `Created`. Deja la evidencia `Coordinadora_anular_guia_200.json`.

**Paso 5. Lo que no anula (CA-2, CA-3, CA-5).**

- `ARejectedCancellationIs422AndTheGuideStaysCreated`: `JsonRpcError(7, "Guia no anulable")` → 422
  `coordinadora.shipment.cancel_rejected`, la fila `Created` con su número, sin auditoría `cancelled`. Evidencia
  `Coordinadora_anular_guia_rechazada_422.json`.
- `ACancellationWithoutAnswerIs503AndCanBeRetried`: primero 503 en texto → `503 coordinadora.unavailable`, una sola llamada, fila
  `Created`, sin auditoría; después el doble contesta `GuideCancelled()` y un segundo `/cancel` da 200. Evidencia de la primera respuesta:
  `Coordinadora_anular_guia_sin_respuesta_503.json`.
- `TrackingAndCancellingAnswer503WithoutAContractAndTheGuideStaysCreated` pasa a `TrackingAnswers503WithoutAContractAndTheGuideStaysCreated`,
  un `Fact` sólo de `track` con las mismas afirmaciones. Se edita porque el contrato de `/cancel` cambió, no para que pase.

Cambio: se borra la rama `contract_pending` del handler. Los pasos 4 y 5 pueden nacer en verde en parte, porque el handler ya traducía los
resultados: el RED de esas pruebas se toma antes del cambio del paso 1, y se reporta así.

**Paso 6. La persona se va a mitad (CA-4).** `ACancellationIsSavedEvenIfTheRequestIsAborted`: el doble avisa que recibió la llamada y espera
un `TaskCompletionSource`; la prueba aborta el request con su propio `CancellationTokenSource`, comprueba la `OperationCanceledException` del
cliente, suelta la respuesta y espera, con tope de 10 s, a que `ShipmentRowsAsync` muestre `Cancelled`. RED: con el token del request la fila
sigue `Created`. Cambio: `CancellationToken.None` en la llamada y en el guardado, con el motivo en un comentario.

**Paso 7. Documentos.** `.claude/rules/coordinadora.md`, README y el spec 2026-11-21, como dice § 5, y los comentarios XML. Se comprueba con
`grep -rn "V-5\|anularGuia\|contract_pending" src tests README.md .claude` que ningún texto siga diciendo que anular no se llama.

Evidencia: los tres `.json` los deja `ApiEvidence.WriteAsync` en `TestResults/evidencia`, con el contrato `{ prueba, peticion, respuesta }`
del plugin (`docs/evidencia.md`), desde las pruebas de los pasos 4 y 5. El intercambio es el de `/cancel` de QEP, no el de Coordinadora, que
lleva la clave.

| Archivo | Prueba |
| --- | --- |
| `Coordinadora_anular_guia_200.json` | `ACancelledGuideFreesTheOrderAndIsAudited` |
| `Coordinadora_anular_guia_rechazada_422.json` | `ARejectedCancellationIs422AndTheGuideStaysCreated` |
| `Coordinadora_anular_guia_sin_respuesta_503.json` | `ACancellationWithoutAnswerIs503AndCanBeRetried` |

Verificación del implementador: build, las unitarias de Coordinadora completas y la integración filtrada por el nombre de las pruebas nuevas
y editadas. Sin gate.

## 7. Atajos prohibidos

Ninguno está aprobado en la tarjeta.

- Llamar a Coordinadora de verdad, desde una prueba o a mano, en producción o en otro ambiente.
- Inventar el contrato de `rastreoSimple` o cerrar V-4 por analogía.
- Tomar como anulada cualquier cosa que no sea `result: true` con 2xx, o leer `result: false` como rechazo.
- Reintentar la anulación automáticamente.
- Copiar el clasificador, la limpieza del mensaje o el log en vez de usar los que hay.
- Marcar `Cancelled` antes de que Coordinadora conteste, o guardar sin la auditoría en el mismo guardado.
- Escribir en un log el cuerpo, las credenciales, el hash o el texto libre de Coordinadora.
- Editar las pruebas de crear o de rótulo para que pasen.
- Un doble de `ICoordinadoraApi` en las pruebas por HTTP: se finge la red, no el puerto.
- Evidencia tomada a mano.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- Si las condiciones de `isUsable` van como lambdas en cada llamada o como métodos privados con nombre.
- Los nombres de las variables, la redacción de los comentarios XML y el orden de las pruebas dentro de cada archivo.
- Si una fila de la tabla del paso 3 va como `InlineData` o en una prueba aparte, sin perder ningún caso.
- El intervalo de la espera del paso 6, dentro del tope de 10 s.
- La redacción exacta en README, regla y spec 2026-11-21, si dice lo que pide § 5.
