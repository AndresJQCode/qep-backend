# Los borradores siguen el precio y el impuesto del catálogo (903)

Tarjeta: 903 `[backend]`. Rama: `feature/draft-quotation-live-prices-903`, desde `develop` en `1d4346bb0`.
Precedente: spec 901 (`2026-12-28-draft-quotation-live-tax-901-design.md`), ya en `develop`.

Abreviaturas de rutas: `K/X` = `src/Modules/Catalog/Modules.Catalog.X`; `Q/X` = `src/Modules/Quotations/Modules.Quotations.X`.

## 1. Qué y por qué

Pedido literal del owner:

> «pero precio, impuestos de productos también se debería actualziar en vivo»

El spec 901 hizo que los borradores sigan el excedente de IVA y las retenciones del cliente, recalculando y **guardando**. Este hace
lo mismo con el precio unitario y el impuesto del producto: cuando cambia el catálogo, los borradores que nunca se enviaron toman el
precio y la tasa vigentes, se recalculan y se guardan.

### Criterios de aceptación

- **CA-1.** Cambia el precio de una variante en la moneda del borrador: la línea, los totales y la `version` guardados cambian sin que
  nadie abra la cotización.
- **CA-2.** Cambia el impuesto del producto (se le asigna otra tasa, o cambia el porcentaje de su tasa): la línea y los totales lo
  siguen.
- **CA-3.** Cambian el porcentaje de una lista de precios, el precio propio de una variante en la lista o la lista asignada al canal
  Cotizaciones: los borradores toman el precio que daría una línea nueva.
- **CA-4.** Cambian las escalas de descuento o las unidades por empaque: el descuento de las líneas se recalcula igual que al guardar.
- **CA-5.** Vale para todos los caminos de escritura: formulario, importación por Excel, copia de escalas, Shopify y Compras.
- **CA-6.** Una línea cuyo producto quedó sin precio en la moneda, inactivo o ya no existe conserva el precio y el impuesto guardados.
  Al reactivarse, vuelve a seguir el catálogo.
- **CA-7.** El historial dice qué precio o impuesto cambió, de cuánto a cuánto, y cómo quedó el total.
- **CA-8.** Un cambio que no altera el borrador no le sube la `version` ni escribe historial ni auditoría.
- **CA-9.** Enviadas, convertidas, anuladas, vencidas, eliminadas, de proyecto y los pedidos no cambian.
- **CA-10.** Un cambio que toca miles de borradores de un tenant no detiene los de otro.

### Fuera de alcance

- Pedidos, POS, tienda y cotizaciones de proyecto.
- El flete: su valor lo escribe el asesor y su impuesto no es del producto.
- Que cambiar **sólo** la regla de redondeo o la compra mínima de la empresa dispare la actualización (§3.6).

## 2. Lo verificado en el código

### 2.1 Cómo se fija hoy el precio de una línea

- `QuotationItem.UnitPrice` es una foto, con IVA incluido y ya redondeada (`VatIncludedLine.ChargedListPrice`).
  `ProductTaxPercentage` guarda la tasa del producto y `TaxPercentage` la efectiva: 0 si la empresa no cobra IVA o la moneda no lo
  desglosa.
- En una cotización estándar **ningún camino deja escribir el precio a mano**: `QuotationItemAddition` sólo lleva variante y cantidad,
  y los borradores de IA y de la API externa también lo leen del catálogo. Seguir el catálogo no pisa nada que haya escrito el asesor.
- `SaveQuotationHandler` conserva el precio y el impuesto de las líneas existentes, y reaplica escalas, descuento global y compra
  mínima con `QuotationPricingRecalculation`. Por eso hoy un borrador puede mezclar precio viejo con descuento nuevo.
- Quotations no referencia a Catalog: lee por el puerto `IQuotationProductPricingLookup`, cuyo adaptador en Bootstrapper usa
  `IPriceListPricing` con el canal `Quotations`.
- `QuotationProductPricingResolver` lanza si falta el precio o el producto está inactivo; `FindManyAsync` del puerto no.

### 2.2 Todas las fuentes

| Fuente | Dónde se escribe | Alcance |
|---|---|---|
| Precio base por moneda | `ProductPrice` | variante |
| Escalas (rango, descuento, restricción, múltiplo, agrupación) | `PriceScale` | variante |
| Unidades por empaque | `ProductVariant.PackagingUnits` | variante |
| Precio propio en una lista | `PriceListOverride` | variante |
| Tasa asignada al producto | `Product.TaxRateId` | variantes del producto |
| Reactivar producto o variante | `Product.IsActive`, `ProductVariant.IsActive` | variante(s) |
| Porcentaje de una tasa que suma (IVA); las de retención no publican | `TaxRate.Percentage` | tenant |
| Ajuste de la lista | `PriceList.AdjustmentPercent` | tenant |
| Lista del canal | `ChannelPriceList` con `PriceChannel.Quotations` | tenant |

