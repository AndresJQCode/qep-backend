# 954 - Deuda: aviso de orden aprobada, cambio de precio de un centavo y destinatarios repetidos

- **Tarjeta:** 954 (`[backend]`, https://trello.com/c/Teb0s6Pl) · **Rama:** `feature/approved-notice-debt-954` (sale de `develop` `2268b3611`)
- **Viene de:** https://trello.com/c/9kM8uNqZ (943)

Abreviaturas de ruta: `P` = `src/Modules/Purchases/Modules.Purchases`, `N` = `src/Modules/Notifications/Modules.Notifications`,
`TP` = `tests/Modules/Purchases/Modules.Purchases`, `TN` = `tests/Modules/Notifications/Modules.Notifications`
(`P.Domain/X.cs` es `src/Modules/Purchases/Modules.Purchases.Domain/X.cs`).

## Qué y por qué

El pedido, copiado de la tarjeta:

> Deuda. Viene de https://trello.com/c/9kM8uNqZ (943, aviso al distribuidor de que aprobaron su orden). Necesidad: https://trello.com/c/hnycqkiI.
>
> Pendientes:
> - [ ] Una línea cuyo precio cambió en un centavo puede quedar «sin cambios» en la orden de compra, y entonces el aviso `WholesaleOrderApproved` llega con `withChanges: false` — `PurchaseOrderLine.Status` (`src/Modules/Purchases/Modules.Purchases.Domain/PurchaseOrderLine.cs`) compara el costo sin IVA redondeado a 2 decimales (`NetOfVat` en `PurchaseOrderTotals.cs`): con IVA de 19 %, 100,00 y 99,99 dan los dos 84,03. El pedido del mayorista compara el precio con IVA (`Order.WholesaleAdjustments`, `src/Modules/Quotations/Modules.Quotations.Domain/Order.cs`) y sí la marca como ajustada, así que las dos pantallas no coinciden y el motivo del ajuste puede quedar en una línea «sin cambios». Leído en el código, sin reproducir. No se hizo porque es anterior a la rama y cambia el estado de la línea en toda la orden.
> - [ ] Código duplicado: `src/Bootstrapper/PurchaseNoticeRecipients.cs` y `src/Bootstrapper/ProjectNoticeRecipients.cs` hacen la misma composición (módulo prendido y miembro activo con el permiso), y `CanReceiveAsync` de `PurchasesInAppConsumer.cs` repite el de `ProjectsInAppConsumer.cs` (`src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/`). Un ayudante compartido que reciba el módulo y el permiso; los puertos por módulo se quedan. No se hizo porque toca los archivos de Proyectos, que la rama no cambia.

Criterios de aceptación, copiados de la tarjeta (la numeración es de este spec):

- **CA-1.** Una prueba reproduce el caso de 100,00 contra 99,99 con IVA de 19 %: la línea queda cambiada, `ConfirmedWithChanges` y `withChanges` son verdaderos, y una línea con el mismo precio sigue «sin cambios». Las órdenes externas y las enviadas sin precio no cambian de comportamiento. Sin reescribir datos guardados.
- **CA-2.** Los dos adaptadores y los dos consumidores usan una sola implementación, con sus pruebas actuales en verde.

Decisiones pendientes del owner: ninguna.

Necesidad: https://trello.com/c/hnycqkiI

Prototipo: no

Evidencia: ninguna

## Diseño

Sin ruta, permiso, código de error, columna ni migración nuevos.

### El precio exacto ya está guardado

La tarjeta es correcta sobre la causa. El dato para arreglarla ya existe en las dos puntas (columnas `numeric(14,2)` de
`purchases.purchase_order_lines`):

| Dato | Lo pedido | Lo confirmado |
| --- | --- | --- |
| Costo sin IVA, redondeado | `UnitCost` (`unit_cost`) | `ConfirmedUnitCost` (`confirmed_unit_cost`) |
| **Precio con IVA** | `ListUnitPrice` (`list_unit_price`) | `ConfirmedListUnitPrice` (`confirmed_list_unit_price`) |

- `ListUnitPrice` lo llena `SendToWholesaler` con el precio con que **quedó guardado** el pedido del mayorista, ya redondeado con su regla
  (`WholesaleOrderGateway.ToResult`, `PurchasesWholesaleOrderIntake.ToIntake`).
- `ConfirmedListUnitPrice` es el `unitPrice` de `quotations.order.wholesale-approved.v1`, que `WholesaleOrderEventApplier` ya pasa en
  `WholesalerFinalLine.UnitPrice`. Sale de `OrderItem.UnitPrice`, el mismo campo que compara `Order.WholesaleAdjustments`.

### Cambio en la línea

`PurchaseOrderLine.Status` (Domain) se calcula al leer; no se guarda. Hoy la línea está «sin cambios» si la cantidad es igual y el costo sin IVA
también. Se agrega una condición: **si se conocen los dos precios con IVA, también tienen que ser iguales.**

| Línea | Precios con IVA | Resultado |
| --- | --- | --- |
| Vinculada, 100,00 → 99,99 | los dos | `Changed` (antes `Unchanged`) |
| Vinculada, mismo precio | los dos, iguales | `Unchanged`, igual que hoy |
| Vinculada, mismo precio y otra tasa de IVA | los dos, iguales; cambia el costo | `Changed`, igual que hoy |
| Vinculada enviada sin precio (lista oculta) | falta el pedido | sólo compara la cantidad, igual que hoy |
| Vinculada aprobada antes del spec 2026-12-17 | falta el confirmado | compara el costo, igual que hoy |
| Externa | ninguno | compara el costo, igual que hoy |

`Pending`, `Rejected` y `Added` se deciden antes de mirar el precio y no cambian. La condición nueva sólo puede pasar una línea de `Unchanged` a
`Changed`, nunca al revés. `ApplyWholesalerApproval` pone `ConfirmedWithChanges` desde `Status`, y el evento
`purchases.order.wholesale-confirmed.v1` copia esa bandera: los dos quedan bien sin tocarlos.

### Quién lee el estado o el costo

| Lector | Efecto |
| --- | --- |
| `PurchaseOrder.ApplyWholesalerApproval` | `ConfirmedWithChanges` pasa a `true` en el caso del centavo. Es lo pedido |
| `PurchaseOrder.Confirm` (externa) | Ninguno: una externa no tiene precio con IVA |
| `PurchaseOrderComposer` | `lineStatus` y `changes.changedLines` siguen al estado. Es lo pedido |
| Importes, totales y vista previa (`Amounts`, `Totals`, `ConfirmedGrossUnitPrice`, `PurchaseOrderMath`) | Ninguno: no leen `Status`, y ya calculaban con 99,99 |
| PDF y correo (`PurchaseOrderPdfMapper`, `PurchaseOrderEmailSender`) | Ninguno: leen cantidades e importes |
| Recepción y vínculos (`LinesNeedingCatalog`, `UnlinkedLines`, `Receive`) | Ninguno: leen cantidad confirmada y variante |
| Costo del producto (`SupplierCostRecorder`, `LinkPurchaseOrderLine`, `PurchasesCatalogWriter`) | Ninguno: sigue siendo `ConfirmedUnitCost` (84,03) |
| SQL (`PurchaseOrderRepository` lee `confirmed_unit_cost`) | Ninguno. Nadie consulta `confirmed_with_changes` ni el estado por SQL |

### Órdenes ya confirmadas

Nada se reescribe. En una orden vieja que tenga justo este caso y los dos precios guardados:

- `lineStatus` y `changes.changedLines` se corrigen solos al leerla, porque se calculan. La línea coincide con el pedido del mayorista y su motivo
  deja de verse en una línea «sin cambios».
- `confirmedWithChanges` sigue en `false`: es lo que se guardó al confirmar, y es lo que ya dijo el aviso de la campana. El encabezado y la línea de
  esa orden no coinciden. Corregirlo exige reescribir la fila, y CA-1 lo prohíbe.

El caso es raro: con 19 % hacen falta precios con centavos (USD, o COP con una regla de redondeo con decimales). En COP sin decimales un peso de
diferencia siempre cambia el costo. No se consultó producción.

**Durante el rollout,** un pod viejo que aplique una aprobación de este tipo guarda `false` y queda igual que esas órdenes.

**Cambio de la regla de redondeo del mayorista** entre el envío y la aprobación: `Order.UsePriceRounding` mueve a la vez el precio y lo pedido, así que
su pantalla no muestra ajuste, pero el distribuidor sí recibe otro precio. Compras ya marcaba `Changed` si movía el costo; ahora también si sólo mueve
el centavo. Es correcto: el precio que pidió es otro.

### Destinatarios

Los puertos `IPurchaseNoticeRecipients`, `IProjectNoticeRecipients` e `IProjectBillingNoticeRecipients` no cambian.

| Capa | Pieza | Cambio |
| --- | --- | --- |
| `src/Bootstrapper` | `ModuleNoticeRecipients` (nuevo, estático) | Lista los miembros activos con el permiso, o ninguno si el módulo está apagado |
| `src/Bootstrapper` | `PurchaseNoticeRecipients`, `ProjectNoticeRecipients` | Le pasan su módulo y su permiso, y miran si la persona está en la lista |
| `src/Bootstrapper` | `ProjectBillingNoticeRecipients` | Devuelve esa lista: es la tercera copia de la composición |
| `N.Infrastructure` | `InAppOutboxConsumer.AskAsync` (nuevo) | Pregunta a un puerto en un scope propio |
| `N.Infrastructure` | `PurchasesInAppConsumer`, `ProjectsInAppConsumer` | Preguntan por ahí, sin scope propio ni `_scopeFactory` |

El módulo se sigue preguntando antes de leer membresías, y una lectura que falla sigue lanzando.

### Decisiones

`Decisión tomada: el estado compara además el precio con IVA ya guardado (ListUnitPrice contra ConfirmedListUnitPrice); alternativa: una columna nueva con el costo sin redondear; se deshace con: quitar esa condición de PurchaseOrderLine.Status; fuente: PurchaseOrderLine.cs, WholesaleOrderEventApplier.cs y Order.WholesaleAdjustments, que compara el mismo precio.`

`Decisión tomada: la condición se suma a la del costo, no la reemplaza; alternativa: comparar sólo el precio con IVA; se deshace con: quitar la comparación de costos cuando hay dos precios; fuente: con otra tasa de IVA y el mismo precio la línea hoy queda Changed (el costo cambia), y la tarjeta no pide cambiar eso.`

`Decisión tomada: en una orden confirmada antes del cambio, ConfirmedWithChanges queda como se guardó, aunque su línea ahora se lea Changed; alternativa: calcularlo al leer o rellenar la columna; se deshace con: derivarlo de las líneas en PurchaseOrderComposer; fuente: CA-1 («Sin reescribir datos guardados») y que el aviso ya enviado de esa orden dijo lo mismo.`

`Decisión tomada: no se marca ninguna línea vieja para que siga leyéndose «sin cambios»; alternativa: comparar el precio sólo en órdenes nuevas; se deshace con: guardar una marca al confirmar; fuente: PurchaseOrderLineStatus.cs («No se guarda: sale de cantidades y costos»), y el valor corregido es el cierto.`

`Decisión tomada: el ayudante de Bootstrapper es una clase estática que devuelve la lista de miembros; alternativa: una clase base de los adaptadores; se deshace con: volver a poner la composición en cada adaptador; fuente: ActiveMembersWithPermission.cs, el patrón vecino, y que así sirve también a ProjectBillingNoticeRecipients.`

`Decisión tomada: ProjectBillingNoticeRecipients y su pregunta en ProjectsInAppConsumer entran en el cambio; alternativa: tocar sólo los dos que nombra la tarjeta; se deshace con: devolver esos dos métodos a su forma anterior; fuente: repiten la misma composición y el mismo scope, y dejarlos sería la misma deuda otra vez.`

`Decisión tomada: la pregunta en scope propio va en la clase base InAppOutboxConsumer, genérica por puerto; alternativa: una interfaz común de la que hereden los dos puertos; se deshace con: devolver el scope a cada consumidor; fuente: InAppOutboxConsumer.cs ya guarda lo que comparten los consumidores y ya tiene el IServiceScopeFactory; los puertos por módulo se quedan como están.`

### Alternativas descartadas

- **Camino corto: que sólo el aviso compare precios** (en el evento o en el aplicador). El aviso diría «con cambios» y la orden, «sin cambios».
- **Camino corto: marcar cambiada una línea porque trae motivo.** El motivo es opcional: un cambio sin motivo seguiría oculto.
- **Dar más decimales a `NetOfVat` o a `unit_cost`.** Cambia el costo del producto, el PDF y los importes de las órdenes externas, y las filas viejas
  seguirían con 2 decimales.
- **Que el evento del mayorista diga qué línea cambió.** Duplica un dato que Compras ya puede calcular.
- **Una migración que corrija `confirmed_with_changes`.** Reescribe datos guardados.

### Lo que queda fuera

`ConversationsPushConsumer.ReadersAsync` también abre un scope propio para preguntar a su puerto. Es de Mensajería, tiene su tope de destinatarios y la
tarjeta no lo nombra. Puede usar `AskAsync` el día que se toque.

## Ajustes de la revisión

Sin cambio de comportamiento. Reemplazan lo que diga distinto «Lo que queda fuera» y el paso 5.

- `ConversationsPushConsumer.ReadersAsync` pregunta con `AskAsync` y ya no abre su propio scope. Conserva el tope de destinatarios, y una
  lectura que falla sigue lanzando.
- `ModuleNoticeRecipients.ListAsync` recibe `TenantModuleKey` en vez de `string moduleKey`; el `.Value` se usa dentro.

## Código a imitar

| Pieza | Modelo |
| --- | --- |
| Condición del precio en la línea | `ConfirmedGrossUnitPrice` en `P.Domain/PurchaseOrderLine.cs` (precio confirmado, con respaldo si falta) |
| `ModuleNoticeRecipients` | `src/Bootstrapper/ActiveMembersWithPermission.cs` |
| `AskAsync` | `CanReceiveAsync` de `N.Infrastructure/InApp/ProjectsInAppConsumer.cs` |
| Pruebas del aplicador | `TheConfirmationSaysWhetherAnyLineChanged` en `TP.UnitTests/WholesaleOrderEventApplierTests.cs` |
| Pruebas de la línea | `TP.UnitTests/WholesaleReconciliationTests.cs` |
| Prueba del detalle | `LinkedDetailShowsListPriceAndAddedLines` en `TP.UnitTests/PurchaseOrderComposerTests.cs` |
| Prueba de `AskAsync` | El doble `FakeInApp` de `TN.UnitTests/NotificationsDeliveryWorkerTests.cs` |

## Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia de RED y GREEN, el implementador no corre el gate, y la línea `Session:` en cada commit.
- `.claude/rules/mayorista-compras.md`: la orden vinculada guarda costo sin IVA (D-9), los importes salen del precio con IVA, y el aviso sale de
  `purchases.order.wholesale-confirmed.v1`.
- `.claude/rules/projects.md` (tarjetas 641 y 815): el módulo se pregunta aparte del permiso, en un scope por mensaje, y sin `catch`; una prueba de
  destinatarios no usa un doble del puerto.
- `.claude/rules/pruebas-y-entorno-local.md`: la regla va en unitarias; integración sólo para lo que toca la base.
- `.claude/rules/sql-entre-modulos.md`: no aplica SQL nuevo ni se renombra una columna.
- `docs/glosario.md`: **Motivo del ajuste** (`changeReason`). La tarjeta no trae términos nuevos.

## Archivos

Crear:

| Archivo | Responsabilidad |
| --- | --- |
| `src/Bootstrapper/ModuleNoticeRecipients.cs` | Módulo prendido y miembros activos con el permiso |
| `TN.UnitTests/InAppOutboxConsumerAskTests.cs` | Cada pregunta corre en un scope propio, que se cierra |

Modificar:

| Archivo | Cambio |
| --- | --- |
| `P.Domain/PurchaseOrderLine.cs` | `Status` compara también el precio con IVA |
| `P.Domain/PurchaseOrderLineStatus.cs` | Comentarios: el estado sale de cantidades, costos y precio con IVA |
| `N.Infrastructure/InApp/InAppOutboxConsumer.cs` | `AskAsync` |
| `N.Infrastructure/InApp/PurchasesInAppConsumer.cs` | Usa `AskAsync`; sale `_scopeFactory` |
| `N.Infrastructure/InApp/ProjectsInAppConsumer.cs` | `CanReceiveAsync` y `BuildForBillingAsync` usan `AskAsync`; sale `_scopeFactory` |
| `src/Bootstrapper/PurchaseNoticeRecipients.cs`, `ProjectNoticeRecipients.cs`, `ProjectBillingNoticeRecipients.cs` | Usan `ModuleNoticeRecipients` |
| `TP.UnitTests/WholesaleOrderEventApplierTests.cs` | El caso del centavo de punta a punta en el módulo |
| `TP.UnitTests/WholesaleReconciliationTests.cs` | La tabla de «Cambio en la línea» |
| `TP.UnitTests/PurchaseOrderComposerTests.cs` | Lo que recibe la pantalla |
| `README.md` | § «Mayorista: órdenes de compra vinculadas»: cuándo una línea es `Changed` y qué pasa con las órdenes viejas |
| `.claude/rules/mayorista-compras.md` | La regla del estado y el ayudante; suma `src/Bootstrapper/ModuleNoticeRecipients.cs` a `paths` |
| `.claude/rules/projects.md` | El ayudante y `AskAsync` en las reglas de las tarjetas 641 y 815; la misma ruta en `paths` |

`docs/estado.md` y su registro no van en la rama.

## Pasos

Dos bloques, un commit por paso con código. El bloque 1 no levanta contenedores.

### Bloque 1: el centavo

**1. Reproducir el caso** (CA-1). En `WholesaleOrderEventApplierTests`:

- `AOneCentPriceChangeConfirmsTheOrderWithChanges`. Orden `SentLinkedOrder` con dos líneas `LinkedLine(quantity: 2m, unitCost: 84.03m, unitPrice: 100m)`,
  `SKU-1` y `SKU-2`. La aprobación trae `Final(first, 2m, 99.99m) with { ChangeReason = "Ajuste de lista" }` y `Final(second, 2m, 100m)`. Afirma, con
  literales:
  - la primera queda `Changed` con su motivo, y la segunda `Unchanged`;
  - las dos tienen `ConfirmedUnitCost` 84,03: el costo guardado no cambia;
  - `order.ConfirmedWithChanges` y el `withChanges` del único evento son `true`.
- RED: compila y falla en el estado de la primera línea (`Unchanged`). Guarda esa salida: es la reproducción que falta en la tarjeta.
- Cambio, en `PurchaseOrderLine`:

  ```csharp
  var (requested, confirmed) when confirmed == requested && KeepsRequestedPrice => PurchaseOrderLineStatus.Unchanged,

  private bool KeepsRequestedPrice =>
      UnitCost is null
      || (ConfirmedUnitCost == UnitCost
          && (ListUnitPrice is null || ConfirmedListUnitPrice is null || ConfirmedListUnitPrice == ListUnitPrice));
  ```

  El comentario D-12 se conserva. Uno nuevo dice por qué no basta el costo: dos precios con IVA distintos pueden dar el mismo costo redondeado.

**2. Los bordes de la línea** (CA-1). En `WholesaleReconciliationTests`, con la orden de una línea de 100,00 y costo 84,03:

- `ALineIsUnchangedOnlyWithTheSamePriceWithVat`, `Theory` sobre el precio de la aprobación, con el mismo costo 84,03: 99,99 → `Changed`; 100,00 →
  `Unchanged`; sin precio (evento anterior al spec 2026-12-17) → `Unchanged`. Afirma también `ConfirmedWithChanges`.
- `AnotherTaxRateWithTheSamePriceIsStillChanged`: precio 100,00 y costo 95,24 (tasa de 5 %) → `Changed`.
- `AOneCentPriceChangeKeepsTheAmountsOfTheWholesalerOrder`: cantidad 2 a 99,99. Afirma `Totals()` = 168,05 + 31,93 = 199,98 y `RequestedTotals()` =
  168,07 + 31,93 = 200,00.
- Las tres nacen en verde después del paso 1. Para ver que muerden, quita un momento cada mitad de `KeepsRequestedPrice` y devuélvela con Edit.
- Siguen en verde **sin tocarlas**: `APricelessLineWithTheSameQuantityIsUnchangedWhateverThePriceTurnsOutToBe`,
  `ApprovingAPricelessOrderGivesItPricesAndCreatesTheProductWithTheConfirmedCost`, `ApprovalWithSameQuantityAndCostIsUnchanged`,
  `ConfirmWithEveryLineUnchangedLeavesConfirmedWithChangesFalse` y `ConfirmWithAChangedCostMarksTheLineChangedAndTheOrderWithChanges`. Son la prueba de
  que las órdenes externas y las enviadas sin precio no cambian.

**3. Lo que ve la pantalla** (CA-1). En `PurchaseOrderComposerTests`:

- `AOneCentPriceChangeIsShownInTheDetail`: el caso del paso 1, por `DetailAsync`. Afirma `ConfirmedWithChanges` verdadero,
  `Changes` = `PurchaseOrderChangesDto(1, 0, 0, 0)`, `LineStatus` `"Changed"` y `"Unchanged"`, y `ConfirmedUnitCost` 84,03 en las dos.
- Documentación: README y `.claude/rules/mayorista-compras.md`. La regla dice que el estado compara costo **y** precio con IVA, que comparar sólo el
  costo esconde un centavo, y que `confirmed_with_changes` es lo que se dijo al confirmar y no se recalcula.

Commits: pasos 1 y 2, `fix(purchases): mark a line changed when only the cent of its price with VAT moved (954)`; paso 3,
`docs(purchases): document when an approved line counts as changed (954)`, con su prueba.

Cierre del bloque: `Modules.Purchases.UnitTests` completo.

### Bloque 2: una sola implementación

**4. La pregunta en un scope propio** (CA-2).

- Prueba, en `InAppOutboxConsumerAskTests`: `EachQuestionRunsInAScopeOfItsOwn`. Un consumidor de prueba que hereda de `InAppOutboxConsumer`, con un
  `ServiceCollection` real que registra como *scoped* un puerto de prueba `IAsyncDisposable`. Pregunta dos veces y afirma que respondieron dos
  instancias distintas y que cada una ya estaba cerrada al volver. `AFailedQuestionIsThrown`: si el puerto lanza, la excepción sale.
- RED: no compila (`AskAsync` no existe). No levanta contenedores.
- Cambio, en `InAppOutboxConsumer`:

  ```csharp
  protected async Task<TAnswer> AskAsync<TPort, TAnswer>(Func<TPort, Task<TAnswer>> question)
      where TPort : notnull;
  ```

  Su comentario se queda con la explicación que hoy está repetida: `TenantRoleCatalog` recuerda los roles durante su scope y el del tick dura un lote
  entero; lanza si la lectura falla, y el mensaje se reintenta. `PurchasesInAppConsumer` y `ProjectsInAppConsumer` lo usan; en Proyectos,
  `CanReceiveAsync` se queda como una línea porque lo llaman seis avisos, y `BuildForBillingAsync` pide su lista por ahí.

**5. El ayudante de los adaptadores** (CA-2).

- Es un refactor: no hay comportamiento nuevo que ver en rojo. La red son las pruebas de integración que ya usan los adaptadores reales. Antes de
  cambiar, córrelas en verde, filtradas:
  - Compras: `ACreatorWhoCannotReadPurchaseOrdersGetsNothing`, `ATenantWithPurchasesOffGetsNothing`, `TheCreatorOfTheOrderGetsOneEntry`.
  - Proyectos: `AResponsibleWhoCannotReadProjectsGetsNothing`, `ALeadWhoCannotReadTheQuotationGetsNothing`, `WithProjectsOffAPendingEventLeavesNoEntry`,
    `EveryActiveMemberWhoManagesBillingGetsOneEntryAndNobodyElse`.
- Cambio:

  ```csharp
  internal static class ModuleNoticeRecipients
  {
      public static Task<IReadOnlyList<Guid>> ListAsync(
          TenancyDbContext tenancy, IRolePermissionChecker permissions, ITenantWorkGuard workGuard,
          Guid tenantId, string moduleKey, string permission, CancellationToken cancellationToken);
  }
  ```

  Vacía si `IsModuleEnabledAsync` dice que no, sin leer membresías; si no, `ActiveMembersWithPermission.ListAsync`. Los tres adaptadores la llaman con
  sus constantes de hoy: `TenantModuleKeys.Purchases.Value` y `PurchasesPermissions.OrderRead`; `TenantModuleKeys.Projects.Value` y
  `ProjectsPermissions.Read` o `ProjectsPermissions.BillingManage`.
- Para ver que la red muerde, quita un momento la pregunta del módulo: `ATenantWithPurchasesOffGetsNothing` y
  `WithProjectsOffAPendingEventLeavesNoEntry` tienen que fallar. Devuélvela con Edit.
- Documentación: las reglas de `mayorista-compras.md` y `projects.md`.

Commits: `refactor(notifications): ask the notice ports in one shared scope helper (954)` y
`refactor(notifications): share the module and permission check of the notice recipients (954)`.

Cierre del bloque: `Modules.Notifications.UnitTests` y `ArchitectureTests` completos, y una corrida de integración de `Modules.Notifications` filtrada a
`InAppPurchaseApprovedTests`, `InAppProjectHoursTests`, `InAppProjectQuotationLeadTests`, `InAppProjectSupportTests`, `InAppProjectsTests`,
`InAppProjectsModuleOffTests`, `InAppProjectMilestoneDueTests` e `InAppProjectCutReadyTests`. Ninguna afirmación de esas clases cambia.

### Cobertura

| Criterio | Pasos |
| --- | --- |
| CA-1, línea, orden y aviso | 1 |
| CA-1, mismo precio, externas, sin precio y aprobadas antes | 1 y 2 |
| CA-1, sin reescribir datos | 1 a 3: sin migración ni `UPDATE`; el costo guardado sigue en 84,03 |
| CA-2 | 4 y 5 |

## Atajos prohibidos

Ninguno está aprobado en la tarjeta. Los que ésta tienta:

- Arreglar sólo `withChanges` en el evento o en el aplicador y dejar la línea «sin cambios».
- Comparar con una tolerancia, o cambiar los decimales de `NetOfVat`.
- Reemplazar la comparación del costo por la del precio: rompe las órdenes externas y las aprobadas antes del spec 2026-12-17.
- Una migración o un barrido que corrija órdenes viejas.
- Cambiar una prueba existente para que pase, en cualquiera de los dos bloques.
- Calcular el esperado con `PurchaseOrderMath.NetOfVat` en las pruebas del centavo: van literales (84,03).
- Fundir los puertos en uno, o registrar un adaptador genérico: los puertos por módulo se quedan.
- Probar los destinatarios con un doble del puerto: seguiría en verde con el adaptador roto.
- Un `catch` en `AskAsync` que devuelva «no puede»: pierde el aviso sin rastro.
- Preguntar en el scope del tick para ahorrar uno: los roles quedarían viejos durante el lote.

## Lo que queda al criterio del implementador

- El nombre de `KeepsRequestedPrice` y cómo se escribe la condición, mientras cumpla la tabla de «Cambio en la línea».
- La forma de los `Theory` y del consumidor de prueba, sin perder casos.
- Si `PurchasesInAppConsumer` conserva un método privado de una línea o pregunta en el sitio.
- La redacción de comentarios, README y reglas. Los comentarios siguen el idioma del archivo.

No queda a su criterio: qué se compara, que la condición se suma a la del costo, que nada guardado se reescribe, los permisos y módulos de cada
adaptador ni las decisiones de «Diseño».
