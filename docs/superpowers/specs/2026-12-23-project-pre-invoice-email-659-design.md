# 659 — Proyectos: enviar la prefactura por correo al cliente

- Tarjeta: 659, <https://trello.com/c/9wRwHkJ6>. Rebanada 12 de 21, tercera de cuatro tarjetas de backend. Depende de la 658. En paralelo va la 660 (PDF); después, la respuesta por el enlace público (662/663).
- Rama: `feature/project-pre-invoice-email-659`, desde la rama de la 658 (`df9be0816`, sólo su spec).
- Base: `docs/superpowers/specs/2026-12-23-project-pre-invoice-658-design.md`. Aquí se cita como «658 §n».

En las rutas de este documento, `P` es `src/Modules/Projects/Modules.Projects`, `T` es `tests/Modules/Projects/Modules.Projects`, `N` es
`src/Modules/Notifications/Modules.Notifications` y `Q` es `src/Modules/Quotations/Modules.Quotations`.

## 1. Qué y por qué

Mandar la prefactura al correo del cliente con el enlace para responderla.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa 14 (Prefactura)
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

Del recorrido: la prefactura «se genera, se envía por correo y se registra la respuesta. Muestra la cuenta del banco a la que se transfiere; sin cuenta no se puede enviar». Después (662/663), el cliente la lee, la acepta o pide cambios en una página pública, sin sesión.

Criterios de aceptación (copiados de la tarjeta; el número es para citarlos):

- (CA-1) El correo va en español, tuteando, con la nota, el total, la cuenta bancaria a la que se transfiere y el enlace.
- (CA-2) Sin cuenta bancaria no se envía: 422 `projects.pre_invoice.billing_account_required`.
- (CA-3) Si el correo falla, la prefactura no queda como enviada.
- (CA-4) Reenviar cierra el enlace anterior.
- (CA-5) El enlace usa el código compartido con cotizaciones; el token no aparece en rutas, logs ni auditoría.
- (CA-6) La nota y los nombres van escapados en el HTML.

Contrato aprobado por el owner (2026-12-22), bajo `/api/v1/tenants/{tenantId}/projects/{id}`, con `projects.billing.manage`:

- `POST …/charges/{chargeId}/pre-invoice/send` {`note`}: envía o reenvía. Llena `sentAt` y pasa a `Sent`.
- Errores: 422 `projects.pre_invoice.customer_email_required`; 422 `projects.pre_invoice.billing_account_required`; 422 `projects.pre_invoice.closed`; 502 `projects.pre_invoice.email_failed`. Más los comunes: 403, 404, 412 `concurrency.conflict` y 428 (`If-Match` = `version` del cobro).
- Lo que no cambia: los demás correos.

Fuera de esta rebanada: lo que pasa cuando el cliente abre el enlace. Mientras esa página no esté desplegada, el enlace no debe llevar a una página que no existe; lo resuelve §2.6. Su contrato ya está aprobado (`POST /api/v1/public/projects/{tenantSlug}/pre-invoice/lookup|accept|request-changes` {`token`, `comment`}) y este modelo no lo estorba (§2.4). Atajos aprobados por el owner: ninguno.

## 2. Diseño

### 2.1 Términos

- **Prefactura** (`PreInvoice`): resumen de un **Cobro** que el cliente acepta antes de facturar; sin valor fiscal. Evitar: proforma.
- **Enlace de la prefactura** (`ProjectPreInvoiceLink`): la dirección secreta del correo con que el cliente la responde. nuevo

`docs/glosario.md` no se edita en la rama. «Abierta» y «vigente» son las de 658 §2.1.

### 2.2 Lo verificado en el código

- `SendProjectQuotationHandler` guarda primero el estado y el hash del token, manda el correo con `CancellationToken.None` y, si el proveedor lo rechaza, deshace. Si el proceso muere en medio queda un enlace que abre y quizá sin correo, nunca al revés. Su reenvío fallido deja cerrados los dos enlaces, el viejo y el nuevo.
- Para que no haya dos envíos a la vez toma un lease en `quotations.document_send_leases`, de Cotizaciones. `Invoice` y `CoordinadoraShipment` resuelven lo mismo dentro del agregado: `SendingSince` e `IsBeingSent(now)`.
- El canal `InfobipEmailChannel` corta a los 30 s. El remitente es global (`Notifications:Infobip:SenderEmail`), no por empresa.
- `PublicLinkTokens` (`BuildingBlocks.Application`, tarjeta 657) ya genera el token y su hash. Proyectos la puede usar sin referencias nuevas.
- La URL de la cotización sale de `Notifications:AppBaseUrl`, que es obligatoria y siempre está puesta: no sirve para saber si la página de la prefactura existe. El repo enciende una salida pública con un booleano propio: `Quotations:PaymentProofs:PublicLinks`.
- Todo proyecto tiene `CustomerId`, también uno en blanco. `IProjectsCustomerLookup` no trae hoy el correo. Fusionar clientes ya reasigna esa referencia.
- Enviar la cotización no tiene límite de frecuencia propio, y un cobro no tiene fecha de vencimiento.

### 2.3 Piezas

