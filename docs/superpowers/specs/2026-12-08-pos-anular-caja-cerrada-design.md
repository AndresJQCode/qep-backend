# POS: anular una venta de una caja ya cerrada sin cambiar el arqueo

- **Fecha:** 2026-12-08
- **Tarjeta:** <https://trello.com/c/zQ6QVkEU> (`[backend]`, clase compleja)
- **Rama:** `feature/pos-anular-caja-cerrada`, desde `develop` `b3d93a4a2`
- **Cambia:** la regla «Una caja cerrada es un arqueo que alguien ya firmó» (paso 4 de «Anular venta») de
  [`2026-10-07-modulo-pos-design.md`](2026-10-07-modulo-pos-design.md).
- **Migración:** aditiva (cinco columnas `NOT NULL DEFAULT 0` en `pos.cash_sessions`), sin corte. Ningún `Up` borra ni
  pisa datos.

## 1. Qué y por qué

El owner pide poder anular un ticket aunque su caja ya esté cerrada (2026-12-08). Decisión del owner, literal, sobre qué
pasa con ese arqueo: «Queda como se firmó».

**Hoy** (verificado en `develop` `b3d93a4a2`):

- `CashSession.RegisterVoid` (`src/Modules/Pos/Modules.Pos.Domain/CashSession.cs:184`) llama a
  `EnsureOpen("pos.sale.void_session_closed", …)`.
- `PosVoidability.For` (`src/Modules/Pos/Modules.Pos.Domain/PosVoidability.cs`) responde `(false, SessionClosed)` con la
  caja cerrada.
- `VoidPosSaleHandler` (`src/Modules/Pos/Modules.Pos.Application/VoidPosSale.cs`) hace `sale.Void` →
  `session.RegisterVoid` → `saleEvents.PublishVoided` → `auditPublisher.Publish("pos.sale.voided")` → un
  `SaveChangesAsync`.

**Criterios de aceptación** (el contrato de la tarjeta, copiado):

1. `POST /pos/sales/{saleId}/void`, mismo permiso `pos.sale.void`: acepta ventas de una caja cerrada. La venta queda
   `Voided` con motivo, quién y cuándo, publica el mismo evento y la misma auditoría.
2. Lista y detalle de ventas: `voidable: true` para una venta completada aunque la caja esté cerrada. `SessionClosed`
   deja de salir en `voidBlockedReason` y `pos.sale.void_session_closed` deja de emitirse.
3. **El arqueo cerrado no cambia:** `salesCount`, `voidedCount`, `salesTotal`, `paymentTotals`, `expectedCash`,
   `countedCash` y `cashDifference` de una caja cerrada quedan como al cierre.
4. `PosSessionSummaryResponse` (`GET /pos/sessions`, `GET /pos/sessions/{id}`) suma lo anulado después del cierre,
   calculado en el servidor: `voidedAfterCloseCount` (int), `voidedAfterCloseTotal` (decimal) y
   `voidedAfterClosePaymentTotals` (misma forma que `paymentTotals`). En cero / vacío si no hubo.
5. Lo que no cambia: la anulación con la caja abierta sigue descontando del arqueo; `pos.sale.already_voided`; el motivo
   de 3 a 500 caracteres.
6. Requisito: revisar que los consumidores de `PosSaleVoidedEvent` y los reportes de ventas no asuman que la caja está
   abierta.

Fuera de alcance (recomendación de la tarjeta): no registrar ningún movimiento de efectivo en la caja abierta hoy.

**Precisión sobre el criterio 4 (manda el código):** «misma forma que `paymentTotals`» gana sobre «vacío».
`PosPaymentTotalResponse` está documentado como «Los tres medios siempre, en cero si no hubo: la pantalla no conoce el
enum» (`PosDtos.cs:14`), y la regla BFF del repo dice que las colecciones de tamaño fijo viajan completas incluso en
cero. Así que `voidedAfterClosePaymentTotals` viaja **siempre** con `Cash`, `Card` y `Transfer`, en ese orden, en `0`
si no hubo. Esto no cambia lo que la pantalla pinta (cero) y le ahorra el caso vacío.

