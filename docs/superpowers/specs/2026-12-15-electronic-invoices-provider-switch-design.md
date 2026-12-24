# Facturación electrónica: cambiar de proveedor sin perder las facturas del anterior (rebanada 5 de 7)

- Fecha: 2026-12-15
- Tarjeta: 507 — «[backend] Facturación electrónica: cambiar de proveedor sin perder las facturas del anterior»
- Rama: `feature/electronic-invoices-provider-switch` (worktree `qep-backend-worktrees/electronic-invoices-provider-switch`, desde
  `develop` `e2be88a2e`, que ya trae la rebanada 4)
- Spec anterior: [`2026-12-15-electronic-invoice-multi-provider-batches-design.md`](2026-12-15-electronic-invoice-multi-provider-batches-design.md)
  (rebanada 4)
- Estado: plan cerrado (los specs no piden aprobación, decisión del owner del 2026-12-06)

## 1. Qué y por qué

Copia literal del pedido (tarjeta):

> **Qué y por qué:** tras cambiar de proveedor, las facturas ya emitidas siguen consultándose en el anterior, y su conexión no se puede
> borrar. Necesidad: https://trello.com/c/5uc6XOmg. Rebanada 5 de 7.
>
> **Prototipo:** https://claude.ai/artifact/HU3wRGeDbtNrDJuCZhvn8X, mesas `3c-despues-cambiar`, `3b-despues-bloqueado`,
> `6-despues-proveedor-anterior`.
>
> **Contrato** (bajo `/api/v1/tenants/{tenantId}`):
> - `PUT /invoicing/companies/{companyId}/provider` (ya existe desde la rebanada 1, no cambia): 409 `invoicing.assignment.open_invoices`
>   con facturas en envío o por confirmar; `connectionId: null` = «Sin proveedor».
> - `DELETE` de una conexión en Integraciones (ya existe, cambia: 409 `integrations.connection.has_invoices` si tiene facturas emitidas o
>   por confirmar; `integrations.connection.manage`, como hoy).
> - `GET …/electronic-invoices`, su PDF, `/stamp`, `/resolve` y `/annulment` (ya existe desde la rebanada 3, cambia: usan el proveedor y la
>   conexión de la factura, aunque la empresa ya no los use y aunque la conexión esté pausada).
> - No cambia: con la conexión pausada no se emite (`invoicing.connection_unavailable`).
>
> **Términos:** Proveedor de facturación (`InvoicingProvider`): Servicio externo con el que una Empresa emite sus facturas. Evitar:
> proveedor, a secas. (nuevo)
>
> **Verificado en el código (develop), confírmalo:**
> - `DeleteConnection.cs` (Integrations) hoy sólo consulta la ocupación por bots; la consulta de facturas entra por un puerto, unido en
>   Bootstrapper, dentro de la misma transacción.
> - `SiigoInvoiceSupport.CredentialsAsync` exige la conexión `Active` también para PDF, sellado y anulación: ahí hay que separar emitir de
>   consultar.
> - `SiigoCredentialChangeGuard` borra la configuración al cambiar a otra cuenta de Siigo; no puede dejar sin consulta las facturas ya
>   emitidas.
>
> **Fuera de esta rebanada:** anular en el proveedor desde QEP (aplazado). **Habilita:** https://trello.com/c/YTWQIAXn. **Decisiones
> pendientes del owner:** ninguna.

Criterios de aceptación (los de la tarjeta, tal cual):

- **CA-1.** Tras pasar una empresa de Siigo al proveedor ficticio de las pruebas, una factura vieja conserva estado, PDF y «ya la anulé», y
  las nuevas salen por el nuevo.
- **CA-2.** Con la conexión pausada se descarga el PDF y se consulta el estado, y emitir responde `invoicing.connection_unavailable`.
- **CA-3.** Borrar una conexión con facturas responde 409 y no borra nada; sin facturas se borra como hoy.
- **CA-4.** Cambiar de proveedor y emitir a la vez no deja una factura en envío por el proveedor viejo sin que el cambio la vea.
- **CA-5.** La eliminación de un espacio de trabajo sigue funcionando aunque sus conexiones tengan facturas.

Prototipo: https://claude.ai/artifact/HU3wRGeDbtNrDJuCZhvn8X, mesas `3c-despues-cambiar`, `3b-despues-bloqueado`, `6-despues-proveedor-anterior`

Necesidad: https://trello.com/c/5uc6XOmg

Evidencia: API

### Lo verificado en el código (develop `e2be88a2e`)

Los tres hechos de la tarjeta se confirman (H1, H3, H8). Buena parte de CA-1 y CA-4 ya existe sin prueba por HTTP; este spec planea lo
que falta y fija con pruebas lo que existe.

| Hecho | Dónde |
| --- | --- |
| H1. `DeleteConnectionHandler` abre la transacción de Integrations, pregunta sólo `IConnectionBotOccupancy.FindAsync` y borra. No mira facturas. La ruta `DELETE` no declara 409 en sus metadatos aunque ya lo puede dar (el del bot). | `src/Modules/Integrations/Modules.Integrations.Application/DeleteConnection.cs` 23-45; `src/Modules/Integrations/Modules.Integrations.Api/IntegrationsEndpoints.cs` 93-99 |
| H2. El adaptador de la ocupación vive en Bootstrapper, lee `messaging.connection_bots` por nombre sobre la conexión del `IntegrationsDbContext`, **exige la transacción** del handler y toma antes `ConnectionSlotsLock`. Es el patrón del puerto nuevo. | `src/Bootstrapper/IntegrationsConnectionBotOccupancy.cs` 22-42; registro en `src/Bootstrapper/Registration/IntegrationsRegistration.cs` 84 |
| H3. `SiigoInvoiceSupport.CredentialsAsync` resuelve con `ISiigoConnectionDirectory.ResolveAsync` (sólo `Active`). La usan **todas** las operaciones de `SiigoInvoicingOperations`: preparar para emitir (181), `EnsureConnectionUsableAsync` (242-243, el reenvío), `SendAsync` (253), `StampAsync` (277), `LookupAsync` (302, la anulación) y `GetPdfAsync` (316). | `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoiceSupport.cs` 57-66; `SiigoInvoicingOperations.cs` |
| H4. Ya existe la resolución que admite `Paused`: `ISiigoConnectionDirectory.ResolveForSetupAsync` → `IIntegrationConnections.ResolveForSetupAsync` (`allowPaused: true`; `NeedsAttention`, proveedor oculto o deshabilitado y secreto ilegible siguen afuera). Hoy la usan sólo el asistente y los vínculos de productos. | `src/Modules/Siigo/Modules.Siigo.Application/SiigoPorts.cs` 27-32; `src/Bootstrapper/SiigoConnectionDirectory.cs` 32-33; `src/Modules/Integrations/Modules.Integrations.Application/IIntegrationConnections.cs` 84-87 y 117-138 |
| H5. Invoicing ya habla de una factura existente con el proveedor y la conexión **de la fila**: `InvoiceSupport.ProviderOf`, `RefOf`, `LoadPdfAsync` (PDF y WhatsApp), `StampInvoice` y `ConfirmInvoiceAnnulment`. Lo fija `InvoiceProviderPinningTests` por los casos de uso, sin HTTP. | `src/Modules/Invoicing/Modules.Invoicing.Application/Invoices/InvoiceSupport.cs` 35-38, 95, 111-113; `StampInvoice.cs` 68; `ConfirmInvoiceAnnulment.cs` 137; `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoiceProviderPinningTests.cs` |
| H6. `/resolve` no llama al proveedor: `ResolveInvoice` sólo guarda y marca el pedido. Con la conexión pausada ya funciona. | `src/Modules/Invoicing/Modules.Invoicing.Application/Invoices/ResolveInvoice.cs` (único uso de proveedor: la marca, 132) |
| H7. Emitir con la conexión inutilizable: la preparación en modo `Issue` lanza 409 `siigo.connection_unavailable`, `SiigoInvoicingProvider.Translate` lo vuelve `InvoicingConnectionUnavailableException` y el ejecutor de la tanda lo deja `Failed` con su código, sin fila. El reenvío pasa por `EnsureConnectionUsableAsync`. | `src/Bootstrapper/SiigoInvoicingProvider.cs` 184-188; `src/Bootstrapper/InvoicingBatchItemInvoker.cs` 100-104; `Invoices/IssueInvoice.cs` 169 |
| H8. `SiigoCredentialChangeGuard.MustResetConfigurationAsync` compara los ids guardados con las listas de las credenciales nuevas (`ISiigoAccountChange.MustResetAsync`) y, con la confirmación, `ResetConfigurationAsync` borra la configuración dentro de la transacción de Integrations. No mira facturas. Con credenciales de otra cuenta, el PDF, el sellado y la consulta de una factura vieja salen con la cuenta nueva, donde ese id no existe: la factura queda sin consulta aunque la configuración no se toque. | `src/Bootstrapper/SiigoCredentialChangeGuard.cs` 33-69; `src/Modules/Siigo/Modules.Siigo.Application/Settings/SiigoAccountChange.cs` 61-112; `src/Modules/Integrations/Modules.Integrations.Application/UpdateConnection.cs` 106-124 |
| H9. `invoicing.invoices.connection_id` no tiene llave foránea a `integrations.connections`. El purgador de Integrations borra las conexiones del tenant con un `DELETE` directo, sin pasar por `DeleteConnectionHandler`. | `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingDbContext.cs` (sin FK); `src/Modules/Integrations/Modules.Integrations.Infrastructure/Persistence/IntegrationsTenantDataPurger.cs` 31-39 |
| H10. La carrera «reasignar mientras se emite» ya la cierra el candado de la asignación (tarjeta 516): la emisión toma el compartido antes de leer la asignación y lo sostiene hasta el commit de su fila `Pending`; el `PUT` toma el exclusivo y vuelve a mirar las facturas abiertas. Las pruebas que lo fijan pasan de una conexión de Siigo a otra de Siigo, nunca al proveedor ficticio. | `src/BuildingBlocks/BuildingBlocks.Infrastructure/InvoicingAssignmentLock.cs`; `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingAssignments.cs` 156-193; `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoInvoicingCompatibilityApiTests.cs` 695-749 y 855-894 |
| H11. «Vigente» ya es un concepto con una sola lista: `Invoice.IsLive` = todo menos `Rejected`, `Failed` y `Annulled` (`Pending`, `Created`, `Stamped`, `StampRejected`, `Unknown`). La repiten `InvoicingOpenInvoiceCheck` (SQL crudo) y el filtro de `IX_invoices_tenant_order_kind`. | `src/Modules/Invoicing/Modules.Invoicing.Domain/Invoice.cs` 114; `src/Bootstrapper/InvoicingOpenInvoiceCheck.cs` 30-38 |
| H12. `docs/glosario.md` ya tiene **Proveedor de facturación** (la tarjeta lo marca «nuevo», pero llegó con la rebanada 1). | `docs/glosario.md` 98-100 |

