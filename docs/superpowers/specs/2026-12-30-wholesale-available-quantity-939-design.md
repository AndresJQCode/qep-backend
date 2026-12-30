# 939 - Pedido mayorista 1: existencias disponibles por línea

- **Tarjeta:** 939 (`[backend]`), https://trello.com/c/REGn3YSs · **Clase:** compleja · **Rebanada:** 1 de 3
- **Rama:** `feature/wholesale-available-quantity-939` (sale de `develop` `b911d86a3`)
- **Habilita:** https://trello.com/c/GL8PaRUb

## Qué y por qué

El detalle y la vista previa de un pedido mayorista «Por aprobar» dicen cuánto hay disponible de cada línea, para que el mayorista vea
qué no puede despachar antes de aprobar. Hoy el pedido no muestra existencias.

Contrato aprobado por el owner (2026-12-30), bajo `/api/v1/tenants/{tenantId}`:

- `GET /orders/{id}` (`quotations.order.read`) y `POST /orders/{id}/preview` (`quotations.order.manage`). Ya existen, cambian.
- Cada línea trae `availableQuantity: number | null`. Nulo = no aplica: pedido no mayorista o ya aprobado, módulo `wms` apagado,
  producto que no maneja inventario, o regalo. Un valor negativo viaja como 0.
- Sin errores nuevos. No cambian los permisos, `PUT /orders/{id}`, `POST /orders/{id}/approve` ni el congelamiento al aprobar.

Criterios de aceptación, copiados de la tarjeta (la numeración es de este spec):

- **CA-1.** Suma lo disponible de todas las bodegas del dueño propio; la consignación de un cliente no cuenta.
- **CA-2.** Descuenta lo reservado por otros pedidos.
- **CA-3.** Un producto que maneja inventario y sin saldo responde 0, no nulo.
- **CA-4.** Responde nulo en cada caso de «no aplica».
- **CA-5.** La vista previa lo trae también para un producto recién agregado al pedido.
- **CA-6.** Una sola consulta para todas las líneas.
- **CA-7.** La falta de existencias nunca bloquea guardar ni aprobar.

Fuera de esta rebanada: el motivo del ajuste (2) y el aviso al distribuidor (3).

Necesidad: https://trello.com/c/hnycqkiI

Prototipo: no

Evidencia: ninguna

## Diseño

**Término** (de la tarjeta; `docs/glosario.md` se pone al día al cerrar la rama, no en ella):

- **Disponible** (`availableQuantity`): Existencias propias de un producto que no están reservadas por otros pedidos. _Evitar:_ stock,
  saldo.

En el código es `AvailableQuantity` (respuesta) e `IOrderAvailableQuantityLookup` (puerto).

### Piezas

| Capa | Pieza | Patrón y cambio |
| --- | --- | --- |
| `Modules.Quotations.Application` | `IOrderAvailableQuantityLookup` (nuevo) | Puerto de sólo lectura propio de Quotations; no nombra al WMS en la firma |
| `Bootstrapper` | `OrderAvailableQuantityLookup` (nuevo) | Adaptador en el composition root: módulo con `ITenantModules`, SQL por nombre sobre la conexión del `QuotationsDbContext` |
| `Modules.Quotations.Application` | `QuotationVariantRef.TracksInventory` | Dato del producto en el puerto que el compositor ya consulta; lo llena `QuotationProductLookup` |
| `Modules.Quotations.Application` | `OrderDto.AwaitingWholesaleApproval` | Copia de `Order.IsAwaitingWholesaleApproval`, como `DeliveryEditable` copia `IsEditable`. Interno: no va en `OrderResponse` |
| `Modules.Quotations.Application` | `QuotationItemResponse.AvailableQuantity` | Campo de la respuesta, último y con default `null`, como `FromPurchaseOrder` |
| `Modules.Quotations.Application` | `OrderResponseComposer` | Decide si aplica, hace la consulta y convierte ausente en 0 y negativo en 0 |

No hay migración, permiso, evento ni código de error nuevo. El dominio, `PreviewOrderEditsHandler`, `GetOrderByIdHandler`,
`SaveOrderEditsHandler` y `ApproveWholesaleOrderHandler` no cambian: nada de lo que guarda o aprueba lee existencias (CA-7).

