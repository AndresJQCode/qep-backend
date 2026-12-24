# 731 — Proyectos y Facturación electrónica: deuda de la factura de un cobro

- Tarjeta: <https://trello.com/c/zFIvmA5f>. Viene de <https://trello.com/c/BLJE9Uzg>.
- Rama: `feature/project-charge-invoice-lot-731`, desde `develop` `08023c2d2`. Lote apilado: **731**, 677. La 677 parte de los puertos como quedan aquí.

En las rutas de este documento, `src/Modules/<M>/Modules.<M>` se abrevia así: `P` Projects, `I` Invoicing, `G` Siigo y `Q` Quotations; `B` es
`src/Bootstrapper`. `P.Domain/X.cs` es `src/Modules/Projects/Modules.Projects.Domain/X.cs`. `T<M>` es `tests/Modules/<M>/Modules.<M>` y `TB` es
`tests/Bootstrapper/Bootstrapper.UnitTests`.

## 1. Qué y por qué

Cerrar cuatro deudas que dejó el lote de cobros antes de emitir la factura legal de un cobro (677), que se apoya en las dos primeras.

Prototipo: ninguno (la tarjeta no trae uno)
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

Pendientes de la tarjeta, literal:

- La disponibilidad y la vista previa de la factura de un cobro leen el cobro completo dos veces, sin una foto única. Si alguien anula o factura entre las dos lecturas, la pantalla muestra un `totals_mismatch` falso que se corrige al recargar. No se hizo porque exige cambiar los puertos entre módulos.
- Un hito por monto que pasa el valor de su fase y junta tres o más tasas de IVA gravadas sale siempre como `totals_mismatch`. Falla a la vista, sin factura errada. No se hizo porque el IVA total no alcanza para despejar tres tasas: habría que congelar el desglose por tasa en el cobro.
- `totals.charged` y `totals.paid` de `GET …/billing` suman cobros sin mirar su moneda. Si la empresa cambia de moneda, un proyecto en blanco mezclaría las dos. No se hizo porque es anterior al lote y cambia el contrato del plan de cobro.
- Seis adaptadores de `src/Bootstrapper` repiten el mismo paso de completar una subida (ChatbotMedia, HrDocument, LeaveAttachment, MessagingTemplateImage, ProjectCommentAttachment y ClientPurchaseOrderFiles).

Criterios de aceptación (copiados de la tarjeta; el número es para citarlos):

- (CA-1) Una consulta de la factura de un cobro usa una sola lectura del cobro, con prueba que anula el cobro en medio.
- (CA-2) Un cobro con tres tasas gravadas cuadra al centavo, con prueba, o queda escrito por qué no se puede.
- (CA-3) Los totales del plan no mezclan monedas, con prueba.
- (CA-4) Un solo sitio completa la subida para los seis adaptadores, sin cambiar sus respuestas.

Fuera: emitir (677). Decisiones pendientes del owner: ninguna. Atajos aprobados por el owner: ninguno.

## 2. Diseño

### 2.1 Lo verificado en el código

- `ProjectChargeInvoiceReader.ReadAsync` llama `IInvoicingProjectCharges.GetAsync` y después `IInvoicingProvider.PrepareProjectChargeAsync` con sólo ids; `SiigoInvoicingOperations` vuelve a leer por
  `ISiigoProjectChargeSource`. Los dos adaptadores usan `ProjectChargeInvoiceSource`, así que Proyectos y Cotizaciones se consultan dos veces.
- `SiigoInvoicingOperations.PrepareAsync` ya tiene una sobrecarga que recibe el `SiigoInvoiceInput` leído.
- `ProjectInvoiceLines` vive en `P.Domain`, no en `P.Application` como dice la tarjeta. `TaxedBases` sólo despeja dos tasas; con una o con tres o más reparte por valor.
- `ProjectMilestoneAllocation.Allocate` calcula las bases **por tasa** de cada hito (`Dictionary<int, decimal>` de `Take`) y las descarta al sumarlas en `TaxableBase`. Corre una sola vez, al aprobar
  (`Quotation.ApproveProject`), y no se puede repetir sobre lo congelado (`.claude/rules/projects.md`).
