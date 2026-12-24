# 662 — Prefactura: respuesta del cliente por el enlace público

- Tarjeta: 662, <https://trello.com/c/RPmMSQ0H>. Rebanada 13 de 21. Habilita la página pública (663, `qep-frontend`, <https://trello.com/c/AyZHqc63>).
- Rama: `feature/project-billing-lot-662`, desde `develop` `b97d86ca9`, encima de la 725.
- Base: `2026-12-23-project-pre-invoice-658-design.md`, `-email-659-` y `-pdf-660-`. Se citan como «658 §n».

En las rutas de este documento, `P` es `src/Modules/Projects/Modules.Projects`, `T` es `tests/Modules/Projects/Modules.Projects` y `Q` es
`src/Modules/Quotations/Modules.Quotations`.

## 1. Qué y por qué

El cliente acepta la prefactura o pide cambios desde el enlace del correo, sin tener cuenta.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL. La página pública no tiene mesa propia: muestra el mismo documento de la mesa 14 (Prefactura).
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

Pedido del owner (copia literal): «agrupa todas las tarjetas que puedas trabajar en esta sesion y así correr un solo gate»

Criterios de aceptación (copiados de la tarjeta; el número es para citarlos):

- (CA-1) La respuesta queda con `respondedBy` = `Client` y se ve en el cobro.
- (CA-2) Un enlace reemplazado por un reenvío, uno de otra empresa y uno inventado dan el mismo 404.
- (CA-3) Responder dos veces, o a una prefactura anulada, da 409.
- (CA-4) La consulta pública devuelve la cuenta bancaria, y no devuelve costos, tarifas internas ni datos de otros cobros.
- (CA-5) Pasar el límite por IP da 429.
- (CA-6) El token no aparece en logs ni en la auditoría.

Contrato aprobado por el owner (2026-12-22), bajo `/api/v1/public/projects/{tenantSlug}/pre-invoice`, sin sesión y con límite por IP:

- `POST …/lookup` {`token`}, `POST …/accept` {`token`} y `POST …/request-changes` {`token`, `comment`}.
- `lookup` trae la cuenta bancaria de la empresa a la que se transfiere.
- Errores: 404 `projects.pre_invoice.not_found`; 409 `projects.pre_invoice.closed`; 422 `validation.failed` en `comment`; 429.
- El token va en el cuerpo, nunca en la ruta.
- Lo que no cambia: la respuesta a mano de la rebanada 12.

Fuera de esta rebanada: pagar desde el enlace. Atajos aprobados por el owner: ninguno.

## 2. Diseño

### 2.1 Términos

- **Prefactura** (`PreInvoice`): resumen de un **Cobro** que el cliente acepta antes de facturar; sin valor fiscal. _Evitar:_ proforma. nuevo

«Abierta» y «vigente» son las de 658 §2.1; «enlace» es `ProjectPreInvoiceLink`, de la 659.

**Depende de:** la 725 (`ProjectChargeDetailDto` gana dos campos y su composer pide `ITenantClock`). El cuerpo público se arma campo por campo, así que ni esos campos ni los que sumen la 664 y las siguientes salen a la página.

### 2.2 Lo verificado en el código

- El enlace guarda sólo su id (el del envío), la empresa, la prefactura y el SHA-256 del token. Que esté abierto lo dice `ProjectCharge.IsPreInvoiceLinkOpen(linkId)`: el cobro admite respuesta y ese envío es el último.
- Reenviar cambia `SendId`; responder, anular y facturar no lo tocan. Un reenvío fallido devuelve el `SendId` anterior. Si el cliente responde mientras el correo «falla», `UndoSend` conserva su respuesta. Con eso `SendId` alcanza para separar un enlace reemplazado de uno cerrado.
- `RespondPreInvoice(…, ProjectPreInvoiceResponder.Client, …)` existe y nadie lo llama con `Client`. Con el cobro cerrado lanza 422 `projects.pre_invoice.closed`; el contrato público pide 409 con el mismo código, que es `ResourceConflictException`.
- `ProjectsNotFound.PreInvoice(chargeId)` lleva el id del cobro en el mensaje: no sirve para un 404 que tiene que ser idéntico.
- El patrón público es el de la cotización de proyecto: `PublicProjectQuotationEndpoints`, `ProjectPublicResolver` y `PublicProjectApprovals`. El prefijo `/api/v1/public/projects/` ya tiene `no-store`, `Retry-After` en el 429 y la excepción de `platform.request_failures` (`PublicPagePaths`), y conserva la defensa CSRF: la página manda `X-Qep-Client`.
- `ProjectPublicResolver` y `SupportPublicResolver` repiten las mismas líneas: slug, empresa activa y módulo prendido. Proyectos no puede referenciar Cotizaciones; las tres pueden usar Tenancy.
- `ProjectPreInvoicePdfMapper` decide qué filas y qué totales lleva el documento, pero los devuelve ya formateados como texto.
- El despachador no registra comandos. No hay registro de cuerpos HTTP. La API guarda en `platform.request_failures` la ruta, el código y la excepción de un 409 o 422 anónimo; ni la ruta ni esas excepciones llevan el token.