| Pieza | Capa | Qué hace |
| --- | --- | --- |
| `ProjectPreInvoice` (crece) | `P.Domain` | `SentAt`, `SendId` y `SendingSince`. |
| `ProjectCharge` (crece) | `P.Domain` | `CanSendPreInvoice`; enviar, cerrar el envío, deshacerlo, y qué enlace está abierto. |
| `ProjectPreInvoiceLink` | `P.Domain` | El hash del token de un envío. Sin estado propio: abierto o cerrado lo dice el cobro. |
| `ProjectPreInvoiceSender` | `P.Application` | El orden: guardar, mandar, cerrar o deshacer. |
| `SendProjectPreInvoiceCommand`, validador y handler | `P.Application` | Permiso, nota, proyecto y delega. |
| `IProjectPreInvoiceEmail`, `IProjectPreInvoiceUrls`, `IProjectPreInvoiceLinkRepository` | `P.Application` (puertos) | El correo, la dirección de la página (o `null`) y dónde se guarda el enlace. |
| `ProjectPreInvoiceEmailSender`, `ProjectPreInvoiceUrls` | Bootstrapper | Adaptadores sobre Notifications, que Proyectos no ve. |
| `ClientEmailAttempt` | Bootstrapper | Lo que comparten los correos con enlace al cliente: intentar, y si falla loguear sólo el tipo de la excepción. |
| `ProjectPreInvoiceEmailTemplate`, `AccountLinks.ProjectPreInvoice` | `N.Application` | El texto y la dirección. |
| Una ruta | `P.Api` | Con `If-Match` del cobro. |
| Migración `AddProjectPreInvoiceSending` | `P.Infrastructure` | Tres columnas nulas y una tabla. |

### 2.4 El agregado y el enlace

```csharp
// P.Domain/ProjectPreInvoice.cs
public static readonly TimeSpan SendLease = TimeSpan.FromMinutes(2);   // más que los 30 s del proveedor y los guardados
public DateTimeOffset? SentAt { get; }
public Guid? SendId { get; }                 // el último envío; el enlace de ese envío lleva este mismo id
public DateTimeOffset? SendingSince { get; }
public bool IsBeingSent(DateTimeOffset now);

/// Lo que había antes de enviar, para deshacerlo.
public readonly record struct ProjectPreInvoiceSend(
    Guid Id, ProjectPreInvoiceStatus PreviousStatus, DateTimeOffset? PreviousSentAt, Guid? PreviousSendId);

// P.Domain/ProjectCharge.cs
public bool CanSendPreInvoice { get; }       // CanRespondPreInvoice y la última prefactura tiene cuenta
public void EnsurePreInvoiceSendable();      // projects.pre_invoice.closed, después .billing_account_required
public bool IsPreInvoiceBeingSent(DateTimeOffset now);
public bool IsPreInvoiceLinkOpen(Guid linkId);
public ProjectPreInvoiceSend SendPreInvoice(Guid sendId, DateTimeOffset now);
public bool FinishPreInvoiceSend(Guid sendId, DateTimeOffset now);
public bool UndoPreInvoiceSend(ProjectPreInvoiceSend send, DateTimeOffset now);

// P.Domain/ProjectPreInvoiceLink.cs
// Id (= SendId), TenantId, PreInvoiceId, TokenHash, CreatedAt
public static ProjectPreInvoiceLink Issue(Guid sendId, Guid tenantId, Guid preInvoiceId, byte[] tokenHash, DateTimeOffset now);
```

- **Enviar** pone `Sent`, `SentAt = now`, `SendId` y `SendingSince`, y sube la `Version`. Vale igual para el primer envío y para reenviar.
- **Cerrar el envío** (`Finish`) sólo limpia `SendingSince`. Devuelve `false` si `SendId` ya no es ése.
- **Deshacer** busca la prefactura por `SendId`, no «la última». Restaura `SentAt` y `SendId`; el estado, sólo si sigue `Sent`. Así una anulada mientras salía el correo sigue anulada, pero sin decir que se envió. Si la respondió `Client`, el correo sí llegó: se conserva todo y sólo se limpia `SendingSince`. Devuelve `false` si nadie tiene ese `SendId`.
- **Un enlace está abierto** si `CanRespondPreInvoice` y su id es el `SendId` de la última prefactura. No hay `revoked_at`: reenviar, responder, anular la prefactura o el cobro y facturar lo cierran sin tocar su fila. Es la misma idea de `ProjectApprovalLink`, que se cierra por la versión y no revocando en cada handler.
- **Un reenvío fallido deja vivo el enlace anterior,** porque al deshacer vuelve su `SendId`. Es lo que el cliente ya tiene en su correo.
- **Para la 662:** busca el enlace por empresa y hash y llega al cobro por `PreInvoiceId`. `IsPreInvoiceLinkOpen` separa «abierta» de «cerrada»; si la prefactura está `Accepted` con ese `SendId`, la puede mostrar en sólo lectura. No necesita columnas nuevas.

**Los métodos de la 658 con `Sent`.** `CanRespondPreInvoice` usa `IsOpen` y `CanVoidPreInvoice` usa `IsLive`: las dos cubren `Sent`. `CompletePreInvoiceAccount` sólo toca `Generated` sin cuenta, y eso sigue bien: una `Sent` siempre tiene cuenta, y una que volvió a `Generated` también. El índice único de la vigente también cubre `Sent`. Ninguna cambia; se fijan con prueba.

### 2.5 El orden del envío

`ProjectPreInvoiceSender.SendAsync(ProjectChargeReference reference, string? note, …)`:

1. `FindExpectedAsync`: 404 del cobro y 412 por versión.
2. `EnsurePreInvoiceSendable`: `closed` y, después, `billing_account_required`.
3. `IsPreInvoiceBeingSent(now)`: 412 `concurrency.conflict`. Es una pantalla ya refrescada mientras el primer correo sale; al terminar, la versión cambia.
4. El correo del cliente del proyecto: sin él, `customer_email_required`. También se leen el slug, el nombre y el formato numérico de la empresa.
5. `sendId`, el token (`PublicLinkTokens.NewToken()`) y la dirección. Con la página apagada no hay token ni fila de enlace.
6. **Guardado A:** `SendPreInvoice`, el enlace con `PublicLinkTokens.HashOf(token)` y la auditoría, en un solo `SaveChanges`. Dos envíos con la misma versión se separan aquí: el segundo recibe 412 antes de mandar nada.
7. **El correo,** con `CancellationToken.None`. El adaptador no lanza: `Sent` o `Failed`.
8. **Salió:** `FinishPreInvoiceSend` y guardar. Si este guardado falla, se registra y se responde igual: el correo salió y el envío ya está guardado; `SendingSince` vence solo.
9. **Falló:** `UndoPreInvoiceSend`, la auditoría de la falla y guardar; después, 502 `projects.pre_invoice.email_failed`.

Los guardados 8 y 9 van con `None` y comparten un método. Si chocan por concurrencia (alguien anuló o respondió mientras salía el correo), se suelta lo rastreado con `IProjectsUnitOfWork.DiscardPendingChanges()`, se relee el cobro y se repite, hasta tres intentos. Sin esto, CA-3 se rompe en silencio: el cambio que ganó dejaría puesto un `sentAt` de un correo que no salió. La auditoría de la falla se publica en cada intento, porque soltar lo rastreado también la descarta.

| Carrera | Qué pasa |
| --- | --- |
| Dos envíos con la misma versión | Uno guarda; el otro, 412 y sin correo. |
| Otro envío con la versión nueva mientras sale el primero | 412 por `IsPreInvoiceBeingSent`. |
| Anular (o anular el cobro) mientras sale | Anular gana. Si el correo salió, 200 con la prefactura `Voided`, y el enlace nace cerrado. Si falló, 502, y queda `Voided` con el `sentAt` que tenía. |
| Alguien del equipo responde mientras sale | Igual: la respuesta se conserva. |
| El proveedor tarda más de 30 s, aunque el correo pudo salir | Cuenta como falla. El enlace nuevo queda cerrado y vale el anterior, si había. |
| El proceso muere entre A y el correo | Queda `Sent` con un enlace que abre y quizá sin correo; a los 2 minutos se puede reenviar. Es la misma elección de la cotización. |
| La base cae justo al deshacer | 502 y queda `Sent`; se registra con `LogError` y se reenvía. |

El token vive sólo en memoria entre los pasos 5 y 7. No va a la base, al outbox, a la auditoría, a la respuesta ni a un log.

### 2.6 El enlace mientras no exista la página

Opción nueva `Projects:PreInvoices:PublicLinks`, `false` en `appsettings.json`, como `Quotations:PaymentProofs:PublicLinks`. La lee sólo el adaptador `ProjectPreInvoiceUrls`, que devuelve `null` si está apagada; el handler no conoce la configuración.

- **Apagada:** el correo sale igual, con todo menos el enlace, y dice: «Para aceptarla o pedir cambios, comunícate con {empresa}.» La respuesta la registra el equipo (658). No se emite token.
- **Encendida:** el correo lleva `{Notifications:AppBaseUrl}/prefactura/{slug}#token=…`. El token va en el fragmento, como en la cotización: no llega al servidor de la SPA.
- **Cómo se enciende:** cuando la 662 y la página de la 663 estén en producción, se agrega `Projects__PreInvoices__PublicLinks: "true"` a `k8s/prod-configMap.yaml`. Es un literal, no un token del pipeline ni un secreto. Las prefacturas enviadas antes no ganan enlace solas: se reenvían.

La ruta `/prefactura/{slug}` es de la SPA y queda escrita sólo en `AccountLinks`; la 663 la debe usar.

### 2.7 El correo

`ProjectPreInvoiceEmail` lleva `ToAddress`, `TenantName`, `Number`, `ProjectName`, `Concept`, `Total`, `Currency`, `NumberFormat`, `Account`, `Note` y `Uri? Url`. El adaptador escribe el total exacto del cobro, con el símbolo de la moneda y los separadores de la empresa: los decimales salen de `CurrencyInfo.DecimalsFor`, la misma regla del PDF (si el monto trae fracción, al menos dos). No usa `WhatsAppTemplateValues.Total` porque redondea a los decimales de la moneda y en `COP` se comería los centavos que el PDF sí muestra. Los montos son los del cobro.

Asunto: `{empresa} te envía la prefactura {número}`. Texto plano:

```
Hola,

{empresa} te envía la prefactura {número} del proyecto «{proyecto}» por {total}.

Concepto: {concepto}

{nota}

Cuenta para la transferencia:
Banco: {banco}
Número: {cuenta}
Moneda: {moneda}

Revísala y respóndela en este enlace:

{enlace}

El enlace es personal: no lo compartas.

La prefactura es un resumen del cobro y no tiene valor fiscal.
```

Sin nota, su párrafo no sale. Sin enlace, los párrafos de «Revísala» a «no lo compartas» se cambian por la frase de §2.6. El HTML dice lo mismo: todo lo que escribió una persona (nota, empresa, proyecto, concepto y cuenta) y la dirección pasan por `WebUtility.HtmlEncode`; la nota se escapa **primero** y sus saltos de línea se vuelven `<br>` **después**. La dirección va con `Uri.AbsoluteUri`. El asunto nunca lleva el enlace.

**A quién va:** al correo de la ficha del cliente del proyecto, leído al enviar, no una foto. `ProjectsCustomerFacts` suma `string? Email`, sin valor por defecto, y `DeliveryEmail` (`null` si está vacío o en blanco, como en la cotización). Un cliente desactivado también recibe: sigue debiendo lo cobrado.

### 2.8 Contrato

