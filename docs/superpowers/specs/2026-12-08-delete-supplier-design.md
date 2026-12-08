# Eliminar un proveedor sin órdenes de compra

Tarjeta: <https://trello.com/c/Gj33BBsP> — `[backend] Eliminar un proveedor sin órdenes de compra`.
Rama: `feature/delete-supplier`. Rebanada 3 de 7.

## 1. Qué y por qué

Hoy un proveedor no se puede eliminar, sólo inactivar (`Modules.Suppliers.Api/SupplierEndpoints.cs`: no hay `MapDelete`). El
owner quiere eliminar los que no tienen movimientos.

Contrato aprobado por el owner (2026-12-07), copiado de la tarjeta:

- Rutas: `DELETE /api/v1/tenants/{tenantId}/suppliers/{supplierId}`, permiso `suppliers.supplier.manage`, sin `If-Match` (el
  proveedor no tiene versión), 204. Borra también sus cuentas bancarias y contactos.
- Campos: `canDelete: boolean` en `SupplierResponse` (detalle); `true` sólo si no tiene órdenes de compra
  (`purchases.purchase_orders.supplier_id`, de cualquier estado) y no está vinculado a un mayorista (`LinkedTenantId` nulo).
- Errores: 409 `suppliers.supplier.in_use` (tiene órdenes de compra) y 409 `suppliers.supplier.linked` (vinculado a un
  mayorista); 404 si no existe.
- Lo que no cambia: inactivar/activar; el resto de rutas de proveedores.

Criterios de aceptación:

1. Un proveedor sin órdenes de compra y sin vínculo se elimina (204) con sus cuentas y contactos.
2. Con una orden de compra (aunque sea borrador o anulada) responde 409 `suppliers.supplier.in_use`; vinculado, 409
   `suppliers.supplier.linked`; nada cambia.
3. `canDelete` coincide con lo que el `DELETE` haría.
4. Queda en la auditoría.

Fuera de esta rebanada: el botón (frontend).

Necesidad: <https://trello.com/c/KQ8sv9Sn>

## 2. Diseño

### Qué hay hoy (verificado en el código)

- `Supplier` (`Modules.Suppliers.Domain/Supplier.cs`) sí tiene `Version` como token de concurrencia
  (`SuppliersDbContext`: `.IsConcurrencyToken()`), pero no viaja en `SupplierResponse` ni se pide en `If-Match`: el contrato
  «sin `If-Match`» se respeta y el token igual protege el `DELETE` (EF pone `version` en el `WHERE` del `DELETE`).
- Cuentas y contactos son colecciones *owned* en tablas propias (`suppliers.supplier_bank_accounts`,
  `suppliers.supplier_contacts`) con FK `ON DELETE CASCADE` a `suppliers.suppliers` (`InitialSuppliers`, líneas 77-108): se
  borran con la fila. No hace falta migración.
- Lo único que guarda un id de proveedor fuera de Suppliers es `purchases.purchase_orders.supplier_id` (índice
  `IX_purchase_orders_tenant_supplier`), **sin FK** entre esquemas. Revisado con búsqueda en `src/`: Catalog (los productos que
  crea Compras no guardan proveedor), Wms (`inbound_documents.supplier_name` es una copia del nombre, no un id), Quotations y
  Wholesale no guardan `supplier_id`. Ningún adaptador de `.claude/rules/sql-entre-modulos.md` lee o escribe
  `suppliers.suppliers` por nombre; los lectores de Bootstrapper (`PurchasesSupplierLookup`, `WmsPurchaseOrderReader`) van por EF
  y toleran un proveedor que no está (`PurchaseOrderComposer.UnknownName`).
- Un borrador de orden de compra se borra de verdad (`DeletePurchaseOrderHandler` → `orders.Remove`): tras borrar su único
  borrador, el proveedor vuelve a poder eliminarse.
- `CreatePurchaseOrderHandler` y `UpdatePurchaseOrderHandler` validan el proveedor en `PurchaseOrderLineBuilder.BuildAsync`
  (`IPurchasesSupplierLookup`, otra conexión) **antes** de la transacción, y luego guardan sin volver a mirarlo. Es la carrera
  de abajo.
- `Supplier.LinkedTenantId` lo escribe sólo `ISupplierLinking` (D-8); `SupplierLinking.EnsureLinkedAsync` paso 2 puede
  vincular un proveedor externo existente por documento (re-invitación).

### Piezas

