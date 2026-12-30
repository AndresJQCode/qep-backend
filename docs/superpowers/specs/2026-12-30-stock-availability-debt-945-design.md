# 945 - Deuda de existencias disponibles: demanda de lote y serie, vista del resumen y siembra compartida

- **Tarjeta:** 945 (`[backend]`), https://trello.com/c/pymTl3JO · **Clase:** compleja
- **Rama:** `feature/stock-availability-debt-945` (sale de `develop` `bb2452cbd`)
- **Origen:** 939, https://trello.com/c/REGn3YSs
  ([`spec`](2026-12-30-wholesale-available-quantity-939-design.md))

## Qué y por qué

El WMS aparta la línea de una variante con lote o serie (o con más decimales que su perfil) antes de reservar, así que un pedido
abierto de 8 deja 10 disponibles donde quedan 2, y el mayorista aprueba lo que no puede despachar. Además, la vista de donde sale
ese número lee los saldos de todas las empresas, y la siembra de existencias está copiada en tres archivos de pruebas.

Criterios de aceptación, copiados de la tarjeta (la numeración es de este spec):

- **CA-1.** Un pedido abierto de una variante con lote o con serie resta del disponible, y al asignarse en una salida no se resta dos
  veces, con prueba de cada caso. La prueba que hoy afirma 10 pasa a afirmar 2, y se quita la excepción del puerto, el DTO y el README.
- **CA-2.** Queda anotado el plan de la consulta con volumen; si recorre saldos de otros tenants, la vista se corrige sin cambiar sus
  columnas.
- **CA-3.** Una sola siembra de existencias la usan los tres archivos, con sus pruebas en verde.

Prototipo: no

Necesidad: https://trello.com/c/hnycqkiI

Evidencia: ninguna

## Diseño

### Piezas

| Capa | Pieza | Patrón y cambio |
| --- | --- | --- |
| `Modules.Wms.Application` | `InventoryLineFilter.ReservesDemand(SkipReason)` | Regla pura: qué líneas apartadas del ledger sí reservan demanda (`LotOrSerial`, `Precision`) |
| `Modules.Wms.Application` | `InventoryEventApplier` | Orquesta: al reservar y al reemplazar abre también esas líneas; al deshacer, las reabre |
| `Modules.Wms.Application` / `Infrastructure` | `IDemandReservations` / `DemandReservations` | Puerto y adaptador: `ReopenConsumedAsync` reemplaza a `ReopenAsync`, que nadie usa en producción; `RaiseAsync`, nuevo |
| `Modules.Wms.Application` | `OutboundOrderAdjuster` | Usa `RaiseAsync` para lo que sube |
| `Modules.Wms.Infrastructure` | `InventoryLedgerSql` y migración `ReadStockSummaryInOnePass` | Vista en SQL crudo, constante nueva; `CREATE OR REPLACE` |
| `tests/Shared` | `WmsStockSeeding` | Archivo enlazado, no proyecto |

No cambian el dominio, `DocumentStockMachine`, `DocumentStockState`, el ledger, ningún contrato HTTP, permiso, evento ni código de error.

### El ciclo de la demanda de una línea con lote, serie o decimales de más

«Apartada» sigue queriendo decir «el ledger del inventario básico no la mueve»: su id sigue en `skipped_line_ids`, y por eso
`TakeOutAsync` la excluye del asiento. Lo único nuevo es que, además, tiene reserva de demanda.

| Momento | Qué pasa con la reserva | Ledger |
| --- | --- | --- |
| Pedido creado, o mayorista aprobado (`Reserve`) | Se abre por la cantidad de la línea, en la bodega principal | Nada |
| Editado (`ReplaceReservation`) | `CloseAllAsync` cierra todas y se abren las de ahora, con el filtro de ahora | Nada |
| Anulado o eliminado (`Release`) | `CloseAllAsync` | Nada |
| Preparado a mano o archivado sin preparar (`TakeOut`) | `ConsumeAllAsync` ya consume todas las del documento | Sólo las líneas no apartadas |
| Desmarcado o desarchivado (`CompensateAndReserve`) | Las movidas se reabren desde sus movimientos, como hoy; las apartadas, desde su última reserva **consumida** | Reversa sólo de lo movido |
| Asignado en una salida (también cruce de muelle) | `ShrinkAsync` cierra la demanda y abre el resto: lo asignado pasa a `reserved` del saldo | `ReservationShift`, como hoy |
| Faltante o cancelación de un `Pick`, `Pack`, `Replenish` o `CrossDock` | `RestoreAsync` la devuelve a demanda (hoy no hace nada para estas líneas, porque no tienen fila) | Como hoy |
| Aceptar corto | `ShrinkAsync` por lo renunciado | Nada |
| Cancelar la salida | `CloseAllAsync` | Suelta lo asignado |
| Despachar | No queda demanda: `Packed` exige que nada esté corto. Las asignadas se consumen | Salida del lote o la serie, como hoy |