## 2. Diseño

### Glosario

| Término | Nombre en código | Dónde |
| --- | --- | --- |
| **Proveedor de facturación** (`InvoicingProvider`): Servicio externo con el que una **Empresa** emite sus facturas. _Evitar:_ proveedor, a secas. | `IInvoicingProvider`, `Invoice.ProviderKey`; en las respuestas `provider` | `Modules.Invoicing.Application` |
| **Facturación electrónica** (`Invoicing`) | módulo `Modules.Invoicing.*` | — |
| **Empresa** (`Company`) | `CompanyInvoicingProvider.CompanyId` | — |
| **Espacio de trabajo** (`Tenant`) y **Eliminación de empresa** (`TenantDeletion`) | `ITenantDataPurger` | — |

Los términos ya están en `docs/glosario.md` (H12): no se toca. «Conexión» (`IntegrationConnection`) no está en el glosario y no se agrega:
es de Integraciones y su nombre ya es contrato (`integrations.connection.*`).

### Piezas, capa y patrón

| Pieza | Capa / módulo | Patrón |
| --- | --- | --- |
| `SiigoInvoiceSupport.CredentialsForIssuedAsync` (nuevo) y el cambio de `StampAsync`, `LookupAsync` y `GetPdfAsync` a usarla | `Modules.Siigo.Application/Invoicing` | Separar **emitir** (sólo `Active`: `CredentialsAsync`, sin cambio) de **consultar lo ya emitido** (`Active` o `Paused`: `ResolveForSetupAsync`, H4). Reutiliza el puerto que ya existe |
| Documentación de `ISiigoConnectionDirectory.ResolveForSetupAsync` e `IIntegrationConnections.ResolveForSetupAsync` | Siigo y Integrations Application | «Configurar el consumidor o hablar de lo que ya hizo (una factura emitida), nunca para emitir u operar algo nuevo» |
| `IConnectionInvoiceUsage` (puerto nuevo) con `HasInvoicesAsync` y `HasInvoicesHoldingAssignmentAsync` | `Modules.Integrations.Application/ConnectionInvoiceUsage.cs` | Puerto del consumidor, como `IConnectionBotOccupancy` (H2): Integrations no ve Invoicing |
| `ConnectionHasInvoicesException` (409 `integrations.connection.has_invoices`) e `IntegrationsErrorCodes.HasInvoices` | Integrations Application y Domain | `ResourceConflictException` mapeada en `ApiExceptionHandler`; ningún status a mano |
| `DeleteConnectionHandler` recibe `IConnectionInvoiceUsage` y, dentro de su transacción y después de la ocupación por bots, rechaza si hay facturas | `Modules.Integrations.Application/DeleteConnection.cs` | Guarda en el handler, en la misma transacción que el borrado |
| `IntegrationsConnectionInvoiceUsage` (adaptador nuevo) | `src/Bootstrapper` | SQL crudo por nombre sobre la conexión del `IntegrationsDbContext` (como `IntegrationsConnectionBotOccupancy` e `InvoicingOpenInvoiceCheck`); candado `InvoicingAssignmentLock.Exclusive` de la empresa que usa la conexión |
| `SiigoCredentialChangeGuard` recibe `IConnectionInvoiceUsage`: con facturas, un cambio a otra cuenta es 409 `integrations.connection.has_invoices` (antes de pedir confirmación) y se vuelve a mirar, ya con el candado, antes de borrar la configuración | `src/Bootstrapper/SiigoCredentialChangeGuard.cs` | Comprobar antes y otra vez ya con el candado, como `AssignmentWriter` |
| Pruebas de lo que ya existe (CA-1, CA-4, CA-5, `/resolve` y emitir con la conexión pausada) | `Modules.Invoicing.IntegrationTests` | Caracterización con sabotaje (ver «Pasos») |

Nada cambia en `IInvoicingProvider`, `SiigoInvoicingProvider`, los casos de uso de Invoicing, el `PUT …/provider`, las tablas ni las
migraciones (**ninguna migración**). El `FakeInvoicingProvider` no cambia.

### Consultar sin emitir (Siigo)

```csharp
// SiigoInvoiceSupport
/// <summary>Las credenciales para hablar de una factura <b>ya emitida</b> (PDF, envío a la DIAN, consulta): también una conexión
/// <c>Paused</c>. Pausar es dejar de emitir, no perder lo emitido. <c>NeedsAttention</c> (clave rechazada), proveedor oculto o
/// deshabilitado y secreto ilegible siguen siendo 409 <c>siigo.connection_unavailable</c>.</summary>
public static async Task<SiigoCredentials> CredentialsForIssuedAsync(
    ISiigoConnectionDirectory connections, Guid tenantId, Guid connectionId, CancellationToken cancellationToken);
```

- `StampAsync`, `LookupAsync` y `GetPdfAsync` pasan a `CredentialsForIssuedAsync`. `PrepareAsync` (modo `Issue`),
  `EnsureConnectionUsableAsync` y `SendAsync` siguen con `CredentialsAsync`: **emitir y reenviar exigen `Active`** (el contrato: con la
  conexión pausada no se emite).