### Quién decide qué

- **El adaptador** sólo responde lo que dice la base: `null` con `wms` apagado; una variante sin saldo no viene; un negativo viene
  negativo. Es la semántica de `IPurchasesStockReader`.
- **El compositor** aplica el contrato. Una línea aplica si el pedido está por aprobar, no es regalo, no es de servicio y su producto
  maneja inventario. Si ninguna aplica, no consulta.

La vista previa pasa por el mismo compositor con las líneas ya editadas en memoria: un producto recién agregado llega como una línea
más (CA-5). Cada línea lleva su `Id`, también las nuevas, así que el resultado se indexa por línea.

### Lo verificado en el código

- `wms.v_stock_summary.available` (`InventoryLedgerSql.CreateStockSummaryViewWithDemandReservations`) es lo físico en estado
  `Available`, menos lo apartado y menos las reservas de demanda abiertas; puede ser negativo. La vista da una fila por dueño,
  bodega y variante.
- **Se suma primero y se recorta después.** La reserva de demanda cae en la bodega principal aunque la mercancía esté en otra, así que
  recortar por bodega daría de más.
- El pedido por aprobar no reserva (`DocumentStockMachine`: `OrderCreated when !AwaitingWholesaleApproval`): no se descuenta a sí mismo.
- «Por aprobar» es `Order.IsAwaitingWholesaleApproval`: `Source = Wholesale`, `Status = Open` y sin `WholesaleApprovedAt`. **No sirve
  `OrderDto.Wholesale`:** es `null` en un pedido cuyo distribuidor se eliminó (`Order.ReleaseWholesaleBuyer`), que sigue por aprobar, y
  dice `Pending` en uno anulado sin aprobar.
- `Product.TracksInventory` ya es `false` en un servicio. La línea congela su tipo, y el WMS salta la línea de servicio aunque el
  producto haya cambiado (`InventoryLineFilter`): el compositor mira los dos.
- Un pedido mayorista no admite regalos (`order.gift.wholesale_not_supported`). El nulo del regalo se cumple igual, en el compositor.
- `ITenantModules` memoiza por request: preguntar por `wms` no agrega un viaje si ya se resolvió.

### Decisiones

`Decisión tomada: todas las respuestas que usan OrderDetailResponse (PUT /orders/{id}, items, send, buyer-account, GET por cotización…) traen el mismo valor que el GET, porque pasan por el mismo compositor; alternativa: mandar null fuera de GET y preview; se deshace con: un parámetro en ComposeAsync que sólo esas dos rutas activen; fuente: el contrato define null como «no aplica» y ahí mentiría, y qep-frontend escribe la respuesta del PUT en la caché del detalle (use-save-order-edits.ts, use-order-buyer-account.ts). El cuerpo, las reglas, los errores y el ETag del PUT no cambian; /approve responde OrderResponse, sin líneas.`

`Decisión tomada: availableQuantity va en QuotationItemResponse, así que las cotizaciones y POST /orders/preview lo traen siempre en null; alternativa: un tipo de línea propio del pedido; se deshace con: separar el tipo; fuente: FromPurchaseOrder e IsGift ya siguen ese camino en QuotationsDtos.cs.`

`Decisión tomada: no exigir wms.stock.read para ver el disponible; alternativa: null sin ese permiso, como VisibleStockReader en Compras; se deshace con: IExecutionContext.HasPermission en el compositor; fuente: el contrato aprobado fija los permisos del pedido y enumera los casos de null, y la falta de permiso no está entre ellos.`

`Decisión tomada: un pedido mayorista anulado sin aprobar responde null; alternativa: seguir calculando porque su approval dice Pending; se deshace con: mirar sólo Source y WholesaleApprovedAt; fuente: Order.IsAwaitingWholesaleApproval y .claude/rules/mayorista-compras.md («pendiente es Open sin wholesale_approved_at»).`