- Responde 200 con el `ProjectChargeDto`, releído. `preInvoice.sentAt` sale de `SentAt`; no viajan `SendId` ni `SendingSince`.
- Orden de errores: 428, 403, 422 `validation.failed`, 404 del proyecto, 404 del cobro, 412, `closed` (también sin ninguna prefactura), `billing_account_required`, 412 por envío en curso, `customer_email_required` y, ya guardado, 502.
- Un envío sube la versión del cobro dos veces; la pantalla usa la `version` de la respuesta. Un 502 también deja la versión subida: antes de reintentar se relee.
- Se puede enviar con el proyecto pausado y con la opción `preInvoiceEnabled` apagada, mientras la prefactura siga abierta, igual que responderla.

#### Desviaciones del contrato

- **D-1. 422 `validation.failed` en `note`.** Es opcional, hasta 500 caracteres medidos recortada y sin carácter nulo. Es texto libre y `CLAUDE.md` pide validador.
- **D-2. Acción nueva `SendPreInvoice`** en `allowedActions` del cobro, entre `GeneratePreInvoice` y `RespondPreInvoice`. Sirve para enviar y reenviar. Sin cuenta no se ofrece; que falte el correo del cliente lo dice el 422, porque el cobro no lo conoce.

### 2.9 Auditoría

Recurso `pre_invoice` (658 §2.10), sólo nombres de campos (`status`, `sentAt`): `projects.pre_invoice.sent` o `.resent` en el guardado A, con resultado `success`, y `.send_failed` con `failure` al deshacer. Ni la nota, ni el correo del cliente, ni la dirección viajan. No hay avisos ni eventos nuevos.

### 2.10 Migración `AddProjectPreInvoiceSending`

El `Up` sólo agrega; no borra, no altera ni corre SQL:

- `projects.project_pre_invoices`: `sent_at timestamptz`, `send_id uuid` y `sending_since timestamptz`, las tres nulas y sin valor por defecto. `send_id` no lleva FK: la relación con el enlace sería circular, y sin página pública no hay fila a la que apuntar.
- `projects.project_pre_invoice_links`: `id uuid` PK, `tenant_id uuid`, `pre_invoice_id uuid` (FK a `project_pre_invoices`, `ON DELETE CASCADE`), `token_hash bytea`, `created_at timestamptz`; todas obligatorias. Índices: `IX_project_pre_invoice_links_token_hash`, único, e `IX_project_pre_invoice_links_pre_invoice` (`pre_invoice_id`).

`ProjectsTenantDataPurger` suma la tabla, antes que las prefacturas. El `CASCADE` cubre al purgador de un pod que no la conoce.

**Convivencia.** Un pod de la 658 lee `Sent`, que ya declara, muestra `sentAt` nulo y puede responder, anular o facturar: escribe sólo las columnas que conoce y sube la misma `Version`. Un pod anterior a la 658 no ve prefacturas. La migración es aditiva y va aparte de la de la 658, aunque se desplieguen juntas: ninguna se edita ni se fusiona.

### 2.11 Decisiones tomadas

Decisión tomada: con la página pública apagada el correo sale sin enlace y dice que se comunique con la empresa; alternativa: no dejar enviar hasta que exista la página; se deshace con: poner `Projects:PreInvoices:PublicLinks` en `true` o rechazar en el sender si no hay dirección.
Decisión tomada: un reenvío fallido deja vivo el enlace anterior; alternativa: cerrar los dos, como la cotización; se deshace con: no restaurar `SendId` en `UndoPreInvoiceSend`.
Decisión tomada: el enlace no vence por fecha, se cierra al reenviar, responder, anular o facturar; alternativa: un plazo fijo; se deshace con: comparar `CreatedAt` en `IsPreInvoiceLinkOpen`.
Decisión tomada: un envío en curso responde 412 `concurrency.conflict`; alternativa: un 409 propio como `quotation.send.in_progress`; se deshace con: un código nuevo en el sender.
Decisión tomada: el reclamo del envío vive en la prefactura (`SendingSince`, dos minutos); alternativa: una tabla de leases en Proyectos; se deshace con: una tabla aditiva y dejar de leer la columna.
Decisión tomada: la nota es opcional y no se guarda, sólo va en el correo; alternativa: guardarla en la prefactura; se deshace con: una columna aditiva.
Decisión tomada: el correo va a la ficha del cliente al momento de enviar, también si está desactivado; alternativa: exigir que esté activo; se deshace con: mirar `IsActive` en el sender.
Decisión tomada: no hay límite de frecuencia propio, como en la cotización; alternativa: una espera mínima entre reenvíos; se deshace con: comparar `SentAt` en `EnsurePreInvoiceSendable`.
Decisión tomada: la página será `/prefactura/{slug}` en la misma SPA; alternativa: otra ruta que elija la 663; se deshace con: cambiar `AccountLinks.ProjectPreInvoice` antes de encender la opción.

### 2.12 Alternativas descartadas