**Revisión del requisito 6 (hecha al escribir este spec):**

- `PosSaleVoidedEvent` lo consume sólo el WMS: `InventoryEventPayloads` (`src/Modules/Wms/Modules.Wms.Application/Inventory/InventoryEventPayloads.cs:64`)
  lo mapea a `InventoryEventKind.PosVoided`, y `DocumentStockMachine` (`Shipped` + `PosVoided` → `Compensate`) no mira
  la caja: devuelve el stock igual. El payload (`tenantId`, `saleId`, `version`, `occurredAt`) no lleva la caja. Sin
  cambio.
- Reportes: `OrdersReportSource` (`src/Bootstrapper/OrdersReportSource.cs`) marca `is_void` por `s.status = @sale_voided`
  y `MarginReportSource` cuenta sólo `s.status = @sale_completed`; ninguno lee `pos.cash_sessions`. Una venta anulada
  después del cierre sale del margen y aparece anulada en el reporte de pedidos de su período, igual que una anulada con
  la caja abierta. Sin cambio.
- Ningún adaptador de `src/Bootstrapper` lee `pos.cash_sessions` por SQL crudo; las columnas nuevas no rompen a nadie.

Prototipo: ninguno

Necesidad: ninguna

## 2. Diseño

Todo vive en el módulo `Pos`. El patrón que se respeta es el que ya documenta `CashSession`: **los acumulados se mueven
en el agregado, en la misma transacción que la venta o la anulación, y la `Version` de la caja serializa los cambios**.

| Pieza | Capa | Qué hace |
| --- | --- | --- |
| `CashSession.RegisterVoid(PosSale sale, DateTimeOffset at)` | Domain (agregado) | Misma firma. Con la caja `Open`, igual que hoy: resta del arqueo (`Accumulate(sale, -1)`, `SalesCount--`, `VoidedCount++`). Con la caja `Closed`, **no toca el arqueo** y suma la venta a los acumulados nuevos de «anulado después del cierre». En los dos casos `EnsureOwns(sale)`, exige `sale.Status == Voided` (`InvalidOperationException`, como hoy) y `Touch(at)`. Deja de lanzar `pos.sale.void_session_closed`. |
| Propiedades nuevas de `CashSession` | Domain | `int VoidedAfterCloseCount`, `decimal VoidedAfterCloseTotal`, `decimal VoidedAfterCloseCashTotal`, `decimal VoidedAfterCloseCardTotal`, `decimal VoidedAfterCloseTransferTotal`, todas `{ get; private set; }`, en 0 al abrir. El efectivo es lo aplicado (recibido − cambio), igual que `CashTotal`. |
| Reparto por medio | Domain (privado) | Se extrae del `switch` de `Accumulate` un helper privado que reparte los pagos de la venta por medio, y lo usan los dos caminos. Ningún `switch` duplicado. |
| `PosVoidability.For(PosSaleStatus status)` | Domain | Pierde el parámetro `CashSessionStatus` y la constante `SessionClosed`. `Voided` → `(false, AlreadyVoided)`; `Completed` → `(true, null)`. |
| `PosSaleListRow` | Application (`PosListFilters.cs`) | Pierde `SessionStatus`: ya no se usa. `PosSaleRepository.ListAsync` deja de proyectar `session.Status`. |
| `PosSaleResponses.BuildAsync`, `ListPosSalesHandler` | Application | Llaman a `PosVoidability.For(sale.Status)`. |
| `VoidPosSaleHandler` | Application | Mismo flujo y mismo orden; sólo cambian los comentarios (`// void_session_closed después (paso 4)` y el `<summary>`). Mismo evento, misma auditoría, un `SaveChangesAsync`. |
| `PosSessionSummaryResponse` | Application (`PosDtos.cs`) | Tres parámetros nuevos **al final**: `int VoidedAfterCloseCount`, `decimal VoidedAfterCloseTotal`, `IReadOnlyList<PosPaymentTotalResponse> VoidedAfterClosePaymentTotals`, con `<param>` que dicen por qué existen (BFF). |
| `PosSessionMapping.ToSummary` y `VoidedAfterClosePaymentTotals(CashSession)` | Application | `ToSummary` llena los tres campos; el helper nuevo arma los tres medios como `PaymentTotals`. Lo usan `GetCashSessionHandler`, `ListCashSessionsHandler` y `CloseCashSessionHandler` sin tocarlos. |
| `PosDbContext.ConfigureCashSession` | Infrastructure | Mapea las cinco propiedades: `voided_after_close_count` (int), `voided_after_close_total`, `voided_after_close_cash_total`, `voided_after_close_card_total`, `voided_after_close_transfer_total` (`HasPrecision(14, 2)`), todas con `HasDefaultValue(0)` / `HasDefaultValue(0m)`. |
| Migración `AddCashSessionVoidedAfterClose` | Infrastructure | `Up`: cinco `AddColumn` `NOT NULL DEFAULT 0` en `pos.cash_sessions`. `Down`: los cinco `DropColumn`. Aditiva: un pod viejo no conoce las columnas, inserta con el default y sigue rechazando la anulación de una caja cerrada (comportamiento viejo) mientras dura el rollout. |
| `PosOpenSessionResponse` | — | No cambia: una caja abierta no puede tener anulaciones posteriores a su cierre. |