- El mensaje del 409 sigue llevando el motivo (`paused`, `needs_attention`…), igual que hoy.
- Efecto en cadena (se nombra en el cierre, no es desviación): `send-whatsapp` comparte `LoadPdfAsync`, así que también entrega el PDF con
  la conexión pausada; y las rutas viejas `…/siigo-invoice/…` (PDF, sellado, anulación) responden igual que las neutras porque
  `SiigoInvoicingGateway` delega en los mismos casos de uso. Las dos cosas son consultar lo emitido, no emitir.

### Borrar una conexión con facturas

```csharp
// Modules.Integrations.Application/ConnectionInvoiceUsage.cs
/// <summary>Si una conexión tiene facturas electrónicas emitidas o por confirmar. Integrations no ve Facturación electrónica
/// (IntegrationsLayerTests): el adaptador vive en Bootstrapper.</summary>
public interface IConnectionInvoiceUsage
{
    /// <summary>Lectura suelta, sin candado: para avisar antes de abrir la transacción.</summary>
    Task<bool> HasInvoicesAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Exige la transacción de <c>IIntegrationsUnitOfWork.BeginTransactionAsync</c>. Antes de leer toma, exclusivo y hasta el fin
    /// de esa transacción, el candado de la asignación de la empresa que factura con la conexión (si alguna): una emisión en curso con esa
    /// conexión termina de guardar su factura y se ve, o espera y no la crea con la conexión borrada.</summary>
    Task<bool> HasInvoicesHoldingAssignmentAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);
}

/// <summary>409 integrations.connection.has_invoices: las facturas emitidas o por confirmar se consultan con la conexión.</summary>
public sealed class ConnectionHasInvoicesException(string message)
    : ResourceConflictException(IntegrationsErrorCodes.HasInvoices, message);
```

- **«Facturas emitidas o por confirmar» es la lista de vigentes que ya existe (H11):** `status NOT IN ('Rejected', 'Failed', 'Annulled')`
  = `Pending` y `Unknown` (en envío o por confirmar) más `Created`, `Stamped` y `StampRejected` (emitidas). `Annulled` no frena: ya se
  verificó en el proveedor y nada de QEP vuelve a consultarla (`HasPdf` e `IsAnnulmentVerifiable` la excluyen). Es la misma lista de
  `Invoice.IsLive` y de `InvoicingOpenInvoiceCheck`: un estado nuevo se decide en los cuatro. Se escribe en el comentario del adaptador.
- **No depende del módulo prendido** (a diferencia de `InvoicingOpenInvoiceCheck`): una factura es un documento legal y, con el módulo
  apagado y prendido después, tiene que seguir consultándose. Se escribe en el comentario.
- `DeleteConnectionHandler`, dentro de la transacción que ya abre y **después** de la ocupación por bots (sin cambiar el orden de hoy):
  `if (await invoiceUsage.HasInvoicesHoldingAssignmentAsync(...)) throw new ConnectionHasInvoicesException("Esta conexión tiene facturas
  emitidas o por confirmar y se consultan con ella: no se puede borrar.");`. Nada se borra, ni se audita ni se publica el evento.
- **El adaptador** (`IntegrationsConnectionInvoiceUsage(IntegrationsDbContext integrations)`), en `HasInvoicesHoldingAssignmentAsync`:
  1. exige `integrations.Database.CurrentTransaction` (como H2; sin ella, `InvalidOperationException`);
  2. lee la empresa que usa la conexión: `SELECT company_id FROM invoicing.company_providers WHERE tenant_id = … AND connection_id = …`
     (a lo sumo una, por `IX_company_providers_tenant_connection`);
  3. si hay empresa, toma `InvoicingAssignmentLock.Exclusive(tenantId, companyId)` y vuelve a leer la empresa de la conexión; si cambió
     mientras esperaba (la conexión pasó a otra empresa), lanza `RequestConcurrencyException("concurrency.conflict", …)` (412, el mismo de
     una versión perdida; la ruta ya declara 412) en vez de perseguir a la otra empresa, que podría abrazarse con una reasignación;
  4. `SELECT EXISTS (SELECT 1 FROM invoicing.invoices WHERE tenant_id = … AND connection_id = … AND status NOT IN (…))`.
  `HasInvoicesAsync` es sólo el paso 4, sin transacción ni candado. Un solo SQL de facturas para los dos (una constante del adaptador).
- **Orden de candados sin ciclo:** el borrado toma `ConnectionSlotsLock` (bots) y después el de la asignación; la emisión, el del pedido y
  después el compartido de la asignación; la reasignación, el exclusivo de la asignación, la referencia de la empresa y las filas del
  proveedor. Nadie toma el de la asignación antes que `ConnectionSlotsLock`.
- **Sin índice nuevo:** la consulta filtra por `tenant_id` (prefijo de `IX_invoices_tenant_order`) y borrar una conexión es raro. Sin
  migración.
- `IntegrationsEndpoints`: la ruta `DELETE` suma `.ProducesProblem(StatusCodes.Status409Conflict)` (metadatos; el 409 del bot ya existía).

### Cambiar a otra cuenta de Siigo una conexión con facturas

- `MustResetConfigurationAsync` (Siigo, con usuario y clave): si `HasInvoicesAsync` da `true`, pregunta
  `accountChange.MustResetAsync(..., confirmed: true, ...)` sólo para saber si es otra cuenta (lee listas, no escribe); si lo es, lanza
  `ConnectionHasInvoicesException("Esta conexión tiene facturas emitidas o por confirmar en su cuenta de Siigo: no se puede cambiar a otra
  cuenta.")` sin importar la confirmación (no hay nada que confirmar); si no lo es, devuelve `false` (la misma cuenta con otra clave sigue
  como hoy). Sin facturas, el camino de hoy sin cambios (`SiigoAccountChangedException` sin confirmación).
- `ResetConfigurationAsync`, ya dentro de la transacción y **antes** de enrolar el `SiigoDbContext` y borrar: si
  `HasInvoicesHoldingAssignmentAsync` da `true`, lanza la misma excepción (la primera factura llegó entre la comprobación y el guardado).
  Nada queda: la transacción se deshace con la conexión.
- Por qué el 409 y no borrar igual: lo que deja sin consulta las facturas no es borrar la configuración sino las credenciales de otra
  cuenta (H8). Borrar sólo la configuración y guardar las credenciales nuevas no salvaría nada.

### Lo que ya existe y sólo se fija con pruebas

- **CA-1** (H5): tras el `PUT` de la empresa al ficticio, la lista, el PDF y la anulación de la factura vieja van a Siigo con su conexión, y
  la tanda nueva sale por el ficticio. Hoy sólo hay prueba por casos de uso; aquí va por HTTP con evidencia.
- **CA-4** (H10): las dos mitades de la carrera, ahora de Siigo al ficticio.
- **CA-5** (H9): el purgador de Integrations borra conexiones con facturas.
- `/resolve` con la conexión pausada (H6) y emitir con la conexión pausada (H7).

### Interpretaciones del contrato (no son desviación; se nombran en el cierre)

1. «Emitidas o por confirmar» = la lista de vigentes (H11); `Annulled`, `Rejected` y `Failed` no frenan el borrado.
2. «Aunque la conexión esté pausada» no incluye `NeedsAttention`: con la clave rechazada el proveedor no contesta, y el 409
   `invoicing.connection_unavailable` sigue.
3. El 412 `concurrency.conflict` del `DELETE` cuando la conexión cambia de empresa mientras espera el candado (código y status que la ruta
   ya da).
4. `send-whatsapp` y las rutas viejas de Siigo heredan la consulta con la conexión pausada (código compartido).

### Desviación registrada (no frena; decisión del owner del 2026-12-06)

- **`PUT /integrations/connections/{connectionId}` puede responder 409 `integrations.connection.has_invoices`** al cambiar las credenciales
  de una conexión de Siigo a otra cuenta mientras tenga facturas vigentes. El contrato aprobado no lista esa ruta, pero la tarjeta pide que
  `SiigoCredentialChangeGuard` no deje sin consulta las facturas emitidas (H8), y es el código que el contrato ya define para «esta conexión
  tiene facturas». Va en el comentario de cierre, en el spec y en la tarjeta del frontend que se habilita (YTWQIAXn), que tiene que mostrar
  ese 409 en la edición de la conexión.

