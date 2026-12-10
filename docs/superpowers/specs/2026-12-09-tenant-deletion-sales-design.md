# Eliminar una empresa con ventas y catálogo (rebanada 2 de 5): diseño

Tarjeta: [backend] Eliminar empresa: ventas y catálogo · Rama: `feature/tenant-deletion-sales` · Base: rebanada 1,
[`2026-12-08-tenant-deletion-core-design.md`](2026-12-08-tenant-deletion-core-design.md) (mergeada en `develop`, `87a871c93`)

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> [backend] Eliminar empresa: ventas y catálogo. Rebanada 2 de 5.
>
> Qué: que se pueda eliminar una empresa con ventas: purgadores de Catalog, Pricing, Customers, Quotations, Pos, Pipeline,
> Companies, Suppliers, Purchases, Wholesale, Store, Siigo y Coordinadora, con sus archivos y sus conteos.

Prototipo: no aplica (backend).
Necesidad: https://trello.com/c/eGkNd96U

**Contrato aprobado por el owner (2026-12-08), copiado:** rutas, campos y errores los de la rebanada 1; aquí se llenan
`invoices`, `orders`, `payments`, `customers`, `products`, `quotations`. Lo que no cambia: los pedidos y órdenes de la otra
empresa vinculada (mayorista o compras) se conservan, sólo sin el vínculo; las cuentas de compradores no se tocan; los
comprobantes públicos de pago (`payment-proofs/`) se borran por la clave guardada.

**Criterios de aceptación (copiados):**

1. Se elimina una empresa con cotizaciones, pedidos, ventas POS y facturas, con sus archivos.
2. La otra empresa vinculada conserva sus pedidos y órdenes y sus pantallas siguen respondiendo.
3. La vista previa trae los conteos reales de estos módulos.
4. Esos módulos dejan de responder `deletion_unsupported_data`.

Fuera: mensajería y automatización (3), nómina/RRHH/WMS (4), baja en proveedores (5). Regla dura: ninguna migración borra
datos en su `Up` (esta rebanada no trae migraciones, §2.9).

## 2. Diseño

### 2.1 Términos (de `docs/glosario.md`, sin términos nuevos)

- **Empresa** (`Tenant`): Espacio de trabajo con sus propios datos y usuarios.
- **Eliminación de empresa** (`TenantDeletion`): Borrado irreversible de una **Empresa**, distinto de inactivarla.

En el texto, «purgador» es una implementación de `ITenantDataPurger` (como en la rebanada 1), «la eliminada» es la empresa que
se borra (`X`) y «la otra» es la empresa vinculada que se conserva. «Mayorista» es el tenant dueño de `wholesale.distributors`
(`W`); «distribuidor» es el tenant de `distributor_tenant_id` (`D`).

### 2.2 Piezas, capa y patrón

| Pieza | Capa / módulo | Patrón del repo |
| --- | --- | --- |
| `ITenantDataPurger.Stage` + `TenantDataPurgeStage` (`Default = 0`, `AfterReferrers = 1`) | `BuildingBlocks.Application` (puerto ya existente) | Mismo puerto de la rebanada 1; el orden por FK entre módulos se declara en el purgador (§2.4) |
| `TenantDeletionProcessor`: corre los purgadores ordenados por `Stage` (orden estable) | `Modules.Tenancy.Application` | Orquestador ya existente |
| `CatalogTenantDataPurger` (también cubre «Pricing», §2.10 D3) | `Modules.Catalog.Infrastructure/Persistence` | Purgador SQL por `tenant_id`, idempotente, como `QuotationsTenantDataPurger` |
| `CustomersTenantDataPurger` | `Modules.Customers.Infrastructure/Persistence` | Ídem |
| `CompaniesTenantDataPurger` (`Stage = AfterReferrers`) | `Modules.Companies.Infrastructure/Persistence` | Ídem |
| `PosTenantDataPurger` | `Modules.Pos.Infrastructure/Persistence` | Ídem |
| `PipelineTenantDataPurger` | `Modules.Pipeline.Infrastructure/Persistence` | Ídem |
| `QuotationsTenantDataPurger` (ya existe, se amplía) | `Modules.Quotations.Infrastructure/Persistence` | Ídem + R2 por puertos de Quotations (§2.7) |
| `WholesaleBuyerRelease` | `Modules.Quotations.Application` | Escritura del sistema sobre el agregado, como `SupplierLinking.UnlinkAsync` (repositorio + dominio + auditoría por outbox + `SaveChangesAsync`) |
| `Order.ReleaseWholesaleBuyer(now)`, `Order.HasWholesaleBuyer` | `Modules.Quotations.Domain` | Transición del agregado con `Version++`, como `Supplier.Unlink` |
| `IOrderRepository.ListByWholesaleBuyerAsync` | puerto en `Modules.Quotations.Application`, impl. en `OrderRepository` | Lectura del sistema entre tenants (ver §2.5) |
| `IQuotationPdfStorage.DeleteAsync(storageKey)` | puerto en `Modules.Quotations.Application`, adaptador `QuotationPdfStorage` (Bootstrapper) | Puerto de Quotations que encapsula Storage, como `IPaymentProofPublisher.DeleteAsync` |
| `SiigoTenantDataPurger` | `Modules.Siigo.Infrastructure/Persistence` | Purgador SQL |
| `CoordinadoraTenantDataPurger` | `Modules.Coordinadora.Infrastructure/Persistence` | Purgador SQL |
| `IntegrationsTenantDataPurger` (sólo conexiones `siigo` y `coordinadora`, §2.10 D1) | `Modules.Integrations.Infrastructure/Persistence` | Purgador SQL |
| `StoreTenantDataPurger` | `Modules.Store.Infrastructure/Persistence` | Purgador SQL |
| `PurchasesTenantDataPurger` | `Modules.Purchases.Infrastructure/Persistence` | Purgador SQL + `PurchaseOrderSupplierRelease` |
| `PurchaseOrderSupplierRelease`, `PurchaseOrder.ReleaseSupplierTenant(now)`, `IPurchaseOrderRepository.ListBySupplierTenantAsync` | `Modules.Purchases.Application` / `.Domain` | Ídem `WholesaleBuyerRelease` |
| `SuppliersTenantDataPurger` | `Modules.Suppliers.Infrastructure/Persistence` | Purgador SQL; desvincula por `ISupplierLinking.UnlinkAsync` (regla de `mayorista-compras`) |
| `ISupplierRepository.ListTenantsLinkedToAsync(linkedTenantId)` | `Modules.Suppliers.Application` / `SupplierRepository` | Lectura del sistema entre tenants |
| `WholesaleTenantDataPurger` | `Modules.Wholesale.Infrastructure/Persistence` | Purgador SQL + `DistributorTenantRelease` |
| `DistributorTenantRelease`, `Distributor.ReleaseDistributorTenant(now)`, `DistributorInvitation.ReleaseReservedTenant()`, `IDistributorRepository.ListByLinkedTenantAsync` | `Modules.Wholesale.Application` / `.Domain` | Ídem `WholesaleBuyerRelease` |
| Publicación de eventos mayoristas sólo con vínculo | `ApproveWholesaleOrder.cs`, `CancelOrder.cs` | Guarda en el handler (`order.HasWholesaleBuyer`) |
| `TenantDeletionPendingData` | `src/Bootstrapper` | Sale lo cubierto; suma una condición parcial para `integrations.connections` (§2.10 D1); el conteo queda sólo con `payrollPeriods` y `conversations` |