- La aprobación vive en el `jsonb` `project_approval`; los records de Cotizaciones se leen con `JsonSerializerDefaults.Web`: un dato que falta queda `null` y uno desconocido se ignora.
- Un hito agregado después (670) toma la mezcla entera de su fase: repartir por valor ya es exacto con cualquier número de tasas. Un cobro por horas saca cada tasa de sus líneas congeladas.
- `ProjectProfitability` ya separa las monedas (`OtherCurrencyRevenue`) con la misma suma `ProjectChargeTotals.Billed`; `ProjectBilling.Compose` no.
- Los seis adaptadores traducen los cuatro valores de `SystemUploadOutcome` con el mismo `switch`. Cuatro leen después el archivo con `FindAvailableAsync` (uno que ya no está es «no existe»); `ProjectCommentAttachmentStorage` no
  lee nada más, y `ChatbotMediaStore` sigue con su propio repositorio. `SupportAttachmentStorage` es un séptimo con el mismo `switch`, que la tarjeta no nombra.

### 2.2 Una sola lectura (CA-1)

El puerto de Invoicing entrega la foto completa del cobro y esa misma foto viaja al proveedor. Nadie después de `GetAsync` recibe un id con el que volver a leer.

| Pieza | Capa y patrón | Qué hace |
| --- | --- | --- |
| `InvoicingProjectCharge` (reemplaza a `InvoicingProjectChargeRef`) | `I.Application/InvoicingPorts.cs`, record del puerto | La foto neutra; `ToString` sin datos |
| `IInvoicingProjectCharges.GetAsync` | el mismo puerto | Devuelve `InvoicingProjectCharge`. **La única lectura** |
| `ProjectChargePreparationRequest(Guid TenantId, Guid ConnectionId, InvoicingProjectCharge Charge)` | `I.Application/InvoicingProviderContracts.cs` | Lleva la foto; deja de llevar `ProjectId` y `ProjectChargeId` |
| `InvoicingProjectCharges` | adaptador de `B` | Traduce `ProjectChargeInvoiceData` a la foto |
| `SiigoProjectChargeInput` (reemplaza a `SiigoProjectChargeSource`) | adaptador de `B` | `Task<SiigoInvoiceInput> OfAsync(InvoicingProjectCharge charge, CancellationToken)`: mapea; sólo consulta ciudad y teléfono |
| `SiigoInvoicingProvider.PrepareProjectChargeAsync` | adaptador de `B` | Arma el `SiigoInvoiceInput` y llama a Siigo |
| `SiigoInvoicingOperations.PrepareProjectChargeAsync(Guid tenantId, Guid connectionId, SiigoInvoiceInput input, CancellationToken)` | `G.Application` | La sobrecarga existente, en `ReadOnly` |

`ISiigoProjectChargeSource` se borra, con su registro y su parámetro en `SiigoInvoicingOperations`. `ProjectChargeInvoiceSource` queda con un solo consumidor.

La foto:

```csharp
public sealed record InvoicingProjectCharge(
    Guid ProjectId, Guid ChargeId, long Version, string Currency, DateOnly Today, Guid? CompanyId,
    decimal Base, decimal TaxAmount, decimal Total, bool CanBePrepared, bool IsConfirmed,
    IReadOnlyList<string> Blockers,            // los códigos de Proyectos
    IReadOnlyList<InvoiceMissing> Missing,     // Blockers y, en uno confirmado, lo del cliente: la lista de hoy, en el mismo orden
    IReadOnlyList<InvoicingChargeLine> Lines,
    IReadOnlyList<InvoicingChargeWithholding> Withholdings,
    string? BankName, string? AccountNumber,
    InvoicingBilledParty BilledParty,
    Guid ResponsibleMemberId, string? ResponsibleName, string Observations);

public sealed record InvoicingChargeLine(Guid VariantId, string Description, decimal Base, int TaxPercentage, decimal TaxAmount);
public sealed record InvoicingChargeWithholding(Guid TaxRateId, string Name, string Type, decimal Percentage, decimal Amount);
```

- `Description` es `{Concept} ({Service.Name})`: se arma en `InvoicingProjectCharges`, porque es del cobro y no de Siigo.
- `Blockers` va aparte porque la 677 responde con el código de Proyectos y no con `not_ready`.
- `InvoicingBilledParty` tiene los mismos campos de `ExternalInvoicingParty`, con `InvoicingPersonType` e `InvoicingIdentificationType` propios (mismos nombres; los traduce por nombre el adaptador, y una prueba de
  paridad lo amarra). `SiigoBilledPartyReader` pasa a leer `InvoicingBilledParty`; `SiigoOrderSource` y `InvoicingProjectCharges` lo obtienen del mismo `InvoicingBilledParties.Of(ExternalInvoicingParty)`. Así sigue
  habiendo un solo lector de la parte facturada, y el pedido no cambia de resultado.
- Todo record con datos del cliente o la cuenta sobreescribe `ToString`.

