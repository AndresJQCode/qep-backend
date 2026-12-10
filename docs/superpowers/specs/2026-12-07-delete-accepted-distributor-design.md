# Eliminar un distribuidor aceptado que nunca hizo pedidos

Tarjeta: <https://trello.com/c/CS10eMHs> — `[backend] Eliminar un distribuidor aceptado que nunca hizo pedidos`.
Rama: `feature/delete-accepted-distributor`. Rebanada 2 de 7. Habilita <https://trello.com/c/6B8gJHAT> (frontend).

## 1. Qué y por qué

Hoy `DELETE /wholesale/distributors/{id}` sólo borra un distribuidor `Invited` (`Distributor.EnsureDeletable` →
`EnsureStatus(Invited)`, `Distributor.cs:368`; D-14). El owner quiere eliminar también uno aceptado que no tiene movimientos.

Contrato aprobado por el owner (2026-12-07), copiado de la tarjeta:

- `DELETE /api/v1/tenants/{tenantId}/wholesale/distributors/{distributorId}`, permiso `wholesale.distributor.manage`,
  `If-Match` obligatorio, `204`. Ya existe; cambia: además de `Invited`, acepta `Active` y `Blocked` si el distribuidor nunca
  le hizo un pedido al mayorista (pedidos `Source = Wholesale` con su `BuyerTenantId`, de cualquier estado, anulados incluidos).
- Efectos al eliminar uno aceptado: la relación termina (el distribuidor deja de ver el catálogo:
  `wholesale.relationship.inactive`) y se borra su invitación; en el tenant del distribuidor, el proveedor vinculado
  (`Supplier.LinkedTenantId`) queda sin vínculo, con sus datos, no se borra; el cliente creado en el tenant del mayorista se
  conserva; se puede volver a invitar a esa empresa.
- Campos: `allowedActions` del detalle incluye `"delete"` cuando se puede (lo decide el backend).
- Errores: `409 wholesale.distributor.has_orders` (nuevo) si tiene pedidos; siguen `404 wholesale.distributor.not_found`,
  `412 concurrency.conflict`, `428` sin `If-Match`.
- No cambia: borrar una invitación `Invited`; bloquear/desbloquear.

Criterios de aceptación:

1. Un distribuidor `Active` o `Blocked` sin pedidos se elimina (`204`), su proveedor vinculado queda con
   `LinkedTenantId = null` y el cliente sigue existiendo.
2. Con un pedido mayorista (aunque esté anulado) responde `409 wholesale.distributor.has_orders` y no cambia nada.
3. `allowedActions` trae `delete` sólo cuando el `DELETE` pasaría.
4. Tras eliminarlo se le puede volver a invitar.

Fuera de esta rebanada: la acción en el panel (frontend).

Prototipo: no aplica.
Necesidad: <https://trello.com/c/KQ8sv9Sn>

## 2. Diseño

### Qué hay hoy (verificado en el código)

- `DeleteDistributorHandler` (`Modules.Wholesale.Application/DeleteDistributor.cs`): autoriza, carga, `EnsureVersion`,
  `WholesaleConflicts.EnsureAllowed(Delete)` (409 `invalid_transition` si el estado no lo permite), `EnsureDeletable()` (422 de
  guarda), `Remove`, auditoría `wholesale.distributor.deleted`, `SaveChangesAsync`. Sin transacción explícita.
- La invitación es una entidad *owned* (`OwnsOne(Invitation)`, tabla `wholesale.distributor_invitations`): se borra con la fila.
- Tras borrar la fila, `WholesaleOffers.ResolveTermsAsync` no encuentra la relación (`FindByTenantsAsync` → `null`) y responde
  `403 wholesale.relationship.inactive`. El «deja de ver el catálogo» sale gratis.
- Un pedido mayorista es `quotations.orders` con `source = 'Wholesale'` (string, `HasConversion<string>()`),
  `buyer_tenant_id` y `client_id` = `Distributor.CustomerId` (`WholesaleOrderGateway.CreateAsync`, `draft.ClientId` sale de
  `WholesaleTerms.CustomerId`).
- Todo guardado de un pedido o cotización con cliente toma `CustomerReferenceLock.Shared(tenant, clientId)` **dentro** de su
  transacción (`QuotationsUnitOfWork.SaveHoldingCustomerReferencesAsync` → `CustomerReferenceWrites`).