Cada purgador nuevo se registra `services.AddScoped<ITenantDataPurger, …>()` en el `*InfrastructureExtensions.cs` de su módulo,
igual que los de la rebanada 1. Ninguno toma candados de referencia (`CustomerReferenceLock`, `SupplierReferenceLock`): la empresa
está `Suspended` y la eliminación es lo único que escribe en ella.

### 2.3 Qué borra cada purgador (verificado en las `*DbContextModelSnapshot.cs`, las migraciones y `TenantDeletionPendingData`)

Las tablas son exactamente las que hoy declara `TenantDeletionPendingData` para estos módulos; cada tarea las saca de la lista
pendiente y las pone en `Tables` de su purgador en el mismo commit (si no, `TenantDeletionCoverageTests` falla por duplicada o por
faltante).

| Purgador | `Tables` (columna `tenant_id` salvo que se diga) | Orden de borrado dentro del módulo (por FK) |
| --- | --- | --- |
| Catalog | `catalog.channel_price_lists`, `option_definitions`, `option_library_provisions`, `price_list_overrides`, `price_lists`, `product_categories`, `product_price_changes`, `product_price_scales`, `product_variants`, `products`, `tax_rates` | `channel_price_lists` (RESTRICT a `price_lists`) → `products` (cascada a variantes, galería, escalas, cambios de precio, overrides) → `price_lists` → `UPDATE product_categories SET parent_id = NULL` y después `DELETE product_categories` (FK propia RESTRICT, se comprueba por fila) → `tax_rates` → `option_definitions` (cascada a `option_values`) → `option_library_provisions` |
| Customers | `customers.client_classifications`, `cuc_counters`, `customer_billing_profile_tax_rates`, `customer_notes`, `customer_tags`, `customer_tax_rates`, `customer_withholding_agent_cities`, `customers`, `data_consents`, `tags` | `customers` (cascada a direcciones, perfiles de facturación, notas, etiquetas; `company_id` propio es `SET NULL`) → `tags`, `client_classifications` (FK compuesta sin acción, se comprueba al final de la sentencia) → el resto |
| Companies (`Stage = AfterReferrers`) | `companies.companies`, `company_withholding_tax_rates` | `companies` (cascada a sus tablas propias) |
| Pos | `pos.cash_sessions`, `sale_number_counters`, `sales` | `sales` (cascada a `sale_lines`, `sale_payments`) → `cash_sessions` (RESTRICT desde `sales`) → `sale_number_counters` |
| Pipeline | `pipeline.deal_orders`, `deal_quotations`, `deal_stage_history`, `deals`, `pipelines`, `reasons`, `triage_decisions` | `deal_*`, `triage_decisions` → `deals` (RESTRICT a `stages`) → `pipelines` (cascada a `stages`) → `reasons` |
| Quotations | las dos de la rebanada 1 más `quotations.carrier_names`, `carriers`, `document_numbering_formats`, `export_jobs`, `order_number_counters`, `orders`, `orders_export_layouts`, `pdf_payment_account`, `pdf_sections`, `quotation_number_counters`, `quotation_pdfs`, `quotations`, `tenant_whatsapp_channels`, y `quotations.orders.buyer_tenant_id` | R2 primero (§2.7) → `orders` (cascada a ítems, partes, historial, comprobantes) → `quotations` (RESTRICT desde `orders`; cascada a ítems, partes, historial, `quotation_pdfs`) → el resto. Antes de todo, la desvinculación de §2.5 |
| Siigo | `siigo.call_failures`, `invoice_batch_items`, `invoice_batches`, `invoices`, `payment_links`, `seller_links`, `settings`, `tax_links`, `variant_links`, `withholding_links` | `invoice_batches` (cascada a ítems) → `settings` (cascada a los `*_links`) → `invoices`, `call_failures` |
| Coordinadora | `coordinadora.settings`, `shipments` | `shipments` → `settings` (el rótulo vive en `shipments.label_pdf`, se va con la fila) |
| Integrations | `integrations.connections`, `connection_routes` | sólo `provider_key IN ('siigo','coordinadora')`: `connections` (cascada a `connection_secrets` y `connection_routes`) |
| Store | `store.order_consents`, `store_currencies`, `store_domains`, `stores` | hijos → `stores` |
| Purchases | `purchases.order_number_counters`, `purchase_orders`, `settings`, y `purchases.purchase_orders.supplier_tenant_id` | desvinculación de §2.5 → `purchase_orders` (cascada a líneas e historial) → el resto |
| Suppliers | `suppliers.suppliers`, y `suppliers.suppliers.linked_tenant_id` | desvinculación de §2.5 → `suppliers` (cascada a contactos y cuentas) |
| Wholesale | `wholesale.distributors`, `price_lists`, `wholesale.distributors.distributor_tenant_id`, `wholesale.distributor_invitations.reserved_tenant_id` | desvinculación de §2.5 → `distributors` (cascada a `distributor_invitations`) → `price_lists` |

Siguen pendientes (no están en la tarjeta): todo `shopify.*` e `integrations.shopify_installs.initiated_tenant_id` (§2.10 D4),
`geography.*`, `scheduling.*`, `support.*` y las rebanadas 3 y 4.

`PurgeAsync` devuelve la suma de filas borradas y desvinculadas. Es idempotente: en un reintento todo da 0.

### 2.4 Orden entre módulos (FK que cruzan esquemas)

Las únicas FK entre esquemas de negocio (leídas de las migraciones con `principalSchema` distinto del propio) apuntan a
`companies.companies`: `pos.cash_sessions.company_id` (RESTRICT, rebanada 2), y `hr.sites`, `hr.employment_contracts`,
`payroll.company_settings`, `payroll.periods`, `payroll.vacations`, `payroll.absences`, `support.form_versions` (pendientes: si
tienen filas la eliminación ya está bloqueada). Las de `geography` apuntan a tablas globales.

Hoy el procesador corre los purgadores en el orden de registro, y `AddCompaniesInfrastructure` se registra antes que
`AddPosInfrastructure` (`QepServiceCollectionExtensions`, líneas 2626 y 2652): Companies borraría primero y la FK de Pos lo
rechazaría (`23001`) en cada intento hasta `Failed`. Por eso `ITenantDataPurger` suma `int Stage { get; }` (miembro obligatorio,
no método por defecto, para que cada purgador lo declare), con las constantes de `TenantDataPurgeStage`: `Default = 0` para todos y
`AfterReferrers = 1` para Companies. `TenantDeletionProcessor` ordena con `OrderBy(p => p.Stage)` (estable: dentro de una etapa,
el orden de registro). Las rebanadas 4 (Hr, Payroll) y la de Support quedan en `Default` y corren antes de Companies sin tocarla.
Los siete purgadores de la rebanada 1 declaran `Default`.

