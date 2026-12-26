# 819 - La disponibilidad dice por qué un pedido no se puede facturar

Plan cerrado para implementar. Las líneas citadas son de `develop` en `f9513ffb4`. Tarjeta: <https://trello.com/c/PJM1kWbj>.
Rama: `fix/invoice-availability-reason-819`.

Rutas cortas: `I.` = `src/Modules/Invoicing/Modules.Invoicing.`, `Q.` = `src/Modules/Quotations/Modules.Quotations.`,
`TI` = `tests/Modules/Invoicing/Modules.Invoicing.UnitTests`, `TQ` = `tests/Modules/Quotations/Modules.Quotations.UnitTests`,
`TB` = `tests/Bootstrapper/Bootstrapper.UnitTests`, `TS` = `tests/Modules/Siigo/Modules.Siigo.IntegrationTests`.

Risk: bajo. Cambia el status de una lectura (de 422 a 200) sin campos, rutas ni permisos nuevos. No toca escrituras, datos ni migraciones.

## 1. Qué y por qué

Pedido literal de la tarjeta (resumido):

> Al abrir un pedido sin pagar, la consulta de disponibilidad responde 422 en vez de decir que no se puede facturar y por qué. La
> pantalla se queda sin empresa, proveedor ni tanda en curso, y el navegador registra un error en cada visita.

Contrato propuesto en la tarjeta:

> - `GET /api/v1/tenants/{tenantId}/orders/{orderId}/electronic-invoices/availability`, mismo permiso.
> - Con una precondición del pedido sin cumplir responde 200 con `available: false` y `reason` = código de esa precondición.
>   `companyName`, `provider` y `queuedBatchId` se resuelven igual que en un pedido facturable.
> - Sin campos, rutas ni permisos nuevos.
> - La vista previa y la emisión siguen respondiendo 422, y un pedido inexistente (o de otro tenant) sigue siendo 404.

Criterios de aceptación:

- **CA-1** Un pedido sin pagar responde 200, `available: false`, `reason: "order.order.not_paid"`, con su empresa y su proveedor.
- **CA-2** Lo mismo con las demás precondiciones del pedido, cada una con su código.
- **CA-3** La vista previa y la emisión de ese pedido siguen respondiendo 422.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna

## 2. Diseño

Términos: ninguno nuevo. Del glosario se usan **Facturación electrónica** (`Invoicing`), **Proveedor de facturación**
(`InvoicingProvider`), **Tanda de facturación** (`InvoiceBatch`) y **Empresa** (`Company`).

### 2.1 Lo verificado en el código

- El 422 sale de `Q.Application/ExternalOrderInvoicingService.cs`, `GetForInvoicingAsync` (36-41). El adaptador
  `src/Bootstrapper/InvoicingOrders.cs` sólo reenvía, e `InvoiceSupport.ResolveTargetAsync` lo deja pasar antes de buscar la empresa.
- Todas las precondiciones son excepciones de dominio con código. Ninguna es una `ValidationException` de FluentValidation. En orden:

| Orden | Quién la lanza | Tipo | Código (`reason`) |
| --- | --- | --- | --- |
| 1 | `Order.EnsureCanInvoice` | `QuotationsDomainException` | `order.order.already_cancelled` |
| 2 | `Order.EnsureCanInvoice` | `QuotationsDomainException` | `order.order.already_invoiced` |
| 3 | `Order.EnsureCanInvoice`, si el tenant exige el pago completo (así viene por defecto) | `QuotationsDomainException` | `order.order.not_paid` |
| 4 | `Order.EnsureFinalConsumerWithinLimit` | `FinalConsumerOverLimitException` (`BuildingBlocks.Domain.Identification`) | `order.billing.final_consumer_over_limit` |
| 5 | `BilledPersonTypeRequired` | `BilledPersonTypeRequiredException` | `order.order.billed_person_type_required` |
| 6 | `BilledCustomerFieldsRequired` | `BilledCustomerFieldRequiredException` | `order.order.billed_document_required` |
| 7 | `BilledCustomerFieldsRequired` | `BilledCustomerFieldRequiredException` | `order.order.shipping_city_required` |