**Ninguna queda abierta para siempre:** cada salida del estado `Reserved` cierra, consume o entrega la demanda al pedido de salida, y
éste sólo termina en `Shipped` o `Cancelled`. Los cierres buscan por documento, no por línea ni por motivo, así que alcanzan las nuevas
sin tocarlas. Lo que queda corto por decimales (pide 1,5 y la variante admite enteros: se asigna 1 y queda 0,5 de demanda) espera como
cualquier faltante, hasta aceptar corto o cancelar.

Compras y POS también pasan por el filtro, pero nunca reservan: su línea apartada sigue sin efecto.

**Por qué reabrir desde la última consumida.** Una línea apartada no tiene movimientos de donde leer. La última fila de demanda de la
línea dice la verdad: `Consumed` si salió en este `TakeOut`; `Released` si una edición la quitó. Mientras el pedido está preparado, la
máquina ignora las ediciones, igual que con las líneas movidas.

**Una colisión que este cambio extiende a los lotes.** `OutboundOrderAdjuster` hace `OpenAsync` por lo que sube una línea. Si a esa línea
ya le quedaba demanda abierta (un faltante sin reponer), chocaría con `IX_reservations_open_demand` y sería un 500. Sale de leer el
código y hoy alcanza sólo a las variantes sin seguimiento; con este cambio alcanzaría a las de lote y serie. `RaiseAsync` suma a la
abierta, o abre si no hay.

### Quién lee el número y cómo le cambia

| Lector | Cambio |
| --- | --- |
| `availableQuantity` del pedido mayorista (`OwnStockReader`, `available`) | Resta también esos pedidos: es CA-1 |
| Existente de `link-candidates` en Compras (`OwnStockReader`, `on_hand`) | Ninguno |
| `GET /wms/stock/summary` y los totales de `GET /wms/stock` | `reserved` sube y `available` baja (puede ser negativo); `onHand` y `pickable`, igual |
| Filas por ubicación de `GET /wms/stock` y su exportación | Ninguno: la demanda no tiene ubicación |
| Aviso de cambio de saldo (`BalanceChangePublisher`) | Sale también al abrir o cerrar estas reservas, por la misma cola |
| Asignación, reposición, reubicación, conteos, sondas de «con existencias» | Ninguno: leen `stock_balances` o reservas con ubicación. Cambiar el seguimiento de una variante se permite igual que hoy |
| Contador `qep.wms.inventory.lines_skipped` y su log | Ninguno: la línea sigue sin moverse |

### Documentos que ya existen, idempotencia y réplicas viejas

- **Pedidos abiertos antes del cambio:** no tienen fila de demanda y nada falla: cerrar, consumir, reducir y reabrir sobre cero filas
  no hacen nada. Siguen sin restar, como hoy, hasta que se editen, se asignen o se cierren.
- **Idempotencia:** la de hoy. Candado `inventory-document`, versión del documento, inbox e índice único de la abierta por línea.
- **Pods viejos durante el rollout:** cierran y consumen por documento, así que no dejan abierta una fila de un pod nuevo. Si un pod
  viejo crea, edita o desmarca, esa línea queda sin demanda: el número de hoy, no uno peor. Lo mismo vale para revertir el código.
- **La migración es aditiva:** mismas siete columnas, orden y tipos; los pods viejos leen la vista nueva igual.

### La vista

Medido al escribir este spec en un `postgres:18-alpine` desechable, con las tablas, los índices y la vista copiados (sin FK ni datos
reales): 50 tenants, 400 000 saldos (8 000 por tenant), 200 000 reservas (40 000 abiertas), la consulta de `OwnStockReader` con 20
variantes:

| Vista | Saldos leídos | Tiempo |
| --- | --- | --- |
| Actual | 400 000, los de los 50 tenants (`CTE physical`, materializado) | 620 a 840 ms |
| Con `NOT MATERIALIZED` | 8 000 y 80: el segundo uso baja las variantes; el del `LEFT JOIN`, sólo el tenant | 8 a 9 ms |
| Una pasada (`UNION ALL` y un `GROUP BY`) | 80, los de las variantes pedidas | 0,3 a 0,4 ms |