No hay otras dependencias de orden: los ids de archivos, clientes, variantes y pedidos que se guardan entre módulos no tienen FK y
todos se borran en el mismo intento. Storage puede ir antes que Quotations: los comprobantes públicos se borran por la clave que
guarda Quotations, no por la fila de Storage (§2.7).

### 2.5 Cómo se desvinculan los pedidos y órdenes de la otra empresa

Todas las columnas son ya nulables (`Guid?` en los snapshots): no hay migración. Cada desvinculación pasa por el agregado (sube
`Version`, así un formulario de la otra empresa abierto con el `If-Match` viejo choca en 412 en vez de reescribir el vínculo) y se
audita en la otra empresa con actor `Guid.Empty` (no hay persona suya detrás; precedente D-22 de `IWholesaleOrderGateway`). La
lectura entre tenants (`ListBy…Async(linkedTenantId)`) es sólo para el purgador: no se expone en ningún handler.

| Si la eliminada es… | Fila de la otra empresa | Qué cambia | Quién |
| --- | --- | --- | --- |
| distribuidor `D` | `quotations.orders` de `W` con `buyer_tenant_id = D` | `Order.ReleaseWholesaleBuyer`: `BuyerTenantId = null`, `PurchaseOrderId = null`, `Version++`; auditoría `quotation.order.wholesale_buyer_released` (nueva) | `WholesaleBuyerRelease`, desde `QuotationsTenantDataPurger` |
| distribuidor `D` | `wholesale.distributors` de `W` con `distributor_tenant_id = D` | `Distributor.ReleaseDistributorTenant`: `DistributorTenantId = null`, `Version++`; el estado (`Active`/`Blocked`) y el cliente de `W` no cambian; auditoría `wholesale.distributor.tenant_released` (nueva) | `DistributorTenantRelease`, desde `WholesaleTenantDataPurger` |
| distribuidor `D` (o un tenant reservado por una aceptación a medias) | `wholesale.distributor_invitations` con `reserved_tenant_id = D` | `DistributorInvitation.ReleaseReservedTenant`: un `Guid` nuevo (la columna es `NOT NULL`; §2.10 D5) | ídem |
| mayorista `W` | `purchases.purchase_orders` de `D` con `supplier_tenant_id = W` | `PurchaseOrder.ReleaseSupplierTenant`: `SupplierTenantId = null`, `LinkedOrderId = null`, `Version++`; queda `IsLinked = false` (modo `External`); `LinkedOrderNumber` y las líneas no cambian (§2.10 D6); auditoría `purchases.order.supplier_tenant_released` (nueva) | `PurchaseOrderSupplierRelease`, desde `PurchasesTenantDataPurger` |
| mayorista `W` | `suppliers.suppliers` de `D` con `linked_tenant_id = W` | `ISupplierLinking.UnlinkAsync(tenantId: D, linkedTenantId: W, actorUserId: Guid.Empty)` (ya existe; audita `suppliers.supplier.unlinked`) | `SuppliersTenantDataPurger`, por cada tenant de `ISupplierRepository.ListTenantsLinkedToAsync(W)` |

**Para que las pantallas de la otra empresa sigan respondiendo (criterio 2):**

- Un pedido `Wholesale` sin vínculo ya se pinta: `OrderMapping.WholesaleOf` devuelve `null` y el detalle trae `wholesale: null`;
  `OrderItemEdits.WholesaleListPricesAsync` ya devuelve vacío sin `BuyerTenantId`.
- Aprobar o anular ese pedido hoy da 500: `ApproveWholesaleOrderHandler` y `CancelOrderHandler` llaman
  `PublishWholesaleApproved`/`PublishWholesaleCancelled`, y `QuotationLifecycleEventPublisher.WholesaleLinkOf` lanza
  `InvalidOperationException` sin vínculo. Se agrega `Order.HasWholesaleBuyer` (`BuyerTenantId` y `PurchaseOrderId` no nulos) y los
  dos handlers publican el evento mayorista sólo si es `true`: sin distribuidor no hay a quién avisar. `WholesaleLinkOf` se queda
  como está (sigue siendo un error llamar sin vínculo). `IWholesaleOrderGateway` (anulación por el comprador) no cambia: su comprador
  ya no existe.
- Una orden de compra sin `SupplierTenantId` sigue el flujo externo que ya existe (`PurchaseOrder.AllowedActions`, `TransitionPurchaseOrder`
  sin llamar al mayorista). Un evento mayorista de `W` todavía en el outbox lo descarta `WholesaleOrderEventApplier` (línea 128:
  `order.SupplierTenantId != wholesalerTenantId`).
- Un distribuidor sin `DistributorTenantId` ya se pinta (`DistributorComposer.TenantOf` devuelve `null`) y su borrado no pregunta
  pedidos (`DeleteDistributor` sólo los cuenta con tenant y cliente); los pedidos son de Quotations y no se tocan.

### 2.6 Conteos de la vista previa

Cada purgador cuenta lo suyo en `CountAsync` con la misma definición que hoy usa `TenantDeletionPendingData.CountAsync`
(decisión D1 de la rebanada 1, implementada como su propuesta); el resto de campos va en 0 y Tenancy suma con `TenantDataCounts.Add`.

| Campo | Fuente | Purgador |
| --- | --- | --- |
| `invoices` | filas de `siigo.invoices` del tenant | Siigo |
| `orders` | filas de `quotations.orders` con `tenant_id` del tenant (no las de `buyer_tenant_id`, que son de la otra empresa y se conservan; no `pos.sales`) | Quotations |
| `quotations` | filas de `quotations.quotations` del tenant | Quotations |
| `payments` | `quotations.order_payment_proofs` de los pedidos del tenant (Quotations) **más** `pos.sale_payments` de sus ventas (Pos) | Quotations + Pos |
| `customers` | filas de `customers.customers` del tenant | Customers |
| `products` | filas de `catalog.products` del tenant | Catalog |

`TenantDeletionPendingData.CountAsync` queda con `PayrollPeriods` y `Conversations` (rebanadas 4 y 3) y los demás campos en 0; si
siguiera contando los de arriba, la vista previa los sumaría dos veces.

### 2.7 Archivos en R2

- **Archivos de Storage** (logo, imágenes de producto, banners de la tienda, comprobantes subidos, adjuntos): ya los borra el
  purgador de Storage de la rebanada 1 por `storage.file_resources`, en los dos buckets. Las filas de Catalog, Store, Quotations y
  Companies sólo guardan sus ids.