`ProjectChargeInvoiceReader` se parte en dos sin cambiar lo que responde: `ReadAsync(tenantId, projectId, chargeId, ct)` pide la foto y llama a `ReadAsync(Guid tenantId, InvoicingProjectCharge charge, CancellationToken ct)`,
que hace todo lo demás. La 677 usa la segunda con la foto que leyó bajo su candado.

Una anulación entre la lectura y el armado ya no se nota en esa respuesta: es la foto coherente de un instante. La siguiente consulta la ve.

### 2.3 Tres tasas gravadas (CA-2)

Se congela la base de cada tasa gravada donde nace, al aprobar, y se copia al cobro al marcarlo.

| Pieza | Dónde | Cambio |
| --- | --- | --- |
| `ProjectRateBase(int TaxPercentage, decimal Base)` | `Q.Domain/ProjectMilestoneAllocation.cs` | Una tasa gravada y su base |
| `ProjectMilestoneAmount` y `ProjectApprovedMilestone` | `Q.Domain` | Último parámetro `IReadOnlyList<ProjectRateBase>? TaxedBases`; igualdad por valor de la lista, como `ProjectApproval` |
| `ProjectMilestoneAllocation` | `Q.Domain` | Escribe las tasas mayores que 0, de mayor a menor. En el soporte queda `null`: tiene una sola tasa |
| `ProjectsBillingAmounts` | `P.Application/ProjectsPorts.cs` | Último parámetro `IReadOnlyList<ProjectTaxedBase>? TaxedBases`, sin valor por defecto |
| `ProjectTaxedBase(int TaxPercentage, decimal Base)` | `P.Domain` | El gemelo de Proyectos; lo traduce `B/ProjectsBillingPlanSource.cs` |
| `ProjectCharge.TaxedBases` | `P.Domain` | `IReadOnlyList<ProjectTaxedBase>?`, congelado por `Mark` (parámetro nuevo). `null` en un cobro por horas, en el soporte, en un hito agregado, en uno que nace anulado y en los viejos |
| `ProjectInvoiceLines.OfTaxedBases(services, taxedBases, amounts)` | `P.Domain` | Reparte cada base entre los servicios de **su** tasa por valor; la exenta, como hoy; y ajusta centavos con el mismo `Lines` |
| `ProjectChargeInvoicing.LinesAsync` | `P.Application` | Con desglose, para cada tasa pasa los servicios de la fase con esa tasa o, si no hay, los del alcance. Sin desglose, el camino de hoy |

La suma de `TaxedBases` es `TaxableBase`; si no lo es, o si una tasa no tiene ningún servicio, es un dato roto y lanza `InvalidOperationException`, como `EnsureServices`.

El desglose no viaja en ningún DTO: no es contrato.

**Lo que no se puede.** Una aprobación anterior a este cambio, o escrita por un servidor viejo durante el despliegue, no tiene el desglose, y no se rellena: el reparto depende del orden de todos los hitos y del plan en ese
momento, y repetirlo podría dar otros montos que los aprobados. En esos cobros una o dos tasas siguen cuadrando como hoy, y tres o más en un hito que pasa su fase siguen en `totals_mismatch` a la vista, sin factura errada.
Un cobro ya marcado tampoco lo gana; anularlo y volver a marcarlo sólo sirve si la aprobación lo tiene.

### 2.4 Los totales por moneda (CA-3)

- `ProjectChargeTotals.ByCurrency(IEnumerable<ProjectCharge> charges, string currency)` devuelve `ProjectCurrencyTotals Own` y `IReadOnlyList<ProjectCurrencyTotals> Others`, con
  `ProjectCurrencyTotals(string Currency, decimal Charged, decimal Paid)`. `Others` sólo trae las que tienen algo en `Charged` o en `Paid`, por código (`StringComparer.Ordinal`). Es el único sitio que agrupa por moneda.
- `ProjectBilling.Compose` usa `plan.Currency`. `ProjectProfitability` cambia su `GroupBy` por la misma función y conserva su resultado.
- DTO: `ProjectBillingTotalsDto(decimal? Agreed, decimal Charged, decimal Paid, decimal Pending, IReadOnlyList<ProjectBillingCurrencyTotalsDto> OtherCurrencies)`, con
  `ProjectBillingCurrencyTotalsDto(string Currency, decimal Charged, decimal Paid)`. Va siempre, en `[]` lo normal. El motivo queda en el DTO: sin él, la pantalla dibujaría una lista de cobros que no suma el total.

`agreed` y `pending` salen del plan, que tiene una sola moneda: no cambian.

### 2.5 Completar una subida (CA-4)

`B/SystemUploadCompletion.cs`, una clase estática interna con dos extensiones de `IStorageSystemUploads`:

```csharp
Task<T> CompleteAsync<T>(this IStorageSystemUploads uploads, Guid tenantId, Guid fileId, FileOwnerType ownerType, Guid ownerId,
    SystemUploadAnswers<T> answers, CancellationToken ct);
Task<T> CompleteWithFileAsync<T>(/* lo mismo */, Func<SystemFileInfo, T> available, T notUploaded, T rejected, T notFound, CancellationToken ct);

internal sealed record SystemUploadAnswers<T>(T Available, T NotUploaded, T Rejected, T NotFound);
```

- La primera tiene el **único** `switch` de esos adaptadores sobre `SystemUploadOutcome`; un valor desconocido es `NotFound`, como hoy. La segunda llama a la primera y, disponible, lee con `FindAvailableAsync`; sin archivo, `notFound`.
- Con archivo: `HrDocumentStore`, `LeaveAttachmentStore`, `ClientPurchaseOrderFiles` y `MessagingTemplateImageStore`. Sin leerlo: `ProjectCommentAttachmentStorage` y `ChatbotMediaStore`, que después sigue con su repositorio y su
  publicación como hoy. Ninguno gana una consulta.
- `SupportAttachmentStorage` también pasa a la primera: es el mismo paso y dejarlo afuera conserva la repetición.

### 2.6 Contrato

`GET …/projects/{id}/billing` gana `totals.otherCurrencies`. `charged` y `paid` pasan a ser sólo de la moneda del plan. `availability` y `preview` de la factura no cambian.

Desviaciones:

- **D-1.** `totals.otherCurrencies` es un campo nuevo que ninguna tarjeta tenía escrito. Motivo: quitar los cobros de otra moneda sin decirlo esconde plata cobrada. Es aditivo; el frontend que no lo lea sigue funcionando.
- **D-2.** Se migran siete adaptadores y no seis. Motivo: `SupportAttachmentStorage` tiene el mismo `switch`.

### 2.7 Permisos, concurrencia y despliegue

- **Permisos.** Sin cambios: política con los dos permisos, `InvoiceSupport.AuthorizeAsync` en el handler y `projects.billing.manage` en `ProjectChargeInvoicing`, antes de leer el cobro. Otra empresa es 403, nunca 404.
- **Concurrencia.** Todo es lectura, salvo el `insert` del cobro que ya existía. Sin candados ni transacciones nuevas, y nada cruza módulos al escribir.
- **Migración** `AddProjectChargeTaxedBases` en Projects. `Up`: `ALTER TABLE projects.project_charges ADD taxed_bases jsonb NULL`. Aditiva: no toca filas. `Down`: quita la columna. En Quotations no hay migración:
  `project_approval` ya es `jsonb`.
- **Servidores viejos y nuevos a la vez.** Uno viejo inserta sin nombrar la columna (queda `null`) y aprueba sin el desglose; las dos cosas son el caso «sin desglose». Lee una aprobación nueva ignorando el dato, y no la reescribe:
  `project_approval` sólo la escribe la aprobación.

### 2.8 Decisiones tomadas

- Decisión tomada: la foto viaja en la petición al proveedor; alternativa: guardar la lectura en un servicio `Scoped`; se deshace con: volver a los ids en `ProjectChargePreparationRequest`.
- Decisión tomada: enums propios de la parte facturada en Invoicing; alternativa: pasar el nombre como texto, que pierde el tipo; se deshace con: cambiar el tipo de dos propiedades.
- Decisión tomada: el desglose se congela al aprobar y se copia al marcar; alternativa: sólo leerlo del plan al facturar, que rompería la regla de que lo cobrado sale del cobro; se deshace con: dejar de escribir la columna.
- Decisión tomada: las aprobaciones viejas no se rellenan; alternativa: repetir `Allocate`, que puede inventar datos; se deshace con: un relleno aparte, con su spec.
- Decisión tomada: `otherCurrencies` en los totales; alternativa: sólo filtrar; se deshace con: quitar un campo del DTO.

### 2.9 Alternativas descartadas

