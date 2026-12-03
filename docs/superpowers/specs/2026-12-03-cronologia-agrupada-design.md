# Cronología agrupada: un guardado, un evento de productos

- **Fecha:** 2026-12-03
- **Tarjeta:** <https://trello.com/c/xhmOloIx>
- **Rama:** `feature/cronologia-agrupada` (desde `develop` `336cc3872`)
- **Estado:** aprobado. Respuesta del owner (2026-12-03, comentario en la tarjeta): «aprobado», para D-1 a D-7 como se recomiendan.

## 1. Pedido (copia literal)

> a la hora de crear o editar una cotización o pedido es posible que los eventos de cronologia se agrupen cuando se
> agregen varios productos? es que hoy día se muestra un evento por cada producto agregado aunque en se hubieran
> agregado varos productos antes de guardar

**Respuesta corta:** sí. Se agrupa al leer, en el backend, sin migración y también para lo ya guardado.

## 2. Cómo funciona hoy (verificado en el código)

`App/` es `src/Modules/Quotations/Modules.Quotations.Application/` e `Infra/` es
`src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/`.

**Tablas.** `quotations.quotation_history` y `quotations.order_history` (`Infra/QuotationsDbContext.cs:562` y
`:1087`): `id`, `quotation_id` u `order_id`, `event_type`, `event_at`, `member_id`, `details` (texto, 500) y
`created_at`. No hay id de petición ni de lote.

**Dónde nace cada evento de productos.** Una fila por línea tocada, todas con **el mismo `now`** y en el mismo
`SaveChangesAsync`:

| Caso | Archivo | Evento |
|---|---|---|
| Cotización: crear con líneas | `App/CreateQuotation.cs:125` (`Created`) y `:140` | `Edited` por línea |
| Cotización: guardar (`PUT`) | `App/SaveQuotation.cs:130` (encabezado) y `:153` | `Edited` por línea y otro |
| Los dos anteriores, por línea | `App/QuotationItemEditHistory.cs:37-66` | agregar, cambiar cantidad, quitar |
| Cotización: tanda (`items/batch`) | `App/BatchUpdateQuotationItems.cs:108` y `:157` | `Edited` por línea |
| Cotización: una línea por petición | `App/{Add,Update,Remove}QuotationItem.cs:79`, `:85`, `:60` | un `Edited` |
| Pedido: guardar (`PUT`) | `App/SaveOrderEdits.cs:311` y `:525-575` | `ItemsChanged` por línea, con regalos y precio |
| Pedido: agregar (`POST /orders/{id}/items`) | `App/AddOrderItems.cs:105` | `ItemsChanged` por línea |
| Pedido: crear a mano o convertir | `App/CreateOrder.cs:185`, `App/ConvertQuotationToOrder.cs:172` | sólo `Created` |
| Pedido: edición que llega de Shopify | `App/IExternalOrderWriter.cs:501` | un `ItemsChanged`, sin miembro |

En una cotización nadie cambia el precio a mano; en un pedido sólo existe el precio por línea del mayorista.

Cada cambio publica además su auditoría (`quotation.quotation.item_added`, `quotation.order.item_updated`…), aparte.

**Cómo se lee.**

- `GET /api/v1/tenants/{tenantId}/quotations/{quotationId}/history`: `{ items: QuotationHistoryEntryDto[] }`
  (`App/ListQuotationHistory.cs:54-78`).
- `GET …/orders/{orderId}` y toda ruta que devuelve el detalle del pedido: `history` de `OrderDetails.LoadAsync`
  (`App/GetOrderById.cs:46-48`), al que `OrderResponseComposer.cs:101` le pone `memberName`.
- Ambas ordenan por `event_at` y `created_at` descendentes (`QuotationRepository.cs:325`, `OrderRepository.cs:482`).
  Las filas de un guardado empatan en las dos, así que hoy salen en un orden que la base no garantiza.

**Cómo guarda la pantalla** (`qep-frontend`, `develop` local `1d345247`): **una sola petición con todos los
productos**.

- `createQuote` (`POST /quotations`) y `saveQuoteEdits` (`PUT /quotations/{id}` con `If-Match`):
  `src/features/quotes/services/quotes.api.ts:172` y `:633`.
- `createOrder` (`POST /orders`) y `saveOrderEdits` (`PUT /orders/{id}`):
  `src/features/orders/services/orders.api.ts:821` y `:306`.
- Ningún archivo de `src` (sin pruebas) llama las rutas `/items` ni `/items/batch` de cotizaciones o pedidos.

Por eso el dato para agrupar ya está guardado: mismo documento, tipo, miembro y `event_at` **exacto**. No hace falta
una ventana de tiempo. `SystemClock` trunca a microsegundos, así que la igualdad sobrevive al viaje por Postgres, y
`version` es token de concurrencia en ambos agregados: de dos guardados simultáneos sobre la misma versión sólo entra
uno.

## 3. Alternativas

- **Al leer, en el backend (recomendada).** Sin migración, una sola regla, arregla también lo viejo y no pierde texto.
  En contra: una entrada ya no es una fila.
