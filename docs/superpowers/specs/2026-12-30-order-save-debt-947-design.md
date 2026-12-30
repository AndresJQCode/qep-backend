# 947 - Deuda: guardar un pedido, cuerpos con null o NUL que responden 500 y listas sin tope

- **Tarjeta:** 947 (`[backend]`) · **Rama:** `feature/order-save-debt-947` (sale de `develop` `f1c5e1793`)
- **Viene de:** https://trello.com/c/wrXiakh9 (941)

## Qué y por qué

El pedido, copiado de la tarjeta:

> **Deuda.** Viene de https://trello.com/c/wrXiakh9 (941, motivo del ajuste). Necesidad: https://trello.com/c/hnycqkiI.
>
> Los tres salen de la revisión de la 941 y son anteriores a ella. Están leídos en el código, sin reproducir todavía. Ruta:
> `PUT /orders/{id}` y `POST /orders/{id}/preview`; reglas en `OrderEditsValidator`
> (`src/Modules/Quotations/Modules.Quotations.Application/OrderEdits.cs`).
>
> **Pendientes:**
> - [ ] `"items": [null]` o `"gifts": [null]` responden 500 en vez de 422: `ChildRules` se salta el elemento nulo y lo desreferencian la
>   regla de duplicados y `src/Modules/Quotations/Modules.Quotations.Api/OrderEndpoints.cs:475`, `:487` y `:575` (ésta, revisar qué ruta
>   es). El arreglo ya está hecho para `wholesaleReasons` en el mismo validador (`NotNull()` y duplicados sin nulos). No se hizo porque es
>   anterior a la rama y toca otras rutas.
> - [ ] `notes` con un carácter NUL responde 500 (PostgreSQL no lo guarda en `text`) y no tiene tope de largo: ninguna regla la valida.
>   Imitar la regla del motivo en el mismo validador. No se hizo porque el tope de largo cambia el contrato.
> - [ ] `items`, `gifts` y `wholesaleReasons` no tienen tope de elementos; la orden de compra sí (`PurchaseOrder.MaxLines`, 200). No se
>   hizo porque cambia el contrato de una ruta que usan todos los pedidos.

Criterios de aceptación, copiados de la tarjeta (la numeración es de este spec):

- **CA-1.** Un elemento nulo en `items` o en `gifts` responde 422 `validation.failed` en su posición, en el guardado, la vista previa y las
  demás rutas que leen esas listas, con prueba HTTP.
- **CA-2.** Una nota con NUL responde 422 en `notes`; el tope de largo se elige sin rechazar notas ya guardadas, con prueba.
- **CA-3.** Las tres listas tienen un tope que no rechaza pedidos reales, con prueba en el borde.

Decisiones pendientes del owner: ninguna.

Necesidad: https://trello.com/c/hnycqkiI

Prototipo: no

Evidencia: ninguna

## Diseño

Todo en el módulo Quotations. Sin migración, sin permiso, ruta ni código de error nuevos: los 422 son `validation.failed`.

### Rutas que leen esas listas

Todas están en `OrderEndpoints.cs`; ningún otro archivo de `src` construye esos comandos. Los números son los de `f1c5e1793`.

| Ruta | Lista del cuerpo | Dónde desreferencia el nulo |
| --- | --- | --- |
| `PUT /orders/{id}` y `POST /orders/{id}/preview` | `items`, `gifts` | `ToEdits` (`:575`, la que la tarjeta pide revisar), `ToGiftAdditions` (`:471`) y los duplicados de `OrderEditsValidator` |
| `POST /orders` y `POST /orders/preview` | `items`, `gifts` | `ToAdditions` (`:475`), `ToGiftAdditions` y los duplicados de `OrderDraftValidator` |
| `POST /orders/{id}/items` | `toAdd` | `AddOrderItemsAsync` (`:487`), que además revienta si `toAdd` es `null` o falta |