### 2.3 Piezas

| Pieza | Capa | Qué hace |
| --- | --- | --- |
| `ProjectPreInvoiceLinkState` y `ProjectCharge.PreInvoiceLinkStateOf` | `P.Domain` | En qué está el enlace de un envío. Es la única regla de 404 y 409. |
| `PublicTenantResolver` | `Modules.Tenancy.Application` | Del slug a la empresa que se atiende, o `null`. Sale de los dos resolvers que ya lo repiten. |
| `PublicProjectPreInvoices` | `P.Application` | Resuelve el token, responde y arma la página. |
| `LookupPublicProjectPreInvoiceQuery`, `AcceptPublicProjectPreInvoiceCommand`, `RequestPublicProjectPreInvoiceChangesCommand` y sus handlers | `P.Application` | Un caso de uso por ruta. |
| `ProjectPreInvoiceFigures` | `P.Application` | Filas y totales del documento, en números. La usan el PDF y la página. |
| `ProjectPreInvoiceDocumentReader` | `P.Application` | Lo que se junta para el documento. Sale de `ProjectPreInvoiceDocumentBuilder`; el PDF le suma el logo. |
| `PublicProjectPreInvoiceMapper` y sus DTO | `P.Application` | El cuerpo público, campo por campo. |
| `IProjectsPublicLogo` | `P.Application` (puerto), adaptador `ProjectsPublicLogo` en Bootstrapper | La URL pública del logo, sobre `TenantPublicLogo`. |
| `PublicProjectPreInvoiceEndpoints` | `P.Api` | Tres rutas anónimas. |
| Dos políticas del limitador | `src/Api` | Por IP del visitante. |

### 2.4 Reemplazado, abierto, respondido o cerrado

```csharp
// P.Domain/ProjectPreInvoiceLink.cs
public enum ProjectPreInvoiceLinkState { Replaced, Open, Answered, Closed }

// P.Domain/ProjectCharge.cs
public ProjectPreInvoiceLinkState PreInvoiceLinkStateOf(Guid linkId);
```

Se decide en este orden:

| Estado | Cuándo | `lookup` | `accept` y `request-changes` |
| --- | --- | --- | --- |
| `Replaced` | Ninguna prefactura del cobro tiene ese `SendId`: hubo un reenvío, o su correo no salió | 404 | 404 |
| `Open` | `IsPreInvoiceLinkOpen(linkId)` | 200 `Open` | 200 |
| `Answered` | Es la última prefactura, está `Accepted` o `ChangesRequested`, `RespondedBy` es `Client` y el cobro no está `Voided` | 200, sólo lectura | 409 |
| `Closed` | Lo demás: anulada, respondida por alguien del equipo, cobro anulado o facturado sin respuesta del cliente, o ya hay una prefactura más nueva | 409 | 409 |

Así se resuelve la tensión entre CA-2 y CA-3. **La fila del enlace siempre se encuentra por su hash; lo que separa los dos errores es si su envío sigue siendo el último de su prefactura.** Un enlace reemplazado responde como si no existiera, porque el cliente ya tiene otro en el correo. El vigente dice «cerrado», porque quien lo abre llegó al sitio correcto y tarde.

- Una prefactura anulada y otra generada después no «reemplazan» el enlace: el de la primera sigue siendo el último envío de esa prefactura, y da 409. Es lo que pide CA-3.
- Mientras sale un reenvío, el enlace anterior da 404; si el correo falla, vuelve a abrir. Es la elección de la 659.
- `Answered` sigue valiendo con el cobro facturado o pagado: el cliente vuelve al correo a buscar la cuenta para transferir.

### 2.5 El 404 uniforme

`PublicProjectPreInvoices.FindAsync(slug, token)`:

1. `PublicTenantResolver.FindServedAsync(slug, TenantModuleKeys.Projects)`: `null` si el slug no es válido o no existe, la empresa no está `Active` o no tiene Proyectos.
2. `PublicLinkTokens.IsWellFormed(token)`. Un token ausente o mal formado es 404, no 422.
3. El enlace por empresa y `PublicLinkTokens.HashOf(token)`. El token nunca se compara en memoria, y el de otra empresa no aparece.
4. El cobro por empresa y prefactura, con seguimiento y con sus prefacturas, y su proyecto.
5. `PreInvoiceLinkStateOf(link.Id)`: `Replaced`.

Cualquier falla sale por un solo método, `NotFound()`: `projects.pre_invoice.not_found`, con un mensaje fijo, sin ids. El cuerpo es idéntico salvo `traceId` e `instance`. La regla «403, nunca 404» es de las rutas con sesión; aquí no hay a quién negarle permiso y el contrato pide 404.

El estado sale de una sola lectura del cobro y la fila del enlace no cambia nunca, así que no hace falta la relectura de `FindSettledAsync`.

