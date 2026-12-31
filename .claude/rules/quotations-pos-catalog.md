---
paths:
  - "src/Modules/Quotations/**"
  - "tests/Modules/Quotations/**"
  - "src/Modules/Pos/**"
  - "tests/Modules/Pos/**"
  - "src/Modules/Catalog/**"
  - "tests/Modules/Catalog/**"
  - "src/Modules/Reporting/**"
  - "tests/Modules/Reporting/**"
  - "src/BuildingBlocks/**/SnapshotText.cs"
  - "src/BuildingBlocks/**/PublicLinkTokens.cs"
  - "src/BuildingBlocks/**/RichText/**"
  - "src/Modules/Notifications/**/*Format*"
  - "src/Modules/Notifications/**/InApp/RestaurantPushConsumer.cs"
  - "src/Modules/Tenancy/**/*Format*"
---

# Cotizaciones, pedidos, POS y catálogo

Reglas de `qep-backend` que no se deducen leyendo el código. Se cargan solas al leer o editar un
archivo que coincide con `paths` (arriba). Las reglas generales están en [`CLAUDE.md`](../../CLAUDE.md).

- **`Pos` necesita la capacidad `pos` y no viene con el signup.** `GrantDefaultModulesOnSignup`
  concede siete módulos (los seis base y `shopify`) sin `pos`, así que en un tenant nuevo todo `/pos/*`
  da 403 aunque el rol tenga los permisos: se prende con la fila de `tenancy.tenant_modules` (spec de entitlements,
  «Operación»). En pruebas, `PosApiHarness.EnablePosAsync`. Y `cashier` ya no es una clave reservada: es un rol
  sembrado en cada tenant, que el tenant puede editar o borrar (spec 2026-11-25, roles por tenant).
- **El consumidor `quotations.customer-events` (spec 901) relee al cliente y guarda un borrador por vez**, cada uno en su propio
  scope y su propia transacción, con `FOR UPDATE` sobre la fila antes de leer (`IQuotationRepository.LockAsync`, también cuando no
  hay cambio): sin él, quien no ve cambio no sube la versión y otro guarda encima datos viejos. Además un conflicto de versión reintenta el mensaje sin deshacer los demás, y por eso `SyncCustomerTaxData` tiene que seguir
  devolviendo `null` al aplicar dos veces. Conserva la foto de la tasa que el cliente mantiene (y el porcentaje municipal editado),
  no rehace toda la fuente ni recalcula descuentos. Sólo entran los borradores de `FollowsLiveData`, que repiten en sus consultas
  `ListDraftIdsFollowingCustomerAsync` y `DraftCatalogRefreshQueue.EnqueueAsync`: si cambia una, cambian las tres.
- **Quien escribe un borrador toma primero el candado del cliente y después lo lee** (spec 902):
  `IQuotationsUnitOfWork.HoldCustomerReferenceAsync` dentro de su transacción, y el consumidor toma el exclusivo antes de listar. Un
  camino nuevo que cree un borrador o le copie datos de la ficha hace lo mismo, o puede quedar con los datos viejos. Si el
  cliente salió de una cotización cargada antes del candado, se relee `client_id` con él tomado (`FindHeaderAsync`): la fusión no
  sube la versión. Un escritor que repite llamadas en un mismo scope usa un scope por llamada (`AiQuotationDrafts`), por
  `QuotationRequestMemo`.
- **Los borradores siguen el precio y el impuesto del catálogo** (spec 903). El aviso sale de `CatalogUnitOfWork.SaveChangesAsync`,
  no de los handlers: un camino nuevo que cambie un precio o un impuesto tiene que guardar por ahí (un `ExecuteUpdate` o SQL crudo
  no publica y los borradores quedan viejos). Una propiedad nueva que influya en el precio de una línea se agrega a
  `CatalogPricingChanges.Collect`, comparando valor original contra actual (no el estado de EF: un `PUT` recrea las escalas aunque no
  cambien). En `CatalogPricingApplier` la regla de redondeo se aplica **antes** de fijar precios; después sería redondear dos veces.
  El `correlation_id` del aviso tiene que ser el tenant (también en un script que lo deje a mano): el consumidor reparte el lote por
  él (spec 917). Y un mensaje de todo el tenant lee la lista de los que termina **antes** de encolar: leída después, podría incluir un
  cambio que llegó cuando los borradores ya se habían encolado, y se perdería.
- **El envío por WhatsApp de una cotización o un pedido toma un lease de `quotations.document_send_leases`** (spec
  2026-12-11): `IDocumentSendLeases` en una tabla aparte, no en el agregado, porque tomarlo no puede subir
  `Quotation.Version` ni `Order.Version` (enviar un pedido no cambia su versión) y las dos tablas tienen lectores con SQL
  crudo que listan columnas. Un segundo «Enviar» a la vez es 409 `quotation.send.in_progress` / `order.send.in_progress`, fuera
  del `try` y sin anotar falla. El `finally` lo suelta con `CancellationToken.None`. **Lo que sigue a que el proveedor aceptó el
  mensaje** (`delivered`) guarda con `CancellationToken.None`, y si falla (la base o el 412) responde 422
  `quotation.send.unrecorded` / `order.send.unrecorded` con la original como `InnerException`, nunca `*.send.failed`. Una
  prueba de integración que retiene el envío usa el freno de `RecordingWhatsAppSender` (`HoldSends` / `ReleaseSends`) con su
  propio préstamo (`RentAsync`): el pool lo suelta al devolver el par.
- **El payload de los eventos de Quotations es contrato con Pipeline** (spec 2026-10-13 §4.5).
  `QuotationLifecycleEventPublisher` escribe `quotations.quotation.sent.v1`, `…converted.v1`, `…deleted.v1` (tarjeta 604: sólo
  `tenantId`, `quotationId` y `occurredAt`; Pipeline quita el vínculo) y
  `quotations.order.cancelled.v1` con campos camelCase, y `QuotationEventPayloads` los lee por nombre: renombrar
  un campo compila, pasa las pruebas de Quotations y deja los mensajes marcados como procesados sin efecto. Se
  cambia en los dos lados, y en `QuotationEventPayloadsTests`. Pipeline lee las conversaciones de Messaging por
  `MessagingDbContext` desde Bootstrapper (`PipelineConversationDirectory`), como Reporting lee Quotations: no
  por un puerto de Messaging. `quotations.order.deleted.v1` (tarjeta 606: `tenantId`, `orderId`, `quotationId` nullable,
  `version` del pedido y `occurredAt`) lo leen Pipeline (`TryReadOrderDeleted`) y el inventario básico del WMS
  (`InventoryEventPayloads`, como anulación).
- **Eliminar un pedido es un borrado lógico (`deleted_at`, tarjeta 606) y todo lector nuevo de `quotations.orders` lo excluye.**
  `OrderRepository` parte de la consulta privada `Live`; el purgador (conteo), `AiOrderStatusReader` y los lectores en SQL crudo
  filtran `deleted_at`. Quedan sin filtro, a propósito: `FindByExternalKeyAsync`, `CountBySourceSinceAsync` y `ClearBrowserIpAsync`
  (idempotencia, tope diario y privacidad ven todas las filas), `ListByWholesaleBuyerAsync`, `WholesaleDistributorOrders` y
  `LinkStoreOrdersByBillingEmailAsync` (`Wholesale` y `Store` no se eliminan), `ListPaymentProofFilesInUseAsync` y el conteo
  `Payments` del purgador (un eliminado no tiene comprobantes), `MarginReportSource` (no tiene pago), `CityCorrectionInsights`
  (pedidos de Shopify), `CustomerMergeReferences.MoveAsync` (ninguna fila queda apuntando al cliente fusionado), la purga y la
  retención, y `DeletedVariantLineStore.BackfillProductSnapshotsAsync`. También `FindNumbersAndClientsAsync` (tarjeta 719): las
  filas de facturación (historial de tandas, aviso de facturas abiertas) conservan el número y el cliente de un pedido eliminado; sirve
  para mostrar, nunca para decidir si el pedido existe. `Order.CanBeDeleted` es `Quotation` o `Manual`, sin
  eliminar e intacto (abierto, `PaymentPending`, sin comprobantes, sin preparar y sin facturar), la misma condición de
  `CanBeCancelledByBuyer`. Lo que sólo saben otros módulos se pregunta por `IExternalInvoiceStatus` y por
  `IOrderDeletionBlockers` (guía viva de Coordinadora o pedido `HandedToOutbound`; una reserva sola no bloquea). El 409
  `quotations.order.not_deletable` gana sobre el 412.