Las cinco rutas entran en CA-1. `toAdd` se llama distinto, pero la tarjeta la nombra (`:487`) y es la misma línea de pedido.

### Piezas

| Capa | Pieza | Cambio |
| --- | --- | --- |
| Api | `OrderEndpoints` | Los tres mapeos conservan el nulo en su posición; `ToEdits` reutiliza `ToAdditions` |
| Application | `OrderRequestRules` (nuevo) | `HasRepeatedVariant` (duplicados sin nulos) e `IsStorableNote` (sin NUL), compartidos por los validadores |
| Application | `OrderEditsValidator`, `OrderDraftValidator`, `AddOrderItemsValidator` | `NotNull()` en cada elemento, antes de `ChildRules` |
| Application | Los validadores de las seis rutas que escriben o previsualizan `Order.Notes` | `IsStorableNote` |
| Application | `OrderEditLimits` (nuevo) | Los topes de la edición, que dependen del pedido guardado; los llaman `SaveOrderEditsHandler` y `PreviewOrderEditsHandler` |

### Elementos nulos

El mapeo del endpoint corre antes que el validador: si quita el nulo, corre las posiciones; si lo desreferencia, es 500. Por eso lo deja pasar
(`item is null ? null! : new …`) y el validador lo rechaza en `errors["items[0]"]`, `errors["gifts[0]"]` o `errors["toAdd[0]"]`, igual que
`wholesaleReasons[0]`. Mensaje: `Una línea del pedido viene vacía.` (regalos: `Un regalo del pedido viene vacío.`).

### La nota

- **NUL:** `errors["notes"]`, `La nota tiene un carácter no permitido.` Es regla de validador: PostgreSQL nunca guardó uno, así que ninguna nota
  guardada la incumple.
- **Largo:** 4.000 caracteres, medidos recortados, **o el largo de la nota guardada si es mayor**. Así toda nota guardada se puede reenviar y
  acortar, pero no crecer. Depende del pedido, por eso va en el handler y no en el validador. Mensaje: `La nota admite hasta {tope} caracteres.`
- **Por qué hace falta mirar la guardada:** `Order.Notes` es `text` sin tope y la escriben la conversión (hereda `Quotation.Notes`, también sin
  tope), Shopify, `POST /orders` y `POST /orders/{id}/proofs`. La pantalla reenvía siempre la nota, también en cada vista previa
  (`qep-frontend`, `use-order-edit-draft.ts`, `notes: savedNotes`). Un tope fijo dejaría sin editar un pedido con una nota larga.
- **Por qué se compara el largo y no el texto:** un `textarea` convierte `\r\n` en `\n`; la nota que vuelve puede no ser idéntica, pero nunca es
  más larga.

### Las listas

- **Tope:** 500 elementos por lista, **o los que el pedido ya tiene si son más**. Lo guardado se cuenta por lista: líneas pagadas para `items`,
  regalos para `gifts` y `RequestedLines` para `wholesaleReasons`.
- **Por qué mirar lo guardado:** un pedido de más de 500 líneas puede existir. `POST /orders`, la conversión, `POST /orders/{id}/items` y la
  importación de Shopify (que pide las líneas por páginas) no tienen tope, y no se puede consultar producción. Con esta regla ese pedido se
  sigue guardando, quitando y reemplazando líneas; lo que no puede es crecer por esta ruta.
- **Cuándo corre:** después de la autorización y **antes** del validador, que tiene las reglas por elemento y la de duplicados. Una lista enorme
  da un solo error, en `errors["items"]`, `errors["gifts"]` o `errors["wholesaleReasons"]`.
- **Costo:** en el caso normal (las tres con 500 o menos) sólo compara `Count`, sin leer la base. Si alguna pasa, lee el pedido sin rastreo
  (`FindUntrackedByIdAsync`); si no existe, responde el 404 de siempre.
- **Mensajes:** `El pedido admite hasta {tope} productos.`, `… {tope} regalos.` y `… {tope} motivos.`