`PublicTenantResolver` devuelve `ServedPublicTenant(Guid TenantId, string Slug, string Name)?` y falla cerrado si la empresa no tiene fila de módulos. `ProjectPublicResolver` y `SupportPublicResolver` lo usan y conservan su 404, sus firmas y su comentario.

### 2.6 Responder

Los handlers no leen el contexto de ejecución ni la sesión.

1. `FindAsync`: 404.
2. El estado no es `Open`: 409 `projects.pre_invoice.closed`, `ResourceConflictException` con mensaje fijo. No dice por qué.
3. En `request-changes`, el validador: 422 en `comment`. Es obligatorio, hasta 500 caracteres medido recortado y sin carácter nulo. Va después del estado, como en la cotización: no se marca un campo de algo que ya cerró.
4. `charge.RespondPreInvoice(answer, comment, ProjectPreInvoiceResponder.Client, now)`, que sube la `Version` del cobro.
5. `PublishSystem(tenant, projects.pre_invoice.responded, pre_invoice, id, …)` en el mismo `SaveChanges`, con los mismos nombres de campos que la respuesta a mano. El actor es el sistema, como al aprobar una cotización por el enlace. Quién respondió queda en `respondedBy`.
6. Responde 200 con el mismo cuerpo de `lookup`, ya en `Accepted` o `ChangesRequested`.

**Concurrencia.** El cliente no manda versión; lo separa la `Version` del cobro. Si el guardado choca (`RequestConcurrencyException`), se suelta lo rastreado con `DiscardPendingChanges()`, se vuelve al paso 1 y se decide otra vez:

| Carrera | Qué pasa |
| --- | --- |
| Dos respuestas a la vez por el mismo enlace | Una queda; la otra relee `Answered` y es 409. |
| El equipo responde, anula o factura a la vez | Gana una. Si pierde el cliente, 409; si pierde el equipo, su 412 de siempre. |
| Un reenvío a la vez | Si gana el reenvío, el cliente ve 404. |
| El correo todavía está cerrando su envío (659 §2.5) | La prefactura sigue abierta: se repite y la respuesta entra. |

Se repite hasta tres veces, como `ProjectPreInvoiceSender`. Si las tres chocan con la prefactura todavía abierta, sale el 412 `concurrency.conflict` (D-3).

### 2.7 El contrato

`POST /api/v1/public/projects/{tenantSlug}/pre-invoice/…`. Cabecera `X-Qep-Client: web`, cuerpo de hasta 16 KB, `Cache-Control: no-store` en toda respuesta.

| Ruta | Cuerpo | Límite por IP | Responde |
| --- | --- | --- | --- |
| `lookup` | `{ token }` | 30 por minuto | 200 |
| `accept` | `{ token }` | 10 por minuto, junto con `request-changes` | 200, el cuerpo de `lookup` |
| `request-changes` | `{ token, comment }` | el mismo cupo de `accept` | 200, el cuerpo de `lookup` |

Orden de errores: 429, 403 sin `X-Qep-Client`, 400 o 413 del cuerpo, 404, 409, 422 `validation.failed` en `comment`, 412.

```jsonc
{
  "tenantName": "Acme",
  "logoUrl": null,                       // URL pública, o null sin logo publicado
  "state": "Open",                       // Open | Accepted | ChangesRequested
  "preInvoice": {
    "number": 7,
    "issuedOn": "2026-12-23",            // el día en que se generó, en la zona de la empresa
    "issuer":   { "name": "QCode S.A.S.", "identification": "NIT 901.000.000-2" },   // identification: null si no tiene
    "customer": { "name": "Verde Esencial S.A.S.", "identification": "NIT 900.123.456-1" },
    "projectName": "Tienda en línea",
    "concept": "Anticipo",
    "periodFrom": null, "periodTo": null,   // yyyy-MM-dd en un cobro por horas
    "currency": "USD",
    "showsHours": false,
    "lines": [ { "date": null, "description": "Anticipo", "role": null, "minutes": null, "taxPercentage": null, "value": 4000000 } ],
    "totals": {
      "gross": null,                     // el trabajo sin descontar; null sin anticipo
      "advance": null,                   // { total, taxable, exempt }, en positivo; taxable y exempt null si todo salió de una base
      "subtotal": 4000000,
      "taxableBase": 3000000,            // los dos, o los dos null si sólo hay una base
      "exemptBase": 1000000,
      "taxes": [ { "taxPercentage": null, "taxAmount": 570000 } ],   // null = IVA sin discriminar por tasa
      "total": 4570000
    }
  },
  "billingAccount": { "bankName": "Bancolombia", "accountNumber": "100-USD", "currency": "USD" },
  "response": null,                      // { respondedAt, comment } cuando state no es Open
  "regional": { "timeZone": "America/Bogota", "dateFormat": "dd/MM/yyyy", "numberFormat": "1.234,56" }
}
```

Notas para la pantalla, que van también en el DTO:

- **Montos y fechas viajan como datos**, y `regional` siempre, como en la cotización: la página no tiene sesión ni `/auth/me`.
- **Las filas y los totales son los del PDF.** Un `null` en `totals` es «esa fila no se dibuja». La página no suma: `lines` va sin el anticipo y `subtotal` ya viene descontado.
- **`billingAccount` nunca es `null`:** una prefactura sin cuenta no se puede enviar. Es la congelada en la prefactura, no la de los ajustes.
- **`state` es el de la página**, no el de la prefactura: no existe `Sent` ni `Voided`.

**Lo que no sale (CA-4):** la tarifa por hora y su origen, la persona, lo estimado y lo cobrado por fase, los ids, las acciones, la versión, el motivo de anular, quién marcó el cobro, y lo recibido, lo aplicado y el saldo del anticipo, que son de otros cobros. Del anticipo sale sólo lo que se descontó aquí. En un cobro por horas sí van el rol, los minutos y el valor de cada fila, porque son el documento de la mesa 14 y el PDF de la 660 ya los entrega; de ahí se puede deducir la tarifa **cobrada**, no una interna.

#### Desviaciones del contrato

- **D-1. `lookup` de una prefactura que el cliente ya respondió por ese enlace es 200 de sólo lectura,** no 409. El contrato no dice qué responde. Con un 409, quien aceptó y vuelve al correo no vería la cuenta a la que tiene que transferir. Es lo que hace la cotización. Responder otra vez sí es 409 (CA-3).
- **D-2. `accept` y `request-changes` responden 200 con el cuerpo de `lookup`,** para que la página muestre la confirmación sin otra petición. El contrato no define el cuerpo.
- **D-3. 412 `concurrency.conflict`** después de tres choques seguidos con el enlace todavía abierto. Decir «cerrada» sería falso; la página lo trata como cualquier error pasajero.

### 2.8 El token (CA-6)

- Llega sólo en el cuerpo. No va en la ruta, así que no lo ven el log de acceso, el `url.path` de las trazas, el `RequestPath` de los logs ni `platform.request_failures`; `SensitivePaths` no cambia.
- En la base se busca por su hash, y ése es el parámetro que ve EF Core.
- Ningún error lo repite: el 404 y el 409 tienen mensaje fijo y el validador no mira el token. Ninguna clase nueva recibe un `ILogger`.
- El comentario del cliente tampoco va a los logs ni a la auditoría.

Lo fija una prueba con todo el log en `Trace` (paso 6).

### 2.9 Permisos, datos, convivencia

- **Permisos:** ninguno nuevo. Las rutas llevan `AllowAnonymous` y su fila en la lista de `EndpointAuthorizationTests`. La llave es el token; toda lectura filtra por la empresa del slug.
- **Migración:** ninguna. `IX_project_pre_invoice_links_token_hash` ya sirve la búsqueda. Sin tabla nueva, el purgador y las sondas de referencias no cambian. No hay SQL entre módulos.
- **Limitador:** dos políticas propias por `Shared(httpContext).FixedWindow`, así que cuentan entre pods. No comparten cupo con la cotización.
- **Convivencia:** un pod viejo no tiene las rutas, pero nadie tiene enlaces mientras `Projects:PreInvoices:PublicLinks` siga apagada. Esta tarjeta **no la enciende**: se enciende con la 662 y la 663 en producción (659 §2.6). Un pod viejo ya sabe leer `Client`. Las rutas no miran la opción: apagarla después no rompe los enlaces ya enviados.
- **Avisos:** no hay evento ni aviso a la empresa; el contrato no los pide. La respuesta se ve en el cobro.

### 2.10 Decisiones tomadas

Decisión tomada: un enlace reemplazado se reconoce porque su id ya no es el `SendId` de ninguna prefactura del cobro; alternativa: marcar la fila del enlace al reenviar; se deshace con: una columna aditiva y cambiar `PreInvoiceLinkStateOf`.
Decisión tomada: el cliente que ya respondió ve la prefactura en sólo lectura; alternativa: 409 también en `lookup`; se deshace con: tratar `Answered` como `Closed` en `LookupPublicProjectPreInvoiceHandler`.
Decisión tomada: una prefactura que respondió alguien del equipo es 409 para el cliente; alternativa: mostrársela aceptada; se deshace con: quitar la condición de `RespondedBy` en `PreInvoiceLinkStateOf`.
Decisión tomada: 30 consultas y 10 respuestas por minuto por IP, los topes de la cotización; alternativa: otros números; se deshace con: cambiar `PermitLimit` en `Program.cs`.
Decisión tomada: el comentario se valida después de comprobar que el enlace está abierto; alternativa: antes de buscarlo; se deshace con: mover la llamada al validador.
Decisión tomada: responder no avisa a nadie en QEP; alternativa: un aviso en la campana a quien tiene `projects.billing.manage`; se deshace con: un evento y un consumidor nuevos en otra tarjeta.
Decisión tomada: la página recibe el documento completo de la prefactura, con la identificación de las dos partes y el rol y las horas de cada fila, igual que el PDF; alternativa: sólo el total y la cuenta; se deshace con: quitar los campos en `PublicProjectPreInvoiceMapper` antes de que exista la 663.

### 2.11 Alternativas descartadas