Las tres devuelven las mismas 200 000 filas (`EXCEPT ALL` en los dos sentidos: 0). La sospecha de la tarjeta es cierta. El implementador
la repite sobre el esquema migrado antes de cambiar nada (tarea 6).

**Criterio de decisión:** la vista se corrige si el plan lee más saldos que los del tenant (8 000). Si en el esquema migrado no pasa, no
hay migración: la prueba de plan queda como caracterización, y se anota el plan igual.

SQL de la constante nueva, `InventoryLedgerSql.CreateStockSummaryViewInOnePass`:

```sql
CREATE OR REPLACE VIEW wms.v_stock_summary AS
SELECT x.tenant_id, x.owner_id, x.warehouse_id, x.variant_id,
       sum(x.on_hand) AS on_hand, sum(x.received) AS received, sum(x.available) AS available, sum(x.pickable) AS pickable,
       sum(x.reserved) AS reserved, sum(x.blocked) AS blocked, sum(x.in_transit) AS in_transit
  FROM (
    SELECT r.tenant_id, r.owner_id, r.warehouse_id, r.variant_id,
           CASE WHEN NOT r.is_virtual THEN r.on_hand ELSE 0 END                                                      AS on_hand,
           CASE WHEN NOT r.is_virtual AND r.status = 'Received' THEN r.on_hand ELSE 0 END                            AS received,
           r.available, r.pickable,
           CASE WHEN NOT r.is_virtual THEN r.reserved ELSE 0 END                                                     AS reserved,
           CASE WHEN NOT r.is_virtual AND r.status IN ('Blocked', 'Quarantine', 'Damaged') THEN r.on_hand ELSE 0 END AS blocked,
           CASE WHEN r.location_role = 'Transit' THEN r.on_hand ELSE 0 END                                           AS in_transit
      FROM wms.v_stock_rows r
    UNION ALL
    SELECT d.tenant_id, d.owner_id, d.warehouse_id, d.variant_id, 0, 0, -d.quantity, 0, d.quantity, 0, 0
      FROM wms.reservations d
     WHERE d.status = 'Open' AND d.location_id IS NULL) x
 GROUP BY x.tenant_id, x.owner_id, x.warehouse_id, x.variant_id;
```

`Up`: esa constante. `Down`: `CreateStockSummaryViewWithDemandReservations`. No toca filas. Las constantes viejas no se editan: las usan
migraciones aplicadas.

### Decisiones

`Decisión tomada: la línea apartada por lote, serie o decimales conserva su id en skipped_line_ids y además abre demanda; alternativa: una columna nueva con las líneas que sólo reservan; se deshace con: agregar la columna; fuente: InventoryEventApplier.TakeOutAsync excluye del asiento por SkippedLineIds, también en los pods viejos.`

`Decisión tomada: Precision reserva la cantidad exacta del pedido, sin truncar; alternativa: truncarla a la precisión del perfil; se deshace con: redondear en el aplicador; fuente: la tarjeta pide reservar también esas líneas, reservations.quantity es numeric(18,6), la línea del pedido es numeric(10,2) y OutboundAllocator ya deja la fracción como faltante.`

Corrección de la revisión sobre la decisión anterior: Quotations no limita los decimales, así que la cantidad de una línea apartada se
redondea a los 6 decimales de `reservations.quantity` (`MidpointRounding.AwayFromZero`, como `numeric`) y lo que queda en 0 no abre
reserva (`InventoryLineFilter.ReservingLines`): rompería `CK_reservations_quantity` y trabaría el evento. La línea sigue en
`skipped_line_ids`.

`Decisión tomada: preparar o archivar sin salida de bodega consume la demanda de una línea con lote o serie aunque el ledger no se mueva, así que el disponible vuelve a subir hasta que un ajuste registre la salida; alternativa: dejarla abierta; se deshace con: excluir esas líneas de ConsumeAllAsync; fuente: la tarjeta pide no mover el ledger, y nada cerraría después esa reserva, porque un pedido preparado ya no tiene evento obligado que la suelte.`

`Decisión tomada: al deshacer, las líneas apartadas se reabren desde su última reserva si quedó Consumed; alternativa: desde las líneas del pedido; se deshace con: cambiar ReopenConsumedAsync; fuente: unprepared y unarchived no traen líneas (InventoryEventPayloads) y RestoreAsync ya toma la última fila de demanda de la línea.`