- **Comprobantes públicos (`payment-proofs/`)**: `QuotationsTenantDataPurger`, antes de borrar los pedidos, lee
  `order_payment_proofs.public_storage_key` no nula de los pedidos del tenant y llama `IPaymentProofPublisher.DeleteAsync(clave)` por
  cada una (el puerto ya existe; `PublicPaymentProofPublisher` borra del bucket público). Cubre también la copia de un comprobante
  `User` v1, que su `FileResource` no conoce.
- **PDF de cotización guardados (bucket privado)**: lee `quotation_pdfs.storage_key` del tenant y llama el método nuevo
  `IQuotationPdfStorage.DeleteAsync(clave)` (adaptador: `IObjectStorage.DeleteAsync`).
- Un fallo de R2 sube antes de borrar filas: el intento falla y el reintento vuelve a borrar lo mismo (borrar una clave que no
  existe no falla en S3). Se puede hacer por lotes, como `StorageTenantDataPurger`.
- **Quedan al ciclo de vida, sin fila que los nombre** (mismo supuesto de la necesidad que la rebanada 1): las copias públicas de
  PDF de cotización (`quotations/…`) y de factura (`invoices/…`), los PDF de pedido del bucket privado
  (`quotations/tenants/{id}/orders/…`, `OrderPdfProvider` no los cachea) y los Excel de `exports/` (regla de 2 días). Siigo no
  guarda el PDF de la factura (`siigo.md`) y el rótulo de Coordinadora vive en la base.

### 2.8 Cobertura y pendientes

- `TenantDeletionCoverageTests` no cambia: con cada tabla movida de la lista pendiente a un purgador sigue exigiendo que cada
  `(esquema, tabla, columna)` esté en exactamente una lista.
- `TenantDeletionPendingData.FindTablesWithDataAsync` suma, aparte de la lista, una condición nombrada:
  `integrations.connections.tenant_id (provider_key fuera de siigo y coordinadora)`, con
  `EXISTS (… WHERE tenant_id = {0} AND provider_key NOT IN ('siigo','coordinadora'))`. Así una empresa con WhatsApp, Instagram,
  Zenvia, Shopify, API externa o claves de IA sigue respondiendo `deletion_unsupported_data` (sus conexiones son de las rebanadas 3 y
  5), y una con sólo Siigo o Coordinadora se elimina. `connection_routes` cuelga de esas conexiones.
- `Tables` de `TenantDeletionPendingData` no lleva las tablas de Integrations (las declara su purgador); la condición parcial no es
  una entrada de `Tables`, así la prueba de cobertura no la cuenta dos veces.

### 2.9 Persistencia

Sin migraciones: no hay tablas ni columnas nuevas, y todas las que se desvinculan ya son nulables. Las escrituras de los purgadores
son runtime, no `Up`. La revisión de `Up` antes del merge se informa al owner igual («ninguna migración nueva»).

### 2.10 Decisiones registradas (no bloquean; se implementa la propuesta y van en el comentario de cierre)

- **D1 — Integrations entra, sólo con Siigo y Coordinadora.** No está en la lista de la tarjeta, pero sin él el criterio 1 no se
  cumple: facturar exige una conexión `siigo` en `integrations.connections`, que hoy es pendiente «sin rebanada» y bloquea. El
  purgador borra sólo esos dos proveedores y la condición parcial de §2.8 sigue bloqueando los demás. Alternativa descartada: borrar
  todas las conexiones (dejaría números de WhatsApp registrados en Meta sin la baja de la rebanada 5).
- **D2 — `siigo.invoices` se purga con la empresa.** Choca con `.claude/rules/siigo.md` («registro de un documento legal: no tiene
  purga»); manda la tarjeta (owner, 2026-12-08: purgador de Siigo y conteo `invoices`). La regla se corrige para decir que la única
  purga es la eliminación de la empresa. Borrar aquí no anula la factura en Siigo ni en la DIAN.
- **D3 — «Pricing» no es un módulo.** No hay `src/Modules/Pricing` ni esquema `pricing`; las listas y escalas de precio viven en
  `catalog.*` y las cubre `CatalogTenantDataPurger`.
- **D4 — Shopify sigue pendiente.** `shopify.*` estaba agrupado como «Rebanada 2» en `TenantDeletionPendingData`, pero la tarjeta no
  lo nombra y desinstalar la app es baja en un proveedor. Se mueve con `integrations.shopify_installs.initiated_tenant_id` al grupo de
  la rebanada 5 (sólo el comentario de agrupación cambia).
- **D5 — `reserved_tenant_id` se rota, no se anula.** Es `NOT NULL` (`DistributorInvitation.ReservedTenantId` es `Guid`) y es el id
  con el que nacería el tenant de una aceptación (D-17). Dejarlo apuntando al id eliminado permitiría que el reintento de una
  aceptación a medias creara un tenant nuevo con el id de la eliminada (mezclado con su `audit.entries` y su `tenant_deletions`).
  Rotarlo a un `Guid` nuevo no necesita migración.
- **D6 — Se conserva lo que es foto o id sin uso.** `purchase_orders.linked_order_number` (texto que la pantalla muestra),
  `purchase_order_lines.supplier_variant_id` y `order_items.source_purchase_order_line_id` no se anulan: sin el vínculo de cabecera
  nadie los sigue (la foto del mayorista exige `SupplierTenantId`; las líneas aprobadas sólo viajan en el evento, que ya no sale).
- **D7 — Sin entrada de historial en el pedido o la orden desvinculados**, sólo la auditoría: el texto del historial es de producto
  y la tarjeta no lo trae.
- **Riesgo residual (no se resuelve aquí):** un evento del tenant que ya estaba en un outbox o inbox (por ejemplo, una cotización
  que crea un negocio en Pipeline) o un worker a mitad de un lote (Siigo, exportaciones) puede escribir una fila después de su
  purgador y antes del cierre; quedaría huérfana. La empresa está `Suspended` antes de la solicitud, así que la ventana es la cola
  que ya existía. También: una empresa con una ciudad en la bandeja de Geography (`unresolved_*_city_occurrences`) sigue bloqueada.

### 2.11 Alternativas descartadas

- **Camino corto: un solo purgador «de ventas» en Bootstrapper con SQL crudo sobre los trece esquemas.** Rompe que cada módulo
  borre lo suyo (rebanada 1, §2.9), y las desvinculaciones saltarían el agregado, la `Version` y la auditoría, y `ISupplierLinking`
  (regla de `mayorista-compras`). No hay atajo aprobado en la tarjeta.
- **Desvincular con `UPDATE` directo** en cada purgador: más corto, pero un formulario abierto en la otra empresa no chocaría por
  `Version`, y `linked_tenant_id` sólo lo escribe `ISupplierLinking`.
- **Ordenar purgadores por orden de registro** (mover `AddPosInfrastructure` antes de `AddCompaniesInfrastructure`): depende de un
  detalle invisible y lo rompe el próximo que reordene el composition root.