- **Camino corto: buscar sólo por hash y responder.** El enlace reemplazado seguiría aceptando.
- **Camino corto: 409 para todo enlace que exista y no esté abierto.** Incumple CA-2: diría que el reemplazado existió.
- **Camino corto: llamar a `ProjectChargeWriter.RespondPreInvoiceAsync`.** Exige una versión que el cliente no tiene, lee el usuario de la sesión y audita como persona.
- **Camino corto: devolver `ProjectChargeDetailDto`.** Lleva tarifas, personas y el saldo de otros cobros, y filtraría cada campo que sumen las tarjetas que siguen.
- **Camino corto: una tercera copia del resolver de la empresa.** Ya hay dos.
- **Mandar los textos ya formateados del PDF.** La página de la cotización formatea con `regional`, y el PDF negativiza y pega etiquetas que son de la plantilla.
- **Poner las rutas en `PublicProjectQuotationEndpoints`.** Es de Cotizaciones y no puede ver Proyectos.
- **Servir también el PDF por el enlace.** El contrato no lo pide.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| --- | --- |
| Rutas anónimas, tope del cuerpo y políticas por parámetro | `Q.Api/PublicProjectQuotationEndpoints.cs`, y su mapeo en `src/Api/Program.cs` |
| Token a enlace, 404 único, 409 sin motivo y relectura al chocar | `Q.Application/PublicProjectApproval.cs` |
| La empresa del slug | `Q.Application/ProjectPublicResolver.cs` y `src/Modules/Support/Modules.Support.Application/Public/SupportPublicResolver.cs` |
| DTO público con sus notas | `Q.Application/PublicProjectQuotationDtos.cs` |
| Buscar el enlace por hash | `FindUntrackedByTokenHashAsync` de `IProjectApprovalLinkRepository`, en Cotizaciones |
| Repetir encima de lo que otro cambió | `SaveOverOthersAsync` en `P.Application/ProjectPreInvoiceSending.cs` |
| Regla del comentario compartida entre validadores | `AcceptedOptionalPhaseRules` en `Q.Application/ProjectQuotationValidators.cs` |
| Auditar sin persona | `GenerateIfRequiredAsSystemAsync` en `P.Application/ProjectPreInvoices.cs` |
| Logo público | `src/Bootstrapper/ProjectQuotationBranding.cs` |
| Políticas del limitador | `ProjectPublicLookup` y `ProjectPublicApprove` en `src/Api/RateLimiterPolicies.cs` y `Program.cs` |
| Pruebas de la página | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/PublicProjectApprovalApiTests.cs` |
| Prueba del token | `TheTokenIsNowhereButInTheEmail` en `T.IntegrationTests/SendProjectPreInvoiceApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: BFF con el motivo en el DTO; todo repositorio recibe `tenantId`; texto libre con validador; ningún status a mano en un handler; auditoría en la misma transacción; textos tuteando; editar los `.cs` con la herramienta de edición.
- `.claude/rules/projects.md`: «Enviar la prefactura guarda antes de mandar» (el enlace abre por `SendId`; cerrar no borra filas); «La prefactura decide en el cobro» (nunca SQL ni `ExecuteUpdate`; el cobro se carga con sus prefacturas); «El PDF de la prefactura… no calcula montos» y **no sumes las líneas**; el proceso sin sesión no usa `IExecutionContext`.
- `.claude/rules/quotations-pos-catalog.md`, «El enlace de aprobación»: el token sólo en el correo y en el cuerpo de las rutas públicas.
- `.claude/rules/infra-valkey-sesiones.md`: una política de ventana fija pasa por `SharedRateLimitPartitions.FixedWindow`.
- `.claude/rules/tenancy-y-servicios.md` y `.claude/rules/soporte-formulario-publico.md`: se leen antes de mover el resolver.
- `.claude/rules/sql-entre-modulos.md` y `build-y-despliegue.md`: leídas; no hay SQL entre módulos ni migración.
- `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs`: no se modifica. Proyectos sigue viendo sólo Tenancy.

## 5. Archivos

**`P.Domain`**

- `ProjectPreInvoiceLink.cs`: `ProjectPreInvoiceLinkState`.
- `ProjectCharge.cs`: `PreInvoiceLinkStateOf`.
- `ProjectPreInvoice.cs`: el comentario de `Client` deja de decir que nada lo escribe.
- `ProjectsErrorCodes.cs`: el comentario de `closed` (422 en la consola, 409 en la página) y el de `not_found`.

**`P.Application`**

