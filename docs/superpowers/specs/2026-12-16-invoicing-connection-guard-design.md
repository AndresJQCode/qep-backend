# Facturación electrónica: límites del bloqueo de cambio de cuenta y del borrado de conexión con facturas

- Fecha: 2026-12-16
- Tarjeta: 525 — «[backend] Deuda: límites del bloqueo de cambio de cuenta y del borrado de conexión con facturas»
  (<https://trello.com/c/LPNaabZj>), viene de <https://trello.com/c/ytjdkgXF>
- Rama: `feature/invoicing-connection-guard` (worktree `qep-backend-worktrees/invoicing-connection-guard`, desde `develop` `a6f8c7e16`)
- Spec anterior: [`2026-12-15-electronic-invoices-provider-switch-design.md`](2026-12-15-electronic-invoices-provider-switch-design.md)
  (rebanada 5: el 409 `integrations.connection.has_invoices`, `IntegrationsConnectionInvoiceUsage` y la guarda de Siigo)
- Estado: plan cerrado (los specs no piden aprobación, decisión del owner del 2026-12-06). Corregido el 2026-12-16 tras el «Plan no
  aplica» de la tarea 2.1 (el proveedor ficticio de las pruebas listaba una conexión que no existe en Integraciones): §2 «Invariante»,
  §5, §6 y §7.

## 1. Qué y por qué

Copia literal del pedido (tarjeta):

> Pendientes:
> 1. Con facturas vigentes, rotar la clave de la MISMA cuenta de Siigo puede responder 409 `integrations.connection.has_invoices` si una
>    forma de pago guardada se desactivó en Siigo (`SiigoAccountChange.MustResetAsync` la cuenta como «otra cuenta»): no hay confirmación
>    que lo levante y el mensaje habla de otra cuenta — src/Bootstrapper/SiigoCredentialChangeGuard.cs,
>    src/Modules/Siigo/Modules.Siigo.Application/Settings/SiigoAccountChange.cs:61-97.
> 2. Borrar una conexión que no tiene empresa no toma ningún candado: si en esa ventana se le asigna empresa y se emite, la factura queda
>    apuntando a una conexión borrada — src/Bootstrapper/IntegrationsConnectionInvoiceUsage.cs (rama de `FindCompanyAsync` nulo).
> 3. El cambio de cuenta sólo se detecta si hay comprobante o formas de pago guardados: una conexión cuyo cambio de cuenta se confirmó
>    antes (o con ids iguales en la cuenta nueva) puede pasar el cambio y dejar facturas viejas consultándose con credenciales ajenas —
>    SiigoAccountChange.cs:65-96. Es un caso de datos históricos.
>
> Decisiones pendientes del owner: ninguna.

Criterios de aceptación (los de la tarjeta, tal cual):

- **CA-1.** Rotar la clave de la misma cuenta con una forma de pago desactivada guarda las credenciales, y cambiar de cuenta con facturas
  sigue respondiendo 409.
- **CA-2.** Borrar una conexión sin empresa mientras se le asigna empresa y se emite no deja facturas con una conexión borrada.
- **CA-3.** Una conexión con facturas vigentes y sin ids guardados no pierde la consulta de sus facturas al cambiar de cuenta, o queda
  documentado como límite.

Necesidad: https://trello.com/c/5uc6XOmg

Evidencia: API

(Cambia el comportamiento de dos rutas que ya existen, sin códigos nuevos: `PUT /integrations/connections/{connectionId}` y la carrera de
`PUT /invoicing/companies/{companyId}/provider` contra `DELETE /integrations/connections/{connectionId}`.)

### Lo verificado en el código (develop `a6f8c7e16`)

| Hecho | Dónde |
| --- | --- |
| H1. Con facturas vigentes, `SiigoCredentialChangeGuard.MustResetConfigurationAsync` llama a `ISiigoAccountChange.MustResetAsync(..., confirmed: true)` sólo para saber si es otra cuenta y, si da `true`, lanza `ConnectionHasInvoicesException` («…no se puede cambiar a otra cuenta»). Sin facturas pasa la confirmación tal cual. | `src/Bootstrapper/SiigoCredentialChangeGuard.cs` 39-68 |
| H2. `MustResetAsync` cuenta como distinta una forma de pago guardada que no viene en `ListPaymentTypesAsync`, y la lista sólo trae las activas: una forma de pago desactivada en la misma cuenta es un «mismatch» (el propio comentario lo dice). Sin fila o sin ids guardados devuelve `false` sin leer ninguna lista. | `src/Modules/Siigo/Modules.Siigo.Application/Settings/SiigoAccountChange.cs` 61-97 (comentario 85) |
| H3. `UpdateConnectionHandler` ya aplicó `connection.Update(...)` (secretos nuevos, en memoria y rastreados) **antes** de llamar a la guarda; la guarda corre fuera de la transacción y sólo `ResetConfigurationAsync` corre dentro. | `src/Modules/Integrations/Modules.Integrations.Application/UpdateConnection.cs` 99-128 |
| H4. `ISiigoApi.GetInvoiceAsync` (`GET /v1/invoices/{id}`) devuelve `Found`, `NotFound` o `Unrecognized`; las fallas transitorias y de credenciales lanzan como las demás lecturas. **`SiigoApiErrors.InvoiceNotFoundCodes` nace vacía**: hoy un 404 de Siigo sale siempre `Unrecognized` (y queda en `siigo.call_failures`), nunca `NotFound`. | `src/Modules/Siigo/Modules.Siigo.Application/ISiigoApi.cs` 103-121 y 177-180; `SiigoApiErrors.cs` 34-40; `src/Modules/Siigo/Modules.Siigo.Infrastructure/Api/SiigoApiClient.cs` 286-326 |
| H5. El token y las listas de Siigo se cachean por conexión **y huella de las credenciales** (`SiigoTokenCache.Fingerprint`): una lectura con la clave nueva no reusa el token de la anterior. | `src/Modules/Siigo/Modules.Siigo.Infrastructure/Api/SiigoTokenCache.cs` 32-53; `SiigoApiClient.cs` 373 |
| H6. «Emitida» (con id del proveedor) ya es una lista: `Created`, `Stamped` y `StampRejected` con `ProviderInvoiceId` (`Invoice.HasPdf`, `IsAnnulmentVerifiable`). `Pending` y `Unknown` no tienen id del proveedor. | `src/Modules/Invoicing/Modules.Invoicing.Domain/Invoice.cs` 114-130 |
| H7. `IntegrationsConnectionInvoiceUsage.HasInvoicesHoldingAssignmentAsync`: si la conexión tiene empresa toma `InvoicingAssignmentLock.Exclusive` y relee (412 si cambió); **si no tiene empresa no toma nada** y lee las facturas. | `src/Bootstrapper/IntegrationsConnectionInvoiceUsage.cs` 41-76 |
| H8. `AssignInvoicingProviderHandler` comprueba que algún proveedor liste la conexión (`OwnerAsync`, 422 `invoicing.assignment.connection_invalid`) **antes** de la transacción, con una lectura suelta; `AssignmentWriter` toma el exclusivo de la asignación y guarda por `InvoicingUnitOfWork`, que sostiene `CompanyReferenceLock` (compartido + existe) para la empresa. Nada protege la referencia a la **conexión**: `invoicing.company_providers.connection_id` no tiene FK. | `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingCompanies.cs` 193-257; `InvoicingAssignments.cs` 42-83; `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingUnitOfWork.cs` 74-102 |
| H9. El repo ya tiene el patrón para «borrar una fila contra quien le escribe una referencia sin FK»: `ReferenceLock` (compartido + `Exists` en el escritor, exclusivo + relectura en el borrado), con `CompanyReferenceLock`, `CustomerReferenceLock` y `SupplierReferenceLock`; un guardado con dos protocolos usa `ReferenceLock.SaveHoldingAsync(dbContext, grupos, …)`, ordenado por prefijo de clave. | `src/BuildingBlocks/BuildingBlocks.Infrastructure/ReferenceLock.cs`; `SupplierReferenceLock.cs`; `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsUnitOfWork.cs` 131-136; `.claude/rules/companies.md` 22-53 |
| H10. La emisión toma el compartido de la asignación antes de leerla y emite con la conexión de la asignación; sin asignación de esa conexión no hay factura con ella. | `.claude/rules/invoicing.md` 77-88 |
| H11. Una conexión sin comprobante guardado no puede emitir (`SiigoInvoicingFacts.MissingStepsAsync`): sin ids guardados no hay emisión en curso que proteger con esa conexión. | `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoicingFacts.cs` |
| H12. La única implementación real de `IInvoicingProvider` es `SiigoInvoicingProvider`, y lista sus conexiones de Integraciones (`SiigoInvoicingFacts.ListConnectionsAsync` → `ISiigoConnectionDirectory.ListByTenantAsync` → `IIntegrationConnections`). Todo lo demás que habla de la conexión de una asignación o de una factura ya la trata como fila de `integrations.connections`: la guarda del borrado (`IntegrationsConnectionInvoiceUsage`, en el `DeleteConnectionHandler` de Integrations) lee `invoicing.invoices.connection_id` con el id de la conexión de Integraciones; el purgador de Integrations borra esas filas (`TheIntegrationsPurgeDeletesConnectionsThatHaveInvoices`); la migración `InitialInvoicing` sólo copió asignaciones cuya conexión existe en `integrations.connections`. El puerto (`ListConnectionsAsync`, «lo que decide qué proveedor es dueño de una conexión») **no lo dice**. | `src/Bootstrapper/SiigoInvoicingProvider.cs` 41-45; `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoicingFacts.cs` 14-16; `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingPorts.cs` 49-51; spec `2026-12-15-invoicing-proveedor-por-empresa-design.md` (migración de Invoicing); `.claude/rules/invoicing.md` 95-101 |
| H13. El proveedor de pruebas `FakeInvoicingProvider` (sólo de `Modules.Invoicing.IntegrationTests`) lista una conexión `Guid.CreateVersion7()` que no existe en `integrations.connections`. `integrations.connections.provider_key` tiene un `CHECK` contra el catálogo (`CK_connections_provider_key`, `IntegrationProviders.All`), y el catálogo no tiene un segundo proveedor de facturación. | `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/FakeInvoicingProvider.cs` 26 y 42-43; `src/Modules/Integrations/Modules.Integrations.Infrastructure/Persistence/IntegrationsDbContext.cs` 59-60 y 76 |

## 2. Diseño

### Glosario

| Término | Nombre en código |
| --- | --- |
| **Facturación electrónica** (`Invoicing`) | módulo `Modules.Invoicing.*`; la factura es `Invoice`, su id en el proveedor `Invoice.ProviderInvoiceId` |
| **Proveedor de facturación** (`InvoicingProvider`) | `IInvoicingProvider`, `Invoice.ProviderKey` (`"siigo"`) |
| **Empresa** (`Company`) | `CompanyInvoicingProvider.CompanyId` (la asignación) |

«Conexión» (`IntegrationConnection`), «cuenta de Siigo» y «forma de pago» no están en `docs/glosario.md` y no se agregan: la conexión es de
Integraciones con nombre ya de contrato (`integrations.connection.*`), y los otros dos son de Siigo (`SiigoCredentials`,
`SiigoSettings.SavedPaymentTypeIds`). El glosario no se toca.

### Piezas, capa y patrón

| Pieza | Capa / módulo | Patrón |
| --- | --- | --- |
| `ISiigoAccountChange.HoldsAnyInvoiceAsync` (nuevo) | `Modules.Siigo.Application/Settings/SiigoAccountChange.cs` | Lectura al borde por `ISiigoApi.GetInvoiceAsync`, como `SiigoInvoicingOperations.LookupAsync` |
| `IConnectionIssuedInvoices` (nuevo, interfaz `internal` de Bootstrapper) implementado por `IntegrationsConnectionInvoiceUsage` | `src/Bootstrapper` | Adaptador con SQL crudo por nombre sobre `invoicing.invoices` (el mismo de H7); interfaz interna como `ISiigoGeographyLookup` |
| `SiigoCredentialChangeGuard`: con facturas vigentes decide por las facturas, no por los ids guardados | `src/Bootstrapper/SiigoCredentialChangeGuard.cs` | Guarda del adaptador; códigos ya existentes |
| `IntegrationConnectionReferenceLock` (nuevo) | `BuildingBlocks.Infrastructure` | `ReferenceLock` de una fila protegida (H9), como `SupplierReferenceLock` |
| `InvoicingUnitOfWork` sostiene también la referencia a la conexión al guardar una asignación | `Modules.Invoicing.Infrastructure/Persistence` | `ReferenceLock.SaveHoldingAsync` con dos grupos, como `QuotationsUnitOfWork` |
| `IntegrationsConnectionInvoiceUsage.HasInvoicesHoldingAssignmentAsync`, rama sin empresa: exclusivo de la referencia y relectura | `src/Bootstrapper` | Borrado con exclusivo + segunda consulta, como `DeleteSupplierHandler` / `CompaniesUnitOfWork.LockCompanyReferencesAsync` |
| Resumen de `IInvoicingProvider.ListConnectionsAsync`: el invariante (sólo comentario) | `Modules.Invoicing.Application/InvoicingPorts.cs` | Documentar el contrato del puerto (§ «Invariante») |
| `FakeInvoicingProvider` con una conexión real de Integraciones | `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests` | Doble del borde que cumple el contrato del puerto; siembra por servicios, como `LinkSiigoConnectionAsync` |

Nada cambia en rutas, cuerpos, permisos ni códigos de error. **Ninguna migración.**

### Pendientes 1 y 3: con facturas, la prueba es la factura

Hoy, con facturas vigentes, «otra cuenta» se infiere comparando los ids guardados (comprobante y formas de pago) con las listas de las
credenciales nuevas (H1, H2). Esa inferencia falla en los dos sentidos: una forma de pago desactivada en la misma cuenta parece otra cuenta
(pendiente 1) y una conexión sin ids, o con ids que coinciden, deja pasar otra cuenta (pendiente 3). Lo que la guarda protege es que **las
facturas emitidas sigan consultándose**; así que, con facturas, la pregunta pasa a ser exactamente esa: ¿las credenciales nuevas ven las
facturas de esta conexión?

```csharp
// Modules.Siigo.Application.Settings.ISiigoAccountChange (método nuevo)
/// <summary>Si la cuenta de <paramref name="credentials"/> tiene alguna de esas facturas (ids de Siigo), en el orden dado: la primera
/// que Siigo devuelve (<c>GET /v1/invoices/{id}</c>, <see cref="SiigoInvoiceLookup.Found"/>, anulada o no) responde <c>true</c> y no se
/// pregunta por las demás. <see cref="SiigoInvoiceLookup.NotFound"/> y <see cref="SiigoInvoiceLookup.Unrecognized"/> no prueban nada y
/// pasan a la siguiente; sin ninguna encontrada, <c>false</c>. Una falla transitoria o de credenciales sube tal cual: no se decide con
/// una lectura que no se pudo hacer. Nunca imprime ni guarda las credenciales.</summary>
Task<bool> HoldsAnyInvoiceAsync(
    SiigoCredentials credentials, IReadOnlyList<string> siigoInvoiceIds, CancellationToken cancellationToken);
```

```csharp
// src/Bootstrapper/IConnectionIssuedInvoices.cs (nuevo, internal)
/// <summary>Los ids en el proveedor de las facturas <b>emitidas</b> más recientes de una conexión: <c>Created</c>, <c>Stamped</c> o
/// <c>StampRejected</c> con <c>provider_invoice_id</c> (la lista de <c>Invoice.HasPdf</c>), del proveedor dado, de la más nueva a la más
/// vieja, a lo sumo <paramref name="limit"/>. Lectura suelta, sin candado.</summary>
internal interface IConnectionIssuedInvoices
{
    Task<IReadOnlyList<string>> ListLatestIssuedIdsAsync(
        Guid tenantId, Guid connectionId, string providerKey, int limit, CancellationToken cancellationToken);
}
```

El SQL vive en `IntegrationsConnectionInvoiceUsage` (la misma clase y el mismo acoplamiento por nombre con `invoicing.invoices`):
`SELECT provider_invoice_id AS "Value" FROM invoicing.invoices WHERE tenant_id = … AND connection_id = … AND provider_key = … AND
status IN ('Created', 'Stamped', 'StampRejected') AND provider_invoice_id IS NOT NULL ORDER BY created_at DESC LIMIT …`.

`SiigoCredentialChangeGuard.MustResetConfigurationAsync` (recibe además `IConnectionIssuedInvoices issuedInvoices`), para Siigo con usuario y
clave:

1. **Sin facturas vigentes** (`HasInvoicesAsync` `false`): el camino de hoy, sin cambio (`MustResetAsync` con la confirmación tal cual;
   `SiigoAccountChangedException` sin confirmación; con ella, `true` y `ResetConfigurationAsync` vuelve a mirar con el candado).
2. **Con facturas vigentes:** ya no se compara ningún id guardado.
   - `ids = ListLatestIssuedIdsAsync(tenantId, connectionId, IntegrationProviders.Siigo.Key, limit: 3)`.
   - `ids` vacío (sólo hay facturas `Pending` o `Unknown`, saliendo o por confirmar, sin id en Siigo): **409**
     `ConnectionHasInvoicesException` con un mensaje que lo diga (p. ej. «Esta conexión tiene facturas saliendo o por confirmar: espera a
     que terminen o resuélvelas antes de cambiar sus credenciales.»). No hay con qué probar que la cuenta es la misma, y un reenvío de una
     `Unknown` con credenciales ajenas duplicaría un documento legal en otra cuenta.
   - `HoldsAnyInvoiceAsync(credenciales nuevas, ids)` `true`: **la misma cuenta**: devuelve `false` (se guardan las credenciales, la
     configuración no se toca, ninguna confirmación hace falta; aunque una forma de pago guardada esté desactivada → **CA-1**).
   - `false`: **409** `ConnectionHasInvoicesException` (p. ej. «Esta conexión tiene facturas emitidas que estas credenciales no ven en
     Siigo: no se puede cambiar a otra cuenta.»), sin importar la confirmación → **CA-1** (segunda mitad) y **CA-3**.
3. `ResetConfigurationAsync` no cambia: sólo se llega con `true`, que sólo sale del camino 1, y ahí vuelve a mirar las facturas con el
   candado de la asignación antes de borrar.

**Por qué tres facturas:** con `send_to_dian` apagado (de fábrica, `siigo.md`) una factura creada se puede borrar en Siigo; una sola borrada
no debe trabar la rotación de la clave de la misma cuenta. Tres lecturas como máximo y sólo en el camino que rechaza; la primera encontrada
corta.

**Por qué `Unrecognized` no prueba nada (H4):** hoy un 404 de otra cuenta llega como `Unrecognized`, no como `NotFound`. Tratarlo como «misma
cuenta» abriría justo el hueco que la tarjeta cierra; como falla, frenaría todo cambio de cuenta con un error de Siigo. Queda en
`siigo.call_failures` (operación `InvoiceRead`), que es de donde se llena `InvoiceNotFoundCodes`.

**Por qué no se leen las credenciales guardadas para comparar (H3):** la guarda corre después de `connection.Update(...)`; resolver la
conexión desde la guarda puede devolver la entidad rastreada con los secretos nuevos. La decisión usa sólo las credenciales nuevas y las
facturas, que no dependen de eso.

**Límites que quedan (se documentan en `.claude/rules/siigo.md` y en el cierre; CA-3 los admite):**

- **Facturas que ya eran de otra cuenta** (datos históricos: un cambio de cuenta confirmado antes de esta guarda). Si las tres facturas
  emitidas más recientes de la conexión ya no se ven con sus credenciales de hoy, ningún cambio de credenciales pasa (ni siquiera rotar la
  clave de la cuenta actual): las nuevas no las ven. La salida es crear otra conexión y pasar la empresa a ella
  (`PUT /invoicing/companies/{id}/provider`); la conexión vieja conserva sus facturas. Esas facturas ya estaban sin consulta antes de este
  cambio: nada se pierde que no estuviera perdido.
- **Sin facturas vigentes**, la comparación de ids de hoy sigue siendo la única señal: una conexión sin ids guardados que cambia de cuenta
  pasa sin aviso. No deja facturas sin consulta (no hay facturas) y no puede tener una emisión en curso (sin comprobante no emite, H11).

### Pendiente 2: borrar una conexión sin empresa contra una asignación

La carrera: el `DELETE` lee «sin empresa» (sin candado, H7); en paralelo un `PUT …/provider` comprueba la conexión (H8, todavía existe),
asigna y confirma; una emisión lee la asignación y guarda su factura; el `DELETE` confirma después. La factura queda con una conexión
borrada.

Se cierra con el patrón del repo para referencias sin FK (H9), tomando a la **conexión** como fila protegida:

```csharp
// BuildingBlocks.Infrastructure/IntegrationConnectionReferenceLock.cs (nuevo)
/// <summary>El ReferenceLock de una conexión de Integraciones: serializa su borrado contra quien le escribe una referencia sin FK (la
/// asignación de Facturación electrónica, invoicing.company_providers.connection_id). Orden y aislamiento en ReferenceLock. La consulta
/// de existencia lee integrations.connections por nombre.</summary>
public static class IntegrationConnectionReferenceLock
{
    public static readonly ReferenceLock Protocol = new(
        "integration connection",
        "integrations.connection-reference",
        (tenantId, connectionId) =>
            $"SELECT EXISTS (SELECT 1 FROM integrations.connections WHERE tenant_id = {tenantId} AND id = {connectionId}) AS \"Value\"");
}
```

- **El escritor** (`InvoicingUnitOfWork.SaveHoldingCompanyReferencesAsync`, renombrable a `SaveHoldingReferencesAsync`): además del grupo de
  `CompanyReferenceLock` de hoy, un grupo de `IntegrationConnectionReferenceLock` con `(TenantId, ConnectionId)` de cada fila
  `CompanyInvoicingProvider` agregada o modificada **con** `ConnectionId` (las mismas filas que ya toman el de la empresa), y se guarda con
  `ReferenceLock.SaveHoldingAsync(dbContext, grupos, ct)`. Si la conexión ya no existe: `InvoicingDomainException` con
  `InvoicingErrorCodes.AssignmentConnectionInvalid` (422 `invoicing.assignment.connection_invalid`, el código que el `PUT` ya da cuando
  ningún proveedor lista la conexión) y el campo `ConnectionId` en `errors`. Nada se guarda.
- **El borrado** (`HasInvoicesHoldingAssignmentAsync`, rama sin empresa): toma `IntegrationConnectionReferenceLock.Protocol.Exclusive`
  y **vuelve a leer la empresa en sentencia aparte**. Si ahora tiene empresa (una asignación confirmó mientras esperaba):
  `RequestConcurrencyException("concurrency.conflict", …)`, 412, el mismo de la rama con empresa cuando la conexión cambia de dueña. Si
  sigue sin empresa: lee las facturas como hoy. La rama **con** empresa no cambia.
- **Por qué 412 y no tomar entonces el candado de la asignación:** el escritor toma asignación → referencia de la conexión; si el borrado
  tomara referencia de la conexión → asignación, dos peticiones podrían abrazarse (`40P01`). Con el 412 nadie toma la asignación después
  de la referencia de la conexión.
- **Orden sin ciclo:** escritor: asignación exclusiva → referencia de la empresa → referencia de la conexión (orden por prefijo de clave:
  `companies.` < `integrations.`) → filas del proveedor (espejo de Siigo). Borrado: ranuras de bots (`ConnectionSlotsLock`) → asignación
  exclusiva (con empresa) **o** referencia de la conexión exclusiva (sin empresa). La emisión no toma la referencia de la conexión: emite
  con la conexión de una asignación ya guardada, que sólo existe si el escritor ganó (H10).
- **Lo que garantiza (CA-2):** si el borrado toma el exclusivo primero, la asignación espera y al despertar ve la conexión borrada (422);
  sin asignación no hay emisión con esa conexión. Si la asignación toma el compartido primero, el borrado espera, ve la empresa y responde
  412 sin borrar; desde ahí, un borrado nuevo va por la rama con empresa, que ya ve la factura de una emisión en curso
  (`ADeleteWaitsForAnIssueInCourseAndSeesItsInvoice`).

### Invariante: la conexión de un proveedor de facturación es una conexión de Integraciones

El escritor exige que la conexión de la asignación exista en `integrations.connections` (`IntegrationConnectionReferenceLock.Protocol.Exists`).
Eso no inventa una regla: la hace explícita. Ya la daban por hecha la única implementación real del puerto, la guarda del borrado, el
purgador y la migración inicial (H12); sin ella, la pendiente 2 no tendría arreglo, porque el borrado que se serializa es el de una conexión
de Integraciones. El puerto no lo decía (H12) y el proveedor ficticio de las pruebas lo rompía (H13): con el segundo grupo de
`InvoicingUnitOfWork`, todo `PUT …/provider` hacia su conexión daba 422 `invoicing.assignment.connection_invalid` (24 rojas en seis clases).

Decisión:

- **Producción:** el resumen de `IInvoicingProvider.ListConnectionsAsync` dice el invariante: «cada conexión listada es una conexión de
  Integraciones del tenant (`integrations.connections`); su borrado, su purga y la referencia de la asignación se apoyan en eso». Sólo
  comentario: ningún comportamiento ni firma cambia.
- **Pruebas:** el doble se corrige para que lo cumpla. `FakeInvoicingProvider` deja de inventar su id: su conexión la crea el harness con los
  servicios de Integraciones (repositorio, cifrado y unidad de trabajo), como `InvoicingApiHarness.LinkSiigoConnectionAsync`, y el doble
  lista ese id. Como el `CHECK` del catálogo no admite una clave `fake` (H13), la fila usa un proveedor del catálogo que **ningún**
  `IInvoicingProvider` lista (`IntegrationProviders.ExternalApi`, con dirección `https://facturas.example.test` y una clave centinela); a
  Invoicing no le importa con qué proveedor del catálogo se creó: el dueño lo decide quien la lista (`OwnerAsync`). Antes de que el harness
  la enlace, `ListConnectionsAsync` del doble lanza `InvalidOperationException`: olvidar el enlace falla fuerte y no como un 422.

**Por qué no es un atajo** (`atajos.md`: «sembrar datos para esconder un problema de producción»): el problema no es de producción. Ningún
proveedor real lista una conexión fuera de Integraciones (H12), y el 422 que vieron las pruebas es exactamente el que debe dar una asignación
a una conexión que no existe en Integraciones (la mitad del escritor de CA-2 lo afirma). El defecto estaba en el doble, que modelaba un
proveedor que el sistema no admite; un doble que no cumple el contrato del borde no prueba nada. La siembra pasa por los servicios de
Integraciones (no SQL a mano), no relaja ninguna validación de producción, y el invariante queda escrito en el puerto y en
`.claude/rules/invoicing.md`, donde lo verá quien agregue un segundo proveedor.

**Descartado: exigir la fila sólo a los proveedores «de Integraciones»** (un `bool` o un método nuevo en `IInvoicingProvider` que diga si sus
conexiones viven en Integraciones, y el escritor que tome el candado sólo para ellos). Cambia el puerto y la arquitectura para un proveedor que
no existe; dejaría a la guarda del borrado, al purgador y a `invoicing.invoices.connection_id` sin dueño para ese caso hipotético (¿quién
protege su borrado?), y la pendiente 2 quedaría cerrada sólo «para Siigo». Si algún día llega un proveedor cuyas conexiones no son de
Integraciones, ese spec decide su protocolo de borrado; hoy sería código para las pruebas.

### Interpretaciones (no son desviación; se nombran en el cierre)

1. `PUT /integrations/connections/{id}` de una conexión de Siigo **con facturas vigentes**: la misma cuenta pasa aunque los ids guardados no
   cuadren; otra cuenta es 409 `integrations.connection.has_invoices` aunque los ids cuadren o no haya; con sólo facturas `Pending`/`Unknown`
   también es 409 (mensaje propio). Mismo código: no cambia el contrato.
2. Con facturas vigentes y la misma cuenta, la configuración guardada no se borra aunque una forma de pago esté desactivada en Siigo: la
   emisión con esa forma de pago la rechaza Siigo como hoy.
3. La carrera del `PUT …/provider` contra el borrado responde 422 `invoicing.assignment.connection_invalid`, y la del `DELETE` contra una
   asignación 412 `concurrency.conflict`: códigos y status que esas rutas ya declaran. La ruta vieja de Siigo, que escribe por el mismo
   `AssignmentWriter`, hereda el 422 en esa carrera.
4. Un `GET /v1/invoices/{id}` sin reconocer durante la guarda deja su fila en `siigo.call_failures`, como cualquier lectura de factura.

### Alternativas descartadas

- **Camino corto (pendiente 1): que la comparación ignore las formas de pago faltantes, o una lista de «formas de pago desactivadas».** No
  arregla la pendiente 3 y cambia lo que el asistente avisa sin facturas; el id ausente puede ser de otra cuenta.
- **Camino corto: un flag nuevo en el cuerpo («es la misma cuenta») o que `confirmSiigoAccountChange` levante el 409 con facturas.**
  Contrato nuevo y deja la decisión en quien edita, que no puede saber si las facturas se seguirán viendo.
- **Comparar también con las credenciales guardadas (si tampoco las ven, nada se pierde).** Arreglaría el límite histórico, pero la guarda
  corre con la entidad ya modificada (H3): exigiría cambiar el puerto `IConnectionCredentialChangeGuard` de Integrations para pasarle las
  credenciales anteriores. Más contrato para datos históricos sin conteo; queda documentado como límite.
- **Agregar los ids de las facturas a `IConnectionInvoiceUsage`.** Integrations no usa esos ids; la interfaz interna de Bootstrapper los
  deja donde se usan.
- **Llamar a `SiigoInvoicingOperations.LookupAsync`.** Resuelve las credenciales guardadas de la conexión, no las nuevas.
- **Camino corto (pendiente 2): tomar en la rama sin empresa un candado nuevo «por conexión» con `pg_advisory_xact_lock` a mano y hacer que
  el `PUT` lo tome en el handler.** Repite a mano lo que `ReferenceLock` ya hace, y un escritor que no pase por el handler se lo saltaría
  (`companies.md`: el candado va en la unidad de trabajo).
- **Una FK `invoicing.company_providers.connection_id` → `integrations.connections`.** Cruza esquemas de módulos sin precedente entre
  Invoicing e Integrations, frenaría al purgador de la eliminación de la empresa (que borra conexiones directo) y daría un 500 sin código
  hasta traducirlo; además la regla del `Up` pide no tocar datos y las asignaciones con conexiones ya borradas existen («conexión que ya no
  existe», `AssignmentStep.CheckOpenInvoices`).
- **Que el borrado sin empresa tome el candado de la asignación de cualquier empresa del tenant.** Serializa todo el tenant y no sabe a
  qué empresa irá la conexión.

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| `HoldsAnyInvoiceAsync` | `SiigoInvoicingOperations.LookupAsync` (`src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoicingOperations.cs` 300-312: `switch` sobre `SiigoInvoiceLookup`) |
| `IConnectionIssuedInvoices` | `src/Bootstrapper/SiigoGeographyLookup.cs` (interfaz `internal` de Bootstrapper con su implementación) |
| Su SQL | `IntegrationsConnectionInvoiceUsage.HasInvoicesAsync` (`src/Bootstrapper/IntegrationsConnectionInvoiceUsage.cs` 30-39) |
| La guarda con facturas | `src/Bootstrapper/SiigoCredentialChangeGuard.cs` 59-67 (la rama de hoy que reemplaza) |
| `IntegrationConnectionReferenceLock` | `src/BuildingBlocks/BuildingBlocks.Infrastructure/SupplierReferenceLock.cs` |
| Dos grupos en un guardado | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsUnitOfWork.cs` 125-140 |
| Exclusivo + relectura en el borrado | `src/Modules/Suppliers/Modules.Suppliers.Infrastructure/Persistence/SuppliersUnitOfWork.cs` 38 y la rama con empresa del propio adaptador (`IntegrationsConnectionInvoiceUsage.cs` 50-59) |
| Registro | `src/Bootstrapper/Registration/IntegrationsRegistration.cs` 86-87 |
| Pruebas unitarias de Siigo | `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoAccountChangeTests.cs` (`ListsApi`, `ATransientFailureReadingTheListsReachesTheCallerUntouched`) |
| Pruebas unitarias de la guarda | `tests/Bootstrapper/Bootstrapper.UnitTests/SiigoCredentialChangeGuardTests.cs` (`RecordingChange`, `FakeInvoiceUsage`) |
| Integración del cambio de cuenta | `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoAccountChangeApiTests.cs` (`ArrangeConfiguredAsync`, `InsertCreatedInvoiceSql`, `AssertNothingChangedAsync`, `ASiigoOutageReadingTheListsSavesNothing`) |
| Carreras del borrado | `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/DeleteConnectionWithInvoicesApiTests.cs` (`HoldAsync`, `IsWaitingAsync`, `ADeleteThatWaitedWhileTheConnectionMovedToAnotherCompanyIsAConflict`); `.claude/rules/companies.md` 67-69 |
| Evidencia del `PUT …/provider` | `InvoicingWorld.PutProviderAsync` (`InvoicingApiHarness.cs` 469) con `tests/Shared/ApiEvidence.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (todos los códigos son existentes:
  `integrations.connection.has_invoices`, `invoicing.assignment.connection_invalid`, `concurrency.conflict`); la autoridad es el código
  (H1-H11); **ningún `Up` que borre datos: no hay migraciones**; commits con `Session:` y `Co-Authored-By:`; nada a `main` ni push.
- `CLAUDE.md` § Convenciones del backend: ningún status a mano (`ResourceConflictException`, `InvoicingDomainException`,
  `RequestConcurrencyException`, mapeados en `ApiExceptionHandler`); aislamiento de tenant (todo SQL nuevo filtra por `tenant_id`);
  traducir y leer otras tablas va en Infrastructure/Bootstrapper, nunca en Application; BFF: el 409 lleva un mensaje legible y el código que
  la pantalla ya traduce.
- `CLAUDE.md` § Gotchas generales: `.cs` con la herramienta de edición; `dotnet build | tail` esconde el exit code; rutas absolutas del
  worktree y `git status --short` también en el checkout principal; `Api.exe` bloquea la integración.
- `CLAUDE.md` § Ejecución por bloques y § Verificación: dos bloques, un implementador cada uno, un commit por tarea; RED de compilación con
  la salida del build; integración filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`, `-e DOCKER_HOST=npipe://./pipe/kiri`); la
  clase completa una vez por bloque; el gate lo corre quien cierra la rama.
- `.claude/rules/companies.md` 22-69: el candado va en la **unidad de trabajo** del escritor (`ReferenceLock.SaveHoldingAsync`), el borrado
  toma el exclusivo y relee en sentencia aparte; varios protocolos en un guardado se sostienen juntos ordenados por prefijo; las pruebas de
  la carrera toman el candado a mano en otra conexión y esperan en `pg_locks`, nunca lo simulan.
- `.claude/rules/invoicing.md` 64-101: registro legal; orden sin ciclo del candado de la asignación (se amplía con la referencia de la
  conexión); «una conexión con facturas vigentes no se borra ni cambia de cuenta» (se precisa cómo se decide «otra cuenta»).
- `.claude/rules/siigo.md` 24-29: las dos credenciales y el 409 del cambio de cuenta; ninguna prueba llama a Siigo (`FakeSiigoApi`);
  `send_to_dian` nunca se prende en la siembra.
- `.claude/rules/sql-entre-modulos.md` (entrada de `IntegrationsConnectionInvoiceUsage`, 197; `CompanyReferenceLock.Protocol.Exists`,
  60-63): dos acoplamientos nuevos por nombre (`invoicing.invoices.provider_invoice_id, provider_key, created_at` desde Bootstrapper;
  `integrations.connections (tenant_id, id)` desde Invoicing) con la prueba que los amarra.
- `.claude/rules/pruebas-y-entorno-local.md`: lógica en `*.UnitTests`; Postgres sólo para base o HTTP; Kiri en Windows.
- `qcode-dev-ai/docs/atajos.md`: camino largo; dobles sólo en el borde (`FakeSiigoApi`, el proxy de `ISiigoApi`; en las unitarias de la
  guarda, los puertos como ya hacen las vecinas); sin pruebas tautológicas (esperados literales: `"integrations.connection.has_invoices"`,
  `"invoicing.assignment.connection_invalid"`, `"concurrency.conflict"`, `"24446"`, `"5101"`, `"seed-invoice"`).
- `qcode-dev-ai/docs/evidencia.md`: `Evidencia: API`; cada `.json` nombrado en «Pasos», dejado por una prueba automática en
  `TestResults/evidencia/` con `ApiEvidence.WriteAsync`, contrato `{ prueba, peticion, respuesta }`, sólo datos de seed.

## 5. Archivos

Producción:

- `src/Modules/Siigo/Modules.Siigo.Application/Settings/SiigoAccountChange.cs` (cambia): `ISiigoAccountChange.HoldsAnyInvoiceAsync` y su
  implementación.
- `src/Bootstrapper/IConnectionIssuedInvoices.cs` (nuevo): la interfaz interna.
- `src/Bootstrapper/IntegrationsConnectionInvoiceUsage.cs` (cambia): implementa `IConnectionIssuedInvoices`; rama sin empresa con el
  exclusivo de la referencia de la conexión y la relectura; su resumen dice los dos acoplamientos y el orden de candados.
- `src/Bootstrapper/SiigoCredentialChangeGuard.cs` (cambia): con facturas decide por `HoldsAnyInvoiceAsync`; resumen con los límites.
- `src/Bootstrapper/Registration/IntegrationsRegistration.cs` (cambia): `IConnectionIssuedInvoices` resuelto a la misma instancia scoped de
  `IntegrationsConnectionInvoiceUsage`.
- `src/BuildingBlocks/BuildingBlocks.Infrastructure/IntegrationConnectionReferenceLock.cs` (nuevo): el protocolo.
- `src/BuildingBlocks/BuildingBlocks.Infrastructure/ReferenceLock.cs` (cambia, sólo comentario): nombra el protocolo nuevo en la lista.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingUnitOfWork.cs` (cambia): el segundo grupo al guardar una
  asignación con conexión.
- `src/Modules/Integrations/Modules.Integrations.Application/ConnectionInvoiceUsage.cs` (cambia, sólo comentario):
  `HasInvoicesHoldingAssignmentAsync` también serializa contra una asignación cuando la conexión no tiene empresa (412).
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingPorts.cs` (cambia, sólo comentario): el invariante en el resumen de
  `IInvoicingProvider.ListConnectionsAsync` (§2 «Invariante»).

Documentación y reglas:

- `README.md` (cambia): en el `PUT` de una conexión de Siigo con facturas, cómo se decide «otra cuenta» y el 409 con facturas por
  confirmar; en el `DELETE`, el 412 de la carrera con una asignación.
- `.claude/rules/siigo.md` (cambia): el criterio por facturas, las tres lecturas, `Unrecognized` no prueba, los dos límites y la salida
  (otra conexión).
- `.claude/rules/invoicing.md` (cambia): el orden de candados con la referencia de la conexión; la rama sin empresa del borrado; el
  invariante «la conexión de un proveedor de facturación es una conexión de Integraciones» y, para las pruebas, que un proveedor ficticio
  enlaza su conexión por el harness (con un proveedor del catálogo que ningún `IInvoicingProvider` liste) en vez de inventar el id.
- `.claude/rules/sql-entre-modulos.md` (cambia): la entrada de `IntegrationsConnectionInvoiceUsage` suma `provider_invoice_id`,
  `provider_key` y `created_at`; entrada nueva para `IntegrationConnectionReferenceLock.Protocol.Exists`.
- `.claude/rules/companies.md` (cambia, una línea): `InvoicingUnitOfWork` sostiene dos protocolos.

Pruebas:

- `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoAccountChangeTests.cs` (cambia): `HoldsAnyInvoiceAsync`; el proxy `ListsApi` responde
  `GetInvoiceAsync`.
- `tests/Bootstrapper/Bootstrapper.UnitTests/SiigoCredentialChangeGuardTests.cs` (cambia): los casos con facturas se reescriben (su caso
  cambia); el doble de facturas implementa también `IConnectionIssuedInvoices`; `RecordingChange` implementa `HoldsAnyInvoiceAsync`.
- `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoAccountChangeApiTests.cs` (cambia): tres pruebas nuevas, la de «otra cuenta con
  facturas» con el 404 explícito, una de falla de Siigo.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/DeleteConnectionWithInvoicesApiTests.cs` (cambia): las dos mitades de la
  carrera sin empresa.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/FakeInvoicingProvider.cs` (cambia): sin `Guid.CreateVersion7()`; la conexión
  la enlaza el harness y, sin enlazar, `ListConnectionsAsync` lanza; el resumen dice por qué (§2 «Invariante»).
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingApiHarness.cs` (cambia): un solo helper que crea la conexión del
  proveedor ficticio por los servicios de Integraciones (como `LinkSiigoConnectionAsync`) y se la entrega al doble; mejor si
  `InvoicingWorld` lo hace al crearse cuando recibe el doble, para que ninguna clase lo repita.
- Las clases que arman el proveedor ficticio, **sólo si su `Setup` necesita cambiar** para usar el helper (si `InvoicingWorld` lo resuelve,
  no se tocan): `InvoiceProviderPinningTests.cs`, `ProviderSwitchConcurrencyApiTests.cs`, `ElectronicInvoicesApiTests.cs`,
  `MultiProviderInvoiceBatchesApiTests.cs`, `ProviderSwitchApiTests.cs`, `SecondProviderInvoicingTests.cs`, todas en
  `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/`. Ninguna afirmación suya cambia.

## 6. Pasos

Dos bloques, un implementador cada uno, en orden; cada tarea es un commit. RED de compilación con la salida del build, sin contenedores;
integración filtrada por nombre; la clase completa una vez al final del bloque. Datos sólo de seed y del harness (la conexión «Siigo
principal», la cuenta `api@siigo-test.example.co`, las claves centinela `clave-…-SENTINEL`, el comprobante `24446`, la forma de pago `5101`,
la factura `seed-invoice` / `FV-1-123`; en Invoicing, «Café La Montaña SAS», «Distribuidora Norte SAS», «Siigo principal» y «Siigo norte»).
`send_to_dian` nunca se prende.

**Evidencia.** Cada prueba con archivo lo deja con `ApiEvidence.WriteAsync("<archivo>.json", request, body, response)` (en Siigo, el
parámetro `evidence:` de `World.EditCredentialsAsync`; en Invoicing, el de `DeleteConnectionAsync` o `PutProviderAsync` +
`ApiEvidence.WriteAsync`), en `<raíz del worktree>/TestResults/evidencia/`, con el contrato `{ prueba, peticion, respuesta }` de
`C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.36.0/docs/evidencia.md`. Nombres sólo con letras ASCII minúsculas,
dígitos, `_` y `.`.

### Bloque 1: con facturas, la prueba es la factura (pendientes 1 y 3)

**Tarea 1.1: `HoldsAnyInvoiceAsync` (Siigo).** Primero, en `SiigoAccountChangeTests` (el proxy `ListsApi` contesta `GetInvoiceAsync` con
lo que la prueba diga por id y registra con qué credenciales e ids se le preguntó):

- `TheAccountThatHoldsAnInvoiceIsTheSame`: `["inv-1"]` contesta `Found(Annulled: false, "Draft")` → `true`.
- `AnAnnulledInvoiceStillProvesTheAccount`: `Found(Annulled: true, null)` → `true`.
- `TheFirstHeldInvoiceAnswersAndTheRestAreNotAsked`: `["inv-3", "inv-2", "inv-1"]`, `inv-3` `Unrecognized(404)` e `inv-2` `Found` → `true`;
  se preguntó por `inv-3` e `inv-2` con las credenciales recibidas, y no por `inv-1` (es la llamada al borde, `atajos.md`).
- `InvoicesTheAccountDoesNotRecognizeProveNothing`: todas `NotFound` o `Unrecognized(404)` → `false`.
- `ATransientFailureLookingUpAnInvoiceReachesTheCallerUntouched`: `GetInvoiceAsync` lanza `ServiceUnavailableException("siigo.unavailable", …)`
  → la misma excepción sube.

RED: no compila (`HoldsAnyInvoiceAsync` no existe); se pega la salida. Cambio: el método en la interfaz y en `SiigoAccountChange`.

**Tarea 1.2: la guarda decide por las facturas (pendientes 1 y 3, unitarias).** En `SiigoCredentialChangeGuardTests` (el doble de facturas
tiene `HasInvoices` y `LatestIssued`; `RecordingChange` tiene `Holds` y registra las llamadas a `HoldsAnyInvoiceAsync`). Las dos pruebas de
hoy con facturas (`AnotherAccountOnAConnectionWithInvoicesIsRefusedEvenUnconfirmed`, `TheSameAccountOnAConnectionWithInvoicesGoesOnAsToday`)
se reemplazan por:

- `TheSameAccountWithInvoicesSavesEvenWhenItsSavedIdsDoNotMatch` (**CA-1**): `HasInvoices = true`, `LatestIssued = ["inv-9"]`,
  `Holds = true`, `RecordingChange { Result = true }` (la comparación diría «otra cuenta»), `confirmed: false` → devuelve `false`, sin
  excepción y `Resets == 0`; `HoldsAnyInvoiceAsync` recibió `new SiigoCredentials(ConnectionId, "api@empresa.test", "clave-SENTINEL")` y
  `["inv-9"]`.
- `AnotherAccountWithInvoicesIsRefusedEvenConfirmed` (`[Theory]` `confirmed` `true`/`false`; **CA-1** y **CA-3**): `Holds = false`,
  `RecordingChange { Result = false }` (la comparación diría «misma cuenta», como sin ids guardados) → `ConnectionHasInvoicesException` con
  `Code == "integrations.connection.has_invoices"`; `Resets == 0`.
- `WithOnlyInvoicesInFlightTheCredentialsAreRefused`: `HasInvoices = true`, `LatestIssued = []` → `ConnectionHasInvoicesException` con el
  mismo código; `HoldsAnyInvoiceAsync` no recibió llamadas (borde: no se llamó a Siigo).
- Siguen: `WithoutInvoicesTheConfirmationIsPassedThrough` y las de otro proveedor / sin usuario o clave (constructor con el doble nuevo).

RED: no compila (constructor y `IConnectionIssuedInvoices`); se pega la salida. Cambio: `IConnectionIssuedInvoices`, su implementación en
`IntegrationsConnectionInvoiceUsage` (SQL de §2), el registro y la guarda (§2).

**Tarea 1.3: por HTTP (CA-1, CA-3).** En `SiigoAccountChangeApiTests` (cliente y `World` de hoy; facturas con `InsertCreatedInvoiceSql` o una
variante para `Unknown` sin `provider_invoice_id` ni `number`):

| Prueba | Qué afirma | Evidencia |
| --- | --- | --- |
| `RotatingTheKeyOfTheSameAccountWithADeactivatedPaymentTypeSavesIt` (**CA-1**) | `ArrangeConfiguredAsync`; `/v1/payment-types` sin `5101` (desactivada), `/v1/document-types` con `24446`; factura `Created` `seed-invoice`; `/v1/invoices/seed-invoice` 200 `{"id":"seed-invoice","annulled":false}`. `EditCredentialsAsync("clave-rotada-SENTINEL")` sin confirmación → 200; la versión de la conexión subió; la configuración intacta (versión, `24446`, `5101` en crédito y por defecto); ninguna auditoría `siigo.settings.account_reset` | `siigo_same_account_key_rotation_with_invoices.json` |
| `AnAccountChangeWithInvoicesAndNoSavedIdsIsRefused` (**CA-3**) | Conexión sin comprobante ni formas de pago guardados (sólo el `GET …/settings` que crea la fila, o sin fila); `SwitchToAnotherAccount`; factura `Created` `seed-invoice`; `/v1/invoices/seed-invoice` 404 → `EditCredentialsAsync("clave-otra-cuenta-SENTINEL", confirm: true)` → 409 `integrations.connection.has_invoices`; versión de la conexión y usuario sin cambio | `siigo_account_change_with_invoices_and_no_saved_ids.json` |
| `ACredentialsChangeWithOnlyInvoicesInFlightIsRefused` | `ArrangeConfiguredAsync`, listas de la misma cuenta; sólo una factura `Unknown` sin id → `EditCredentialsAsync("clave-rotada-SENTINEL")` → 409 `integrations.connection.has_invoices`; `AssertNothingChangedAsync`; ninguna llamada a `/v1/invoices/…` en `FakeSiigoApi` | `siigo_credentials_change_with_invoices_in_flight.json` |
| `ASiigoOutageLookingUpTheInvoiceSavesNothing` | Factura `Created`; `/v1/invoices/seed-invoice` 503 → la respuesta que da hoy `ASiigoOutageReadingTheListsSavesNothing` para una falla de Siigo (mismo status y código); `AssertNothingChangedAsync` | — |
| `AnAccountChangeOnAConnectionWithInvoicesIsRefusedAndKeepsEverything` (existe) | Sin cambio de lo que afirma; sólo registra `/v1/invoices/seed-invoice` 404 explícito (hoy lo da el «No stub» de `FakeSiigoApi`) | `siigo_account_change_with_invoices.json` (existe) |

RED: con 1.1 y 1.2 hechas las nuevas ya pasarían, así que **se escriben y se corren primero contra la guarda de `develop`** (antes del
commit de 1.2, o con `git stash` de la guarda): `RotatingTheKey…` da 409, `AnAccountChangeWithInvoicesAndNoSavedIds…` da 200 y
`ACredentialsChangeWithOnlyInvoicesInFlight…` da 200; se pegan las tres salidas. Si el implementador prefiere el orden 1.3 → 1.2, mejor.
GREEN con la guarda nueva.

Antes de cerrar el bloque se busca con `Grep` toda prueba que edite credenciales de una conexión de Siigo con facturas (`EditCredentials`,
`integrations/connections/` con `PUT` en `tests/Modules/Invoicing` y `tests/Modules/Siigo`) y se corre filtrada.

Al cerrar el bloque: `Modules.Siigo.UnitTests` y `Bootstrapper.UnitTests` completas; `SiigoAccountChangeApiTests` completa;
`SiigoLayerTests`.

### Bloque 2: el borrado sin empresa contra una asignación (pendiente 2)

**Tarea 2.1: el protocolo, el escritor y el borrado (CA-2).** Primero, en `DeleteConnectionWithInvoicesApiTests` (el mundo de hoy: el café
con «Siigo principal», «Siigo norte» sin empresa):

| Prueba | Qué afirma | Evidencia |
| --- | --- | --- |
| `AnAssignmentThatWaitedForTheDeleteOfItsConnectionIsRefused` (**CA-2**, mitad del escritor) | La prueba hace de borrado: en su transacción toma `pg_advisory_xact_lock` de `IntegrationConnectionReferenceLock.Protocol.KeyFor(tenant, NorthConnection)` y borra la fila de `integrations.connections`; `PutProviderAsync(NorthCompany, NorthConnection, "\"0\"")` queda en fila (`IsWaitingAsync` con esa clave); la prueba confirma → el `PUT` responde 422 `invoicing.assignment.connection_invalid` con `errors.ConnectionId`; ninguna fila de `invoicing.company_providers` con `NorthConnection`; ninguna factura con `NorthConnection` | `assign_provider_after_connection_deleted.json` |
| `ADeleteOfAConnectionWithoutCompanyThatWaitedForAnAssignmentIsAConflict` (**CA-2**, mitad del borrado) | La prueba hace de asignación: en su transacción toma `pg_advisory_xact_lock_shared` de la misma clave e inserta la fila de `invoicing.company_providers` (`NorthCompany`, `'siigo'`, `NorthConnection`); `DeleteConnectionAsync(NorthConnection)` queda en fila; la prueba confirma → 412 `concurrency.conflict`; `GET` de la conexión 200 | `delete_connection_during_assignment.json` |

RED: no compila (`IntegrationConnectionReferenceLock` no existe); se pega la salida. Para el rojo de comportamiento, con el protocolo ya
creado y sin tocar el escritor ni el adaptador: la primera falla en «the PUT did not wait» (y da 200) y la segunda en «the DELETE did not
wait» (y da 204); se pegan las dos. Cambio: el protocolo, el segundo grupo de `InvoicingUnitOfWork` y la rama sin empresa del adaptador
(§2). Las dos quedan en verde, y siguen en verde las de hoy de la clase (`ADeleteWaitsForAnIssueInCourseAndSeesItsInvoice`,
`ADeleteThatWaitedWhileTheConnectionMovedToAnotherCompanyIsAConflict`, `DeletingAConnectionWithoutInvoicesDeletesItAsToday`).

Estas dos pruebas amarran por nombre, contra el esquema migrado, `integrations.connections (tenant_id, id)` (la del escritor) y la relectura
de `invoicing.company_providers` (la del borrado): lo dice la entrada de `sql-entre-modulos.md`.

**Avance (2026-12-16).** Hechos y que se conservan, sin descartar ninguno: bloque 1 (`58996057b` 1.1, `04976684b` 1.2, `ab4f2ab49` 1.3, en
verde), `3f505797b` (prueba de Siigo de las tres facturas más recientes, del cierre del bloque 1) y `b4941698a` (tarea 2.1: protocolo,
escritor, rama sin empresa y sus dos pruebas). El código de producción de `b4941698a` es el que pide §2 y no se revierte; lo que falta es
que el doble de las pruebas cumpla el invariante (§2 «Invariante»).

**Tarea 2.1b: el proveedor ficticio enlaza una conexión de Integraciones.** Commit `test(invoicing): …` aparte (más el comentario del
puerto en `InvoicingPorts.cs`, que puede ir en el mismo commit o en uno `docs(invoicing):`).

- RED: ya existe y es la salida literal de la corrida que reportó el «Plan no aplica»: 24 rojas por 422
  `invoicing.assignment.connection_invalid` en `InvoiceProviderPinningTests`, `ProviderSwitchConcurrencyApiTests`,
  `ElectronicInvoicesApiTests`, `MultiProviderInvoiceBatchesApiTests`, `ProviderSwitchApiTests` y `SecondProviderInvoicingTests`. Se pega
  en el reporte de la tarea con una línea por prueba (si no quedó guardada, se vuelve a correr filtrada una de cada clase antes del cambio).
- Cambio: `FakeInvoicingProvider` y el helper de `InvoicingApiHarness` (§5), y el resumen del puerto.
- GREEN: las seis clases, completas, una a la vez. Las 5 `53300 too many clients` se esperan como cascada de las esperas rotas; si
  alguna sigue después del arreglo, se diagnostica (qué prueba deja conexiones abiertas) y se reporta: **no** se sube `max_connections` ni se
  bajan los hilos para esconderla sin causa.
- Siguen en verde, filtradas, las dos de 2.1 (`AnAssignmentThatWaitedForTheDeleteOfItsConnectionIsRefused`,
  `ADeleteOfAConnectionWithoutCompanyThatWaitedForAnAssignmentIsAConflict`).

**Tarea 2.2: corridas del bloque y documentación.** Sin pruebas nuevas.

El gate (`test-feature.ps1`) **no** corre estas clases (su dry-run sólo avisa «Integrations: cambió producción y no corre ninguna prueba de
integración» y «Cambio transversal: conviene la corrida completa»), y el segundo grupo de `InvoicingUnitOfWork` corre en **todo** guardado
de una asignación. Por eso, antes del gate y como parte del bloque, corren completas, **una clase a la vez** (nunca dos corridas de
integración en paralelo; `-e DOCKER_HOST=npipe://./pipe/kiri`, `-- xUnit.MaxParallelThreads=4`), todas las clases de integración que asignan
por el `AssignmentWriter` (por `PUT …/provider`, `AssignAsync` o la ruta vieja de Siigo) o usan un proveedor ficticio:

- En `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/`: `DeleteConnectionWithInvoicesApiTests`, `InvoicingCompaniesApiTests`,
  `InvoicingCompanyReferenceLockApiTests`, `InvoicingConcurrencyApiTests`, `InvoicingOpenInvoicesApiTests`, `InvoicingTenantDataPurgerTests`,
  `ElectronicInvoicesApiTests`, `ElectronicInvoicesParityApiTests`, `InvoiceProviderPinningTests`, `MultiProviderInvoiceBatchesApiTests`,
  `ProviderSwitchApiTests`, `ProviderSwitchConcurrencyApiTests`, `SecondProviderInvoicingTests`. (Son las que hoy llaman a
  `PutProviderAsync`/`AssignAsync` o crean `FakeInvoicingProvider`; antes de correr, un `Grep` de esos tres nombres en el proyecto confirma
  que no apareció otra.)
- En `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/`: `SiigoInvoicingCompatibilityApiTests` (la ruta vieja escribe por el mismo
  `AssignmentWriter`) y `SiigoAccountChangeApiTests` (la guarda del bloque 1, que comparte `IntegrationsConnectionInvoiceUsage`).
- Sin contenedores: `InvoicingLayerTests`, `IntegrationsLayerTests` y `SiigoLayerTests` (`tests/ArchitectureTests/`), y
  `Modules.Invoicing.UnitTests` y `Bootstrapper.UnitTests` completas.

Cada clase se reporta con su línea de resultado (`Passed!`/`Failed!`, conteos). Una roja que no sea de la rama se demuestra corriéndola
contra `develop`. Después, en un commit `docs:` aparte: `README.md` y las cuatro reglas de §5 (con el invariante en `invoicing.md`).
Quien cierra la rama corre después el gate como siempre y nombra en el cierre estas corridas, porque el gate no las cubre.

**Cobertura:** CA-1 → 1.2 (`TheSameAccountWithInvoicesSaves…`, `AnotherAccountWithInvoicesIsRefused…`) y 1.3 (`RotatingTheKey…`, la que ya
existe de otra cuenta); CA-2 → 2.1 (las dos mitades) más la que ya existe de la rama con empresa; CA-3 → 1.2 (`AnotherAccount…` con la
comparación en «misma cuenta») y 1.3 (`AnAccountChangeWithInvoicesAndNoSavedIds…`), con los límites de §2 documentados en `siigo.md`.

**Evidencia esperada** (la dejan las pruebas al correr, en `<raíz del worktree>/TestResults/evidencia/`, por `ApiEvidence.WriteAsync`):

- Bloque 1: `siigo_same_account_key_rotation_with_invoices.json`, `siigo_account_change_with_invoices_and_no_saved_ids.json`,
  `siigo_credentials_change_with_invoices_in_flight.json`, `siigo_account_change_with_invoices.json`.
- Bloque 2: `assign_provider_after_connection_deleted.json`, `delete_connection_during_assignment.json`.

## 7. Atajos prohibidos

- Hacer que `MustResetAsync` ignore formas de pago faltantes, o una lista de «desactivadas», para pasar CA-1; o un flag nuevo en el cuerpo
  del `PUT`, o que `confirmSiigoAccountChange` levante el 409 con facturas.
- Tratar `Unrecognized` (o una falla de Siigo) como «misma cuenta», o atrapar la falla transitoria para seguir.
- Resolver desde la guarda las credenciales guardadas de la conexión (`ISiigoConnectionDirectory`, `IIntegrationConnections`) para
  compararlas: corre con la entidad ya modificada (H3).
- Llamar a `SiigoInvoicingOperations.LookupAsync` o a otra operación que use las credenciales guardadas.
- Agregar ids del proveedor a `IConnectionInvoiceUsage` de Integrations, o SQL a `invoicing.*` desde `Modules.Siigo.Application` o
  `Modules.Integrations.Application`.
- Un `pg_advisory_xact_lock` a mano en `InvoicingUnitOfWork`, en el handler del `PUT` o en el adaptador en vez de
  `IntegrationConnectionReferenceLock.Protocol`; tomar el compartido sólo en el handler.
- En la rama sin empresa, tomar el candado de la asignación después del de la referencia de la conexión, o atrapar `40P01` y reintentar.
- Una FK, una migración o un índice nuevo para cerrar la carrera; borrar o soltar asignaciones o facturas.
- Un código de error nuevo (el 409, el 422 y el 412 son los que esas rutas ya dan).
- Tocar `tests/ArchitectureTests/`.
- Para el proveedor ficticio: un `Guid` inventado; una fila insertada en `integrations.connections` con SQL a mano o saltándose el `CHECK`;
  agregar una clave `fake` (o cualquier proveedor de pruebas) a `IntegrationProviders` o al `CHECK`; una fila con la clave `siigo` (Siigo
  también la listaría y el dueño quedaría ambiguo); repetir la siembra en cada clase en vez de un helper del harness.
- Exigir la fila sólo a algunos proveedores (un flag o un método nuevo en `IInvoicingProvider`), saltarse el segundo grupo cuando la
  conexión «no es de Integraciones», o atrapar el 422 en las pruebas; borrar, `Skip` o reescribir las afirmaciones de las clases rojas.
- Subir `max_connections` o bajar el paralelismo para que desaparezca un `53300` sin saber qué lo causa.
- Revertir `b4941698a` o mover el candado fuera de `InvoicingUnitOfWork` para que las clases rojas pasen.
- Dar por cubiertas las clases de 2.2 con el gate: no las corre.
- Pruebas tautológicas (el esperado calculado con la misma regla de la guarda) o con dobles fuera del borde; simular el candado o
  `IConnectionInvoiceUsage` en las pruebas de la carrera; «probar» la espera con `Task.Delay` solo.
- Saltarse el RED o escribir la prueba después del código; dejar commiteado un `git stash` o un sabotaje.
- Evidencia tomada a mano.
- Datos reales en un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

Decisiones tomadas en este spec (no se reabren sin motivo escrito): con facturas la decisión es `HoldsAnyInvoiceAsync` con las credenciales
nuevas sobre las tres emitidas más recientes, sin comparar ids; `Unrecognized` no prueba; sólo `Pending`/`Unknown` es 409; el límite
histórico queda documentado; `IntegrationConnectionReferenceLock` en el escritor (unidad de trabajo) y el exclusivo + relectura + 412 en la
rama sin empresa del borrado; sin migraciones; ningún código nuevo; la conexión de un proveedor de facturación es una conexión de
Integraciones (escrito en el puerto y en `invoicing.md`), y el proveedor ficticio lo cumple en vez de cambiar el puerto.

Al criterio del implementador:

- Los mensajes exactos de los 409 (en español, tuteando, sin decir «otra cuenta» en el de facturas por confirmar) y si
  `SiigoCredentialChangeGuard` tiene una fábrica por mensaje.
- El nombre del método de `InvoicingUnitOfWork` y el mensaje del 422 («Esta conexión ya no existe.» o el que ya usa `OwnerAsync`).
- El `subject` en inglés del protocolo (para los mensajes de sus excepciones) y si el límite `3` es una constante con nombre en la guarda.
- Cómo arma `SiigoAccountChangeApiTests` la conexión sin ids (un `Arrange…` nuevo o parámetros de `ArrangeConfiguredAsync`) y la variante
  `Unknown` del SQL de la factura.
- El orden de 1.2 y 1.3 (lo que importa es el rojo literal de las tres de HTTP contra la guarda de `develop`).
- Si `ValidationErrorKeys.snapshot.txt` o un catálogo de códigos pide cambio (lo dicen las pruebas).
- La forma del helper del proveedor ficticio (en `InvoicingWorld.CreateAsync` o un método aparte) y, si `ExternalApi` tuviera algún efecto
  al crearse que estorbe, otro proveedor del catálogo que ningún `IInvoicingProvider` liste (nunca `siigo`), con el motivo en el commit.

**Requiere autorización del owner** (se registra en el cierre, no bloquea, decisión del 2026-12-06): ninguna prueba de
`tests/ArchitectureTests/` se modifica a propósito; sin referencias nuevas entre módulos (Invoicing ya referencia
`BuildingBlocks.Infrastructure`, y el protocolo nuevo vive ahí como los demás).

Riesgo: medio (un candado nuevo en el guardado de toda asignación con conexión y otra regla para decidir «otra cuenta» en la edición de
credenciales de Siigo; ningún contrato ni migración cambia).