| Pieza | Capa / módulo | Patrón (nombre del repo) |
| --- | --- | --- |
| `DeleteSupplierCommand(TenantId, SupplierId) : ICommand<bool>` + `DeleteSupplierHandler` | Application / Suppliers | handler con transacción, candado y re-chequeo (`DeleteDistributorHandler`) |
| `SupplierConflicts.InUse()` / `Linked()` → `ResourceConflictException` (409) | Application / Suppliers | helper estático de errores del módulo (`SupplierNotFound`, `WholesaleConflicts`) |
| `SupplierAuditActions.Deleted = "suppliers.supplier.deleted"` | Application / Suppliers | acciones de auditoría del módulo |
| `ISupplierRepository.Remove(Supplier)` | Application (puerto) / Infrastructure | repositorio + unit of work |
| `ISuppliersUnitOfWork.BeginTransactionAsync` + `ISuppliersTransaction`; `LockSupplierReferencesAsync(tenantId, supplierId, ct)` (Exclusive, exige transacción) | Application (puerto) / Infrastructure | copia de `IWholesaleUnitOfWork.BeginTransactionAsync` / `LockCustomerReferencesAsync` |
| Puerto `ISupplierPurchaseOrders.AnyAsync(tenantId, supplierId, ct)` | Application / Suppliers | puerto cruzado implementado en Bootstrapper (`IWholesaleDistributorOrders`) |
| `SupplierPurchaseOrders` (SQL crudo `EXISTS` sobre `purchases.purchase_orders` por la conexión del `SuppliersDbContext`) | Bootstrapper | lector cruzado sobre la conexión del llamador (`WholesaleDistributorOrders`, `PurchasesReceivingModeReader`) |
| `ReferenceLock` (clave, `Exclusive`, `Shared`, `Exists`, `HoldAsync`, `Collect`, `SaveHoldingAsync`) y `SupplierReferenceLock.Protocol` | BuildingBlocks.Infrastructure | el protocolo de clientes, generalizado: `CustomerReferenceLock`/`CustomerReferenceWrites` quedan como fachadas (el borrado `Exclusive`, quien escribe la referencia `Shared` y después `Exists`) |
| `PurchasesUnitOfWork.SaveChangesAsync` toma el compartido + `Exists` por cada proveedor de una orden nueva o con `SupplierId` cambiado (`ReferenceLock.Collect` + `SaveHoldingAsync`) | Infrastructure / Purchases | escritor que sostiene la referencia hasta el commit (`QuotationsUnitOfWork`, `LoansUnitOfWork`) |
| `SupplierResponse.CanDelete` | Application / Suppliers | campo decidido por el backend, con el motivo en el DTO (BFF) |
| `SupplierMapping.ToResponseAsync` calcula `canDelete` (no consulta si está vinculado) | Application / Suppliers | ensamblado del detalle en un solo lugar |
| `MapDelete("/{supplierId:guid}")` → 204 | Api / Suppliers | endpoints del módulo (`PurchaseOrderEndpoints.DeleteOrderAsync`, sin la lectura de `If-Match`) |

### Flujo del `DELETE`

```
authorize(manage) (403) → repository.GetAsync (404 suppliers.supplier.not_found)
if supplier.LinkedTenantId is not null       → 409 suppliers.supplier.linked     // sin consultar nada
if orders.AnyAsync(tenant, supplier)         → 409 suppliers.supplier.in_use     // pre-chequeo, sin escribir
await using tx = unitOfWork.BeginTransactionAsync()
unitOfWork.LockSupplierReferencesAsync(tenant, supplier)                         // Exclusive: espera a las órdenes en vuelo
if orders.AnyAsync(tenant, supplier)         → 409 suppliers.supplier.in_use     // re-chequeo bajo el candado; tx se deshace
repository.Remove(supplier); audit suppliers.supplier.deleted; unitOfWork.SaveChangesAsync; tx.CommitAsync
```

`linked` va antes que `in_use`: es la razón de fondo (aunque no tuviera órdenes, no se podría) y no cuesta consulta. Un
proveedor vinculado y con órdenes responde `linked`. `canDelete` sigue el mismo orden.

### Concurrencia

- **Una orden de compra creándose (o editándose hacia este proveedor) mientras se borra.** Sin FK entre esquemas nada lo
  frena hoy: la orden quedaría apuntando a un proveedor borrado («Sin nombre», imposible de enviar). Se cierra con el mismo
  protocolo que `CustomerReferenceLock`: `PurchasesUnitOfWork` toma `SupplierReferenceLock.Protocol.Shared(tenant, supplier)` **dentro**
  de la transacción del guardado y después, en sentencia aparte, `Exists`; el borrado toma `Exclusive` y después, en sentencia
  aparte, vuelve a contar órdenes. READ COMMITTED (el nivel por defecto). Resultado:
  - el borrado tomó el candado primero: la orden espera, al despertar no ve el proveedor y responde
    `404 suppliers.supplier.not_found` (el mismo código que hoy da un proveedor inexistente) sin guardar nada;
  - la orden tomó el candado primero: el borrado espera, re-cuenta, ve la orden y responde `409 suppliers.supplier.in_use`.