- `PublicProjectPreInvoices.cs` (nuevo): la consulta, los dos comandos, el validador, los tres handlers y `PublicProjectPreInvoices`.
- `PublicProjectPreInvoiceDtos.cs` (nuevo): los cuerpos y la respuesta, con sus notas.
- `PublicProjectPreInvoiceMapper.cs` (nuevo): de lo leído a la respuesta.
- `ProjectPreInvoiceFigures.cs` (nuevo): filas y totales en números.
- `ProjectPreInvoicePdf.cs`: `ProjectPreInvoiceDocumentReader`, que devuelve `ProjectPreInvoicePdfSource` sin logo; el builder se lo pone.
- `ProjectPreInvoicePdfMapper.cs`: formatea `ProjectPreInvoiceFigures`; la identificación de una parte queda compartida.
- `ProjectPreInvoices.cs`: la regla del comentario, compartida. `ProjectCharges.cs`: los nombres de campos auditados al responder, compartidos.
- `ProjectsPorts.cs`: `IProjectPreInvoiceLinkRepository.FindByTokenHashAsync(tenantId, tokenHash)`, sin seguimiento; `IProjectChargeRepository.FindByPreInvoiceAsync(tenantId, preInvoiceId)`, con seguimiento y prefacturas; `IProjectsPublicLogo`.

**`P.Infrastructure` y `P.Api`**

- `Persistence/ProjectPreInvoiceLinkRepository.cs` y `ProjectChargeRepository.cs`: las dos búsquedas.
- `PublicProjectPreInvoiceEndpoints.cs` (nuevo, en `P.Api`): el grupo y las tres rutas, con `GroupPattern`.

**Tenancy, Cotizaciones y Soporte**

- `src/Modules/Tenancy/Modules.Tenancy.Application/PublicTenantResolver.cs` (nuevo) y su registro en `TenancyInfrastructureExtensions.cs`.
- `Q.Application/ProjectPublicResolver.cs` y `SupportPublicResolver.cs`: lo usan, sin cambiar qué responden.

**`src/Api` y Bootstrapper**

- `src/Api/RateLimiterPolicies.cs` y `Program.cs`: `ProjectPreInvoicePublicLookup` y `ProjectPreInvoicePublicRespond`, y el mapeo.
- `src/Bootstrapper/ProjectsPublicLogo.cs` (nuevo). `Registration/ProjectsRegistration.cs`: los handlers, los dos servicios y el adaptador, a mano.
- `src/Bootstrapper/ProjectPublicPaths.cs` y `PublicPagePaths.cs`: sólo el comentario, que nombra la segunda página.

**Pruebas**

- `T.UnitTests/ProjectPreInvoiceLinkStateTests.cs`, `PublicProjectPreInvoiceMapperTests.cs`, `RequestPublicProjectPreInvoiceChangesValidatorTests.cs` y `PublicProjectPreInvoiceHandlerTests.cs` (nuevos). `ProjectsTestDoubles.cs`: las búsquedas nuevas, el logo y una empresa `Active` con su formato regional.
- `T.IntegrationTests/PublicProjectPreInvoiceApiTests.cs` (nuevo). `SendProjectPreInvoiceApiTests.cs`: sus ayudantes de siembra pasan a `internal`, no se copian.
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/PublicTenantResolverTests.cs` (nuevo) y las tres filas de `Modules.Tenancy.IntegrationTests/EndpointAuthorizationTests.cs`.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectPublicPathsTests.cs`: el grupo nuevo empieza por el prefijo.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: `comment` del validador nuevo. `MultiReplicaInventory.cs`: las líneas citadas, si se corren.

**Documentos**

- `README.md`: «Responder por el enlace (tarjeta 662)» en la sección de la prefactura, y las dos políticas donde se listan los límites públicos.
- `.claude/rules/projects.md`: una regla con lo que no se ve en el código: 404 contra 409 por `SendId`, el cuerpo público campo por campo y `ProjectPreInvoiceFigures` como único sitio de filas y totales.

## 6. Pasos

Cada paso es un commit y empieza por la prueba en rojo. Si el rojo es de compilación, basta la salida del build.

### Bloque 1 — Reglas y documento, sin HTTP

**Paso 1. El estado del enlace (CA-2, CA-3).** Pruebas en `ProjectPreInvoiceLinkStateTests`, sobre un cobro confirmado con la prefactura 7 y la cuenta `("Bancolombia", "100", "COP")`, enviada con el envío A:

- `TheLastSendIsOpen`: A, `Open`; un id cualquiera, `Replaced`.
- `AResendReplacesThePreviousLink`: con A y B, A `Replaced` y B `Open`. Si B falla (`UndoPreInvoiceSend`), A vuelve a `Open` y B queda `Replaced`.
- `TheAnswerOfTheCustomerStaysReadable`: aceptada o con cambios pedidos por `Client`, `Answered`; aceptada, también con el cobro facturado y pagado.
- `WhatTheTeamClosedIsClosed`: respondida por `Member`, anulada, cobro anulado y cobro facturado con la opción apagada, `Closed`.
- `AskingForChangesClosesWhenSomethingNewerReplacesIt`: con cambios pedidos por `Client`, `Answered`; al generar la 8 o anular el cobro, `Closed`, no `Replaced`.

**Paso 2. La empresa del slug (CA-2).** Pruebas en `PublicTenantResolverTests`: `AnActiveTenantWithTheModuleIsServed` (`" ACME "` se normaliza a `acme` y trae el nombre) y `AnythingElseIsNotServed` (slug nulo, corto, largo o ajeno; empresa suspendida; sin fila de módulos; módulo apagado) → `null`. Después los dos resolvers la usan: `PublicProjectApprovalApiTests.EveryUnknownTokenIsTheSame404` y las pruebas públicas de Soporte quedan en verde sin tocar sus aserciones.