Orden en el guardado: autorización → tope de las listas → validador → carga, editable, permisos de comprobantes e `If-Match` → largo de la nota →
lo demás. La nota va después del `If-Match` para que se compare contra la versión que la pantalla cargó, y antes de publicar copias de
comprobantes. En la vista previa, que no lleva `If-Match`, va después de `IsEditable`.

### Decisiones

`Decisión tomada: el elemento nulo se rechaza en las cinco rutas de OrderEndpoints que leen líneas de pedido, incluida toAdd de POST /orders/{id}/items; alternativa: sólo PUT y su vista previa; se deshace con: quitar NotNull() de OrderDraftValidator y AddOrderItemsValidator; fuente: CA-1 («las demás rutas que leen esas listas») y las líneas :475 y :487 que nombra la tarjeta.`

`Decisión tomada: toAdd ausente o null se trata como lista vacía y responde el 422 que ya existe en toAdd; alternativa: dejarlo en 500; se deshace con: quitar el «?? []» de AddOrderItemsAsync; fuente: es la misma expresión que se corrige, y ToAdditions ya lo hace con items.`

`Decisión tomada: la regla de NUL en la nota va en las seis rutas que reciben la nota de un pedido (guardar, crear, sus dos vistas previas, convertir y sumar comprobantes); alternativa: sólo guardar y su vista previa; se deshace con: quitar IsStorableNote de los otros validadores; fuente: CA-2 no distingue ruta, y todas escriben la misma columna orders.notes con el mismo 500.`

`Decisión tomada: el tope de la nota es 4.000 caracteres, o el largo de la guardada si es mayor; alternativa: un tope fijo, o validar sólo si el texto cambió; se deshace con: quitar la llamada a OrderEditLimits.EnsureNotesLength en los dos handlers; fuente: ProjectPlanLimits.NotesMaxLength (4000) es el precedente del módulo y supera los topes de origen (PurchaseOrder.NotesMaxLength 2000, NoteMaxLength de la tienda 1000); Order.Notes y Quotation.Notes no tienen tope.`

`Decisión tomada: el tope de largo rige sólo en PUT /orders/{id} y su vista previa; alternativa: ponerlo también al crear, convertir y sumar comprobantes; se deshace con: llamar la misma regla allá; fuente: la tarjeta nombra esas dos rutas, y al convertir la nota puede ser la de la cotización, que ya está guardada sin tope.`

`Decisión tomada: el tope de cada lista es 500, o lo que el pedido ya tiene si es más; alternativa: 200 como PurchaseOrder.MaxLines; se deshace con: cambiar OrderEditLimits.MaxListEntries; fuente: un pedido mayorista nace con hasta 200 líneas y el mayorista le agrega más, así que 200 rechazaría pedidos reales; 500 ya es el tope de Adjustment.MaxLines en WMS.`

`Decisión tomada: el tope de elementos se comprueba en el handler antes del validador; alternativa: una regla Must en OrderEditsValidator; se deshace con: moverlo al validador con un tope fijo; fuente: el validador no conoce el pedido, y FluentValidation corre las demás reglas aunque una falle, así que una lista enorme daría un error por elemento.`

`Decisión tomada: los topes salen como ValidationException con el campo, no como código de dominio; alternativa: QuotationsDomainException en Order.UpdateNotes; se deshace con: mover la regla al dominio con un código nuevo; fuente: el mismo patrón de AddDraftLine (Purchases) y PaymentModeChoice, y la tarjeta pide el error en el campo sin nombrar códigos.`

### Alternativas descartadas

- **Camino corto: filtrar los nulos en el endpoint.** Guardaría un pedido distinto del que se mandó, en silencio.
- **Camino corto: un tope fijo de nota y de listas en el validador.** Incumple CA-2 y CA-3 con un pedido viejo más grande.
- **Limitar el tamaño del cuerpo (`RequestSizeLimitAttribute`).** Responde 413, sin campo, y mezcla la nota con las listas.
- **Un `HasMaxLength` en la columna.** Una migración que acorta puede perder datos.