### Alternativas descartadas

- **Camino corto: que `CredentialsAsync` acepte `Paused` para todo.** Rompe «con la conexión pausada no se emite»: preparar y mandar
  saldrían con una conexión que el tenant pausó.
- **Un método nuevo `ResolveForIssuedAsync` en `ISiigoConnectionDirectory` e `IIntegrationConnections`.** Duplica `allowPaused: true` con
  otro nombre; basta con ampliar la documentación del que existe.
- **Camino corto: consultar las facturas desde `DeleteConnectionHandler` con SQL directo a `invoicing.invoices`.** Integrations no puede
  ver Invoicing (`IntegrationsLayerTests`) y es SQL en Application.
- **Camino corto: el chequeo sin candado.** Deja una ventana entre la consulta y el commit del borrado en la que una emisión ya preparada
  confirma su `Pending` y manda con la conexión que se está borrando (la factura queda creada en Siigo y sin consulta).
- **Un candado nuevo por conexión que la emisión tome además del de la asignación.** Toca la emisión (`IssueInvoiceHandler`) y agrega una
  clave; el de la asignación ya cubre a quien emite con esa conexión.
- **Una llave foránea `invoicing.invoices.connection_id` → `integrations.connections` con `RESTRICT`.** Cruza esquemas de módulos (no hay
  precedente entre Invoicing e Integrations), frenaría al purgador de la eliminación (CA-5) y daría un 500 sin código hasta traducirlo.
- **Borrar la conexión y sus facturas en cascada, o soltar el `connection_id`.** `invoicing.invoices` es registro legal y su única purga es
  la eliminación de la empresa (`invoicing.md`).
- **Que `SiigoCredentialChangeGuard` deje cambiar de cuenta y sólo conserve la configuración.** No salva la consulta (H8).
- **Pasar la eliminación del tenant por `DeleteConnectionHandler`.** La frenaría con facturas (rompe CA-5); el purgador borra directo, a
  propósito.

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| `IConnectionInvoiceUsage` y `ConnectionHasInvoicesException` | `src/Modules/Integrations/Modules.Integrations.Application/ConnectionBotOccupancy.cs` |
| La guarda en `DeleteConnectionHandler` | la de `IConnectionBotOccupancy` en `src/Modules/Integrations/Modules.Integrations.Application/DeleteConnection.cs` 33-37 |
| `IntegrationsConnectionInvoiceUsage` (transacción exigida, SQL por nombre, candado) | `src/Bootstrapper/IntegrationsConnectionBotOccupancy.cs`; el SQL de estados de `src/Bootstrapper/InvoicingOpenInvoiceCheck.cs`; el candado de `InvoicingUnitOfWork.LockAssignmentsAsync` (`src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingUnitOfWork.cs` 48-61) |
| Registro del adaptador | `src/Bootstrapper/Registration/IntegrationsRegistration.cs` 84 |
| Comprobar antes y otra vez con el candado (guarda de Siigo) | `AssignmentWriter` en `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingAssignments.cs` (`EnsureNoOpenInvoicesAsync` antes y dentro de la transacción) |
| `CredentialsForIssuedAsync` | `SiigoInvoiceSupport.CredentialsAsync` (`src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoiceSupport.cs` 57-66); su uso de `ResolveForSetupAsync` en `src/Modules/Siigo/Modules.Siigo.Application/Settings/ListSiigoOptions.cs` 47 |
| Pruebas unitarias de Siigo | `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoInvoicingOperationsTests.cs` (`Harness`, `PausedConnections`, `AnUnusableConnectionIsAConflictBeforeAnyCallToSiigo`) |
| Pruebas unitarias del borrado | `tests/Modules/Integrations/Modules.Integrations.UnitTests/DeleteConnectionHandlerTests.cs` y `FakeConnectionBotOccupancy` en `IntegrationsTestDoubles.cs` |
| Pruebas unitarias de la guarda | `tests/Bootstrapper/Bootstrapper.UnitTests/SiigoCredentialChangeGuardTests.cs` (`RecordingChange`) |
| Prueba de integración del cambio de cuenta | `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoAccountChangeApiTests.cs` (`AnotherAccountWithConfirmationSavesTheCredentialsAndResetsTheConfigurationAtomically`) |
| Mundo con Siigo y el ficticio, factura con Siigo y después el `PUT` | `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoiceProviderPinningTests.cs` (`Setup`) |
| HTTP con evidencia y `DrainAsync` | `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingHttpSetup.cs` y `ElectronicInvoicesApiTests.cs`; `tests/Shared/ApiEvidence.cs` |
| Carreras con candados de Postgres | `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoInvoicingCompatibilityApiTests.cs` 630-690 (helpers), 695-749 y 855-894 |
| Purgador contra el esquema migrado | `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingTenantDataPurgerTests.cs` |
| Siembra de facturas | `InvoicingWorld.SeedInvoiceAsync` en `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingApiHarness.cs` 497-518 |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (rutas, códigos y estados son los del contrato y del código;
  la única pieza fuera del contrato es la desviación registrada de §2); la autoridad es el código (H1-H12); **ningún `Up` que borre datos:
  no hay migraciones**; commits con `Session:` y `Co-Authored-By:`; nada a `main` ni push; specs y contratos no piden aprobación, pero la
  desviación se registra.
- `CLAUDE.md` § Convenciones del backend: **ningún status a mano** (`ConnectionHasInvoicesException` es `ResourceConflictException`, 409 por
  `ApiExceptionHandler`); **aislamiento de tenant** (todo SQL filtra por `tenant_id`; la política `integrations.connection.manage` y
  `IntegrationsAuthorization.EnsureAuthorized` no cambian; 403, nunca 404); **traducir errores de base va en Infrastructure/Bootstrapper**
  (el SQL vive en el adaptador, no en Application); **BFF**: el 409 lleva un código que la pantalla traduce, sin campos nuevos.
- `CLAUDE.md` § Gotchas generales: `.cs` con la herramienta de edición (nunca `Set-Content`); `dotnet build | tail` esconde el exit code;
  rutas absolutas del worktree y `git status --short` también en el checkout principal; `Api.exe` bloquea la integración.
- `CLAUDE.md` § Ejecución de planes por bloques y § Verificación: tres bloques, un implementador cada uno, un commit por tarea; RED de
  compilación con la salida del build, sin contenedores; integración filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`,
  `-e DOCKER_HOST=npipe://./pipe/kiri`); la clase completa una vez por bloque; el gate lo corre quien cierra la rama.
- `.claude/rules/invoicing.md`: lo que habla de una factura existente usa el proveedor y la conexión de la fila; `invoicing.invoices` es
  registro legal (su única purga es la eliminación); la lista de vigentes está en tres lugares (`IsLive`, `InvoicingOpenInvoiceCheck`, el
  índice) y ahora en cuatro; el candado de la asignación (orden sin ciclo; «un camino nuevo que cree facturas … toma el compartido»); el
  HTTP de sellado y anulación corre dentro del candado del pedido (no cambia); Invoicing no nombra a Siigo (`InvoicingSourceNeverNamesSiigo`:
  esta rebanada no toca `src/Modules/Invoicing`); pruebas con tanda y `DrainAsync`.
- `.claude/rules/siigo.md`: `send_to_dian` nunca se prende en la siembra; ninguna prueba llama a Siigo (`FakeSiigoApi`); el 409 de la
  conexión inutilizable se resuelve antes de llamar a Siigo.
- `.claude/rules/sql-entre-modulos.md`: el adaptador nuevo lee `invoicing.company_providers (tenant_id, connection_id, company_id)` e
  `invoicing.invoices (tenant_id, connection_id, status)` por nombre: entrada nueva ahí, con la prueba que lo amarra contra el esquema
  migrado.