- Camino corto: comparar la versión del cobro entre las dos lecturas y reintentar. Sigue leyendo dos veces y agrega un caso que sólo pasa con carga.
- Camino corto: tolerar el descuadre si el cobro ya no está confirmado. Tapa el síntoma.
- Camino corto: que Invoicing entregue un objeto opaco que sólo entiende Siigo. Un segundo proveedor no podría leerlo.
- Camino corto: despejar tres tasas buscando una combinación que dé el IVA. Hay muchas; elegir una inventa la base de un documento legal.
- Camino corto: un método base común para los adaptadores de subidas. Sus puertos y sus respuestas son de módulos distintos; una función basta.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| --- | --- |
| Foto completa que viaja al proveedor | `ExternalInvoicingOrder` en `Q.Application/IExternalOrderInvoicing.cs` y `B/SiigoOrderSource.cs` |
| Armar desde un input ya leído | La segunda sobrecarga de `PrepareAsync` en `G.Application/Invoicing/SiigoInvoicingOperations.cs` |
| Enums de dos módulos por nombre, con paridad | `Translate` en `B/SiigoBilledPartyReader.cs` y su prueba en `TB/SiigoOrderSourceTests.cs` |
| Record con lista e igualdad por valor | `ProjectApproval` en `Q.Domain/ProjectApproval.cs` |
| Columna `jsonb` anulable en el cobro | `Phases` en `P.Infrastructure/Persistence/ProjectsDbContext.cs` |
| Migración aditiva del cobro | `P.Infrastructure/Persistence/Migrations/20261224010546_AddProjectChargeClientNote.cs` |
| Montos en otra moneda | `OtherCurrencyRevenue` en `P.Domain/ProjectProfitability.cs` y `CurrencyRevenueDto` en `P.Application/ProjectProfitability.cs` |
| Función pura en centavos | `OfAmounts` y `Shared` en `P.Domain/ProjectInvoiceLines.cs` |
| Clase estática que comparten varios adaptadores | `B/CatalogVariantReads.cs` y `B/ActiveMembersWithPermission.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el `Up` nunca borra; doble capa y 403; BFF con el motivo en el DTO; no inventar; TDD con evidencia; `.cs` con la herramienta de edición.
- `.claude/rules/invoicing.md`: Invoicing no nombra a un proveedor (`InvoicingSourceNeverNamesSiigo`); un solo camino para la disponibilidad y la vista previa; comparación sin tolerancia.
- `.claude/rules/siigo.md`: `ReadOnly` no escribe ni anota ciudades; la parte facturada se lee en un solo sitio.
- `.claude/rules/projects.md`: los montos salen del cobro; `Allocate` no se repite sobre lo congelado; el plan se lee por `ProjectBillingPlanReader`; un cobro lleva su moneda.
- `.claude/rules/storage-r2.md`: el dueño y las respuestas de una subida.
- `.claude/rules/sql-entre-modulos.md`: `project_charges` se lee por nombre desde reportes; aquí sólo se agrega una columna.
- `.claude/rules/build-y-despliegue.md`: expandir sin romper al servidor viejo.
- `.claude/rules/pruebas-y-entorno-local.md`: unitaria antes que integración; integración filtrada por nombre.

## 5. Archivos

**Invoicing**

- `I.Application/InvoicingPorts.cs`: la foto y sus partes; se borra `InvoicingProjectChargeRef`.
- `I.Application/InvoicingProviderContracts.cs`: la petición con la foto.
- `I.Application/ProjectCharges/ProjectChargeInvoiceReader.cs`: las dos entradas. `PreviewProjectChargeInvoice.cs`: el tipo nuevo.

**Siigo**

- `G.Application/SiigoPorts.cs`: se borra `ISiigoProjectChargeSource`.
- `G.Application/Invoicing/SiigoInvoicingOperations.cs`: sin esa dependencia; `PrepareProjectChargeAsync` recibe el input.

**Projects**

- `P.Domain/ProjectTaxedBase.cs` (nuevo). `P.Domain/ProjectCharge.cs`: `TaxedBases` y `Mark`. `P.Domain/ProjectInvoiceLines.cs`: `OfTaxedBases`.
- `P.Domain/ProjectChargeTotals.cs`: `ByCurrency` y `ProjectCurrencyTotals`. `P.Domain/ProjectProfitability.cs`: la usa.
- `P.Application/ProjectsPorts.cs`: `ProjectsBillingAmounts`. `P.Application/ProjectCharges.cs`: `ProjectChargeTarget` lleva el desglose hasta `Mark` (a mano y por fecha). `P.Application/ProjectAddedMilestones.cs`: `null`.
- `P.Application/ProjectChargeInvoicing.cs`: el camino con desglose.
- `P.Application/ProjectBilling.cs` y `ProjectBillingDtos.cs`: los totales y `otherCurrencies`.
- `P.Infrastructure/Persistence/ProjectsDbContext.cs`, la migración `AddProjectChargeTaxedBases` y el snapshot.

**Quotations**

- `Q.Domain/ProjectMilestoneAllocation.cs`, `ProjectApproval.cs` y `Quotation.cs` (`ApproveProject` copia el desglose, también en las opcionales aceptadas).

**Bootstrapper**

- `InvoicingBilledParties.cs` y `SiigoProjectChargeInput.cs` (nuevos); se borra `SiigoProjectChargeSource.cs`.
- `InvoicingProjectCharges.cs`, `SiigoBilledPartyReader.cs`, `SiigoOrderSource.cs`, `SiigoInvoicingProvider.cs`, `ProjectChargeInvoiceSource.cs` (sólo el comentario) y `ProjectsBillingPlanSource.cs`.
- `SystemUploadCompletion.cs` (nuevo) y los siete adaptadores: `ChatbotMediaStore.cs`, `HrDocumentStore.cs`, `LeaveAttachmentStore.cs`, `MessagingTemplateImageStore.cs`, `ProjectCommentAttachmentStorage.cs`,
  `ClientPurchaseOrderFiles.cs`, `SupportAttachmentStorage.cs`.
- `Registration/SiigoRegistration.cs`: `SiigoProjectChargeInput` en lugar de la fuente.

**Pruebas**

- `TInvoicing.UnitTests/ProjectChargeInvoiceReaderTests.cs`; los dobles de `IInvoicingProvider` sólo cambian de tipo: `InvoicingTestDoubles.cs`, `InvoicingUseCaseDoubles.cs`, `IssueInvoiceHandlerTests.cs`,
  `IssueInvoiceProviderPinningTests.cs` y `TInvoicing.IntegrationTests/FakeInvoicingProvider.cs`.
- `TSiigo.UnitTests/SiigoInvoicingOperationsTests.cs`: sin `FakeProjectCharges`.
- `TB/InvoicingProjectChargesTests.cs`; `TB/SiigoProjectChargeSourceTests.cs` pasa a `SiigoProjectChargeInputTests.cs`; `TB/SiigoOrderSourceTests.cs`: sólo la paridad de los enums nuevos.
- `TB/SystemUploadCompletionTests.cs` y `TB/SupportAttachmentStorageTests.cs` (nuevos: el de Soporte no tenía prueba unitaria). Las pruebas de los otros seis adaptadores no se tocan.
- `TQuotations.UnitTests/ProjectMilestoneAllocationTests.cs` y `ProjectPlanQuotationTests.cs`.
- `TProjects.UnitTests`: `ProjectInvoiceLinesTests.cs`, `ProjectChargeInvoicingTests.cs`, `ProjectChargeTests.cs`, `ProjectChargesHandlerTests.cs`, `ProjectBillingHandlerTests.cs`, `ProjectChargeTotalsTests.cs` (nuevo). Las que
  construyen `ProjectsBillingAmounts` escriben `null`.
- `TProjects.IntegrationTests`: `ProjectBillingApiTests.cs`, `ProjectChargePersistenceTests.cs` y `ProjectsQuotationSeed.cs`.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`: las líneas citadas de `ProjectCharges.cs`, si se corren.

