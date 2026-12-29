# 901 - Cotizaciones: los borradores siguen los datos tributarios del cliente

- Tarjeta: 901 `[backend]`.
- Rama: `feature/draft-quotation-live-tax-901`, desde `develop` `761f9f143`.

En las rutas, `C/X` es `src/Modules/Customers/Modules.Customers.X`, `Q/X` es `src/Modules/Quotations/Modules.Quotations.X`.

## 1. Qué y por qué

Pedido, literal del owner:

> yo creo que cuando es una cotización en borrador debería tomar los cambios en vivo no usar "fotos"

Y «si» a esta propuesta: cuando se edita la ficha de un cliente, sus cotizaciones **en borrador** toman el excedente de IVA y las
retenciones nuevas, se recalculan y **se guardan** (no se calcula al leer, para que la lista, el PDF y los reportes digan lo mismo).

Caso que lo motivó: la QUO-2026-2006 (borrador) siguió con `customer_vat_surplus = false`, y por eso con IVA, porque al cliente se le
marcó el excedente después de crearla.

**Datos tributarios del cliente**, en este spec: `Customer.VatSurplus`, sus tasas de retención (`customer_tax_rates`) y los municipios
donde es agente retenedor (`customer_withholding_agent_cities`), que deciden su ReteICA.

### Criterios de aceptación

- **CA-1.** Cambiar el excedente de IVA del cliente recalcula y guarda sus borradores: IVA, total y neto.
- **CA-2.** Agregar o quitar una retención del cliente, o un municipio donde es agente, hace lo mismo.
- **CA-3.** Una cotización con facturación propia conserva lo que escribió el asesor (`PartyVatSurplus` y sus retenciones) y sus totales.
- **CA-4.** Un porcentaje municipal editado por el asesor no se pierde si la retención sigue aplicando; si se quita, el historial lo dice.
- **CA-5.** No cambian las enviadas, convertidas, anuladas, vencidas, eliminadas, las de proyecto ni los pedidos.
- **CA-6.** El precio, el descuento y la tasa de IVA de cada línea no cambian.
- **CA-7.** Cada borrador que cambia deja una entrada en su historial y en la auditoría. El que no cambia no deja nada ni sube la versión.
- **CA-8.** El evento repetido o en desorden termina en los datos vigentes del cliente.
- **CA-9.** Fusionar clientes deja los borradores movidos con los datos tributarios del que queda.

### Fuera de alcance

Precio y tasa de IVA de los productos; cambios en el catálogo de tasas, en la UVT o en las tasas de la empresa; pedidos; cotizaciones de
proyecto. No hay contrato HTTP nuevo ni migración.

## 2. Lo verificado en el código

- `Quotation.CustomerVatSurplus` y la fuente `Customer` de las retenciones sólo se escriben al crear y en `ChangeClient`.
  `UpdateDetails` y `TaxUnitRefresh` no releen al cliente: guardar el borrador otra vez tampoco lo corrige.
- Quién cambia los datos tributarios de un cliente que ya existe:

| Camino | ¿Los cambia? |
|---|---|
| `UpdateCustomerHandler`, al editar y al completar | Sí, los tres |
| `ImportCustomers`, filas que actualizan o completan | Sí: excedente y retenciones |
| `CustomerMerge` | No los del que queda, pero `CustomerMergeReferences.MoveAsync` le pasa las cotizaciones del fusionado con SQL |
| `CustomerProvisioning` (tienda, Shopify, POS, mensajería) | No: al completar reusa `customer.VatSurplus` |
| Perfiles de facturación (`ManageCustomerBillingProfiles`) | No: son otra tabla y no alimentan la foto |
| `CreateCustomer` | No aplica: un cliente nuevo no tiene borradores |

- Todos guardan por `CustomersUnitOfWork.SaveChangesAsync`. El único guardado directo es `CustomerPhoneBackfillWorker`, que sólo toca el
  teléfono. Ningún SQL crudo de `src` escribe estas columnas (sólo el sembrador de carga, que crea clientes).
- Quotations ya consume eventos de otro módulo: `QuotationsSupportEventsProcessor`, sobre `ClaimedOutboxConsumer`, con
  `quotations.inbox_messages`. Customers ya escribe en el outbox por `CustomersOutboxMessage`.
- Guardar una cotización exige `If-Match` (`SaveQuotationHandler`), y `Version` también decide si su PDF guardado sigue vigente.

## 3. Diseño

### 3.1 El evento