- **Un pedido tiene datos propios y puede no tener cotización** (spec 2026-10-15). `Order` lleva cliente,
  asesor, cuenta de cobro, partes, líneas y totales; `QuotationId` es opcional y `Source` dice de dónde nació
  (`Quotation`, `Manual`, `Shopify`). Convertir **copia**: la cotización `Converted` queda congelada y editar un
  pedido editable edita `order_items`, nunca `quotation_items`. Un pedido sin sesión se crea sólo por
  `IExternalOrderWriter` (acepta cliente incompleto); el manual exige cliente completo con CUC. Los eventos
  `quotations.order.created.v1` y `order.cancelled.v1` llevan `source` y `quotationId` nullable: Pipeline los lee
  por nombre y guarda la foto en `pipeline.deal_orders` (un `order.created` **con** cotización no hace nada: ya
  actuó el `converted`). `Observaciones` del Excel sale de `Order.Notes`, que es un solo campo al
  convertir (el `notes` del cuerpo la reemplaza; `null` hereda las de la cotización; `""` la deja vacía; nunca se
  concatenan). Un `INSERT` a mano en `quotations.orders` (siembras, pruebas) tiene que llenar las columnas propias
  y copiar `order_items`/`order_parties`: son `NOT NULL` desde `AddOrderOwnData`.
- **La entrega de un pedido se edita; «el pedido no edita sus partes» (H5) quedó revertido sólo para la entrega** (spec
  2026-11-24 §10, owner). `PUT /orders/{id}` y su preview aceptan `delivery` (ausente conserva), en todo origen y mientras el
  pedido no esté facturado ni preparado (`deliveryEditable` = `IsEditable`). `Order.SetDelivery` va **antes** de la
  facturación, las retenciones, el envío y el recálculo del pago: el envío se resuelve contra la recogida nueva, y pasar a
  recoger limpia el envío y la contraentrega dentro del agregado, así que la fila y la auditoría `shipping_changed` se
  calculan contra el envío de antes de la entrega. Con `delivery` en el cuerpo, los handlers llaman
  `EnsureDeliveryEditable` antes de la guarda `not_editable`, o el motivo exacto no sale nunca.
- **Un `FromSql` crudo debe listar todas las columnas mapeadas de la entidad.** El `SELECT … FOR UPDATE` de
  `QuotationSettingsStore` no se puede componer (EF lo envolvería en una subconsulta), así que EF no completa
  las columnas que falten: al agregar `freight_tax_rate_id` a `tenant_quotation_settings`, guardar el mínimo de
  compra dio 500 hasta que se sumó al `SELECT`. Al extender una tabla, busca los `FromSql` que la leen.