- La misma secuencia está escrita dos veces: en `GetForInvoicingAsync` y en `InvoiceOrderHandler` (`Q.Application/InvoiceOrder.cs`, 64-71).
- `ResolveTargetAsync` lo llaman sólo la disponibilidad y la vista previa. La emisión (`IssueInvoice.cs`, 200) llama `FindOrderAsync`.
- `SiigoInvoiceAvailability.cs` **ya no existe**: la ruta vieja se retiró con la tarjeta 511 y `RetiredSiigoRoutesApiTests` la fija como
  retirada. No hay nada que dejar sin tocar. Sólo `.claude/rules/siigo.md` (149) sigue nombrando `SiigoInvoiceAvailabilityHandler`.
- **Ninguna prueba afirma hoy el 422 en la disponibilidad.** Sólo lo dice un comentario de `TS/SiigoInvoiceApiTests.cs` (en
  `TheAvailabilityPointsToTheOpenBatchOfTheOrder`). `AvailabilityPreviewAndIssueAnswerTheSameCodeForTheSameOrder`
  (`TS/SiigoAssignmentApiTests.cs`, 200) ya espera 200 en la disponibilidad y 422 en la vista previa, pero sólo con la conexión y la moneda.

### 2.2 Piezas

| Pieza | Capa y patrón | Qué hace |
| --- | --- | --- |
| `OrderInvoicingPreconditions` | Quotations.Application, `internal static` | La única lista de precondiciones para facturar: la que lanza y la que informa |
| `ExternalInvoicingOrderState` | Quotations.Application, DTO del puerto | Moneda, empresa, versión y precondición sin cumplir de un pedido |
| `IExternalOrderInvoicing.GetStateAsync` | Puerto de Quotations; lo implementa `ExternalOrderInvoicingService` | Lee el pedido sin exigir las precondiciones |
| `InvoicingOrderState` | Invoicing.Application, DTO del puerto | `InvoicingOrderRef` más el código sin cumplir |
| `IInvoicingOrders.FindStateAsync` | Puerto de Invoicing; adaptador `InvoicingOrders` en Bootstrapper | Traduce lo anterior sin que Invoicing vea Quotations |
| `InvoiceSupport.ResolveTargetAsync` (cambia) | Invoicing.Application | Recibe el pedido ya leído; empresa y asignación se resuelven igual para los dos |
| `GetInvoiceAvailabilityHandler` (cambia) | Invoicing.Application, caso de uso | El motivo del pedido gana; lo demás se resuelve igual |

```csharp
// Q.Application/OrderInvoicingPreconditions.cs
internal static class OrderInvoicingPreconditions
{
    // Lanza la primera que falle, en el orden de 2.1.
    public static async Task EnsureSatisfiedAsync(
        ITenantDirectory tenantDirectory, IQuotationCustomerLookup customerLookup, Guid tenantId, Order order,
        bool requireFullPayment, CancellationToken cancellationToken);

    // El código de la primera que falle, o null. Llama a EnsureSatisfiedAsync: no repite la lista.
    public static async Task<string?> FindUnmetAsync(/* los mismos parámetros */);
}

// Q.Application/IExternalOrderInvoicing.cs
public sealed record ExternalInvoicingOrderState(Guid OrderId, string Currency, Guid? CompanyId, long Version, string? UnmetCode);
Task<ExternalInvoicingOrderState?> GetStateAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken);

// I.Application/InvoicingPorts.cs
public sealed record InvoicingOrderState(InvoicingOrderRef Order, string? UnmetCode);
Task<InvoicingOrderState?> FindStateAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken);

// I.Application/Invoices/InvoiceSupport.cs
public static Task<InvoicingOrderState> FindOrderStateAsync(
    IInvoicingOrders orders, Guid tenantId, Guid orderId, CancellationToken cancellationToken); // null -> el mismo 404 de FindOrderAsync
public static Task<InvoiceTarget> ResolveTargetAsync(
    ICompanyInvoicingProviderRepository assignments, Guid tenantId, InvoicingOrderRef order, CancellationToken cancellationToken);
```