- `Supplier.LinkedTenantId` lo escribe sólo `ISupplierLinking` (D-8, regla `mayorista-compras`). No existe hoy ninguna forma
  de quitar el vínculo.
- Re-invitar: `IdentificationExistsAsync` mira las filas de `wholesale.distributors` (borrada, no choca); al aceptar,
  `SupplierLinking` paso 2 re-vincula el proveedor sin vínculo por documento, y `IWholesaleCustomerProvisioning` reutiliza el
  cliente por documento. No hace falta código nuevo para el criterio 4, sólo probarlo.
- Ninguna orden de compra vinculada puede estar `Sent`/`Confirmed`/`Received` sin pedido (sólo `SendToWholesaler` la pasa a
  `Sent`, y eso ocurre después de crear el pedido). Sin pedidos, las órdenes vinculadas del distribuidor sólo pueden estar
  `Draft` o `Cancelled`.

### Piezas

| Pieza | Capa / módulo | Patrón (nombre del repo) |
| --- | --- | --- |
| `Distributor.AllowedActions()` agrega `Delete` a `Active` y `Blocked`; `EnsureDeletable(bool hasWholesaleOrders)` | Domain / Wholesale | guarda de estado repetida como 422 de última red (`WholesaleConflicts` documenta el par 409/422) |
| `WholesaleErrorCodes.DistributorHasOrders = "wholesale.distributor.has_orders"` | Domain / Wholesale | códigos estables del contrato |
| `WholesaleConflicts.HasOrders()` → `ResourceConflictException` (409) | Application / Wholesale | `WholesaleConflicts` (status del contrato antes de mutar) |
| Puerto `IWholesaleDistributorOrders.AnyAsync(wholesalerTenantId, distributorTenantId, ct)` | Application / Wholesale (`Ports.cs`) | puerto cruzado implementado en Bootstrapper |
| `WholesaleDistributorOrders` (SQL crudo sobre `quotations.orders` por la conexión del `WholesaleDbContext`) | Bootstrapper | lector cruzado sobre la conexión del llamador (`PurchasesReceivingModeReader`) |
| `IWholesaleUnitOfWork.BeginTransactionAsync` + `IWholesaleTransaction` | Application / Wholesale (puerto), Infrastructure (impl.) | copia de `IPurchasesUnitOfWork.BeginTransactionAsync` |
| `IWholesaleUnitOfWork.LockCustomerReferencesAsync(tenantId, customerId, ct)` → `CustomerReferenceLock.Exclusive` | Application (puerto) / Infrastructure | candado de UoW que exige la transacción (`IIntegrationsUnitOfWork.LockShopifyTokenAsync`) con el candado existente `CustomerReferenceLock` (`CustomerDeletionReferences`) |
| `IWholesaleSupplierLinker.UnlinkSupplierAsync(distributorTenantId, wholesalerTenantId, actorUserId, ct)` | Application / Wholesale (puerto existente, método nuevo) | puerto existente |
| `WholesaleSupplierLinker.UnlinkSupplierAsync`: enrola el `SuppliersDbContext` en la conexión y transacción del `WholesaleDbContext` y llama a `ISupplierLinking.UnlinkAsync` | Bootstrapper | enrolamiento de transacción (`SiigoCredentialChangeGuard`, `CatalogProductDeletionCleanup`) |
| `ISupplierLinking.UnlinkAsync(tenantId, linkedTenantId, actorUserId, ct)` + `SupplierAuditActions.Unlinked = "suppliers.supplier.unlinked"` | Application / Suppliers | escritura del sistema sin permisos, como `EnsureLinkedAsync` |
| `Supplier.Unlink(DateTimeOffset now)` | Domain / Suppliers | espejo de `Supplier.LinkTo` |
| `DistributorComposer.DetailAsync` filtra `delete` si el aceptado tiene pedidos | Application / Wholesale | `allowedActions` cruzado en el composer (BFF) |

### Flujo del `DELETE`

```
authorize(manage) → load (404) → EnsureVersion (412) → EnsureAllowed(Delete) (409 invalid_transition; hoy no salta en ningún estado)
si aceptado (DistributorTenantId { } buyer, CustomerId { } customer):
    if orders.AnyAsync(tenant, buyer)  → 409 has_orders                      // pre-chequeo, sin escribir nada
await using tx = unitOfWork.BeginTransactionAsync()
si aceptado:
    unitOfWork.LockCustomerReferencesAsync(tenant, customer)                 // Exclusive: espera a los pedidos en vuelo
    if orders.AnyAsync(tenant, buyer)  → 409 has_orders                      // re-chequeo bajo el candado; tx se deshace
    supplierLinker.UnlinkSupplierAsync(buyer, tenant, actor)                 // Suppliers enrolado: guarda en la misma tx
distributor.EnsureDeletable(hasWholesaleOrders: false)
distributors.Remove; audit wholesale.distributor.deleted; unitOfWork.SaveChangesAsync; tx.CommitAsync
```