- **Al agregar una columna al catálogo del Excel de pedidos, revisa los encabezados de las fijas de la semilla.**
  Una columna nueva cuyo encabezado choca con una visible del layout guardado nace oculta en silencio, sin
  error: la regla de choque está en
  [README § Columnas del Excel de pedidos](../../README.md#columnas-del-excel-de-pedidos-por-tenant-homologación).
- **Un `bool` con default `true` en la base lleva `ValueGeneratedNever`** (`OrdersExportLayout.IncludePhoneDialCode`, spec
  2026-11-25). Con sólo `HasDefaultValue(true)`, EF puede omitir un `false` al insertar y la base guarda `true`, sin error. Y una
  columna de teléfono nueva del Excel de pedidos pasa por `phoneText` en `OrdersExportProcessor.RowsFor`, o ignora el
  interruptor del indicativo.
- **La variante por defecto lleva el id del producto, y el relleno de `variant_id` depende de eso** (spec 2026-10-20 §8).
  `Product.Create` le da a la primera variante el id del producto —también al crear con opciones—, y `AddProductVariants`
  hizo lo mismo con cada producto que existía. Por eso `AddVariantToLines` (Quotations) y `AddVariantToSaleLines` (Pos)
  rellenan con `variant_id = product_id` sin consultar `catalog`, que es otro esquema y otro `DbContext`. No cambies
  `Create` para que estrene un id: las pruebas que mandan el id del producto como `variantId` dejan de valer en silencio.
  Al revés tampoco sirve: `variant_id = product_id` **no** dice que la variante sea la por defecto (un producto con
  opciones también tiene una con ese id); eso lo dice `OptionIds` vacío, y fuera de Catalog no se ve.
- **Un `INSERT` a mano en `quotation_items`, `order_items` o `sale_lines` necesita `variant_id`.** Es `NOT NULL` sin default
  desde `AddVariantToLines` y `AddVariantToSaleLines`, y va junto con el `product_id` **de esa variante**. Del lado de
  Catalog, `catalog.products` ya no tiene `code` y `catalog.product_prices` se une por `variant_id`: un SQL que lea el
  catálogo pasa por `catalog.product_variants` (precedente: `ExportLoadSeeder`). Las pruebas de migración que siembran
  **antes** de esas migraciones no lo llevan: la migración lo rellena.
- **Un cuerpo crudo con `productId` ya no sirve en las líneas.** Las de cotización, pedido y POS (`AddQuotationItemRequest`,
  `BatchQuotationItemAdditionRequest`, `QuotationEditItemRequest`, `OrderItemAdditionRequest`, `OrderEditItemRequest`,
  `PosSaleLineRequest`, `PosPreviewLineRequest`) llevan `variantId`, y la copia de escalas `sourceVariantId` /
  `targetVariantIds`. Un objeto anónimo con `productId` se deserializa con `VariantId = Guid.Empty` y responde `422
validation.failed` por el `VariantId` vacío, con la clave según la ruta: `variantId` en `POST /quotations/{id}/items`,
  `toAdd[i].variantId` en el batch y en `POST /orders/{id}/items`, `items[i].variantId` en las listas completas
  (alta, guardado y preview de cotización y pedido) y `lines[i].variantId` en el POS. Una variante repetida en una lista
  completa sale en `errors.items`, sin posición. El síntoma es una prueba que esperaba `Created`, no un error de nombre
  de campo. Los records tipados se arreglan solos; el barrido es por `new { productId` y por JSON literal.
- **Borrar una variante es explícito: `deletedVariantIds`. Omitirla del `PUT` responde `catalog.variant.missing_in_request`.**
  No lo «simplifiques» a «la que no viene se borra» (era lo que pedía el plan, y el spec §6 lo corrigió): la tabla de
  variantes llega a 2.048 filas y el formulario la pagina, así que una fila ausente puede ser una página que no se
  mandó. La listada se borra si ninguna línea la usa y se desactiva si alguna sí; borrarla se lleva su historial de
  precios por `CASCADE`.
- **La regla de recorte de la foto del nombre vive en `BuildingBlocks.Domain/SnapshotText.cs`.** El nombre visible de una
  variante pasa de los 200 de `product_name` (producto de 200 más hasta tres valores de 60), y
  `QuotationProductSnapshot` y `PosSaleLine` lo recortan con `SnapshotText.Fit` (200 con «…», sin partir un par
  sustituto). No copies la regla en un módulo —la copia de Pos ya se retiró una vez—: Quotations y Pos no se ven entre
  sí, y dos copias divergen sin que nada se ponga rojo. Ensanchar la columna es una migración en cada módulo más su
  constante (`QuotationProductSnapshot.NameMaxLength`, `PosSaleLine.ProductNameMaxLength`).
- **El respaldo colombiano del formato regional vive en tres copias que se cambian juntas** (spec 2026-10-23, D-R5), porque los
  módulos no se ven entre sí: `RegionalNumberFormat`/`RegionalDateFormat` (`Modules.Tenancy.Application`),
  `EmailRegionalFormat.Colombian` (`Modules.Notifications.Application`, que no ve Tenancy) y `QuotationPdf.LegacyNumberFormat`
  (dominio de Quotations: el formato con el que se supone generada una fila de `quotation_pdfs` con `number_format` nulo). Cambiar
  `TenantNumberFormats.CommaDecimal` sin la del dominio compila y regenera en silencio todos los PDF guardados de los tenants
  colombianos en el siguiente export. Las amarran `EmailRegionalFormatTests.ColombianMatchesTheTenancyFallback` y
  `QuotationPdfTests.ALegacyPdfWithoutFormatCountsAsCommaDecimal`. Y el historial de cambios es texto congelado: un tenant que
  cambia de formato ve las filas viejas con el anterior, y eso no es un bug.
- **`OrdersExportProcessor` no lee el formato del tenant, a propósito** (D-R8): la hoja del pedido la importa el ERP.
  «Unificarlo» con el Excel de cotizaciones compila, pasa sus pruebas unitarias y rompe la importación en silencio. La amarra
  `OrderExportApiTests.TheErpSheetIgnoresTheTenantRegionalFormat`.
- **La regla de redondeo de un documento vive en dos columnas nullable, y `null` es `PriceRounding.LegacyFor`** (spec 2026-10-27).
  `LegacyFor` tiene el literal `"COP"` porque BuildingBlocks no ve el catálogo; `TheLegacyRuleMatchesTheDefaultForEveryCatalogueCurrency`
  la amarra a `PriceRoundingDefaults.For`. Una moneda nueva con otros decimales pone roja esa prueba: decide ahí si los documentos viejos
  de esa moneda se leen con la regla vieja. La regla sólo baja al documento en `QuotationPricingRecalculation`/`OrderPricingRecalculation`
  (`UsePriceRounding`); un camino nuevo que rehaga líneas sin pasar por ahí calcula con la regla guardada, no con la vigente. Los pedidos
  externos nunca toman la del tenant.
- **Que un documento quepa en sus columnas lo comprueba `EnsureAmountsFit()` de `Quotation` y `Order`, con el resultado ya completo** (tarjeta
  753): al final de los dos `ApplyAsync` del recálculo, de `ProjectPricingApplication`, de `ProjectApprovalApplication` y de `PublicProjectApprovals.ApplyLinkApproval`, y como red en
  `QuotationsUnitOfWork.SaveChangesAsync`. `QuotationEditsApplication` usa `RecalculateAsync` (sin la comprobación) y llama
  `EnsureAmountsFit()` al final, con los porcentajes de retención y la UVT ya puestos. No va en `RecalculateTotals`: corre en cada paso de una edición, y rechazaría un total intermedio
  de un guardado cuyo resultado sí cabe. Lo que entra (cantidad, precio unitario, envío, comprobante) se revisa al entrar, antes de
  multiplicar (`DocumentAmountLimits`). Un camino nuevo que cambie importes no la llama a mano si `ApplyAsync` es lo último que los mueve; si no, la llama.
- **`quotation.typ` nunca hace `eval` de datos del tenant** (spec 2026-11-16, contenido del PDF). Las secciones configurables llegan
  como árbol de bloques (`RichTextHtmlReader`) y la plantilla inserta cada texto como cadena; armar markup de Typst con texto del
  tenant, o pasarle el HTML, abre inyección en el PDF. Lo amarran `TheTemplateNeverEvaluatesData` y
  `TheTemplateCompilesWithTypstSyntaxInSectionText`. Y un dato nuevo que el PDF imprima desde la configuración del tenant entra
  en el fingerprint de `QuotationPdfSectionsBuilder.Fingerprint`, o el PDF cacheado de la cotización no se regenera al cambiarlo.
- **El saneador de HTML vive en `BuildingBlocks.Infrastructure/RichText` y lo comparten Soporte y Quotations.** La lista de
  etiquetas y esquemas existe una sola vez: ensancharla cambia lo que aceptan los documentos legales del portal **y** el PDF de
  cotizaciones, y el lector de bloques tiene que saber pintar toda etiqueta nueva o la plantilla la pierde en silencio.
- **Un precio de venta se lee por `IPriceListPricing`, nunca de `variant.Prices`** (spec 2026-11-22, listas de precios por canal).
  `variant.Prices` es el precio **base**; el que cobra cada canal sale de la lista asignada (`catalog.channel_price_lists`) con
  `PriceList.PriceFor`. `PosProductLookup`, `StoreCatalogReader` y `QuotationProductPricingLookup` arman un `PriceBook` por
  request. Un adaptador nuevo que lea `CatalogVariantReads.PricesOf` o `variant.PriceIn` para vender compila, pasa sus pruebas sin
  lista y cobra el base en un tenant con lista. El canal de Quotations sale del origen del pedido (`QuotationPriceChannels.For`):
  la tienda y la edición de un pedido `Store` usan `Store`; el resto, `Quotations`. Y un precio fijo sólo reemplaza (D-2): sin
  precio base en la moneda no hay precio, por eso los filtros SQL «tiene precio en la moneda» siguen valiendo.
- **Cambiar `quotation.typ` no regenera ningún PDF ya emitido.** `QuotationPdf.IsStaleFor` compara `Quotation.Version`, el logo del
  tenant, el formato numérico y la huella de las secciones configurables, pero **la plantilla no está en la clave de caché**: toda
  cotización con fila en `quotation_pdfs` sigue sirviendo el objeto viejo de R2 hasta que alguien la edite (cualquier edición sube
  la `Version`). Para ver un cambio de plantilla, usa una cotización nueva o edita una; antes de concluir que el render está mal,
  descarta esto (2026-09-10: se rediseñó la plantilla y en la app salía el diseño viejo). Cerrarlo de raíz exige una versión de
  plantilla en la clave (columna y migración) y sigue abierto. Excepción con precedente (tarjeta 554): la
  huella también lleva la marca de líneas ocultas de una cotización con plan que oculta el precio de las fases
  (`Quotation.PdfHidesItems`); un sufijo condicional en `QuotationPdfSectionsBuilder.Fingerprint` es el camino para
  regenerar un subconjunto de PDF sin migración ni `UPDATE`. La prueba que lo amarra es `WithoutHiddenItemsTheFingerprintIsAsItWas`.
- **`qcode-pdf` es genérico y compartido: no guarda plantillas.** El `source` Typst viaja entero en cada `POST /pdf`
  (`X-Api-Key`; `400 {error, details}` si no compila). La fuente que sirve es `Liberation Sans`; pedir una inexistente **no falla**,
  Typst avisa por `warning` y cae a la serif por defecto, y el documento sale feo sin que nada se ponga rojo. La versión de Typst
  la fija el `ARG TYPST_VERSION` del `Dockerfile` de `qcode-pdf`, y una plantilla puede compilar en tu `typst` local y no en el
  servicio: un WebP rompía `POST /quotations/{id}/pdf` con `quotation.pdf.render_failed` con
  Typst 0.13.1 y compila desde 0.15.1 (desplegado 2026-09-20). Desde el 2026-12-11 toda falla de `qcode-pdf` (rechazo, red caída, tiempo
  agotado, PDF vacío) es una `UpstreamServiceException` que sale como **502** y lleva **sólo el status** (`qcode-pdf responded 400.`):
  el cuerpo `{error, details}` ya no viaja al cliente ni se loguea, porque el error del compilador puede repetir el nombre, el NIT o la
  dirección del cliente. Los cinco módulos (Cotizaciones, Soporte, Compras, Bodegas y Proyectos) salen por **un solo cliente**,
  `IQCodePdfClient` en BuildingBlocks: ningún adaptador arma su propio `HttpClient` ni captura errores de transporte, y cada uno
  conserva su código de falla. No hay endpoint de versión (`/health` sólo da
  `{"status":"ok"}`): se le pregunta al compilador haciéndolo fallar, con `#panic("V=" + repr(sys.version))` como `source` (la versión
  vuelve en `details`, que ya no llega por la API: se ve con el MCP o con `QuotationTemplateTests`). Para probar un formato o una plantilla sin desplegar, el MCP del servicio (`validate_typst`) o `QuotationTemplateTests`
  con `TYPST_BIN` apuntando a un `typst` real. Renderiza a PNG y **míralo**: que compile no es que esté bien (una versión salió
  sin tildes y con la fecha en ISO, y compilaba perfecto). Quien consume el servicio hoy son `qep` y `envios-venezuela`; el
  segundo no tiene ninguna prueba que compile sus plantillas.
- **En una cotización nadie pisa el precio ni el descuento a mano.** `QuotationItem.UnitPrice` es un snapshot del precio base
  del producto al agregar la línea y no se recalcula; el descuento sale de `QuotationDiscountResolver` según la escala de precios
  del producto para esa cantidad (una cantidad fuera de toda escala da 0 %), y el código dice que «nunca es editable a mano —
  decisión confirmada». Actualizar una línea sólo recibe `quantity`, y los únicos overrides (`QuotationOverrides`) son de
  facturación y entrega. `QuotationHistoryEntry.Details` existe en la tabla pero ningún handler lo escribe. Por eso un pedido de
  «reporte de cambios de precio» no tiene un log de decisiones humanas que leer: el cambio de precio que sí existe es el del
  catálogo, sobre el producto, y esa es la fuente.
- **El layout del Excel de pedidos lo siembra una semilla que sólo crea:** un layout ya guardado no se entera de las llaves
  nuevas y hay que cambiarlo a mano en la pantalla de columnas (y «Restaurar todo» no sirve: deja las llaves nuevas ocultas). En
  producción corre con `Seed__Enabled: "true"`, así que borrar la fila del tenant sembrado y reiniciar el pod lo recrea desde
  `QuotationsSeeder.OrdersExportColumns`, **perdiendo lo editado a mano**; el borrado va **después** de desplegar la imagen con
  el seeder nuevo, o se recrea con el viejo (2026-10-03, «Valor Unit» pasó a neto).
- **Eliminar una cotización es un borrado lógico (`deleted_at`, tarjeta 604) y todo lector nuevo de `quotations.quotations` lo excluye.**
  El repositorio parte de la consulta privada `Live` (`DeletedAt == null`); los lectores en SQL crudo (`CatalogVariantUsageChecker`,
  `CompanyUsageChecker`, `CustomerDeletionReferences`, `CustomerMergeReferences.CountAsync`) y `QuotationsReportSource` filtran
  `deleted_at IS NULL`. Quedan sin filtro, a propósito: `FindByExternalKeyAsync` (la idempotencia de un agente de IA tiene que ver la
  eliminada, o su reintento chocaría con `IX_quotations_tenant_external_key` en un 500), `CustomerMergeReferences.MoveAsync` (ninguna fila
  queda apuntando al cliente fusionado), la purga de la empresa, `QuotationUserReferenceProbe` (retención) , `CountProjectPlansByRoleAsync`
  (las de plan no se eliminan), `OrdersReportSource` (cuando busca el número de la cotización por id de un pedido: una cotización con pedido no se elimina) y el
  `UPDATE` de congelar líneas de `DeletedVariantLineStore` (excluye los borradores estándar; los de proyecto eliminados sí los toca, y es inofensivo). `Quotation.CanBeDeleted` es `Draft` sin `SentAt`, sin plan y sin eliminar; el pedido derivado lo pregunta el
  handler. La auditoría va por `IQuotationAuditRecorder` (atómica, en `QuotationsDbContext`): el `IAuditRecorder` de Tenancy no sirve acá
  porque su `DbContext` no lo guarda la unidad de trabajo de este módulo y la entrada se perdería sin error. `DELETE` no llama
  `ProjectQuotationGuard.EnsureNotProject`: el plan de proyecto es 409 `quotations.quotation.not_deletable` y no 422.
  **El consumidor de Pipeline de `…deleted.v1` (`QuotationEventApplier.ApplyDeletedAsync`) es una red de seguridad, no un camino que hoy
  se recorra** (tarjeta 626, verificado en el código): la foto `DealQuotation` sólo nace con `sent`, `converted` o `approved`, y las tres
  dejan `SentAt` puesto o un plan de proyecto, que es justo lo que `CanBeDeleted` rechaza. El único `SentAt = null` que existe es
  `RevertProjectSend` (correo de proyecto rechazado), y es de una cotización con plan, tampoco eliminable. Se deja porque el evento es
  contrato aprobado de la 604 y porque cubre una cotización que llegue a ser eliminable después de tener foto; su salida por
  `snapshot is null` es el camino normal. No lo «limpies» sin cambiar `CanBeDeleted` y el contrato del evento a la vez.
- **Un handler nuevo de `/quotations/{id}` llama `ProjectQuotationGuard.EnsureNotProject` justo después de `ProjectModuleGuard`, y un lector nuevo de
  la lista, el histórico o el Excel deja sólo las `Standard` sin etapa (`project_stage IS NULL`) en `QuotationRepository.FilteredQuery`**
  (spec 2026-12-15, CA-2 y CA-6, y tarjeta 756). La guarda rechaza por `Kind == Project`, no por tener plan: una cotización con plan
  guarda las tarifas, el sugerido y los precios de fase y de ítem dentro de su `jsonb` `project_plan`, y las rutas de `/quotations`
  no saben ocultarlos (sin la guarda los devolverían a quien sólo tiene `quotations.quotation.read`); una fila histórica sin plan es
  del modelo retirado y no se puede guardar como normal. Con el módulo `projects` apagado sigue saliendo `403
  tenancy.module_not_enabled` (la guarda de proyecto va después de la del módulo); con él prendido, `422 quotation.project.plan_required`.
  El historial de una cotización va por `FindHeaderAsync` y no carga el agregado. Lo amarran `ProjectPlanNovemberRoutesApiTests`
  (`EveryNovemberRouteByIdAnswersPlanRequired`, sobre las quince rutas por id, `ANovemberRowIsNotServedNorChangedByAnyGuardedRoute`, con
  una fila histórica sembrada por SQL, y `TheNovemberListCustomerHistoryAndExcelLeaveOutPlanQuotations`). Las rutas de Proyectos
  (`/projects/quotations`) hacen lo inverso: una cotización sin plan es 404.
  **Las columnas del modelo retirado** (`quotations.project_scope`, `quotations.project_pricing_mode`, `orders.kind`,
  `orders.project_scope`) son propiedades sombra en `QuotationsDbContext`: ninguna migración las quita, para no borrar datos ni
  romper un pod anterior, y borrarlas pide decisión del owner (`TheRetiredProjectColumnsAreKeptAndNeverWritten`). **Un lector de `quotations.quotations` por SQL crudo** (informes, Pipeline, exportes) cuenta
  también las de plan: decide si eso es lo que quiere (el informe de cotizaciones las cuenta sólo para quien tiene
  `projects.manage`, tarjeta 518: el handler lo decide con `ReportingAuthorization.CanSeeProjectPlans` y
  `QuotationsReportSource.FilterQuotations` filtra `project_stage IS NULL`; lo amarran `ProjectPlanScopeHandlerTests` y
  `QuotationsReportProjectPlansApiTests`).
- **El estado `Approved` existe antes de que alguien lo escriba** (spec 2026-12-15, D-16). `status` se guarda como texto sin `CHECK`, así
  que agregar un valor no necesita migración, pero un pod que no lo conozca falla al leer la fila: esta versión tiene que estar en
  producción antes de la rebanada que lo escribe. Un valor nuevo de `QuotationStatus` se agrega también a `ExportStatusLabels`
  (la rama por defecto tira), a `QuotationStatusFilter` y `QuotationsReportSource.MapStatus` del informe; lo amarran
  `ExportStatusLabelsTests` y `QuotationsReportSummaryApiTests`.
- **El archivo de un comentario de una cotización con plan es de dueño de sistema `FileOwnerType.ProjectQuotation` con el id de la
  cotización como `OwnerId`** (spec 2026-12-15, D-14): ningún `fileId` se adjunta, se completa ni se descarga sin el par (empresa,
  cotización) que Storage exige en cada operación, y la descarga además exige que un comentario de esa cotización nombre el archivo.
  Un dueño nuevo entra en `SystemOwnedFiles`, en `FileOwnerModules.ByOwnerType` y en las listas de las pruebas de Storage que
  enumeran los dueños de sistema. Una subida que nunca se adjunta queda sin barrido de huérfanos (no hay `ProjectQuotation`
  en `UnreferencedFileReleaser`): si molesta, es una rebanada nueva. Un `fileId` en dos comentarios lo frena
  `IX_project_quotation_comment_files_file`, traducido por nombre de índice en `QuotationsUnitOfWork`.
- **`CountProjectPlansByRoleAsync` lee el `jsonb` `project_plan` por la ruta de sus nombres camelCase** (`scope.phases[*].items[*].estimates[*].roleId`
  y `scope.items[*].estimates[*].roleId`). Renombrar un campo del plan compila y deja la columna «cotizaciones» de los roles en cero
  sin fallar: se cambian juntos, y lo ata `ProjectRoleQuotationCountApiTests`.
- **El estimador de una cotización con tarea de estimación lo escribe el consumidor `quotations.support-events` releyendo Soporte; la
  cabecera no lo cambia con `support` prendido** (spec 2026-12-15, D-9, D-11). Con `ProjectPlan.EstimationTaskId` y `support`
  prendido, `PUT /projects/quotations/{id}` con otro `estimatorMemberId` es `422 validation.failed` en `estimatorMemberId` (el mismo
  valor pasa) y el dominio lo repite como red (`UpdateProjectPlanHeader`, con `tasksAvailable` obligatorio). **Con `support` apagado**
  nadie puede reasignar la tarea, así que la cabecera sí lo cambia y **desenlaza la tarea en el mismo guardado**
  (`EstimationTaskId`, su espejo `project_estimation_task_id` y `EstimationStartedAt` en `null`, una sola subida de versión; tarjeta
  512, spec 2026-12-15 estimador-soporte-apagado); el detalle trae `estimationTaskId` `null` mientras `support` esté apagado
  (`ProjectQuotationComposer`), sin tocar la tarea vieja ni avisar a Soporte. Si se prende de nuevo tras el cambio, la tarea vieja
  queda suelta (reasignarla no mueve al estimador y se puede generar otra de estimación); si no hubo cambio, el enlace y el candado
  vuelven. **Reenviar el POST con el `clientRequestId` original la vuelve a enlazar** (ruta `Repeated`, D-2; tarjeta 513): desde la
  cotización «sin enlazar por un fallo» y «sin enlazar por 512» son el mismo estado, y distinguirlos pide una columna nueva y cambia
  el contrato de la rebanada 3. El estimador pasa a ser el responsable que la tarea tiene en ese momento (no el del cuerpo ni el de la
  cabecera), con las guardas de `Repeated` (de estimación, no terminada, responsable elegible). La integración
  `ResendingTheEstimationRequestAfterTheUnlinkRelinksTheTaskWithItsCurrentAssignee` fija el reenlace y que la cabecera cede; que el
  cuerpo no manda lo fija la unitaria `ProjectQuotationHandlerTests.RepeatingAnUnlinkedEstimationTaskLinksItsCurrentAssignee`. Cuando la tarea enlazada se reasigna en Soporte, `QuotationsSupportEventsProcessor` aplica
  `ProjectEstimationTaskReassignedApplier`, que **no usa el payload de `assignee-released`** para el nuevo estimador sino
  `IProjectQuotationTasks.FindAssigneeAsync`: así dos reasignaciones fuera de orden terminan en el responsable vigente. Si el cambio
  de estimador pasara a leerse del payload, o la cabecera volviera a escribirlo, hay dos escritores del mismo dato. El nuevo
  estimador lo es aunque no tenga `projects.read` (le responde 403 hasta que se lo den). El consumidor sólo toma `isInternal` con
  `reason == Reassigned` y pregunta `ITenantDeletionState` antes de escribir; `project_estimator_id` sigue siendo el espejo que lee
  `ProjectQuotationAccess.EnsureScopeEditorAsync`. Lo amarran `QuotationsSupportEventsConsumerTests` (CA-3, relectura fuera de orden,
  mensajes ajenos, empresa en eliminación), `WithAnEstimationTaskTheHeaderKeepsTheEstimator`, `WithSupportOffTheLeadChangesTheEstimatorOfAQuotationWithAnEstimationTask`,
  `TurningSupportBackOnWithoutChangingTheEstimatorRestoresTheLock`,
  `AfterChangingTheEstimatorWithSupportOffTheOldTaskNoLongerMovesIt`,
  `ResendingTheEstimationRequestAfterTheUnlinkRelinksTheTaskWithItsCurrentAssignee` y
  `ProjectQuotationTaskEventsParityTests.QuotationsConsumesTheReleaseSupportPublishes`. Las tareas se leen y se crean sólo por el puerto
  `IProjectQuotationTasks` (nunca `support.tickets` por SQL), y sólo la de estimación sube la versión de la cotización.
- **Una cotización con plan fija `PriceRounding(2, Nearest)` y rehace sus líneas desde el plan (`ProjectPlanLines`) en `ApplyProjectPricing` y
  `MarkProjectReady`; su precio vive en `project_plan_pricing`, aparte de `project_plan`, para que un pod viejo no lo pise** (spec 2026-12-15
  de precio, D-1 y D-4). La regla de redondeo del tenant **no** aplica a estas cotizaciones: en COP movería a pesos enteros la base que
  escribió el líder, y `UsePriceRounding` no la cambia (`ATenantRoundingRuleDoesNotMoveTheBase`). Las líneas se rehacen desde el plan, no
  repreciando desde el precio con IVA, así que cambiar la cuenta o la moneda no pierde nada (`ChangingTheCurrencyRebuildsTheLinesFromThePlan`).
  Las tarifas se congelan en el primer guardado de precio y el detalle las lee de ahí: cambiar la del rol en Configuración no mueve la cotización
  (`ARoleRateChangedInSettingsDoesNotMoveTheQuotation`). La columna es aditiva y nula, y el `project_plan` de una rebanada anterior queda
  intacto (`ThePricingMigrationOnlyAddsANullableColumn`). La base de cada hito sale de lo que falta por asignar y el último toma el resto;
  el IVA del documento sin opcionales se reparte en centavos por mayor residuo (`CentDistribution.Distribute`, de BuildingBlocks.Domain desde la tarjeta 655; pesos = IVA sin redondear)
  entre los hitos y el soporte con precio: ninguno queda negativo y `Σ hitos + soporte == IVA del documento`. **Nunca** tapar el último con
  `Math.Max(0, …)` (rompe esa suma) ni calcularlo con la mezcla del documento entero (1.855.294 en vez de 760.000 + 570.000). Una opcional
  aceptada se lleva `DocumentTax(con aceptadas) − IVA₀` y no mueve los demás. Lo amarran `TheVatOfTheLastMilestoneIsNeverNegative`,
  `EveryMilestoneVatIsNonNegativeAndAddsUpToTheDocument` y `AnAcceptedTaxableOptionalPhaseMovesNoOtherMilestone`. El IVA del documento se
  suma sólo en `ProjectPlanLines.DocumentTax` y los hitos salen sólo de `Quotation.AllocateProjectMilestones()`. «Lista» revalida el plan de
  pagos con `ProjectMilestoneAllocation.Validate` y lo dice como el hueco `MilestonesInvalid` de `missing[]` (mismo `422
  pricing_incomplete`, no un código nuevo): `ReadyRejectsAPaymentPlanThatNoLongerFitsTheScope`. La vista del
  cliente y el PDF nunca traen tarifas, sugerido, comentarios ni lo que pidió el cliente (`NeverCarriesRatesSuggestionsCommentsNorTheRequest`,
  `APlanPrintsPhasesMilestonesSupportAndAssumptions`), y `quotation.typ` inserta todo texto del plan como cadena
  (`TheTemplateNeverEvaluatesTheTextOfAProjectPlan`). `QuotationPdfSectionsBuilder.Fingerprint` no cambió (`TheFingerprintOfAQuotationWithoutAPlanDoesNotChange`).
- **La lista de cotizaciones de proyecto ordena por `quotations.project_promised_on` y totaliza con `ProjectPricingTotals.Of(Quotation)`** (spec
  2026-12-25, tarjeta 777). La columna la calcula la base con `project_plan ->> 'promisedOn'`: lee la clave por nombre, así que renombrar
  `ProjectPlan.PromisedOn` compila y apaga el orden `promised` sin ningún error (`ThePromisedOnMigrationOnlyAddsAGeneratedColumn`,
  `EverySortPutsNullsLastAndPagesWithoutRepeatingNorSkipping`). Es `text` porque pasar a `date` no es inmutable. El total de una cotización
  con plan sale sólo de `ProjectPricingTotals.Of(Quotation)` (el del plan, o el congelado si está aprobada): lo leen el detalle, la vista del
  cliente y la fila; no se usa `quotations.total`, que queda viejo al devolver a estimación (`TheRowCarriesTheTotalOnlyForWhoManagesAndWithAPrice`,
  `TheRowFollowsTheQuotationFromPriceToSentExpiredAndApproved`). El atraso y el vencimiento son del dominio (`IsProjectOverdue`,
  `IsPastValidity`), y el enlace del cliente usa la misma regla de vigencia. El `expired` del detalle (tarjeta 847) lo calcula
  `ProjectQuotationComposer` con su propio `ITenantClock`: un handler que devuelve el detalle no pasa «hoy».
- **Aprobar a mano una cotización con plan congela el plan de pagos en `project_approval`, aparte de `project_plan` y de `project_plan_pricing`, y no
  se recalcula nunca** (spec 2026-12-15 de aprobación, tarjeta 495). `Quotation.ApproveProject` reparte el documento una sola vez con
  `ProjectMilestoneAllocation.Allocate` sobre las tarifas y las tasas que ya están en la foto del precio (no relee el catálogo ni la configuración de
  roles) y guarda cada hito con sus bases e IVA, el del soporte y el de cada fase opcional aceptada; de ahí en adelante el detalle, la vista del cliente
  y el PDF leen esos montos (`ProjectClientViews.AmountsOf`, `ProjectQuotationComposer`): llamar `Allocate` para una aprobada movería montos que la
  entrega 3 cobra (`ApprovingUsesTheSnapshotAfterTheCatalogTaxChanged`, `ApprovingFreezesEachMilestoneWithItsTaxableExemptAndTax`,
  `AcceptingTheOptionalPhaseAddsItsOwnMilestone`). Va en su propia columna por lo mismo que el precio: `ReassignEstimator` reescribe `project_plan`
  «en cualquier estado» y un pod anterior perdería la aprobación si viviera dentro del plan; la migración `AddProjectQuotationApproval` sólo agrega
  la columna nula (`TheApprovalMigrationOnlyAddsANullableColumn`). `ProjectApprovalChannel.Link` ya se lee aunque esta rebanada no lo escribe (la 6):
  un valor de enum desconocido dentro del `jsonb` rompe la lectura de toda la cotización (`AnApprovalByLinkIsReadFromItsOwnColumn`); la API lo
  rechaza como medio de una persona (`LinkIsNotAChannelForAPerson`). Las tres columnas `jsonb` del proyecto (`project_plan`,
  `project_plan_pricing`, `project_approval`) se mapean con un solo helper, `QuotationsDbContext.Jsonb<T>`, y un solo serializador: una columna
  `jsonb` nueva lo usa, no copia el conversor (`TheProjectJsonbColumnsKeepTheirTypeAndCompareByContent`). `ApproveProject` sin persona
  (`recordedBy` nulo, la aprobación por enlace) pasa por `Touch(null, …)`, que conserva `UpdatedBy` (`ApprovingWithoutAPersonKeepsTheLastEditor`). Aprobar **no crea pedido** ni publica `converted.v1` u `order.created.v1`
  (`ApprovingCreatesNoOrder`), y una aprobada no se edita, anula, vence ni convierte con el código de siempre: `EnsureEditable`,
  `EnsurePlanStage`, el barrido sólo toma `Sent` y `ProjectQuotationGuard` corta la conversión (`AnApprovedQuotationRejectsEveryChange`,
  `AnApprovedQuotationCannotBeEditedVoidedExpiredNorConverted`). «Hoy» para la fecha es el del calendario de la empresa (`ITenantClock`), no
  `DateTime.Today` ni UTC: de 19:00 a medianoche en Bogotá el reloj del servidor ya está en «mañana» (`AFutureDateInTheCompanyZoneMarksApprovedOn`).
  Dos aprobaciones a la vez dejan una por el token de concurrencia `Version`: la segunda cae con 412 y se lleva su historial, su auditoría y su
  evento, que van en la misma transacción (`TwoApprovalsAtOnceLeaveOne`). El evento `quotations.project-quotation.approved.v1` lleva el payload de
  `sent.v1` (contrato con Pipeline) con el total del documento aprobado, fases aceptadas incluidas.
- **La duración de una fase (spec 798): en `PUT …/scope` ausente conserva la guardada de ese id, por eso es un `JsonElement`
  (`ProjectPhaseDurationChoice`), y el total sale sólo de `ProjectPlanScope.TotalBusinessDays`.** La consola, la página y el PDF leen
  `ProjectClientView.Build`, que además decide con `showSchedule`: no sumes en la plantilla, en el mapper ni en un handler, y no
  mandes duraciones con la vista apagada. Sin migración (fotos `jsonb`): un pod anterior que reescriba el plan las pierde, así que el
  backend sale antes que el frontend.
- **El enlace de aprobación (`ProjectApprovalLink`, spec 2026-12-15 de envío, tarjeta 497) se cierra por la versión, no revocando en cada
  handler.** `IsOpenFor` exige `Sent`, sin revocar ni aprobar y `quotation.Version == QuotationVersion`: editar la cabecera, anular, vencer,
  aprobar a mano, reasignar el estimador o cualquier otro cambio que suba la versión lo cierra sin tocar su fila
  (`ALinkOpensOnlyTheSentVersionItWasIssuedFor`, `EditingVoidingOrExpiringClosesTheOpenPage`). La excepción es que el cliente pida
  cambios por el enlace: sube la versión y no lo cierra, porque `KeepOpenFor` lo mueve a la nueva (spec 792). La vigencia se mira aparte: una `Sent`
  con `ValidUntil` anterior a «hoy» de la empresa es `closed` aunque el barrido no la haya marcado `Expired`
  (`AnExpiredValidityClosesThePageBeforeTheSweep`); la aprobación a mano no lo mira. Sólo reenviar y el correo rechazado revocan. La base
  guarda **sólo el SHA-256** del token (`PublicLinkTokens`, en `BuildingBlocks.Application`, tarjeta 657: formato y hash fijos, porque los enlaces ya enviados se buscan por ese hash): el token viaja en el correo y en el cuerpo de las rutas públicas, nunca en
  una ruta, la respuesta de `send`, un evento, la auditoría, el historial o un log (`TheTokenIsNowhereButInTheEmail`,
  `AChannelFailureIsFailedAndLogsOnlyTheExceptionType`). En el enlace del correo el token viaja en el fragmento `#token=`, nunca en la query: el
  fragmento no llega al servidor de la SPA ni a su log de acceso (`TheLinkOfTheApprovalIsBuiltEscapedFromTheAppBaseUrl`). **El orden del envío** (`SendProjectQuotationHandler`): guardado A (enviada y enlace),
  correo, y guardado B (`sent.v1`, sólo con el envío aceptado) o guardado C (deshace estado y `SentAt` con `RevertProjectSend`, revoca; si cae
  por concurrencia, revoca el enlace aparte). Lo que sigue a que el proveedor aceptó guarda con `CancellationToken.None` y es
  `quotation.send.unrecorded` si falla (`ARejectedEmailGoesBackRevokesTheLinkAndCanBeRetried`, `AnAcceptedEmailWhoseEventIsNotSavedIsUnrecorded`).
  **Las rutas públicas** (`/api/v1/public/projects/{slug}/quotation/…`): el tenant sale del slug (`ProjectPublicResolver`, falla cerrado sin fila de
  módulos), toda causa de «no existe» es el mismo `404 quotation.approval.not_found` por un solo método (`EveryUnknownTokenIsTheSame404`), un
  enlace cerrado es `409 quotation.approval.closed` sin decir por qué, con `no-store` y CSRF puesto (la página es de la SPA; no hay excepción:
  `ThePublicRoutesNeedNoSessionAndIgnoreTheCookieWithRealAuth`). `regional` siempre viaja: una empresa cuya fila no existe es el mismo 404
  (`ComposeAsync`; en la práctica `TenantClock` falla antes), no un formato inventado. El enlace y la cotización se leen en dos consultas:
  antes de decir «cerrado» se relee una vez (`PublicProjectApprovals.FindSettledAsync`), o dos aprobaciones a la vez dan un 409 falso (`TwoPublicApprovalsAtOnceLeaveOne`).
- **El cliente también pide cambios o rechaza desde ese enlace (spec 792).** Las dos suben la `Version` de la cotización, que es lo que las
  hace competir con aprobar, editar, reenviar, anular y vencer. **Pedir cambios mueve el enlace** a la versión nueva (`KeepOpenFor`) y el
  cliente todavía puede aprobar o volver a comentar; **rechazar no lo mueve** y queda cerrado por la versión (sin columna ni estado nuevo), y
  por él se sigue viendo la respuesta (`Rejected`). Un choque ya no quiere decir «cerrada»: aprobar y responder releen **con rastreo**
  (`DiscardPendingChanges` antes) y reintentan hasta tres veces; luego es `412 concurrency.conflict`. Aprobar sobre una entidad leída sin
  rastreo guardaría historial y evento sin la cotización (`AnApprovalThatReadsTheLinkBeforeACommentStillSavesTheQuotation`,
  `ThreeCollisionsWithTheLinkStillOpenAre412`, `ApprovingAndRejectingAtOnceLeavesOne`).
  **`ActiveProjectClientResponse()` es la única lectura** de la respuesta para la consola y la página: nunca la propiedad directa en un DTO.
  Con aprobación o con un envío posterior deja de estar vigente (`EditingResendingOrApprovingLeavesNoActiveResponse`,
  `ARejectedResendBringsTheResponseBack`); sólo editar la cabecera la borra de la columna. El texto del cliente no va a logs, evento, campana
  ni auditoría (`TheTextOfTheClientIsPlainAndNowhereElse`).
  **Un enlace admite 20 pedidos de cambios** (spec 813): el tope vive en `ProjectApprovalLink` (`MaxChangeRequests`, `HasRoomForChanges`) y
  `KeepOpenFor` cuenta dentro del mismo guardado que sube la versión, así que un choque no gasta cupo y no hay contador aparte ni
  limitador. El 409 `quotation.approval.changes_limit_reached` se decide en `AttemptAsync`, en cada intento. No frena aprobar ni rechazar, y
  repetir el texto vigente sigue siendo 200. El `request-changes` de la prefactura no lo necesita: su enlace admite una sola respuesta.
- **La apertura del enlace y los avisos de seguimiento (spec 796).** La apertura se escribe aparte (`RecordViewAsync`, una sola sentencia,
  como `RevokeAsync`), **después** de armar la respuesta de `lookup`, con plazo propio y sin relanzar: nunca sube `Version` ni `updated_at`, o
  abrir la página le daría un 412 al líder y cerraría el enlace (`LookingUpAnOpenLinkRecordsTheView`,
  `IfTheViewCannotBeRecordedTheClientStillReadsTheQuotation`, `OpeningTheLinkShowsInTheDetailAndTheList`). Un aviso nuevo por envío lleva **su
  marca en el enlace** (como `awaiting_reply_notified_at`), se pone con un `UPDATE` condicional y el evento se publica en la misma transacción
  (`ProjectQuotationFollowUpNotifier`; `OnlyTheOneThatMarksPublishes`, `TwoReplicasAtOnceLeaveOneEvent`): el `dedupeKey` de la campana no
  alcanza. Si el cliente respondió se mira en **el historial** desde `link.CreatedAt`, no en `ProjectClientResponse`, que editar la cabecera
  borra (`AnAnsweredQuotationIsNotNotifiedEvenAfterEditingItsHeader`); las condiciones viven sólo en `Followable()` de
  `ProjectQuotationFollowUpStore` y la marca parte de esa consulta (`ExecuteUpdateAsync`, una sentencia): no se copian en SQL
  (`MarkingRefusesASendThatNoLongerWaits`). `follow_up` separa los envíos anteriores al despliegue: nace en `false` en la
  base y sólo `ProjectApprovalLink.Issue` lo pone en `true`; no se rellena hacia atrás.
- **El vencimiento de cotizaciones salta a la empresa en eliminación y no mira el módulo** (tarjeta 623). `QuotationExpirationProcessor`
  pregunta `ITenantDeletionState`; con Cotizaciones apagado vence igual, porque vencer es un hecho de la fecha y congelarlo dejaría
  vigentes cotizaciones vencidas que otros módulos leen (`SweepExpiresTheQuotationsOfATenantWithQuotationsOff`).
- **El alta de una cotización de proyecto pasa siempre por `ProjectQuotationOpening`** (spec 794): la usan crear y duplicar, para que
  numeración, retenciones, historial y auditoría no se separen (`CreatingLeavesOneQuotationWithItsHistoryAndAudit`,
  `TheHistoryNamesTheOriginalAndTheAuditSaysDuplicated`). Un campo de precio nuevo en una fase o un ítem se limpia en
  `ProjectPlanScope.CopyForNewQuotation` (`ACopyForANewQuotationHasNewIdsAndNoPrices`). El consecutivo y la cotización con clave se
  guardan por `KeyedQuotationCommit` (lo usa también `ExternalQuotationService`; `LosingTheKeyRaceDiscardsAndReturnsTheWinner`,
  `AFailureWhileSavingDiscardsWhatWasPending`). Al duplicar, un cliente que desaparece mientras se guarda sigue marcando `customerId`
  (`AClientThatDisappearsWhileSavingStillMarksCustomerId`). `quotations.external_key` tiene dos usos sobre el
  mismo índice `IX_quotations_tenant_external_key`: el borrador de una integración (`ai:…`) y la copia al duplicar
  (`project-duplicate:{id}:{clientRequestId}`; `TheSameRequestReturnsTheSameCopyWithoutSaving`, `LosingTheRaceReturnsTheWinner`).
  El tope de 30 por miembro y hora (spec 814) se cuenta ahí mismo, **dentro de la transacción y después del consecutivo**, que
  hace de candado: contar antes deja pasar peticiones simultáneas (`TwoAtOnceOnTheLastSlotLeaveOne`). Con el tope lleno, una
  clave ya guardada se deja seguir para que responda la ganadora (`LosingTheRaceOnTheLastSlotReturnsTheWinner`).
  Límite aceptado: el candado es la fila (empresa, año) del consecutivo, así que dos altas simultáneas justo en el cambio de año
  del formato (o al cambiar `IncludeYear`) bloquean filas distintas y pueden pasar del tope por las que coincidan.
- **Qué se ofrece para cobrar y qué se acepta son dos reglas en dos sitios** (tarjeta 880). Lo que se ofrece sale de
  `ActiveBillingAccountOptions` (tienda, agentes de IA y la cotización de proyecto, `GET …/billing-options`); la cotización de
  proyecto además quita, en su handler (`GetProjectBillingOptionsHandler`) y no en la regla compartida, las cuentas con moneda
  fuera del catálogo. Lo que se acepta al guardar sale de `QuotationBillingAccountVerifier`, que no mira `IsActive` a
  propósito. Si cambia una, revisa la otra
  (spec `docs/superpowers/specs/2026-12-27-project-quotation-billing-options-880-design.md`).
- **En el restaurante los candados van siempre salón → cuenta** (spec 2026-12-30): `PUT /layout` toma `FOR UPDATE` de
  `restaurant_floors`, abrir y mover toman `FOR SHARE`, y sólo después se bloquea la cuenta. Al abrir, la repetición por `id` se
  mira **antes** que la mesa ocupada, o un reintento de red recibe `restaurant.table.occupied` por su propia cuenta.
- **`table_checks.items_count` y `ready_items_count` salen de `TableCheck.RecalculateTotals`,** bajo el `FOR UPDATE` de la
  cuenta, o liberar contra consumir deja una mesa libre con platos; no se ajustan a mano. El plato se lee siempre **después** del
  candado.
- **Cocina (spec 909).** La exclusión de categorías se fija **al enviar** (`check_items.skips_kitchen`, con sus hijas expandidas en
  ese momento): cambiar la configuración no mueve lo ya enviado. Una comanda sale de la lista cuando no queda un plato de cocina en
  `Sent` ni uno cancelado sin entregar hace 10 minutos o menos (`RestaurantLimits.KitchenCancelledVisibleFor`).
- **Marcar listo publica `pos.check-item.ready.v1`** (spec 982) dentro de la misma transacción, sólo cuando el plato cambia. Su
  `waiterId` es `KitchenRound.WaiterId` (quien envió esa comanda), no `TableCheck.WaiterId` (quien abrió la mesa). Notifications lo
  agrupa: omite la fila nueva sólo mientras otra de ese mesero y cuenta siga **sin reclamar** (`attempts = 0`). No quites esa
  condición: una fila ya reclamada pudo haber preguntado qué estaba listo antes de este plato. La ventana de 15 s cuenta desde que
  salió el aviso anterior (`COALESCE(completed_at, created_at)`), y un candado de transacción
  (`AdvisoryLockNamespaces.RestaurantReadyPush`, por tenant, mesero y cuenta) evita dos avisos inmediatos entre réplicas.
- **El borrador de comanda con IA (spec 980) son dos transacciones con la llamada en medio y no guarda lo dictado** (ni el menú ni la
  respuesta: ni en log, excepción, auditoría o tabla). Al modelo van referencias cortas (`p1`), nunca `variantId`, y la comanda
  dictada viaja sólo como `Question`. Lo que elige se comprueba después de la llamada con `FindManyAsync` y `UnsellableReason`, la
  regla de `POST /rounds`, y el nombre es el del catálogo. Lo que no se resuelve va a `unmatched` o es `invalid_answer`, nunca se
  descarta. Todo intento que llega al proveedor gasta cupo, también si falla. Se leen como máximo 5.000 productos vendibles
  (`RoundDraftMenu.MaxRead`), por nombre: con más, los últimos no llegan a la IA.
- **Los avisos en vivo del restaurante van justo después del `CommitAsync`** (`IRestaurantRealtime`), sólo con el `checkId`; nunca
  antes, dentro de la transacción ni desde el endpoint.
- **No declares un índice de EF sobre las columnas de una FK** (`(TenantId, RoundId)` en `check_items`): EF quita o vuelve parcial
  el índice de la FK y la migración trae un `DropIndex` en su `Up`.
- **Una plantilla de rol con `RequiredModule` («Mesero», «Cocina») se siembra una sola vez:** un permiso nuevo para ella no llega
  solo a los tenants que ya tienen el rol.
- **Cobrar una mesa (spec 911) usa el mismo camino que el mostrador, `PosSaleCheckout`;** lo propio de cada cobro (las líneas, la
  regla de redondeo, la propina y lo que corre antes del commit y después) va en el `prepare`. No copies el camino ni llames a
  `CreatePosSaleHandler` desde el cobro. El orden de candados es `id` de la venta → salón → cuenta → consecutivo → caja; cobrar toma
  `id`, cuenta, consecutivo y caja (no el salón), y la caja no se bloquea: si cambió mientras se esperaba la cuenta, lo dice su
  `Version` (412).
- **La propina no es una línea ni entra en `Total`, `CashTotal` ni `SalesTotal`.** Los pagos cubren primero la venta (electrónicos
  en su orden y efectivo de último) y el excedente es propina, repartido en `sale_payments.tip_amount`; `payments[].amount` de la
  respuesta es `PaidAmount`. `expectedCash` incluye la propina en efectivo. `charge` revalida la capacidad `restaurant` en el
  handler: la política `pos.sale.create` sólo exige `pos`. La venta del cobro guarda la regla fija de 2 decimales
  (`TableCheck.FixedPrices`), no la del tenant, o el precio que el cliente vio se movería.
- **Dividir la cuenta (spec 913): lo pagado vive en el plato** (`check_items.paid_quantity`/`paid_amount`, `table_checks.paid_total`
  desde `RecalculateTotals`) y cada línea de venta guarda su `check_item_id`. La última cantidad de un plato cobra todo el importe
  que falta y las anteriores redondean con tope (`CheckItem.AmountOf`); el cobro manda siempre `FixedLineTotal`, o las partes no
  suman la cuenta. Las cuentas `Charged` anteriores tienen `paid_*` en 0 y están pagadas por su estado: nunca leas
  `PaidQuantity` directo, sólo `RemainingQuantityOf`/`RemainingAmountOf`.
- **Anular una venta de mesa lee la venta DESPUÉS del candado de la cuenta** (`FindTableCheckIdAsync`, que no la rastrea): `PosSale`
  no tiene versión propia y leerla antes deja que dos anulaciones devuelvan dos veces lo pagado. Con la cuenta abierta devuelve los
  platos a «por pagar»; cerrada no la toca.
- **La única venta de total 0 sin `pos.sale.discount` es la que cierra una cuenta con pagos donde lo que falta vale 0**
  (`PosSaleDraft.SettlesPaidCheck`): sin eso la mesa no se puede cobrar ni liberar.
- **Los topes de «Editar pedido» son relativos a lo guardado y viven en `OrderEditLimits`, no en el validador** (tarjeta 947):
  500 elementos por lista (`items`, `gifts`, `wholesaleReasons`) y 4.000 caracteres de nota, o lo que el pedido ya tiene si es
  más (los motivos, también las líneas pagadas: un mayorista sin captura las captura después). Un pedido puede nacer más grande por otra ruta (crear, convertir, sumar líneas, Shopify, comprobantes): un tope fijo lo
  dejaría sin editar, porque la pantalla reenvía todo, también en la vista previa. El tope de las listas corre antes del
  validador (una lista enorme da un solo error; si hubo que leer el pedido, la versión vieja gana con 412) y el de la nota
  después del `If-Match`. Una lista nueva en el cuerpo de la
  edición entra en `EnsureListSizesAsync`. Los elementos nulos de cualquier lista del cuerpo se conservan en el mapeo
  del endpoint y los rechaza `NotNull()`; una regla que recorra la lista entera los salta (`OrderRequestRules`).