`Decisión tomada: no se rellenan los pedidos abiertos antes del despliegue; alternativa: una pasada única que lea document_stock_states en Reserved con líneas apartadas, pida el pedido a IWmsOrderReader y aplique el mismo filtro bajo el candado del documento; se deshace con: agregar esa pasada; fuente: el inventario básico tampoco reservó los pedidos anteriores a su marca de arranque (WmsInventoryEventsOptions.StartAt), no se pierde ningún dato, el número es el de hoy y se corrige al editar, asignar o cerrar cada pedido.`

`Decisión tomada: OutboundOrderAdjuster suma lo que sube a la demanda abierta con RaiseAsync; alternativa: dejar OpenAsync y abrir otra tarjeta; se deshace con: volver a OpenAsync; fuente: IX_reservations_open_demand admite una sola abierta por línea, y este cambio haría que las líneas con lote o serie también la tengan.`

`Decisión tomada: la vista se reescribe en una sola pasada (UNION ALL y GROUP BY); alternativa: NOT MATERIALIZED, lo que propone la tarjeta; se deshace con: el Down, o una migración con la otra definición; fuente: la medición de arriba: NOT MATERIALIZED todavía lee todos los saldos del tenant, y el criterio sólo exige no cambiar las columnas.`

`Decisión tomada: la prueba de plan vive en el proyecto de integración del WMS y escribe la consulta de OwnStockReader; alternativa: abrir los internals de Bootstrapper a las pruebas de Quotations; se deshace con: agregar el InternalsVisibleTo; fuente: Bootstrapper.csproj sólo los abre a Bootstrapper.UnitTests, y lo que se protege es que la vista baje los filtros, que es del WMS.`

`Decisión tomada: la siembra compartida recibe un HttpClient y expone los permisos que necesita; ApplyOrderCreatedEventsAsync se queda en Quotations; alternativa: que cree el cliente; se deshace con: moverlo; fuente: QepApiFactory y CreateClient son de cada harness y sus firmas no coinciden (string en Quotations, Guid en Compras).`

### Alternativas descartadas

- **Camino corto: dejar pasar esas líneas en `InventoryLineFilter`.** El ledger las rechaza (exige lote o serie) y trabaría el documento.
- **Restar los pedidos en `OwnStockReader`.** Duplica la definición de `available`, que es la vista, y deja mal la pantalla del WMS.
- **Rellenar con un `INSERT` en la migración.** Repetiría en SQL el filtro y leería tablas de Quotations y Catalog.
- **Reservar por lote desde el pedido.** El pedido no conoce el lote; eso lo decide la asignación.
- **Un índice nuevo para la vista actual.** El costo es materializar todo, no falta de índice.
- **Un proyecto de soporte de pruebas.** El repo enlaza archivos desde `tests/Shared`.

## Código a imitar

| Pieza nueva | Modelo |
| --- | --- |
| `ReservesDemand` y su prueba | `InventoryLineFilter` e `InventoryLineFilterTests` |
| `ReopenConsumedAsync`, `RaiseAsync` | `RestoreAsync` y `ShrinkAsync` en `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/DemandReservations.cs` |
| Pruebas del ciclo | `UnpreparingCompensatesExactlyThePostedBatchAndReservesAgain` y `ALotTrackedVariantIsSkippedAndTheRestPosts` en `BasicInventoryEndToEndTests.cs` |
| Prueba de la asignación | `ConvertingKeepsTheDemandRemainderAsDemand` en `OutboundAllocationApiTests.cs`; la serie, `SerialsInBinAsync` en `OutboundSerialPickingApiTests.cs` |
| Migración de la vista | `Migrations/20261128011516_UpdateStockSummaryForDemandReservations.cs` |
| Prueba de plan | `TheBatchReadsOnlyWhatItCanTake` y `RowsRead` en `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/DraftCatalogRefreshQueueTests.cs` |
| Prueba de la migración | `tests/Modules/Wms/Modules.Wms.IntegrationTests/InventoryLedgerMigrationTests.cs` |
| `tests/Shared/WmsStockSeeding.cs` | `tests/Shared/CompanySeed.cs`; el enlace por csproj, `RecordingEmailChannel.cs` en `Modules.Quotations.IntegrationTests.csproj` |

## Reglas del repo que aplican

- `CLAUDE.md`: TDD; el `Up` nunca borra datos (éste sólo reemplaza la vista, y se informa al owner antes del merge); línea `Session:`.
- `.claude/rules/wms.md`: ledger inmutable; cada asignación reduce la demanda; la cola de saldos se encola una vez, al guardar;
  «Maneja inventario» actúa al entrar las líneas.