- **No hay un indicador de «exento»:** exento es una tasa de 0 % o un producto sin tasa. Queda cubierto por las filas de arriba.
- Desactivar o borrar una tasa usada por un producto está bloqueado (`catalog.tax_rate.in_use`).
- Todas estas escrituras pasan por `CatalogUnitOfWork.SaveChangesAsync`: formulario, importación por Excel (hasta 1000 filas en una
  transacción), copia de escalas (hasta 200), `ExternalProductWriter` (Shopify y Compras), tasas, listas y canales. Las excepciones
  son la semilla y la purga del tenant, que no cambian precios de un tenant en uso. No hay otro SQL que escriba precios de catálogo.
- Un `PUT` de producto **borra y vuelve a crear** las escalas aunque no cambien: EF las muestra como `Deleted` + `Added`.
- **Borrar** un producto ya quita sus líneas de los borradores en la misma transacción (`QuotationVariantDeletion`) y recalcula. Una
  variante usada no se borra: queda inactiva. El borrado no necesita evento.

## 3. Diseño

### 3.1 El evento

`catalog.pricing.changed.v1`, en el outbox de la plataforma y en la misma transacción que el cambio:

```json
{ "tenantId": "guid", "variantIds": ["guid"] }
```

`variantIds: null` significa «cualquier línea del tenant». El evento **no lleva precios**: el consumidor relee el catálogo, así que
los duplicados y el desorden convergen al valor vigente.

**Se detecta en la unidad de trabajo**, no en los handlers: `CatalogPricingChanges.Collect(ChangeTracker)`, llamado desde
`CatalogUnitOfWork.SaveChangesAsync`, como hizo 901 en Customers. Un camino nuevo queda cubierto sin acordarse. Reglas:

- Se compara valor original contra actual. Las escalas se comparan **como conjunto de valores por variante**, no por estado de EF; si
  no, cada guardado de un producto publicaría.
- Productos y variantes nuevos no publican: ningún borrador los tiene.
- Desactivar no publica (la línea conserva lo guardado); reactivar sí.
- Un cambio de alcance tenant reemplaza a los de variante del mismo guardado.
- Los ids van en mensajes de hasta 500.
- Un cambio en una lista se publica sin mirar si está asignada a Cotizaciones. Consultarlo abriría una carrera con la asignación, y
  de más sólo cuesta una relectura sin efecto.

El nombre se copia en `QuotationsSubscribedEvents`; una prueba de paridad en Bootstrapper lo ata al de Catalog.

### 3.2 Reparto: una cola por borrador

Un cambio de tasa o de lista puede tocar todos los borradores de un tenant. Hacerlo dentro del mensaje, como 901, puede pasar los
2 minutos del arriendo de `ClaimedOutboxConsumer` y detiene a los demás tenants, porque el consumidor es serial. Por eso va en dos pasos:

1. **Expandir.** El consumidor `quotations.catalog-events` traduce el mensaje a filas de `quotations.draft_catalog_refreshes` con un solo
   `INSERT … SELECT … ORDER BY id ON CONFLICT (quotation_id) DO UPDATE`, en la misma transacción que marca el mensaje procesado. Con
   ids busca por `IX_quotation_items_variant`; con `null`, todos los borradores vivos del tenant.
2. **Actualizar.** El mismo worker toma filas vencidas y procesa cada borrador en su propia transacción.

La tabla: `quotation_id` (PK), `tenant_id`, `requested_at`, `next_attempt_at`, `attempts`. Una fila por borrador, así que **cien
cambios seguidos se juntan en una actualización** si aún no se procesó. La migración sólo crea la tabla y su índice por
`next_attempt_at`: es aditiva y no borra datos. No lleva FK a `quotations`: evitarla ahorra candados cruzados con el guardado del
asesor, y una fila sin borrador se descarta.

- **Reparto justo:** cada lote toma como máximo 10 filas por tenant (`row_number() OVER (PARTITION BY tenant_id ORDER BY
  next_attempt_at)`) y 50 en total.
- **Toma:** la transacción del borrador borra su fila tras un `SELECT … FOR UPDATE SKIP LOCKED`. El candado es el arriendo: si el
  proceso muere, el rollback deja la fila. Si llega otro cambio mientras tanto, su upsert espera y vuelve a insertarla: no se pierde.
- **Fallos:** rollback y, aparte, `attempts + 1` con espera de 5 s, 30 s y luego 5 min. No se abandona; desde el tercer intento se
  registra como `Error`.
- **Espera:** el worker usa el timbre del outbox. Los reintentos vencidos los recoge el siguiente despertar (red de 30 s).

Alternativas descartadas: procesar todo en el mensaje (lo dicho arriba) y un evento de outbox por borrador (no junta cambios y llena
el outbox).

### 3.3 Qué hace con cada borrador

`CatalogPricingApplier`:

1. Bloquea la cotización (`LockAsync`), la relee y comprueba la misma condición de 901: estándar, `Draft`, nunca enviada, sin
   eliminar. `FollowsCustomerTaxData` pasa a llamarse `FollowsLiveData`, porque ahora la usan los dos.
