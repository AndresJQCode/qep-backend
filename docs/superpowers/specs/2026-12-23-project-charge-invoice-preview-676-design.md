# 676 — Proyectos: disponibilidad y vista previa de la factura de un cobro

- Tarjeta: 676. Rebanada 20 de 21. Habilita la 677 (emitir), <https://trello.com/c/8ItPojCQ>, que queda fuera del lote.
- Rama: `feature/project-billing-lot-662`, desde `develop` `b97d86ca9`. Lote apilado: 725, 662, 664, 668, 670, 672, 673, **676**.

En las rutas de este documento, `src/Modules/<M>/Modules.<M>` se abrevia así: `P` Projects, `I` Invoicing, `G` Siigo y `Q` Quotations; `B` es
`src/Bootstrapper`. `P.Domain/X.cs` es `src/Modules/Projects/Modules.Projects.Domain/X.cs`. `T<M>` es `tests/Modules/<M>/Modules.<M>`.

## 1. Qué y por qué

Antes de emitir, decir qué le falta al cobro para facturarse y mostrar cómo quedaría la factura.

Pedido del owner, literal: «agrupa todas las tarjetas que puedas trabajar en esta sesion y así correr un solo gate»
Prototipo: ninguno (la tarjeta no trae uno)
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

Criterios de aceptación (copiados de la tarjeta; el número es para citarlos):

- (CA-1) La vista previa cuadra al centavo con el total del cobro, también con anticipo descontado.
- (CA-2) Lo que falta (datos del cliente, producto de Siigo del tipo de servicio, conexión, prefactura sin aceptar, orden de compra exigida) sale en una sola lista, no de a uno.
- (CA-3) Si el cobro tiene orden de compra del cliente, su número va en las observaciones.
- (CA-4) Las retenciones salen aquí y no en la prefactura.
- (CA-5) Hacen falta los dos permisos; con uno solo responde 403.
- (CA-6) Consultar no crea nada en el proveedor.

Contrato aprobado por el owner (2026-12-22): bajo `/api/v1/tenants/{tenantId}/projects/{id}/charges/{chargeId}/electronic-invoice`, con
`invoicing.invoice.issue` y `projects.billing.manage`.

- `GET …/availability`: si se puede emitir y, si no, todo lo que falta, incluida la orden de compra del cliente cuando el proyecto la exige.
- `GET …/preview`: líneas, IVA, retenciones, observaciones y total.
- La forma sigue la de los pedidos; los campos exactos se comentan al cerrar.
- Lo que no cambia: la disponibilidad y la vista previa de los pedidos.

Fuera de esta rebanada: emitir (677). Atajos aprobados por el owner: ninguno.

## 2. Diseño

### 2.1 Términos

- **Facturación electrónica** (`Invoicing`): emisión y seguimiento de las facturas legales de pedidos y de **Cobros** de proyectos. cambia: ya no es sólo de pedidos

### 2.2 Depende de

- **664:** `ProjectInvoiceGate`, `ProjectInvoiceGateReader`, `ProjectCharge.PurchaseOrderId` e `IClientPurchaseOrderRepository`.
- **668:** `RequiresPreInvoice`, dentro de `CanInvoice(gate)`, e `IsByHours`.
- **670:** el hito agregado llega en `ProjectBillingPlanReader.ReadAsync(...).Milestones`, con su `PhaseId`; ese lector es el único que usa `IProjectsBillingPlanSource`.
- **673:** `ListItemValuesAsync` en ese puerto. No se cambia: aquí nace otro método, con el tipo de servicio.
- **675** (en `develop`): `InvoiceKind.ProjectCharge`. **724** (en `develop`): `AdvanceSplit`.

### 2.3 Lo verificado en el código

- **Un cobro de hito no tiene líneas ni tipo de servicio:** sólo base gravada, exenta e IVA congelados. Uno por horas tiene una línea por registro, sin descontar.
- El IVA de un cobro por horas se calcula por tipo de servicio (`ChargeDraftCalculator.TaxesOf`). El de un hito es una parte en centavos del IVA de la
  cotización (`CentDistribution`): puede quedar un centavo distinto de `round(base × tasa)`.
- Siigo recalcula el IVA **por ítem** desde la base a dos decimales, y `SiigoInvoiceBuilder` ya lo predice (`Resolve`). El IVA no se puede mandar.
- `SiigoInvoicingOperations.PrepareAsync` tiene una sobrecarga que recibe el `SiigoInvoiceInput` ya leído. Sus dos modos escriben en la bandeja de ciudades del exterior.
- Esa bandeja guarda un `order_id`, y Geography y Quotations lo usan para buscar el pedido. Un id de cobro ahí no es de ningún pedido.
- `SiigoInvoiceBuilder` exige vendedor (`seller_unlinked`), forma de pago de la cuenta (`payment_unlinked`) y pesos (`currency_unsupported`).
- Las retenciones de un documento las calcula Quotations (`WithholdingCandidates`, `WithholdingBases`); no hay otra copia de esa regla.
- **El módulo `invoicing` exige `orders`, y `projects` también** (`TenantModuleKeys`: `[Projects] = [Quotations, Orders]`, `[Invoicing] = [Orders]`). Una empresa
  con Proyectos ya tiene `orders`, así que **puede prender `invoicing`**. La duda que dejó la 675 no se sostiene: la dependencia no se toca.

### 2.4 Quién es dueño de qué

```text
I.Api  ──►  handlers de I.Application ──► IInvoicingProjectCharges ──► B/InvoicingProjectCharges ─┐
                    │                                                                            ├─► B/ProjectChargeInvoiceSource
                    └► IInvoicingProvider.PrepareProjectChargeAsync ► B/SiigoInvoicingProvider   │        ├─► P: IProjectChargeInvoicing
                              └► G: SiigoInvoicingOperations ► ISiigoProjectChargeSource ► B/…  ─┘        └─► Q: IExternalProjectInvoicing
```

**Las rutas son de Invoicing**, aunque cuelguen de `/projects`, igual que las de los pedidos cuelgan de `/orders`: la factura, el proveedor y el permiso de emitir
son suyos, y la 677 pone ahí las demás. Ningún módulo de negocio referencia a otro: los cruces son puertos con adaptador en Bootstrapper. `InvoicingLayerTests`,
`ProjectsLayerTests`, `SiigoLayerTests` y `QuotationsLayerTests` no se modifican.