`Decisión tomada: un pedido por aprobar cuyo distribuidor se eliminó sí trae el disponible; alternativa: null porque su bloque wholesale es null; se deshace con: usar OrderDto.Wholesale como condición; fuente: Order.IsAwaitingWholesaleApproval no mira el comprador y ese pedido se puede aprobar.`

`Decisión tomada: una variante que ya no existe en el catálogo responde null; alternativa: 0; se deshace con: tratar la ausencia como «maneja inventario»; fuente: InventoryLineFilter la salta (UnknownVariant) y sin producto no se sabe si maneja inventario.`

`Decisión tomada: TracksInventory va en QuotationVariantRef con default true; alternativa: que el adaptador nuevo lea catalog.products por SQL; se deshace con: quitar el campo; fuente: el compositor ya consulta ese puerto y CatalogDtos define «ausente es true».`

`Decisión tomada: la prueba de la reserva aplica el evento real del outbox con IInventoryEventApplier, que es público; alternativa: abrir los internals de Wms.Infrastructure a las pruebas de Quotations para usar WmsInventoryEventsProcessor; se deshace con: agregar el InternalsVisibleTo; fuente: Modules.Wms.Infrastructure.csproj sólo los abre a las pruebas del WMS, y el host del pool no corre workers.`

### Alternativas descartadas

- **Camino corto: consultar el WMS desde el endpoint o el compositor.** Quotations no referencia al WMS (`ArchitectureTests`).
- **Reusar `IPurchasesStockReader`.** Es de Compras y lee `on_hand`, que no descuenta reservas; Quotations no referencia Compras.
- **Consultar por línea.** Rompe CA-6.
- **Hacerlo en los handlers.** Habría que repetirlo en `GetOrderByIdHandler` y `PreviewOrderEditsHandler`; el compositor ya resuelve ahí
  lo que viene de otros módulos.
- **Recalcular el disponible con `stock_balances` y `reservations`.** Duplica la única definición de `available`, que es la vista.

## Código a imitar

| Pieza nueva | Modelo |
| --- | --- |
| `IOrderAvailableQuantityLookup` | `src/Modules/Quotations/Modules.Quotations.Application/IOrderVariantCostLookup.cs` (la interfaz) y `IPurchasesStockReader` en `src/Modules/Purchases/Modules.Purchases.Application/Ports.cs` (la semántica) |
| `OrderAvailableQuantityLookup` | `src/Bootstrapper/PurchasesStockReader.cs` |
| Recorte y «ausente es 0» | `src/Modules/Purchases/Modules.Purchases.Application/VisibleStockReader.cs` |
| Campo en la línea | `FromPurchaseOrder` en `QuotationsDtos.cs` y `OrderResponseComposer.cs` |
| Campo interno del DTO | `DeliveryEditable` en `OrdersDtos.cs` y `OrderMapping.cs` |
| `StubOrderAvailableQuantityLookup` | `StubQuotationProductLookup` en `QuotationsTestDoubles.cs` |
| `WmsStockSeeding` | `PostStockAsync` de `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/SupplierProductApiTests.cs`; la transacción, `PostAsync` de `tests/Modules/Wms/Modules.Wms.IntegrationTests/WmsLedgerSeeding.cs` |
| `OrderAvailableQuantityApiTests` | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/WmsOrderPackedConsumerTests.cs`; el JSON crudo, `OrderContractApiTests.cs` |

## Reglas del repo que aplican

- `CLAUDE.md`: backend for frontend (el motivo se escribe en el DTO), aislamiento de tenant (todo método recibe `tenantId`), TDD, y la
  línea `Session:` en cada commit.
- `.claude/rules/sql-entre-modulos.md`: SQL por nombre en Bootstrapper; la columna que se lee se anota ahí con la prueba que la amarra.
- `.claude/rules/mayorista-compras.md`: qué es «Por aprobar» y el pedido sin distribuidor.
- `.claude/rules/wms.md`: «Maneja inventario» y quién escribe `reserved`.
- `.claude/rules/quotations-pos-catalog.md`: módulo de Quotations; léela antes de tocar los DTO.
- `.claude/rules/pruebas-y-entorno-local.md`: la regla del cálculo va en unitarias; el host con Postgres, sólo para el SQL y el HTTP.

## Archivos

Producción:

- `src/Modules/Quotations/Modules.Quotations.Application/IOrderAvailableQuantityLookup.cs` (crear): el puerto.
- `src/Bootstrapper/OrderAvailableQuantityLookup.cs` (crear): el adaptador con la consulta.
- `src/Bootstrapper/Registration/QuotationsRegistration.cs`: registra el puerto, scoped, junto a `IQuotationProductLookup`.
- `src/Modules/Quotations/Modules.Quotations.Application/IQuotationProductLookup.cs`: `QuotationVariantRef.TracksInventory`.
- `src/Bootstrapper/QuotationProductLookup.cs`: llena `TracksInventory`.
- `src/Modules/Quotations/Modules.Quotations.Application/OrdersDtos.cs`: `OrderDto.AwaitingWholesaleApproval`.
- `src/Modules/Quotations/Modules.Quotations.Application/OrderMapping.cs`: lo llena.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationsDtos.cs`: `QuotationItemResponse.AvailableQuantity`.
- `src/Modules/Quotations/Modules.Quotations.Application/OrderResponseComposer.cs`: la regla y la dependencia nueva.