- **Borrar la relación de distribuidor** en vez de desvincularla: `Distributor.EnsureDeletable` no deja borrar uno aceptado con
  pedidos, y el mayorista perdería la ficha que sus pedidos siguen nombrando.
- **Contar `pos.sales` como `orders`:** cambiaría la definición ya implementada en la rebanada 1 sin decisión del owner.

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
| --- | --- |
| Purgadores SQL por tenant | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsTenantDataPurger.cs`, `src/Modules/Notifications/Modules.Notifications.Infrastructure/Persistence/NotificationsTenantDataPurger.cs` |
| Purgador que borra R2 antes que filas, por lotes | `src/Modules/Storage/Modules.Storage.Infrastructure/StorageTenantDataPurger.cs` |
| `CountAsync` con SQL de varios conteos | `src/Bootstrapper/TenantDeletionPendingData.cs` (`CountAsync`, de donde salen las consultas) |
| `Stage` y orden en el procesador | `src/Modules/Tenancy/Modules.Tenancy.Application/TenantDeletionProcessor.cs` |
| `WholesaleBuyerRelease`, `PurchaseOrderSupplierRelease`, `DistributorTenantRelease` | `src/Modules/Suppliers/Modules.Suppliers.Application/SupplierLinking.cs` (`UnlinkAsync`) |
| `Order.ReleaseWholesaleBuyer`, `PurchaseOrder.ReleaseSupplierTenant`, `Distributor.ReleaseDistributorTenant` | `src/Modules/Suppliers/Modules.Suppliers.Domain/Supplier.cs` (`Unlink`) |
| `IQuotationPdfStorage.DeleteAsync` | `src/Bootstrapper/PublicPaymentProofPublisher.cs` (`DeleteAsync`) |
| Guarda del evento mayorista | `src/Modules/Quotations/Modules.Quotations.Application/CancelOrder.cs` (el `if (order.Source == OrderSource.Wholesale)` que se amplía) |
| Condición parcial en pendientes | `src/Bootstrapper/TenantDeletionPendingData.cs` (`FindTablesWithDataAsync`) |
| Prueba de purgador por módulo (sembrar por la API, purgar, mirar tablas) | `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantDeletionApiTests.cs` (`TheDeletedTenantLeavesNoRowInTheCoveredTables`, `RowsAsync`) |
| Prueba de punta a punta con dos empresas vinculadas | `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/DeleteAcceptedDistributorApiTests.cs` + `LinkedPurchasesHarness.cs` (`NewWorldAsync`) |
| Archivos con dobles de R2 | `TenantDeletionApiTests.cs` (`Buckets`, `TheDeletedTenantFilesLeaveBothBuckets`) |
| Unitarias de pedido mayorista | `tests/Modules/Quotations/Modules.Quotations.UnitTests/ApproveWholesaleOrderTests.cs`, `WholesaleOrderTests.cs`, `WholesaleOrderFixtures.cs` |
| Unitaria del procesador | `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantDeletionProcessorTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia; el `Up` nunca borra (no hay migraciones); auditoría en la misma transacción que el cambio
  (`I<Modulo>AuditPublisher` por outbox); traducir errores de base en Infrastructure; no inventar (lo nuevo está nombrado aquí);
  commits con `Session:`/`Co-Authored-By:`; edición de `.cs` con la herramienta de edición (UTF-8 sin BOM).
- `.claude/rules/tenancy-y-servicios.md` (entrada «Eliminar una empresa»): tabla nueva con `tenant_id` en un purgador o en la lista
  pendiente; `Kept` sólo `audit.entries` y `tenancy.tenant_deletions`; el lease no se renueva (las purgas de R2 de Quotations deben
  caber en él).
- `.claude/rules/sql-entre-modulos.md`: `TenantDeletionPendingData` lee por nombre; la rebanada saca sus tablas y mueve su conteo; la
  condición de `provider_key` se documenta ahí.
- `.claude/rules/mayorista-compras.md`: `linked_tenant_id` sólo por `ISupplierLinking`; la relación con el distribuidor y los pedidos
  `Wholesale`; los eventos de vuelta de Purchases.
- `.claude/rules/quotations-pos-catalog.md`: PDF de cotización en R2 (`quotation_pdfs`).
- `.claude/rules/customers.md`: candados de referencias de cliente (no se toman en la purga, §2.2).
- `.claude/rules/pipeline.md`: el embudo nace en el primer acceso (riesgo residual de §2.10).
- `.claude/rules/buyers-store.md`: `buyers.*` no tiene `tenant_id` y no se toca (las cuentas de compradores se conservan;
  `buyers.consents` nunca se borra).
- `.claude/rules/siigo.md`: `siigo.invoices` sin purga, que esta rebanada acota (D2); «Enviar a la DIAN» nunca se prende en una prueba.
- `.claude/rules/coordinadora.md`: el recaudo nunca se prende en una prueba; `label_pdf` lleva datos del destinatario (se borra con la fila).
- `.claude/rules/storage-r2.md`: `AmazonS3Exception` cuenta como intento fallido; un `AccessDenied` es token, no código.
- `.claude/rules/pruebas-y-entorno-local.md`: host propio para lo que espera un worker; integración filtrada por nombre.

## 5. Archivos

**BuildingBlocks**
- `src/BuildingBlocks/BuildingBlocks.Application/ITenantDataPurger.cs` (modificar): `int Stage { get; }` y la clase
  `TenantDataPurgeStage` (`Default`, `AfterReferrers`), con el motivo (§2.4) en el XML.

**Tenancy**
- `src/Modules/Tenancy/Modules.Tenancy.Application/TenantDeletionProcessor.cs` (modificar): orden por `Stage`.
- Los siete purgadores de la rebanada 1 (modificar, `Stage => TenantDataPurgeStage.Default`):
  `Identity…/Persistence/IdentityTenantDataPurger.cs`, `Authorization…/Persistence/AuthorizationTenantDataPurger.cs`,
  `ApiAccess…/ApiAccessTenantDataPurger.cs`, `Storage…/StorageTenantDataPurger.cs`,
  `Notifications…/Persistence/NotificationsTenantDataPurger.cs`, `Platform…/Persistence/PlatformTenantDataPurger.cs`.