**Concurrencia.** `Touch(at)` sube la `Version` también en una caja cerrada. Eso no es parte del arqueo (la tarjeta no
la lista) y es lo que serializa dos anulaciones de ventas distintas de la misma caja cerrada: la segunda que commitea
choca por `Version` (412 `concurrency.conflict`), en vez de perder una suma. También cubre el cruce con el cierre: una
anulación que cargó la caja abierta y llega después del cierre choca, y al reintentar cae en el camino de caja cerrada.
`UpdatedAt` también se mueve; tampoco es parte del arqueo.

**Alternativas descartadas:**

- **Camino corto: quitar `EnsureOpen` de `RegisterVoid`.** Restaría la venta del arqueo cerrado y dejaría `salesCount`,
  `salesTotal` y `paymentTotals` distintos de lo firmado: contradice «Queda como se firmó».
- **Camino corto: saltar `RegisterVoid` en el handler cuando la caja está cerrada.** Pone la regla en el handler, fuera
  del agregado, y no da los `voidedAfterClose*` que pide el contrato.
- **Calcular `voidedAfterClose*` al leer, con una consulta a `pos.sales` (`voided_at > closed_at`) y sus pagos.** Dos
  fuentes de verdad para el mismo dinero, una consulta agrupada más por página de cajas, y rompe el patrón de
  acumulados en la caja que el agregado ya documenta.
- **Un método aparte `RegisterVoidAfterClose` que el handler elige según el estado.** Mismo problema que el anterior:
  la decisión de qué hacer con una caja cerrada es del agregado, no del caso de uso.
- **Registrar un movimiento de efectivo en la caja abierta hoy.** Fuera de alcance por la tarjeta.

## 3. Código a imitar