**Documentos**

- `README.md`: `totals.otherCurrencies` en el plan de cobro y en «Totales».
- `.claude/rules/invoicing.md`: una sola lectura y la foto que viaja al proveedor; `InvoicingBilledParties.cs` ya entra por `Invoicing*.cs`. `.claude/rules/siigo.md`: en `paths`, `SiigoProjectChargeInput.cs` en lugar de `SiigoProjectChargeSource.cs`.
- `.claude/rules/projects.md`: el desglose por tasa se congela al aprobar, no se rellena, y qué pasa sin él; los totales salen de `ByCurrency`. `.claude/rules/storage-r2.md`: completar una subida pasa por `SystemUploadCompletion`.

## 6. Pasos

Cada paso es un commit y empieza por la prueba en rojo. Si el rojo es de compilación, basta la salida del build. Las cifras son literales hechos a mano.

### Bloque 1 — Una sola lectura (Invoicing, Siigo, Bootstrapper)

**Paso 1. La parte facturada neutra.** `SiigoOrderSourceTests.TheNeutralPartyKeepsTheNamesOfBothSides`: `InvoicingPersonType` e `InvoicingIdentificationType` tienen los mismos nombres que los enums de Quotations y que los de
Siigo. Cambio: `InvoicingBilledParty`, `InvoicingBilledParties.Of` y `SiigoBilledPartyReader` sobre él. Las demás pruebas de esa clase siguen en verde sin cambiar lo que afirman.

**Paso 2. La foto y su viaje (CA-1).**

- `ProjectChargeInvoiceReaderTests.AChargeVoidedAfterItWasReadIsStillOneSnapshot`: el doble del puerto entrega el cobro confirmado (total 1.787.866,67) la primera vez y anulado, sin líneas, desde la segunda; el proveedor
  programado arma con las líneas de la petición. Se afirma: borrador de 1.787.866,67, `TotalsMismatch` nulo, `Missing` vacía y que el doble se leyó **una** vez.