**Paso 3. Filas y totales compartidos.** Refactor sin cambio de comportamiento: `ProjectPreInvoiceFigures` y `ProjectPreInvoiceDocumentReader` salen del código del PDF. `ProjectPreInvoicePdfMapperTests`, `ProjectPreInvoicePdfHandlerTests` y `ProjectPreInvoiceTemplateTests` quedan en verde sin tocar sus aserciones.

**Paso 4. Lo que ve el cliente (CA-4).** Pruebas en `PublicProjectPreInvoiceMapperTests`, con las muestras de `PreInvoicePdfSamples`:

- `AMilestoneIsOneLineWithItsTotals`: número 7, `issuedOn` 2026-12-23 (creada `2026-12-24T03:00Z`), una fila «Anticipo» de 4.000.000 sin fecha, rol ni minutos, bases 3.000.000 y 1.000.000, IVA 570.000 sin tasa, total 4.570.000 y la cuenta `100-USD`.
- `HoursTravelWithoutRateNorPerson`: «WEB-4 Talleres», rol «Desarrollo», 90 minutos, 19, 142.500. El JSON no trae `95000`, `95.000` ni `Laura Gómez`.
- `TheAdvanceOnlySaysWhatWasDiscountedHere`: `gross` 5.760.000, anticipo 2.000.000 (166.666,67 y 1.833.333,33), subtotal 3.760.000. Con lo recibido y el saldo cambiados a 7.777.777 y 5.777.777 en la muestra, ninguna de las dos cifras aparece en el JSON.
- `OnlyTheAgreedFieldsTravel`: los nombres de las propiedades, en toda la profundidad, son exactamente los de §2.7. Un campo nuevo del detalle del cobro no puede salir solo.

### Bloque 2 — Las rutas

**Paso 5. Consultar y responder (CA-1, CA-2, CA-3, CA-4).** Pruebas:

- `RequestPublicProjectPreInvoiceChangesValidatorTests`: `null`, en blanco, 501 caracteres o un carácter nulo, `comment`; 500 con espacios alrededor pasa.
- `PublicProjectPreInvoiceHandlerTests.TheErrorsComeInTheOrderOfTheContract`: con comentario en blanco, un token desconocido es 404, uno respondido es 409 y uno abierto es 422.

En `PublicProjectPreInvoiceApiTests`, con la página encendida, `RecordingEmailChannel`, el anticipo marcado y el token sacado del correo:

- `TheLookupShowsTheDocumentAndTheAccount`: 200, `no-store`, `Open`, «Anticipo», total 4.570.000, `100-USD` y `regional` completo. El proyecto tiene además el soporte cobrado: ni su concepto ni sus montos aparecen, y tampoco `hourlyRate`, `memberName`, `received`, `applied`, `balance`, `allowedActions` ni ningún id.
- `AcceptingShowsInTheCharge`: 200 `Accepted` con `respondedAt`. `GET …/billing` trae `status` `Accepted`, `respondedBy` `Client`, y ofrece `Invoice`. Una entrada `projects.pre_invoice.responded` con actor de sistema.
- `AskingForChangesKeepsTheComment`: `"  Falta la orden de compra  "` queda recortado en la página y en el cobro, `respondedBy` `Client`, y se ofrece `GeneratePreInvoice`.
- `AnsweringTwiceIs409`: aceptar y volver a aceptar, o pedir cambios, es 409 `projects.pre_invoice.closed`; `lookup` sigue en 200 `Accepted`, también con el cobro ya facturado.
- `WhatTheTeamClosedIs409`: anulada la prefactura, anulado el cobro y respondida a mano, en las tres rutas.
- `EveryUnknownLinkIsTheSame404`: el reemplazado por un reenvío, uno de otra empresa, el propio con el slug de otra, uno inventado, uno mal formado, `null`, un slug que no existe, una empresa suspendida y una sin Proyectos, en las tres rutas: el mismo cuerpo sin `traceId` ni `instance`. El enlace vigente sigue abierto.
- `ACommentIsRequiredToAskForChanges`: 422 con `errors.comment` y nada cambia.
- `TwoAnswersAtOnceLeaveOne`: un 200 y un 409, y una sola entrada de auditoría. `TheCustomerAgainstTheTeamLeavesOne`: aceptar a la vez que alguien anula deja una sola respuesta válida (200 y 412, o 409 y 200).
- `AConflictThatLeavesTheLinkOpenIsRetried`: el host envuelve `IProjectsUnitOfWork` y, justo antes de guardar, sube por SQL la `version` del cobro, así que el choque es el real de Postgres. Una vez: 200 y una sola entrada de auditoría. Tres veces: 412 `concurrency.conflict` y la prefactura sigue `Sent`.
- `AnsweringWhileTheEmailIsStillGoingOutCounts`: con el canal retenido se toma el token del intento, el cliente acepta y el canal se suelta: el envío responde 200 y la prefactura queda `Accepted` por `Client`.