| Pieza nueva o cambiada | Imitar |
| --- | --- |
| Acumulados nuevos y su reparto por medio en `CashSession` | `CashSession.Accumulate` y `RegisterSale`, `src/Modules/Pos/Modules.Pos.Domain/CashSession.cs` |
| `PosSessionMapping.VoidedAfterClosePaymentTotals` | `PosSessionMapping.PaymentTotals`, `src/Modules/Pos/Modules.Pos.Application/PosSessionMapping.cs` |
| `<param>` BFF de los campos nuevos | `PosSessionSummaryResponse` y `PosOpenSessionResponse`, `src/Modules/Pos/Modules.Pos.Application/PosDtos.cs` |
| Mapeo EF de las columnas | `ConfigureCashSession` (`sales_total`, `cash_total`, `company_charges_vat`), `src/Modules/Pos/Modules.Pos.Infrastructure/Persistence/PosDbContext.cs` |
| Migración aditiva con `defaultValue` y su `<summary>` | `src/Modules/Pos/Modules.Pos.Infrastructure/Persistence/Migrations/20261117064236_AddCashSessionCompanyChargesVat.cs` |
| Pruebas del agregado | `CashSessionTests.RegisterVoidOfASplitSaleSubtractsTheAppliedCashNotTheTendered`, `tests/Modules/Pos/Modules.Pos.UnitTests/CashSessionTests.cs` |
| Pruebas de handlers con `PosTestBed` | `SaleReadAndVoidHandlersTests.VoidSubtractsFromTheCountAuditsAndShowsWhoVoided` y `ListsAndSessionSummariesCarryTheirOwnCurrency`, `tests/Modules/Pos/Modules.Pos.UnitTests/SaleReadAndVoidHandlersTests.cs` |
| Prueba de punta a punta | `PosSaleApiTests.VoidGivesTheMoneyBackWhileOpenAndIsRejectedOnceClosed`, `tests/Modules/Pos/Modules.Pos.IntegrationTests/PosSaleApiTests.cs` |
| Prueba de persistencia | `PosPersistenceTests.ASaleRoundTripsWithItsLinesPaymentsAndVoid`, `tests/Modules/Pos/Modules.Pos.IntegrationTests/PosPersistenceTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: **el `Up` de una migración nunca borra datos**; este `Up` sólo agrega columnas con default.
  Antes del merge se revisa y se le informa el resultado al owner.
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar campos ni códigos; el código manda sobre el
  documento (por eso se corrige el spec de 2026-10-07).
- `CLAUDE.md` § Convenciones del backend: APIs BFF, «el motivo se escribe en el DTO»; colecciones de tamaño fijo
  completas incluso en cero; enums por nombre; ningún status HTTP armado a mano.
- `CLAUDE.md` § Convenciones: aislamiento de tenant en doble capa y auditoría en la misma transacción (no cambian: el
  handler ya los cumple).
- `.claude/rules/build-y-despliegue.md`: toda migración es expand/contract; el handoff dice si es aditiva (lo es). Se
  genera con `dotnet ef migrations add AddCashSessionVoidedAfterClose --project src/Modules/Pos/Modules.Pos.Infrastructure --context PosDbContext -o Persistence/Migrations`.
- `.claude/rules/quotations-pos-catalog.md`: `Pos` necesita la capacidad `pos`; en pruebas, `PosApiHarness.EnablePosAsync`
  (ya lo hace `PosWorld.ArrangeAsync`).
- `.claude/rules/sql-entre-modulos.md`: revisado; ningún adaptador lee `pos.cash_sessions`, y `OrdersReportSource` /
  `MarginReportSource` leen `pos.sales` por columnas que no cambian.
- `.claude/rules/pruebas-y-entorno-local.md` y `CLAUDE.md` § Verificación: integración filtrada por nombre de prueba
  mientras se itera; el implementador no corre el gate.
- `CLAUDE.md` § Gotchas: los `.cs` se editan con la herramienta de edición, nunca con `Set-Content` (mojibake).

## 5. Archivos

Producción:

- `src/Modules/Pos/Modules.Pos.Domain/CashSession.cs`: propiedades `VoidedAfterClose*`, `RegisterVoid` con los dos
  caminos, helper privado de reparto por medio, comentarios actualizados.
- `src/Modules/Pos/Modules.Pos.Domain/PosVoidability.cs`: `For(PosSaleStatus status)`, sin `SessionClosed`.
- `src/Modules/Pos/Modules.Pos.Application/VoidPosSale.cs`: sólo `<summary>` y comentarios del flujo.
- `src/Modules/Pos/Modules.Pos.Application/PosSaleResponses.cs`: llamada nueva a `PosVoidability.For`.
- `src/Modules/Pos/Modules.Pos.Application/ListPosSales.cs`: llamada nueva a `PosVoidability.For`.
- `src/Modules/Pos/Modules.Pos.Application/PosListFilters.cs`: `PosSaleListRow` sin `SessionStatus`.
- `src/Modules/Pos/Modules.Pos.Infrastructure/Persistence/PosSaleRepository.cs`: deja de proyectar `session.Status`.
- `src/Modules/Pos/Modules.Pos.Application/PosDtos.cs`: tres campos nuevos en `PosSessionSummaryResponse`; `<param>` de
  `Voidable` y `VoidBlockedReason` de `PosSaleResponse` sin `SessionClosed`.
- `src/Modules/Pos/Modules.Pos.Application/PosSessionMapping.cs`: `ToSummary` con los campos nuevos y
  `VoidedAfterClosePaymentTotals`.
- `src/Modules/Pos/Modules.Pos.Infrastructure/Persistence/PosDbContext.cs`: mapeo de las cinco columnas.
- `src/Modules/Pos/Modules.Pos.Infrastructure/Persistence/Migrations/<timestamp>_AddCashSessionVoidedAfterClose.cs` y
  `.Designer.cs` (nuevos), y `PosDbContextModelSnapshot.cs`: la migración aditiva.

Pruebas:

- `tests/Modules/Pos/Modules.Pos.UnitTests/CashSessionTests.cs`: pruebas nuevas del camino cerrado;
  `AClosedSessionTakesNoSaleAndNoVoid` se reescribe.
- `tests/Modules/Pos/Modules.Pos.UnitTests/PosSaleTests.cs`: `VoidabilityDescribesTheSaleNotTheCaller` con la firma nueva.
- `tests/Modules/Pos/Modules.Pos.UnitTests/SaleReadAndVoidHandlersTests.cs`: `voidable` con caja cerrada, anulación de
  caja cerrada por el handler, resumen de la caja.
- `tests/Modules/Pos/Modules.Pos.IntegrationTests/PosSaleApiTests.cs`: la prueba de punta a punta del cierre cambia de
  caso.
- `tests/Modules/Pos/Modules.Pos.IntegrationTests/PosPersistenceTests.cs`: ida y vuelta de las columnas nuevas.

Documentación:

- `docs/superpowers/specs/2026-10-07-modulo-pos-design.md`: se corrigen las líneas que enuncian la regla vieja (187,
  615-616, 912, 932, 963, 1537, 1616-1617, 1662, 1825, 1875, 1967 en `b3d93a4a2`), cada una con una nota que remite a
  este spec. No se reescribe el resto.

## 6. Pasos

El bloque es uno solo (las tareas encadenan sobre `CashSession`); cada paso es un commit. RED de compilación: la
evidencia es la salida del build; la integración corre en GREEN, filtrada por nombre.

### Paso 1. Dominio: la anulación de una caja cerrada no toca el arqueo (criterios 1, 3 y 5)

RED, en `CashSessionTests`:

- `RegisterVoidOnAClosedSessionKeepsTheSignedCountAndAddsToVoidedAfterClose`: `OpenSession(100_000m)`, `Sale(session)`
  (tarjeta 20 000 + efectivo aplicado 17 890, total 37 890), `RegisterSale`, `Close(117_890m, "Cuadró", Now)`,
  `sale.Void("Cliente se arrepintió", Cashier, Now)`, `RegisterVoid(sale, Now)`. Afirma, con literales: `Status`
  `Closed`; `SalesCount` 1, `VoidedCount` 0, `SalesTotal` 37 890, `CashTotal` 17 890, `CardTotal` 20 000,
  `TransferTotal` 0, `ExpectedCash` 117 890, `CountedCash` 117 890, `CashDifference` 0, `ClosingNote` «Cuadró»,
  `ClosedAt` `Now`; `VoidedAfterCloseCount` 1, `VoidedAfterCloseTotal` 37 890, `VoidedAfterCloseCashTotal` 17 890,
  `VoidedAfterCloseCardTotal` 20 000, `VoidedAfterCloseTransferTotal` 0; `Version` 4.
- `TwoVoidsAfterCloseAddUpByPaymentMethod`: caja con float 100 000, una venta `Sale(session)` y otra
  `Sale(session, payments: [Transfer(37_890m)])`, cierre con 117 890, las dos anuladas y registradas. Afirma
  `VoidedAfterCloseCount` 2, `VoidedAfterCloseTotal` 75 780, efectivo 17 890, tarjeta 20 000, transferencia 37 890, y
  `SalesCount` 2 / `SalesTotal` 75 780 intactos.
- `OpenStartsAtVersionOneWithTheCompanySnapshotAndNoSales` (existente): añade que los cinco `VoidedAfterClose*` nacen
  en 0.
- `AClosedSessionTakesNoSaleAndNoVoid` pasa a llamarse `AClosedSessionTakesNoSale`: conserva el rechazo de
  `RegisterSale` (`pos.session.not_open`) y ya no espera excepción de `RegisterVoid`.
- `RegisterVoidOnAClosedSessionRequiresTheSaleToBeVoided`: caja cerrada, venta completada →
  `InvalidOperationException`, `VoidedAfterCloseCount` 0, `Version` 3.
- `AVoidOfAnotherSessionsSaleIsRejectedEvenWhenClosed`: venta de otra caja, caja cerrada → `InvalidOperationException`.

GREEN: propiedades nuevas, helper de reparto, `RegisterVoid` con los dos caminos según `Status`. Las pruebas de
anulación con caja abierta que ya existen (`RegisterVoidOfASplitSaleSubtractsTheAppliedCashNotTheTendered`,
`ExpectedCashKeepsOnlyTheNetCashOfTheSalesThatStayAfterAVoid`) siguen verdes sin tocarlas: son el criterio 5.

### Paso 2. `voidable` describe sólo la venta (criterio 2)

RED:

- `PosSaleTests.VoidabilityDescribesTheSaleNotTheCaller` pasa a `[InlineData(PosSaleStatus.Completed, true, null)]` y
  `[InlineData(PosSaleStatus.Voided, false, "AlreadyVoided")]` contra `PosVoidability.For(status)` (falla al compilar).
- `SaleReadAndVoidHandlersTests.VoidableFollowsTheSaleAndItsSessionEvenWithoutTheVoidPermission` pasa a llamarse
  `VoidableFollowsOnlyTheSaleEvenWithAClosedSessionAndWithoutTheVoidPermission`: con la caja abierta y después de
  `session.Close(117_890m, null, Now)`, `GetPosSaleQuery` da `(true, null)` las dos veces.
- `SaleReadAndVoidHandlersTests.ListShowsACompletedSaleOfAClosedSessionAsVoidable` (nueva): caja cerrada con una venta,
  `ListPosSalesHandler` da la fila con `Voidable` true y `VoidBlockedReason` null.

GREEN: `PosVoidability.For(PosSaleStatus status)` sin `SessionClosed`; `PosSaleResponses` y `ListPosSalesHandler` lo
llaman así; `PosSaleListRow` sin `SessionStatus` y `PosSaleRepository.ListAsync` sin proyectarlo; `<param>` de
`PosSaleResponse` actualizados.

### Paso 3. El handler anula en una caja cerrada con el mismo evento y la misma auditoría (criterios 1 y 5)

RED, en `SaleReadAndVoidHandlersTests`:

- `VoidOnAClosedSessionVoidsTheSalePublishesAuditsAndKeepsTheCount` (nueva): caja con una venta (`StoreSale`), cierre
  con 117 890, `VoidPosSaleHandler` con `"Cliente se arrepintió"`. Afirma: `Status` «Voided», `Void.Reason`,
  `Void.VoidedByName` «Laura Gómez», `(false, "AlreadyVoided")`; en la caja `SalesTotal` 37 890, `VoidedCount` 0,
  `ExpectedCash` 117 890, `CashDifference` 0 y `VoidedAfterCloseTotal` 37 890; una entrada de auditoría
  `("pos.sale.voided", "pos_sale")`; un `bed.Events.Voided` con el `saleId` de la venta; `bed.UnitOfWork.SaveCalls` 1.
- `VoidIsRejectedTwiceOnAClosedSessionWithoutPermissionAndForAnUnknownSale` pasa a llamarse
  `VoidIsRejectedTwiceWithoutPermissionForAnUnknownSaleAndForAShortReason`: se quita el caso `closed`
  (`pos.sale.void_session_closed`) y se agrega `again` sobre una venta ya anulada **con la caja cerrada**
  (`pos.sale.already_voided`). Los rechazos siguen sin guardar, auditar ni publicar.

GREEN: con el paso 1 el handler ya pasa; sólo se actualizan el `<summary>` y los comentarios de `VoidPosSaleHandler`.
Si alguna prueba pasa ya en RED, se registra la salida literal y se dice por qué (el cambio vino del dominio).

### Paso 4. El resumen de la caja trae lo anulado después del cierre (criterios 3 y 4)

RED, en `SaleReadAndVoidHandlersTests`:

- `ASessionSummaryShowsTheVoidsAfterCloseApartFromTheSignedCount` (nueva): caja con una venta, cierre con 117 890,
  anulación por el handler. `GetCashSessionHandler` y `ListCashSessionsHandler` dan: `SalesCount` 1, `VoidedCount` 0,
  `SalesTotal` 37 890, `PaymentTotals` `[Cash 17 890, Card 20 000, Transfer 0]`, `ExpectedCash` 117 890,
  `CountedCash` 117 890, `CashDifference` 0; `VoidedAfterCloseCount` 1, `VoidedAfterCloseTotal` 37 890,
  `VoidedAfterClosePaymentTotals` `[Cash 17 890, Card 20 000, Transfer 0]` en ese orden.
- `ASessionWithoutVoidsAfterCloseCarriesThemInZero` (nueva): caja abierta y caja cerrada sin anulaciones posteriores;
  los dos resúmenes dan `VoidedAfterCloseCount` 0, `VoidedAfterCloseTotal` 0 y los tres medios en 0.
- `RegisterHandlersTests`: la prueba existente del cierre que lee el `PosSessionSummaryResponse` añade que los tres
  campos nuevos salen en cero (si no hay una que lea el resumen, no se agrega: la cubre la anterior).

GREEN: tres parámetros al final de `PosSessionSummaryResponse` con su `<param>` BFF;
`PosSessionMapping.VoidedAfterClosePaymentTotals(CashSession session)`; `ToSummary` los llena.

### Paso 5. Persistencia y migración aditiva (criterios 3 y 4, de punta a punta)

RED (falla en ejecución: las columnas no existen):

- `PosPersistenceTests.AVoidAfterCloseRoundTripsTheSignedCountAndTheVoidedAfterCloseTotals` (nueva): guarda una caja con
  la venta de `ASaleRoundTripsWithItsLinesPaymentsAndVoid`, la registra, la cierra, anula y registra la anulación, y
  la relee en otro scope. Afirma los cinco `VoidedAfterClose*` (total 19 400, tarjeta 10 000, efectivo 9 400,
  transferencia 0, cuenta 1) y que `SalesTotal`, `ExpectedCash` y `CashDifference` quedaron como al cierre.

GREEN: mapeo en `PosDbContext.ConfigureCashSession` y migración `AddCashSessionVoidedAfterClose` generada con el
comando de la regla. Se revisa a mano que el `Up` tenga sólo los cinco `AddColumn` `nullable: false, defaultValue: 0`
(o `0m`) y nada más; el `<summary>` de la migración dice que es aditiva y sin corte.

### Paso 6. Punta a punta por HTTP (criterios 1 a 5)

RED: `PosSaleApiTests.VoidGivesTheMoneyBackWhileOpenAndIsRejectedOnceClosed` pasa a llamarse
`VoidGivesTheMoneyBackWhileOpenAndLeavesTheSignedCountOnceClosed`. Conserva la primera mitad (anulación con la caja
abierta: `ExpectedCash` 111 900, `VoidedCount` 1, `pos.sale.already_voided`) y el cierre con `countedCash` 111 900.
Después, el `POST .../sales/{keptId}/void` con `"Tarde"` da `200` y `Status` «Voided»; el cuerpo no contiene
`pos.sale.void_session_closed`; la lista da `(false, "AlreadyVoided")` para las dos ventas; antes de anular `keptId`, la
lista lo daba `(true, null)`; `GET .../sessions/{session.Id}` da `SalesCount` 1, `VoidedCount` 1, `SalesTotal` 11 900,
`PaymentTotals` `[Cash 11 900, Card 0, Transfer 0]`, `ExpectedCash` 111 900, `CountedCash` 111 900, `CashDifference` 0,
`VoidedAfterCloseCount` 1, `VoidedAfterCloseTotal` 11 900 y `VoidedAfterClosePaymentTotals`
`[Cash 11 900, Card 0, Transfer 0]`; y la fila de `GET .../sessions?status=Closed` trae los mismos valores.

GREEN: ya pasa con los pasos 1 a 5; corre filtrada por nombre. Al final del bloque, la clase `PosSaleApiTests` y
`PosPersistenceTests` completas, una vez cada una.

### Paso 7. Documentación

Se corrigen las líneas del spec de 2026-10-07 listadas en § 5 con una nota «Cambiado por
`2026-12-08-pos-anular-caja-cerrada-design.md`». Commit `docs:`. `docs/estado.md` no se toca en la rama: se actualiza
en `develop`, al mergear.

## 7. Atajos prohibidos

- Quitar `EnsureOpen` de `RegisterVoid` sin el camino de caja cerrada: restaría del arqueo firmado.
- Decidir en `VoidPosSaleHandler` si se registra o no la anulación según el estado de la caja: la regla es del agregado.
- Calcular `voidedAfterClose*` en el handler de lectura o en el cliente a partir de `pos.sales`.
- Duplicar el `switch` de medios de pago de `Accumulate` en vez de extraer el helper.
- Mandar `voidedAfterClosePaymentTotals` vacío o sin los medios en cero.
- No subir la `Version` en la anulación de una caja cerrada (dos anulaciones a la vez perderían una suma).
- Un `Up` que haga algo más que agregar las cinco columnas (ningún `UPDATE` de relleno: el default ya deja 0, que es el
  valor correcto para toda caja existente, porque hasta hoy ninguna anulación después del cierre fue posible).
- Dejar `PosSaleListRow.SessionStatus` o la constante `SessionClosed` sin uso.
- Pruebas que calculan el esperado con la misma fórmula del código: los esperados son los literales de § 6.
- Borrar las pruebas viejas del caso cerrado en vez de reescribirlas con el comportamiento nuevo.

## 8. Lo que queda al criterio del implementador

- El nombre y la forma del helper privado de reparto por medio (tupla, `record struct` o método que recibe un
  acumulador), mientras ambos caminos lo usen.
- Si `RegisterVoid` se escribe con `if`/`else` o con dos métodos privados (`SubtractFromCount`, `AddVoidedAfterClose`).
- La redacción de los `<param>` y `<summary>` nuevos, siempre con el motivo BFF y en español tuteado.
- Si la prueba del resumen del cierre en `RegisterHandlersTests` existe y vale la pena extenderla (paso 4).
- El texto exacto de las notas en el spec de 2026-10-07.