### 2.3 Cómo sale la precondición

`FindUnmetAsync` llama a `EnsureSatisfiedAsync` y atrapa `DomainException` con un filtro `when` que admite sólo los cuatro tipos de la
tabla de 2.1. Cualquier otra excepción sigue de largo: una falla de base, una cancelación o un error de dominio de otro módulo
(`TenantDomainException`) nunca se convierte en un motivo. Los ajustes del pedido (`GetOrderSettingsAsync`) se leen antes, fuera del `try`.

Una precondición futura con un tipo nuevo que no se agregue al filtro vuelve a dar 422 en la disponibilidad: falla a la vista, no
responde `available: true`. El `<summary>` de la clase lo dice.

`GetForInvoicingAsync`, `GetStateAsync` e `InvoiceOrderHandler` usan esta clase. En la marca manual es un refactor sin cambio de
comportamiento. `MarkOrderPaidHandler` queda como está: exige otra lista (`EnsureCanMarkPaid`).

### 2.4 El caso de uso

1. Autoriza y busca la tanda abierta, como hoy.
2. `FindOrderStateAsync`: 404 `order.order.not_found` si el pedido no existe, está eliminado o es de otro tenant.
3. `ResolveTargetAsync` y nombre de la empresa, como hoy.
4. Sin empresa o sin asignación: `reason = UnmetCode ?? código de lo que falta`, `provider: null`.
5. Con proveedor: `reason = UnmetCode ?? ReasonAsync(...)`. Con una precondición sin cumplir **no** se pregunta la moneda, la
   configuración ni las credenciales: no cambiarían la respuesta.

El orden de `invoicing.md` se conserva (pedido, empresa, conexión, Proveedor de facturación, credenciales). `GetStateAsync` tampoco arma
la foto del pedido (asesor, parte facturada, ciudades), que la disponibilidad nunca usó.

La vista previa llama `FindOrderAsync` (que sigue lanzando el 422) y después `ResolveTargetAsync`. La emisión no cambia.

### 2.5 HTTP, arquitectura y contratos

- `ElectronicInvoiceEndpoints.cs` **no cambia**: `/availability` ya declara sólo 200, 403 y 404. El 422 que respondía no estaba declarado,
  así que ahora lo declarado es cierto.
- `ArchitectureTests` no cambia: no hay referencias nuevas entre módulos ni tipos nuevos fuera de su capa. No hay snapshot de OpenAPI que
  cubra esta ruta.
- Cambio de contrato, sin aprobación previa según `CLAUDE.md`: 422 pasa a 200 en `availability`. Motivo: es una pregunta y «no, porque no
  está pagado» es una respuesta. El 422 no llevaba empresa, proveedor ni tanda. Se nombra en el comentario de cierre.

### 2.6 Lo que la pantalla hace hoy con la respuesta nueva

Verificado en `qep-frontend`, `develop` en `d40a52027`; contradice en parte la tarjeta («el frontend no necesita cambios»):

- **El aviso desaparece en el caso principal.** `order-invoicing-section.tsx` devuelve `null` cuando no hay facturas y `canSend` es
  `false`, salvo «sin proveedor» o disponibilidad fallida. Hoy el 422 `order.order.not_paid` cuenta como fallida y la tarjeta muestra su
  texto. Con el 200, un pedido sin pagar, sin facturas y con proveedor no dibuja la tarjeta.