| Pieza | Capa | Qué hace |
| --- | --- | --- |
| `ProjectCharge.InvoiceBlockers(gate)` | `P.Domain` | Todo lo que impide facturar. `CanInvoice(gate)` pasa a ser «la lista está vacía». |
| `ProjectInvoiceLines` | `P.Domain` | Función pura: las líneas de la factura, al centavo con el cobro (§2.6). |
| `IProjectChargeInvoicing` y `ProjectChargeInvoicing` | `P.Application` | El cobro visto por un facturador. Autoriza `projects.billing.manage`. |
| `IProjectsBillingPlanSource.ListServiceValuesAsync` | Puerto en `P.Application`, adaptador en `B` | El valor cotizado por fase y tipo de servicio. No suma. |
| `Quotation.ProjectServiceValues` | `Q.Domain` | Lo proyecta de `ProjectPlanLines`, con la tasa efectiva del documento. |
| `IExternalProjectInvoicing` y `ExternalProjectInvoicingService` | `Q.Application` | A quién se le factura, qué le falta y las retenciones que aplican. |
| `ProjectChargeInvoiceSource` | `B` | Junta Proyectos y Quotations una sola vez para los dos adaptadores. |
| `IInvoicingProjectCharges` | Puerto en `I.Application`, adaptador en `B` | Lo que Invoicing necesita para elegir proveedor. |
| `ProjectChargeInvoiceReader` | `I.Application` | **El único camino** de las dos rutas: lista completa y factura armada. |
| `IInvoicingProvider.PrepareProjectChargeAsync` | Puerto en `I.Application`, adaptador en `B` | Arma sin escribir. |
| `ISiigoProjectChargeSource` | Puerto en `G.Application`, adaptador en `B` | El cobro como `SiigoInvoiceInput`. |
| `SiigoBilledPartyReader` | `B` | La ciudad y el teléfono de la parte: sale de `SiigoOrderSource` sin cambios y lo usan los dos. |

La 677 reutiliza el mismo armado: `PrepareProjectChargeAsync` ya devuelve el cuerpo exacto y la versión del cobro. Aquí no se le pone un modo «emitir», ni
candados, ni consultas de facturas del cobro: hoy nadie las crea y serían código sin uso.

### 2.5 Qué falta, en una sola lista (CA-2)

`ProjectChargeInvoiceReader` no se detiene en el primer problema. Junta, en este orden y sin repetir un `code` con la misma `reference`:

| De dónde | `code` | `reference`, `label` |
| --- | --- | --- |
| El cobro (`InvoiceBlockers`) | `projects.charge.pre_invoice_not_accepted`, `projects.charge.purchase_order_required` | — |
| El cobro, total 0 | `projects.charge.nothing_to_bill` (el anticipo lo cubrió todo: no hay qué facturar) | — |
| El cliente | `customer_identification_missing`, `customer_country_missing`, `customer_city_missing`, `order.order.billed_person_type_required` | — |
| El consumidor final pasa el tope de su país (lo calcula Quotations) | `order.billing.final_consumer_over_limit`, el de un pedido | — |
| La empresa y su asignación | `invoicing.invoice.no_company`, `invoicing.invoice.no_connection` | — |
| El Proveedor de facturación rechaza | `invoicing.invoice.currency_unsupported`, `invoicing.invoice.no_connection` | — |
| El armado | Los de `SiigoMissing`: `variant_unlinked`, `tax_unlinked`, `seller_unlinked`, `payment_unlinked`, `withholding_unlinked`, `settings_incomplete`… | Los de hoy |
| La conexión no se puede usar | `invoicing.connection_unavailable` | — |
| No cuadra | `invoicing.invoice.totals_mismatch` | — |

- **Ningún código es nuevo.** Cada elemento lleva el que ya existe para ese problema, y la pantalla ya traduce los de los pedidos.
- **Un cobro que no está `Confirmed`** da un solo elemento y ahí termina: `projects.charge.not_confirmed` (borrador o anulado), `.invoiced` o `.paid`. No le falta un dato: no es el momento.
- **Un cobro `Confirmed` en 0** no se arma ni se llama al proveedor, pero su lista sí trae los datos del cliente y `no_company` o `no_connection`.
- **El producto del tipo de servicio** es `variant_unlinked`, con la variante en `reference` y, en `label`, la descripción de la línea, que nombra el tipo.
- **Sin conexión asignada, o sin configurar, no se puede decir si falta el producto:** el vínculo es de cada cuenta de Siigo. La lista trae la prefactura, la orden,
  los datos del cliente y la conexión; lo propio de la cuenta sale cuando la haya. Con una conexión pausada o con la clave rechazada sale **todo** junto.
- Los tres `customer_*` los calcula Quotations, para que salgan también sin proveedor. Cuando el proveedor los repite, se quita el repetido.
- `order.order.billed_person_type_required` sólo si la empresa exige el tipo de persona al facturar, la misma opción que rige los pedidos.

```csharp
// P.Domain/ProjectCharge.cs
public IReadOnlyList<string> InvoiceBlockers(ProjectInvoiceGate gate);   // códigos, en el orden de la tabla
public bool CanInvoice(ProjectInvoiceGate gate) => InvoiceBlockers(gate).Count == 0;
```

`SetInvoice` toma de ahí el código que lanza un cobro `Confirmed` (el primero), y conserva sus mensajes y sus demás errores. `ProjectInvoiceGate` lo arma sólo
`ProjectInvoiceGateReader`. El total 0 lo agrega `ProjectChargeInvoicing`, no `InvoiceBlockers`: escribir a mano la factura de un cobro en 0 se puede hoy y no cambia.

### 2.6 Las líneas, al centavo (CA-1)

Los montos salen **siempre del cobro**: `TaxableBase`, `ExemptBase`, `TaxAmount` y `Total`. Las líneas los reparten y nunca los deciden.

```csharp
// P.Domain/ProjectInvoiceLines.cs
public sealed record ProjectInvoiceService(Guid ServiceTypeId, string Name, Guid VariantId, bool IsService, int TaxPercentage, decimal Value);
public sealed record ProjectInvoiceLine(ProjectInvoiceService Service, decimal Base, decimal TaxAmount);

public static class ProjectInvoiceLines
{
    public static IReadOnlyList<ProjectInvoiceLine> OfHours(
        IReadOnlyList<ProjectInvoiceService> services, ProjectAdvanceSplit advance, ProjectChargeAmounts amounts);
    public static IReadOnlyList<ProjectInvoiceLine> OfAmounts(IReadOnlyList<ProjectInvoiceService> services, ProjectChargeAmounts amounts);
}
```

Una línea por tipo de servicio, con cantidad 1. El orden es fijo, porque decide el centavo de un empate: tasa descendente y después id del tipo, el de `TaxesOf`.