- **Al escribir, un texto por guardado.** Permite redactar «Agregó 3 productos: …». En contra: lo viejo queda igual,
  unas once líneas llenan los 500 caracteres y lo demás se pierde, y toca cuatro escritores.
- **Al escribir, con id de lote.** Agrupación explícita. En contra: migración y código en todos los escritores, para
  un dato que `event_at` ya da.
- **Al leer, con ventana de tiempo.** Uniría también las rutas de una línea por petición. En contra: mezcla guardados
  distintos, y la pantalla ya no usa esas rutas.
- **En la pantalla.** Cero backend, y es viable porque `eventAt` y `memberId` ya viajan. En contra: la regla queda en
  el cliente, contra la de backend for frontend, y el copiloto seguiría viendo una entrada por línea.

## 4. Decisiones (recomendación en cada una)

- **D-1. Agrupar al leer, en `Modules.Quotations.Application`.** Las filas, los escritores y la auditoría no cambian.
- **D-2. Clave:** mismo `eventType`, mismo `memberId` y mismo `eventAt` exacto, dentro del documento.
- **D-3. Sólo `Edited` (cotización) e `ItemsChanged` (pedido), y sólo con miembro.**
  - `PartiesChanged`, `PricingChanged`, `WithholdingRateEdited` y los demás siguen uno por fila: no son productos, y
    las tarifas van separadas por un microsegundo a propósito.
  - Sin miembro es una integración, cuya hora viene en el borrador (`draft.OccurredAt`) y no siempre del reloj de QEP:
    dos ediciones distintas podrían coincidir.
- **D-4. En una cotización, el cambio de encabezado del mismo guardado queda en la misma entrada.** Los dos son
  `Edited` y la fila no dice cuál es cuál; separarlos exigiría leer el texto. Un guardado, una entrada «Editada».
- **D-5. `details` une los textos guardados, sin reescribirlos, con un salto de línea (`\n`).** El campo no cambia de
  forma ni de tipo. Alternativa: un arreglo `changes`, que es un campo más para dibujar lo mismo.
- **D-6. Dentro del grupo, por texto ordinal.** El orden en que se escribieron no es recuperable (mismo instante e ids
  v7 con la parte final aleatoria). Así queda estable y por acción: «Agregó…», «Cambió…», «Quitó…».
- **D-7. Crear una cotización con productos deja dos entradas:** `Created` y un solo `Edited`. En un empate de
  `eventAt`, `Created` va de última (la más vieja). Fundirlas en «Creada» mezclaría dos tipos; si el owner la quiere,
  es otra regla.

Se aprueba todo junto con `APROBADO`, o `CAMBIAR: D-n …`.

## 5. Contrato exacto

Mismas rutas, permisos, códigos de error y campos. Sólo cambian cuántas entradas llegan y qué trae `details`.

| Campo de la entrada agrupada | Valor |
|---|---|
| `id` | el menor de los ids del grupo; estable entre lecturas, sirve como clave de lista |
| `eventType`, `eventAt`, `memberId` | los comunes del grupo |
| `memberEmail` (cotización), `memberName` (pedido) | como hoy |
| `details` | los textos no nulos unidos con `\n`; `null` si todos son `null`. Puede pasar de 500 caracteres |

Un grupo de una sola fila sale idéntico a hoy. La lista sigue de la más nueva a la más vieja. Los cálculos previos
siguen con `history` vacío.

**Antes** (`GET …/quotations/{id}/history`, un guardado con dos altas y una baja):

```json
{ "items": [
  { "id": "a3", "eventType": "Edited", "eventAt": "2026-12-03T15:04:05.123456+00:00", "memberId": "m1",
    "memberEmail": "laura@x.co", "details": "Quitó Jabón." },
  { "id": "a1", "eventType": "Edited", "eventAt": "2026-12-03T15:04:05.123456+00:00", "memberId": "m1",
    "memberEmail": "laura@x.co", "details": "Agregó Vela x2." },
  { "id": "a2", "eventType": "Edited", "eventAt": "2026-12-03T15:04:05.123456+00:00", "memberId": "m1",
    "memberEmail": "laura@x.co", "details": "Agregó Aceite x1." }
] }
```

**Después:**

```json
{ "items": [
  { "id": "a1", "eventType": "Edited", "eventAt": "2026-12-03T15:04:05.123456+00:00", "memberId": "m1",
    "memberEmail": "laura@x.co", "details": "Agregó Aceite x1.\nAgregó Vela x2.\nQuitó Jabón." }
] }
```

(Los ids se abrevian; son GUID.) En el pedido es igual con `ItemsChanged`, `memberName` y la propiedad `history`.

## 6. Datos guardados, migración y despliegue

- **Sin migración.** No se borra, pisa ni reescribe ninguna fila. Revertir el código devuelve la vista anterior.
- **Lo ya guardado se agrupa solo** si nació en un mismo guardado. Lo que entró con una petición por producto (el
  editor viejo) tiene instantes distintos y **sigue separado**: unirlo sería adivinar.
- **Pod viejo:** lee y escribe como hoy. Durante el rollout la lista puede salir agrupada o no según el pod.
- **Frontend viejo:** pinta `details` en un `<p>`, donde el salto se ve como espacio: «Agregó Aceite x1. Agregó Vela
  x2.». Ya cumple el pedido, sólo que en párrafo.