- Con proveedor nulo y empresa, la tarjeta dice «no tiene un proveedor de facturación» y no el motivo del pedido.
- `INVOICING_MESSAGES` sólo conoce `order.order.not_paid` entre los siete códigos. Los otros seis no muestran texto.

No bloquea esta tarjeta: el contrato es el pedido y nada queda habilitado de más. Se resuelve con una tarjeta `[frontend]`, que crea la
sesión que cierra la rama. No se escribe en el otro repo.

### 2.7 Decisiones tomadas

Decisión tomada: la precondición se informa atrapando los cuatro tipos conocidos en un solo punto de Quotations; alternativa: reescribir las cuatro comprobaciones para que devuelvan el error en vez de lanzarlo, que toca el dominio y `MarkOrderPaidHandler` sin cambiar el resultado; se deshace con: reemplazar el cuerpo de `FindUnmetAsync`.

Decisión tomada: `InvoiceOrderHandler` también usa `OrderInvoicingPreconditions`; alternativa: dejar su copia, que puede separarse de la lista de la factura externa; se deshace con: devolver las cuatro llamadas al handler.

Decisión tomada: un método nuevo en cada puerto; alternativa: agregar `UnmetCode` a la lectura que lanza, que obligaría a la vista previa, la emisión y Siigo a acordarse de mirarlo; se deshace con: quitar los dos métodos.

Decisión tomada: con una precondición sin cumplir no se consulta al Proveedor de facturación; alternativa: consultarlo igual y descartar la respuesta; se deshace con: evaluar `ReasonAsync` antes del `??`.

### 2.8 Descartadas

- **Camino corto:** un `catch (DomainException)` en `GetInvoiceAvailabilityHandler`. No tendría el pedido (ni empresa ni proveedor) y
  taparía errores de dominio que no son precondiciones.
- Copiar las precondiciones en `GetStateAsync`: serían tres listas.
- Traducir los códigos a `invoicing.*`: la vista previa y la tanda ya responden los de `order.*`, y la pantalla conoce esos.

## 3. Código a imitar