2. Toma una foto de líneas y totales.
3. Aplica la regla de redondeo vigente **antes** de fijar precios. Después sería redondear dos veces.
4. Lee el catálogo con `FindManyAsync` y fija precio y tasa en cada línea que tenga producto activo y precio en la moneda.
5. Corre `QuotationPricingRecalculation`, **la misma de un guardado**.
6. Compara con la foto. Si nada cambió, no guarda el borrador: sólo borra la fila de la cola.
7. Si cambió: `EnsureAmountsFit`, `Touch` sin miembro (sube `version`), historial, auditoría y guardado.

**Las escalas, el descuento global y la compra mínima también siguen en vivo.** No hay razón para otra regla: un guardado ya los
reaplica, y con precio nuevo y descuento viejo el total cambiaría otra vez la próxima vez que el asesor guarde.

### 3.4 Casos especiales

- **Sin precio en la moneda, inactivo o ausente:** conserva precio e impuesto. Poner 0 o quitar la línea cambiaría lo ofrecido sin que
  nadie lo decida. El descuento se recalcula como en un guardado.
- **Venta al detal:** sigue el precio y el impuesto; el descuento por escala sigue en 0.
- **Total que no cabe** (`QuotationsDomainException` de `EnsureAmountsFit`): el borrador queda como estaba, se registra `Error` y la
  fila sale de la cola. Reintentar daría lo mismo.
- **Límite de consumidor final:** no se exige aquí. Se sigue comprobando al guardar, enviar y convertir.
- **Tenant en eliminación:** el mensaje se procesa sin efecto y las filas se descartan. `QuotationsTenantDataPurger` declara la tabla.
- **PDF:** `QuotationPdfProvider` regenera cuando cambia la `version`. No se genera nada aquí.

### 3.5 Historial, auditoría y concurrencia

- **Historial:** una entrada `Edited` sin miembro. El total va primero para que el límite de 500 caracteres no lo corte:

  > Se actualizó con el catálogo: el total pasó de 119.000 a 130.900. Camiseta – M: precio 119.000 → 130.900; Gorra: IVA 19 % → 5 %.

  Si no caben todas, termina en «y N productos más.». Un cambio sólo de descuento también se nombra.
- **Auditoría:** `quotation.quotation.catalog_pricing_synced`, por `PublishBySystem`.
- **Asesor con el editor abierto:** recibe el `412 concurrency.conflict` de siempre y recarga.
- **Doble evento o desorden:** se relee el catálogo; la segunda pasada no encuentra cambios (CA-8).

### 3.6 Redondeo y compra mínima

Toda actualización usa la regla de redondeo y la compra mínima vigentes, igual que un guardado. Cambiar sólo esos ajustes no la
dispara: son de la empresa, no del producto, y Tenancy no publica nada al cambiarlos. Si el owner lo quiere, es otra tarjeta.

### 3.7 Fronteras y contrato

- Sin referencia nueva entre módulos. `MultiReplicaInventory` (ArchitectureTests) suma el worker nuevo; se nombra en el cierre.
- Sin contrato HTTP nuevo. Para el frontend: habrá más entradas `Edited` sin miembro y más `412`, sobre todo con Shopify.

### 3.8 Borradores que ya están viejos

`ops/2026-12-28-refresh-draft-catalog-prices.sql` inserta un evento de alcance tenant por cada tenant con borradores vivos. Muestra
antes cuántos tenants y borradores alcanza y termina en `ROLLBACK`. Se corre **después** de desplegar todas las réplicas, porque una
réplica vieja no publica: así recoge también lo que cambió durante el despliegue. Nunca va en una migración.

## 4. Riesgos

- **R1.** Un borrador creado, o una línea agregada, en el mismo instante del cambio puede quedar con el precio viejo hasta el siguiente.
  Es la misma carrera aceptada en 901.
- **R2.** Con miles de borradores, la actualización tarda. No se midió; la cola lo hace visible con `requested_at`. El lote y el tope
  por tenant son constantes que se ajustan con datos.
- **R3.** Un borrador cuyo PDF se compartió por fuera sin marcarlo como enviado también cambia de precio (§6).
- **R4.** Shopify manda muchas actualizaciones. `ExternalProductWriter` ya sale sin guardar cuando nada cambió, y la cola junta el resto.

## 5. Pruebas

- **Unitarias de Catalog:** una por fila de §2.2, más las que **no** publican (escalas recreadas iguales, nombre, costo, producto nuevo,
  desactivar, otro canal), el reemplazo por alcance tenant y el corte en 500.
- **Unitarias de Quotations:** cada caso de §3.3 y §3.4, el texto del historial y su corte.
- **Integración:** CA-1 a CA-10 por la API y el procesador, la toma con dos workers, el cambio que llega durante la actualización, el
  reintento, el reparto entre tenants y la purga.
- **Arquitectura y paridad** del nombre y el cuerpo del evento.

## 6. Decisiones pendientes del owner

1. **Correr el script en producción con `COMMIT`.** Cambia de una vez el total de todos los borradores viejos. Recomendación: revisar la
   vista previa y correrlo después del despliegue.
2. **Borradores compartidos por fuera sin «marcar como enviada».** Recomendación: aceptar que también cambien; marcarlos como enviados
   los congela. No frena la implementación.