**Purgadores nuevos** (crear el archivo y registrarlo en el `*InfrastructureExtensions.cs` del módulo, que se modifica)
- `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/CatalogTenantDataPurger.cs` (`products`).
- `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/CustomersTenantDataPurger.cs` (`customers`).
- `src/Modules/Companies/Modules.Companies.Infrastructure/Persistence/CompaniesTenantDataPurger.cs` (`Stage = AfterReferrers`).
- `src/Modules/Pos/Modules.Pos.Infrastructure/Persistence/PosTenantDataPurger.cs` (`payments` de POS).
- `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Persistence/PipelineTenantDataPurger.cs`.
- `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoTenantDataPurger.cs` (`invoices`).
- `src/Modules/Coordinadora/Modules.Coordinadora.Infrastructure/Persistence/CoordinadoraTenantDataPurger.cs`.
- `src/Modules/Integrations/Modules.Integrations.Infrastructure/Persistence/IntegrationsTenantDataPurger.cs`.
- `src/Modules/Store/Modules.Store.Infrastructure/Persistence/StoreTenantDataPurger.cs`.
- `src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchasesTenantDataPurger.cs`.
- `src/Modules/Suppliers/Modules.Suppliers.Infrastructure/Persistence/SuppliersTenantDataPurger.cs`.
- `src/Modules/Wholesale/Modules.Wholesale.Infrastructure/Persistence/WholesaleTenantDataPurger.cs`.

**Quotations**
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsTenantDataPurger.cs` (modificar): todo el módulo,
  R2, desvinculación y conteos `orders`, `quotations`, `payments` (comprobantes).
- `src/Modules/Quotations/Modules.Quotations.Application/WholesaleBuyerRelease.cs` (crear) y su registro en
  `QuotationsInfrastructureExtensions.cs` (o donde se registran los servicios de Application del módulo).
- `src/Modules/Quotations/Modules.Quotations.Domain/Order.cs` (modificar): `HasWholesaleBuyer`, `ReleaseWholesaleBuyer`.
- `src/Modules/Quotations/Modules.Quotations.Application/IOrderRepository.cs` y
  `…Infrastructure/Persistence/OrderRepository.cs` (modificar): `ListByWholesaleBuyerAsync`.
- `src/Modules/Quotations/Modules.Quotations.Application/ApproveWholesaleOrder.cs`, `CancelOrder.cs` (modificar): publicar el
  evento mayorista sólo con `HasWholesaleBuyer`.
- `src/Modules/Quotations/Modules.Quotations.Application/IQuotationPdfStorage.cs` (modificar): `DeleteAsync`;
  `src/Bootstrapper/QuotationPdfStorage.cs` (modificar): su implementación; dobles de prueba que implementan el puerto (los que no
  compilen).

**Purchases, Suppliers, Wholesale**
- `src/Modules/Purchases/Modules.Purchases.Domain/PurchaseOrder.cs` (modificar): `ReleaseSupplierTenant`.
- `src/Modules/Purchases/Modules.Purchases.Application/PurchaseOrderSupplierRelease.cs` (crear), `Ports.cs`
  (`IPurchaseOrderRepository.ListBySupplierTenantAsync`), `PurchasesAuditActions.cs` (`SupplierTenantReleased =
  "purchases.order.supplier_tenant_released"`); `…Infrastructure/Persistence/PurchaseOrderRepository.cs` (modificar).
- `src/Modules/Suppliers/Modules.Suppliers.Application/ISupplierRepository.cs` y `…Infrastructure/Persistence/SupplierRepository.cs`
  (modificar): `ListTenantsLinkedToAsync`.
- `src/Modules/Wholesale/Modules.Wholesale.Domain/Distributor.cs` (`ReleaseDistributorTenant`), `DistributorInvitation.cs`
  (`ReleaseReservedTenant`) (modificar); `src/Modules/Wholesale/Modules.Wholesale.Application/DistributorTenantRelease.cs` (crear),
  `Ports.cs` (`IDistributorRepository.ListByLinkedTenantAsync`, que devuelve los distribuidores con `distributor_tenant_id` o
  `reserved_tenant_id` igual al dado), la constante `wholesale.distributor.tenant_released` junto a las demás acciones de auditoría
  del módulo; `…Infrastructure/Persistence/DistributorRepository.cs` (modificar).
- Quotations: la constante `quotation.order.wholesale_buyer_released` donde el módulo guarda sus acciones (`ApproveWholesaleOrderHandler.AuditAction` es el precedente).

**Bootstrapper**
- `src/Bootstrapper/TenantDeletionPendingData.cs` (modificar): sale todo lo de §2.3; Shopify y `shopify_installs` se agrupan con la
  rebanada 5 (D4); condición parcial de Integrations (§2.8); `CountAsync` sólo con `PayrollPeriods` y `Conversations`; el XML de la
  clase dice cuáles conteos quedan.

**Pruebas**
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantDeletionProcessorTests.cs` (modificar): orden por etapa.
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/OperatorTestDoubles.cs` y el `FaultyPurger` de
  `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantDeletionApiTests.cs` (modificar): `Stage`.
- Una clase `<Modulo>TenantDataPurgerTests.cs` (crear) en el proyecto de integración de cada módulo con purgador nuevo o ampliado:
  `tests/Modules/{Catalog,Customers,Companies,Pos,Pipeline,Quotations/Modules.Quotations.IntegrationTests,Siigo,Coordinadora,Integrations,Store,Purchases,Suppliers,Wholesale}/…IntegrationTests/`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/WholesaleOrderTests.cs`, `ApproveWholesaleOrderTests.cs` (modificar o
  sumar casos): desvinculación y aprobación/anulación sin vínculo.
- `tests/Modules/Purchases/Modules.Purchases.UnitTests/` y `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/`: casos de
  `ReleaseSupplierTenant`, `ReleaseDistributorTenant`, `ReleaseReservedTenant` en las pruebas del agregado que ya existan.
- `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/TenantDeletionLinkedApiTests.cs` (crear): criterio 2.
- `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Modules.Tenancy.Infrastructure.csproj` (modificar):
  `<InternalsVisibleTo Include="Modules.Purchases.IntegrationTests" />` para `TenantDeletionWorker.DrainAsync` (mismo motivo que el de
  Tenancy en la rebanada 1).
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantDeletionApiTests.cs` (modificar): punta a punta de criterios 1, 3 y
  4; `APendingModuleRowBlocksTheDeletionAndChangesNothing` siembra un módulo que siga pendiente (ya no un cliente).
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantDeletionPendingDataTests.cs` (modificar): el dato pendiente pasa a
  un módulo todavía pendiente; casos nuevos de la condición de Integrations.

**Reglas**
- `.claude/rules/siigo.md` (D2), `.claude/rules/sql-entre-modulos.md` (conteos que quedan y condición de `provider_key`),
  `.claude/rules/tenancy-y-servicios.md` (`Stage`), `.claude/rules/mayorista-compras.md` (desvinculación al eliminar una empresa).

## 6. Pasos

Tres bloques; cada tarea, su commit. El RED que falla por compilación (clase o miembro inexistente) es la salida del build, sin
contenedores. La integración se corre filtrada por el nombre de la prueba (`--filter "FullyQualifiedName~<Nombre>"`), una clase a
la vez y nunca dos corridas a la vez. Cada tarea saca sus tablas y su conteo de `TenantDeletionPendingData` en el mismo commit y
deja verde `TenantDeletionCoverageTests` (filtrada).