- `SiigoProjectChargeInputTests.AChargeVoidedInTheMiddleIsPreparedAsItWasRead`: con los adaptadores reales y un `IProjectChargeInvoicing` que anula tras la primera lectura; el input conserva las líneas, y Proyectos y Cotizaciones se leyeron una vez.
- `SiigoProjectChargeInputTests.TheChargeBecomesTheInputOfTheBuilder`: la prueba de hoy, con las mismas cifras.
- `InvoicingProjectChargesTests`: las dos de `Missing` siguen; `TheSnapshotCarriesWhatTheProviderNeeds` afirma líneas con `Anticipo (Desarrollo)`, retención, cuenta, responsable, versión y `Blockers` sin lo del cliente; `TheDataOfAChargeIsNotPrinted` cubre la foto y la parte.
- `SiigoInvoicingOperationsTests.PreparingAProjectChargeCallsNobodyAndWritesNothing` recibe el input.
- Al final del bloque, `ProjectChargeInvoicePreviewApiTests` en verde sin tocarla.

### Bloque 2 — Tres tasas y monedas (Quotations, Projects)

**Paso 3. Cotizaciones congela el desglose (CA-2).**

- `ProjectMilestoneAllocationTests.AMilestoneOverItsPhaseKeepsTheBaseOfEveryRate`: fase A con 1.000.000 al 19 %; sueltos 600.000 al 5 % y 200.000 al 8 %. Hito de entrega de A por 1.400.000 y otro por el resto → el primero
  trae (19; 1.000.000), (8; 100.000), (5; 300.000), base gravada 1.400.000 e IVA 213.000; el segundo, (8; 100.000), (5; 300.000) e IVA 23.000.
- `ExemptBasesAreNotInTheBreakdown`: 6.000.000 al 19 % y 2.000.000 exentos → una sola tasa. El soporte, `null`.
- `ProjectPlanQuotationTests.ApprovingFreezesTheBaseOfEveryRate` y `AnApprovalWithoutTheBreakdownIsStillRead`: el JSON de una aprobación de hoy se lee con `TaxedBases` nulo e igual a sí mismo; dos aprobaciones con desgloses distintos no son iguales.

**Paso 4. El cobro lo guarda (CA-2).**

- `ProjectChargeTests.MarkingFreezesTheBaseOfEveryRate`; `BornVoided` lo deja nulo.
- `ProjectChargesHandlerTests.TheChargeOfAMilestoneTakesItsBreakdown`: a mano y por fecha.
- `ProjectChargePersistenceTests.TheBreakdownSurvivesAndAnOldRowReadsNull`: ida y vuelta, y una fila insertada sin nombrar la columna.
- `ProjectBillingApiTests.TheApprovedBreakdownReachesTheCharge`: desde la cotización aprobada sembrada.

**Paso 5. Las líneas (CA-2).** `ProjectInvoiceLinesTests`:

- `ThreeRatesUseTheirFrozenBases`: las bases del paso 3 e IVA 213.000 → 190.000, 8.000 y 15.000; total 1.613.000.
- `ACentIsStillFoundWithThreeRates`: 333.333,33 al 19 %, 100.000,01 al 8 % y 66.666,66 al 5 %, IVA 74.666,67 (los redondeos dan 74.666,66) → la del 19 % se parte en 166.666,66 y 166.666,67 con 31.666,67 cada una; total 574.666,67.
- `TwoTypesOfOneRateShareItsBase`: 19 % con 300.000 y 100.000 de valor, base 200.000 → 150.000 y 50.000.
- `ABreakdownThatDoesNotAddUpIsBrokenData` y `ARateWithoutAnyServiceIsBrokenData`: `InvalidOperationException`.

`ProjectChargeInvoicingTests`:

- `APhaseMilestoneOverItsPhaseWithThreeRatesAddsUp`: el caso del paso 3; la línea del 19 % es del servicio de la fase, las otras dos del alcance, y el total es 1.613.000.
- `WithoutTheBreakdownThreeRatesAreStillAVisibleMismatch`: el mismo cobro con `TaxedBases` nulo → la suma de las líneas no es 1.613.000. Deja escrito el límite.
- `APhaseMilestoneByAmountOverItsPhaseTakesTheRestFromTheScope` y las demás siguen en verde: son los cobros sin desglose.

**Paso 6. Monedas (CA-3).**