Todo confirma junto: la fila del distribuidor, su invitación, el proveedor sin vínculo y las dos auditorías
(`wholesale.distributor.deleted` en el mayorista, `suppliers.supplier.unlinked` en el distribuidor). Si algo falla, no queda
nada: un `RequestConcurrencyException` de Suppliers (el distribuidor editaba su proveedor) o del distribuidor (`Version`) es 412.
`Invited` pasa por la misma transacción sin candado, sin consulta de pedidos y sin tocar Suppliers (no tiene tenant).

### Concurrencia

- **Un pedido mayorista confirmándose mientras se borra.** El pedido toma `CustomerReferenceLock.Shared(mayorista, cliente)`
  al guardar y lo suelta al confirmar; el borrado toma `Exclusive` sobre la misma clave y **después**, en sentencia aparte,
  vuelve a contar pedidos (READ COMMITTED, el nivel por defecto; mismo orden «candado y después leer» que documenta
  `CustomerReferenceLock`). Un pedido que ya estaba guardando se espera y se ve: 409.
- **Riesgo residual (lo cierra sólo un cambio en Quotations):** si el envío de la orden de compra valida la relación
  (`ResolveTermsAsync`) antes de que el borrado confirme, pero guarda su pedido después, el pedido se crea igual: Quotations no
  revalida la relación bajo el candado. Queda un pedido mayorista de un distribuidor ya eliminado; el cliente existe, la orden de
  compra del distribuidor sigue con `SupplierTenantId` y los eventos de aprobación/anulación la siguen actualizando. Ventana: el
  tiempo de un envío (decenas de ms). Ver § decisiones abiertas en el reporte; **no** se cierra en esta rama porque exige tocar
  `WholesaleOrderGateway`/`IWholesaleOrderGateway.cs`, que está en curso en `feature/cancel-order-voids-quotation`.
- **Sin ciclos de espera.** El borrado toma: candado consultivo del cliente → fila de `suppliers.suppliers` → fila de
  `wholesale.distributors`. El guardado de un pedido toma el candado consultivo y escribe sólo en `quotations.*`. El `PUT` de un
  proveedor toma sólo su fila. Nadie toma esos recursos en orden inverso.
- **Dos `DELETE` a la vez:** el segundo pierde por `Version` (412) o encuentra 404.

### Datos que dependen de la relación

| Dato | Qué pasa | Por qué |
| --- | --- | --- |
| `wholesale.distributor_invitations` | se borra con la fila (*owned*) | contrato |
| `catalog.price_lists` | intacta; deja de estar «en uso» por este distribuidor | `CatalogPriceListUsage` lee las filas vivas |
| `suppliers.suppliers` (tenant del distribuidor) | `linked_tenant_id = NULL`, `version + 1`, resto igual | contrato; el `Up` no cambia: no hay migración |
| `customers.customers` (tenant del mayorista) | intacto | contrato |
| Órdenes de compra vinculadas `Draft` del distribuidor | siguen con `supplier_tenant_id`; enviarlas da `403 wholesale.relationship.inactive` (como con la relación bloqueada); borrarlas o cancelarlas funciona (`CancelAsync` no encuentra pedido y vuelve) | no hay pedido; no se tocan datos de otro tenant sin pedirlo el contrato |
| Órdenes vinculadas `Cancelled` | intactas | historial |
| Pedidos `quotations.orders` | no hay (es la condición) | contrato |

### Sin migración

No hace falta ninguna: no hay columna ni índice nuevo. Ningún `Up` borra ni pisa datos.

### Alternativas descartadas

- **Camino corto: unlink síncrono antes o después del commit de Wholesale, cada uno en su transacción** (como la aceptación).
  Descartado: si falla entre los dos commits queda una relación viva con el proveedor sin vínculo (la orden de compra no
  encuentra al mayorista) o una relación borrada con el proveedor todavía vinculado, y un reintento da 404 sin forma de
  terminar. Con el enrolamiento, que el repo ya usa, es todo o nada.