- **Camino corto: mandar el correo y guardar después.** Si el guardado falla, el cliente tiene un token que nadie guardó.
- **Camino corto: copiar `SendProjectQuotationHandler` con su lease.** Copia el SQL de otro módulo y hereda que un reenvío fallido deje al cliente sin ningún enlace.
- **Camino corto: el enlace siempre, aunque la página no exista.** Es lo que la tarjeta prohíbe.
- **Guardar el hash en la prefactura, sin tabla.** Al reenviar se pierde el anterior, y la 662 respondería «no existe» donde debe decir «cerrada».
- **`revoked_at` en el enlace.** Es otro estado que mantener en cada camino que cierra la prefactura.
- **Encolar el correo en el outbox.** El contrato pide el 502 en la misma petición, y el token quedaría en la base.
- **Una transacción abierta mientras sale el correo.** Retiene la fila del cobro hasta 30 s.
- **Deducir la página de `Notifications:AppBaseUrl`.** Siempre está puesta.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| --- | --- |
| Orden guardar, mandar, deshacer | `Q.Application/SendProjectQuotation.cs` |
| Reclamo dentro del agregado | `BeginSend` e `IsBeingSent` en `src/Modules/Coordinadora/Modules.Coordinadora.Domain/CoordinadoraShipment.cs` |
| Enlace con hash y su mapeo | `Q.Domain/ProjectApprovalLink.cs` y `ConfigureProjectApprovalLink` en `Q.Infrastructure/Persistence/QuotationsDbContext.cs` |
| Escritor aparte que usa `FindExpectedAsync` | `P.Application/ProjectChargeDraftWrites.cs` |
| Soltar lo rastreado y reintentar | `src/Modules/Buyers/Modules.Buyers.Application/BuyerConcurrency.cs` y `DiscardPendingChanges` en `BuyersUnitOfWork.cs` |
| Puerto del correo y su adaptador | `Q.Application/IProjectQuotationEmail.cs` y `src/Bootstrapper/ProjectQuotationEmailSender.cs` |
| Puerto de la dirección y su adaptador | `Q.Application/IProjectApprovalUrls.cs` y `src/Bootstrapper/ProjectApprovalUrls.cs` |
| Monto con el formato de la empresa | `Money` en `src/Bootstrapper/ServiceContractsEmailSender.cs` |
| Plantilla y dirección | `N.Application/ProjectQuotationEmailTemplate.cs` y `AccountLinks.ProjectQuotationApproval` |
| Opción booleana de una salida pública | `PaymentProofs.PublicLinks` en `Q.Infrastructure/QuotationsOptions.cs` |
| Handler, validador y ruta con `If-Match` | `P.Application/ProjectChargeInvoicePayment.cs` y `VoidChargeAsync` en `P.Api/ProjectsEndpoints.cs` |
| Pruebas del envío | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/SendProjectQuotationApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el `Up` no borra ni pisa datos; TDD con evidencia; textos en español colombiano, tuteando; texto libre con validador; ningún status a mano en un handler; auditoría en la misma transacción; editar los `.cs` con la herramienta de edición.
- `.claude/rules/projects.md`: las `Can…` deciden y el composer nombra; todo cambio de una prefactura sube la `Version` del cobro, nunca por SQL; el dinero sólo con `projects.billing.manage`.
- `.claude/rules/quotations-pos-catalog.md`, «El enlace de aprobación»: sólo el SHA-256 en la base; el token en el fragmento, nunca en la query, un log, un evento ni la auditoría; lo que sigue al guardado va con `CancellationToken.None`.
- `.claude/rules/build-y-despliegue.md`: migración aditiva, generada con el factory de diseño; un argumento calculado en un log rompe el build (`CA1873`).
- `.claude/rules/sql-entre-modulos.md`: leída. `ProjectsCustomerLookup` usa LINQ sobre el modelo de Clientes, no columnas por nombre; no nace SQL entre módulos.
- `.claude/rules/pruebas-y-entorno-local.md`: lo que no toca base ni HTTP va en unitarias; la integración, filtrada por nombre.
- `.claude/rules/infra-valkey-sesiones.md`: leída; nada que aplicar, no hay limitador, cola ni caché nuevos.
- `.claude/rules/companies.md`: `ProjectsUnitOfWork` conserva sus candados; aquí no nace otra referencia a una empresa.
- `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs`: no se modifica. Proyectos no referencia Notifications ni Cotizaciones.

## 5. Archivos

**`P.Domain`**

- `ProjectPreInvoice.cs`: los tres campos, el reclamo y `ProjectPreInvoiceSend`; el comentario de `Sent` deja de decir que nada lo escribe.
- `ProjectCharge.cs`: `CanSendPreInvoice` y las operaciones de §2.4.
- `ProjectPreInvoiceLink.cs` (nuevo): el enlace.
- `ProjectsErrorCodes.cs`: `projects.pre_invoice.customer_email_required`, `.billing_account_required` y `.email_failed`.

**`P.Application`**

- `ProjectPreInvoiceSending.cs` (nuevo): el comando, el cuerpo, el validador, el handler, `ProjectPreInvoiceSender` y los puertos del correo y de la dirección.
- `ProjectsPorts.cs`: `Email` y `DeliveryEmail` en `ProjectsCustomerFacts`, `IProjectPreInvoiceLinkRepository` (sólo `Add`) y `DiscardPendingChanges`.
- `ProjectChargeComposer.cs`: `sentAt` y la acción. `ProjectBillingDtos.cs`: el comentario de `sentAt`.
- `ProjectsAuditActions.cs`: las tres acciones.

**`P.Infrastructure`**

- `Persistence/ProjectPreInvoiceLinkRepository.cs` (nuevo).
- `Persistence/ProjectsDbContext.cs`: las columnas, los `Ignore` y la tabla. `Persistence/ProjectsUnitOfWork.cs`: `DiscardPendingChanges`. `Persistence/ProjectsTenantDataPurger.cs`: la tabla.
- `ProjectsPreInvoiceOptions.cs` (nuevo): la sección `Projects:PreInvoices`. `ProjectsInfrastructureExtensions.cs`: el enlace de la opción y el repositorio.
- `Persistence/Migrations/<fecha>_AddProjectPreInvoiceSending.cs` (nuevo, con Designer) y `ProjectsDbContextModelSnapshot.cs`.

**`N.Application`**