En cada `<Modulo>TenantDataPurgerTests` el patrón es el mismo: dos empresas sembradas por la API del módulo (la de purgar y una
testigo), resolver el purgador por `IEnumerable<ITenantDataPurger>` con su `Source`, `CountAsync` antes, `PurgeAsync`, y afirmar
0 filas de la empresa en cada entrada de `Tables`, la testigo igual que antes y un segundo `PurgeAsync` que devuelve 0.

### Bloque A: orden entre módulos y módulos sin vínculos a otra empresa

**Tarea 1. Etapas del purgador.**
- RED (unitaria): `TenantDeletionProcessorTests.APurgerOfALaterStageRunsAfterTheEarlierOnesWhateverTheRegistrationOrder`: dos
  purgadores dobles registrados en orden `[AfterReferrers, Default]`; el doble anota en una lista compartida al purgar; afirma
  `["default", "after"]`. Falla por compilación (`Stage` no existe).
- GREEN: `Stage` y `TenantDataPurgeStage` en el puerto; orden en `TenantDeletionProcessor`; los siete purgadores y los dobles con
  `Default`.
- Commit: `feat: order tenant data purgers by stage`.

**Tarea 2. Catálogo y clientes.**
- RED (integración, filtrada): `CatalogTenantDataPurgerTests.ThePurgeLeavesNoCatalogRowOfTheTenantAndKeepsTheOtherOne` (producto
  con variante, escala y cambio de precio; categoría con subcategoría; lista de precios con canal; impuesto; opción) y
  `TheCountIsTheTenantProducts` (`CountAsync` = `Products: 2` con dos productos sembrados y los demás campos en 0).
  `CustomersTenantDataPurgerTests.ThePurgeLeavesNoCustomerRowOfTheTenantAndKeepsTheOtherOne` (cliente con dirección, nota,
  etiqueta, clasificación y consentimiento) y `TheCountIsTheTenantCustomers`. Fallan por compilación.
- GREEN: los dos purgadores (orden de §2.3), registro, salida de sus tablas y de `Customers`/`Products` del conteo pendiente.
- Commit: `feat: purge catalog and customers on tenant deletion`.

**Tarea 3. Empresas, POS y embudo.**
- RED (integración, filtrada): `PosTenantDataPurgerTests.ThePurgeLeavesNoPosRowOfTheTenantAndKeepsTheOtherOne` (caja abierta y
  cerrada con una venta pagada) y `TheCountIsTheSalePayments`; `CompaniesTenantDataPurgerTests.ThePurgeLeavesNoCompanyRowOfTheTenant`
  y `TheCompaniesPurgerRunsAfterThePosOne` (`Stage == AfterReferrers`, y en el host, una caja de POS con su empresa: correr el
  `TenantDeletionProcessor` con los dos no lanza `23001`); `PipelineTenantDataPurgerTests.ThePurgeLeavesNoPipelineRowOfTheTenant`
  (embudo provisionado, negocio con historial y motivo).
- GREEN: los tres purgadores, registro, pendientes y conteo.
- Commit: `feat: purge companies, point of sale and pipeline on tenant deletion`.

### Bloque B: documentos de venta, facturas y archivos

**Tarea 4. Cotizaciones y pedidos con sus archivos.**
- RED (integración, filtrada, en `Modules.Quotations.IntegrationTests`):
  `QuotationsTenantDataPurgerTests.ThePurgeLeavesNoQuotationsRowOfTheTenantAndKeepsTheOtherOne` (cotización con PDF guardado,
  pedido nacido de ella con comprobante público, transportadora, layout de exportación, numeración);
  `ThePublicPaymentProofAndTheSavedPdfLeaveTheBuckets` (los dobles de R2 del proyecto ya no tienen la clave de
  `public_storage_key` ni la de `quotation_pdfs.storage_key`); `AnR2FailureKeepsTheRows` (el doble falla en `DeleteAsync` ⇒ la
  excepción sube y las filas siguen); `TheCountIsOrdersQuotationsAndProofs` (`Orders: 1`, `Quotations: 1`, `Payments: 1`). Falla por
  compilación (`IQuotationPdfStorage.DeleteAsync`).
- GREEN: `DeleteAsync` en el puerto y en `QuotationPdfStorage`; el purgador ampliado (§2.3, §2.7); conteo pendiente sin `Orders`,
  `Quotations` ni comprobantes. La desvinculación de `buyer_tenant_id` todavía no (tarea 6); `quotations.orders.buyer_tenant_id`
  sigue en la lista pendiente hasta entonces.
- Commit: `feat: purge quotations and orders with their files on tenant deletion`.

**Tarea 5. Siigo, Coordinadora, conexiones y tienda.**
- RED (integración, filtrada): `SiigoTenantDataPurgerTests.ThePurgeLeavesNoSiigoRowOfTheTenant` (conexión configurada, vínculos,
  una factura creada con `FakeSiigoApi`, un lote; «Enviar a la DIAN» apagado) y `TheCountIsTheTenantInvoices`;
  `CoordinadoraTenantDataPurgerTests.ThePurgeLeavesNoCoordinadoraRowOfTheTenant` (ajustes y una guía con el doble del proyecto;
  recaudo apagado); `IntegrationsTenantDataPurgerTests.OnlySiigoAndCoordinadoraConnectionsArePurged` (una conexión `siigo` y una
  `whatsapp-cloud` del mismo tenant: queda sólo la segunda); `StoreTenantDataPurgerTests.ThePurgeLeavesNoStoreRowOfTheTenant` (tienda
  con dominio, moneda y consentimiento de un pedido). `TenantDeletionPendingDataTests.AConnectionOfAnotherProviderStillBlocks` y
  `ASiigoConnectionNoLongerBlocks` (adaptador real contra el esquema migrado).
- GREEN: los cuatro purgadores, la condición parcial (§2.8), pendientes y conteo `Invoices`; `siigo.md` (D2).
- Commit: `feat: purge invoicing, shipping, their connections and the store on tenant deletion`.

### Bloque C: vínculos con la otra empresa y punta a punta

**Tarea 6. Desvincular lo de la otra empresa.**
- RED (unitarias): `WholesaleOrderTests.ReleasingTheBuyerLeavesAnUnlinkedWholesaleOrder` (`BuyerTenantId` y `PurchaseOrderId` nulos,
  `Version` + 1, `HasWholesaleBuyer == false`; un segundo llamado devuelve `false` y no sube `Version`);
  `ApproveWholesaleOrderTests.AnUnlinkedWholesaleOrderIsApprovedWithoutAWholesaleEvent` y el caso de anulación (el doble del
  publicador no recibe `PublishWholesaleApproved`/`Cancelled`; sí `PublishOrderCancelled`); en Purchases,
  `ReleasingTheSupplierTenantMakesTheOrderExternal` (`IsLinked == false`, `LinkedOrderId` nulo, `LinkedOrderNumber` igual, `Version`
  + 1); en Wholesale, `ReleasingTheDistributorTenantKeepsItsStatus` y `ReleasingTheReservedTenantPicksANewId`. Fallan por
  compilación.