| Pieza | Archivo |
| --- | --- |
| Precondiciones compartidas, `internal static` con `EnsureSatisfiedAsync` | `Q.Application/BilledPersonTypeRequired.cs` |
| Excepción conocida convertida en motivo | `I.Application/Invoices/GetInvoiceAvailability.cs` (`ReasonAsync`) |
| `catch` con filtro sobre errores de dominio | `src/Bootstrapper/ShopifyOrderWriter.cs` |
| Lectura ligera del puerto de Quotations | `ExternalOrderInvoicingService.GetVersionAsync` |
| Traducción en el adaptador | `src/Bootstrapper/InvoicingOrders.cs` (`FindForInvoicingAsync`) |
| Pruebas del servicio | `TQ/OrderExternalInvoicingTests.cs` (`NewService`) |
| Pruebas del caso de uso | `TI/GetInvoiceAvailabilityHandlerTests.cs` (`Harness`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal; aislamiento de tenant; mapeo de errores central; editar los `.cs` con la herramienta de edición;
  el implementador no corre el gate; `docs/estado.md` sólo se toca en `develop`.
- `.claude/rules/invoicing.md`: el orden único de las precondiciones; Invoicing no nombra a un proveedor; la disponibilidad no toma el
  candado de la asignación.
- `.claude/rules/siigo.md`: la disponibilidad nunca anota ciudades (`TheAvailabilityCheckNeverAnnotates`).
- `.claude/rules/quotations-pos-catalog.md`: se lee antes de tocar Quotations; un pedido eliminado no se encuentra.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica va en unitarias; integración sólo para el recorrido HTTP; host prestado con `RentAsync()`.

## 5. Archivos

**Crear**

- `Q.Application/OrderInvoicingPreconditions.cs`: la lista única y su versión que informa.

**Modificar en `src`**

- `Q.Application/IExternalOrderInvoicing.cs`: `ExternalInvoicingOrderState` y `GetStateAsync`.
- `Q.Application/ExternalOrderInvoicingService.cs`: usa la lista única, implementa `GetStateAsync` y actualiza el `<summary>`.
- `Q.Application/InvoiceOrder.cs`: usa la lista única.
- `I.Application/InvoicingPorts.cs`: `InvoicingOrderState` y `FindStateAsync`.
- `src/Bootstrapper/InvoicingOrders.cs`: implementa `FindStateAsync`.
- `I.Application/Invoices/InvoiceSupport.cs`: `FindOrderStateAsync`, el 404 en un solo lugar y la firma nueva de `ResolveTargetAsync`.
- `I.Application/Invoices/GetInvoiceAvailability.cs`: el motivo del pedido; `<summary>` del handler (ya no dice que es un 422) y del DTO
  (`reason` también puede ser un código `order.*`).
- `I.Application/Invoices/PreviewInvoice.cs`: lee el pedido con `FindOrderAsync` y se lo pasa a `ResolveTargetAsync`.

**Dobles que deja sin compilar el método nuevo**

De `IInvoicingOrders` (ocho); salvo `MarkedOrders`, el método nuevo lanza `NotSupportedException`:

- `TI/InvoicingUseCaseDoubles.cs` (`MarkedOrders`): devuelve `Order` con un `UnmetCode` configurable; `null` con `OrderMissing`.
- `TI/InvoicingTestDoubles.cs` (`FakeInvoicingOrders`).
- `TI/InvoiceBatchReadTests.cs` (`Harness`).
- `TI/InvoiceBatchRecoveryTests.cs` (`OrderMarks`).
- `TI/InvoiceSavedQueueReadTests.cs` (`Orders`).
- `TI/IssueInvoiceHandlerTests.cs` (`OrderSource`).
- `TI/IssueInvoiceProviderPinningTests.cs` (`Orders`).
- `TB/InvoicingBatchItemInvokerTests.cs` (`OrderMarks`).

De `IExternalOrderInvoicing` (uno): `TB/SiigoOrderSourceTests.cs` (`FakeInvoicing`), que también lanza `NotSupportedException`.

**Modificar en pruebas**

- `TQ/OrderExternalInvoicingTests.cs`: el estado con cada precondición; `NewService` recibe ajustes y directorio opcionales.
- `TI/GetInvoiceAvailabilityHandlerTests.cs`: el motivo del pedido y lo que se resuelve igual.
- `TS/SiigoAssignmentApiTests.cs`: el caso `NotPaid` en `AvailabilityPreviewAndIssueAnswerTheSameCodeForTheSameOrder`.
- `TS/SiigoInvoiceApiTests.cs`: `TheAvailabilityPointsToTheOpenBatchOfTheOrder` y su comentario viejo.

**Documentos**

- `README.md`: la fila de `/availability` (7009) y el párrafo de los motivos (≈7038), que omite el pedido y no dice que ahí es un 200.
- `.claude/rules/invoicing.md`: en «un solo orden», la disponibilidad responde 200 con el motivo y las otras dos 422; la lista vive en
  `OrderInvoicingPreconditions` y un tipo nuevo de excepción entra en su filtro.
- `.claude/rules/siigo.md` (149): `SiigoInvoiceAvailabilityHandler` ya no existe; es `GetInvoiceAvailabilityHandler`.

No se tocan: `ElectronicInvoiceEndpoints.cs`, `ArchitectureTests`, `MarkOrderPaid.cs`, `IssueInvoice.cs` ni `docs/estado.md`.

## 6. Pasos

Dos bloques, un implementador por bloque. La prueba va primero. Si el RED es de compilación, la evidencia es la salida del build, sin
levantar contenedores.

```powershell
dotnet test tests/Modules/Quotations/Modules.Quotations.UnitTests --filter "FullyQualifiedName~<Prueba>"
dotnet test tests/Modules/Invoicing/Modules.Invoicing.UnitTests --filter "FullyQualifiedName~<Prueba>"
```

### Bloque A: Quotations informa la precondición

1. **Cada precondición con su código (CA-2, CA-3).** `TQ/OrderExternalInvoicingTests.cs`,
   `TheStateNamesTheUnmetPreconditionThatTheInvoicingReadThrows`, teoría con siete casos. En cada uno, `GetStateAsync` devuelve el código
   literal en `UnmetCode` junto con la moneda, la empresa y la versión del pedido, y `GetForInvoicingAsync` lanza una `DomainException` con
   ese mismo literal en `Code`.

   | Caso | Cómo se arma | Código |
   | --- | --- | --- |
   | anulado | `Order.Cancel` | `order.order.already_cancelled` |
   | facturado | `Order.InvoiceExternally` | `order.order.already_invoiced` |
   | sin pagar | sin `MarkPaid`, con `OrderSettings.Default` | `order.order.not_paid` |
   | tope | `OrderBuilders.SpanishFinalConsumerOverTheLimit` | `order.billing.final_consumer_over_limit` |
   | persona | `PersonTypeRequirement.OnOrderApproval` y cliente sin tipo | `order.order.billed_person_type_required` |
   | documento | cliente sin documento | `order.order.billed_document_required` |
   | ciudad | política con ciudad al facturar, envío registrado y cliente sin ciudad | `order.order.shipping_city_required` |

   Cambio: `OrderInvoicingPreconditions`, `ExternalInvoicingOrderState`, `GetStateAsync` y el doble `FakeInvoicing`;
   `GetForInvoicingAsync` pasa a usar la lista única.
2. **Sin precondición pendiente y sin pedido.** Mismo archivo, `TheStateOfAnInvoiceableOrderHasNoUnmetPrecondition` (pagado, `UnmetCode`
   nulo) y `TheStateOfAnOrderOfAnotherTenantIsNull`.
3. **Sólo las precondiciones se informan.** Mismo archivo, `TheStateNeverTurnsAnotherFailureIntoAReason`, teoría con
   `StubTenantDirectory.RegionalFailure` en `TimeoutException` y en `TenantDomainException`: `GetStateAsync` lanza esa misma excepción.
   Compruébala en RED con un `catch (DomainException)` sin filtro. Cambio: el filtro `when`.
4. **Marca manual.** Refactor de `InvoiceOrderHandler` hacia `EnsureSatisfiedAsync`. Sin prueba nueva: la red es
   `OrderInvoicingHandlerTests`, completa y en verde antes y después, sin editarla. `settings` se sigue leyendo en el handler, porque
   `order.Invoice` también lo usa.

Al cerrar el bloque corre completo el proyecto `TQ` y compila `TB`. Commit:
`refactor(quotations): keep the invoicing preconditions of an order in one place (819)`.

### Bloque B: la disponibilidad responde

5. **El motivo del pedido con su empresa, su proveedor y su tanda (CA-1).** `TI/GetInvoiceAvailabilityHandlerTests.cs`,
   `AnUnmetOrderPreconditionIsTheReasonAndKeepsCompanyProviderAndBatch`: con `UnmetCode = "order.order.not_paid"`, asignado y con tanda
   abierta, la respuesta es `(false, "order.order.not_paid", batchId, "Comercial Andina", Scripted)`. Cambio: `InvoicingOrderState`,
   `FindStateAsync` con su adaptador y sus ocho dobles, `FindOrderStateAsync`, la firma de `ResolveTargetAsync` y el handler; la vista
   previa se ajusta a la firma. `AnOrderThatDoesNotExistIs404` queda igual en las dos clases de pruebas.
6. **El pedido gana sobre lo demás.** Mismo archivo, `TheOrderPreconditionWinsOverEveryOtherReason`, teoría: sin empresa
   (`companyName` y `provider` nulos), sin asignación (`provider` nulo), moneda no admitida, conexión pausada y proveedor sin registrar. En
   todos, `reason` es `order.order.not_paid`; empresa y proveedor, los de cada caso, como literal.
7. **De punta a punta (CA-1, CA-3).** `TS/SiigoAssignmentApiTests.cs`, `AvailabilityPreviewAndIssueAnswerTheSameCodeForTheSameOrder`: suma
   `[InlineData("NotPaid", "order.order.not_paid")]` y arma el mundo con `markPaid: shape != "NotPaid"`. El pedido sigue en USD, así que
   además prueba que el pedido gana sobre la moneda. Las afirmaciones comunes ya cubren el 200, el 422 de la vista previa, el ítem
   `Skipped` con ese código y cero facturas. Sólo para `NotPaid`, afirma `companyName` = `Origen Botánico SAS` y `provider` =
   `siigo` / `Siigo`. Actualiza el comentario de arriba. No agregues `ApiEvidence`. La emisión es una tanda: su 422 se ve como `Skipped`
   con el código, porque no hay ruta que emita de forma síncrona.
8. **Ya facturado (CA-2).** `TS/SiigoInvoiceApiTests.cs`, `TheAvailabilityPointsToTheOpenBatchOfTheOrder`: quita el rechazo simulado de
   Siigo, que existía sólo para esquivar el 422, y su comentario. Después de `DrainAsync`, `settled` trae `queuedBatchId` nulo,
   `available: false` y `reason: "order.order.already_invoiced"`.

   ```powershell
   $env:Seed__Enabled = "false"
   dotnet test tests/Modules/Siigo/Modules.Siigo.IntegrationTests --filter "FullyQualifiedName~AvailabilityPreviewAndIssueAnswerTheSameCodeForTheSameOrder|FullyQualifiedName~TheAvailabilityPointsToTheOpenBatchOfTheOrder|FullyQualifiedName~TheAvailabilityCheckNeverAnnotates" -e DOCKER_HOST=npipe://./pipe/kiri
   ```

9. **Documentos.** `README.md`, `.claude/rules/invoicing.md` y `.claude/rules/siigo.md`. Sin prueba: es texto.

Al cerrar el bloque corren completos `TI` y `TB`, `ArchitectureTests`, y `dotnet build src/Api/Api.csproj` sin errores ni avisos nuevos.
Commits: `fix(invoicing): answer why an order cannot be invoiced instead of 422 (819)` y
`docs(invoicing): document the order reasons of the availability (819)`.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 5, 7 |
| CA-2 | 1, 6, 8 |
| CA-3 | 1, 7 |

## 7. Atajos prohibidos

- Atrapar `DomainException` sin filtro, o `Exception`, en el handler, el adaptador o `FindUnmetAsync`.
- Atrapar el 422 en `ElectronicInvoiceEndpoints.cs` o en `ApiExceptionHandler`.
- Escribir otra vez la lista de precondiciones, o una tabla de códigos, en `GetStateAsync`, Bootstrapper o Invoicing.
- Referenciar Quotations desde Invoicing, o comparar códigos `order.*` dentro de Invoicing.
- Quitar las precondiciones de `GetForInvoicingAsync` y confiar en que la vista previa y la emisión miren `UnmetCode`.
- Dar a `FindStateAsync` o `GetStateAsync` una implementación por defecto en la interfaz para no tocar los dobles.
- Responder `companyName` o `provider` nulos cuando sí se conocen con la excusa de que el pedido no se puede facturar.
- En la prueba del paso 1, comparar los dos caminos entre sí sin el código literal.

## 8. Lo que queda al criterio del implementador

- Cómo arma los siete casos del paso 1 (`MemberData` o un `switch`) y los ayudantes privados de prueba.
- Si el 404 compartido de `InvoiceSupport` queda como método que crea la excepción o como otra forma, mientras el texto y el código no cambien.
- La forma del filtro `when` (en línea o en un método privado).
- La redacción de los `<summary>`, el README y las reglas, en español con tuteo.