Pruebas:

- `tests/Bootstrapper/Bootstrapper.UnitTests/QuotationProductLookupTests.cs`: `TracksInventory` sale del producto.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/WmsStockSeeding.cs` (crear): bodega con bin, dueño cliente, ajuste
  contabilizado y aplicación de los eventos de pedido.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderAvailableQuantityLookupTests.cs` (crear): el adaptador contra el
  esquema migrado.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderAvailableQuantityApiTests.cs` (crear): el contrato por HTTP.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrderResponseComposerTests.cs`: la regla del compositor; su fábrica
  `Composer(...)` recibe el doble nuevo.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsTestDoubles.cs`: `StubOrderAvailableQuantityLookup`.
- Sólo el argumento nuevo del constructor de `OrderResponseComposer`, en `tests/Modules/Quotations/Modules.Quotations.UnitTests/`:
  `CompanyWithoutBankAccountComposerTests.cs`, `ExportOrderPdfHandlerTests.cs`, `ItemizesTaxResponseTests.cs`,
  `OrderStoreFactoryTests.cs` y `SendOrderHandlerTests.cs`.

Documentación:

- `.claude/rules/sql-entre-modulos.md`: qué columnas lee `OrderAvailableQuantityLookup` y qué prueba las amarra.
- `README.md`, «Mayorista: órdenes de compra vinculadas»: `availableQuantity` y sus casos de nulo.

## Pasos

Dos bloques, un commit por tarea. RED y GREEN con evidencia literal; el RED de compilación es la salida del build, sin contenedores. La
integración se filtra por nombre de prueba, y las dos clases nuevas corren completas una vez, al final del bloque 2.

### Bloque 1: los datos

**Tarea 1. El puerto de productos dice si el producto maneja inventario** (prepara CA-3 y CA-4)

1. Prueba, en `QuotationProductLookupTests`: `QuotationLookupSaysWhetherTheProductTracksInventory`, `Theory` con `true` y `false`. Arma
   `VariantWorld.Create(TenantId, Now, tracksInventory: tracks)` y afirma que `found[world.Medium.Id.Value].TracksInventory` es el
   literal del caso.
2. Cambio: en `QuotationVariantRef`, de último, `bool TracksInventory = true`, con su `<param>` (el valor del producto hoy, no
   congelado). `QuotationProductLookup` pasa `TracksInventory: pair.Product.TracksInventory`, el getter que ya aplica la regla del
   servicio.

Commit: `feat(quotations): expose whether a product tracks inventory in the product lookup (939)`

**Tarea 2. Puerto y adaptador del disponible** (CA-1, CA-2 y el módulo apagado de CA-4)

1. Ayudas en `WmsStockSeeding` (`internal static`), por los endpoints reales del WMS y con un cliente propio que lleva
   `WmsPermissions.WarehouseManage`, `OwnerManage`, `DocumentRead`, `AdjustmentPropose` y `AdjustmentApprove`:

   ```csharp
   Task<(Guid WarehouseId, Guid BinId)> CreateWarehouseWithBinAsync(HttpClient wms, Guid tenantId, string code)
   Task<Guid> CreateClientOwnerAsync(HttpClient wms, Guid tenantId, string name)          // POST /wms/owners
   Task PostStockAsync(HttpClient wms, Guid tenantId, Guid warehouseId, Guid binId, Guid variantId, decimal quantity, Guid? ownerId = null)
   Task ApplyOrderCreatedEventsAsync(QepApiFactory factory)
   ```

   La última lee `OutboxMessagesAsync(factory, "quotations.order.created.v1")` y, por mensaje y en su scope, abre
   `IWmsUnitOfWork.BeginTransactionAsync`, llama `IInventoryEventApplier.ApplyAsync(new InventoryMessage(id, evento, json, fecha, 1))`
   y confirma con `SaveChangesAsync`.
2. Pruebas, en `OrderAvailableQuantityLookupTests` (`IClassFixture<SharedQuotationsHost>`). Resuelven el puerto del contenedor y
   prenden `wms` con `EnableModuleAsync(factory, tenantId, TenantModuleKeys.Wms)`:
   - `AvailableAddsEveryOwnWarehouseAndSkipsConsignment`: 10 en `BOG` y 5 en `MED` del dueño propio, más 100 en `BOG` de un dueño
     cliente. Afirma 15.
   - `AvailableDiscountsWhatOtherOrdersReserved`: 10 propias; un pedido manual de 4 (`POST /orders`) y un pedido mayorista por aprobar de
     1 de la misma variante; aplica los eventos. Afirma 6: resta el manual y no el que espera aprobación. Para compartir la variante, el
     pedido manual usa el `ProductId` que devuelve `CreateWholesaleOrderAsync`.
   - `AVariantReservedWithoutStockIsNegative`: sin existencias y un pedido manual de 3. Afirma -3.
   - `AVariantWithoutBalanceIsAbsent`: `wms` prendido y sin movimientos. Afirma que el diccionario existe y no trae la variante.
   - `AnotherTenantsStockIsNotRead`: 10 en un tenant; se pregunta por la misma variante desde otro con `wms` prendido. Afirma vacío.
   - `WithTheWmsModuleOffThereIsNothingToRead`: 10 existencias y luego `DisableModuleAsync`. Afirma `null`.
3. RED: no compila, falta el puerto. Cambio:

   ```csharp
   public interface IOrderAvailableQuantityLookup
   {
       Task<IReadOnlyDictionary<Guid, decimal>?> FindAvailableAsync(
           Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken);
   }
   ```

   `internal sealed class OrderAvailableQuantityLookup(QuotationsDbContext quotations, ITenantModules modules)`: `null` si `wms` no está
   prendido; vacío sin variantes; si no, esta única consulta con `SqlQuery<AvailableRow>` y las variantes sin repetir en un arreglo:

   ```sql
   SELECT s.variant_id AS "VariantId", sum(s.available) AS "Available"
   FROM wms.v_stock_summary s
   JOIN wms.owners o ON o.id = s.owner_id AND o.tenant_id = s.tenant_id
   WHERE s.tenant_id = {tenantId} AND o.kind = 'Self' AND s.variant_id = ANY({wanted})
   GROUP BY s.variant_id
   ```

   El comentario de la clase dice qué columnas lee por nombre y qué prueba las amarra. Se registra en `QuotationsRegistration`.
4. En el mismo commit, la entrada de `.claude/rules/sql-entre-modulos.md`: `wms.v_stock_summary (tenant_id, variant_id, owner_id,
   available)` y `wms.owners (id, tenant_id, kind)`; renombrar compila y deja el detalle de un pedido mayorista por aprobar en 500.

Commit: `feat(quotations): read the available quantity of order variants from the warehouse (939)`

### Bloque 2: la respuesta

**Tarea 3. Cada línea trae `availableQuantity`** (CA-1 a CA-7)

1. Doble: `StubOrderAvailableQuantityLookup(IReadOnlyDictionary<Guid, decimal>? available)`, que devuelve sólo lo pedido o `null`. En las
   fábricas que no prueban el disponible va con `null`.
2. Unitarias, en `OrderResponseComposerTests`, con `WholesaleOrderFixtures.Wholesale` y un `QuotationVariantRef` por variante:
   - `AnOrderAwaitingApprovalCarriesTheAvailableQuantityOfEachLine`: dos líneas con 7 y 2,5. Afirma `[7m, 2.5m]`.
   - `ATrackedProductWithoutBalanceHasZeroAvailable`: diccionario vacío. Afirma `0m`, no `null` (CA-3).
   - `ANegativeAvailabilityTravelsAsZero`: -3. Afirma `0m`.
   - `AvailableQuantityDoesNotApply`, `Theory` (CA-4): pedido manual, aprobado, anulado sin aprobar, módulo apagado (doble con `null`),
     producto con `TracksInventory: false`, línea `Service` y variante ausente del catálogo. El doble tiene 7 para la variante en todos,
     salvo el del módulo. Afirma `null`.
   - `AGiftHasNoAvailableQuantityAndThePaidLineOfTheSameVariantDoes`: dos líneas del DTO con la misma variante, una con `IsGift = true`
     puesta con `with` porque el dominio no la admite. Afirma `null` en el regalo y `7m` en la pagada.
   - `AnOrderWhoseDistributorWasRemovedStillCarriesTheAvailableQuantity`: `ReleaseWholesaleBuyer(Now)` y 7. Afirma `7m` y
     `response.Wholesale` nulo.
3. HTTP, en `OrderAvailableQuantityApiTests` (`IClassFixture<SharedQuotationsHost>`, `ManagerPermissions`, sin `wms.stock.read`):
   - `TheDetailCarriesTheAvailableQuantityUntilTheOrderIsApproved`: 10 existencias. Lee el JSON crudo: `items[0].availableQuantity` es 10;
     aprueba, y el campo está presente y en `null`.
   - `ThePreviewCarriesTheAvailableQuantityOfAJustAddedProduct`: vista previa con la línea del pedido y un producto nuevo con 8
     existencias. Afirma 8 en la nueva, y que el `GET` siguiente trae sólo la original (CA-5).
   - `OneStatementReadsTheAvailabilityOfEveryLine`: guarda el pedido con tres productos y mide el `GET` con `StatementsOfAsync`. Afirma una
     sola sentencia con `wms.v_stock_summary` (CA-6).
   - `MissingStockNeverBlocksSavingOrApproving`: sin existencias, `PUT` con cantidad 50 responde 200 y trae 0 en la línea;
     `POST …/approve` responde 200 (CA-7).
   - `WithTheWmsModuleOffTheAvailableQuantityIsNull`: el tenant recién registrado, sin prender `wms`. Afirma `null` en el JSON.
4. RED: el build falla por `AvailableQuantity` y por el argumento del constructor. Cambio:
   - `OrderDto`: de último, `bool AwaitingWholesaleApproval = false`; `OrderMapping.ToDto` pasa `order.IsAwaitingWholesaleApproval`.
   - `QuotationItemResponse`: de último, `decimal? AvailableQuantity = null`. El comentario dice por qué viaja (la pantalla marca lo que no
     se puede despachar y no puede sumar bodegas ni reservas), cuándo es nulo y que sólo lo llena el detalle del pedido.
   - `OrderResponseComposer`: último parámetro `IOrderAvailableQuantityLookup availableQuantityLookup`, y este método, después de leer
     `products`:

   ```csharp
   private async Task<IReadOnlyDictionary<Guid, decimal>> AvailableByLineAsync(
       Guid tenantId, OrderDto order, IReadOnlyDictionary<Guid, QuotationVariantRef> products, CancellationToken cancellationToken)
   {
       var lines = order.AwaitingWholesaleApproval
           ? order.Items.Where(item => HasAvailableQuantity(item, products)).ToArray()
           : [];
       if (lines.Length == 0)
       {
           return new Dictionary<Guid, decimal>();
       }

       var available = await availableQuantityLookup.FindAvailableAsync(
           tenantId, lines.Select(line => line.VariantId).Distinct().ToArray(), cancellationToken);
       return available is null
           ? new Dictionary<Guid, decimal>()
           : lines.ToDictionary(line => line.Id, line => Math.Max(0m, available.GetValueOrDefault(line.VariantId)));
   }

   private static bool HasAvailableQuantity(QuotationItemDto item, IReadOnlyDictionary<Guid, QuotationVariantRef> products) =>
       !item.IsGift
       && item.Kind != nameof(ProductKind.Service)
       && products.GetValueOrDefault(item.VariantId) is { TracksInventory: true };
   ```

   En el `with` de la línea: `AvailableQuantity = availableByLine.TryGetValue(item.Id, out var available) ? available : null`.
5. GREEN: `Modules.Quotations.UnitTests` completo, `Bootstrapper.UnitTests` filtrado a `QuotationProductLookupTests`,
   `ArchitectureTests`, y las dos clases de integración nuevas.

Commit: `feat(quotations): show the available quantity per line on orders awaiting approval (939)`

**Tarea 4. README** (sin prueba: es documentación)

En «Mayorista: órdenes de compra vinculadas», junto a «Aprobar»: qué es `availableQuantity`, en qué rutas viaja, sus casos de nulo, que un
negativo es 0, y que no bloquea guardar ni aprobar.

Commit: `docs(quotations): document the available quantity of wholesale orders (939)`

### Cobertura

| Criterio | Tarea |
| --- | --- |
| CA-1 | 2, `AvailableAddsEveryOwnWarehouseAndSkipsConsignment` |
| CA-2 | 2, `AvailableDiscountsWhatOtherOrdersReserved` |
| CA-3 | 3, `ATrackedProductWithoutBalanceHasZeroAvailable` |
| CA-4 | 2, `WithTheWmsModuleOffThereIsNothingToRead`; 3, `AvailableQuantityDoesNotApply`, `AGiftHasNoAvailableQuantityAndThePaidLineOfTheSameVariantDoes` y las dos de HTTP con `null` |
| CA-5 | 3, `ThePreviewCarriesTheAvailableQuantityOfAJustAddedProduct` |
| CA-6 | 3, `OneStatementReadsTheAvailabilityOfEveryLine` |
| CA-7 | 3, `MissingStockNeverBlocksSavingOrApproving` |

## Atajos prohibidos

Ninguno está aprobado en la tarjeta. Los que ésta tienta:

- Referenciar el WMS desde Quotations, o inyectar `QuotationsDbContext` en el compositor, para ahorrarse el puerto.
- Leer `on_hand` copiando `PurchasesStockReader` tal cual: no descuenta reservas y la prueba de las bodegas igual pasaría.
- Recortar a 0 dentro del SQL (`greatest`): esconde el negativo en el adaptador y, puesto por bodega, da un total falso.
- Convertir `null` en 0 con el módulo apagado, o un producto sin saldo en `null`: son casos distintos del contrato.
- Usar `order.Wholesale?.Approval == "Pending"` como condición: falla con el pedido anulado y con el que perdió a su distribuidor.
- Un `catch` alrededor de la consulta para que el detalle «no falle»: escondería una columna renombrada.
- Sembrar `wms.stock_balances` o `wms.reservations` con `INSERT`: la prueba pasaría aunque el WMS cambie cómo reserva.
- Calcular el valor esperado con la misma consulta del adaptador. Los esperados son literales.
- Cambiar un permiso, una validación o el dominio para «avisar» de la falta de existencias: es de otra rebanada.

## Lo que queda al criterio del implementador

- El reparto interno de `WmsStockSeeding` y los nombres de sus parámetros, mientras siembre por los caminos reales.
- Cómo se arman los casos de `AvailableQuantityDoesNotApply` (`TheoryData` o un `Fact` por caso), sin perder ninguno.
- La redacción de los comentarios, de la entrada de la regla y del README, en español y tuteando.
- El orden de las pruebas dentro de cada tarea.

No queda a su criterio: el nombre y el tipo de `availableQuantity`, los casos de nulo, la consulta ni las decisiones de «Diseño».