- `ProjectChargeTotalsTests.EachCurrencyIsAddedOnItsOwn`: COP 1.000.000 `Paid` y 500.000 `Invoiced`; USD 300 `Paid` y 200 `Confirmed`; EUR 50 `Voided`. Con COP → propios 1.500.000 y 1.000.000; otros, sólo USD 500 y 300.
- `ProjectBillingHandlerTests.TheTotalsOfThePlanDoNotMixCurrencies`: proyecto en blanco cuya empresa pasó de USD a COP; el DTO con esas cifras. `WithOneCurrencyTheListIsEmpty`.
- Las pruebas de rentabilidad siguen en verde sin tocarlas.
- `ProjectBillingApiTests`: el JSON trae `totals.otherCurrencies` en `[]`.

### Bloque 3 — Subidas y documentos

**Paso 7. Un solo sitio (CA-4).** `SystemUploadCompletionTests`:

- `EveryOutcomeHasItsAnswer` (`[Theory]`, los cuatro valores) y `AnUnknownOutcomeIsNotFound`.
- `AFileThatVanishedIsNotFound`: disponible y `FindAvailableAsync` nulo.
- `WithoutAskingForTheFileItIsNotRead`: la primera variante no consulta el archivo.

`SupportAttachmentStorageTests.EveryOutcomeKeepsItsAnswer` se escribe y pasa **antes** de tocar ese adaptador: fija lo que hoy responde.

Cambio: el ayudante y los siete adaptadores. `ChatbotMediaStoreTests`, `HrDocumentStoreTests`, `LeaveAttachmentStoreTests`, `MessagingTemplateImageStoreTests`, `ProjectCommentAttachmentStorageTests`, `ClientPurchaseOrderFilesTests` y `SupportAttachmentStorageTests`
siguen en verde **sin editarlas**: son la prueba de que las respuestas no cambiaron.

**Paso 8. Documentos.** `README.md` y las cuatro reglas. Se comprueba con las pruebas de capas, `CompositionRootTests` y `MultiReplicaInventoryTests`; el gate lo corre la sesión que cierra la rama.

| Criterio | Prueba principal | Pasos |
| --- | --- | --- |
| CA-1 | `AChargeVoidedAfterItWasReadIsStillOneSnapshot`, `AChargeVoidedInTheMiddleIsPreparedAsItWasRead` | 1, 2 |
| CA-2 | `APhaseMilestoneOverItsPhaseWithThreeRatesAddsUp`, `WithoutTheBreakdownThreeRatesAreStillAVisibleMismatch` | 3, 4, 5 |
| CA-3 | `TheTotalsOfThePlanDoNotMixCurrencies` | 6 |
| CA-4 | `EveryOutcomeHasItsAnswer` y las pruebas de los adaptadores sin editar | 7 |

## 7. Atajos prohibidos

- Dejar un camino que lea el cobro después de la foto, o guardar la lectura en un servicio `Scoped`.
- Pasar un tipo de Projects, Quotations o Siigo por el puerto de Invoicing, o un `object`.
- Una segunda copia de la lectura de ciudad, teléfono o tipo de documento.
- Un valor por defecto en `ProjectsBillingAmounts.TaxedBases` o en la foto para no tocar las pruebas.
- Rellenar aprobaciones o cobros viejos, o repetir `Allocate` sobre una cotización aprobada.
- Tapar el descuadre de tres tasas con una tolerancia o moviendo la base que el cliente aceptó.
- Filtrar la moneda sin decir lo que quedó afuera, o convertir a una moneda.
- Agrupar por moneda otra vez en el composer o en la rentabilidad.
- Cambiar las pruebas de los adaptadores de subida para que pasen, o darles una consulta más.
- Dejar un `switch` sobre `SystemUploadOutcome` en alguno de los siete.
- Adelantar aquí el modo «emitir», candados o marcas de la 677.

Ningún atajo está aprobado en la tarjeta.

## 8. Lo que queda al criterio del implementador

- El orden de los campos de la foto y los nombres de los ayudantes privados.
- Si `InvoicingBilledParty` va en `InvoicingPorts.cs` o en su propio archivo.
- La forma del comparador del `jsonb`, mientras compare por contenido.
- Si `OfTaxedBases` recibe los servicios ya filtrados por tasa, mientras la regla «la fase y, si no tiene esa tasa, el alcance» quede en `ProjectChargeInvoicing`.
- Los textos en inglés de las excepciones.

Risk: medio. Cambia puertos entre tres módulos, el lector de la parte facturada que usan los pedidos y una foto congelada. Lo mitigan que las pruebas de los pedidos y de la vista previa siguen sin cambiar lo que afirman, y que sin desglose todo se comporta como hoy.