- `ProjectPreInvoiceEmailTemplate.cs` (nuevo): asunto, texto y HTML.
- `AccountLinks.cs`: `ProjectPreInvoice`; las dos páginas públicas comparten un método privado que arma `{base}/{página}/{slug}#token=…`.

**`P.Api`, `src/Api` y Bootstrapper**

- `ProjectsEndpoints.cs`: la ruta.
- `src/Api/appsettings.json` y `appsettings.example.json`: `Projects:PreInvoices:PublicLinks` en `false`.
- `src/Bootstrapper/ClientEmailAttempt.cs` (nuevo). `ProjectQuotationEmailSender.cs`: lo usa, sin cambiar qué manda ni qué devuelve.
- `src/Bootstrapper/ProjectPreInvoiceEmailSender.cs` y `ProjectPreInvoiceUrls.cs` (nuevos). `ProjectsCustomerLookup.cs`: proyecta el correo.
- `src/Bootstrapper/Registration/ProjectsRegistration.cs`: handler, sender y los dos adaptadores.

**Pruebas**

- `T.UnitTests/ProjectPreInvoiceSendingTests.cs`, `SendProjectPreInvoiceValidatorTests.cs` y `SendProjectPreInvoiceHandlerTests.cs` (nuevos). `ProjectsTestDoubles.cs`: los dobles del correo, de la dirección y del repositorio de enlaces, y `DiscardPendingChanges`.
- `T.IntegrationTests/SendProjectPreInvoiceApiTests.cs` y `ProjectPreInvoiceLinkPersistenceTests.cs` (nuevos). `ProjectsMigrationTests.cs` y `ProjectsTenantDataPurgerTests.cs`: casos nuevos. `ProjectPreInvoicesApiTests.cs`: las listas de acciones de la 658 ganan `SendPreInvoice`.
- `tests/Modules/Notifications/Modules.Notifications.UnitTests/ProjectPreInvoiceEmailTemplateTests.cs` (nuevo).
- `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectPreInvoiceEmailSenderTests.cs` y `ProjectPreInvoiceUrlsTests.cs` (nuevos).
- `tests/Shared/RecordingEmailChannel.cs` y `CapturingLoggerProvider.cs`: salen de `EmailTestDoubles.cs` de Cotizaciones y se enlazan en los dos `.csproj` de integración. No se copian.
- Los `new ProjectsCustomerFacts(` de las pruebas pasan el correo.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: `note`.

**Documentos**

- `README.md`: el envío en la sección «Prefactura» de la 658 y la fila de `Projects:PreInvoices:PublicLinks` en la tabla de configuración, con cómo se enciende.
- `.claude/rules/projects.md`: una regla con lo que no se ve en el código: el enlace se cierra por `SendId`, el orden del envío, el reintento al deshacer y la opción de la página.
- `docs/estado.md`, su registro y `docs/glosario.md` no se tocan en la rama.

## 6. Pasos

Cada paso es un commit y empieza por la prueba en rojo. Si el rojo es de compilación, basta la salida del build. **Antes del paso 1** el código de la 658 tiene que estar en la rama; se comprueba lo de esta lista y, si algo no coincide, gana el código:

- Existen `LatestPreInvoice`, `CanRespondPreInvoice`, `CanVoidPreInvoice` e `IsOpen`, con las reglas de 658 §2.4, y las prefacturas se cargan en `FindAsync` y `ListByProjectAsync`.
- `CompletePreInvoiceAccount` y `ListMissingPreInvoiceAccountAsync` miran sólo `Generated`.
- `FindExpectedAsync` sigue siendo `internal static` en `ProjectChargeWriter`.
- El DTO manda `sentAt: null` desde el composer; ahí se cambia.
- La clave única de una prefactura vigente sigue llamándose `IX_project_pre_invoices_live_charge` y su filtro cubre `Sent`.
- Los ayudantes de siembra de `ProjectPreInvoicesApiTests` para activar la opción y marcar el anticipo.

### Bloque 1 — Lo que se envía y lo que se guarda

**Paso 1. Enviar en el agregado (CA-2, CA-3, CA-4).** Pruebas en `ProjectPreInvoiceSendingTests`, sobre un cobro confirmado con la prefactura 7 `Generated` y la cuenta `("Bancolombia", "100", "COP")`:

- `SendingMarksItAsSent`: `Sent`, `SentAt` la hora dada, la versión sube uno, y su enlace está abierto.
- `WithoutAnAccountItIsNotSent`: `projects.pre_invoice.billing_account_required`, `CanSendPreInvoice` en `false` y nada cambia.
- `OnlyAnOpenOneIsSent`: sin prefactura, `Accepted`, `ChangesRequested`, `Voided` y con el cobro facturado → `projects.pre_invoice.closed`.
- `ResendingClosesThePreviousLink`: con los envíos A y B, abierto sólo B, y `SentAt` es la del segundo.
- `AFailedFirstSendGoesBackToGenerated`: `Generated`, `SentAt` nulo y el enlace cerrado.
- `AFailedResendKeepsThePreviousOne`: `Sent`, `SentAt` del primero, abierto A y cerrado B.
- `UndoingRespectsWhatHappenedMeanwhile`: anulada, sigue `Voided` con `SentAt` nulo; aceptada por `Member`, sigue `Accepted` con `SentAt` nulo; aceptada por `Client`, conserva `SentAt`. Un envío que ya no es el último devuelve `false` y no cambia la versión.
- `TheClaimLastsTwoMinutesOrUntilItFinishes`: a 1:59, en curso; a 2:00, no; después de `FinishPreInvoiceSend`, tampoco, y sigue `Sent`.
- `ASentOneIsAnsweredAndVoidedLikeBefore`: responder, anular la prefactura y anular el cobro funcionan desde `Sent` y cierran el enlace.