- **Quién toma el compartido:** sólo las órdenes `Added` o con `SupplierId` modificado (un `PUT` con el mismo proveedor no lo
  cambia en el `ChangeTracker`, y esa orden ya está en la tabla). El envío, la confirmación, la recepción, los eventos del
  mayorista (`WholesaleOrderEventsProcessor`) no cambian el proveedor: no lo toman. `CreatePurchaseOrderHandler` ya abre
  transacción; `UpdatePurchaseOrderHandler` no, así que el unit of work abre una si no hay (como
  `ReferenceLock.SaveHoldingAsync`).
- **Sin ciclos de espera.** El borrado toma: candado consultivo del proveedor → fila de `suppliers.suppliers` (y en cascada sus
  cuentas y contactos). El alta toma: fila del contador de números → candado consultivo del proveedor → inserta en
  `purchases.*`. Nadie toma esos recursos en orden inverso.
- **Un `PUT`, activar/inactivar o una vinculación (`SupplierLinking` paso 2) a la vez que el borrado.** Los dos escriben la
  misma fila con `Version` como token: el que confirma segundo pierde con `412 concurrency.conflict`
  (`SuppliersUnitOfWork` ya lo traduce). Si el perdedor es el borrado, no borra nada; si es la vinculación, la aceptación de la
  invitación es idempotente y su reintento crea un proveedor vinculado nuevo (paso 3).
- **Dos `DELETE` a la vez:** el segundo espera el candado y, al despertar, su `DELETE ... WHERE version = n` no encuentra fila:
  `412 concurrency.conflict`. Un tercero que llega después ve 404.

### Datos que se tocan

| Dato | Qué pasa |
| --- | --- |
| `suppliers.suppliers` | la fila se borra |
| `suppliers.supplier_bank_accounts`, `suppliers.supplier_contacts` | se borran en cascada (FK existente) |
| `platform.outbox_messages` | una auditoría `suppliers.supplier.deleted` en la misma transacción (`SuppliersAuditPublisher`) |
| `purchases.purchase_orders` | no hay (es la condición) |

### Sin migración

No hay columna, índice ni FK nueva. Ningún `Up` borra ni pisa datos (no hay `Up`).

### Alternativas descartadas

- **Camino corto: chequear órdenes sólo antes de borrar y aceptar la carrera** (como riesgo residual del spec 2026-12-07).
  Descartado: allá se aceptó porque cerrarlo exigía tocar archivos de otra rama en curso; aquí el patrón del repo
  (`CustomerReferenceLock`) cierra la carrera con poco código, y una orden huérfana no se puede enviar ni reasignar sin tocar la base.
- **FK real de `purchases.purchase_orders.supplier_id` a `suppliers.suppliers` con `RESTRICT`.** Descartado: el repo no pone FK
  entre módulos para referencias de negocio (`supplier_tenant_id`, `price_list_id`, `customer_id` son blandas) y la migración
  tendría que validar filas existentes que pueden no cumplir (un `Up` que fallaría o que obligaría a limpiar datos).
- **Candado de fila (`SELECT … FOR SHARE` / `FOR UPDATE` sobre `suppliers.suppliers`) en vez de consultivo.** Funciona igual,
  pero sería un segundo mecanismo para el mismo problema; el repo ya resolvió «borrado contra referencias» con candado
  consultivo y su documentación (`CustomerReferenceLock`, regla `customers.md`).
- **Contar órdenes con un puerto de Purchases (`IPurchaseOrderRepository`) en su propio contexto.** Descartado: la lectura va en
  la transacción del borrado, después del candado, como `WholesaleDistributorOrders`; y Suppliers no puede ver Purchases
  (`SuppliersLayerTests`).
- **Un método privado en `PurchasesUnitOfWork` y un `SupplierReferenceLock` copiado de `CustomerReferenceLock`.** Fue la primera
  versión de la rama; la revisión la rechazó (atajo: duplicar en vez de parametrizar). El protocolo vive en `ReferenceLock`, sin
  cambiar claves ni SQL de clientes: durante un rollout las réplicas anteriores siguen excluyéndose.
- **Meter la regla en el dominio (`Supplier.EnsureDeletable`).** Descartado: los dos rechazos son 409 por contrato y un
  `SuppliersDomainException` sale 422; el dato de órdenes es de otro módulo.