**Paso A. La base de cada tipo.**

- **Por horas** (`IsByHours`): `Value` es la suma de las líneas congeladas del tipo, con su tasa congelada. Se le resta su parte del anticipo: `AdvanceSplit.Taxable`
  se reparte con `CentDistribution` entre los tipos gravados, según su `Value`, y `AdvanceSplit.Exempt` entre los exentos. Por la definición de
  `AdvanceSplit`, los gravados suman exactamente `TaxableBase` y los exentos `ExemptBase`.
- **Hito o soporte:** `Value` es lo cotizado del tipo. `TaxableBase` se reparte entre los tipos gravados y `ExemptBase` entre los exentos, en la misma proporción.
  - Soporte: el tipo del soporte. Hito de entrega de una fase (`PhaseDelivery` con `PhaseId`) **acordado por monto**, también el agregado de la 670: los
    tipos de esa fase. Es la regla de `ProjectMilestoneAllocation`: sólo ese hito toma de la mezcla de su fase. «Por monto» es `AgreedByAmount`, el dato
    original: el recálculo de la 670 le pone porcentaje y no lo cambia.
  - Cualquier otro hito, también el de entrega acordado por porcentaje: los tipos de todo el alcance no opcional, sin el soporte.
  - Si el hito por monto pasa el valor de su fase, el resto salió de la mezcla general: cuando el IVA del cobro no sale de las tasas de la fase, entran
    los tipos del alcance con las tasas gravadas que a la fase le faltan.
  - Si la fase no tiene ningún tipo gravado (o exento) y el hito sí trae esa base, ese lado usa los de todo el alcance: el hito tomó de la mezcla general.
  - **Con dos tasas gravadas** el cobro no dice cuánto va a cada una, pero su IVA sí: `base₁ = (100 × TaxAmount − tasa₂ × TaxableBase) / (tasa₁ − tasa₂)`, al centavo y
    entre 0 y `TaxableBase`; el resto va a la otra, y dentro de cada tasa se reparte por valor. Con tres o más se reparte por valor y decide el paso C.
- Una línea en 0 no sale. Un lado con base y sin ningún tipo es un dato roto (la aprobación exige el tipo): lanza, como `NoPlan`.

**Paso B. El IVA de cada línea** es `round(Base × tasa / 100, 2)`, alejándose de cero: lo que calcula Siigo. Si la suma no da `TaxAmount`, las líneas gravadas se
parten, de la de mayor base en adelante (en un empate, el orden fijo), cada una llevándose lo más que pueda de la diferencia, hasta cubrirla. Cada una se parte
en 2 a 5 líneas del mismo producto que suman la misma base y cuyos redondeos dan el IVA exacto. Se prueba con las menos partes; todas valen lo mismo y la última
lleva el resto; la primera parte empieza en `base / partes` y baja de a un centavo, hasta 100.

Ejemplo: base 3.333.333,33 al 19 % da 633.333,33, y el cobro dice 633.333,34. Sale en 1.666.666,66 y 1.666.666,67, con 316.666,67 de IVA cada una. No cambian la
base, el IVA ni el total que el cliente aceptó en la prefactura. Comprobado con 30.000 bases al 5, 8, 19 y 21 %: un centavo se resuelve siempre, con 4 partes
o menos; dos centavos, en más del 90 % (un caso que casi no se da).

**Paso C. Si aun así no cuadra,** no se tapa: `invoicing.invoice.totals_mismatch` en la lista y las dos cifras en `totalsMismatch`. `ProjectChargeInvoiceReader` compara el
total de la factura **armada por el proveedor** con `Total`, sin tolerancia. El peso de tolerancia de los pedidos sigue en `SiigoInvoiceBuilder` y no cambia.

Ejemplo de la mesa 16 (724): horas 480.000 al 19 % y 5.280.000 exentas, anticipo 4.000.000. Líneas de 146.666,67 (IVA 27.866,67) y 1.613.333,33: total 1.787.866,67, el del cobro.
Sumar las horas sin descontar daría 5.851.200.

### 2.7 A quién, con qué producto y con qué cuenta

- **Producto:** la variante del tipo de servicio, y el proveedor pone su código por el vínculo que ya usa en los pedidos. Por horas, la que el tipo tiene hoy, también archivado;
  en un hito, la que congeló la cotización. Descripción: `{concepto} ({tipo})`.
- **Empresa:** la congelada del cobro o, en un hito, la de `ProjectBillingIssuerFacts.CompanyIdOf`. La conexión es la asignada a esa empresa, como en un pedido.
- **Cliente:** con cotización, la misma precedencia de un pedido (consumidor final, parte de facturación, ficha del cliente); en blanco, la ficha. `ResolvePartyAsync` se
  extrae de `ExternalOrderInvoicingService` y lo usan los dos.
- **Vendedor:** el responsable del proyecto (`Project.ResponsibleMemberId`). Sin vínculo en Siigo es `seller_unlinked`, con su nombre.
- **Forma de pago:** la de la cuenta de la prefactura vigente o, si no tiene, la de `ProjectBillingIssuerFacts.PayeeOf`. Es un solo pago por el neto, con fecha de hoy en la zona de la empresa.
- **Observaciones (CA-3):** `Cobro 12. Orden de compra OC-2026-311. Anticipo. Proyecto Portal de clientes.` La orden sólo sale si está vigente (`PurchaseOrdersInForce`), y va
  antes que los textos largos para que el tope de 4.000 no la corte. Las arma Proyectos; `SiigoInvoiceInput` suma `string? Observations = null`, y con `null` sale el texto de
  los pedidos. No van en `additional_fields.purchase_order`: Siigo lo rechaza (`siigo.md`).

### 2.8 Retenciones (CA-4)

- **Las tasas.** Con cotización, las de su fuente vigente (cliente o facturación propia), con su municipio. En blanco, las de un pedido que nace sin cotización:
  `OrderCustomerWithholdings.ResolveAsync`, con la empresa que factura.
- **La UVT** es la del año de hoy (`TaxUnitsAsync`): la cotización puede ser de otro año.
- **La base** es la del cobro, ya con el anticipo descontado, por alcance (bienes o servicios, según el producto de cada línea). La base mínima se mira sobre este cobro.
- Todo pasa por `WithholdingCandidates` y `WithholdingBases`: Quotations expone el cálculo y nadie lo copia.
- **El monto que se muestra es el que va a calcular Siigo:** ReteFuente por ítem y ReteICA sobre el total. Así `total − withholdingAmount = netTotal` cuadra, y es lo que suma el pago.
- La prefactura no cambia: ni su PDF, ni la página, ni el correo llevan retenciones.