- RED (integración, filtrada): `PurchasesTenantDataPurgerTests.ThePurgeLeavesNoPurchasesRowOfTheTenant`,
  `SuppliersTenantDataPurgerTests.ThePurgeLeavesNoSupplierRowOfTheTenant`,
  `WholesaleTenantDataPurgerTests.ThePurgeLeavesNoWholesaleRowOfTheTenant` (purga propia de cada módulo).
- GREEN: los métodos de dominio, `HasWholesaleBuyer` en los dos handlers, los `ListBy…Async`, `WholesaleBuyerRelease`,
  `PurchaseOrderSupplierRelease`, `DistributorTenantRelease`, los tres purgadores y la desvinculación en el de Quotations; las
  columnas de otra empresa salen de la lista pendiente; las tres acciones de auditoría nuevas.
- Commit: `feat: keep the linked tenant orders without the link on tenant deletion`.

**Tarea 7. La otra empresa conserva lo suyo (criterio 2).**
- RED (integración, filtrada, host compartido de Purchases con `LinkedPurchasesHarness.NewWorldAsync`), en
  `TenantDeletionLinkedApiTests`:
  - `DeletingTheDistributorKeepsTheWholesalerOrdersWithoutTheLink`: el distribuidor manda una orden (pedido `Wholesale` en el
    mayorista); se inactiva el distribuidor por la consola, `POST …/deletion` y `DrainAsync`; el `GET` del pedido del mayorista da 200
    con `wholesale: null`, la lista de pedidos da 200 y lo incluye, aprobarlo da 200 sin fila nueva de
    `quotations.order.wholesale-approved.v1` en el outbox; el distribuidor del mayorista sigue con su estado y `distributorTenant: null`; la auditoría
    `quotation.order.wholesale_buyer_released` existe en el mayorista.
  - `DeletingTheWholesalerKeepsTheDistributorOrdersWithoutTheLink`: orden enviada; se elimina el mayorista; el `GET` de la orden del
    distribuidor da 200 en modo externo (`isLinked: false`, `mode` = `PurchaseOrderModes.External`), su proveedor da 200 sin vínculo (`suppliers.supplier.unlinked`
    auditado), y anular la orden da 200 sin llamar al mayorista.
  Si la siembra deja filas en un módulo todavía pendiente, la solicitud responde `deletion_unsupported_data`: se reporta como hallazgo,
  no se borra a mano.
- GREEN: `InternalsVisibleTo` de Tenancy.Infrastructure para este proyecto, y lo que falte en los purgadores.
- Commit: `test: keep the linked tenant screens working after a tenant deletion`.

**Tarea 8. Empresa con ventas de punta a punta (criterios 1, 3 y 4) y reglas.**
- RED (integración, host propio), en `TenantDeletionApiTests`:
  - `ATenantWithSalesIsDeletedWithItsFiles`: por las APIs, producto con imagen, cliente, cotización y pedido con comprobante público,
    venta POS pagada; inactivar, vista previa, `POST …/deletion` (202, no `deletion_unsupported_data`), `DrainAsync`; `Completed`, 0
    filas en cada `Tables` de los purgadores de la rebanada, los dobles de los dos buckets sin claves del tenant (incluido
    `payment-proofs/`), la empresa testigo igual.
  - `ThePreviewCountsTheSalesModules`: la misma siembra ⇒ `orders: 1`, `quotations: 1`, `payments: 2` (comprobante + pago POS),
    `customers: 1`, `products: 1`, `files` > 0; `invoices` lo cubre `SiigoTenantDataPurgerTests.TheCountIsTheTenantInvoices` (Siigo
    necesita `FakeSiigoApi`, que vive en su proyecto).
  - `APendingModuleRowBlocksTheDeletionAndChangesNothing` y `TenantDeletionPendingDataTests.TheRealAdapterFindsAPendingRowAgainstTheMigratedSchema`
    pasan a sembrar un módulo que siga pendiente.
- GREEN: lo que falte; reglas `sql-entre-modulos.md`, `tenancy-y-servicios.md`, `mayorista-compras.md`. La clase
  `TenantDeletionCoverageTests` completa una vez al final del bloque.
- Commit: `test: delete a tenant with sales end to end`.

Cobertura de criterios: 1 → tareas 2-5 y 8 (facturas: tarea 5); 2 → tareas 6 y 7; 3 → los `TheCount…` de las tareas 2-5 y
`ThePreviewCountsTheSalesModules`; 4 → `ASiigoConnectionNoLongerBlocks`, la prueba de cobertura y el 202 de las tareas 7 y 8.

## 7. Atajos prohibidos

- Un purgador que borre o actualice tablas de otro módulo, o uno «de ventas» en Bootstrapper con SQL crudo.
- Desvincular con `UPDATE` directo sin pasar por el agregado, o escribir `suppliers.suppliers.linked_tenant_id` fuera de
  `ISupplierLinking`.
- Resolver el orden Pos → Companies reordenando el composition root, o capturando el `23001` en Companies.
- Tragar un error de R2 o de un purgador (`catch` vacío, log y seguir): el intento tiene que fallar.
- Hacer pasar la prueba de cobertura moviendo tablas a `TenantDeletionCoverage.Kept`, o declarando en `Tables` una columna que el
  purgador no deja sin filas (Shopify y los demás proveedores de Integrations se quedan pendientes).
- Quitar la excepción de `WholesaleLinkOf` en vez de no llamarlo sin vínculo.
- Sembrar filas de prueba con `INSERT` cuando el módulo tiene API para crearlas; simular un módulo propio (sólo R2, el reloj y las
  APIs externas de Siigo y Coordinadora, con los dobles que ya usan sus proyectos).
- Una prueba que sólo mire el status HTTP o el conteo sin comprobar filas, R2 y auditoría; una prueba que calcule el conteo esperado
  con la misma consulta del purgador.
- Prender «Enviar a la DIAN» o el recaudo de Coordinadora en una prueba.
- Una migración en esta rebanada (no hace falta ninguna).

## 8. Lo que queda al criterio del implementador

- Lotes o sentencias únicas en cada purgador, y el tamaño de lote de los borrados de R2 de Quotations.
- SQL (`ExecuteSqlAsync`) o `ExecuteDeleteAsync` de EF para los borrados, mientras respete el orden de §2.3.
- Los nombres internos de los métodos de repositorio nuevos y de las clases `…Release` si choca alguno existente.
- Dónde se registra cada servicio de Application nuevo, siguiendo el registro que ya usa su módulo.
- Cómo se siembra cada prueba de purgador con los arneses que ya tiene su proyecto, y qué módulo pendiente siembran las dos pruebas de
  Tenancy que hoy usan un cliente.
- El texto en inglés de los mensajes de excepción y de `LoggerMessage`.
- Nada de §2.10: son decisiones registradas; se implementa la propuesta tal cual y se nombra cada una en el comentario de cierre.