- `.claude/rules/tenancy-y-servicios.md` (eliminación de empresa): el purgador borra directo y no pasa por las guardas de los handlers.
- `.claude/rules/pruebas-y-entorno-local.md`: lógica en `*.UnitTests`; Postgres sólo para base o HTTP; Kiri en Windows.
- `qcode-dev-ai/docs/atajos.md`: camino largo; dobles sólo en el borde (`FakeSiigoApi`, `FakeInvoicingProvider`, el reloj; en las
  unitarias, los puertos como ya hacen las vecinas); sin pruebas tautológicas (los esperados son literales del contrato:
  `"integrations.connection.has_invoices"`, `"invoicing.connection_unavailable"`, `"invoicing.assignment.open_invoices"`, `("siigo", "Siigo")`,
  `("fake", "Proveedor de pruebas")`, `"FV-1-123"`, `"FAKE-1"`).
- `qcode-dev-ai/docs/evidencia.md`: `Evidencia: API`; cada `.json` nombrado en «Pasos», dejado por una prueba automática en
  `TestResults/evidencia/` con `ApiEvidence.WriteAsync`, sólo datos de seed.

## 5. Archivos

Producción:

- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoiceSupport.cs` (cambia): `CredentialsForIssuedAsync`.
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoicingOperations.cs` (cambia): sellado, consulta y PDF con
  `CredentialsForIssuedAsync`; su resumen dice qué exige `Active` y qué no.
- `src/Modules/Siigo/Modules.Siigo.Application/SiigoPorts.cs` (cambia, sólo comentario): `ResolveForSetupAsync` sirve también para lo ya
  emitido.
- `src/Modules/Integrations/Modules.Integrations.Application/IIntegrationConnections.cs` (cambia, sólo comentario): ídem.
- `src/Modules/Integrations/Modules.Integrations.Domain/IntegrationsErrorCodes.cs` (cambia): `HasInvoices`.
- `src/Modules/Integrations/Modules.Integrations.Application/ConnectionInvoiceUsage.cs` (nuevo): `IConnectionInvoiceUsage` y
  `ConnectionHasInvoicesException`.
- `src/Modules/Integrations/Modules.Integrations.Application/DeleteConnection.cs` (cambia): la guarda de facturas.
- `src/Modules/Integrations/Modules.Integrations.Api/IntegrationsEndpoints.cs` (cambia): `DELETE` declara 409.
- `src/Bootstrapper/IntegrationsConnectionInvoiceUsage.cs` (nuevo): el adaptador (SQL, candado, relectura).
- `src/Bootstrapper/Registration/IntegrationsRegistration.cs` (cambia): registra el adaptador (scoped).
- `src/Bootstrapper/SiigoCredentialChangeGuard.cs` (cambia): recibe `IConnectionInvoiceUsage`; 409 con facturas antes y dentro de la
  transacción.
- `src/Modules/Integrations/Modules.Integrations.Application/ConnectionCredentialChangeGuard.cs` (cambia, sólo comentario): el 409 de
  facturas.

Documentación y reglas:

- `README.md` (cambia): el `DELETE` de una conexión con facturas (409 `integrations.connection.has_invoices`); PDF, sellado, consulta y
  resolución de una factura con la conexión pausada o de un proveedor anterior; el 409 del cambio de cuenta de Siigo.
- `.claude/rules/invoicing.md` (cambia): en «Puerto y proveedores», que consultar lo emitido admite la conexión pausada y emitir no; en
  «Registro legal y candados», que una conexión con facturas vigentes no se borra ni cambia de cuenta (`IntegrationsConnectionInvoiceUsage`,
  candado exclusivo de la asignación), que la lista de vigentes ahora está en cuatro lugares y que la eliminación no pasa por esa guarda.
- `.claude/rules/siigo.md` (cambia): `CredentialsForIssuedAsync` frente a `CredentialsAsync`; el cambio de cuenta con facturas es 409.
- `.claude/rules/sql-entre-modulos.md` (cambia): entrada de `IntegrationsConnectionInvoiceUsage` (tablas, columnas, qué se rompe y qué
  pruebas lo amarran).

Pruebas:

- `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoInvoicingOperationsTests.cs` (cambia): consulta con la conexión pausada, emisión y
  reenvío sin ella, clave rechazada; los dobles `ActiveConnections` y `PausedConnections` responden `ResolveForSetupAsync` y se suma
  `NeedsAttentionConnections`.
- `tests/Modules/Integrations/Modules.Integrations.UnitTests/DeleteConnectionHandlerTests.cs` (cambia): la guarda de facturas.
- `tests/Modules/Integrations/Modules.Integrations.UnitTests/IntegrationsTestDoubles.cs` (cambia): `FakeConnectionInvoiceUsage`.
- `tests/Modules/Integrations/Modules.Integrations.UnitTests/IntegrationsTestBed.*.cs` (cambia sólo para compilar: el parcial que arma
  `DeleteConnectionHandler` pasa el doble).
- `tests/Bootstrapper/Bootstrapper.UnitTests/SiigoCredentialChangeGuardTests.cs` (cambia): con facturas; los existentes pasan el doble.
- `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoAccountChangeApiTests.cs` (cambia): cambio de cuenta con facturas, con evidencia.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingApiHarness.cs` (cambia): `SeedInvoiceAsync` con número e id del
  proveedor en los estados emitidos; ayudantes para pausar y borrar una conexión por su ruta (con `If-Match`).
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/PausedConnectionInvoicesApiTests.cs` (nuevo): CA-2 por HTTP.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/DeleteConnectionWithInvoicesApiTests.cs` (nuevo): CA-3 por HTTP y las
  carreras del borrado.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingTenantDataPurgerTests.cs` (cambia): CA-5.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/ProviderSwitchApiTests.cs` (nuevo): CA-1 por HTTP.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/ProviderSwitchConcurrencyApiTests.cs` (nuevo): CA-4 de Siigo al ficticio.

## 6. Pasos

Tres bloques, un implementador cada uno, en orden; cada tarea es un commit. RED de compilación con la salida del build, sin contenedores;
integración filtrada por nombre; la clase completa una vez al final del bloque. Datos sólo de seed y del harness (las empresas «Café La
Montaña SAS» y «Distribuidora Norte SAS», las conexiones «Siigo principal» y «Siigo norte», la cuenta `api@siigo-test.example.co` con la
clave centinela). `send_to_dian` nunca se prende.

**Pruebas de caracterización.** Las marcadas «(caracterización)» fijan algo que ya existe (H5, H6, H7, H9, H10), así que pueden pasar al
escribirlas. Para cumplir «RED antes que GREEN» con evidencia literal: se escribe, se corre y se pega el verde; se sabotea **en local** la
línea indicada, se corre y se pega el rojo; se revierte el sabotaje antes del commit (`git diff` sin ese cambio). Un sabotaje por prueba,
nombrado en el comentario de cierre. Si una sale roja de entrada, es un hallazgo: se corrige en su módulo (nunca con un caso para el doble)
y se nombra en el cierre.

**Evidencia.** Cada prueba con un archivo lo deja con `Setup.SendAsync(..., evidence: "<archivo>.json")` (`InvoicingHttpSetup`) o
`ApiEvidence.WriteAsync("<archivo>.json", request, body, response)`, en `<raíz del worktree>/TestResults/evidencia/`, con el contrato
`{ prueba, peticion, respuesta }` de `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.36.0/docs/evidencia.md`. Nombres
sólo con letras ASCII minúsculas, dígitos, `_` y `.`.

### Bloque 1: consultar sin emitir (Siigo)

**Tarea 1.1: PDF, sellado y consulta con la conexión pausada; emitir sin ella (CA-2).**

Primero, en `SiigoInvoicingOperationsTests` (los dobles: `ActiveConnections.ResolveForSetupAsync` y `PausedConnections.ResolveForSetupAsync`
devuelven las credenciales; `NeedsAttentionConnections` devuelve `(null, "needs_attention")` en los dos métodos):

- `APausedConnectionStillGivesThePdfTheStampAndTheLookupOfAnIssuedInvoice`: `Harness { Connections = new PausedConnections() }` →
  `GetPdfAsync` da los bytes de la API; `StampAsync` da `SiigoStampResult.Stamped` con el CUFE de la API; `LookupAsync` da
  `SiigoLookupResult.Found`; la API recibió una llamada de cada una.