- **Evento por outbox con inbox en Suppliers.** Descartado: Suppliers no tiene inbox ni worker; sería una capa nueva (migración,
  procesador, consumidor) para algo que el enrolamiento resuelve en la misma transacción.
- **Contar los pedidos con un puerto de Quotations (`IOrderRepository`) en su propio contexto.** Descartado: la lectura tiene que
  correr en la transacción del borrado, después del candado; en otra conexión la palabra «después» no garantiza nada.
  Además tocaría archivos de Quotations que está editando otra rama.
- **Meter «tiene pedidos» en `Distributor.AllowedActions()` como parámetro.** Descartado: `AllowedActions()` es «lo que el
  estado permite» y lo usan todas las guardas (`WholesaleConflicts.EnsureAllowed`); el dato de pedidos es de otro módulo y lo
  cruza Application, como el permiso.
- **Candado propio nuevo (`WholesaleRelationshipLock`).** Descartado: los escritores de pedidos ya toman
  `CustomerReferenceLock` sobre el cliente del distribuidor; un candado nuevo obligaría a tocar Quotations.
- **Bloquear el borrado si hay órdenes de compra vinculadas en borrador.** Descartado: el contrato cuenta sólo pedidos del
  mayorista; un borrador no llegó al mayorista.

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
| --- | --- |
| `BeginTransactionAsync` / `IWholesaleTransaction` | `src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchasesUnitOfWork.cs` y `Modules.Purchases.Application/Ports.cs` (`IPurchasesUnitOfWork`, `IPurchasesTransaction`) |
| `LockCustomerReferencesAsync` (exige transacción) | `src/Modules/Integrations/Modules.Integrations.Infrastructure/Persistence/IntegrationsUnitOfWork.cs` (`EnsureTransaction` + candado) y `src/Bootstrapper/CustomerDeletionReferences.cs:73` (`ExecuteSqlAsync(CustomerReferenceLock.Exclusive(...))`) |
| Handler con transacción y paso cruzado antes del `Remove` | `src/Modules/Catalog/Modules.Catalog.Application/DeleteProduct.cs` |
| `WholesaleDistributorOrders` (SQL crudo sobre la conexión del llamador) | `src/Bootstrapper/PurchasesReceivingModeReader.cs` |
| Enrolar `SuppliersDbContext` en la transacción de `WholesaleDbContext` | `src/Bootstrapper/SiigoCredentialChangeGuard.cs` (`ResetConfigurationAsync`) |
| `ISupplierLinking.UnlinkAsync` | `src/Modules/Suppliers/Modules.Suppliers.Application/SupplierLinking.cs` (`AttemptAsync`: buscar por vínculo, escribir, auditar, guardar) |
| `Supplier.Unlink` | `Supplier.LinkTo` en `src/Modules/Suppliers/Modules.Suppliers.Domain/Supplier.cs` |
| `WholesaleConflicts.HasOrders` + 422 de guarda en el dominio | `WholesaleConflicts.InvalidTransition` / `Distributor.EnsureStatus` |
| Filtro de `allowedActions` por dato cruzado en el composer | `DistributorComposer.AllowedActions` (ya cruza el permiso) |
| Pruebas de integración con pedidos reales | `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/LinkedPurchaseOrderApiTests.cs` (`CancelBeforeApprovalCancelsBothSides`) sobre `LinkedPurchasesHarness.NewWorldAsync` |
| Pruebas unitarias del handler | `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/DistributorHandlersTests.cs` (`DeleteOnlyWhileInvitedAndThenTheTokenIsGone`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: BFF (el motivo de `allowedActions` va en el DTO), aislamiento de tenant (403 antes de 404; todo
  método de repositorio recibe `tenantId`), mapeo central en `ApiExceptionHandler` (nada de status a mano), auditoría en la
  misma transacción.
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; el `Up` de una migración nunca borra datos (aquí no hay
  migración); commits con `Session:`/`Co-Authored-By:`.
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición, nunca con `Set-Content`; rutas absolutas del worktree.
- `.claude/rules/mayorista-compras.md`: `Supplier.LinkedTenantId` lo escribe sólo `ISupplierLinking` (D-8) — el unlink va ahí;
  la aceptación es idempotente por documento (re-invitar reutiliza proveedor y cliente).
- `.claude/rules/customers.md`: `CustomerReferenceLock` (Exclusive/Shared, «primero el candado y después leer», sólo en
  READ COMMITTED).
- `.claude/rules/sql-entre-modulos.md`: un adaptador que lee columnas de otro módulo por nombre se documenta ahí y lo amarra una
  prueba contra el esquema migrado.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre mientras se itera; el gate lo corre la sesión que
  cierra la rama.
- `tests/ArchitectureTests/WholesaleLayerTests.cs` y `SuppliersLayerTests.cs`: Application no referencia EF Core ni Npgsql;
  Wholesale no referencia Suppliers ni Quotations (todo cruce va por Bootstrapper).
- `docs/superpowers/specs/2026-11-17-compras-y-mayorista-design.md`, D-14 (borrar sólo invitado): esta tarjeta lo amplía.

## 5. Archivos

Producción:

- `src/Modules/Wholesale/Modules.Wholesale.Domain/WholesaleErrorCodes.cs` — `DistributorHasOrders` en el bloque 409.
- `src/Modules/Wholesale/Modules.Wholesale.Domain/Distributor.cs` — `AllowedActions()` con `Delete` en `Active`/`Blocked`;
  `EnsureDeletable(bool hasWholesaleOrders)`; doc del agregado (ya no es «sólo invitada»).
- `src/Modules/Wholesale/Modules.Wholesale.Application/Ports.cs` — `IWholesaleDistributorOrders`; `IWholesaleUnitOfWork`
  con `BeginTransactionAsync` y `LockCustomerReferencesAsync`; `IWholesaleTransaction`; `UnlinkSupplierAsync` en
  `IWholesaleSupplierLinker`.
- `src/Modules/Wholesale/Modules.Wholesale.Application/WholesaleConflicts.cs` — `HasOrders()`.
- `src/Modules/Wholesale/Modules.Wholesale.Application/DeleteDistributor.cs` — el flujo de § 2.
- `src/Modules/Wholesale/Modules.Wholesale.Application/DistributorComposer.cs` — dependencia `IWholesaleDistributorOrders`;
  `DetailAsync` quita `delete` a un aceptado con pedidos.
- `src/Modules/Wholesale/Modules.Wholesale.Application/DistributorDtos.cs` — doc de `AllowedActions` (BFF: el backend decide
  `delete`, la pantalla no conoce los pedidos del mayorista).
- `src/Modules/Wholesale/Modules.Wholesale.Infrastructure/Persistence/WholesaleUnitOfWork.cs` — transacción y candado.
- `src/Modules/Suppliers/Modules.Suppliers.Domain/Supplier.cs` — `Unlink(now)`.
- `src/Modules/Suppliers/Modules.Suppliers.Application/SupplierLinking.cs` — `UnlinkAsync` en interfaz e implementación.
- `src/Modules/Suppliers/Modules.Suppliers.Application/SupplierAuditActions.cs` — `Unlinked`.
- `src/Bootstrapper/WholesaleDistributorOrders.cs` (nuevo) — SQL crudo `EXISTS` sobre `quotations.orders`.
- `src/Bootstrapper/WholesaleSupplierLinker.cs` — `UnlinkSupplierAsync` con enrolamiento.
- `src/Bootstrapper/QepServiceCollectionExtensions.cs` — registrar `IWholesaleDistributorOrders` junto a los demás puertos de
  Wholesale (línea ~3230).

Pruebas:

- `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/DistributorTests.cs` — acciones y guarda del dominio.
- `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/DistributorHandlersTests.cs` — handler (pre-chequeo, re-chequeo, orden
  de las llamadas, invitado).
- `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/DistributorComposerTests.cs` — `allowedActions` con y sin pedidos.
- `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/DistributorWorld.cs` y `WholesaleFakes.cs` — fakes de
  `IWholesaleDistributorOrders`, del linker (`UnlinkSupplierAsync`) y de la transacción/candado del UoW, con registro de orden.
- `tests/Modules/Suppliers/Modules.Suppliers.UnitTests/SupplierTests.cs` — `Unlink`.
- `tests/Modules/Suppliers/Modules.Suppliers.UnitTests/SupplierLinkingTests.cs` — `UnlinkAsync`.
- `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/DeleteAcceptedDistributorApiTests.cs` (nuevo) — criterios
  1 a 4 contra el host real (adaptadores reales, esquema migrado).
- `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/LinkedPurchasesHarness.cs` — en `LinkedWorld`:
  `DistributorUrl()`, `DistributorDetailAsync()`, `DeleteDistributorAsync()` y lo que haga falta para re-invitar.
- `tests/Modules/Wholesale/Modules.Wholesale.IntegrationTests/DistributorApiTests.cs` — `DeleteOnlyWhileInvited` deja de
  afirmar `409 invalid_transition` para un `Active`.

Documentación:

- `README.md` — fila de `/wholesale/distributors` (línea ~1542: «`DELETE` (sólo `Invited`…)») y la sección del mayorista:
  `DELETE` de un aceptado, sus efectos y `409 wholesale.distributor.has_orders`.
- `.claude/rules/mayorista-compras.md` — entrada nueva: quitar el vínculo también es de `ISupplierLinking`, va en la
  transacción del borrado, y el riesgo residual de § 2.
- `.claude/rules/sql-entre-modulos.md` — `WholesaleDistributorOrders` lee `quotations.orders (tenant_id, source,
  buyer_tenant_id)` por nombre; lo amarra `DeleteAcceptedDistributorApiTests`.
- `docs/estado.md` **no** se toca en la rama (se actualiza en `develop` al mergear).

## 6. Pasos

Bloque A (dominio y Suppliers, sin base):

1. **RED** `DistributorTests.AnAcceptedDistributorAllowsDeleteByState`: `Active` → `[Edit, Block, Delete]`, `Blocked` →
   `[Edit, Unblock, Delete]`; `Invited` sigue `[Edit, Resend, Delete]`. **GREEN** en `AllowedActions()`. Reescribe
   `DeleteOnlyWhileInvited` (línea 329) como `EnsureDeletableAllowsEveryStateWithoutOrders`.
2. **RED** `DistributorTests.EnsureDeletableRefusesAnAcceptedDistributorWithOrders`: `Active` y `Blocked` con
   `hasWholesaleOrders: true` lanzan `WholesaleDomainException` con `wholesale.distributor.has_orders`; con `false` no lanzan;
   `Invited` no lanza con ningún valor (no tiene tenant). **GREEN**: `EnsureDeletable(bool hasWholesaleOrders)` y el código
   en `WholesaleErrorCodes`. (Criterio 2, última red.)
3. **RED** `SupplierTests.UnlinkClearsTheLinkAndKeepsTheData`: un `CreateLinked` → `Unlink(now)` deja `LinkedTenantId = null`,
   sube `Version` en 1, fija `UpdatedAt`, y nombre, documento, contacto, cuentas y `IsActive` quedan iguales. Y
   `UnlinkOfAnExternalSupplierChangesNothing`: sin vínculo devuelve `false` y no sube `Version`. **GREEN**:
   `public bool Unlink(DateTimeOffset now)`. (Criterio 1.)
4. **RED** `SupplierLinkingTests.UnlinkAsyncUnlinksTheSupplierOfThatWholesalerAndAudits`: con un proveedor vinculado a `W` en el
   tenant `T`, `UnlinkAsync(T, W, actor)` lo deja sin vínculo, publica `suppliers.supplier.unlinked` con `(T, actor,
   supplier.Id)` y guarda una vez; `UnlinkAsyncWithoutALinkedSupplierWritesNothing`: sin proveedor vinculado a `W`, no audita
   ni guarda. **GREEN**: `Task UnlinkAsync(Guid tenantId, Guid linkedTenantId, Guid actorUserId, CancellationToken)` en
   `ISupplierLinking`/`SupplierLinking` (busca con `FindByLinkedTenantAsync`, `Unlink`, audita, `SaveChangesAsync`) y
   `SupplierAuditActions.Unlinked`.

Bloque B (Wholesale Application, unitarias con fakes):

5. **RED** `DistributorHandlersTests.DeleteAnActiveDistributorWithoutOrdersUnlinksTheSupplierInOneTransaction`: con el fake de
   pedidos en `false`, el handler deja este registro de llamadas en orden: `AnyAsync` → `BeginTransaction` →
   `LockCustomerReferences(tenant, customerId)` → `AnyAsync` → `UnlinkSupplier(distributorTenantId, tenant, actor)` → `Save` →
   `Commit`; el distribuidor sale del repositorio y la auditoría es una `wholesale.distributor.deleted`. Repite con `Blocked`.
   **GREEN**: puertos (`IWholesaleDistributorOrders`, `BeginTransactionAsync`, `LockCustomerReferencesAsync`,
   `IWholesaleTransaction`, `UnlinkSupplierAsync`) y el handler de § 2. Actualiza la prueba de la línea 270 que esperaba
   `invalid_transition` para un `Active`. (Criterio 1.)
6. **RED** `DeleteAnAcceptedDistributorWithOrdersIs409AndWritesNothing`: fake en `true` → `ResourceConflictException` con
   `wholesale.distributor.has_orders`; no hubo `BeginTransaction`, `UnlinkSupplier`, `Save` ni auditoría, y el distribuidor
   sigue en el repositorio. **GREEN**: `WholesaleConflicts.HasOrders()` y el pre-chequeo. (Criterio 2.)
7. **RED** `DeleteWhenAnOrderAppearsUnderTheLockIs409AndRollsBack`: el fake responde `false` y después `true` → 409
   `has_orders`; hubo `Lock`, no hubo `UnlinkSupplier`, `Save` ni `Commit` (la transacción se dispuso sin confirmar). **GREEN**:
   el re-chequeo bajo el candado. (Criterio 2, concurrencia.)
8. **RED** `DeleteAnInvitedDistributorDoesNotAskForOrdersNorTouchesSuppliers`: invitado → `204` lógico (`true`), sin `AnyAsync`,
   sin `Lock`, sin `UnlinkSupplier`, con `Save` y `Commit`. La prueba existente `DeleteOnlyWhileInvitedAndThenTheTokenIsGone`
   sigue verde. **GREEN**: rama del flujo para `Invited`.
9. **RED** `DistributorComposerTests.DetailOffersDeleteOnlyWhenTheDeleteWouldPass`: con `manage`, un `Active` sin pedidos →
   `["edit","block","delete"]`; con pedidos → `["edit","block"]`; un `Blocked` con pedidos → `["edit","unblock"]`; un
   `Invited` → `["edit","resend","delete"]` y el fake de pedidos no se llamó; sin `manage` → `[]` y tampoco se llamó.
   **GREEN**: `IWholesaleDistributorOrders` en el constructor de `DistributorComposer`, consulta sólo con `manage` y tenant
   aceptado, y doc del DTO. Ajusta `DistributorWorld.Composer()` y el registro en `QepServiceCollectionExtensions`.
   (Criterio 3.)

Bloque C (Infrastructure, Bootstrapper e integración):

10. **GREEN de infraestructura** (sin RED propio: compila contra los puertos del paso 5; la integración del paso 11 es su
    prueba): `WholesaleUnitOfWork.BeginTransactionAsync` (copia de `PurchasesUnitOfWork`) y `LockCustomerReferencesAsync`
    (`EnsureTransaction` + `dbContext.Database.ExecuteSqlAsync(CustomerReferenceLock.Exclusive(tenantId, customerId))`);
    `src/Bootstrapper/WholesaleDistributorOrders.cs` con
    `SELECT EXISTS (SELECT 1 FROM quotations.orders WHERE tenant_id = {w} AND source = {nameof(OrderSource.Wholesale)} AND buyer_tenant_id = {b}) AS "Value"`
    sobre `WholesaleDbContext.Database.SqlQuery<bool>`; `WholesaleSupplierLinker.UnlinkSupplierAsync` que exige
    `wholesale.Database.CurrentTransaction`, enrola `SuppliersDbContext` (`SetDbConnection(..., contextOwnsConnection: false)` +
    `UseTransactionAsync`) y llama `linking.UnlinkAsync(distributorTenantId, wholesalerTenantId, actorUserId, ct)`.
11. **RED** `DeleteAcceptedDistributorApiTests.AnActiveDistributorWithoutOrdersIsDeletedAndOnlyLosesTheLink` (sobre
    `LinkedPurchasesHarness.NewWorldAsync`): `DELETE` con el `If-Match` del detalle → `204`; el `GET` del detalle → `404`;
    `suppliers.suppliers` del distribuidor con `linked_tenant_id IS NULL` y el mismo `name`; el cliente
    (`customers.customers`, id del detalle previo `customerId`) existe; `audit.entries` tiene `wholesale.distributor.deleted`
    (mayorista) y `suppliers.supplier.unlinked` (distribuidor); el catálogo del proveedor
    (`world.CatalogUrl()`) responde `422 purchases.order.supplier_not_linked`. Y `ABlockedDistributorWithoutOrdersIsDeleted`
    (bloquea con `BlockRelationshipAsync` y borra: `204`, proveedor sin vínculo). Es RED hasta el paso 10 si se escribe antes;
    si no, se deja la evidencia del 409 `invalid_transition` previo al paso 5. (Criterio 1.)
12. **RED** `ADistributorWithACancelledWholesaleOrderIs409AndNothingChanges`: crea un borrador, lo envía
    (`PurchasesApiHarness.TransitionAsync(..., "send")`) y lo cancela (`"cancel"`, el pedido queda anulado); `DELETE` → `409
    wholesale.distributor.has_orders`; el detalle conserva `version` y estado, el proveedor sigue con `linked_tenant_id` del
    mayorista y no hay auditoría `wholesale.distributor.deleted`. (Criterio 2, con el adaptador SQL real contra el esquema
    migrado.)
13. **RED** `AllowedActionsOfferDeleteOnlyWhenTheDeleteWouldPass`: detalle recién aceptado → `["edit","block","delete"]`; tras
    enviar una orden → `["edit","block"]`. (Criterio 3.)
14. **RED** `TheSameCompanyCanBeInvitedAndAcceptedAgainAfterTheDelete`: lee documento y correo del detalle, borra, invita de
    nuevo con los mismos datos → `201`; acepta con `LinkTenant` sobre el tenant del distribuidor → éxito; el proveedor vinculado
    es **el mismo id** (`world.SupplierId`) con `linked_tenant_id` del mayorista, y el detalle nuevo trae el **mismo**
    `customerId`. (Criterio 4.)
15. Ajusta `DistributorApiTests.DeleteOnlyWhileInvited` (Wholesale.IntegrationTests): renómbrala
    `DeleteAnInvitationDropsTheLink` y quita la mitad que esperaba `409 invalid_transition` de un `Active` (lo cubren los pasos
    11 a 14), o cámbiala a `204`.
16. Documentación: `README.md`, `.claude/rules/mayorista-compras.md`, `.claude/rules/sql-entre-modulos.md` (§ 5). Commit `docs:`
    aparte.

Cierre del bloque C: corre `DeleteAcceptedDistributorApiTests` y `DistributorApiTests` filtradas por nombre, una vez la clase
completa; `WholesaleLayerTests` y `SuppliersLayerTests` (unitarias) deben seguir verdes sin tocarlas.

## 7. Atajos prohibidos

- Escribir `linked_tenant_id = NULL` con SQL crudo desde Bootstrapper o Wholesale: lo escribe sólo `ISupplierLinking` (D-8).
- Quitar el vínculo fuera de la transacción del borrado (antes o después del commit de Wholesale), o con un `try/catch` que
  siga si falla.
- Contar los pedidos sólo antes de la transacción, o leerlos antes de tomar el candado, o en la misma sentencia que el candado.
- Contar los pedidos por `client_id` (el cliente puede tener pedidos manuales del mayorista) en vez de `source = 'Wholesale'`
  y `buyer_tenant_id`; o excluir los anulados.
- Decidir `delete` en el frontend o dejarlo siempre en `AllowedActions()` del dominio sin filtrar en el composer.
- Armar el 409 a mano en el handler o en el endpoint: sale de `WholesaleConflicts.HasOrders()` y lo mapea `ApiExceptionHandler`.
- Referenciar Suppliers o Quotations desde `Modules.Wholesale.*`, o tocar `ArchitectureTests` para que pase.
- Tocar `IWholesaleOrderGateway.cs`, `WholesaleOrderGateway` o los caminos de anulación de pedidos (otra rama en curso).
- Borrar el proveedor, el cliente o las órdenes de compra en borrador del distribuidor.

## 8. Lo que queda al criterio del implementador

- Nombres de las pruebas (en inglés, como el resto) y cómo registra el fake el orden de llamadas.
- El texto del mensaje de `HasOrders()` (en español colombiano, tuteo; p. ej. «El distribuidor ya te hizo pedidos: no se puede
  eliminar. Puedes bloquearlo.»).
- Si `ISupplierLinking.UnlinkAsync` devuelve `bool` o `Task` a secas (el handler no lo usa).
- Si los ayudantes nuevos de la prueba viven en `LinkedWorld` o en la clase de prueba.
- Si el paso 15 se resuelve renombrando y recortando la prueba o cambiando su segunda mitad a `204`.
- Partir los bloques en commits por tarea como prefiera, siempre con RED antes de GREEN y evidencia literal.