### 2.9 Contrato

`GET …/electronic-invoice/availability` → 200 `ProjectChargeInvoiceAvailabilityDto`:

| Campo | Tipo | Qué es |
| --- | --- | --- |
| `available` | `bool` | `missing` está vacía |
| `missing` | `[{ code, reference, label }]` | §2.5; completa, `[]` si no falta nada. La forma de `InvoiceMissingDto` |
| `companyName` | `string?` | La empresa que factura, como en los pedidos |
| `provider` | `{ key, name }?` | Con quién factura esa empresa; `null` si no tiene |

`GET …/electronic-invoice/preview` → 200 `ProjectChargeInvoicePreviewDto`:

| Campo | Tipo | Qué es |
| --- | --- | --- |
| `draft` | objeto o `null` | La factura. No nulo si el proveedor la pudo armar, aunque falte la prefactura, la orden o la conexión esté pausada |
| `missing` | igual que arriba | **La misma lista**, del mismo lector |
| `totalsMismatch` | `{ qepTotal, computedTotal }?` | Sólo en el paso C |

`draft`:

| Campo | Tipo |
| --- | --- |
| `kind` | `"ProjectCharge"` |
| `currency` | `string` |
| `lines[]` | `{ description, quantity, base, taxPercentage, taxAmount }` |
| `subtotal`, `taxAmount`, `total` | `decimal`: la base, el IVA y el total del cobro |
| `withholdings[]` | `{ name, type, percentage, amount }`, `[]` si ninguna aplica |
| `withholdingAmount`, `netTotal` | `decimal` |
| `observations` | `string` |
| `payments[]` | `{ proofId, providerPaymentTypeId, value, dueDate }`, la forma de los pedidos; `proofId` siempre `null` |

- **Errores:** 403 `authorization.denied` o `tenancy.module_not_enabled`; 404 `projects.project.not_found`; 404 `projects.charge.not_found`. Lo que falta nunca es un error: es una respuesta.
- Funciona con el proyecto pausado, en los dos modos de cobro y en un proyecto en blanco.

#### Desviaciones del contrato

- **D-1. La disponibilidad trae `missing[]` y no `reason` ni `queuedBatchId`.** `reason` lleva un solo motivo y el criterio pide todos juntos; un cobro no entra en tandas.
- **D-2. La vista previa trae un solo `draft`, no `drafts[]`, con las líneas, el IVA, las retenciones y las observaciones.** No hay factura de flete. En los pedidos `total` es
  lo que suman los pagos; aquí es el total del cobro, y aquello es `netTotal`.
- **D-3. Un cobro que no se puede facturar responde 200 con su motivo en la lista, no 422.** En los pedidos es un 422 de las precondiciones; aquí el contrato pide decir todo lo que falta.
- **D-4. Sin conexión asignada, el producto que falta no sale en la lista.** Depende de la cuenta (§2.5).

### 2.10 Permisos (CA-5)

- **La ruta** pide la política nueva `InvoicingPolicies.ProjectChargeInvoice` (`invoicing.project_charge.invoice`), que exige los **dos** permisos. Vive fuera de
  `InvoicingPermissions` para que no se cuente como permiso, como `ProjectsPolicies`. Se registra en `InvoicingRegistration`: sin ella el síntoma es un 500.
- **El handler** repite las dos mitades, cada una en su módulo: `InvoiceSupport.AuthorizeAsync` (empresa, `invoicing.invoice.issue`, módulo `invoicing`) y, dentro de
  `ProjectChargeInvoicing`, `ProjectsAuthorization.EnsureAsync` (empresa, `projects.billing.manage`, módulo `projects`). Las dos van antes de leer el cobro.
- Otra empresa es 403, nunca 404. Todo método de repositorio recibe `tenantId`; un cobro de otro proyecto de la misma empresa es 404.

### 2.11 Consultar no escribe (CA-6)

`PrepareProjectChargeAsync` arma con `SiigoPreparationMode.ReadOnly` (nuevo): no busca ni crea el cliente, no llama a Siigo y **tampoco anota la ciudad del
exterior**, a diferencia de `Preview`. No nace ninguna fila en `invoicing.invoices` ni en ningún otro módulo. Ningún candado, ninguna auditoría. Las credenciales se miran sin red
(`EnsureConnectionUsableAsync`), así que tampoco nace una fila en `invoicing.call_failures`.

Límite que queda: a un cliente del exterior con una ciudad sin vincular le sale `customer_city_unlinked`, y el operador no se entera solo. La bandeja sólo conoce pedidos (§2.3).
Se nombra al cerrar, para que la 677 decida con su contrato.

### 2.12 El puerto del proveedor

```csharp
// I.Application/InvoicingProviderContracts.cs
public sealed record ProjectChargePreparationRequest(Guid TenantId, Guid ConnectionId, Guid ProjectId, Guid ProjectChargeId);
public sealed record PreparedInvoiceLine(string Description, decimal Quantity, decimal Base, int TaxPercentage, decimal TaxAmount);
public sealed record PreparedWithholding(string Name, string Type, decimal Percentage, decimal Amount);
public sealed record PreparedInvoiceDetail(
    IReadOnlyList<PreparedInvoiceLine> Lines, IReadOnlyList<PreparedWithholding> Withholdings, string Observations);   // ToString sin datos
// PreparedInvoice suma, sin valor por defecto: PreparedInvoiceDetail Detail

// I.Application/InvoicingPorts.cs
Task<InvoicePreparation> PrepareProjectChargeAsync(ProjectChargePreparationRequest request, CancellationToken ct);   // en IInvoicingProvider
public interface IInvoicingProjectCharges
{
    Task<InvoicingProjectChargeRef> GetAsync(Guid tenantId, Guid projectId, Guid chargeId, CancellationToken ct);   // 403 y 404 los lanza Proyectos
}
public sealed record InvoicingProjectChargeRef(
    Guid ChargeId, string Currency, Guid? CompanyId, decimal Total, bool CanBePrepared, IReadOnlyList<InvoiceMissing> Missing);
```

- **Lo que se muestra sale del armado, no de otra cuenta:** `SiigoInvoiceBuilder` llena `Detail` con los mismos ítems, retenciones y observaciones que serializa. Los pedidos también lo
  llenan y ninguna respuesta suya lo usa: su cuerpo, sus DTO y sus códigos quedan iguales.
