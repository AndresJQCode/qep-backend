# 660 — Proyectos: descargar la prefactura en PDF

- Tarjeta: 660, <https://trello.com/c/EOVhto95>. Rebanada 12 de 21, cuarta de cuatro tarjetas de backend.
- Rama: `feature/project-pre-invoice-pdf-660`, desde `feature/project-pre-invoice-658`. Necesita además lo de la 724 (`feature/project-advance-split-724`).
- Base: `docs/superpowers/specs/2026-12-23-project-pre-invoice-658-design.md`. No depende de la 659 (correo).

En las rutas de este documento, `P` es `src/Modules/Projects/Modules.Projects`, `T` es `tests/Modules/Projects/Modules.Projects` y `B` es
`src/Bootstrapper` (`P.Domain/X.cs` es `src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Tener la prefactura en un archivo para mandarla o archivarla por fuera de QEP.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa 14 (Prefactura)
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

Del recorrido: «Prefactura (14): se genera, se envía por correo y se registra la respuesta. Muestra la cuenta del banco a la que se transfiere».

Criterios de aceptación (copiados de la tarjeta; el número es para citarlos):

- (CA-1) El PDF dice «sin valor fiscal» y lleva número, cliente, líneas, IVA y total iguales a los del cobro.
- (CA-2) Muestra la cuenta bancaria de la empresa a la que se transfiere; sin cuenta, el PDF sale sin ese bloque.
- (CA-3) No muestra retenciones: van sólo en la factura.
- (CA-4) Una prefactura anulada se identifica como anulada.
- (CA-5) Usa el mismo servicio de PDF que las cotizaciones.

Contrato aprobado por el owner (2026-12-22), bajo `/api/v1/tenants/{tenantId}/projects/{id}`, con `projects.billing.manage`:

- `GET …/charges/{chargeId}/pre-invoice/pdf`.
- Errores (ya existen): 403 `authorization.denied`; 404 `projects.charge.not_found`.
- Lo que no cambia: el PDF de la cotización.

Fuera de esta rebanada: el PDF de la factura electrónica (21). Atajos aprobados por el owner: ninguno.

## 2. Diseño

### 2.1 Términos

**Prefactura** (`PreInvoice`): resumen de un **Cobro** que el cliente acepta antes de facturar; sin valor fiscal. Evitar: proforma. En el documento
nunca se imprime «factura» como nombre del documento, ni «cuenta de cobro». `docs/glosario.md` no se edita en la rama.

### 2.2 Lo verificado en el código

- **El cliente de `qcode-pdf` ya es compartido.** `IQCodePdfClient` vive en `BuildingBlocks.Application/Pdf` y su implementación en
  `BuildingBlocks.Infrastructure/Pdf`, con una sola política de error: todo fallo es `UpstreamServiceException` (502) con el código del módulo. No hay
  que mover el cliente ni copiar nada de él.
- **Hay dos formas de darle destino.** Soporte y Compras tienen su sección (`Purchases:Pdf`) con su validador; Bodegas usa la de Cotizaciones
  por un adaptador de Bootstrapper (`WmsPdfGateway`). En producción todas leen la misma clave.
- **La plantilla es Typst**, viaja entera en cada llamada y vive embebida en el Infrastructure de cada módulo.
- **El PDF de la cotización se guarda en R2** porque es caro de rehacer y se pide mucho; responde una URL a un `POST`. El de la orden de compra se
  genera en cada `GET` y responde los bytes. El contrato de esta tarjeta es un `GET`.
- **`ProjectChargeDetailDto` ya trae todo lo que se cobra:** montos, empresa, líneas congeladas, impuestos por tasa y anticipo. En un cobro de hito o de
  soporte las listas vienen vacías.
- Las líneas de un cobro por horas van **sin descontar** el anticipo; los montos y los impuestos, ya descontados. La suma de las líneas es
  `Charge.Base + Advance.AppliedHere`.
- El proyecto guarda la foto del nombre del cliente (`Project.CustomerName`), que es la que la pantalla muestra.
- Los montos de un cobro en pesos pueden traer centavos (`313.333,33`), aunque el catálogo de monedas dé 0 decimales a COP.
- Los rótulos de los tipos de documento («NIT», «Cédula jurídica»…) están repetidos en Cotizaciones y Compras.
- Ni la descarga del PDF de la cotización ni la de la orden de compra se auditan.

### 2.3 Piezas

| Pieza | Capa | Qué hace |
| --- | --- | --- |
| `GetProjectPreInvoicePdfQuery` y su handler | `P.Application` | Permiso, los 404 y pedir el documento. |
| `ProjectPreInvoiceDocumentBuilder` | `P.Application` | Junta los datos (detalle del cobro, cliente, empresa, logo, formato regional), mapea y genera. |
| `ProjectPreInvoicePdfMapper` | `P.Application` | Función pura: de los datos al documento, con cada texto ya formateado. |
| `ProjectPreInvoicePdfDocument` | `P.Application` | El contrato con la plantilla. |
| `IProjectPreInvoicePdfRenderer` | `P.Application`, implementación en `P.Infrastructure/Pdf` | Pone la plantilla `pre-invoice.typ` y el nombre del archivo. |
| `IProjectsPdfGateway` | `P.Application`, adaptador en `B` | La salida a `qcode-pdf` con el destino `Quotations:Pdf` y el código de falla. |
| `IProjectsTenantLogo` | `P.Application`, adaptador en `B` | El logo de la empresa, por el lector que ya usa la cotización. |
| `DocumentTypeLabels` | `BuildingBlocks.Domain/Identification` | Los rótulos de tipo de documento, una sola vez. |
| La ruta | `P.Api` | `Results.File`. |

No hay migración, ni configuración nueva, ni referencias nuevas entre módulos.

```csharp
// P.Application/ProjectsPorts.cs
public sealed record ProjectsPdfLogo(string FileName, [property: JsonIgnore] byte[] Content);

public interface IProjectsTenantLogo          // null: sin logo, o no se pudo leer
{
    Task<ProjectsPdfLogo?> FindAsync(Guid tenantId, CancellationToken cancellationToken);
}

public interface IProjectsPdfGateway
{
    Task<byte[]> RenderAsync(string source, object data, string fileName, ProjectsPdfLogo? logo, CancellationToken cancellationToken);
}

public sealed record ProjectsCompanyFacts(…, string DocumentType, string DocumentNumber);              // crece
public sealed record ProjectsCustomerFacts(…, string? IdentificationType, string? IdentificationNumber); // crece

// P.Application/ProjectPreInvoicePdf.cs
public sealed record GetProjectPreInvoicePdfQuery(Guid TenantId, Guid ProjectId, Guid ChargeId) : IQuery<ProjectPreInvoicePdfFile>;
public sealed record ProjectPreInvoicePdfFile(byte[] Content, string FileName);
```

### 2.4 Qué prefactura se baja

La más reciente del cobro (`ProjectCharge.LatestPreInvoice`), también si es final: la misma que el cobro muestra en `preInvoice`. La ruta no recibe
número, así que una reemplazada ya no se baja.

Un cobro sin prefactura (borrador, opción apagada, hito anulado sin cobrar) responde 404 `projects.pre_invoice.not_found` (D-1). No se genera una al
descargar: un `GET` no gasta números.

Orden: 403, 404 `projects.project.not_found`, 404 `projects.charge.not_found`, 404 `projects.pre_invoice.not_found`, 502. El handler lee el cobro con
`IProjectChargeRepository.FindAsync` antes de componer el detalle, así que un 404 no cuesta la composición.

### 2.5 El documento

```csharp
public sealed record ProjectPreInvoicePdfDocument(
    string Number, string IssuedOn, string StatusLabel,
    string? Notice, string? Watermark,
    ProjectsPdfLogo? Logo,
    string CompanyName, string CompanyIdentification,
    string CustomerName, string CustomerIdentification,
    string ProjectName, string Concept, string? Period, string Currency,
    IReadOnlyList<ProjectPreInvoicePdfLine> Lines, bool ShowsHours,
    ProjectPreInvoicePdfTotals Totals,
    ProjectPreInvoicePdfAccount? Account);

public sealed record ProjectPreInvoicePdfLine(string? Date, string Description, string? Role, string? Hours, string? TaxRate, string Value);
public sealed record ProjectPreInvoicePdfTotals(
    string? Gross, string? Advance, string? AdvanceTaxable, string? AdvanceExempt,
    string Subtotal, string? TaxableBase, string? ExemptBase,
    IReadOnlyList<ProjectPreInvoicePdfTax> Taxes, string Total);
public sealed record ProjectPreInvoicePdfTax(string Label, string Amount);
public sealed record ProjectPreInvoicePdfAccount(string BankName, string AccountNumber, string Currency);
```

**De dónde sale cada dato.** El PDF y la pantalla salen de lo mismo: el detalle de `ProjectChargeDetailComposer`. El mapper no recalcula ningún monto.

| Dato | Fuente | ¿Vivo o congelado? |
| --- | --- | --- |
| Número, estado, fecha y cuenta | `ProjectPreInvoice`; la fecha es `CreatedAt` en el día de la empresa | Congelados; el estado, el de hoy |
| Montos, líneas, IVA por tasa | El detalle del cobro | Congelados desde `Confirmed` |
| Nombre del cliente | `Project.CustomerName` | La foto del proyecto, la de la pantalla |
| Documento del cliente | `IProjectsCustomerLookup` | Vivo; vacío si no tiene o ya no está |
| Empresa que factura | `BillingCompany` del detalle | Congelada en un cobro por horas; la de la cotización en hito y soporte |
| Documento de la empresa | `IProjectsCompanyLookup`, por el id anterior | Vivo; vacío si ya no está |
| Logo y formato regional | Tenancy | Vivos |

Sin `BillingCompany`, el encabezado usa el nombre de la empresa de QEP (`GetDisplayNameAsync`), como el PDF de la orden de compra.

**Líneas.**

- Hito o soporte: una sola línea, con el concepto del cobro y su base. Sin columnas de horas (`ShowsHours` `false`).
- Por lo ejecutado: una fila por cada línea del cobro, en el orden del detalle: fecha, `«clave» «título»` de la historia, rol, horas (`1:30`; los minutos
  exactos, sin redondear a decimales), IVA y valor. **No** lleva la persona ni la tarifa por hora: la vista del cliente nunca trae tarifas
  (`quotations-pos-catalog.md`) y quién trabajó es un dato interno.

**Totales, para que las cuentas cierren.** Las filas salen en este orden; las nulas no se imprimen:

| Fila | Valor | Cuándo |
| --- | --- | --- |
| Horas trabajadas | Suma de `Value` de las líneas incluidas | Si se descontó anticipo |
| Anticipo descontado | `-Advance.AppliedHere` | Si es mayor que 0 |
| De la base gravada / De la base exenta | `-AppliedHereTaxable`, `-AppliedHereExempt` | Las dos, si las dos son mayores que 0 |
| Subtotal | `Charge.Base` | Siempre |
| Base gravada / Base exenta | `Charge.TaxableBase`, `Charge.ExemptBase` | Las dos, si las dos son mayores que 0 |
| IVA 19 % (una por tasa mayor que 0) | `Taxes[].TaxAmount` | Por horas. Sin tasas, o en hito y soporte: una sola fila «IVA» con `Charge.TaxAmount` |
| Total | `Charge.Total` | Siempre |

**Retenciones (CA-3).** El documento no tiene ese campo. Tampoco se agrega una nota que las mencione.

**Moneda y formato.** La moneda es la del cobro: símbolo de `Currencies.Get`, separadores de `RegionalNumberFormat` y fechas de `RegionalDateFormat`.
Los decimales son los de la moneda, o 2 en **todo** el documento si algún monto impreso trae centavos. Así un cobro en pesos con anticipo dice
`$ 313.333,33`, igual que el cobro, y la suma cuadra. Un valor negativo es `-$ 2.000.000,00`.

**Estados.**

| Estado | `StatusLabel` | `Notice` | `Watermark` |
| --- | --- | --- | --- |
| `Generated`, `Sent`, `Accepted` | «Generada», «Enviada», «Aceptada» | `null` | `null` |
| `ChangesRequested` | «Con cambios pedidos» | «El cliente pidió cambios: esta prefactura ya no es válida.» | «CON CAMBIOS» |
| `Voided` | «Anulada» | «Esta prefactura está anulada y no es válida.» | «ANULADA» |

El aviso va arriba, junto al título; la marca de agua, en el fondo de **cada** hoja, porque un PDF se imprime y se separa. El comentario del cliente y el
motivo de anular no se imprimen.

**Sin valor fiscal.** Bajo el título se imprime «Documento sin valor fiscal», y el pie de cada hoja dice «Prefactura 7 · Sin valor fiscal» y la página. Son
textos fijos de la plantilla: no dependen del estado ni de un dato.

**Cuenta.** Bloque «Transfiere a» con la empresa, el banco, el número y la moneda, sólo si `Account` no es nulo. Sin cuenta el bloque no sale, sin
aviso. No se busca otra en los ajustes: la 658 ya completa la que faltaba al guardarlos.

### 2.6 Plantilla y escape

`pre-invoice.typ` imita `purchase-order.typ`: recibe textos ya formateados y no calcula. Cada dato entra como `#valor`, que Typst imprime como texto; no
hay `eval` ni se arma marcado con datos. No hay HTML de por medio. El logo es un asset (`"assets/" + data.logo.fileName`), nunca una ruta ni base64 en
`data`. El encabezado de la tabla se repite en cada hoja.

El archivo se llama `Prefactura-7.pdf`, sin datos del cliente.

### 2.7 El servicio de PDF

`ProjectsPdfGateway` (`B`) toma `Quotations:Pdf`, como `WmsPdfGateway`: CA-5 pide el mismo servicio, la clave ya es una sola para todo el backend y no
hace falta un cuarto validador ni una variable de despliegue. El tope es 30 s, el de Cotizaciones y Bodegas; `qcode-pdf` corta a los 15.

Si falla, 502 `projects.pre_invoice.pdf_render_failed` (D-2). El `detail` es uno de los cuatro textos fijos del cliente compartido; el cuerpo del servicio
no se lee, porque puede repetir datos del cliente. Un logo que no se puede leer no frena la descarga: el PDF sale sin él.

**No se guarda.** Se genera en cada descarga: el contrato es un `GET`, el estado y el logo cambian, y guardarlo pediría tabla, huella de vigencia y
purga para un archivo que se baja una o dos veces.

### 2.8 Permisos, auditoría y acciones

- Permiso `projects.billing.manage`, en la ruta y otra vez en el handler (`ProjectsAuthorization.EnsureAsync`). No pide permisos de Clientes ni de
  Empresas para imprimir sus documentos, igual que la orden de compra con su proveedor.
- La descarga no se audita, como las demás del repo. No cambia estado: sirve con el proyecto pausado y no toca `Version`.
- `allowedActions` no cambia. Se puede descargar siempre que `preInvoice` no sea `null`, y eso la pantalla ya lo ve.
- Ni el documento, ni el número de cuenta, ni el cliente van a logs.

### 2.9 Desviaciones del contrato

- **D-1. 404 `projects.pre_invoice.not_found`** si el cobro existe y no tiene prefactura. `projects.charge.not_found` diría algo falso.
- **D-2. 502 `projects.pre_invoice.pdf_render_failed`** si `qcode-pdf` no devuelve el PDF. Cada módulo tiene su código de falla; el de la cotización es
  `quotation.pdf.render_failed` y nombraría otro documento.

### 2.10 Decisiones tomadas

Decisión tomada: se baja la prefactura más reciente del cobro, también si está anulada; alternativa: elegirla por número; se deshace con: un parámetro opcional `number` en la ruta.
Decisión tomada: el PDF se genera en cada descarga y no se guarda; alternativa: guardarlo en R2 como el de la cotización; se deshace con: un proveedor con su tabla delante del renderer.
Decisión tomada: el destino es `Quotations:Pdf` por un adaptador de Bootstrapper; alternativa: una sección `Projects:Pdf` con su validador; se deshace con: cambiar las opciones que lee `ProjectsPdfGateway`.
Decisión tomada: un cobro por horas lleva una fila por hora registrada, sin la persona ni la tarifa; alternativa: agrupar por historia o mostrar la tarifa; se deshace con: cambiar las líneas en `ProjectPreInvoicePdfMapper` y la tabla de la plantilla.
Decisión tomada: si algún monto trae centavos, todo el documento va con 2 decimales, también en pesos; alternativa: redondear a pesos como la cotización; se deshace con: usar siempre `Currencies.Get(...).Decimals` en el mapper.
Decisión tomada: se imprimen el tipo y número de documento vivos del cliente y de la empresa; alternativa: sólo los nombres; se deshace con: mandar vacíos los dos campos.
Decisión tomada: el PDF lleva el logo de la empresa, como la cotización; alternativa: sin logo, como la orden de compra; se deshace con: devolver `null` en el puerto del logo.
Decisión tomada: la que tiene cambios pedidos también se marca como no válida; alternativa: marcar sólo la anulada; se deshace con: dejar nulos su aviso y su marca de agua.
Decisión tomada: `allowedActions` no suma una acción de descarga; alternativa: `DownloadPreInvoicePdf`; se deshace con: agregarla en `ProjectChargeComposer.ActionsOf`.

### 2.11 Alternativas descartadas

- **Camino corto: pedirle el PDF a Cotizaciones** (`IQuotationPdfRenderer` con un tercer `QuotationPdfKind`). Projects no puede referenciar Quotations, su
  documento trae retenciones, envío y vigencia, y tocar `quotation.typ` arriesga el PDF que la tarjeta pide no cambiar.
- **Camino corto: un `HttpClient` propio en Projects.** Repite el transporte y la política de error que ya están compartidos.
- **Camino corto: sumar las líneas para sacar el total.** Con anticipo las líneas van sin descontar: daría de más.
- **Camino corto: una línea única con el total en los cobros por horas.** CA-1 pide las líneas del cobro.
- **Copiar por tercera vez los rótulos de documento.** Se mueven a `BuildingBlocks.Domain`, que los tres módulos ya ven.
- **Copiar el lector del logo.** El adaptador nuevo delega en `IQuotationLogoLookup`, que Bootstrapper ya registra.
- **Calcular en la plantilla.** Dos sitios decidirían un monto, y Typst no lo cubre el build.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| --- | --- |
| Query, handler y archivo de respuesta | `GetPurchaseOrderPdfHandler` y `src/Modules/Purchases/Modules.Purchases.Application/PurchaseOrderDocumentBuilder.cs` |
| Documento y mapper con textos ya formateados | `PurchaseOrderPdfDocument.cs` y `PurchaseOrderPdfMapper.cs`, en la misma carpeta |
| Renderer que delega en un gateway | `src/Modules/Wms/Modules.Wms.Infrastructure/Pdf/LocationLabelRenderer.cs` |
| Gateway con `Quotations:Pdf` | `src/Bootstrapper/WmsPdfGateway.cs` |
| Asset del logo | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Pdf/QCodePdfRenderer.cs`, y el bloque del logo en `quotation.typ` |
| Lector del logo | `src/Bootstrapper/QuotationTenantLogoLookup.cs` |
| Plantilla | `src/Modules/Purchases/Modules.Purchases.Infrastructure/Pdf/purchase-order.typ`, y su `EmbeddedResource` en el `.csproj` |
| Ruta | `GetOrderPdfAsync` en `src/Modules/Purchases/Modules.Purchases.Api/PurchaseOrderEndpoints.cs` |
| 404 del módulo | `P.Application/ProjectsNotFound.cs` |
| Pruebas de la plantilla con `typst` | `tests/Modules/Purchases/Modules.Purchases.UnitTests/PurchaseOrderTemplateTests.cs` |
| Prueba del gateway | `tests/Bootstrapper/Bootstrapper.UnitTests/WmsPdfGatewayTests.cs` |
| Integración con sólo el borde falso | `AQCodePdfRejectionIs502LabelRenderFailed` en `tests/Modules/Wms/Modules.Wms.IntegrationTests/LocationLabelApiTests.cs` |
| Cobro por horas con anticipo | `OnlyAPaidAdvanceIsDiscounted` en `T.IntegrationTests/ProjectAdvanceDiscountApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia; no inventar; doble capa de permiso; auditoría; ningún status armado a mano; textos en español colombiano, tuteando.
- `.claude/rules/projects.md`: los montos ya vienen descontados y nadie vuelve a restarlos; el dinero no llega al tablero; el detalle de lo confirmado sale de lo congelado.
- `.claude/rules/quotations-pos-catalog.md`: un solo cliente de `qcode-pdf`; sin `eval`; la fuente es Liberation Sans; el cliente nunca ve tarifas; renderizar a PNG y mirarlo.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre; ninguna prueba le pega al `qcode-pdf` real.
- `.claude/rules/customers.md`: el documento de un cliente incompleto puede ser nulo.
- `.claude/rules/sql-entre-modulos.md`: los adaptadores leen por el modelo (LINQ) o el repositorio, no por SQL.
- `.claude/rules/invoicing.md`: el PDF no entra a logs ni a auditoría.
- `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs`: no se modifica.

## 5. Archivos

**`src/BuildingBlocks`**

- `BuildingBlocks.Domain/Identification/DocumentTypeLabels.cs` (nuevo): los rótulos que hoy están en `CompanyDocumentLabels`.
- `BuildingBlocks.Application/Pdf/IQCodePdfClient.cs`: sólo el comentario que enumera los módulos.

**Cotizaciones y Compras** (mismo resultado, sin copia)

- `Modules.Quotations.Application/CompanyDocumentLabels.cs`: se borra. `QuotationPdfDocumentMapper.cs`: usa el compartido.
- `Modules.Purchases.Application/PurchaseOrderPdfMapper.cs`: usa el compartido y pierde su tabla.

**`P.Domain`**

- `ProjectsErrorCodes.cs`: `projects.pre_invoice.not_found` y `projects.pre_invoice.pdf_render_failed`.

**`P.Application`**

- `ProjectPreInvoicePdf.cs` (nuevo): la query, el archivo, el handler y el builder.
- `ProjectPreInvoicePdfDocument.cs` (nuevo): los records y `IProjectPreInvoicePdfRenderer`.
- `ProjectPreInvoicePdfMapper.cs` (nuevo): el mapper.
- `ProjectsPorts.cs`: los dos puertos, `ProjectsPdfLogo` y los campos nuevos de `ProjectsCompanyFacts` y `ProjectsCustomerFacts`, sin valor por defecto.
- `ProjectsNotFound.cs`: `PreInvoice(Guid chargeId)`.

**`P.Infrastructure`**

- `Pdf/ProjectPreInvoicePdfRenderer.cs` y `Pdf/pre-invoice.typ` (nuevos).
- `Modules.Projects.Infrastructure.csproj`: el `EmbeddedResource`.
- `ProjectsInfrastructureExtensions.cs`: el renderer, `Scoped`.

**`P.Api` y Bootstrapper**

- `ProjectsEndpoints.cs`: la ruta, junto a las de la prefactura.
- `B/ProjectsPdfGateway.cs` y `B/ProjectsTenantLogo.cs` (nuevos).
- `B/ProjectsCompanyLookup.cs` y `B/ProjectsCustomerLookup.cs`: tipo (valor de wire) y número de documento.
- `B/Registration/ProjectsRegistration.cs`: el handler, el builder y los dos adaptadores.

**Pruebas**

- `T.UnitTests/ProjectPreInvoicePdfMapperTests.cs`, `ProjectPreInvoicePdfHandlerTests.cs` y `ProjectPreInvoiceTemplateTests.cs` (nuevos).
- `T.UnitTests/Modules.Projects.UnitTests.csproj` y su `packages.lock.json`: referencia a `Modules.Projects.Infrastructure` y `<UsesQCodePdfStub>true</UsesQCodePdfStub>`.
- `T.UnitTests/ProjectsTestDoubles.cs`: los dobles de los dos puertos nuevos. `CreateBlankProjectHandlerTests.cs`, `ProjectChargeDraftWritesHandlerTests.cs` y `UpdateProjectBillingSettingsHandlerTests.cs`: sólo los campos nuevos de los facts.
- `T.IntegrationTests/ProjectPreInvoicePdfApiTests.cs` (nuevo).
- `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectsPdfGatewayTests.cs` y `ProjectsTenantLogoTests.cs` (nuevos).
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/CompanyDocumentLabelsTests.cs`: pasa a `DocumentTypeLabelsTests.cs`, con los mismos casos.

**Documentos**

- `README.md`: la ruta y sus errores en «Prefactura» de Proyectos; en «Generación del PDF (`qcode-pdf`)», el adaptador, el código de falla y que Proyectos usa `Quotations:Pdf`.
- `.claude/rules/projects.md`: una regla con lo que no se ve en el código: de dónde sale el documento, por qué no se suman las líneas, los centavos en pesos y que no lleva tarifa ni persona. Suma los dos adaptadores a `paths`.
- `.claude/rules/quotations-pos-catalog.md`: el cliente lo usan cinco módulos.

## 6. Pasos

Antes de empezar, la rama tiene que contener el código de la 658 y el de la 724, y se comprueba la lista de §8. Cada paso es un commit y empieza por
la prueba en rojo. Si el rojo es de compilación, basta la salida del build.

### Bloque 1 — El documento

**Paso 1. Una sola tabla de rótulos.** Prueba: `DocumentTypeLabelsTests.LabelsTheDocumentByItsWireCode`, con los doce casos de hoy (`NIT` → `NIT`,
`CED_JUR` → `Cédula jurídica`, `null` → `NIT`, `XYZ` → `XYZ`…) y uno más, `""` → `""`. Cambio: mover la tabla y usarla en los dos mappers. Las pruebas de
`PurchaseOrderPdfMapperTests` y `QuotationPdfDocumentMapperTests` siguen en verde sin tocarlas.

**Paso 2. Hito y soporte (CA-1, CA-2, CA-3, CA-4).** Pruebas en `ProjectPreInvoicePdfMapperTests`, sin formato regional y en la zona de Bogotá. El cobro es
«Anticipo», en USD: base 4.000.000, gravada 3.000.000, exenta 1.000.000, IVA 570.000.

- `AMilestoneIsOneLineWithTheAmountsOfTheCharge`: número `7`, creada `2026-12-24T03:00Z` → `23/12/2026`; una línea «Anticipo», `US$ 4.000.000,00`, sin fecha, rol ni horas; subtotal igual; gravada `US$ 3.000.000,00`, exenta `US$ 1.000.000,00`; una fila `IVA`, `US$ 570.000,00`; total `US$ 4.570.000,00`; sin filas de anticipo; `Period` nulo.
- `ACustomerOrCompanyWithoutADocumentPrintsOnlyItsName`: `("NIT", "900.123.456-1")` → `NIT 900.123.456-1`; nulos → vacío, y el nombre sigue.
- `TheAccountIsTheOneOfThePreInvoice`: `("Bancolombia", "100-USD", "USD")` tal cual; sin cuenta, `Account` nulo.
- `OnlyWhatIsNoLongerValidCarriesANotice`, un caso por estado, con los tres textos de la tabla de §2.5.

**Paso 3. Por horas y con anticipo (CA-1).** Pruebas en el mismo archivo, en COP:

- `HoursAreTheLinesOfTheChargeWithoutRateNorPerson`: 90 minutos de «Talleres», rol «Desarrollo», 19 %, valor 142.500 → `1:30`, `19 %`, `$ 142.500`; 20 minutos → `0:20`; el período `01/12/2026 a 20/12/2026`; el documento serializado no contiene `95.000` ni el nombre de la persona.
- `TheAdvanceRowsMakeTheAccountsClose`: líneas por 480.000 (19 %) y 5.280.000 (0 %), anticipo 2.000.000 → horas `$ 5.760.000,00`, anticipo `-$ 2.000.000,00`, de la gravada `-$ 166.666,67`, de la exenta `-$ 1.833.333,33`, subtotal `$ 3.760.000,00`, `IVA 19 %` `$ 59.533,33` y total `$ 3.819.533,33`; la fila de tasa 0 no sale como IVA.
- `CentsShowInTheWholeDocumentOrNowhere`: sin centavos, `$ 142.500`; con un solo monto con centavos, todos llevan dos decimales.
- `AnAdvanceThatCoversEverythingLeavesZero`: subtotal y total `$ 0`, con la fila del anticipo.
- `TheRegionalFormatOfTheTenantIsUsed`: separadores con punto decimal y patrón `yyyy-MM-dd` → `$ 3,819,533.33` y `2026-12-23`.

**Paso 4. La plantilla (CA-1 a CA-4).** Pruebas en `ProjectPreInvoiceTemplateTests`, con el renderer real, un gateway de prueba que delega en
`QCodePdfClient` sobre `QCodePdfStubHandler`, y `typst` local. Los documentos salen del mapper.

- `TheMilestonePreInvoiceCompilesAndSaysItHasNoFiscalValue`: contiene «Prefactura», «Documento sin valor fiscal», el total, el cliente y «Bancolombia»; no contiene «Retenc» ni «Horas».
- `TheHoursPreInvoiceCompilesWithItsAdvance`: contiene «Anticipo descontado» y los montos del paso 3. Con 300 líneas también compila.
- `WithoutAnAccountTheBlockIsNotPrinted`: no contiene «Transfiere a».
- `AVoidedPreInvoiceSaysSo`: contiene «Esta prefactura está anulada y no es válida.»; una vigente no.
- `TypstSyntaxInTheDataIsPrintedAsText`: el cliente, el concepto y el título `#let x = 1 *bold* $a$ @ref <tag> #pagebreak()` salen literales, y la fuente sin comentarios no contiene `eval(`.
- `TheLogoTravelsAsAnAsset`: con logo, `assets` trae `logo.png` y `data.logo` sólo `fileName`; sin él, `assets` no viaja y compila.
- `TheFileIsNamedAfterTheNumber`: `Prefactura-7.pdf`.

Además se renderizan a PNG una vigente, una anulada y una de dos hojas, y se miran: tildes, pie, marca de agua en cada hoja y columnas sin cortar. Es una
comprobación a mano, con `typst` local; no se llama al servicio.

### Bloque 2 — La descarga

**Paso 5. El handler (D-1).** Prueba `ProjectPreInvoicePdfHandlerTests.TheErrorsComeInTheOrderOfTheContract`: sin `projects.billing.manage`,
`authorization.denied` aunque el proyecto no exista; proyecto ajeno, `projects.project.not_found`; cobro de otro proyecto, `projects.charge.not_found`;
cobro sin prefactura, `projects.pre_invoice.not_found`. En ningún caso se llama al renderer. Y `TheMostRecentPreInvoiceIsTheOnePrinted`: con la 7 en
`ChangesRequested` y la 8 `Generated`, sale la 8. Los dobles son los de los bordes que ya usan las pruebas vecinas.

**Paso 6. Los adaptadores (CA-5, D-2).** Pruebas en `Bootstrapper.UnitTests`:

- `ProjectsPdfGatewayTests.ThePreInvoiceGoesToTheQuotationsPdfTargetWithItsKey`: URL y clave de `Quotations:Pdf`, la fuente, el nombre y el logo en `assets`; sin logo, `assets` no viaja.
- `….ARejectionIsAnUpstreamFailureWithThePreInvoiceCode`: un 400 con texto → `projects.pre_invoice.pdf_render_failed` y `qcode-pdf responded 400.`, sin el texto.
- `ProjectsTenantLogoTests.ALogoThatCannotBeReadIsNoLogo`: bytes nulos → `null`; con bytes y `.png` → `logo.png`.

**Paso 7. La ruta (CA-1 a CA-5).** Pruebas en `ProjectPreInvoicePdfApiTests`, con todo real salvo el handler HTTP de `qcode-pdf`; se afirma sobre `data`:

- `TheMilestonePreInvoiceIsDownloaded`: `Fixed` con la opción activa y el anticipo marcado → 200, `application/pdf`, `Prefactura-1.pdf` y los bytes del borde; `Verde Esencial S.A.S.` con su NIT, `QCode S.A.S.`, cuenta `Bancolombia` `100-USD`, total `US$ 4.570.000,00`, que es el `total` de ese cobro en `GET …/billing`.
- `TheHoursPreInvoiceCarriesTheAdvance`: las horas grandes con el anticipo pagado, confirmadas → total `$ 3.819.533,33`, cuatro líneas.
- `WithoutAnAccountItIsDownloadedWithoutTheBlock`: `account` nulo y 200.
- `AVoidedOneSaysSoAndTheNextOneReplacesIt`: pedir cambios → «CON CAMBIOS»; generar → número 2, sin marca; anular el cobro → «ANULADA».
- `AChargeWithoutPreInvoiceIs404`: opción apagada, `projects.pre_invoice.not_found`; un cobro de otro proyecto, `projects.charge.not_found`.
- `WithoutThePermissionOrFromAnotherCompanyItIs403`.
- `AQCodePdfRejectionIs502`: `projects.pre_invoice.pdf_render_failed`, sin el cuerpo del servicio.

**Paso 8. Documentos.** `README.md` y las dos reglas. Se comprueba con `ProjectsLayerTests`, `CompositionRootTests`, `MultiReplicaInventoryTests` y
`.\scripts\test-feature.ps1 -DryRun`; el gate lo corre la sesión que cierra la rama.

| Criterio | Prueba principal | Pasos |
| --- | --- | --- |
| CA-1 | `AMilestoneIsOneLineWithTheAmountsOfTheCharge`, `TheAdvanceRowsMakeTheAccountsClose`, `TheMilestonePreInvoiceCompilesAndSaysItHasNoFiscalValue`, `TheMilestonePreInvoiceIsDownloaded` | 2, 3, 4, 7 |
| CA-2 | `TheAccountIsTheOneOfThePreInvoice`, `WithoutAnAccountTheBlockIsNotPrinted`, `WithoutAnAccountItIsDownloadedWithoutTheBlock` | 2, 4, 7 |
| CA-3 | `TheMilestonePreInvoiceCompilesAndSaysItHasNoFiscalValue` | 4 |
| CA-4 | `OnlyWhatIsNoLongerValidCarriesANotice`, `AVoidedPreInvoiceSaysSo`, `AVoidedOneSaysSoAndTheNextOneReplacesIt` | 2, 4, 7 |
| CA-5 | `ThePreInvoiceGoesToTheQuotationsPdfTargetWithItsKey` | 6 |

## 7. Atajos prohibidos

- Referenciar Quotations o Companies desde Projects, o reutilizar `quotation.typ`.
- Un `HttpClient` propio, o capturar errores de transporte en el gateway o el renderer.
- Recalcular en el mapper o en la plantilla el subtotal, el IVA o el total, o volver a restar el anticipo.
- Volver a repartir el anticipo entre las bases en vez de leer `AppliedHereTaxable` y `AppliedHereExempt`.
- Redondear a pesos un cobro que trae centavos.
- Mostrar la cuenta de los ajustes cuando la de la prefactura es nula.
- Mandar al servicio la tarifa, la persona, el comentario del cliente o el motivo de anular, aunque la plantilla no los imprima.
- `eval` en la plantilla, o armar marcado con datos.
- Copiar los rótulos de documento o el lector del logo.
- Responder `projects.charge.not_found` cuando lo que falta es la prefactura, o generar una al descargar.
- Dar valor por defecto a los campos nuevos de los facts para no tocar las pruebas.
- Llamar al `qcode-pdf` real desde una prueba, o dar por buena la plantilla porque compila sin mirarla.

Ningún atajo está aprobado en la tarjeta.

## 8. Lo que queda al criterio del implementador

- El diseño visual de la plantilla, mientras siga la estructura de `purchase-order.typ`, use Liberation Sans e imprima todo lo de §2.5.
- Los nombres privados y cómo el builder reparte las lecturas, mientras sean constantes y ninguna vaya por línea.
- Los textos en inglés de los errores, en el estilo de los vecinos.
- Los ayudantes de siembra de las pruebas.

**Comprobar contra el código antes de empezar** (este spec se escribió con el de la 658 a medias). Si algo cambió de nombre, manda el código; si cambió
de significado, se anota en el comentario de cierre:

- `ProjectCharge.LatestPreInvoice` es la de número mayor, y `FindAsync` la trae con `Include`.
- `ProjectPreInvoice` expone `Number`, `Status`, `BillingAccount` y `CreatedAt`.
- `preInvoice` del cobro en el DTO es esa misma prefactura.
- Los montos y la empresa salen igual en `ProjectChargeDetailComposer.ComposeAsync` después de la 658.
- De la 724, `ProjectAdvanceDto` trae `AppliedHereTaxable` y `AppliedHereExempt`.
- `ProjectsNotFound` y `ProjectsErrorCodes` no traen ya un código para «sin prefactura».

Risk: bajo. Es una lectura nueva, sin migración ni configuración. Lo único que toca lo existente es la tabla de rótulos, que Cotizaciones y Compras siguen
imprimiendo igual, con sus pruebas intactas.