### Lo que queda fuera

Leído en el código, sin reproducir. Es el mismo hueco en otros datos; no entra acá y quien coordina decide si abre tarjeta:

- **Otras listas del pedido con elemento nulo:** `proofs.add` y `proofs.update` (guardar y vista previa), `paymentProofs` (crear, convertir y sumar
  comprobantes), `updatedProofs` y `withholdingPercentages`.
- **Cotizaciones con elemento nulo:** `items` y `toAdd` en `QuotationEndpoints.cs` (`:422`, `:427` y `:473`).
- **NUL en otros textos:** `notes` de la cotización, `paymentMethod` del pedido, `note` del pedido de la tienda pública y `notes` de la orden de compra.
  Sus validadores sólo miden el largo, o nada.
- **Sin tope de líneas:** `POST /orders`, `POST /orders/{id}/items` y las cotizaciones.
- POS y el carrito de la tienda ya rechazan la línea nula y tienen tope.

## Código a imitar

| Pieza | Modelo |
| --- | --- |
| `NotNull()` antes de `ChildRules`, con mensaje | `RuleForEach(request => request.Items)` en `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationValidators.cs` |
| Duplicados sin nulos y regla de NUL | El bloque de `WholesaleReasons` en `src/Modules/Quotations/Modules.Quotations.Application/OrderEdits.cs` |
| `OrderRequestRules` | `src/Modules/Quotations/Modules.Quotations.Application/DocumentAmountRules.cs` |
| `OrderEditLimits` | `src/Modules/Quotations/Modules.Quotations.Application/PartyRegionRules.cs` (ayudante estático que lanza `ValidationException`) y el tope de `src/Modules/Purchases/Modules.Purchases.Application/AddDraftLine.cs` |
| Pruebas de validador | `tests/Modules/Quotations/Modules.Quotations.UnitTests/SaveOrderEditsValidatorTests.cs` y `CreateOrderValidatorTests.cs` |
| Pruebas de handler | `tests/Modules/Quotations/Modules.Quotations.UnitTests/SaveOrderEditsWholesaleReasonTests.cs` |
| Pruebas HTTP | `ANullReasonEntryIs422` en `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/WholesaleReasonApiTests.cs` |

## Reglas del repo que aplican

- `CLAUDE.md`: el validador da el campo aunque el dominio valide, ningún status a mano en un handler, TDD, mensajes tuteando y la línea `Session:`.
- `.claude/rules/quotations-pos-catalog.md`: las líneas del pedido son suyas y la nota que hereda al convertir.
- `.claude/rules/mayorista-compras.md`: los motivos viven en `RequestedLines` y `PrepareAsync` va antes de tocar las líneas.
- `.claude/rules/pruebas-y-entorno-local.md`: la regla va en unitarias; el host con Postgres, sólo para el contrato HTTP.

## Archivos

Producción (`src/Modules/Quotations/`):

- `Modules.Quotations.Application/OrderRequestRules.cs` (crear): `HasRepeatedVariant` e `IsStorableNote`.
- `Modules.Quotations.Application/OrderEditLimits.cs` (crear): los dos topes de la edición.
- `Modules.Quotations.Application/OrderEdits.cs`: nulos, NUL en la nota y el comentario final, que hoy dice «no tienen tope».
- `Modules.Quotations.Application/CreateOrder.cs`: nulos y NUL en `OrderDraftValidator`.
- `Modules.Quotations.Application/AddOrderItems.cs`: nulos en `AddOrderItemsValidator`.
- `Modules.Quotations.Application/ConvertQuotationToOrder.cs` y `AddOrderPaymentProofs.cs`: NUL en la nota.
- `Modules.Quotations.Application/SaveOrderEdits.cs` y `PreviewOrderEdits.cs`: llaman a `OrderEditLimits`.
- `Modules.Quotations.Domain/Order.cs`: sólo el comentario de `Notes`, que dice «Sin tope».
- `Modules.Quotations.Api/OrderEndpoints.cs`: los mapeos conservan el nulo.