- `CanBePrepared` es «está `Confirmed` y su total no es 0». Sin eso no se llama al proveedor.
- Un proveedor asignado que ya no está registrado es `invoicing.connection_unavailable` en la lista.
- Cada petición lee el cobro dos veces, una para elegir el proveedor y otra al armar, como en los pedidos. Son consultas constantes. Si el cobro cambia en medio, el total armado se compara
  con el primero y sale `totals_mismatch`; volver a consultar lo corrige.

### 2.13 Base de datos, concurrencia y despliegue

Sin tablas, columnas ni migración. Sin purga ni sondas. Sin SQL entre módulos: `ListServiceValuesAsync` lee el modelo de EF de Quotations, sin rastreo y con `DeletedAt == null`. Durante el
despliegue un pod viejo responde 404 en las dos rutas; el frontend sale después. La 675 no tiene que estar antes en producción por esta tarjeta, pero sí por la 677.

### 2.14 Decisiones tomadas

Decisión tomada: las dos rutas son del módulo Invoicing; alternativa: que las exponga Proyectos y llame a Invoicing; se deshace con: mover los dos `MapGet`, sin cambiar la URL.
Decisión tomada: la dependencia del módulo `invoicing` sobre `orders` no cambia, porque `projects` también exige `orders`; alternativa: quitarla; se deshace con: editar `Dependencies` en `TenantModuleKeys`.
Decisión tomada: un hito se reparte entre los tipos de servicio de su fase, o de todo el alcance, en proporción a lo cotizado; alternativa: una sola línea con el tipo por defecto; se deshace con: cambiar los servicios que `ProjectChargeInvoicing` le pasa a `OfAmounts`.
Decisión tomada: una diferencia de centavos en el IVA se resuelve partiendo las líneas gravadas, de la mayor en adelante; alternativa: aceptar hasta un peso, como los pedidos; se deshace con: quitar el paso B y usar la tolerancia al comparar.
Decisión tomada: una línea por tipo de servicio, no por hora; alternativa: una por hora, que redondea distinto y descuadra; se deshace con: agrupar por registro en `OfHours`.
Decisión tomada: el vendedor es el responsable del proyecto; alternativa: el asesor de la cotización, que un proyecto en blanco no tiene; se deshace con: cambiar el id en `ProjectChargeInvoicing`.
Decisión tomada: la forma de pago sale de la cuenta de la prefactura vigente y, sin ella, de la de hoy; alternativa: siempre la de hoy; se deshace con: usar sólo `PayeeOf`.
Decisión tomada: las retenciones salen de la cotización, con la UVT de este año, o del cliente si el proyecto es en blanco; alternativa: siempre las que el cliente tiene hoy; se deshace con: usar `OrderCustomerWithholdings` en los dos casos.
Decisión tomada: la base mínima de una retención se mira sobre cada cobro; alternativa: sobre lo acumulado del proyecto; se deshace con: pasar otra base al cálculo.
Decisión tomada: consultar no anota la ciudad del exterior en la bandeja del operador; alternativa: anotarla con el id del cobro; se deshace con: usar `SiigoPreparationMode.Preview`, cuando la bandeja sepa de cobros.
Decisión tomada: la factura armada se muestra aunque falte la prefactura o la orden; alternativa: ocultarla; se deshace con: devolver `draft` nulo si `missing` no está vacía.
Decisión tomada: un cobro que quedó en 0 por el anticipo no se factura electrónicamente; alternativa: emitir una factura en 0; se deshace con: quitar `nothing_to_bill` de la lista.

No es reversible con un solo commit el contrato de D-1 a D-3. Se decide aquí por la regla del 2026-12-06 de `CLAUDE.md` y se nombra para «Code Review».

### 2.15 Alternativas descartadas