`customers.customer.tax-data-changed.v1`, con payload `{ "tenantId": "<guid>", "customerId": "<guid>" }`.

No lleva los valores: quien lo consume relee al cliente (CA-8), y así tampoco viajan datos del cliente. Se declara en
`CustomersIntegrationEvents` y se copia en `QuotationsSubscribedEvents`, con una prueba de paridad.

**Lo publica la unidad de trabajo, no cada handler.** `CustomersUnitOfWork.SaveChangesAsync` mira el `ChangeTracker` antes de guardar y
agrega un mensaje por cliente, en el mismo guardado, cuando:

1. un `Customer` que ya existía tiene `VatSurplus` modificado;
2. a un `Customer` que ya existía se le agregó o quitó una fila `CustomerTaxRate` o `CustomerWithholdingAgentCity`;
3. un `Customer` recibió su `MergedIntoId`: el mensaje es para el cliente **que queda**. Sale en el primer guardado de la fusión, pero se
   confirma con su transacción, cuando las cotizaciones ya se movieron.

Se descartó publicar a mano en cada handler: son tres caminos hoy, y uno nuevo que lo olvide repite este defecto sin ningún error. La
condición es el cambio, no el guardado: editar el teléfono, o importar mil filas iguales, no publica nada.

### 3.2 Qué borradores siguen al cliente

`Quotation.FollowsCustomerTaxData`: `Status == Draft`, `SentAt is null`, `DeletedAt is null`, `Kind == Standard` y sin plan de proyecto.

Los que tienen facturación propia o consumidor final **también** actualizan su foto del cliente. Hoy las dos fuentes conviven y la del
cliente está inactiva, así que sus totales no cambian (CA-3). Si no se actualizara, volver a «datos del cliente» traería la foto vieja.

### 3.3 Qué hace el agregado

`Quotation.SyncCustomerTaxData(vatSurplus, customerRates, municipal, occurredAt)` devuelve `CustomerTaxSync?`; `null` es que nada cambió.

- `CustomerVatSurplus` toma el valor del cliente. `PartyVatSurplus` y las filas `Billing` no se tocan.
- En la fuente `Customer` se compara por `TaxRateId`, no por posición, porque el orden que devuelve la base no está garantizado:
  - la nacional que el cliente conserva **queda como está**, con su foto;
  - la que ya no tiene se quita, y la nueva entra al final con la foto de hoy (`ForCustomerAsync`, con la fecha del documento);
  - la municipal guardada queda como está, con el porcentaje que haya editado el asesor, mientras el cliente siga siendo agente de ese
    tipo en ese municipio; si dejó de serlo, se quita; si ahora lo es y no había fila, entra la tasa de la empresa. Sin oferta de ese
    tipo en el contexto municipal, la fila no se toca.
- Con algún cambio recalcula con `Touch(null, …)`: sube `Version`, mueve `UpdatedAt` y conserva `UpdatedBy`, como `Expire`.

Conservar la foto de lo que no cambió limita el efecto a lo que se editó en el cliente. Rehacer toda la fuente traería también cambios del
catálogo o de la empresa, que están fuera de alcance, y perdería los porcentajes editados (CA-4).

**La versión sube.** Es el token de concurrencia y lo que invalida el PDF. Consecuencia: el asesor que tenga ese borrador abierto recibe
el `412 concurrency.conflict` que ya existe y debe recargar. Es lo correcto: sus totales en pantalla ya no son los guardados.

**Los descuentos no se recalculan**, igual que en `ChangeClient`. El mínimo de compra se mide con IVA, así que quitar el IVA puede dejar
al documento por debajo; eso se vuelve a evaluar en el siguiente guardado, como hoy. Recalcular aquí releería escalas del catálogo (CA-6).

### 3.4 El consumidor

`QuotationsCustomerEventsProcessor` y `QuotationsCustomerEventsWorker`, consumidor `quotations.customer-events`, calcados de los de
Soporte: timbre `DoorbellQueues.Outbox`, reclamo de 2 minutos y reintento a los 5 s, 30 s y 5 min, sin abandonar.

Por mensaje:

1. Payload ilegible: se registra y se marca procesado. Empresa con eliminación pedida (`ITenantDeletionState`): procesado sin efecto.
2. Lee los ids de los borradores de ese cliente (`IQuotationRepository.ListDraftIdsFollowingCustomerAsync`; usa `IX_quotations_client`).
   Sin borradores no lee al cliente.
3. Trabaja **cada borrador en su propio scope y su propio guardado**, con `CustomerTaxDataApplier`.
4. Marca el mensaje procesado, en una transacción propia, sólo si ningún borrador quedó pendiente.