- **Inactivar en vez de borrar (borrado lógico).** Descartado: el contrato pide 204 con las cuentas y contactos borrados.

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
| --- | --- |
| `DeleteSupplierHandler` (pre-chequeo, transacción, candado, re-chequeo, `Remove`, auditoría) | `src/Modules/Wholesale/Modules.Wholesale.Application/DeleteDistributor.cs` |
| `SupplierConflicts` | `src/Modules/Suppliers/Modules.Suppliers.Application/SupplierNotFound.cs` (forma) y `src/Modules/Wholesale/Modules.Wholesale.Application/WholesaleConflicts.cs` (409) |
| `BeginTransactionAsync` / `ISuppliersTransaction` / `LockSupplierReferencesAsync` | `src/Modules/Wholesale/Modules.Wholesale.Infrastructure/Persistence/WholesaleUnitOfWork.cs` y `IWholesaleUnitOfWork`/`IWholesaleTransaction` en `src/Modules/Wholesale/Modules.Wholesale.Application/Ports.cs` |
| `ISupplierPurchaseOrders` + `SupplierPurchaseOrders` | `src/Bootstrapper/WholesaleDistributorOrders.cs` e `IWholesaleDistributorOrders` (mismo `Ports.cs`) |
| `ReferenceLock` y `SupplierReferenceLock` | `src/BuildingBlocks/BuildingBlocks.Infrastructure/CustomerReferenceLock.cs` y `CustomerReferenceWrites.cs` (de donde salió el protocolo) |
| Compartido + `Exists` en el guardado de Purchases | `src/BuildingBlocks/BuildingBlocks.Infrastructure/CustomerReferenceWrites.cs` (`HoldAsync`, `SaveHoldingAsync`) llamado desde `src/Modules/Loans/Modules.Loans.Infrastructure/Persistence/LoansUnitOfWork.cs` |
| `ISupplierRepository.Remove` | `IPurchaseOrderRepository.Remove` (`src/Modules/Purchases/Modules.Purchases.Application/Ports.cs`) |
| `MapDelete` 204 | `src/Modules/Purchases/Modules.Purchases.Api/PurchaseOrderEndpoints.cs` (`DeleteOrderAsync`, sin `PurchasesIfMatch`) |
| `canDelete` en el detalle | `SupplierMapping.ResolveRelationshipStatusAsync` (dato cruzado resuelto al ensamblar, sin consultar si no aplica) |
| Pruebas unitarias del handler con fakes privados | `tests/Modules/Suppliers/Modules.Suppliers.UnitTests/SupplierRegionHandlerTests.cs` |
| Integración de Suppliers (estado en tablas, auditoría en el outbox) | `tests/Modules/Suppliers/Modules.Suppliers.IntegrationTests/SupplierActivationApiTests.cs` (`AuditCountAsync`) |
| Integración con órdenes reales | `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/DeleteAcceptedDistributorApiTests.cs` sobre `PurchasesApiHarness.NewScenarioAsync` |
| Carrera esperando por `pg_locks` (sin esperas fijas) | `tests/Modules/Pos/Modules.Pos.IntegrationTests/PosSaleApiTests.cs` (`ARetryWhileTheFirstSendIsInFlightWaitsForItAndLeavesOneSale`, consulta de `pg_locks` con `objsubid = 1` y `WaitUntilAsync`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: BFF (el motivo de `canDelete` va en el DTO); aislamiento de tenant (403 antes de 404, todo método
  de repositorio recibe `tenantId`); mapeo central en `src/Api/ApiExceptionHandler.cs` (nada de status a mano); auditoría en la
  misma transacción; traducir errores de base en Infrastructure.
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar; el `Up` nunca borra datos (aquí no hay migración);
  commits con `Session:`/`Co-Authored-By:`.
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición, nunca con `Set-Content`; rutas absolutas del worktree.
- `.claude/rules/customers.md`: protocolo de `CustomerReferenceLock` (Exclusive/Shared, «primero el candado y después leer», en
  sentencias aparte, sólo en READ COMMITTED). `SupplierReferenceLock` lo reutiliza (`ReferenceLock`).
- `.claude/rules/mayorista-compras.md`: `Supplier.LinkedTenantId` lo escribe sólo `ISupplierLinking` (D-8); por eso un vinculado
  no se borra (409 `linked`) en vez de desvincularlo aquí.
- `.claude/rules/sql-entre-modulos.md`: un adaptador que lee columnas de otro módulo por nombre se documenta ahí y lo amarra una
  prueba contra el esquema migrado.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre mientras se itera; el gate lo corre la sesión que
  cierra la rama.
- `tests/ArchitectureTests/ArchitectureTests/SuppliersLayerTests.cs` y `PurchasesLayerTests.cs`: Application no referencia EF
  Core ni Npgsql; Suppliers no referencia Purchases (el cruce va por Bootstrapper).
- `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.29.0/docs/atajos.md`: el camino largo salvo atajo aprobado.

## 5. Archivos

Producción:

- `src/BuildingBlocks/BuildingBlocks.Infrastructure/ReferenceLock.cs` (nuevo) — el protocolo, parametrizado por nombre, prefijo de clave y consulta de existencia.
- `src/BuildingBlocks/BuildingBlocks.Infrastructure/SupplierReferenceLock.cs` (nuevo) — la instancia del proveedor: clave `suppliers.supplier-reference:{tenant:N}:{supplier:N}`, `Exists` sobre `suppliers.suppliers`.
- `src/BuildingBlocks/BuildingBlocks.Infrastructure/CustomerReferenceLock.cs`, `CustomerReferenceWrites.cs` — fachadas sobre `ReferenceLock`, misma API pública y mismo comportamiento.
- `src/Modules/Purchases/Modules.Purchases.Application/Modules.Purchases.Application.csproj` — `InternalsVisibleTo` a Infrastructure, para reutilizar `PurchasesConflicts.SupplierNotFound`.
- `src/Modules/Suppliers/Modules.Suppliers.Application/DeleteSupplier.cs` (nuevo) — comando y handler del flujo de § 2.
- `src/Modules/Suppliers/Modules.Suppliers.Application/SupplierConflicts.cs` (nuevo) — `InUse()` y `Linked()`.
- `src/Modules/Suppliers/Modules.Suppliers.Application/ISupplierPurchaseOrders.cs` (nuevo) — el puerto, con la doc «cualquier estado».
- `src/Modules/Suppliers/Modules.Suppliers.Application/SupplierAuditActions.cs` — `Deleted`.
- `src/Modules/Suppliers/Modules.Suppliers.Application/ISupplierRepository.cs` — `Remove(Supplier)`.
- `src/Modules/Suppliers/Modules.Suppliers.Application/ISuppliersUnitOfWork.cs` — `BeginTransactionAsync`, `LockSupplierReferencesAsync`, `ISuppliersTransaction`.
- `src/Modules/Suppliers/Modules.Suppliers.Application/SuppliersDtos.cs` — `bool CanDelete` en `SupplierResponse` y su motivo en la doc.
- `src/Modules/Suppliers/Modules.Suppliers.Application/SupplierMapping.cs` — `ToResponse(..., bool canDelete, ...)` y `ToResponseAsync(..., ISupplierPurchaseOrders, ...)`.
- `src/Modules/Suppliers/Modules.Suppliers.Application/GetSupplier.cs`, `CreateSupplier.cs`, `UpdateSupplier.cs`, `ActivateSupplier.cs`, `DeactivateSupplier.cs` — inyectan `ISupplierPurchaseOrders` y lo pasan a `ToResponseAsync`.
- `src/Modules/Suppliers/Modules.Suppliers.Infrastructure/Persistence/SupplierRepository.cs` — `Remove`.
- `src/Modules/Suppliers/Modules.Suppliers.Infrastructure/Persistence/SuppliersUnitOfWork.cs` — transacción y candado exclusivo.
- `src/Modules/Suppliers/Modules.Suppliers.Api/SupplierEndpoints.cs` — `MapDelete`, 204, `Produces` 403/404/409.
- `src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchasesUnitOfWork.cs` — `SaveChangesAsync` sostiene la referencia al proveedor (compartido + `Exists`) y responde `404 suppliers.supplier.not_found` si ya no está.
- `src/Bootstrapper/SupplierPurchaseOrders.cs` (nuevo) — SQL crudo `EXISTS` sobre `purchases.purchase_orders (tenant_id, supplier_id)`.
- `src/Bootstrapper/QepServiceCollectionExtensions.cs` — `services.AddScoped<ISupplierPurchaseOrders, SupplierPurchaseOrders>()` junto a `ISupplierRelationshipLookup` (línea ~3222).

Pruebas:

- `tests/Modules/Suppliers/Modules.Suppliers.UnitTests/DeleteSupplierHandlerTests.cs` (nuevo) — el handler con fakes privados (repositorio, unit of work con registro de llamadas, puerto de órdenes, auditoría).
- `tests/Modules/Suppliers/Modules.Suppliers.UnitTests/SupplierCanDeleteTests.cs` (nuevo) — `canDelete` del detalle por `GetSupplierHandler`.
- `tests/Modules/Suppliers/Modules.Suppliers.UnitTests/SupplierRegionHandlerTests.cs`, `LinkedRelationshipStatusTests.cs`, `SupplierLinkingTests.cs`, `ExportSuppliersHandlerTests.cs` — sólo para compilar: fakes con los miembros nuevos de `ISupplierRepository`/`ISuppliersUnitOfWork` y el puerto nuevo en los constructores.
- `tests/Modules/Suppliers/Modules.Suppliers.IntegrationTests/SupplierDeleteApiTests.cs` (nuevo) — 204 con cuentas y contactos, auditoría, 404, 409 `linked`, 403 sin `manage`.
- `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/DeleteSupplierApiTests.cs` (nuevo) — 409 `in_use` con órdenes reales en varios estados, `canDelete`, el borrador borrado libera, y las dos carreras con `pg_locks`.

Documentación:

- `README.md` — fila de `/api/v1/tenants/{tenantId}/suppliers` (línea ~1542): `DELETE` por proveedor (204, sin `If-Match`),
  `canDelete` en el detalle, errores `suppliers.supplier.in_use` y `.linked` (409), `manage` también para `DELETE`. En la fila de
  `purchases/orders`: un `POST`/`PUT` que choca con el borrado del proveedor da `404 suppliers.supplier.not_found`.
- `.claude/rules/mayorista-compras.md` — entrada nueva: el borrado de un proveedor y `SupplierReferenceLock` (quién toma qué; una
  ruta nueva que escriba `purchase_orders.supplier_id` lo toma en `PurchasesUnitOfWork`; una tabla nueva que guarde un id de
  proveedor entra en `SupplierPurchaseOrders`).
- `.claude/rules/sql-entre-modulos.md` — `SupplierPurchaseOrders` lee `purchases.purchase_orders (tenant_id, supplier_id)` y
  `SupplierReferenceLock.Protocol.Exists` lee `suppliers.suppliers (tenant_id, id)` por nombre; los amarran `DeleteSupplierApiTests` y
  `SupplierDeleteApiTests`.
- `docs/estado.md` **no** se toca en la rama.

## 6. Pasos

Comandos: `dotnet test tests/Modules/Suppliers/Modules.Suppliers.UnitTests --filter "FullyQualifiedName~<Prueba>"` y lo mismo
con los proyectos de integración. El RED de un fallo de compilación se evidencia con la salida del build.

### Bloque A — Suppliers Application y Api (unitarias, sin base)

1. **RED** `DeleteSupplierHandlerTests.DeleteASupplierWithoutOrdersRemovesItInOneTransactionAndAudits`: proveedor externo, fake de
   órdenes en `false`. Afirma el registro `AnyOrders → Begin → LockSupplierReferences(tenant, supplierId) → AnyOrders → Save →
   Commit`, que el repositorio ya no lo tiene, que hubo una auditoría `suppliers.supplier.deleted` con `(tenant, actor,
   supplierId, "success")` y que devuelve `true`. **GREEN**: `DeleteSupplierCommand`, `DeleteSupplierHandler`,
   `SupplierAuditActions.Deleted`, `ISupplierRepository.Remove`, `ISuppliersUnitOfWork.BeginTransactionAsync(CancellationToken)
   : Task<ISuppliersTransaction>`, `LockSupplierReferencesAsync(Guid tenantId, Guid supplierId, CancellationToken) : Task`,
   `ISupplierPurchaseOrders.AnyAsync(Guid tenantId, Guid supplierId, CancellationToken) : Task<bool>`. Ajusta los fakes de las
   cuatro pruebas existentes para que compilen. (Criterios 1 y 4.)
2. **RED** `DeleteASupplierWithOrdersIs409InUseAndWritesNothing`: fake en `true` → `ResourceConflictException` con código
   `suppliers.supplier.in_use`; sin `Begin`, `Lock`, `Save` ni auditoría; el proveedor sigue. **GREEN**: `SupplierConflicts.InUse()`
   y el pre-chequeo. (Criterio 2.)
3. **RED** `DeleteWhenAnOrderAppearsUnderTheLockIs409InUseAndRollsBack`: el fake responde `false` y después `true` → 409 `in_use`;
   hubo `Lock`; no hubo `Save` ni `Commit`; la transacción se dispuso; sin auditoría. **GREEN**: re-chequeo bajo el candado.
   (Criterio 2, carrera.)
4. **RED** `DeleteALinkedSupplierIs409LinkedWithoutAskingForOrders`: un `Supplier.CreateLinked(...)` → 409
   `suppliers.supplier.linked`; el fake de órdenes no se llamó; nada escrito. Repite con el fake en `true` (vinculado y con
   órdenes → `linked`). **GREEN**: `SupplierConflicts.Linked()` y la guarda antes del pre-chequeo. (Criterio 2.)
5. **RED** `DeleteAnUnknownSupplierIs404` (404 `suppliers.supplier.not_found`, nada consultado) y
   `DeleteWithoutManageIs403BeforeLoading` (`RequestForbiddenException` de `SuppliersAuthorization`).
   **GREEN**: autorización y carga al inicio, con `SupplierNotFound.For`.
6. **RED** `SupplierCanDeleteTests.DetailSaysCanDeleteOnlyWhenTheDeleteWouldPass`: por `GetSupplierHandler`, externo sin
   órdenes → `CanDelete = true`; externo con órdenes → `false`; vinculado sin órdenes → `false` y el fake de órdenes no se llamó.
   **GREEN**: `bool CanDelete` en `SupplierResponse` (doc: «lo decide el backend porque la pantalla no ve las órdenes de compra;
   coincide con el `DELETE`»), `SupplierMapping.ToResponse(..., canDelete)` y `ToResponseAsync(..., ISupplierPurchaseOrders
   purchaseOrders, ...)`; los cinco handlers que devuelven el detalle lo inyectan. (Criterio 3.)
7. **Api** (sin RED propio; lo prueba el bloque B): `group.MapDelete("/{supplierId:guid}", DeleteSupplierAsync)` con
   `RequireAuthorization(SuppliersPermissions.Manage)`, `Produces(204)`, `ProducesProblem` 403/404/409/412; el método despacha
   `DeleteSupplierCommand` y devuelve `Results.NoContent()`.

Cierre del bloque A: `Modules.Suppliers.UnitTests` completo y `SuppliersLayerTests` en verde.

### Bloque B — Infrastructure, Bootstrapper e integración de Suppliers

8. **GREEN de infraestructura** (compila contra los puertos del bloque A; lo prueban los pasos 9 a 11):
   `SupplierReferenceLock` en BuildingBlocks.Infrastructure; `SupplierRepository.Remove` (`dbContext.Suppliers.Remove`);
   `SuppliersUnitOfWork.BeginTransactionAsync` (copia de `WholesaleUnitOfWork`) y `LockSupplierReferencesAsync`
   (`CurrentTransaction` obligatoria + `ExecuteSqlAsync(SupplierReferenceLock.Protocol.Exclusive(...))`);
   `src/Bootstrapper/SupplierPurchaseOrders.cs` con
   `SELECT EXISTS (SELECT 1 FROM purchases.purchase_orders WHERE tenant_id = {t} AND supplier_id = {s}) AS "Value"` sobre
   `SuppliersDbContext.Database.SqlQuery<bool>`; registro en `QepServiceCollectionExtensions`.
9. **RED** `SupplierDeleteApiTests.ASupplierWithoutOrdersIsDeletedWithItsAccountsAndContacts`: crea un proveedor con dos cuentas y
   un contacto; el detalle trae `canDelete: true`; `DELETE` → 204; `GET` → 404; `count(*)` en `suppliers.suppliers`,
   `supplier_bank_accounts` y `supplier_contacts` para ese id = 0; una auditoría `suppliers.supplier.deleted` en el outbox
   (`AuditCountAsync`). El RED es el 405 previo al paso 7/8. (Criterios 1, 3 y 4.)
10. **RED** `ALinkedSupplierIs409LinkedAndNothingChanges` (con `SeedLinkedSupplierAsync` de `LinkedSupplierApiTests`, movido a la
    clase o copiado como ayudante privado): detalle `canDelete: false`; `DELETE` → 409 `suppliers.supplier.linked`; la fila sigue
    con `linked_tenant_id` y sus cuentas; sin auditoría `deleted`. (Criterios 2 y 3.)
11. **RED** `DeleteIs404ForAnUnknownSupplierAnd403WithoutManage`: id inventado → 404 `suppliers.supplier.not_found`; con
    `CreateReader` → 403. (Contrato.)

### Bloque C — Purchases: candado del escritor e integración con órdenes reales

12. **RED** `DeleteSupplierApiTests.ASupplierWithADraftOrACancelledOrderIs409InUseAndNothingChanges` (sobre
    `PurchasesApiHarness.NewScenarioAsync`): crea un borrador → detalle del proveedor `canDelete: false`, `DELETE` → 409
    `suppliers.supplier.in_use`, el proveedor sigue; envía y cancela otra orden de un segundo proveedor (`TransitionAsync(...,
    "send")`, `"cancel"`) → mismo 409 para ese proveedor. Corre `SupplierPurchaseOrders` real contra el esquema migrado.
    (Criterios 2 y 3.)
13. **RED** `DeletingTheOnlyDraftFreesTheSupplier`: borrador → `DELETE` de la orden (con `If-Match`) → detalle `canDelete: true`
    → `DELETE` del proveedor → 204. (Criterios 1 y 3.)
14. **RED** `AnOrderCreatedWhileTheDeleteHoldsTheLockSeesTheSupplierGone`: la prueba abre su conexión, `BEGIN`, toma
    `SupplierReferenceLock.Protocol.Exclusive` y borra el proveedor con SQL (simula el borrado en vuelo); lanza el `POST` de la orden sin
    esperar; espera por `pg_locks` (consultivo, `objsubid = 1`, `NOT granted`, la clave del proveedor) a que el `POST` esté
    esperando; `COMMIT`; el `POST` responde 404 `suppliers.supplier.not_found` y `purchases.purchase_orders` no tiene filas de
    ese proveedor. Hoy es RED: el `POST` no espera nada y crea la orden (201). **GREEN**: `PurchasesUnitOfWork.SaveChangesAsync`
    recoge del `ChangeTracker` las `PurchaseOrder` `Added` o con `SupplierId` modificado (distintas, ordenadas por tenant y
    proveedor), abre transacción si no hay (como `ReferenceLock.SaveHoldingAsync`, exigiendo READ COMMITTED) y por cada
    una ejecuta `SupplierReferenceLock.Protocol.Shared` y después, en sentencia aparte, `Exists`; si no existe lanza
    `ResourceNotFoundException("suppliers.supplier.not_found", ...)` sin guardar.
15. **RED** `ADeleteThatWaitsForAnOrderInFlightSeesItAndIs409`: con un borrador `X` de otro proveedor, la prueba abre su
    conexión, `BEGIN`, toma `SupplierReferenceLock.Protocol.Shared` del proveedor objetivo y hace `UPDATE purchases.purchase_orders SET
    supplier_id = <objetivo> WHERE id = X` (simula una orden en vuelo); lanza el `DELETE` del proveedor; espera por `pg_locks` a
    que esté esperando; `COMMIT`; el `DELETE` responde 409 `suppliers.supplier.in_use` y el proveedor sigue. Es la prueba del
    re-chequeo con el adaptador y el candado reales (pasa desde el bloque B; si se escribe antes del paso 8, su RED es el 405).
16. **RED** `EditingADraftTowardsADeletedSupplierIs404`: dos proveedores, borrador del primero, se borra el segundo; `PUT` del
    borrador con el segundo → 404 `suppliers.supplier.not_found` (lo da hoy `PurchaseOrderLineBuilder`); el borrador conserva el
    primero. Prueba de no regresión del camino del `PUT` por el unit of work nuevo (el `PUT` no tenía transacción).
17. Documentación (§ 5): `README.md`, `.claude/rules/mayorista-compras.md`, `.claude/rules/sql-entre-modulos.md`. Commit `docs:`
    aparte.

Cierre del bloque C: `DeleteSupplierApiTests` y `SupplierDeleteApiTests` filtradas por nombre y una vez cada clase completa;
`PurchaseOrderWriteApiTests` una vez completa (el unit of work cambió para todas las altas y ediciones); `SuppliersLayerTests` y
`PurchasesLayerTests` sin tocarlas.

## 7. Atajos prohibidos

- Borrar con un `DELETE` crudo en SQL, o borrar cuentas y contactos a mano: la cascada existente y `repository.Remove` lo hacen.
- Contar las órdenes sólo antes de la transacción, leerlas antes del candado o en la misma sentencia que el candado.
- Filtrar las órdenes por estado (excluir anuladas o recibidas): cuentan todas.
- Dejar sin el candado compartido el guardado de una orden nueva, o tomarlo fuera de la transacción del guardado (sin
  transacción se suelta al terminar su sentencia y no protege nada); tomarlo y no mirar `Exists` después.
- Agregar una FK entre esquemas o una migración para cerrar la carrera.
- Desvincular un proveedor vinculado para poder borrarlo, o escribir `linked_tenant_id` desde aquí (D-8).
- Pedir `If-Match` o exponer `version` en `SupplierResponse`: el contrato dice sin `If-Match`.
- Armar el 409 a mano en el handler o el endpoint: sale de `SupplierConflicts` y lo mapea `ApiExceptionHandler`.
- Calcular `canDelete` en el frontend o dejarlo fijo; o calcularlo con una regla distinta a la del `DELETE`.
- Referenciar Purchases desde `Modules.Suppliers.*`, o tocar `ArchitectureTests` para que pase.
- Copiar el protocolo de `ReferenceLock` en Purchases o en otra clase de BuildingBlocks: se declara la instancia y se reutiliza.
- Esperas fijas (`Task.Delay`) en las pruebas de carrera: se espera por `pg_locks`.

## 8. Lo que queda al criterio del implementador

- Nombres de las pruebas (en inglés, como el resto) y cómo registra el fake el orden de llamadas.
- Los mensajes de `SupplierConflicts` (en español colombiano, tuteo; p. ej. «El proveedor tiene órdenes de compra: no se puede
  eliminar. Puedes inactivarlo.» y «El proveedor está vinculado a un mayorista: no se puede eliminar.»).
- La posición de `CanDelete` en el record `SupplierResponse` (sin valor por defecto, para que ningún constructor lo olvide).
- Si el ayudante de `SeedLinkedSupplierAsync` se mueve al harness de Suppliers o se repite como ayudante privado.
- Si `CreateSupplierHandler` consulta órdenes para `canDelete` (siempre `false` en un alta) o pasa `true` sin consultar, siempre
  que pase por `ToResponseAsync` como los demás.
- Cómo arma la prueba la clave numérica de `pg_locks` (con `hashtextextended` en SQL, como el ayudante de Pos).
- Partir los bloques en commits por tarea, siempre con RED antes de GREEN y evidencia literal.