- `.claude/rules/sql-entre-modulos.md`: `OwnStockReader` lee la vista por nombre de columna; no se renombra ninguna.
- `.claude/rules/build-y-despliegue.md`: migración expand/contract, generada con el factory de diseño.
- `.claude/rules/pruebas-y-entorno-local.md`: la regla va en unitarias; la prueba que siembra en masa o deja DDL usa base propia
  (`StartDatabaseAsync`) y no el pool.
- `docs/glosario.md`: «Disponible» ya dice lo correcto; no cambia.

## Archivos

Producción:

- `src/Modules/Wms/Modules.Wms.Application/Inventory/InventoryLineFilter.cs`: `ReservesDemand` y los comentarios de los dos motivos.
- `src/Modules/Wms/Modules.Wms.Application/Inventory/InventoryEventApplier.cs`: abre y reabre la demanda de esas líneas.
- `src/Modules/Wms/Modules.Wms.Application/Inventory/IDemandReservations.cs`: `ReopenConsumedAsync` (sale `ReopenAsync`), `RaiseAsync`, y
  los comentarios de `ShrinkAsync` y `RestoreAsync`.
- `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/DemandReservations.cs`: los implementa.
- `src/Modules/Wms/Modules.Wms.Application/Outbound/OutboundOrderAdjuster.cs`: `RaiseAsync` en vez de `OpenAsync`.
- `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/InventoryLedgerSql.cs`: la constante nueva.
- `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/Migrations/<fecha>_ReadStockSummaryInOnePass.cs` y su `.Designer.cs` (crear).
- `src/Modules/Quotations/Modules.Quotations.Application/IOrderAvailableQuantityLookup.cs`: quita el párrafo «Límite del WMS».
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationsDtos.cs`: quita la «Excepción del WMS» del comentario de
  `AvailableQuantity`; nada más, porque la rama 941 trabaja en ese módulo.

Pruebas:

- `tests/Modules/Wms/Modules.Wms.UnitTests/Inventory/InventoryLineFilterTests.cs`: qué motivos reservan.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/BasicInventoryEndToEndTests.cs`: el ciclo por eventos.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/StockQueryTests.cs`: `ReopenConsumedAsync` y `RaiseAsync` contra la base.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/Outbound/OutboundAllocationApiTests.cs`: asignar no resta dos veces; el comentario de
  `LinesTheBasicInventorySkippedAreAllocatedFromTheSnapshot` pasa a decir «reservado antes de la tarjeta 945».
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/Outbound/OutboundAdjustApiTests.cs`: `Adjust` con demanda abierta.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/Outbound/OutboundTestSupport.cs`: el mismo comentario en `skipDemandFor`.
- `tests/Modules/Wms/Modules.Wms.IntegrationTests/StockSummaryPlanTests.cs` (crear): el plan con volumen y la migración.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderAvailableQuantityLookupTests.cs`: de 10 a 2.
- `tests/Shared/WmsStockSeeding.cs` (crear): la siembra única.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/WmsStockSeeding.cs` (borrar) y `WmsOrderEvents.cs` (crear, en la misma
  carpeta): queda sólo lo propio de Quotations, `CreateWmsClient` y `ApplyOrderCreatedEventsAsync`.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderAvailableQuantityApiTests.cs`: usa las dos.
- `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/ProductReviewApiTests.cs` y `SupplierProductApiTests.cs`: su
  `PostStockAsync` se vuelve una llamada a la siembra compartida.
- `Modules.Quotations.IntegrationTests.csproj` y `Modules.Purchases.IntegrationTests.csproj`: enlazan el archivo.

Documentación:

- `README.md`, «Disponible por línea»: quita la excepción.
- `.claude/rules/wms.md`: la regla de T5 y la de `Replenish` que dicen que esas líneas no tienen demanda; una entrada nueva con el
  ciclo y la entrega sin bodega; otra con el plan de la vista.

## Pasos

Dos bloques, un commit por tarea. RED y GREEN con evidencia literal; el RED de compilación es la salida del build, sin contenedores. La
integración se filtra por nombre de prueba.

### Bloque 1: la demanda (CA-1)

**Tarea 1. Reservar esas líneas**

1. Unitaria, en `InventoryLineFilterTests`: `OnlyLotSerialAndPrecisionSkipsReserveDemand`, `Theory` con los seis `SkipReason` y su
   literal: `true` para `LotOrSerial` y `Precision`; `false` para `NoVariant`, `UnknownVariant`, `Service` y `UntrackedProduct`.
2. Integración, en `BasicInventoryEndToEndTests`:
   - `ALotOrSerialLineReservesDemandAndMovesNothing`, `Theory` (`Lot`, `Serial`): pedido de 3. Tras `created`, `Open:3` y estado
     `Reserved`; un segundo `created` con la misma versión no abre otra; tras `prepared` manual, `Consumed:3`, `TakenOutByPrepare` y 0
     movimientos.
   - `EditingAndCancellingALotLineLeavesNothingOpen`: 3, editado a 5, anulado. Afirma `Released:3,Open:5` y luego
     `Released:3,Released:5`.
   - `AQuantityBeyondTheProfilePrecisionReservesDemand`: 1,5 de una variante en unidades. `Open:1.5`; tras `prepared`, `Consumed:1.5` y 0
     movimientos.
   - `AnOrderReservedWithoutDemandGetsItWhenEdited`: fila `Reserved` con la línea en `skipped_line_ids` y sin reservas, sembrada como en
     `AManualOriginReceiptIsSkippedWhenTheOrderHasAWmsReceipt`. Tras `edited` a 5, `Open:5`.
   - `ALotLineOfAPurchaseOrAPosSaleOpensNoDemand`: recibo y venta POS de una variante con lote. 0 filas en `wms.reservations`.
3. RED: el build, por `ReservesDemand`; con el método ya escrito, las de integración fallan con `''` donde esperan `Open:…`. Las que ya
   pasan (compra y POS) son de caracterización.
4. Cambio:

   ```csharp
   /// Lote, serie y decimales de más: el ledger no puede moverla, pero el pedido sí la pide, y la demanda es sólo cantidad.
   public static bool ReservesDemand(SkipReason reason) => reason is SkipReason.LotOrSerial or SkipReason.Precision;
   ```

   En `ReserveAsync` y `ReplaceReservationAsync`, `OpenAsync` recibe
   `[.. movable, .. skipped.Where(line => InventoryLineFilter.ReservesDemand(line.Reason)).Select(line => line.Line)]`, en un método
   privado que las dos comparten. `SetSkippedLines` no cambia. El comentario de `TakeOutAsync` dice que una apartada pudo reservar, se
   consume y no se descuenta.

Commit: `feat(wms): reserve demand for lot, serial and over-precise order lines (945)`

**Tarea 2. Deshacer la entrega las vuelve a reservar**

1. Pruebas:
   - `StockQueryTests.DemandReservationsCloseConsumeAndReopen`: reabre con
     `ReopenConsumedAsync(tenant, "Order", order, [lineA, lineB])` y sigue afirmando 5.
   - `StockQueryTests.OnlyALineWhoseLastDemandWasConsumedReopens`: A consumida (2); B consumida (3), reabierta y liberada. Al reabrir las
     dos, queda abierta sólo A, por 2.
   - `BasicInventoryEndToEndTests.UndoingADeliveryReservesTheLotLineAgain`, `Theory` (`prepared`/`unprepared`,
     `archived`/`unarchived`): una línea normal de 2 y una con lote de 3. Tras deshacer, una abierta por línea (2 y 3); se repite el par y
     sigue habiendo una por línea. Una sola `Reversal` por vuelta.
2. RED: build, por la firma. Cambio:

   ```csharp
   /// Reabre la demanda de cada línea cuya última reserva quedó Consumed, con su bodega, variante y cantidad. Sin filas, nada.
   Task ReopenConsumedAsync(
       Guid tenantId, string demandType, Guid demandId, IReadOnlyCollection<Guid> demandLineIds, CancellationToken ct);
   ```

   Lee las de demanda de esas líneas con el orden de `RestoreAsync` (`CreatedAt`, `Id`, descendente), toma la primera de cada línea y abre
   las `Consumed`, anotando el cambio de saldo. `ReopenAsync` se borra. `CompensateAsync`, con `reserveAgain`, la llama con
   `state.SkippedLineIds` después de reabrir las movidas y antes del ledger (primero reservas, luego saldos).

Commit: `feat(wms): reopen the demand of skipped lines when a delivery is undone (945)`

**Tarea 3. Subir una línea que todavía tiene demanda**

1. Pruebas:
   - `StockQueryTests.RaisingAnOpenDemandAddsToIt`: abierta 3, sube 2. `Released` 3 y `Open` 5; en una línea sin abierta, abre 2.
   - `OutboundAdjustApiTests.AdjustRaisesALineWithOpenDemand`: pedido de 5; con la novedad `OrderChanged` creada (el pedido pasó a 7), la
     línea tiene demanda abierta por un faltante sin reponer. `Adjust` responde 200 y hay una sola demanda abierta, por lo que falta.
2. RED: build. Con `RaiseAsync` escrito y sin usar, la segunda debe dar 500 por `IX_reservations_open_demand`. Si diera 200, dilo en el
   cierre: el choque no era alcanzable por ahí.
3. Cambio: `Task RaiseAsync(DemandLine line, Guid warehouseId, CancellationToken ct)`. Con abierta, la cierra, `FlushAsync`, y abre la suma
   en la bodega de esa fila; sin abierta, `OpenAsync`. `OutboundOrderAdjuster` la usa en el recorrido de `added`.

Commit: `fix(wms): add to the open demand when an adjusted order line grows (945)`

**Tarea 4. No se resta dos veces, y se quita la excepción**

1. Pruebas:
   - `OutboundAllocationApiTests.AllocatingALotOrSerialLineDoesNotDiscountItTwice`, `Theory` (`Lot`, `Serial`): 3 existencias en el bin,
     pedido de 2 por `UnseenOrder` y `ApplyCreatedAsync`. `available` de `GET /wms/stock/summary?variantId=` es 1 al reservar, 1 al
     asignar (demanda `Released:2`, asignación `Open:2`) y 3 al cancelar la salida, sin ninguna abierta.
   - `OrderAvailableQuantityLookupTests`: la que afirma 10 se renombra a `AnOrderOfALotTrackedVariantIsDiscounted` y afirma `2m`; se quita
     su comentario del límite.
2. RED: corre las dos contra la rama sin la tarea 1 (`git stash` no hace falta: basta desactivar un momento la apertura con Edit y
   volverla a poner) y guarda la salida: 3 en vez de 1, y 10 en vez de 2.
3. Cambio: sin código nuevo. Puerto, DTO, README y las dos reglas de `.claude/rules/wms.md`, más la entrada nueva. Ésta dice que entregar
   sin bodega consume la reserva y no mueve el ledger, así que la salida de un lote o una serie se registra con un ajuste.

Commit: `docs(wms): drop the lot and serial exception of the available quantity (945)`

### Bloque 2: la siembra y la vista

**Tarea 5. Una sola siembra** (CA-3)

1. Es un refactor de pruebas: la red son las que ya existen, en verde antes y después: `OrderAvailableQuantityLookupTests`,
   `OrderAvailableQuantityApiTests`, y las tres de Compras que siembran (`CandidatesMarkTheSameCodeAndSuggestAFreeOne` y las dos de
   `ProductReviewApiTests` que llaman `PostStockAsync`).
2. Cambio: `tests/Shared/WmsStockSeeding.cs`, `internal static`, en `Qep.Testing`, con lo que hoy tiene la de Quotations salvo
   `CreateWmsClient` y `ApplyOrderCreatedEventsAsync`, más:

   ```csharp
   public static string[] Permissions { get; }   // los seis que hoy pide CreateWmsClient
   public static Task SeedOwnStockAsync(HttpClient wms, Guid tenantId, Guid variantId, decimal quantity); // bodega BOG, bin y ajuste
   ```

   En Compras, `PostStockAsync` queda en crear el cliente con esos permisos y llamar `SeedOwnStockAsync`; se borran los ayudantes de
   lectura que queden sin uso.

Commit: `test(wms): share one stock seeding between quotations and purchases (945)`

**Tarea 6. El plan de la vista** (CA-2)

1. `StockSummaryPlanTests`, con base propia. `TheOwnStockQueryReadsOnlyTheRequestedVariants`:
   - **Volumen:** 50 tenants, cada uno con un dueño `Self`, 2 bodegas, 2 bins por bodega y 2 000 variantes con 10 unidades por bin
     (400 000 saldos), y 4 000 reservas de demanda, una de cada cinco `Open` (200 000 en total). Con `INSERT … SELECT` sobre
     `generate_series`, ids `md5('<prefijo>' || n)::uuid`, y `session_replication_role = replica` en esa conexión para no sembrar lo que
     las FK piden. Después, `ANALYZE` de las cuatro tablas. En la medición de este spec la siembra tardó 6 s.
   - **Consulta:** `EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)` de la de `OwnStockReader`, con el tenant 7 y sus primeras 20 variantes:

     ```sql
     SELECT s.variant_id, sum(s.on_hand), sum(s.available)
     FROM wms.v_stock_summary s
     JOIN wms.owners o ON o.id = s.owner_id AND o.tenant_id = s.tenant_id
     WHERE s.tenant_id = @tenant AND o.kind = 'Self' AND s.variant_id = ANY(@variants)
     GROUP BY s.variant_id
     ```

   - **Qué afirma:** filas leídas de `stock_balances` entre 80 (20 variantes × 4 bins) y 800, y de `reservations`, máximo 800. «Leídas»
     es (`Actual Rows` + `Rows Removed by Filter` + `Rows Removed by Index Recheck`) × `Actual Loops` de cada nodo con esa
     `Relation Name`: sin las descartadas, un recorrido completo con filtro pasaría. No afirma tiempos.
   - Escribe el plan en la salida de la prueba, para anotarlo.
2. RED: con la vista actual lee 400 000. Copia el resumen del plan (nodos, filas, tiempo).
3. `TheRewrittenViewKeepsColumnsAndRows`, con base propia: siembra por el ledger saldos `Available`, `Received`, `Quarantine` y en
   tránsito, una contrapartida virtual, una asignación, y demanda abierta con y sin saldo. Baja a `AllowLedgerPurgeOnTenantDeletion`,
   guarda la vista en una tabla temporal o auxiliar, vuelve a subir y afirma 0 diferencias con `EXCEPT ALL` en los dos sentidos, y las
   mismas columnas, orden y tipos en `information_schema.columns`. Su RED es el build: falta la migración.
4. Según el resultado del punto 2:
   - **Lee más de 8 000 (lo esperado):** la constante y la migración de «La vista», generada con
     `dotnet ef migrations add ReadStockSummaryInOnePass --project src/Modules/Wms/Modules.Wms.Infrastructure --context WmsDbContext -o Persistence/Migrations`.
     El modelo no cambia: si el `Up` generado trae algo, para y repórtalo. GREEN con las dos pruebas y `StockQueryTests` completa.
   - **Lee 8 000 o menos:** no hay constante ni migración, y no se escribe la prueba del punto 3. La del punto 1 queda con el tope en
     8 000.
5. **Dónde queda anotado:** una entrada en `.claude/rules/wms.md` (volumen, filas leídas y tiempo antes y después, por qué no se vuelve a
   los CTE, y la prueba que lo amarra), y el resumen del plan en el comentario de cierre.

Commit: `perf(wms): read the stock summary view in one pass per tenant and variant (945)`

Al cerrar el bloque: `Modules.Wms.UnitTests` y `ArchitectureTests` completos, y una vez las clases de integración tocadas.

### Cobertura

| Criterio | Tarea |
| --- | --- |
| CA-1, pedido abierto con lote o serie | 1, `ALotOrSerialLineReservesDemandAndMovesNothing`; 4, el primer 1 de la `Theory` y el 2 de Quotations |
| CA-1, al asignarse no se resta dos veces | 4, `AllocatingALotOrSerialLineDoesNotDiscountItTwice` |
| CA-1, se quita la excepción | 4 |
| CA-2 | 6 |
| CA-3 | 5 |

## Atajos prohibidos

Ninguno está aprobado en la tarjeta. Los que ésta tienta:

- Sacar `LotOrSerial` o `Precision` del filtro, o quitar esas líneas de `skipped_line_ids`: el ledger rechazaría el documento entero.
- Inventar un lote o un movimiento para que el ledger «cuadre» al entregar sin bodega.
- Envolver la apertura de la demanda en un `catch` para el choque del índice único.
- Reabrir desde `evt.Lines` en `unprepared`: ese evento no trae líneas y quedaría vacío sin error.
- Sembrar la demanda de las pruebas nuevas con `INSERT` o con `SeedDemandAsync`: hay que verla nacer del evento. La única excepción es el
  pedido anterior al cambio, que por definición no la tiene.
- Editar `CreateStockSummaryViewWithDemandReservations` en vez de agregar la constante: reescribe una migración aplicada.
- Apagar `enable_seqscan` en la prueba de plan: se mide lo que el planificador elige con volumen.
- Afirmar milisegundos, o comparar la vista nueva contra una copia de su propio SQL.
- Bajar el volumen hasta que la vista actual pase.
- Dejar una de las tres siembras «porque es de otro proyecto».

## Lo que queda al criterio del implementador

- El nombre del método privado que junta las líneas que reservan, y si el aplicador lo comparte entre reservar y reemplazar.
- Cómo se llega al faltante abierto en `AdjustRaisesALineWithOpenDemand` (por el `Pack` o abriendo la demanda por el puerto).
- Las columnas obligatorias de la siembra en masa y el reparto de sus sentencias.
- Los ayudantes internos de `tests/Shared/WmsStockSeeding.cs`, mientras siembre por los endpoints reales.
- La redacción de comentarios, reglas y README, en español y tuteando.

No queda a su criterio: qué motivos reservan, que el ledger no se mueva, el SQL de la vista, los topes de la prueba de plan ni las
decisiones de «Diseño».