- `APausedConnectionNeitherPreparesNorSendsNorResends`: con `PausedConnections`, `Prepare(SiigoPreparationMode.Issue)`, `SendAsync` y
  `EnsureConnectionUsableAsync` lanzan `ResourceConflictException` con `SiigoErrorCodes.ConnectionUnavailable`; cero búsquedas y creaciones
  de cliente y ninguna clave enviada (amplía `AnUnusableConnectionIsAConflictBeforeAnyCallToSiigo` con el reenvío).
- `RejectedCredentialsGiveNothingOfAnIssuedInvoice`: con `NeedsAttentionConnections`, `GetPdfAsync`, `StampAsync` y `LookupAsync` lanzan
  409 `siigo.connection_unavailable` y la API no recibe nada.

Y en `PausedConnectionInvoicesApiTests` (nuevo; `Setup` como `InvoiceProviderPinningTests.Setup` sin el `PUT` final: `CafeCompany` en
`MainConnection`, `ConfigureSiigoAsync`, las respuestas de `FakeSiigoApi` para cliente, factura `FV-1-123`, PDF `JVBERi0xLjQ=`, sellado
`Accepted`/`cufe-1` y consulta anulada; la factura emitida por una tanda de uno; después `POST /integrations/connections/{MainConnection}/pause`
con `If-Match`, 200; cliente con `invoicing.invoice.issue` e `integrations.connection.manage`):

| Prueba | Qué afirma | Evidencia |
| --- | --- | --- |
| `WithItsConnectionPausedAnIssuedInvoiceStillGivesItsPdfStampAndAnnulment` (**CA-2**) | `GET …/electronic-invoices` 200 con la fila `Created`, `FV-1-123`, `provider: { key: "siigo", name: "Siigo" }`; `GET …/{id}/pdf` 200 `application/pdf` con `%PDF-1.4`; `POST …/stamp` 200 `Stamped` con `cufe: "cufe-1"`; `POST …/annulment` 200 con la fila `Annulled` y `errorCode: "invoicing.invoice.annulled_by_provider"`. En `FakeSiigoApi`, una llamada a `…/pdf`, una a `…/stamp` y una a `/v1/invoices/{id}` | `paused_connection_invoice_list.json`, `paused_connection_invoice_pdf.json`, `paused_connection_invoice_stamp.json`, `paused_connection_invoice_annulment.json` |
| `WithItsConnectionPausedAnInvoiceToConfirmIsResolved` (caracterización, H6) | `FakeSiigoApi` contesta 500 en `/v1/invoices` (la factura queda por confirmar); pausa; `POST …/resolve` `{ outcome: "exists", number: "FV-1-124" }` → 200 `Created` con `number: "FV-1-124"` | `paused_connection_invoice_resolve.json` |
| `WithItsConnectionPausedIssuingIsConnectionUnavailable` (**CA-2**, caracterización, H7) | Pausa antes de emitir; `POST /invoicing/batches` con el pedido → 202; tras `DrainAsync`, `GET /invoicing/batches/{id}` 200 con el ítem `Failed`, `errorCode: "invoicing.connection_unavailable"` y `provider: null`; `FakeSiigoApi` sin ninguna llamada a `/v1/invoices` ni `POST /v1/customers`; ninguna fila en `invoicing.invoices` | `paused_connection_issue_batch.json` |

RED: la prueba unitaria de la conexión pausada falla (409 `siigo.connection_unavailable`) y la de HTTP da 409
`invoicing.connection_unavailable` en el PDF; se pegan las dos salidas literales. Cambio: `CredentialsForIssuedAsync` y los tres usos. Para
las de caracterización, sabotajes: `/resolve` → que `ResolveInvoiceHandler` llame a `provider.EnsureConnectionUsableAsync` antes de
guardar; emitir → que `PrepareAsync` (modo `Issue`) use `CredentialsForIssuedAsync`.

**Tarea 1.2: documentación de los puertos.** Sin prueba propia (sólo comentarios): `SiigoPorts.cs` e `IIntegrationConnections.cs`
(`ResolveForSetupAsync` sirve para configurar o hablar de lo ya emitido, nunca para emitir) y el resumen de `SiigoInvoicingOperations`.
Commit `docs:`.

Al cerrar el bloque: `Modules.Siigo.UnitTests` completa, `PausedConnectionInvoicesApiTests` completa, `InvoiceProviderPinningTests`,
`SecondProviderInvoicingTests`, `ElectronicInvoicesApiTests` y `ElectronicInvoicesParityApiTests`, más `SiigoLayerTests` e
`InvoicingLayerTests`.

### Bloque 2: no borrar una conexión con facturas (Integrations)

**Tarea 2.1: el puerto, la guarda del borrado y su adaptador (CA-3).** Primero, antes de tocar producción, se escriben
`DeletingAConnectionWithInvoicesIsAConflictAndDeletesNothing` y `DeletingAConnectionWithoutInvoicesDeletesItAsToday` de la tabla de abajo
(`DeleteConnectionWithInvoicesApiTests`) y se corre la primera: hoy da 204 y borra (rojo literal, con base). Después, en
`DeleteConnectionHandlerTests` (con `FakeConnectionInvoiceUsage`, que registra si se le preguntó con la transacción abierta, como
`FakeConnectionBotOccupancy`):

- `AConnectionWithInvoicesIsNotDeleted`: `HasInvoices = true` → `ConnectionHasInvoicesException` con `Code ==
  "integrations.connection.has_invoices"`; la conexión sigue en el repositorio, ni auditoría, ni evento, ni guardado.
- `TheInvoicesAreAskedInsideTheTransaction`: el doble vio la transacción abierta al preguntar (el mismo criterio de la prueba vecina de la
  ocupación; no se afirma el orden de llamadas internas).
- `ABotStillAnswersFirst`: con ocupante **y** facturas → `ConnectionInUseByBotException` (el 409 de hoy no cambia).
- `WithoutInvoicesItIsDeletedAsToday`: `HasInvoices = false` → `true`, la conexión fuera del repositorio, auditoría `Deleted` y evento.

RED: la de HTTP (204) y las unitarias, que no compilan (`IConnectionInvoiceUsage`, `ConnectionHasInvoicesException`,
`IntegrationsErrorCodes.HasInvoices` no existen); se pegan las dos salidas. Cambio: el puerto, la excepción, el código, el parámetro del
handler y su guarda, `IntegrationsConnectionInvoiceUsage` (§2) y su registro; el `IntegrationsTestBed` pasa el doble; la ruta declara 409.
Las dos de HTTP quedan en verde.

**Tarea 2.2: estados, tenant y carreras del borrado (CA-3).** El resto de la tabla, en `DeleteConnectionWithInvoicesApiTests` (nuevo en
2.1; `InvoicingWorld` con las dos conexiones de Siigo, `CafeCompany` asignada a `MainConnection`; cliente con
`integrations.connection.manage`; el `If-Match` sale del `ETag` de `GET /integrations/connections/{id}`). Las dos primeras filas son las de
2.1:

| Prueba | Qué afirma | Evidencia |
| --- | --- | --- |
| `DeletingAConnectionWithInvoicesIsAConflictAndDeletesNothing` (`[Theory]` `Pending`, `Unknown`, `Created`, `Stamped`, `StampRejected`) | Una factura sembrada en `MainConnection` con ese estado → `DELETE` 409 `integrations.connection.has_invoices`; `GET` de la conexión sigue 200 con la misma versión; sus secretos siguen en `integrations.connection_secrets`; no hay auditoría `integrations.connection.deleted` | `delete_connection_with_invoices_pending.json`, `delete_connection_with_invoices_unknown.json`, `delete_connection_with_invoices_created.json`, `delete_connection_with_invoices_stamped.json`, `delete_connection_with_invoices_stamprejected.json` |
| `DeletingAConnectionWithoutInvoicesDeletesItAsToday` | `NorthConnection`, sin facturas ni empresa → `DELETE` 204 y `GET` 404 | `delete_connection_without_invoices.json` |
| `InvoicesThatNeverExistedOrWereAnnulledDoNotBlock` (`[Theory]` `Rejected`, `Failed`, `Annulled`) | Factura con ese estado en `MainConnection` → 204 | — |
| `AnInvoiceOfAnotherTenantDoesNotBlock` | Una fila de `invoicing.invoices` con otro `tenant_id` y el mismo `connection_id` (SQL) → 204 | — |
| `ADeleteWaitsForAnIssueInCourseAndSeesItsInvoice` | La prueba sostiene en una transacción propia el candado **compartido** de la asignación del café (como una emisión); el `DELETE` queda en fila (`pg_locks` sin conceder > 0 para `InvoicingAssignmentLock.KeyFor(tenant, café)`) y no termina; la prueba inserta una fila `Pending` de `MainConnection` en su transacción y confirma → `DELETE` 409 `integrations.connection.has_invoices` | `delete_connection_after_issue_in_course.json` |
| `ADeleteThatWaitedWhileTheConnectionMovedToAnotherCompanyIsAConflict` | La prueba sostiene el candado **exclusivo** de la asignación del café; el `DELETE` queda en fila; en su transacción la prueba pasa la fila de `invoicing.company_providers` de `MainConnection` a `NorthCompany` y confirma → `DELETE` 412 `concurrency.conflict` y la conexión sigue | — |

Con 2.1 hecha, las filas nuevas pasan al escribirlas (caracterización de lo que 2.1 construyó). Sabotajes para el rojo:
`InvoicesThatNeverExisted…` → el SQL con `status <> 'Rejected'` solamente; `AnInvoiceOfAnotherTenant…` → el SQL sin `tenant_id`;
`ADeleteWaits…` → quitar el candado del adaptador (el `DELETE` no espera y da 204); `ADeleteThatWaited…` → quitar la relectura de la
empresa (da 204). `DeletingAConnectionWithInvoices…` y `ADeleteWaits…` amarran el SQL por nombre contra el esquema migrado (lo dice la
entrada de `sql-entre-modulos.md`).

**Tarea 2.3: la eliminación del tenant con facturas (CA-5, caracterización).** En `InvoicingTenantDataPurgerTests`:

- `TheIntegrationsPurgeDeletesConnectionsThatHaveInvoices`: una factura `Created` sembrada en `MainConnection`; el purgador real de
  `Source == "integrations"` → `integrations.connections` del tenant en 0 (y las del testigo intactas); después el de `"invoicing"` →
  `invoicing.invoices` del tenant en 0. Sabotaje: que `IntegrationsTenantDataPurger.PurgeAsync` pregunte `IConnectionInvoiceUsage` por
  cada conexión y lance si hay facturas.

Al cerrar el bloque: `Modules.Integrations.UnitTests` completa, `DeleteConnectionWithInvoicesApiTests` e `InvoicingTenantDataPurgerTests`
completas, las de bots que borran conexiones (`AgentsApiTests.DeletingAConnection…`, `ChatbotsApiTests.DeletingAConnectionAChatbotServesIsRejected`,
filtradas), `TenantDeletionPendingDataTests.AConnectionOfAnyProviderNoLongerBlocks`, `IntegrationsLayerTests` y
`PermissionPolicyCoverageTests`.

### Bloque 3: cambio de cuenta, cambio de proveedor y documentación

**Tarea 3.1: el cambio de cuenta de Siigo con facturas (desviación registrada).** En `SiigoCredentialChangeGuardTests` (el guard recibe un
`FakeInvoiceUsage` con `HasInvoices`; las existentes pasan uno con `false`):

- `AnotherAccountOnAConnectionWithInvoicesIsRefusedEvenUnconfirmed` (`[Theory]` `confirmed` `true` y `false`): `HasInvoices = true`,
  `RecordingChange { Result = true }` → `ConnectionHasInvoicesException` con `"integrations.connection.has_invoices"`; la comparación se pidió
  con `Confirmed: true` (sólo para saber si es otra cuenta) y `Resets == 0`.
- `TheSameAccountOnAConnectionWithInvoicesGoesOnAsToday`: `HasInvoices = true`, `Result = false` → `false`.
- `WithoutInvoicesTheConfirmationIsPassedThrough`: `HasInvoices = false`, `confirmed: false` → la comparación recibe `Confirmed: false` (el
  camino de hoy).

Y en `SiigoAccountChangeApiTests`:

| Prueba | Qué afirma | Evidencia |
| --- | --- | --- |
| `AnAccountChangeOnAConnectionWithInvoicesIsRefusedAndKeepsEverything` | Una fila `Created` de `invoicing.invoices` (SQL, `provider_key 'siigo'`) en la conexión; `PUT /integrations/connections/{id}` con credenciales de otra cuenta y `confirmSiigoAccountChange: true` → 409 `integrations.connection.has_invoices`; la conexión conserva su versión y su usuario; la configuración de Siigo conserva el comprobante y las formas de pago; ninguna auditoría `siigo.settings.account_reset` | `siigo_account_change_with_invoices.json` |

RED: las unitarias no compilan (el constructor del guard no recibe el puerto) y la de integración da hoy 200 y borra la configuración; se
pegan las dos salidas. Cambio: el guard (§2); el contenedor ya inyecta el adaptador registrado en 2.1. La recomprobación dentro de la
transacción (`ResetConfigurationAsync`) no la alcanza esa prueba (frena antes) ni una unitaria (exige el `IntegrationsDbContext` real): se
nombra en el cierre como «sin prueba propia», salvo que el implementador arme una carrera como `ADeleteWaitsForAnIssueInCourseAndSeesItsInvoice`
(al criterio, §8).

**Tarea 3.2: la factura vieja tras el cambio de proveedor (CA-1, caracterización).** En `ProviderSwitchApiTests` (nuevo; `Setup` como
`InvoiceProviderPinningTests.Setup`, pero por HTTP con `InvoicingHttpSetup`: factura de Siigo por una tanda de uno y después
`PUT /invoicing/companies/{CafeCompany}/provider` con la conexión del ficticio e `If-Match "1"`, 200; cliente con `invoicing.invoice.issue`
e `invoicing.settings.manage`):

| Prueba | Qué afirma | Evidencia |
| --- | --- | --- |
| `AnOldInvoiceKeepsItsStatusPdfAndAnnulmentAfterTheCompanyMovesToAnotherProvider` (**CA-1**) | `GET …/electronic-invoices` 200: la fila `Created`, `FV-1-123`, `provider: { key: "siigo", name: "Siigo" }`; `GET …/{id}/pdf` 200 con `%PDF-1.4`; `POST …/annulment` 200: `Annulled` con `invoicing.invoice.annulled_by_provider`. En los bordes: `FakeSiigoApi` una llamada a `…/pdf` y una a `/v1/invoices/{id}`; `FakeInvoicingProvider.Consulted` vacío | `provider_switch_old_invoice_list.json`, `provider_switch_old_invoice_pdf.json`, `provider_switch_old_invoice_annulment.json` |
| `ANewInvoiceAfterTheMoveGoesOutThroughTheNewProvider` (**CA-1**) | Tras la anulación, `POST /invoicing/batches` con el mismo pedido → 202; tras `DrainAsync`, `GET /invoicing/batches/{id}`: el ítem `Invoiced` `FAKE-1` con `provider: { key: "fake", name: "Proveedor de pruebas" }`; `FakeInvoicingProvider.Sent` uno; `FakeSiigoApi` sigue con una sola llamada a `/v1/invoices` | `provider_switch_new_invoice_batch.json` |

Sabotajes: la primera → que `InvoiceSupport.ProviderOf` devuelva el último proveedor registrado (el ficticio); la segunda → que
`IssueInvoiceHandler` arme con la conexión de la última factura del pedido en vez de la asignación.

**Tarea 3.3: cambiar de proveedor y emitir a la vez (CA-4, caracterización).** En `ProviderSwitchConcurrencyApiTests` (nuevo; los helpers
`UngrantedAdvisoryLocksAsync`, `WaitUntilAsync` y `HoldExclusiveAsync` se copian como privados, como hacen las vecinas):