El de Soporte hace todo en una transacción porque toca una sola cotización. Aquí un cliente puede tener muchas, y una en conflicto no debe
deshacer ni frenar a las demás. Es seguro porque aplicar dos veces no cambia nada (`SyncCustomerTaxData` devuelve `null`).

| Falla en un borrador | Qué pasa |
|---|---|
| `RequestConcurrencyException`: el asesor guardó a la vez | Sigue con los demás y al final lanza: el mensaje se reintenta |
| `QuotationsDomainException`: el total nuevo no cabe (`EnsureAmountsFit`) | Error en el log con su id y se salta: reintentar da lo mismo |
| Cualquier otra | Como el conflicto: sigue con los demás y se reintenta |

**Desorden y concurrencia.** Siempre se relee al cliente. Cada borrador va en su transacción, que toma `FOR UPDATE` sobre la fila antes de
leer el borrador y el cliente, así que dos réplicas van en serie. `Version` sola no bastaba (hallazgo de revisión): quien no ve cambio no la
sube, y otro que había leído datos viejos los guardaba encima. El mismo candado cubre la fusión, que cambia `client_id` sin subirla.

**Módulo apagado.** No se comprueba, como en el consumidor de Soporte: así una empresa que vuelve a activar cotizaciones no
encuentra borradores viejos. No escribe nada fuera de los datos de la empresa.

**Cuánto tarda.** Lo que tarde el timbre, normalmente menos de un segundo; hasta 10 s con Valkey caído.

### 3.5 Historial y auditoría

- Una entrada `Edited` por borrador, sin miembro y en el mismo guardado. `Edited` ya existe y `memberId` ya admite nulo, así que el
  contrato no cambia. Texto: «Cambiaron los datos tributarios del cliente: ahora tiene excedente de IVA; se agregó Retefuente compras; se
  quitó ReteICA Bogotá (se descartó la tarifa editada: 0,5 %).» Sólo lleva las partes que cambiaron, en ese orden.
- Auditoría `quotation.quotation.customer_tax_synced` con `PublishBySystem`. Quién editó al cliente ya queda en la auditoría de Customers.

### 3.6 Purga del outbox

`TenantOutboxPurge.Holds` **no cambia**: esa lista es para consumidores con efecto fuera de los datos de la empresa, y éste sólo escribe
cotizaciones. El `tenantId` plano del payload basta para que la purga encuentre el mensaje.

### 3.7 Los borradores que ya están desactualizados

El evento sólo sale cuando algo cambia, así que la QUO-2026-2006 no se corrige sola: su cliente ya tiene la marca. Hace falta una
corrida única.

No va en una migración: haría que un despliegue pisara valores guardados, y la regla del repo lo deja en manos del owner. Va como
`ops/2026-12-28-refresh-draft-customer-tax.sql`, que inserta un evento por cada cliente con borradores que califican. El consumidor hace
el resto, con historial y auditoría, y no toca los que ya están bien. Muestra primero cuántos hay y termina en `ROLLBACK`, como
`2026-10-30-repair-history-direction.sql`. Correrlo con `COMMIT` en producción, después de desplegar, lo decide el owner.

Mientras tanto, un borrador suelto se corrige quitando y volviendo a poner la marca en el cliente, con un guardado cada vez.

## 4. Riesgos

- **R1. Carrera al crear.** Si el asesor crea un borrador, o le cambia el cliente, justo mientras otra persona edita la ficha, el
  borrador puede confirmarse con los datos viejos después de consumido el evento. La ventana es lo que dura esa petición. Se acepta: lo
  corrige el siguiente cambio de la ficha.
- **R2. Despliegue gradual.** Una réplica vieja no publica el evento. El script de §3.7, corrido al terminar el despliegue, lo cubre.
- **R3. Importación grande.** Un evento por cliente que cambió, en serie. Sin borradores cuesta una consulta con índice.

## 5. Pruebas

Unitarias: qué publica Customers, las reglas de §3.2 y §3.3, el texto del historial, el payload y la paridad del nombre. Integración: los
caminos de Customers que publican y los que no, y el consumidor de punta a punta (CA-1 a CA-9), con la carrera, el evento repetido, el
borrador que no cabe y la empresa en eliminación. El detalle está en el plan.

`tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` gana la entrada del worker nuevo: se nombra en el comentario de cierre.

## 6. Decisiones pendientes del owner

Sólo una, y no frena la implementación: correr en producción el script de §3.7.