- **Camino corto: mandar las líneas congeladas tal cual.** Van sin descontar: la factura saldría por más de lo que dice el cobro.
- **Camino corto: una línea «Ajuste» por la diferencia.** Le cobra al cliente un concepto que no aceptó.
- **Camino corto: comprobar la prefactura y la orden en el handler de Invoicing.** Es copiar la regla; la próxima exigencia no llegaría aquí.
- **Camino corto: armar la vista previa en Invoicing sin el proveedor.** Mostraría una factura distinta de la que se va a mandar.
- **Camino corto: que `CanInvoice` devuelva sólo el primer motivo.** Sale de a uno, que es lo que el criterio prohíbe.
- **Volver a correr `ProjectMilestoneAllocation.Allocate` para saber la mezcla de un hito.** No garantiza lo congelado (regla de la 631).
- **Volver a correr `TaxesOf` sobre lo congelado.** Si su criterio cambia, un cobro viejo no cuadraría con sus bases; `AdvanceSplit` se deriva de ellas.
- **Pasar las retenciones por Proyectos.** El cálculo es de Quotations, y la prefactura terminaría mostrándolas.
- **Un `PrepareAsync` con pedido o cobro opcionales.** Todo proveedor tendría que decidir qué hacer con los dos nulos.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| --- | --- |
| Rutas, handlers y DTO | `I.Api/ElectronicInvoiceEndpoints.cs`; `I.Application/Invoices/GetInvoiceAvailability.cs` y `PreviewInvoice.cs` |
| Destino, proveedor y códigos | `ResolveTargetAsync`, `FindAssignedAsync` y `RefusedBy` en `I.Application/Invoices/InvoiceSupport.cs` |
| Puerto de Invoicing con adaptador que sólo traduce | `IInvoicingOrders` y `B/InvoicingOrders.cs` |
| Contrato de un módulo para un facturador | `Q.Application/IExternalOrderInvoicing.cs` y `ExternalOrderInvoicingService.cs` |
| Armar desde un `SiigoInvoiceInput` ya leído | La segunda sobrecarga de `PrepareAsync` en `G.Application/Invoicing/SiigoInvoicingOperations.cs` |
| Fuente de Siigo | `ISiigoOrderSource` en `G.Application/SiigoPorts.cs` y `B/SiigoOrderSource.cs` |
| Regla `Can…` que lee el composer | `CanInvoice` y `ActionsOf` (`P.Application/ProjectChargeComposer.cs`) |
| Función pura en centavos | `ChargeDraftCalculator.TaxesOf` en `P.Domain/ProjectChargeDraft.cs` y `CentDistribution` |
| Lectura del cobro congelado | `FrozenAsync` en `P.Application/ProjectChargeDrafts.cs` |
| Método nuevo en el puerto del plan | `FindAsync` en `B/ProjectsBillingPlanSource.cs` |
| Política con más de un permiso | `P.Application/ProjectsPolicies.cs` y su registro en `B/Registration/ProjectsRegistration.cs` |
| Retenciones sin cotización | `Q.Application/OrderCustomerWithholdings.cs` |
| Pruebas con Siigo ficticio | `TInvoicing.IntegrationTests/InvoicingApiHarness.cs`, `InvoicingSiigoSeed.cs` y `FakeSiigoApi.cs` |
| Siembra de un cobro confirmado por horas | `SeedChargeAsync` y `FrozenLine` en `TProjects.IntegrationTests/ProjectsApiHarness.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: 403 y nunca 404 para otra empresa, en doble capa; una política por permiso registrada a mano; BFF con el motivo en el DTO; no inventar; TDD con evidencia.
- `.claude/rules/invoicing.md`: Invoicing no nombra a un proveedor; el orden de las precondiciones; un DTO no devuelve la petición; en pruebas, el proveedor ficticio enlaza su conexión.
- `.claude/rules/siigo.md`: la disponibilidad no anota ciudades; los pagos suman el total que calcula Siigo; ReteFuente por ítem y ReteICA en la factura; sin `additional_fields.purchase_order`; `send_to_dian` nunca se prende en una prueba.
- `.claude/rules/projects.md`: los montos salen del cobro y no de la suma de sus líneas; `AdvanceSplit` no se recalcula; el dinero sale por `ProjectBillingPlanReader`; las `Can…` deciden y el composer nombra; la opción de la prefactura se lee viva.
- `.claude/rules/quotations-pos-catalog.md` y `.claude/rules/sql-entre-modulos.md`: sin SQL nuevo por nombre.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre.

## 5. Archivos

**Projects**

- `P.Domain/ProjectCharge.cs`: `InvoiceBlockers`; `CanInvoice` y `SetInvoice` lo usan.
- `P.Domain/ProjectInvoiceLines.cs` (nuevo): §2.6.
- `P.Application/IProjectChargeInvoicing.cs` (nuevo): el puerto y `ProjectChargeInvoicingFacts` (cobro, cliente, cotización, empresa, moneda, hoy, versión, montos, líneas, lo que lo frena, cuenta, responsable y observaciones).
- `P.Application/ProjectChargeInvoicing.cs` (nuevo): autoriza, lee y arma.
- `P.Application/ProjectsPorts.cs`: `ListServiceValuesAsync` y `ProjectsQuotedServiceValue`.
- `P.Application/ProjectBillingPlanReader.cs`: el método que lo llama.

**Quotations**

- `Q.Domain/ProjectPlanLines.cs` y `Quotation.cs`: `ProjectServiceValue` y `ProjectServiceValues`.
- `Q.Domain/WithholdingCandidates.cs` o un archivo a su lado: el cálculo expuesto para unas bases dadas.
- `Q.Application/IExternalProjectInvoicing.cs` y `ExternalProjectInvoicingService.cs` (nuevos).
- `Q.Application/ExternalOrderInvoicingService.cs` y `BilledPartyResolver.cs` (nuevo): la parte facturada, extraída.

**Siigo**

- `G.Application/SiigoPorts.cs`: `ISiigoProjectChargeSource`.
- `G.Application/Invoicing/SiigoInvoicingOperations.cs`: `SiigoPreparationMode.ReadOnly` y `PrepareProjectChargeAsync`.
- `G.Application/Invoicing/SiigoInvoiceInput.cs`: `Observations`.
- `G.Application/Invoicing/SiigoInvoiceBuilder.cs`: el detalle del borrador y las observaciones dadas.

**Invoicing**

- `I.Application/InvoicingProviderContracts.cs` e `InvoicingPorts.cs`: §2.12.
- `I.Application/InvoicingPolicies.cs` (nuevo).
- `I.Application/ProjectCharges/ProjectChargeInvoiceReader.cs`, `GetProjectChargeInvoiceAvailability.cs`, `PreviewProjectChargeInvoice.cs` y `ProjectChargeInvoiceDtos.cs` (nuevos).
- `I.Api/ProjectChargeInvoiceEndpoints.cs` (nuevo) y su `Map…` en `src/Api/Program.cs`.

**Bootstrapper**

- `ProjectChargeInvoiceSource.cs`, `InvoicingProjectCharges.cs`, `SiigoProjectChargeSource.cs` y `SiigoBilledPartyReader.cs` (nuevos).
- `SiigoOrderSource.cs`: usa el lector extraído. `SiigoInvoicingProvider.cs`: el método nuevo y el detalle. `ProjectsBillingPlanSource.cs`: `ListServiceValuesAsync`.
- `Registration/InvoicingRegistration.cs`, `ProjectsRegistration.cs`, `QuotationsRegistration.cs` y `SiigoRegistration.cs`: registros y la política.

**Pruebas**

- `TProjects.UnitTests/ProjectInvoiceLinesTests.cs`, `ProjectChargeInvoiceBlockersTests.cs` y `ProjectChargeInvoicingTests.cs` (nuevos); `ProjectsTestDoubles.cs`.
- `TProjects.IntegrationTests/ProjectBillingApiTests.cs`: los valores por tipo de servicio.
- `TQuotations.UnitTests/ExternalProjectInvoicingServiceTests.cs` y `ProjectServiceValuesTests.cs` (nuevos).
- `TSiigo.UnitTests/SiigoInvoiceBuilderTests.cs` y `SiigoInvoicingOperationsTests.cs`: casos nuevos.
- `TInvoicing.UnitTests/ProjectChargeInvoiceReaderTests.cs` (nuevo). Los dobles de `IInvoicingProvider` implementan el método: `InvoicingTestDoubles.cs`, `InvoicingUseCaseDoubles.cs`, `IssueInvoiceHandlerTests.cs`,
  `IssueInvoiceProviderPinningTests.cs` y, en integración, `FakeInvoicingProvider.cs`. `InvoiceProviderContractsTests.cs` y `PreviewInvoiceHandlerTests.cs` pasan el detalle.
- `TInvoicing.IntegrationTests/ProjectChargeInvoicePreviewApiTests.cs` e `InvoicingProjectSeed.cs` (nuevos).
- `tests/Bootstrapper/Bootstrapper.UnitTests/SiigoProjectChargeSourceTests.cs` (nuevo); `SiigoOrderSourceTests.cs`, sólo la construcción.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`: sólo las líneas citadas que se corran.

**Documentos**