| Prueba | Qué afirma | Evidencia |
| --- | --- | --- |
| `AMoveToAnotherProviderDuringAnIssueSeesTheOpenInvoiceAndIsRefused` (**CA-4**) | La emisión del café (Siigo) se detiene en `POST /v1/customers` (compuerta) y Siigo contesta 503 en `/v1/invoices` (queda por confirmar); el `PUT …/provider` a la conexión del ficticio queda en fila detrás del compartido (`pg_locks`) y no termina; se abre la compuerta → la emisión termina, el `PUT` responde 409 `invoicing.assignment.open_invoices`; la asignación sigue en `MainConnection`; ninguna factura abierta fuera de la conexión asignada; `FakeInvoicingProvider.Sent` vacío | `provider_switch_during_issue.json` |
| `AnIssueThatStartsDuringAMoveToAnotherProviderGoesOutThroughTheNewOne` (**CA-4**) | La prueba sostiene `CompanyReferenceLock` del café; el `PUT` al ficticio queda en fila ya con el exclusivo de la asignación; la emisión arranca y espera; se suelta → `PUT` 200; la factura del pedido queda con `provider_key 'fake'` y la conexión del ficticio; `FakeInvoicingProvider.Sent` uno y `FakeSiigoApi` sin llamadas a `/v1/invoices` | — |

Sabotaje (las dos): quitar en local `HoldCompanyAssignmentAsync` de `IssueInvoiceHandler.BuildNewAsync`.

**Tarea 3.4: cierre y documentación.** Sin pruebas nuevas: corren una vez completas `ProviderSwitchApiTests`,
`ProviderSwitchConcurrencyApiTests`, `SiigoAccountChangeApiTests`, `Bootstrapper.UnitTests`, y filtradas `SiigoInvoicingCompatibilityApiTests`
(las dos de la tarjeta 516). Después, en un commit `docs:` aparte: `README.md`, `.claude/rules/invoicing.md`, `.claude/rules/siigo.md` y
`.claude/rules/sql-entre-modulos.md` (§5).

**Cobertura:** CA-1 → 3.2 (las dos); CA-2 → 1.1 (unitarias y `WithItsConnectionPaused…`, las tres de HTTP); CA-3 → 2.1 y 2.2; CA-4 → 3.3
(las dos mitades) y 2.2 (`ADeleteWaits…`, la misma garantía para el borrado); CA-5 → 2.3. La desviación del cambio de cuenta → 3.1. Lo que
no cambia: el `PUT …/provider` (`InvoicingCompaniesApiTests`, sin tocar) y emitir con la conexión pausada (1.1).

**Evidencia esperada** (la dejan las pruebas al correr, en `<raíz del worktree>/TestResults/evidencia/`, por `ApiEvidence.WriteAsync`):

- Bloque 1: `paused_connection_invoice_list.json`, `paused_connection_invoice_pdf.json`, `paused_connection_invoice_stamp.json`,
  `paused_connection_invoice_annulment.json`, `paused_connection_invoice_resolve.json`, `paused_connection_issue_batch.json`.
- Bloque 2: `delete_connection_with_invoices_pending.json`, `delete_connection_with_invoices_unknown.json`,
  `delete_connection_with_invoices_created.json`, `delete_connection_with_invoices_stamped.json`,
  `delete_connection_with_invoices_stamprejected.json`, `delete_connection_without_invoices.json`,
  `delete_connection_after_issue_in_course.json`.
- Bloque 3: `siigo_account_change_with_invoices.json`, `provider_switch_old_invoice_list.json`, `provider_switch_old_invoice_pdf.json`,
  `provider_switch_old_invoice_annulment.json`, `provider_switch_new_invoice_batch.json`, `provider_switch_during_issue.json`.

## 7. Atajos prohibidos

- Que `CredentialsAsync` (o `ResolveAsync`) acepte `Paused` para todo, o que la preparación, el envío o el reenvío pasen a
  `CredentialsForIssuedAsync`: con la conexión pausada no se emite.
- Un método nuevo en `ISiigoConnectionDirectory` o `IIntegrationConnections` que repita `allowPaused: true` con otro nombre.
- SQL a `invoicing.*` desde `Modules.Integrations.Application`, o una referencia de Integrations a Invoicing; la consulta de facturas va
  por el puerto y su adaptador en Bootstrapper.
- El chequeo del borrado fuera de la transacción del handler, o sin el candado exclusivo de la asignación.
- Una llave foránea, una migración o un índice nuevo para frenar el borrado; borrar o soltar facturas al borrar la conexión.
- Una lista de estados distinta de la de vigentes (H11), o dejar fuera `Pending`/`Unknown` «porque no están emitidas».
- Que la eliminación del tenant pase por `DeleteConnectionHandler` o por la guarda de facturas.
- Que `SiigoCredentialChangeGuard` deje guardar las credenciales de otra cuenta con facturas (aunque conserve la configuración), o tragar
  el 409 con un `catch`.
- Escribir «siigo» en `src/Modules/Invoicing` o comparar `ProviderKey == "siigo"` en Invoicing; un caso especial para el proveedor ficticio.
- Armar un status HTTP a mano en un handler; un código de error que no sea `integrations.connection.has_invoices` para el 409 nuevo.
- Tocar el `PUT …/provider`, `AssignmentWriter` o el candado de la emisión para que una prueba de CA-4 pase.
- Pruebas tautológicas (el esperado calculado con la misma regla del adaptador) o con dobles fuera del borde (sólo `FakeSiigoApi`,
  `FakeInvoicingProvider`, el reloj y, en las unitarias, los puertos como ya hacen las vecinas).
- Dejar commiteado un sabotaje, o saltarse el rojo de una prueba de caracterización.
- Saltarse el RED o escribir la prueba después del código.
- Evidencia tomada a mano.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

Decisiones tomadas en este spec (no se reabren sin motivo escrito): consultar lo emitido usa `ResolveForSetupAsync` y emitir sigue con
`ResolveAsync`; el puerto `IConnectionInvoiceUsage` con dos métodos y su adaptador en Bootstrapper; la lista de vigentes de H11; el
candado exclusivo de la asignación y el 412 si la conexión cambió de empresa mientras esperaba; el guard rechaza con el mismo 409 antes de
confirmar y otra vez dentro de la transacción; sin migraciones; nada cambia en `src/Modules/Invoicing`.

Al criterio del implementador:

- Los mensajes exactos de `ConnectionHasInvoicesException` (en español, tuteando; el código no cambia) y si la excepción recibe el mensaje
  o tiene dos fábricas (`ForDelete`, `ForAccountChange`).
- Cómo `SeedInvoiceAsync` pone número e id del proveedor en los estados emitidos (parámetros opcionales o una sobrecarga), mientras las
  pruebas de hoy sigan iguales.
- Los nombres de los ayudantes de prueba (pausar, borrar, el `Setup`) y si se extraen los de candados a un archivo compartido de
  `Modules.Invoicing.IntegrationTests` en un commit `test:` aparte.
- Si arma una carrera para la recomprobación con candado de `SiigoCredentialChangeGuard.ResetConfigurationAsync`; si no, se nombra «sin
  prueba propia» en el cierre.
- El sabotaje exacto de cada prueba de caracterización, nombrado en el cierre.
- Si `ValidationErrorKeys.snapshot.txt`, `PermissionPolicyCoverageTests` o un catálogo de códigos piden cambio (lo dicen las pruebas).

**Requiere autorización del owner** (se registra en el cierre, no bloquea, decisión del 2026-12-06): ninguna prueba de
`tests/ArchitectureTests/` se modifica a propósito; sin referencias nuevas entre módulos (el puerto vive en Integrations y el adaptador en
Bootstrapper). La desviación del `PUT /integrations/connections/{id}` (§2) se nombra en el cierre y en la tarjeta del frontend.

Riesgo: medio (un candado nuevo en el borrado de conexiones y una regla nueva en la edición de credenciales de Siigo; el resto es separar
dos credenciales en Siigo y pruebas de lo que ya existe).