**Paso 6. Límite, sesión y token (CA-5, CA-6).** Pruebas:

- `PublicProjectPreInvoiceApiTests.TheLimiterAnswers429PerIp`: la consulta 31 y la respuesta 11 (seis `accept` y cinco `request-changes`) son 429 con `Retry-After` y `no-store`; otra IP sigue con su cupo. El host fija `ForwardedHeaders:KnownNetworks:0` y el cliente manda `X-Real-IP`, como en Cotizaciones.
- `….ThePageNeedsNoSessionButKeepsTheCsrfDefense`: con la autenticación real, sin sesión es 200, una cookie ajena no cambia nada y sin `X-Qep-Client` es 403.
- `….TheTokenIsNowhereAfterAnswering`: host con el log en `Trace`; un `lookup`, un 422, un `request-changes`, un 409 y un 404. Los tokens y el comentario no están en los logs, `audit.entries`, `platform.outbox_messages` ni `platform.request_failures`, y los tokens tampoco en las respuestas ni en las filas del cobro, la prefactura y el enlace. Nace en verde: para ver que protege, se agrega el token a un log, se mira en rojo y se deshace.
- `EndpointAuthorizationTests.AnonymousEndpointsAreExactlyTheAllowList` (tres filas) y `ProjectPublicPathsTests.ThePreInvoiceGroupIsUnderThePublicPrefix`.
- `RateLimiterPolicyTests` cubre las dos políticas sin cambios.

**Paso 7. Documentos.** `README.md` y la regla. Se comprueba con `ProjectsLayerTests`, `ValidationErrorKeyTests`, `MultiReplicaInventoryTests`, `RateLimiterPolicyTests` y `.\scripts\test-feature.ps1 -DryRun`. Al final del bloque corren completas, una vez, `PublicProjectPreInvoiceApiTests`, `SendProjectPreInvoiceApiTests` y `PublicProjectApprovalApiTests`. El gate lo corre la sesión que cierra la rama.

| Criterio | Prueba principal | Pasos |
| --- | --- | --- |
| CA-1 | `AcceptingShowsInTheCharge`, `AskingForChangesKeepsTheComment` | 5 |
| CA-2 | `AResendReplacesThePreviousLink`, `EveryUnknownLinkIsTheSame404` | 1, 2, 5 |
| CA-3 | `AnsweringTwiceIs409`, `WhatTheTeamClosedIs409`, `TwoAnswersAtOnceLeaveOne` | 1, 5 |
| CA-4 | `OnlyTheAgreedFieldsTravel`, `TheLookupShowsTheDocumentAndTheAccount` | 4, 5 |
| CA-5 | `TheLimiterAnswers429PerIp` | 6 |
| CA-6 | `TheTokenIsNowhereAfterAnswering` | 6 |

## 7. Atajos prohibidos

- Dar por bueno el enlace porque su hash existe, o decidir 404 y 409 en el handler en vez de en `PreInvoiceLinkStateOf`.
- Dejar que el 422 del agregado llegue a la página, o armar el 409 a mano en el endpoint.
- Usar `ProjectsNotFound.PreInvoice` o cualquier mensaje con ids en el 404 público.
- Devolver `ProjectChargeDetailDto`, `ProjectPreInvoiceDto` o el origen del PDF, o «limpiarlos» quitando campos.
- Volver a escribir en el mapper público qué filas y totales salen, o sumar las líneas para el subtotal o el total.
- Copiar el resolver de la empresa, la regla del comentario o los ayudantes de siembra.
- Leer `IExecutionContext`, la cookie o la sesión; o auditar como una persona.
- Rendirse al primer choque de versión con un 412, o convertir en «cerrada» una que sigue abierta.
- Validar el token con FluentValidation, ponerlo en la ruta o en la query, o registrarlo para depurar.
- Quitar la defensa CSRF o usar `RateLimitPartition.GetFixedWindowLimiter`.
- Encender `Projects:PreInvoices:PublicLinks` en cualquier `appsettings` o en `k8s/`.
- Probar las carreras o el reintento con dobles de la base: el doble devuelve la misma instancia ya cambiada y no prueba la relectura.

Ningún atajo está aprobado en la tarjeta.

## 8. Lo que queda al criterio del implementador

- Los nombres de los DTO internos y de los ayudantes privados, mientras el JSON sea el de §2.7.
- Si aceptar y pedir cambios comparten un método, mientras cada ruta tenga su comando.
- Los textos en inglés de los errores y en español de las validaciones, en el estilo de los vecinos y tuteando.
- Los ayudantes de siembra, y si `PublicProjectPreInvoiceApiTests` se parte en dos archivos.

Risk: medio. Abre una escritura anónima que deja facturar un cobro. Lo mitigan el token de 256 bits guardado como hash, el límite por IP, que el estado lo decide el agregado, y que nadie recibe enlaces hasta encender la opción.