## 7. Otros consumidores

- **Auditoría:** no cambia; sigue una acción por línea.
- **Copiloto** (`src/Bootstrapper/Copilot/CopilotDocumentTools.cs:170`): lee `eventType` y `eventAt` del detalle del
  pedido; verá una entrada por guardado. Deseable.
- **Frontend, «¿ya se envió?»** (`history.some(… 'Sent')`): `Sent` no se agrupa.
- **`QuotationUserReferenceProbe`:** lee la tabla, no el DTO. Igual.
- **Excel de cotizaciones y pedidos, Reporting y PDF:** no leen estas tablas (búsqueda de `HistoryEntries`,
  `quotation_history` y `order_history` en `src`).
- **Shopify, tienda y mayorista:** sus filas sin miembro no se agrupan (D-3). Un pedido suyo editado por una persona
  en QEP, sí. **POS:** no escribe estas tablas.
- **API externa** (`/api/v1/external`), **storefront y Android:** no se encontró lectura de este historial.

## 8. Implementación y archivos

1. `App/HistoryGrouping.cs` (nuevo, `internal static`, puro): recibe las entradas del repositorio y devuelve las
   agrupadas. Agrupa por clave y no por adyacencia, porque las filas empatadas pueden venir intercaladas.
2. `App/ListQuotationHistory.cs` y `App/GetOrderById.cs` (`OrderDetails.LoadAsync`): lo llaman antes de armar el DTO.
   Se anota en `QuotationHistoryEntryDto` y `OrderHistoryEntryDto` por qué una entrada puede traer varias líneas (la
   pantalla).
3. Pruebas de § 9. Al mergear, en `develop`: `docs/estado.md` y su registro.

**Avisos de arquitectura:** ninguno esperado. Sin referencias entre módulos, sin dependencias nuevas y sin tocar
`tests/ArchitectureTests/`. Sí hay cambio de contrato HTTP en su significado: este spec es la aprobación que lo cubre.

## 9. Pruebas (TDD)

RED: la clase no existe (fallo de compilación); las de integración fallan por conteo. Nombres propuestos.

**Unitarias, `HistoryGroupingTests`:**

1. `SameSaveBecomesOneEntryWithEveryDetail`: tres `Edited` iguales en clave dan una, con `\n`, orden D-6 y el id
   menor.
2. `InterleavedRowsStillGroup`: `Edited`, `Created`, `Edited` en el mismo instante dan dos, con `Created` de última.
3. `AnotherInstantOrMemberStaysApart`: un microsegundo o un miembro distinto no se agrupan.
4. `RowsWithoutMemberStayApart` y `OtherEventTypesStayApart` (dos `PartiesChanged`).
5. `NullDetailsAreSkipped`: todos nulos dan `null`. `ASingleRowIsUnchanged`.
6. `ALongGroupIsNotTrimmed`: 30 líneas pasan de 500 caracteres sin recorte.

**Integración (filtradas por nombre):**

7. `QuotationOneStepCreationApiTests`: crear con tres productos da `Created` y un `Edited` con los tres, y **tres**
   auditorías `quotation.quotation.item_added`.
8. Guardar una cotización con encabezado, alta y baja da una sola entrada nueva; un segundo guardado da otra.
9. `OrderEditsApiTests`: guardar un pedido con dos altas y un cambio de cantidad da un `ItemsChanged`, y en
   `quotations.order_history` siguen **tres** filas.

**Prueba existente que cambia:** `OrderGiftApiTests.cs:168-171` busca dos `ItemsChanged` con `StartsWith` en un mismo
guardado; pasa a `Contains` sobre la entrada única. Las de unidad que miran `repository.History` no cambian, porque lo
guardado es igual. Las de integración que ya usan `Contains` deberían seguir verdes; lo confirma correr las clases.

## 10. Nota para la tarjeta `[frontend]` (mejora opcional, no bloquea)

> **[frontend] Cronología: mostrar cada cambio de un guardado en su renglón**
>
> El backend agrupa en una entrada los cambios de un mismo guardado (`Edited` en `GET /quotations/{id}/history`,
> `ItemsChanged` en `history` del pedido). `details` trae un texto por cambio separado con `\n` y puede pasar de 500
> caracteres. No hay campos nuevos. Pedido: en `src/components/activity-timeline.tsx:191`, respetar los saltos
> (`whitespace-pre-line`), con su prueba. Sin esto se ve como un párrafo. El conteo «N movimientos» baja: cuenta
> guardados. No hay que agrupar nada en la pantalla.

## 11. No verificado

- No se corrió nada ni se consultó ninguna base: cuánto del historial de producción quedó con el mismo `event_at` no
  está medido.
- Qué versión del frontend está desplegada: se leyó el `develop` local.

Clase: **simple**. Un archivo puro nuevo, dos lecturas que lo llaman y pruebas.

Risk: bajo. Sólo lectura, sin migración y reversible. Lo sensible es que una entrada deja de ser una fila y que
`details` puede ser largo.