- `README.md`: las dos rutas en «Facturación electrónica», y una nota en Proyectos.
- `.claude/rules/projects.md`: lo que impide facturar sale de `InvoiceBlockers`; las líneas de la factura, de `ProjectInvoiceLines`; `CanInvoice(preInvoiceRequired)` ya no existe.
- `.claude/rules/invoicing.md`: la lista única de un cobro, la comparación exacta y que `invoicing` y `projects` exigen `orders`. `.claude/rules/siigo.md`: el modo `ReadOnly`.

## 6. Pasos

Cada paso es un commit y empieza por la prueba en rojo. Si el rojo es de compilación, basta la salida del build. Las cifras son literales hechos a mano.

### Bloque 1 — Proyectos y Quotations

**Paso 1. Todo lo que frena un cobro (CA-2).** `ProjectChargeInvoiceBlockersTests`:

- `BothRequirementsAreToldAtOnce`: confirmado, con las dos exigencias y sin ninguna → `pre_invoice_not_accepted` y `purchase_order_required`, en ese orden; `CanInvoice` es `false`.
- `AnOutOfScopeChargeIsBlockedWithTheOptionOff`: `OutOfScope` sin prefactura aceptada → `pre_invoice_not_accepted`.
- `AVoidedOrderStillBlocks`: la orden del cobro no está en `PurchaseOrdersInForce` → `purchase_order_required`.
- `AChargeThatIsNotConfirmedHasOneReason` (`[Theory]`): `Draft` y `Voided`, `not_confirmed`; `Invoiced`, `invoiced`; `Paid`, `paid`.
- Las pruebas de `SetInvoice` de la 658, la 664 y la 668 siguen en verde sin cambiar lo que afirman.

**Paso 2. Las líneas (CA-1).** `ProjectInvoiceLinesTests`; cada caso afirma líneas, bases, IVA y total:

- `TheScreenExampleWithTheAdvanceIsExact`: 480.000 al 19 % y 5.280.000 exentos, `AdvanceSplit` (333.333,33; 3.666.666,67) → 146.666,67 con 27.866,67 y 1.613.333,33 con 0; total 1.787.866,67.
- `WithoutAnAdvanceEachTypeIsItsHours`: 142.500 al 19 % → una línea, IVA 27.075.
- `TwoTypesOfTheSameRateShareTheDiscount`: 300.000 y 100.000 al 19 % con 100.000 gravados descontados → 225.000 y 75.000, IVA 42.750 y 14.250.
- `AMilestoneSharesItsBasesByWhatWasQuoted`: Desarrollo 6.000.000 y Diseño 2.000.000 al 19 %, Capacitación 2.000.000 exenta; hito de 2.400.000 gravados, 600.000 exentos e IVA 456.000 → 1.800.000, 600.000 y 600.000; total 3.456.000.
- `TwoRatesComeOutOfTheTax`: 1.500.000 gravados con IVA 215.000 entre un tipo al 19 % y otro al 5 % → 1.000.000 y 500.000.
- `ACentOfTaxSplitsTheLineInTwo`: 3.333.333,33 al 19 % con IVA 633.333,34 → 1.666.666,66 y 1.666.666,67, cada una con 316.666,67.
- `TheTaxThatCannotBeMatchedIsNotHidden`: 100.000 al 19 % con IVA 19.500 → una línea con IVA 19.000; el total calculado no es el del cobro.
- `AServiceDiscountedToZeroHasNoLine` y `AnExemptChargeHasNoTax`.

**Paso 3. Lo cotizado por tipo.** `ProjectServiceValuesTests.EachEntryKeepsItsPhaseItsTypeAndTheRateOfTheDocument`: fase, suelto, opcional y soporte; tasa 0 si la cotización no discrimina IVA.
`ProjectBillingApiTests.TheServiceValuesComeFromTheApprovedQuotation`: `ProjectBillingPlanReader` del contenedor, contra Postgres; `null` desde otra empresa.

**Paso 4. El cobro visto por el facturador (CA-1, CA-3).** `ProjectChargeInvoicingTests`:

- `WithoutTheBillingPermissionOrFromAnotherCompanyItIsDenied`: `authorization.denied`, sin leer el cobro. Proyecto y cobro inexistentes, sus 404.
- `TheObservationsCarryTheOrderInForce`: `Cobro 12. Orden de compra OC-2026-311. Anticipo. Proyecto Portal de clientes.`; con la orden anulada o sin orden, sin esa frase.
- `APhaseMilestoneUsesTheServicesOfItsPhase`, `AnAddedOptionalPhaseUsesItsOwnServices` y `AMilestoneWithABaseItsPhaseLacksUsesTheWholeScope`.
- `TheAccountOfTheLivePreInvoiceWins`. `AChargeTheAdvanceCoveredHasNothingToBill`: total 0 → `projects.charge.nothing_to_bill`, sin líneas.
- `AChargeThatIsNotConfirmedHasNoLines`.

**Paso 5. El cliente y las retenciones (CA-2, CA-4).** `ExternalProjectInvoicingServiceTests`:

- `TheRatesOfTheQuotationApplyOverTheBaseOfTheCharge`: ReteFuente del 11 % sobre servicios, base 1.760.000 → 193.600.
- `BelowTheMinimumBaseNothingIsWithheld` y `TheMinimumUsesTheTaxUnitOfThisYear`.
- `ABlankProjectUsesTheRatesOfItsCustomer`, con ReteICA sólo si el cliente es agente en el municipio de la empresa.
- `WhatTheCustomerLacksIsToldTogether`: sin documento ni ciudad → los dos códigos; con país distinto de Colombia y ciudad escrita, no falta la ciudad; tipo de persona sólo si la empresa lo exige.
- `OrderExternalInvoicingTests` sigue en verde: la parte de un pedido no cambió al extraerse.

### Bloque 2 — Siigo, Invoicing y las rutas

**Paso 6. Siigo arma sin escribir (CA-1, CA-4, CA-6).**

- `SiigoInvoiceBuilderTests.TheDetailIsWhatTheBodyCarries`: ítems, retenciones y observaciones del detalle iguales a las del JSON; ReteFuente por ítem 16.133,33 + 177.466,67 = 193.600; pagos 1.594.266,67.
- `SiigoInvoiceBuilderTests.GivenObservationsReplaceTheOnesOfTheOrder`. Las pruebas del cuerpo de un pedido siguen en verde sin tocarlas.
- `SiigoInvoicingOperationsTests.PreparingAProjectChargeCallsNobodyAndWritesNothing`: ninguna llamada al doble de la API ni a la bandeja, también con una ciudad del exterior sin vincular.
- `SiigoProjectChargeSourceTests.TheChargeBecomesTheInputOfTheBuilder`: líneas con cantidad 1 y sin descuento, sin flete ni comprobantes, clave de la cuenta, responsable como vendedor y observaciones.