Pruebas (`tests/`):

- `Modules/Quotations/Modules.Quotations.UnitTests/SaveOrderEditsValidatorTests.cs` y `CreateOrderValidatorTests.cs`: nulos por posición.
- `Modules/Quotations/Modules.Quotations.UnitTests/OrderNoteValidatorTests.cs` (crear): NUL en los seis validadores.
- `Modules/Quotations/Modules.Quotations.UnitTests/SaveOrderEditsHarness.cs` (crear): el `NewHarness` de `SaveOrderEditsWholesaleReasonTests`,
  movido y con el catálogo por parámetro.
- `Modules/Quotations/Modules.Quotations.UnitTests/SaveOrderEditsWholesaleReasonTests.cs`: usa ese harness, sin cambiar sus afirmaciones.
- `Modules/Quotations/Modules.Quotations.UnitTests/SaveOrderEditsLimitsTests.cs` (crear): los topes en el borde.
- `Modules/Quotations/Modules.Quotations.IntegrationTests/OrderRequestLimitsApiTests.cs` (crear): el contrato HTTP.
- `ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: seis líneas nuevas, `… | . | notes`, una por validador.

Documentación:

- `README.md`: los topes y los 422 en «Pedidos: datos propios y pedido manual», y en «Observaciones», que el tope sólo rige al editar.
- `.claude/rules/quotations-pos-catalog.md`: una entrada con la regla de los topes.

## Pasos

Dos bloques, un commit por tarea. RED y GREEN con evidencia literal. La integración se filtra por nombre de prueba; la clase nueva corre completa
una vez, al final del bloque 2.

### Bloque 1: nulos y NUL

**Tarea 1. Elementos nulos** (CA-1)

1. Pruebas unitarias:
   - `SaveOrderEditsValidatorTests.ANullLineIsRejectedAtItsPosition`: `Items = [línea válida, null!]`. Afirma un solo error, en `Items[1]`.
   - `SaveOrderEditsValidatorTests.ANullGiftIsRejectedAtItsPosition`: igual, en `Gifts[1]`.
   - `SaveOrderEditsValidatorTests.TwoNullLinesAreNotARepeatedVariant`: `[null!, null!]`. Afirma errores en `Items[0]` e `Items[1]` y ninguno en `Items`.
   - `CreateOrderValidatorTests.ANullLineIsRejectedAtItsPosition` y `ANullGiftIsRejectedAtItsPosition`: lo mismo en `CreateOrderValidator`.
   - Los `RejectsARepeatedVariant`, `RejectsTheSameProductTwice` y `RejectsTheSameVariantTwiceAsAGift` siguen verdes sin tocarlos.
2. Pruebas HTTP, en `OrderRequestLimitsApiTests` (`IClassFixture<SharedQuotationsHost>`). El validador corre antes de cargar el pedido, así que
   basta un tenant registrado con `ManagerPermissions`, un id de pedido cualquiera y, en el `PUT`, `If-Match: "1"`:
   - `ANullLineIs422AtItsPosition`, `Theory`: `{put, preview, create, create-preview}` × `{items, gifts}` y `add-items` con `toAdd`. Afirma 422,
     `code` `validation.failed` y la clave literal `items[0]`, `gifts[0]` o `toAdd[0]`. En los casos de `gifts`, `items` lleva una línea válida.
   - `AddingWithoutAListIs422`: `{"toAdd": null}` y `{}` a `POST …/items`. Afirma la clave `toAdd`.
3. RED: 500 o `NullReferenceException`. Cambio:

   ```csharp
   internal static class OrderRequestRules
   {
       /// <summary>Si una variante se repite. Los nulos no cuentan: los rechaza NotNull en su posición.</summary>
       public static bool HasRepeatedVariant(IEnumerable<OrderItemAddition> lines);

       public static IRuleBuilderOptions<T, string?> IsStorableNote<T>(this IRuleBuilder<T, string?> rule);
   }

   // OrderEndpoints
   private static OrderItemAddition[] ToAdditions(IReadOnlyList<OrderEditItemRequest>? items) =>
       (items ?? [])
           .Select(item => item is null ? null! : new OrderItemAddition(item.VariantId, item.Quantity, item.UnitPrice))
           .ToArray();
   ```

   - `ToGiftAdditions` y `AddOrderItemsAsync` hacen lo mismo; este último parte de `request.ToAdd ?? []`. `ToEdits` llama a `ToAdditions(request.Items)`.
     Un comentario dice que el nulo pasa a propósito, para que el validador lo marque en su posición.
   - En los tres validadores: `RuleForEach(…).NotNull().WithMessage(…).ChildRules(…)`. Los duplicados de `items` y `gifts` usan
     `HasRepeatedVariant`, con sus mensajes de hoy. `HasDuplicates` se queda para los motivos y los comprobantes.
   - Crea `IsStorableNote` en la tarea 2, no acá.

Commit: `fix(quotations): answer 422 for a null order line instead of 500 (947)`

**Tarea 2. NUL en la nota** (CA-2)

1. Prueba unitaria, en `OrderNoteValidatorTests`: `ANoteWithANullCharacterIsRejectedOnItsField`, `Theory` con los seis validadores
   (`SaveOrderEditsValidator`, `PreviewOrderEditsValidator`, `CreateOrderValidator`, `PreviewOrderValidator`, `ConvertQuotationToOrderValidator`,
   `AddOrderPaymentProofsValidator`). Con `"a\0b"` afirma un solo error, en `Notes`. `AnOrdinaryOrAbsentNoteIsAccepted`: los seis aceptan `null`, `""` y
   `"Línea 1\nLínea 2"`.
2. Prueba HTTP: `ANoteWithANullCharacterIs422`, `Theory` con `put` y `preview`, con los mismos ids sueltos de la tarea 1. Afirma `validation.failed` y la
   clave `notes`.
3. Cambio: `IsStorableNote` con la condición del motivo (`note is null || !note.Contains('\0', StringComparison.Ordinal)`) y su mensaje;
   `RuleFor(x => x.Notes).IsStorableNote()` en `OrderEditsValidator`, `OrderDraftValidator`, `ConvertQuotationToOrderValidator` y
   `AddOrderPaymentProofsValidator`. `IOrderDraft` no declara `Notes`: agrégale `string? Notes { get; }`, que los dos records ya cumplen.
4. `EveryValidatorRuleKeepsItsHttpKey` se pone roja con seis claves nuevas. Agrégalas al snapshot en orden ordinal (la prueba deja el archivo esperado en
   `ValidationErrorKeys.actual.txt`). Si aparece otra diferencia, es un error del cambio.

Commit: `fix(quotations): answer 422 for an order note with a null character (947)`

### Bloque 2: los topes

**Tarea 3. Tope de las listas** (CA-3)

1. Mueve `NewHarness` a `SaveOrderEditsHarness` y deja verdes las pruebas de la 941. Es un movimiento, no una copia.
2. Pruebas, en `SaveOrderEditsLimitsTests`, sobre pedidos de `WholesaleOrderFixtures.Manual` y `Wholesale` con todas las variantes en el catálogo. Los
   esperados son literales (500, 501), no la constante:
   - `AnOrderCanGrowToFiveHundredLines`: 499 líneas guardadas y un cuerpo con esas y una más. Afirma 500 líneas en el pedido.
   - `TheLineFiveHundredAndOneIsRejected`: 500 guardadas y 501 en el cuerpo. Afirma `ValidationException` con un solo error, en `Items`, y el pedido
     intacto.
   - `AnOrderAlreadyOverTheLimitCanStillBeEdited`: 501 guardadas. El mismo cuerpo con otra nota se guarda; reemplazar una línea por otra (501) se
     guarda; 502 se rechaza en `Items`, con el tope 501 en el mensaje.
   - `GiftsHaveTheirOwnLimit`: pedido de una línea. 500 regalos se guardan; 501 se rechazan en `Gifts`.
   - `ReasonsHaveTheirOwnLimit`: pedido mayorista. 500 motivos de variantes ajenas se aceptan (se ignoran); 501 se rechazan en `WholesaleReasons`.
   - `AHugeListIsRejectedBeforeItsLinesAreChecked`: 501 elementos `null!`. Afirma un solo error, en `Items`, y no 501.
   - `AnOversizedListForAMissingOrderIsNotFound`: 501 líneas y un id que no existe. Afirma `ResourceNotFoundException`.
3. Prueba HTTP: `AListOverTheLimitIs422`, `Theory` con `put` y `preview`, sobre un pedido creado con una línea. Manda 501 líneas con ids al azar; afirma
   `validation.failed` y que `errors` sólo trae `items`.
4. RED: no compila o no rechaza. Cambio:

   ```csharp
   internal static class OrderEditLimits
   {
       public const int MaxListEntries = 500;
       public const int NotesMaxLength = 4000;

       public static Task EnsureListSizesAsync(
           IOrderEdits edits, IOrderRepository orders, Guid tenantId, Guid orderId, CancellationToken cancellationToken);

       public static void EnsureNotesLength(Order order, string? notes);
   }
   ```

   - `EnsureListSizesAsync` vuelve sin leer nada si las tres listas tienen 500 o menos (`null` cuenta como 0). Si no, lee el pedido con
     `FindUntrackedByIdAsync ?? throw OrderNotFound.ById(orderId)`, y el tope de cada lista es `Math.Max(MaxListEntries, guardados)`. Junta los
     fallos de las tres en una sola `ValidationException`, con `nameof(IOrderEdits.Items)`, `Gifts` y `WholesaleReasons`.
   - Los dos handlers la llaman entre `EnsureAuthorized` y `ValidateAndThrowAsync`.

Commit: `feat(quotations): cap the lists of an order edit without locking larger orders (947)`

**Tarea 4. Largo de la nota** (CA-2)

1. Pruebas, en `SaveOrderEditsLimitsTests`:
   - `ANoteOfFourThousandCharactersIsSaved`: 4.000 con espacios alrededor. Afirma 4.000 guardados.
   - `ALongerNoteIsRejectedOnItsField`: 4.001. Afirma un error en `Notes`, la nota anterior y la misma `Version`.
   - `AStoredLongNoteCanBeResentAndShortenedButNotExtended`: guarda 6.000 con `order.UpdateNotes`. Afirma que reenviarla con otra cantidad se guarda, que
     bajarla a 5.000 se guarda y que volver a 5.001 se rechaza.
   - `ALongNoteWithWindowsLineBreaksComesBackWithoutThem`: guardada con `\r\n` y más de 4.000; llega con `\n`. Afirma que se guarda.
   - `AStaleVersionWinsOverTheNoteLength`: versión vieja y 4.001. Afirma `RequestConcurrencyException`.
2. Prueba HTTP: `AStoredLongNoteDoesNotBlockTheOrder`. Crea el pedido con `POST /orders` y una nota de 6.000. Afirma que la vista previa y el `PUT` con esa
   nota responden 200, que el `GET` la trae entera y que con 6.001 los dos responden 422 en `notes`.
3. Cambio: `EnsureNotesLength` compara `notes?.Trim().Length ?? 0` contra `Math.Max(NotesMaxLength, order.Notes?.Length ?? 0)` y lanza
   `ValidationException` con `nameof(IOrderEdits.Notes)`. En el guardado va justo después de comparar la versión, antes de
   `WholesaleReasonEdits.PrepareAsync`; en la vista previa, después de `IsEditable`.
4. Pon al día los comentarios de `OrderEdits.cs` y `Order.Notes`: la columna no tiene tope; la edición sí, relativo a lo guardado.

Commit: `feat(quotations): cap the order note on edit without rejecting stored notes (947)`

**Tarea 5. Documentación y cierre del bloque**

1. `README.md` y `.claude/rules/quotations-pos-catalog.md`. La regla dice: los topes de la edición son relativos a lo guardado, viven en
   `OrderEditLimits` y no en el validador, y por qué (el pedido puede nacer más grande por otra ruta).
2. GREEN: `Modules.Quotations.UnitTests` y `ArchitectureTests` completos, `OrderRequestLimitsApiTests` completa y, filtradas,
   `WholesaleReasonApiTests` y `OrderEditsApiTests`.

Commit: `docs(quotations): document the limits of an order edit (947)`

### Cobertura

| Criterio | Tareas |
| --- | --- |
| CA-1 | 1, `ANullLineIs422AtItsPosition` y las unitarias |
| CA-2 | 2, `ANoteWithANullCharacterIs422`; 4, `AStoredLongNoteCanBeResentAndShortenedButNotExtended` y `AStoredLongNoteDoesNotBlockTheOrder` |
| CA-3 | 3, los bordes 500 y 501, y `AnOrderAlreadyOverTheLimitCanStillBeEdited` |

## Atajos prohibidos

Ninguno está aprobado en la tarjeta. Los que ésta tienta:

- Filtrar los nulos con `Where` u `OfType` en el endpoint: guarda un pedido que nadie pidió y corre las posiciones.
- Atrapar `NullReferenceException` o el `22021` de PostgreSQL y convertirlos en 422.
- Quitar el NUL de la nota en silencio, o truncar una nota larga.
- Un tope fijo en `OrderEditsValidator`, o subirlo «hasta que quepa todo», en vez de mirar lo guardado.
- Leer el pedido dos veces en todo guardado: la lectura extra sólo ocurre si una lista pasa de 500.
- Copiar `NewHarness` por tercera vez en vez de moverlo.
- Regenerar el snapshot entero sin leer la diferencia.
- Armar los esperados con `OrderEditLimits.MaxListEntries` o `NotesMaxLength`: la prueba no notaría un cambio del tope.
- Ampliar el cambio a lo que enumera «Lo que queda fuera».

## Lo que queda al criterio del implementador

- Los nombres de los métodos privados y cómo se arman los `Theory`, sin perder ningún caso.
- La forma de `SaveOrderEditsHarness`, mientras las afirmaciones de la 941 no cambien.
- La redacción de los comentarios, del README y de la regla, en español y tuteando.

No queda a su criterio: los topes, contra qué se comparan, el orden de las comprobaciones, las claves de `errors`, los mensajes ni las decisiones de
«Diseño».

## Ajustes de la revisión

La revisión amplió el alcance antes del merge (tarjeta `Deuda:`). Manda sobre lo que arriba diga otra cosa.

- **Versión vieja y lista sobre 500:** al guardar responde 412 y no el tope; el pedido pudo encoger. Sólo se compara cuando ya
  hubo que leer el pedido.
- **Tope de motivos:** el mayor entre 500, `RequestedLines` y las líneas pagadas, porque un mayorista sin captura las captura en
  el mismo guardado.
- **Entran los elementos nulos** de `proofs.add`, `proofs.update`, `withholdingPercentages`, `paymentProofs` y `updatedProofs`
  (antes en «Lo que queda fuera»).
- **Entra el NUL en `paymentMethod`** (crear y su vista previa). Los demás textos libres siguen fuera.
- **Un solo recorrido de duplicados y una sola condición de texto guardable**, en `OrderRequestRules`.
