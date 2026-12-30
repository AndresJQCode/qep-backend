---
paths:
  - "src/Bootstrapper/**"
  - "**/Migrations/**"
  - "tests/Bootstrapper/**"
---

# SQL crudo entre módulos (columnas leídas por nombre)

Reglas de `qep-backend` que no se deducen leyendo el código. Se cargan solas al leer o editar un
archivo que coincide con `paths` (arriba). Las reglas generales están en [`CLAUDE.md`](../../CLAUDE.md).

- **`CustomerMergeReferences` también escribe en `loans.loans`** (`customer_id`, sin subir versión; las cuotas no guardan cliente). Es
  una sentencia más antes de la de Shopify, que sigue siendo la última. Renombrar esa columna compila y rompe la fusión en
  ejecución; la amarran `CustomerMergeReferencesTests` y `CustomerMergeAcrossModulesApiTests.TheRealAdapterRunsAgainstTheMigratedSchema`.
- **`CatalogVariantSearch` lee `catalog.product_variants` y `catalog.products` por nombre** (`name`, `code`,
  `barcode`, `is_active`, `position`, `tenant_id`, `v.id`; brechas de la consola G-1/G-2, spec 2026-11-28 bloques 2-3; extraído de
  `WmsCatalogReader.SearchVariantsAsync` en la tarjeta 611). Es SQL crudo en Bootstrapper, con ILIKE escapado (`\`, `%`, `_`) y los dos
  `tenant_id` filtrados, y lo usan **dos** lectores: `WmsCatalogReader` (selector del WMS) y `PurchasesCatalogLookup.SearchVariantsAsync`
  (candidatos de Compras, en cualquier estado). Renombrar una columna compila y deja `GET /wms/variants`, `/wms/variant-profiles/list`,
  `layout/products` y `link-candidates` en 500; lo amarran `VariantSearchApiTests` y `WarehouseLayoutProductsApiTests`, que corren
  contra el esquema migrado, y `SupplierProductApiTests.CandidatesMarkTheSameCodeAndSuggestAFreeOne` para la de Compras.
- **`PurchasesCatalogLookup.FindExistingCodesAsync` lee `catalog.product_variants (tenant_id, code)` por nombre** (tarjeta 611,
  `= ANY(...)` exacto y con mayúsculas, como el índice único de Catalog). Es SQL crudo en Bootstrapper sobre la conexión del
  `CatalogDbContext`: lo usan `OwnCodeSuggester` (código sugerido y reintento al confirmar) y el alta del vínculo (409
  `catalog.product.code_taken`). Renombrar una de esas columnas compila y deja `link-candidates` y `POST /supplier-products` en 500
  (`42703`); lo amarran `SupplierProductApiTests.CandidatesMarkTheSameCodeAndSuggestAFreeOne` y `ACodeInUseIs409OnNewProductCode`.
- **`PurchasesStockReader` lee `wms.v_stock_summary (tenant_id, variant_id, owner_id, on_hand)` y `wms.owners (id, tenant_id, kind)` por
  nombre** (tarjeta 611). Es SQL crudo en Bootstrapper sobre la conexión del `PurchasesDbContext`: el existente de cada variante
  propia es la suma entre bodegas del dueño `kind = 'Self'`, y con el módulo `wms` apagado devuelve `null` (no consulta). Renombrar
  una de esas columnas, o el valor `'Self'`, compila y deja `link-candidates` en 500 (`42703`) con `wms` prendido, o el stock en 0 sin
  error; lo amarran `SupplierProductApiTests.CandidatesMarkTheSameCodeAndSuggestAFreeOne` (WMS real, ajuste contabilizado) y
  `SupplierProductConfirmationTests.TwoWholesalersWithTheSameCodeEndInTwoVariantsAndSeparateStocks` (recepción real).
- **`OrderAvailableQuantityLookup` lee `wms.v_stock_summary (tenant_id, variant_id, owner_id, available)` y `wms.owners (id,
  tenant_id, kind)` por nombre** (tarjeta 939). Es SQL crudo en Bootstrapper sobre la conexión del `QuotationsDbContext`: lo
  disponible de cada línea de un pedido mayorista por aprobar es la suma entre bodegas del dueño `kind = 'Self'`, y con el módulo
  `wms` apagado devuelve `null` (no consulta). Renombrar una de esas columnas compila y deja el detalle de un pedido mayorista por
  aprobar en 500 (`42703`) con `wms` prendido; cambiar el valor `'Self'` lo deja en 0 sin error. Lo amarran
  `OrderAvailableQuantityLookupTests` (WMS real, ajuste contabilizado y reserva por evento de pedido).
- **`PurchasesReceiptsReader` lee `wms.stock_movements (tenant_id, variant_id, reason, quantity, document_type, document_id)`,
  `wms.receipts (id, tenant_id, inbound_document_id)`, `wms.inbound_documents (id, tenant_id, source_type, source_id)` y
  `purchases.purchase_orders (id, tenant_id, supplier_id)` por nombre** (tarjeta 615, `receivedQuantity` de «Proveedores del
  producto»). Es SQL crudo en Bootstrapper sobre la conexión del `PurchasesDbContext`, en una sola consulta para todas las variantes, y
  **no va por contrato de servicio** porque Compras no referencia al WMS ni el WMS a Compras (`WmsLayerTests`) y el dato cruza los dos
  esquemas en una suma. El ledger guarda la orden de **dos formas y las dos cuentan**: el inventario básico
  (`document_type = 'PurchaseOrder'`, `document_id` = la orden) y la recepción del WMS (`'InboundDocument'`, `document_id` =
  `wms.receipts.id`, que llega a la orden por `inbound_documents.source_id`). `reason = 'Receipt'` suma y `'ReturnToSupplier'` resta; lo
  dañado o dado de baja no resta (entró, y el WMS ya lo cuenta como llegado). Una sola de las dos formas daría 0 o la mitad sin error.
  Con el módulo `wms` apagado devuelve `null` y el lector de la lista cae a lo confirmado en las órdenes recibidas. Renombrar una de
  esas columnas, el valor `'Receipt'`/`'ReturnToSupplier'` o un `document_type` compila y deja `GET …/products/{id}/suppliers` en 500
  (`42703`) o el total en 0; lo amarra `PurchasesReceiptsReaderTests` del WMS (recepción real, devolución real, inventario básico por el
  ledger, otro tenant y el módulo apagado).
- **`PurchasesStartedReceptions` lee `wms.inbound_documents (tenant_id, source_type, source_id)` por nombre y toma el candado del WMS**
  (tarjeta 619, CA-5: separar productos corrige las órdenes confirmadas sin recepción empezada). Es SQL crudo en Bootstrapper sobre la
  conexión del `PurchasesDbContext`, por la misma razón que `PurchasesReceiptsReader` (Compras no referencia al WMS ni el WMS a
  Compras). **Antes de leer** toma, por cada orden y en orden de id, `pg_advisory_xact_lock(AdvisoryLockNamespaces.Wms,
  hashtext(InboundSourceLock.KeyFor("PurchaseOrder", id)))`, la misma clave que toma `OpenInboundDocumentHandler`: sin ella, el WMS
  podría copiar la variante vieja justo mientras Compras la cambia. El candado es de transacción (lo suelta el commit de Compras) y el
  adaptador lanza si no hay una. Renombrar una de esas columnas compila y deja `split` en 500 (`42703`); cambiar el texto de la clave o
  su espacio de nombres deja correr la carrera sin avisar. Lo amarra `PurchasesStartedReceptionsTests` del WMS (documento abierto o
  cerrado, otra orden u otro tenant, y que abrir el documento espera mientras el candado está tomado).
- **`CatalogProductDeletionCleanup` y `SupplierDeletionCleanup` borran `purchases.supplier_products` por nombre** (tarjeta 611): el
  primero por `(tenant_id, variant_id)` en la transacción de Catalog, el segundo por `(tenant_id, supplier_id)` sobre la conexión del
  `SuppliersDbContext`, ya con el candado exclusivo del proveedor. `SupplierDeletionCleanup` además **lee `variant_id` por nombre**
  (`SELECT DISTINCT variant_id … WHERE tenant_id, supplier_id AND variant_id IS NOT NULL`, tarjeta 690) para tomar el candado de cada
  variante con `SupplierProductVariantLock.TakeAsync` antes del `DELETE`: la clave no se escribe en Bootstrapper. Renombrar una de esas
  columnas compila y deja el `DELETE` del producto o del proveedor en 500 (`42703`); los amarran `SupplierProductCleanupTests` (esquema migrado). `supplier_products` también
  está en `PurchasesTenantDataPurger` (`TenantDeletionCoverageTests`). Los dos borran por `(tenant_id, variant_id)` y por
  `(tenant_id, supplier_id)`, así que alcanzan también a los vínculos de un proveedor **externo** (`supplier_variant_id` nulo; tarjeta
  615): una columna nula no los deja fuera, y `SupplierProductCleanupTests` los siembra por el `POST` real.
- **La migración `AddSupplierProducts` (Purchases) lee `catalog.product_variants (tenant_id, id)` por nombre** (tarjeta 611), con
  guarda `to_regclass` (Catalog migra antes en `Program.cs`) y sólo en un `INSERT … SELECT`: el `Up` no tiene `DELETE`, `UPDATE`,
  `DROP` ni `ALTER` sobre datos. Ya aplicada no vuelve a correr; renombrar las columnas sólo rompe una base nueva que la aplique
  después. La amarra `SupplierProductsMigrationTests`, con una réplica a mano de `catalog.product_variants`.
- **`WmsOperatorReachability` lee `notifications.push_devices (tenant_id, member_id)` por nombre** (spec WMS 2026-11-30 §5.2.4, R3), en SQL
  crudo sobre la conexión del `NotificationsDbContext` y sólo con `Notifications:Push:Provider = fcm`. Renombrar esas columnas compila y deja
  a todo operario sin hub como «no alcanzable» (con R4, sin ofertas), sin error: lo amarra
  `OperatorSignalApiTests.ReachabilityAdapterReadsThePushDevicesSchema`, que crea el adaptador real con `fcm` contra el esquema migrado.
- **`WholesaleDistributorOrders` lee `quotations.orders (tenant_id, source, buyer_tenant_id)` por nombre** (spec 2026-12-07), en SQL
  crudo sobre la conexión del `WholesaleDbContext` para quedar en la transacción del borrado. `source` es el nombre de
  `OrderSource.Wholesale` y cuentan todos los estados. Renombrar una de esas columnas compila y deja en 500 el detalle de un
  distribuidor aceptado y su `DELETE`; lo amarra `DeleteAcceptedDistributorApiTests`, que corre contra el esquema migrado.
- **`SupplierPurchaseOrders` lee `purchases.purchase_orders (tenant_id, supplier_id)` y `SupplierReferenceLock.Protocol.Exists`
  lee `suppliers.suppliers (tenant_id, id)` por nombre** (spec 2026-12-08). El primero es SQL crudo en Bootstrapper sobre la conexión
  del `SuppliersDbContext`; el segundo corre en la de Purchases, dentro del guardado de la orden. Renombrar una de esas columnas
  compila y deja en 500 el detalle y el `DELETE` del proveedor, o las altas y ediciones de órdenes. Los amarran
  `DeleteSupplierApiTests` (Purchases.IntegrationTests) y `SupplierDeleteApiTests`, que corren contra el esquema migrado.
- **`CustomerReferenceLock` lee `customers.customers (tenant_id, id, is_active, merged_into_id)` por nombre** (tarjetas 587 y 602):
  `Protocol.Exists` (con `is_active`) corre en la conexión de cada escritor (Quotations, Loans, ServiceContracts, Support, Scheduling,
  Projects); `NotMerged.Exists` (con `merged_into_id IS NULL`, sin `is_active`) y `MergedInto` (lee `merged_into_id`, por
  `CustomerReferenceWrites.HoldSurvivorAsync`) corren en la de Messaging, dentro del guardado y ya con el candado compartido. Renombrar esas columnas compila y rompe en ejecución esos guardados
  con `42703`. Las pruebas con réplica a mano de la tabla (`CustomerReferenceLockTests`, `CustomerReferenceWritesTests`,
  `ReferenceLockOwnedSourcesTests`, `CustomerReferenceReplica`, `SchedulingPersistenceTests`) declaran `is_active` (la consulta de `Protocol`) y sólo
  `CustomerReferenceWritesTests` declara además `merged_into_id` (la de `NotMerged` y `MergedInto`): una columna nueva en una consulta se agrega
  en las réplicas que la corran.
- **`PurchasesReceivingModeReader` lee `wms.settings (tenant_id, receiving_enabled)` por nombre.** Es SQL crudo en Bootstrapper sobre la conexión del `PurchasesDbContext` (sin fila, apagado; el módulo `wms` apagado también lo apaga). Renombrar esas columnas compila y deja pasar la recepción manual de Compras cuando el tenant recibe con el WMS, sin ningún error: lo amarra `ReceivingModeReaderTests`, que resuelve el adaptador real contra el esquema migrado.
- **`CompanyUsageChecker` también lee `invoicing.company_providers (tenant_id, company_id, connection_id)`** (spec 2026-12-15): la
  empresa cuenta como usada sólo si la fila tiene `connection_id` (`IS NOT NULL`); una fila «Sin proveedor» es historial de versión y no
  impide borrar. Renombrar una de esas columnas compila y deja el `DELETE` de compañía en 500 (`42703`); lo amarran
  `CompanyUsageCheckerTests.ARowWithAConnectionMakesTheCompanyUsedButOneWithoutProviderDoesNot` (réplica a mano) y
  `CompanyDeletionApiTests.TheRealUsageCheckerRunsAgainstTheMigratedSchema` (esquema migrado). Además la migración `InitialInvoicing`
  (`BackfillSql`) lee `siigo.settings (tenant_id, company_id, connection_id)` e `integrations.connections (id, tenant_id, provider_key)`
  por nombre, con un guardián `to_regclass`; la amarra `InvoicingMigrationTests`. Y `SiigoCompanyMirror` (Siigo, no Bootstrapper) escribe
  `siigo.settings.company_id` dentro de la transacción de Facturación, en un contexto de Siigo inscrito en la conexión de `InvoicingDbContext`
  (`SiigoInvoicingProvider`).
- **`CompanyUsageChecker` lee diez tablas y dos jsonb de otros módulos por nombre** (spec 2026-12-11), en SQL crudo en Bootstrapper
  sobre la conexión del `CompaniesDbContext` (un solo `SELECT EXISTS … UNION ALL`, `tenant_id` y compañía como parámetros tipados;
  cuenta cualquier estado). Tabla y columna: `quotations.quotations.billing_company_id`, `quotations.orders.billing_company_id`,
  `store.store_currencies.billing_company_id`, `wholesale.distributors.billing_company_id`, `shopify.stores.billing_company_id`,
  `siigo.settings.company_id`, `payroll.concepts.company_id`, `payroll.recurring_concepts.company_id`,
  `projects.project_billing_settings.billing_company_id` (tarjeta 650), `projects.project_charges.billing_company_id` (tarjeta 651), y la ruta
  `quotationDraft.billingAccount.companyId` de `ai.agents.draft_config` y `ai.agent_versions.config` (la escribe
  `AgentConfig.ToJson`, camelCase; se compara como texto). Son las que **no** tienen FK a `companies.companies`; las que sí (`pos`,
  `hr`, `payroll.company_settings/periods/vacations/absences`, `payroll.vacation_balances`, `payroll.leave_requests`, `support.form_versions`) las frena PostgreSQL y
  `CompaniesUnitOfWork` traduce la violación (también en la carrera). La consulta corre dos veces en el borrado, la segunda ya bajo
  el candado exclusivo `CompanyReferenceLock`; **la carrera de las tablas sin FK la cierra ese candado** (que toma el compartido cada
  escritor en su unidad de trabajo, `companies.md`), no la FK ni la transacción por sí solas, y el jsonb de `ai` queda sin candado.
  Renombrar una columna compila y deja el `DELETE` de compañía en
  500 (`42703`), y una tabla nueva que nombre una compañía sin FK hay que sumarla aquí **y** a la unidad de trabajo de su módulo, o el
  borrado la deja colgando. Lo amarran
  `CompanyUsageCheckerTests` (réplicas mínimas a mano, tabla por tabla, con el jsonb de `AgentConfig.ToJson()`) y
  `CompanyDeletionApiTests.TheRealUsageCheckerRunsAgainstTheMigratedSchema` (el checker real contra el esquema migrado).
- **`CompanyReferenceLock.Protocol.Exists` lee `companies.companies (tenant_id, id)` por nombre** (spec 2026-12-12), como
  `SupplierReferenceLock.Protocol.Exists`: corre en la conexión de cada escritor (Quotations, Store, Wholesale, Shopify, Siigo y
  Payroll), dentro del guardado y ya con el candado compartido. Renombrar esas columnas compila y rompe en ejecución todos esos
  guardados con `42703`; lo amarra `CompanyReferenceLockTests` (réplica mínima) y cada `CompanyReferenceLockApiTests` contra el
  esquema migrado.
- **`CatalogVariantUsageChecker` lee tablas de Quotations, Pos y Wms por nombre.** Es SQL crudo en Bootstrapper sobre
  `quotations.quotation_items`/`order_items` (unidas a `quotations`/`orders` por el tenant), `pos.sale_lines` (unida a
  `pos.sales`), `pos.check_items` (`tenant_id` y `variant_id` propios, sin join ni filtro de estado: un plato de una cuenta de
  mesa, también cancelado, usa su variante; spec 907, la amarran `CatalogVariantUsageCheckerTests.CheckerFindsVariantUsedOnlyByACheckItem`
  y `RestaurantRoundsPersistenceTests.TheCatalogUsageQueryFindsAServedVariant`) y, de Wms, `wms.stock_movements`, `wms.stock_balances`, `wms.adjustment_lines` (unida a `wms.adjustments`
  por el tenant, sólo los ajustes abiertos: `Proposed` y `Approved`, que todavía pueden contabilizarse), `wms.lots` y
  `wms.task_lines` (unida a `wms.tasks` por el tenant: líneas `line_status = 'Open'` de tareas `Planned`, `Ready`,
  `Assigned`, `InProgress`, `Blocked` o `NeedsRecovery` (T6: el picking abandonado con mercancía en la mano sigue abierto); un estado
  de tarea nuevo que todavía pueda confirmar entra en esa lista),
  `wms.incidents` (`tenant_id`, `variant_id` y `status IN ('Open', 'InReview')`: una novedad abierta puede escribir al ledger al
  resolverse, DA-51), `wms.outbound_order_lines` (unida a `wms.outbound_orders` por el tenant: `outbound_orders.status <> 'Cancelled'`
  y `line_status <> 'Cancelled'`; una variante con una línea de pedido de salida viva no se borra, T5 DA-37), y
  corre en la conexión del `PUT` de producto para quedar dentro de su transacción. Las tablas de `wms.*` de esa lista son un solo
  SQL (`WmsUsageSql`) que también sirve a `IVariantWmsUsageChecker`, la consulta del `DELETE` de producto (409
  `catalog.product.in_use`; spec 2026-12-11). Renombrar
  `variant_id` o una de esas tablas compila, y el `GET`, el `PUT` y el `DELETE` de producto responden 500 (`42703`). Sólo
  `ProductVariantDeletionApiTests` usa un doble del puerto; el resto de las pruebas de Catalog que leen o guardan un
  producto corre el checker real contra el esquema migrado y se cae con ese 500, que no se parece a la causa. Se cambia
  junto con el checker y sus pruebas: `CatalogVariantUsageCheckerTests` (que arma réplicas mínimas de las tablas, a
  mano: no siguen solas a la migración), `StockProbeTests.TheRealCheckerSeesAWmsMovementAgainstTheMigratedSchema` (y su gemela del `DELETE`,
  `TheRealWmsCheckerSeesWmsUseButNotQuotationLinesAgainstTheMigratedSchema`, y sus
  hermanas `…AnOpenAdjustmentLineAndALot…`, `…AnOpenTaskLine…`, `…AnOpenCountLine…`, `…AnOpenIncident…` y `…ALiveOutboundLine…`, más
  `CatalogRefusesToDeleteAVariantInANeedsRecoveryTask`) y las
  dos `TheCatalogUsageQueryFindsTheBackfilledVariant` (`VariantLinesMigrationTests`, `SaleLinesVariantMigrationTests`),
  que resuelven el checker real del contenedor y lo corren contra el esquema de las migraciones.
- **`LockNextCandidateAsync` (Wms, tareas) lee `wms.incidents.verification_task_id` y `reported_by` por nombre** para no ofrecerle a
  quien reportó una novedad el `Count` que la verifica (DA-45), y `FindOpenCountAsync` y el barrido leen `wms.task_lines` y
  `wms.tasks` por nombre de columna. Es SQL crudo dentro del mismo módulo: renombrar una de esas columnas compila y rompe el filtro
  o el barrido en ejecución. Las amarran `TaskCandidateQueryTests` y `TaskForwardCompatibilityTests`.
- **`CustomerMergeReferences` escribe en once esquemas por nombre.** La fusión de clientes conoce por nombre las tablas de
  quotations, pos, pipeline, messaging, billing, loans, support, ai, scheduling, projects y shopify: es SQL crudo en Bootstrapper sobre
  `quotations.quotations`/`orders.client_id`, `pos.sales.customer_id`,
  `pipeline.deals`/`deal_quotations`/`deal_orders`/`triage_decisions.customer_id`, `messaging.conversations.customer_id`,
  `messaging.campaigns.audience_customer_ids`, `billing.services`/`charges`/`customer_profiles.customer_id`,
  `loans.loans.customer_id`, `support.tickets.customer_id` (sin subir `version`, como el préstamo), `ai.tests.customer_id` (las pruebas
  del playground de agentes de IA; las sesiones siguen a su conversación), `scheduling.appointments.customer_id` (citas en
  cualquier estado, sin subir `version`), `projects.projects.customer_id` (proyectos en cualquier estado, sin subir `version` y sin tocar la foto
  `customer_name`) y `shopify.orders.qep_customer_id`, sobre la
  conexión del `CustomersDbContext` para quedar dentro de su transacción. Renombrar una de esas columnas compila y la fusión
  responde 500 (`42703`); como todo es una transacción, no fusiona nada. Lo amarran `CustomerMergeReferencesTests` (réplicas
  hechas a mano: no siguen solas a una migración) y `CustomerMergeAcrossModulesApiTests.TheRealAdapterRunsAgainstTheMigratedSchema`.
  Una tabla nueva que guarde un id de cliente vivo entra en `MoveAsync` y en esas dos pruebas, o la fusión la deja apuntando a un
  cliente inactivo. Y `merged_into_id` apunta siempre a un no fusionado: quien lea un fusionado sigue un solo salto.
- **`CatalogProductDeletionCleanup` escribe en `store.order_request_lines`/`order_requests` por nombre y enrola el
  `QuotationsDbContext` en la transacción de Catalog.** El borrado permanente de un producto (`DELETE .../catalog/products/{id}`)
  vive en Bootstrapper por la misma razón que `CustomerMergeReferences`: borra las líneas de las solicitudes de la tienda en
  `New` con SQL crudo (`request_id`, `variant_id`, `status`, `version`) y llama a `IQuotationVariantDeletion` de Quotations sobre
  la conexión del `CatalogDbContext` (`SetDbConnection` + `UseTransactionAsync`), todo envuelto en `CustomersWriteRaces.RunAsync`
  para que un deadlock o una falla de serialización sea 412 y no 500. Renombrar una de esas columnas compila y deja el `DELETE` del
  producto en 500 (`42703`/`42P01`); como es una transacción, no queda nada escrito. Lo amarran `ProductDeletionCleanupTests`
  (Quotations) y `ProductDeletionStoreCleanupTests` (Store), que resuelven el adaptador real y lo corren contra el esquema migrado.
  Tras confirmar, ese `QuotationsDbContext` queda apuntando a una transacción terminada: nada más en el scope debe usarlo.
- **`MarginReportSource` lee `quotations.order_items`/`orders` (`unit_cost`, `paid_at`), `pos.sale_lines`/`sales` y `catalog.products`/`product_variants` por nombre.** Renombrar una columna compila y deja `/reports/margin` en 500; lo amarra `MarginReportApiTests`. Una vía nueva a `FullPaymentReceived` pasa `OrderLineCosts` al dominio: si no, el pedido cuenta en el reporte con líneas «sin costo».
- **`OrdersReportSource` lee `quotations.orders`, `pos.sales` y, desde la tarjeta 666, `projects.project_charges` unida a
  `projects.projects` por nombre** (spec 2026-10-23). Es SQL crudo en Bootstrapper, un `UNION ALL` de las tres ramas
  (`ReportRowsSql`), porque son de `DbContext` distintos y EF no los une. De Proyectos lee `project_charges` (`id`, `tenant_id`,
  `project_id`, `number`, `status`, `currency`, `base`, `tax_amount`, `invoice_issued_on`, `invoiced_responsible_member_id`) y `projects` (`id`,
  `tenant_id`, `responsible_member_id`, `customer_id`). El asesor de un cobro es `COALESCE(invoiced_responsible_member_id, responsible_member_id)`
  (tarjeta 817, constante `ChargeAdvisor`): la columna congelada queda nula en lo que facture un pod viejo, y sin el respaldo esa venta se escondería
  del filtro y del ranking (y la fila no admite asesor nulo). La lista y el filtro de asesor, que es también el alcance, usan la misma constante. Un cobro es venta sólo con `status` en la lista **positiva** `Invoiced`/`Paid`
  (nombres sacados de `ProjectChargeStatus`): un estado nuevo de ese enum que sea venta se agrega a mano a la lista, y uno que
  no lo es no puede sumar por una lista negativa. La fecha de la venta es `invoice_issued_on`, nunca `paid_on`.
  Renombrar una columna de cualquiera de las tablas compila y deja `/reports/orders` y `/summary` respondiendo 500: lo amarran
  `OrdersReportPosApiTests`, `OrdersReportProjectApiTests` y las demás pruebas `OrdersReport*`, que corren contra el esquema migrado. Un estado nuevo de
  `PosSaleStatus` u `OrderStatus` que no sea venta tiene que entrar en `is_void`, o empieza a sumar en el resumen y a
  aparecer en el listado sin error (los dos filtran con `WHERE NOT r.is_void`; spec 2026-12-08). Y un filtro opcional
  nuevo se omite del texto cuando no viene, no se manda como parámetro nulo: PostgreSQL no tipa un `NULL` suelto
  (`could not determine data type of parameter`).
- **`QueueMetricsSource` lee seis tablas por nombre** (observabilidad fase 2, 2026-10-30): `messaging.webhook_deliveries`,
  `automation_inbox`, `message_media` (unida a `messages`), `campaign_recipients` (unida a `campaigns`),
  `platform.outbox_messages` y `shopify.webhook_deliveries`. Es SQL crudo en `src/Bootstrapper/Observability/`. Renombrar una
  columna compila y deja esa cola sin dato; si es `webhook`, dispara `QepQueueMetricsMissing`. Una cola nueva entra en
  `QueueNames`, en `QueueMetricsSourceTests`, en el dashboard y en las reglas de alerta. La edad mira sólo `attempts = 0`, y la de
  `automation` repite el `NOT EXISTS` de `AutomationInbox.ClaimAsync`: si cambias el reclamo, cambia también la lectura. En una
  prueba, el registro del tenant deja eventos sin despachar en `platform.outbox_messages`: ciérralos antes de esperar una cola vacía.
- **`CityCorrectionInsights` lee `quotations`, `customers`, `shopify`, `tenancy` e `identity` por nombre.** Es SQL crudo en
  Bootstrapper que alimenta los impactos y los contadores de la consola de ciudades. Renombrar una columna de cualquiera de esas
  tablas compila y deja respondiendo 500 (`42703`) a los dos `impact`, a `GET synonyms` y `GET unresolved/{id}`, y a `resolve`,
  `PUT synonyms/{id}` y `retry` **después** de confirmar su escritura (la respuesta lee los contadores): el cambio queda hecho
  aunque el cliente vea el 500. El recorrido (`POST backfill`) no lee este adaptador. Lo amarra `CityCorrectionInsightsTests`
  (en el proyecto de Shopify, que es el que sabe armar pedidos, clientes y huellas reales): una tabla o columna nueva que lea el
  adaptador entra ahí.
- **`PlatformUsageSource` lee `tenancy.tenants`, `messaging.messages` y `messaging.conversations` por nombre** (spec 2026-11-01). Es SQL crudo en
  Bootstrapper sobre la conexión de `MessagingDbContext`: una conversación cuenta una vez por canal si tuvo un entrante en vivo (`direction = 1`,
  `NOT imported`) desde el corte, y el canal sale de `conversations.channel`, no de la conexión. Renombrar una de esas columnas compila y deja
  `GET …/operator/usage` en 500 (`42703`); lo amarra `PlatformUsageApiTests`, que corre contra el esquema migrado. Si agregas un tipo de mensaje
  que no deba contar como actividad del cliente, tiene que quedar fuera de `direction = 1` o llevar `imported`, o infla el reporte sin error.
- **La migración `AddOperatorShifts` de Wms lee `tenancy.tenants.time_zone` por nombre** (spec WMS turnos §4.5, mismo precedente que
  `AddOrderDate` de Quotations): el `business_day` de los turnos que abre al desplegar sale del horario de la bodega o, sin horario, de la
  zona del tenant, dentro de un `DO` con guarda `to_regclass`, y lo que quede va con UTC. Ya aplicada no vuelve a correr; renombrar la
  columna sólo rompe una base nueva que la aplique después. La amarra `TheMigrationTakesTheBusinessDayInTheTenantZoneWithoutSchedule`.
- **`SupportThreadFeed` lee `messaging.messages` por nombre** (Soporte fase 2, plan 2026-11-15). Es SQL
  crudo en Bootstrapper sobre la conexión de `SupportDbContext`, igual que los demás lectores cruzados: renombrar `occurred_at`,
  `direction`, `imported` o `conversation_id` compila y deja el seguimiento del hilo sin vincular nada (el worker sólo loguea). Lo
  amarra `SupportBootstrapperAdaptersTests`, que corre el adaptador real contra el esquema migrado. Un entrante es `direction = 1` y
  `NOT imported`: un camino nuevo que escriba entrantes del cliente con otra marca los saca o los mete en Soporte sin error.
- **`SupportSurveyFeed` y `SupportAutoCloseFeed` leen `messaging.messages` por nombre** (`reply_to_message_id`, `kind`, `text`,
  `direction`, `imported`, `occurred_at`), y el segundo también `support.ticket_messages.state`. Renombrar una columna compila y deja la
  encuesta sin respuestas o el cierre automático cerrando antes de tiempo, sin error. Los amarra `SupportBootstrapperAdaptersTests`.
  `CustomerDeletionReferences` suelta los cuatro ids de mensaje de `ticket_surveys` (`message_id`, `rating_message_id`,
  `comment_message_id`, `prompt_message_id`): una columna nueva con un id de mensaje en `support.*` entra ahí.
- **Borrar clientes escribe en muchos esquemas por nombre** (spec 2026-11-10; `src/Bootstrapper/CustomerDeletionReferences.cs`, igual que
  `CustomerMergeReferences`). Toca `messaging` (conversaciones y todo lo que cuelga: mensajes, adjuntos, mensajes programados,
  `automation_inbox`, destinatarios de campañas con `customer_id` en `NULL`, `audience_customer_ids`), `automations`
  (`conversation_runs`, `run_units`, `http_calls`), `ai` (`sessions`, `turns`, `model_jobs` y `tool_calls` de sus conversaciones, y las
  `tests` del playground que fijaron al cliente con sus trabajos; `tool_calls` guarda sus pedidos y cotizaciones, y `usage_records` se
  queda porque es el consumo pagado), `pipeline` (`deals`, `deal_stage_history`, `deal_quotations`, `deal_orders`,
  `triage_decisions`; `origin_conversation_id` de otros negocios a `NULL`), `pos.sales`, `shopify.orders`, `billing.customer_profiles`
  y `geography.unresolved_city_occurrences`. Si una tabla nueva guarda un id de cliente, hay que agregarla ahí; lo fijan
  `CustomerDeletionAcrossModulesTests` (Customers.IntegrationTests) y los dobles de `CustomerWriteDoubles`. Bloquean el borrado
  cotizaciones, pedidos, préstamos, contratos de servicio (y sus cobros), tickets de soporte (`support.tickets.customer_id`, motivo
  `supportTickets`, en cualquier estado: también uno cerrado), citas de la Agenda (`scheduling.appointments.customer_id`, motivo
  `schedulingAppointments`, en cualquier estado: también una cancelada, PD-6; la salida es la fusión, que las mueve sin subir `version`)
  proyectos (`projects.projects.customer_id`, motivo `projects`, en cualquier estado: un proyecto en blanco no tiene cotización que proteja al
  cliente; la salida es la fusión, que los mueve sin subir `version`) y una conversación bloqueada. Los amarran `CustomerMergeReferencesTests`
  (réplicas de `scheduling.appointments` y `projects.projects`), `CustomerMergeAcrossModulesApiTests.TheRealAdapterRunsAgainstTheMigratedSchema`,
  `ADeleteIsBlockedByAnAppointmentInAnyState` y `CustomerDeletionAcrossModulesTests.EachBlockerIsFound` (filas `project`).
- **`TenantDeletionPendingData` ya no lee ninguna tabla ni cuenta nada** (spec 2026-12-10 §2.7): con la rebanada 4 nómina, RRHH,
  préstamos, contratos de servicio (`billing`) y bodega tienen su purgador, la lista pendiente quedó vacía y `CountAsync` devuelve
  ceros sin consultar (`PayrollPeriods` lo cuenta `PayrollTenantDataPurger`; los conteos de ventas, catálogo y conversaciones, cada
  purgador; si el adaptador siguiera contándolos, la vista previa los sumaría dos veces). El adaptador se conserva como red: **una
  tabla nueva con `tenant_id` sin purgador entra ahí** (`new("esquema", "tabla")`) y la eliminación de una empresa con filas en ella
  responde 422 `tenancy.tenant.deletion_unsupported_data`. Desde ese momento vuelve a leer por nombre: renombrar o quitar esa tabla
  o columna compila y deja la solicitud y el proceso en error (`42P01`/`42703`). Lo amarran `TenantDeletionPendingDataTests` y
  `TenantDeletionCoverageTests` (`NoTableIsPendingAnyMore` falla mientras haya algo en la lista).
  Ya no hay **condición parcial** de `integrations.connections`: `IntegrationsTenantDataPurger` borra todas las conexiones de la
  empresa, de cualquier `provider_key`, y los `shopify_installs` que inició (`initiated_tenant_id`). La baja en el proveedor (Meta,
  Shopify) es de la rebanada 5; lo que esos proveedores sigan mandando lo descarta la guarda de eliminación (`tenancy-y-servicios.md`).
  La amarra `AConnectionOfAnyProviderNoLongerBlocks`.
- **`ShopifyConnectionDirectory` y la guarda de eliminación.** El adaptador lee rutas y conexiones de Integrations por sus puertos y,
  desde el spec 2026-12-09, pregunta `ITenantDeletionState` en `OperationalTokenAsync`: la conexión de una empresa con la eliminación
  pedida sale no operativa (sin token) y `ListOperationalAsync` no la lista. La ruta sigue saliendo para que el webhook la descarte con
  `tenant_deleted`. Lo amarran `ConnectionDirectoryOfATenantBeingDeletedIsNotOperational` y
  `ShopifyTenantDeletionIntakeTests.AnOperationalConnectionOfATenantBeingDeletedIsNotOperational`.
- **`TenantOutboxPurge` lee `audit.inbox_messages`, `identity.inbox_messages`, `messaging.inbox_messages`, `buyers.inbox_messages` y
  `storage.inbox_messages` `(consumer, message_id, processed_at)` por nombre** (tarjeta 720), más `audit.entries (tenant_id, actor_id,
  action, resource_type, resource_id, occurred_at)` y `platform.outbox_messages (id, event_name, payload)`. Es SQL crudo en Bootstrapper
  sobre la conexión del `TenancyDbContext`, y repite como literales los nombres de evento y de consumidor:
  renombrar una columna compila y deja la purga fallando (`42703`, sólo en el log); renombrar un consumidor deja sus filas retenidas
  para siempre, y renombrar un evento las borra sin esperar. Lo amarran `TenantOutboxPurgeTests` (esquema migrado) y
  `TenantDeletionApiTests.TheDeletedTenantEndsWithNoOutboxRows` (los consumidores de Audit e Identity de verdad).
- **`ProjectsSiigoCodes` lee `siigo.variant_links (tenant_id, variant_id, siigo_product_code, linked_at)` por nombre** (spec 2026-12-15,
  tarjeta 487). Es SQL crudo en Bootstrapper sobre la conexión del `SiigoDbContext` (los `DbSet` de Siigo son internos y Projects no ve
  Siigo), con `DISTINCT ON (variant_id) ... ORDER BY variant_id, linked_at DESC`: un tenant puede tener varias conexiones de Siigo y
  gana el vínculo más reciente. Renombrar una de esas columnas compila y deja `GET /projects/service-types` en 500 (`42703`) en todo
  tenant con el módulo `invoicing` prendido; lo amarra `ServiceTypesApiTests.TheSiigoCodeComesFromTheMostRecentVariantLinkWithTheInvoicingModuleOn`,
  que inserta dos conexiones y dos vínculos contra el esquema migrado.
- **`InvoicingOpenInvoiceCheck` lee `invoicing.invoices (tenant_id, order_id, status)` por nombre** (spec 2026-12-15 facturas y
  tandas). Es SQL crudo en Bootstrapper sobre la conexión del `InvoicingDbContext`; renombrar una de esas columnas compila y deja en
  500 la marca manual y la anulación del pedido. Lo amarra `SiigoInvoiceApiTests.TheRealStatusAdapterSeesOpenInvoices`. La lista de
  estados va también en el filtro de `IX_invoices_tenant_order_kind` y de `IX_invoices_tenant_project_charge` (el que impide dos
  facturas vivas de un mismo Cobro de proyecto) y en `Invoice.IsLive`. La factura de un Cobro no tiene `order_id`, así que esta
  consulta no la ve y no bloquea ningún pedido.
- **`IntegrationsConnectionInvoiceUsage` lee `invoicing.company_providers (tenant_id, connection_id, company_id)` e
  `invoicing.invoices (tenant_id, connection_id, status)` por nombre** (spec 2026-12-15 cambiar de proveedor). Es SQL crudo en
  Bootstrapper sobre la conexión del `IntegrationsDbContext`; renombrar una de esas columnas compila y deja en 500 (`42703`) el
  `DELETE` de toda conexión y la edición de credenciales de Siigo. Lo amarran `DeleteConnectionWithInvoicesApiTests` y
  `SiigoAccountChangeApiTests`, contra el esquema migrado. La lista de estados es la de `Invoice.IsLive`. Desde el spec 2026-12-16
  `ListLatestIssuedIdsAsync` lee además `provider_key`, `provider_invoice_id` y `created_at` de `invoicing.invoices` (lo amarra
  `SiigoAccountChangeApiTests`).
- **`IntegrationConnectionReferenceLock.Protocol.Exists` lee `integrations.connections (tenant_id, id)` por nombre** (spec 2026-12-16):
  lo usa `InvoicingUnitOfWork` al asignar una conexión. Renombrar esas columnas compila y deja en 500 (`42703`) todo guardado de una
  asignación con conexión. Lo amarran `DeleteConnectionWithInvoicesApiTests` (la mitad del escritor de la carrera) y las clases que
  asignan por `PUT …/provider`, contra el esquema migrado.
- **La migración `MoveInvoicesFromSiigo` mueve `siigo.invoices`, `siigo.invoice_batches` y `siigo.invoice_batch_items` a `invoicing`
  por nombre** (mismo spec), después de las migraciones de Siigo y con guardas que abortan sin cambiar nada. La amarran
  `InvoiceMoveMigrationTests`. El reclamo del `InvoiceBatchWorker` y `QueueDoorbellInterceptor` nombran
  `invoicing.invoice_batch_items`.
- **La migración `MoveCallFailuresFromSiigo` mueve `siigo.call_failures` a `invoicing` por nombre y renombra `siigo_invoice_id` a
  `provider_invoice_id`** (spec 2026-12-16), después de las migraciones de Siigo y con guardas que abortan sin cambiar nada. La amarra
  `CallFailureMoveMigrationTests`.
- **La migración `AddRoleRateCurrency` (Projects) lee `tenancy.tenants (id, default_currency)` por nombre** (spec 2026-12-22, tarjeta 713): escribe `projects.roles.currency` de cada rol desde la moneda de su empresa, sólo donde está en `NULL`, con guarda `to_regclass('tenancy.tenants')`. Ya aplicada no vuelve a correr; renombrar esas columnas compila y rompe un despliegue nuevo. La amarra `ProjectRoleRatesMigrationTests`.
- **La migración `AddBasePriceListsForWholesaleTenants` (Catalog) lee `tenancy.tenant_modules (tenant_id, module_key, status)` y
  `tenancy.tenant_deletions (tenant_id)` por nombre** (spec 2026-12-18, maestros por defecto), con guardas `to_regclass`. La amarra
  `BasePriceListBackfillMigrationTests`, que crea réplicas a mano de las dos tablas.
- **Cuatro lectores leen también `quotations.quotations.deleted_at`** (tarjeta 604, borrado lógico de cotizaciones): `CatalogVariantUsageChecker` (la línea de una eliminada no cuenta como uso de la variante), `CompanyUsageChecker` (no hace usada a su compañía), `CustomerDeletionReferences` (no bloquea borrar su cliente) y `CustomerMergeReferences.CountAsync` (la vista previa de la fusión no la cuenta; `MoveAsync` sí la mueve, para que ninguna fila apunte a un cliente fusionado). Renombrar la columna compila y rompe en ejecución con `42703`. Las réplicas a mano de `CatalogVariantUsageCheckerTests`, `CompanyUsageCheckerTests` y `CustomerMergeReferencesTests` la declaran, y las gemelas contra el esquema migrado (`CompanyDeletionApiTests.TheRealUsageCheckerRunsAgainstTheMigratedSchema`, `CustomerMergeAcrossModulesApiTests.TheRealAdapterRunsAgainstTheMigratedSchema`, `VariantLinesMigrationTests.TheCatalogUsageQueryFindsTheBackfilledVariant`) las amarran. `QuotationsReportSource` la lee por LINQ y la ata el compilador.
- **Cinco lectores leen `quotations.orders.deleted_at`** (tarjeta 606, borrado lógico de pedidos): `OrdersReportSource` (la rama de pedidos, con el filtro como texto constante), `CatalogVariantUsageChecker`, `CompanyUsageChecker`, `CustomerDeletionReferences` y `CustomerMergeReferences.CountAsync` (`MoveAsync` sí mueve los eliminados). Renombrar la columna compila y rompe en ejecución con `42703`. Las réplicas a mano de `CatalogVariantUsageCheckerTests`, `CompanyUsageCheckerTests` y `CustomerMergeReferencesTests` la declaran; las gemelas contra el esquema migrado son las del punto anterior. `AiOrderStatusReader` y `OrderDeletionBlockers` leen por EF tipado y los ata el compilador.
- **`AiDelegationSweep` lee `tenancy.tenant_deletions (tenant_id)` por nombre** (tarjeta 600): el `SELECT` de las delegaciones huérfanas
  suma `NOT EXISTS` sobre esa tabla (cualquier fila, en cualquier estado, como `TenantDeletionStateReader`) antes del `LIMIT`, para no
  interrumpir ni encolar `ReleaseRun` de una empresa con la eliminación pedida (la señal sale de la misma sentencia `FROM interrupted`,
  así que el `NOT EXISTS` cubre las dos). Lo amarran dos pruebas de `AiSessionSweeperTenantDeletionTests`:
  `AnOrphanDelegationOfATenantBeingDeletedIsNotInterrupted` (la delegación sigue `Live` y no se encola su `ReleaseRun`, con una
  conversación real que no la apunta y la otra empresa como control) y
  `ManyOrphanDelegationsOfATenantBeingDeletedDoNotHoldBackTheOthers` (un lote lleno de esa empresa no retrasa a la otra).
- **`OrderDeletionGate` (Pipeline, tarjeta 719) lee `platform.outbox_messages` por nombre** (`correlation_id`, `event_name` y `payload`,
  con la propiedad `tenantId`): el `quotations.order.deleted.v1` de un pedido es la marca de «eliminado» del embudo. Renombrar una columna
  compila y deja los eventos `order.created`, `converted` y `order.deleted` reintentándose con `42703`. Renombrar el evento, cambiar el
  formato de `correlation_id` (id del pedido, formato «D») o la propiedad `tenantId` del payload no falla: la marca deja de verse y un
  `created` tardío vuelve a enlazar un pedido eliminado. Lo amarran `QuotationEventsWorkerTests` (contra el esquema migrado, con filas
  sembradas a mano) y `OrderDeleteApiTests.DeletingWritesTheAuditEntryAndTheDeletedEvent` (lo que escribe el publicador).
- **`InboxClaims.FairBatch` (BuildingBlocks) lee `platform.outbox_messages` por nombre** (`event_name`, `correlation_id`,
  `occurred_at`, `id`; spec 917). La usa el consumidor `quotations.catalog-events`. Renombrar una de esas columnas compila y deja el
  lote fallando en cada pasada; la amarra `GenericClaimedOutboxConsumerTests.AFairBatchStartsWithTheOldestOfEachCorrelation`.