**Paso 7. Una sola lista (CA-1, CA-2).** `ProjectChargeInvoiceReaderTests`, con un proveedor programado:

- `EverythingMissingComesTogether`: prefactura, orden, documento del cliente (dicho por los dos lados y una sola vez), `variant_unlinked` y conexión inutilizable → cinco elementos, en el orden de §2.5.
- `WithoutAConnectionTheRestIsStillTold`: prefactura, cliente e `invoicing.invoice.no_connection`; no llama al proveedor. Sin empresa, `no_company`.
- `ARefusalOfTheProviderIsOneMoreItem` (`[Theory]`): moneda y sin configurar. Un proveedor que ya no está registrado, `invoicing.connection_unavailable`.
- `TheDraftIsShownEvenIfTheChargeCannotBeIssuedYet`: falta la prefactura; `available` `false` y `draft` completo.
- `ADifferenceOfOneCentIsAMismatch`: cobro 1.787.866,67 y armado 1.787.866,66 → `totals_mismatch` y las dos cifras.
- `AvailabilityAndPreviewTellTheSameList`. `AnInvoicedChargeIsNotPrepared`: `projects.charge.invoiced`, sin llamar al proveedor.

**Paso 8. Las rutas (todos).** `ProjectChargeInvoicePreviewApiTests`, con `FakeSiigoApi` y `send_to_dian` apagado. `InvoicingProjectSeed` deja un proyecto en blanco con un cobro por horas
confirmado por el dominio (`ProjectCharge.Confirm`), con el anticipo ya congelado en él: un proyecto en blanco no tiene anticipo propio, y aquí sólo importa lo congelado.

- `AReadyChargeIsPreviewedToTheCent`: el ejemplo de la mesa 16 con el anticipo aplicado y ReteFuente del 11 %: `available` `true`; `subtotal` 1.760.000, `taxAmount` 27.866,67, `total` 1.787.866,67, `withholdingAmount` 193.600, `netTotal` 1.594.266,67; las observaciones traen la orden.
- `WhatIsMissingComesInOneList`: cliente sin documento, variante sin vincular, conexión pausada, prefactura sin aceptar y orden exigida: los cinco códigos en `availability` y en `preview`.
- `WithOnlyOneOfTheTwoPermissionsItIs403`: en las dos rutas, con uno, con el otro y desde otra empresa. Con `invoicing` apagado, 403.
- `AskingCreatesNothing`: después de las dos rutas, `FakeSiigoApi` sin llamadas, y los mismos conteos en `invoicing.invoices`, `invoicing.call_failures`, la bandeja de ciudades y la auditoría.
- `ElectronicInvoicesApiTests`, `ElectronicInvoicesParityApiTests` y `SecondProviderInvoicingTests` siguen en verde: los pedidos no cambian.

**Paso 9. Documentos.** `README.md` y las tres reglas. Se comprueba con las pruebas de capas de los cuatro módulos, `PermissionPolicyCoverageTests`, `CompositionRootTests` y `MultiReplicaInventoryTests`;
el gate lo corre la sesión que cierra la rama.

| Criterio | Prueba principal | Pasos |
| --- | --- | --- |
| CA-1 | `TheScreenExampleWithTheAdvanceIsExact`, `AReadyChargeIsPreviewedToTheCent` | 2, 4, 7, 8 |
| CA-2 | `EverythingMissingComesTogether`, `WhatIsMissingComesInOneList` | 1, 5, 7, 8 |
| CA-3 | `TheObservationsCarryTheOrderInForce`, `AReadyChargeIsPreviewedToTheCent` | 4, 8 |
| CA-4 | `TheRatesOfTheQuotationApplyOverTheBaseOfTheCharge`, `AReadyChargeIsPreviewedToTheCent` | 5, 6, 8 |
| CA-5 | `WithOnlyOneOfTheTwoPermissionsItIs403` | 4, 8 |
| CA-6 | `PreparingAProjectChargeCallsNobodyAndWritesNothing`, `AskingCreatesNothing` | 6, 8 |

## 7. Atajos prohibidos

- Sumar las líneas del cobro para sacar el total, o restar el anticipo en Invoicing, en Siigo o en el DTO.
- Tapar una diferencia con un ajuste, con la tolerancia de un peso o moviendo la base que el cliente aceptó.
- Preguntar por la prefactura o la orden fuera de `ProjectCharge.InvoiceBlockers`, o armar un `ProjectInvoiceGate` a mano.
- Devolver el primer motivo y parar, o lanzar un 422 por algo que falta.
- Copiar el cálculo de retenciones, la precedencia de la parte facturada o la ciudad de Siigo en vez de extraerlos.
- Calcular las líneas o las retenciones del DTO aparte de lo que el proveedor armó.
- Referenciar Projects o Quotations desde Invoicing o Siigo, o poner el texto `projects.billing.manage` en Invoicing.
- Dejar un permiso sólo en la política, o sólo en el handler.
- Usar el modo `Preview` o `Issue` de Siigo, o buscar el cliente en Siigo «para mostrarlo».
- Un valor por defecto en `PreparedInvoice.Detail` para no tocar las pruebas.
- Agregar aquí el modo «emitir», candados o consultas de facturas del cobro para la 677.
- Cambiar lo que afirma una prueba de los pedidos.
- Una prueba que calcule lo esperado con `CentDistribution` o con la misma fórmula del código.

Ningún atajo está aprobado en la tarjeta.

## 8. Lo que queda al criterio del implementador

- La forma exacta de `ProjectChargeInvoicingFacts` y de lo que pasa entre los dos adaptadores.
- Dónde vive en `Q.Domain` el cálculo expuesto de retenciones, mientras pase por `WithholdingCandidates` y `WithholdingBases`.
- Cómo se escribe la búsqueda del paso B, mientras dé las partes de los ejemplos.
- Los nombres de ayudantes privados, los textos en inglés de los errores y el orden de las propiedades en los DTO.
- Cómo se siembra el proyecto en Invoicing: por repositorios y dominio, no por SQL, mientras el cobro quede confirmado con sus líneas y su anticipo.

Sin probar contra un Siigo real: el largo máximo de la descripción de un ítem y que acepte dos líneas del mismo producto. Se revisan con `send_to_dian` apagado en la 677.

Risk: medio. Toca el armador de Siigo y el puerto que usan los pedidos. Lo mitigan que las pruebas del cuerpo, de la paridad y de la emisión de pedidos siguen en verde sin
cambiar lo que afirman, y que nada de esto escribe.