**Paso 2. Migración y persistencia (CA-5).** Pruebas:

- `ProjectsMigrationTests.ThePreInvoiceSendingUpOnlyAdds`: tres `AddColumnOperation` nulas sobre `project_pre_invoices`, un `CreateTableOperation` y sólo `CreateIndexOperation` además.
- `ProjectPreInvoiceLinkPersistenceTests.TheSendSurvivesTheRoundTrip`: las dos lecturas del repositorio traen `SentAt` y el enlace abierto; la fila guarda los 32 bytes del SHA-256 de `IssuedPublicLinkToken.Token` (`IssuedPublicLinkToken.TokenSha256`).
- `….ASecondSendOfTheSameVersionIsAConcurrencyConflict`: dos scopes; el segundo guardado da `RequestConcurrencyException` y queda un solo enlace.
- `ProjectsTenantDataPurgerTests`: la siembra suma un enlace.

**Paso 3. El intento de correo compartido.** Refactor sin cambio de comportamiento: `ClientEmailAttempt` sale de `ProjectQuotationEmailSender`. `ProjectQuotationEmailSenderTests` queda en verde sin tocar sus aserciones, antes y después.

**Paso 4. El correo y la dirección (CA-1, CA-5, CA-6).** Pruebas:

- `ProjectPreInvoiceEmailTemplateTests.TheEmailCarriesTheNoteTheTotalTheAccountAndTheLink`: asunto `"Acme te envía la prefactura 7"`; el texto trae `"por US$ 4.570.000,00"`, `"Concepto: Anticipo"`, la nota `"Gracias por tu confianza"`, `"Banco: Bancolombia"`, `"Número: 100-USD"`, `"Moneda: USD"`, `"Revísala y respóndela en este enlace:"` y `https://app.example.com/prefactura/acme#token=abc_DEF-123`. El asunto no trae el token, y no hay voseo (la misma lista de la plantilla de cotización).
- `….WithoutAPageItSaysWhomToContact`: `"Para aceptarla o pedir cambios, comunícate con Acme."`, sin `href`, `http` ni `"en este enlace"`.
- `….WithoutANoteItsParagraphIsMissing`.
- `….WhatPeopleWriteIsEscaped`: nota `"<script>x</script>\nLínea 2"`, empresa `"Verde & <Cia>"`, proyecto `"Portal <b>"`, concepto y banco con `<i>`: el HTML trae `&lt;script&gt;x&lt;/script&gt;<br>` y `Verde &amp; &lt;Cia&gt;`, y ninguna etiqueta de las escritas.
- `….TheLinkIsBuiltEscapedFromTheAppBaseUrl`: `AccountLinks.ProjectPreInvoice("http://localhost:3002/", "a/b", "a+b")` es `"http://localhost:3002/prefactura/a%2Fb#token=a%2Bb"`.
- `ProjectPreInvoiceUrlsTests.WithoutThePageThereIsNoLink`: apagada, `null`; encendida, la dirección sobre `AppBaseUrl`.
- `ProjectPreInvoiceEmailSenderTests`: `ASuccessfulSendIsSentWithTheRenderedMessage` (4570000 en `USD` sale `US$ 4.570.000,00`) y `AChannelFailureIsFailedAndLogsOnlyTheExceptionType`, sin dirección, token, enlace ni nota en el log.

### Bloque 2 — La ruta y los documentos

**Paso 5. El caso de uso (CA-2, CA-3).** Pruebas:

- `SendProjectPreInvoiceValidatorTests`: sin nota o en blanco pasa; 500 caracteres con espacios alrededor pasa; 501 o un carácter nulo, `note`.
- `SendProjectPreInvoiceHandlerTests.TheErrorsComeInTheOrderOfTheContract`: el orden de §2.8, sin correo ni guardado en ninguno.
- `….ACustomerWithoutEmailIsNotSent`: `null` y `"   "` → `projects.pre_invoice.customer_email_required`.
- `….AnAcceptedEmailIsNotReportedAsFailedWhenClosingTheSendFails`: el segundo guardado lanza y la respuesta sale igual, `Sent`.

**Paso 6. La ruta (CA-1, CA-2, CA-3, CA-4).** Pruebas en `SendProjectPreInvoiceApiTests`, con `SetUpApprovedWithBillingAsync` en `Fixed`, la opción activa, el anticipo marcado, `RecordingEmailChannel` y la página encendida salvo donde se diga. El cliente es `compras@verde.co`:

- `SendingEmailsTheCustomer`: 200, `Sent`, `sentAt` no nulo, versión +2 y acciones `["Void", "SendPreInvoice", "RespondPreInvoice", "VoidPreInvoice"]`. Un correo a `compras@verde.co` con `"US$ 4.570.000,00"`, `"100-USD"`, la nota y `/prefactura/projects-api-tests#token=`. El único enlace guarda el SHA-256 de ese token. Auditoría `projects.pre_invoice.sent`. `GET …/billing` trae el mismo `sentAt`.
- `ResendingChangesTheLinkAndClosesTheOldOne`: dos correos con tokens distintos y auditoría `.resent`. Leído el cobro por el repositorio, sólo el enlace del segundo token está abierto.
- `WithoutThePublicPageTheEmailHasNoLink`: con la configuración por defecto, 200, sin `#token=` y sin filas de enlace.
- `WithoutAnAccountItIsNotSent`: `billing_account_required`, sin intento de correo y sin `SendPreInvoice` en las acciones; al elegir la cuenta en los ajustes, el envío sale.
- `ARejectedEmailLeavesItAsItWas`: 502 `projects.pre_invoice.email_failed`; `GET` da `Generated` y `sentAt` nulo; el enlace del intento está cerrado; auditoría `.send_failed`; releída la versión, reintentar da 200.
- `ARejectedResendKeepsThePreviousLink`: 502; `Sent` con el `sentAt` del primero, y el primer enlace sigue abierto.
- `TwoSendsAtOnceSendOneEmail`: con el canal retenido, otro envío con la versión vieja y con la nueva es 412 `concurrency.conflict`; al soltarlo hay un solo correo.
- `VoidingWhileARejectedEmailIsOutLeavesNoSentDate`: con el canal retenido se anula la prefactura; el correo falla → 502 y queda `Voided` con `sentAt` nulo. Es la prueba del reintento de §2.5.
- `VoidingWhileTheEmailGoesOutWins`: el correo sale → 200 con `Voided` y el enlace cerrado.
- `ABlankProjectWritesToItsOwnCustomer`: un proyecto en blanco con un cobro por horas confirmado escribe al correo de su cliente.
- `TheVersionOfTheChargeIsRequired` (428 y 412), `WithoutThePermissionOrFromAnotherCompanyItIs403` y un cobro de otro proyecto, 404 `projects.charge.not_found`.
- En `ProjectPreInvoicesApiTests`, las listas de acciones de una prefactura `Generated` con cuenta ganan `SendPreInvoice`; sin cuenta quedan igual.

**Paso 7. El token no se filtra (CA-5).** `SendProjectPreInvoiceApiTests.TheTokenIsNowhereButInTheEmail`, calco de la de cotizaciones: host propio con el log en `Trace`, un envío aceptado y uno rechazado. Ninguno de los dos tokens está en los logs, la respuesta, `platform.outbox_messages`, `audit.entries`, `platform.request_failures`, ni las filas del cobro, la prefactura y el enlace. La nota tampoco está en la auditoría ni en los logs. Nace en verde si los pasos anteriores están bien; para ver que protege, se agrega el token a un log, se mira en rojo y se deshace.

**Paso 8. Documentos.** `README.md` y la regla. Se comprueba con `ProjectsLayerTests`, `ValidationErrorKeyTests`, `MultiReplicaInventoryTests` y `.\scripts\test-feature.ps1 -DryRun`; el gate lo corre la sesión que cierra la rama. Una vez, al final del bloque, corren completas `SendProjectPreInvoiceApiTests`, `ProjectPreInvoicesApiTests` y `SendProjectQuotationApiTests` (por los dobles que se movieron y el refactor del paso 3).

| Criterio | Prueba principal | Pasos |
| --- | --- | --- |
| CA-1 | `TheEmailCarriesTheNoteTheTotalTheAccountAndTheLink`, `SendingEmailsTheCustomer` | 4, 6 |
| CA-2 | `WithoutAnAccountItIsNotSent` (agregado y API) | 1, 6 |
| CA-3 | `ARejectedEmailLeavesItAsItWas`, `VoidingWhileARejectedEmailIsOutLeavesNoSentDate` | 1, 6 |
| CA-4 | `ResendingClosesThePreviousLink`, `ResendingChangesTheLinkAndClosesTheOldOne` | 1, 6 |
| CA-5 | `TheTokenIsNowhereButInTheEmail`, `AChannelFailureIsFailedAndLogsOnlyTheExceptionType` | 2, 4, 7 |
| CA-6 | `WhatPeopleWriteIsEscaped` | 4 |

## 7. Atajos prohibidos

- Mandar el correo antes de guardar el hash, o con el `CancellationToken` de la petición.
- Responder el 502 sin deshacer, o rendirse al primer choque de versión y dejar `Sent`.
- Escribir la prefactura por SQL o `ExecuteUpdate`, sin subir la `Version` del cobro.
- Copiar `PublicLinkTokens`, el SQL de `DocumentSendLeases`, el `try/catch` del adaptador de la cotización o sus dobles de prueba.
- Referenciar Notifications o Cotizaciones desde Proyectos.
- Preguntar por la configuración de la página en el handler, o fijar en código una URL o un remitente.
- Emitir un token cuando el correo no lleva enlace.
- Poner el token en la query, en un log, en la auditoría o en la respuesta; o loguear la excepción del proveedor completa.
- Armar el HTML sin escapar, o volver `<br>` los saltos de línea antes de escapar.
- Decidir en el composer o en el handler si se puede enviar, en vez de en `CanSendPreInvoice`.
- Dar valor por defecto a `Email` en `ProjectsCustomerFacts`.
- Comprobar la cuenta o el correo del cliente después del guardado A: esos 422 no dejan rastro.
- Crear las rutas públicas (662), tocar el PDF (660) o editar la migración de la 658.
- Probar las carreras o el deshacer con dobles de la base: van contra Postgres.

Ningún atajo está aprobado en la tarjeta.

## 8. Lo que queda al criterio del implementador

- Los nombres de variables y ayudantes privados, y cómo comparten código cerrar y deshacer el envío, mientras relean y repitan igual.
- La firma de `ClientEmailAttempt`, mientras registre sólo la clase de correo y el tipo de la excepción.
- El marcado HTML del correo, mientras diga lo mismo que el texto plano.
- Los textos en inglés de los errores de dominio y en español de las validaciones, en el estilo de los vecinos y tuteando.
- Los ayudantes de siembra, y si `SendProjectPreInvoiceApiTests` se parte en dos archivos.

Risk: medio. Manda correos a clientes reales y cambia el estado de un cobro. Lo mitiga que sólo se envía a pedido de una persona, que el estado se guarda antes y se deshace si falla, y que el enlace nace apagado.
