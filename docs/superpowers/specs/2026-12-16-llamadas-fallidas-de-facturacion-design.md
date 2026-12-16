# Facturación electrónica: llamadas fallidas de cualquier Proveedor de facturación (rebanada 6 de 7)

- Fecha: 2026-12-16
- Tarjeta: 509 — «[backend] Facturación electrónica: llamadas fallidas de cualquier proveedor» (https://trello.com/c/F05jHfjR)
- Rama: `feature/invoicing-call-failures` (worktree `qep-backend-worktrees/invoicing-call-failures`, desde `develop` `a6f8c7e16`, que ya
  trae la rebanada 5)
- Spec anterior: [`2026-12-15-electronic-invoices-provider-switch-design.md`](2026-12-15-electronic-invoices-provider-switch-design.md)
  (rebanada 5)
- Estado: plan cerrado (los specs no piden aprobación, decisión del owner del 2026-12-06)

## 1. Qué y por qué

Copia literal del pedido (tarjeta):

> **Qué y por qué.** El registro de llamadas fallidas pasa al módulo común y dice de qué proveedor es cada una.
> Necesidad: https://trello.com/c/5uc6XOmg. Rebanada 6 de 7.
>
> **Prototipo:** https://claude.ai/artifact/HU3wRGeDbtNrDJuCZhvn8X, mesa `11-despues-fallas`.
>
> **Contrato aprobado por el owner** (2026-12-15, https://trello.com/c/5uc6XOmg): bajo `/api/v1/tenants/{tenantId}`, con
> `invoicing.calls.read`.
> - `GET /invoicing/call-failures` (propuesto) → la página de hoy de `/siigo/call-failures` (`items`, `total`, `page`, `pageSize`) con sus
>   mismos filtros, más `provider` (la clave) como filtro opcional.
> - Cada falla suma `provider: { key, name }` (nunca nulo) y `siigoInvoiceId` pasa a `providerInvoiceId`.
> - `GET /invoicing/call-failures/{id}` (propuesto) → el detalle de hoy con los mismos dos cambios.
> - Lo que no cambia: 7 días de retención, sólo se guardan fallas, y las rutas `/siigo/call-failures` hasta la rebanada 7.
>
> **Términos:** Proveedor de facturación (`InvoicingProvider`): Servicio externo con el que una Empresa emite sus facturas. Evitar:
> proveedor, a secas. (nuevo)
>
> **Verificado en el código (develop):** `Modules.Siigo.Application/CallFailures/SiigoCallFailureDtos.cs`; el `curl` guardado enmascara el
> token y la `access_key`, y la respuesta lleva datos del cliente.
>
> **Criterios de aceptación:**
> - Una falla de Siigo y una del proveedor ficticio de las pruebas salen juntas, cada una con su proveedor, y el filtro las separa.
> - Ninguna credencial de ningún proveedor queda guardada ni sale en la respuesta: cada uno declara qué enmascara y una prueba lo comprueba.
> - Las fallas ya guardadas de Siigo se conservan al migrar y siguen venciendo a los 7 días.
>
> **Fuera de esta rebanada:** cambiar el texto de los motivos. **Habilita:** https://trello.com/c/brIUN8GD. **Decisiones pendientes del
> owner:** ninguna.

Criterios de aceptación (los de la tarjeta, tal cual, numerados para citarlos):

- **CA-1.** Una falla de Siigo y una del proveedor ficticio de las pruebas salen juntas, cada una con su proveedor, y el filtro las separa.
- **CA-2.** Ninguna credencial de ningún proveedor queda guardada ni sale en la respuesta: cada uno declara qué enmascara y una prueba lo
  comprueba.
- **CA-3.** Las fallas ya guardadas de Siigo se conservan al migrar y siguen venciendo a los 7 días.

Prototipo: https://claude.ai/artifact/HU3wRGeDbtNrDJuCZhvn8X, mesa `11-despues-fallas`

Necesidad: https://trello.com/c/5uc6XOmg

Evidencia: API

Fuera de esta rebanada (no se adelanta): retirar `/siigo/call-failures`, `siigo.calls.read`, las fachadas viejas, `ISiigoInvoicing`,
`SiigoInvoicingGateway`, `SiigoLegacyCodes` y los alias de `InvoicingAccess` (rebanada 7, tarjeta 511), y cambiar el texto de los motivos
(`reason`).

### Lo verificado en el código (develop `a6f8c7e16`)

- **H1.** La tabla vive en `siigo.call_failures` (`AddSiigoCallFailures`, 2026-11-21): `id`, `tenant_id`, `connection_id`, `operation`
  (varchar 40, nombre de `SiigoCallOperation`), `method`, `path`, `status`, `reason`, `idempotency_key`, `siigo_invoice_id`, `request_curl`
  (text), `response_body` (text), `subject_id`, `trace_id`, `occurred_at`; índices `PK_call_failures`, `IX_call_failures_tenant_occurred`
  (`tenant_id`, `occurred_at desc`) e `IX_call_failures_occurred`. Sin llaves foráneas.
- **H2.** La escribe `SiigoApiClient.RecordAsync` por el puerto `ISiigoCallFailureLog` (Siigo.Application), implementado por
  `SiigoCallFailureLog` (Siigo.Infrastructure): `DbContext` propio, tenant del `IExecutionContext` (sin tenant no escribe), no propaga sus
  errores, y cada escritura borra hasta `ExpiryBatchSize` (200) filas de más de `RetentionDays` (7) días, de todos los tenants. Una
  llamada buena nunca se guarda.
- **H3.** El `curl` lo arma `SiigoCurl.Build` (internal, Siigo.Infrastructure): el header `Authorization` sale `Bearer <TOKEN>` y el campo
  `"access_key"` del cuerpo, `"<ACCESS_KEY>"`. Lo amarran `SiigoApiClientTests` y `SiigoNoLeakTests` (busca el token y la clave centinela
  en `siigo.call_failures`).
- **H4.** Las rutas `GET …/siigo/call-failures` y `…/{id}` (`SiigoEndpoints`, política `siigo.calls.read` o su equivalente
  `invoicing.calls.read`) despachan `ListSiigoCallFailuresHandler` y `GetSiigoCallFailureHandler`, que autorizan con `SiigoAuthorization`
  y leen `ISiigoCallFailureRepository`. Filtros de texto validados por `ListSiigoCallFailuresValidator` (`operation` = nombre de
  `SiigoCallOperation` sin mayúsculas, `status` 100–599, `from`/`to` ISO 8601 en UTC, `page`/`pageSize` enteros); paginado
  `SiigoCallFailurePaging` (25, máximo 100, `MaxPage`). Detalle de otro tenant o vencido: 404 `siigo.call_failure.not_found`.
- **H5.** `invoicing.calls.read` ya existe con su política (`InvoicingRegistration`) y la migración `GrantInvoicingPermissions` se lo dio a
  todo rol con `siigo.calls.read`; los roles de fábrica ya lo traen (`AuthorizationRegistration`). Nadie lo consulta todavía:
  `InvoicingAccessRegistrationTests.OnlyTheIssuePermissionAcceptsTheOldOne` fija que no tiene alias, y `invoicing.md` deja «el de
  `calls.read`» a esta tarjeta.
- **H6.** El precedente de mover tablas de Siigo a Invoicing es `MoveInvoicesFromSiigo` (`ALTER TABLE … SET SCHEMA`, `RENAME COLUMN
  siigo_invoice_id TO provider_invoice_id`, `ADD COLUMN provider_key … DEFAULT 'siigo'` y `DROP DEFAULT`, guardas que sólo abortan, `Down`
  con guarda de filas de otro proveedor) más la migración vacía de Siigo `HandInvoicesToInvoicing`, que sólo actualiza su snapshot. La
  amarra `InvoiceMoveMigrationTests`.
- **H7.** El precedente de las rutas viejas que responden desde Invoicing es `SiigoInvoicingGateway` (Bootstrapper, `ISiigoInvoicing`):
  la fachada de Siigo autoriza con lo suyo, el gateway despacha el caso de uso neutro, mapea al DTO viejo y traduce los códigos
  `invoicing.*` con `SiigoLegacyCodes` (`SiigoLegacyCodesTests` exige el gemelo de cada código nuevo).
- **H8.** Los purgadores: `SiigoTenantDataPurger` lista y borra `siigo.call_failures`; `InvoicingTenantDataPurger` no tiene la tabla.
- **H9.** `InvoiceBatchPaging` (Invoicing, internal) tiene los mismos valores que `SiigoCallFailurePaging`, y su comentario dice que la
  copia de Siigo se va «cuando las llamadas fallidas lleguen aquí».
- **H10.** `IInvoicingProvider` lo implementan `SiigoInvoicingProvider` (Bootstrapper) y cinco dobles de prueba
  (`FakeInvoicingProvider`, `FakeProvider`, `ScriptedProvider`, `SendingProvider`, `Provider`). El nombre de una fila de un proveedor que
  ya no está registrado sale con su clave (`InvoiceDtoReader.ProviderRefOf`, `InvoiceSupport.ProviderRefOf`).
- **H11.** `InvoicingLayerTests.InvoicingSourceNeverNamesSiigo`: ningún archivo de `src/Modules/Invoicing` fuera de `Migrations/` contiene
  «siigo», sin distinguir mayúsculas.

## 2. Diseño

### Glosario

Términos de la tarjeta, tal cual: **Proveedor de facturación** (`InvoicingProvider`): Servicio externo con el que una Empresa emite sus
facturas. Evitar: proveedor, a secas. Ya está en `docs/glosario.md`; no cambia.

Nombres en código de esta tarjeta (no son términos del glosario): la falla es `InvoicingCallFailure`; lo que cada Proveedor de
facturación declara es `InvoicingCallFailureProfile` (sus operaciones y lo que enmascara) con `InvoicingCredentialMask`. En textos para
personas y comentarios se dice «Proveedor de facturación», nunca «proveedor» a secas.

### El contrato, campo por campo

`GET /api/v1/tenants/{tenantId}/invoicing/call-failures?page&pageSize&provider&operation&status&from&to` (política
`invoicing.calls.read`):

```json
{
  "items": [
    {
      "id": "…", "occurredAt": "…",
      "provider": { "key": "siigo", "name": "Siigo" },
      "operation": "InvoiceCreate", "method": "POST", "path": "v1/invoices", "status": 400, "reason": "http_400",
      "idempotencyKey": "…", "providerInvoiceId": null, "traceId": "…"
    }
  ],
  "total": 1, "page": 1, "pageSize": 25
}
```

`GET …/invoicing/call-failures/{id}`: los mismos campos más `requestCurl` y `responseBody`. Errores: 403 `authorization.denied` o
`tenancy.module_not_enabled`; 422 `validation.failed` con `errors.<campo>`; 404 `invoicing.call_failure.not_found`.

### Piezas, capa y patrón

| Pieza | Capa / módulo | Patrón del repo |
| --- | --- | --- |
| `InvoicingCallFailure` (entidad append-only, mismos topes que hoy más `ProviderKey` de 40 y `ProviderInvoiceId` de 100) | `Modules.Invoicing.Domain` | Entidad de registro con `Fit` y `ToString` sin datos, como `SiigoCallFailure` |
| `InvoicingErrorCodes.CallFailureNotFound = "invoicing.call_failure.not_found"` | `Modules.Invoicing.Domain` | Códigos estables; su gemelo en `SiigoLegacyCodes` |
| `InvoicingCallFailureProfile(IReadOnlyList<string> Operations, IReadOnlyList<InvoicingCredentialMask> Masks)` y `InvoicingCredentialMask(string Credential, string Placeholder)`; miembro nuevo `InvoicingCallFailureProfile CallFailures { get; }` de `IInvoicingProvider` | `Modules.Invoicing.Application` (`InvoicingProviderContracts.cs`, `InvoicingPorts.cs`) | Lo que el Proveedor de facturación declara por el puerto, como `Name` y `Timings` |
| `InvoicingCallFailureReport` y el puerto `IInvoicingCallFailureLog` (`RecordAsync`, no propaga errores) | `Modules.Invoicing.Application` (`InvoicingPorts.cs`) | Puerto de escritura que llaman los adaptadores, como `ISiigoCallFailureLog` |
| `IInvoicingCallFailureRepository` (sólo lectura, sin tracking, todo por `tenant_id`) | `Modules.Invoicing.Application` (`InvoicingPorts.cs`) | Repositorio por agregado |
| `ListInvoicingCallFailuresQuery`/`Validator`/`Handler`, `GetInvoicingCallFailureQuery`/`Handler`, `InvoicingCallFailureFilters`, DTOs | `Modules.Invoicing.Application/CallFailures/` | CQ propio; doble capa de autorización con `InvoicingAccess`; filtros de texto con validador (422 con campo) |
| `InvoicingPaging` (lo que hoy es `InvoiceBatchPaging`, movido y renombrado) | `Modules.Invoicing.Application` | Una clase de paginado por módulo |
| `InvoicingCallFailureLog`, `InvoicingCallFailureRepository`, mapeo en `InvoicingDbContext`, purga | `Modules.Invoicing.Infrastructure` | Calco de `SiigoCallFailureLog` y su repositorio; `ITenantDataPurger` |
| Migración `MoveCallFailuresFromSiigo` (Invoicing) y `HandCallFailuresToInvoicing` (Siigo, vacía) | Migraciones | Calco de `MoveInvoicesFromSiigo` y `HandInvoicesToInvoicing` |
| `InvoicingCallFailureEndpoints` | `Modules.Invoicing.Api` | Grupo de rutas con su política, como `ElectronicInvoiceEndpoints` |
| `SiigoInvoicingCallFailureLog : ISiigoCallFailureLog` (traduce el reporte de Siigo al de Invoicing con la clave de Siigo) | `src/Bootstrapper` | Adaptador que une un puerto de Siigo con uno de Invoicing, como `SiigoInvoicingGateway` |
| `SiigoInvoicingProvider.CallFailures` (las operaciones de `SiigoCallOperation` y las dos máscaras) | `src/Bootstrapper` | El adaptador del puerto |
| `SiigoCallFailureMasks` (constantes públicas: `AuthorizationHeader`, `TokenPlaceholder = "Bearer <TOKEN>"`, `AccessKeyField = "access_key"`, `AccessKeyPlaceholder = "<ACCESS_KEY>"`), que usa `SiigoCurl` | `Modules.Siigo.Application` | Una sola fuente para lo que se enmascara y lo que se declara |
| Fachadas viejas `ListSiigoCallFailuresHandler` y `GetSiigoCallFailureHandler` → `ISiigoInvoicing.ListCallFailuresAsync`/`GetCallFailureAsync` → `SiigoInvoicingGateway` | Siigo.Application y Bootstrapper | Las rutas viejas responden desde Invoicing (H7) |

**Escritura.** `SiigoApiClient` no cambia: sigue llamando `ISiigoCallFailureLog`. Lo que cambia es quién lo implementa: el adaptador de
Bootstrapper `SiigoInvoicingCallFailureLog`, que arma `InvoicingCallFailureReport(ProviderKey: IntegrationProviders.Siigo.Key,
Operation: report.Operation.ToString(), ProviderInvoiceId: report.SiigoInvoiceId, …resto igual)` y llama `IInvoicingCallFailureLog`.
`InvoicingCallFailureLog` es `SiigoCallFailureLog` con la clave del Proveedor de facturación: contexto propio, tenant y sujeto del
`IExecutionContext` (sin tenant no escribe), `Activity.Current?.Id` como `TraceId`, `CancellationToken` del llamador, no propaga sus
errores (log `Error` sin datos del cliente, con clave, operación y método), y después de guardar borra hasta 200 filas de más de 7 días de
**todos** los tenants y de **todos** los Proveedores de facturación (así vencen también las movidas, CA-3). Las constantes
`RetentionDays = 7` y `ExpiryBatchSize = 200` pasan a esta clase. Un Proveedor de facturación nuevo escribe por el mismo puerto.

**Lo que cada Proveedor de facturación declara (CA-2).** `IInvoicingProvider.CallFailures` es un miembro abstracto: un proveedor nuevo no
compila sin declararlo. `InvoicingCallFailureProfile` rechaza en su constructor (`ArgumentException`) una lista vacía de operaciones o de
máscaras, una operación en blanco o de más de 40, y una máscara con credencial o marcador en blanco: todo Proveedor de facturación habla
con credenciales, y uno que no declara qué enmascara no puede registrarse sin que algo falle. La declaración tiene dos usos: valida el
filtro `operation` y es lo que las pruebas de CA-2 recorren (para cada proveedor registrado y cada máscara, el marcador está en lo
guardado y el valor real no está en ninguna parte). Siigo declara `Enum.GetNames<SiigoCallOperation>()` y
`[("Authorization", "Bearer <TOKEN>"), ("access_key", "<ACCESS_KEY>")]` desde `SiigoCallFailureMasks`, la misma fuente de `SiigoCurl`.
El enmascarado sigue siendo del adaptador de cada proveedor (Invoicing no sabe armar ni leer un `curl`).

**Lectura.** `ListInvoicingCallFailuresHandler`, en este orden: `InvoicingAuthorization.EnsureAsync(executionContext, tenantModules,
access, tenantId, InvoicingPermissions.CallsRead)` (403); `ListInvoicingCallFailuresValidator` (422: `status`, `from`, `to`, `page`,
`pageSize` como hoy; `provider` y `operation` de hasta 40 caracteres); `InvoicingCallFailureFilters.Resolve(providers, provider,
operation)` (422 con campo, `ValidationException([new ValidationFailure("provider" | "operation", …)])`, precedente
`ApiKeyRequestFilter.ParseResult`): `provider` tiene que ser la clave de un Proveedor de facturación registrado (sin mayúsculas; se busca
con la clave declarada) y `operation` una de las operaciones declaradas por el filtrado o, sin él, por alguno registrado (sin mayúsculas;
se busca con el nombre declarado); después el repositorio, de la más nueva a la más vieja (`occurred_at desc, id desc`), con
`InvoicingPaging`. Cada fila sale con `InvoiceDtoReader.ProviderRefOf(row.ProviderKey)`: nunca nulo, y un proveedor que ya no está se
nombra con su clave. `GetInvoicingCallFailureHandler` autoriza igual y busca por tenant e id; `GetInvoicingCallFailureQuery` tiene un
`string? Provider` opcional que la ruta nueva no llena (siempre `null`) y que el gateway viejo llena con la clave de Siigo: una fila de otro
proveedor es el mismo 404 `invoicing.call_failure.not_found`, que el gateway traduce a `siigo.call_failure.not_found`.

**Ruta vieja.** Sigue igual por fuera. `ListSiigoCallFailuresHandler` autoriza con `SiigoAuthorization` y valida con
`ListSiigoCallFailuresValidator` (los dos, como hoy), pasa la operación a su nombre canónico (`Enum.Parse<SiigoCallOperation>(…,
ignoreCase: true).ToString()`) y llama `ISiigoInvoicing.ListCallFailuresAsync(tenantId, operation, status, from, to, page, pageSize)`;
el gateway despacha `ListInvoicingCallFailuresQuery` con `Provider = IntegrationProviders.Siigo.Key` y mapea a `SiigoCallFailurePageDto`
(`ProviderInvoiceId` → `SiigoInvoiceId`, sin `provider`). Una fila de otro Proveedor de facturación nunca sale por la ruta vieja. Para que
un rol que sólo tiene `siigo.calls.read` (las pruebas viejas de `SiigoCallFailuresApiTests` lo usan así, con sólo el módulo `siigo`
prendido) no pierda el acceso, se registra `InvoicingAccessAlias(InvoicingPermissions.CallsRead, SiigoPermissions.CallsRead)`; el alias
de módulo `siigo` ya existe. La política de la ruta nueva es sólo `invoicing.calls.read`, igual que las rutas neutras de facturas.

**Migración (CA-3).** `MoveCallFailuresFromSiigo` (Invoicing), como `MoveInvoicesFromSiigo`, en un bloque `DO $$`:

- `Up` (`MoveSql`): si `invoicing.call_failures` ya existe, no hace nada (repetible). Si `siigo.call_failures` no existe, `RAISE EXCEPTION`
  («Siigo debe migrar antes que Invoicing…»). `ALTER TABLE siigo.call_failures SET SCHEMA invoicing`; `RENAME COLUMN siigo_invoice_id TO
  provider_invoice_id` (mismo tipo y valores); `ADD COLUMN provider_key character varying(40) NOT NULL DEFAULT 'siigo'` y `ALTER COLUMN
  provider_key DROP DEFAULT`. Los tres índices y la llave se mueven con la tabla y conservan su nombre. **No borra ni pisa nada**: mueve,
  renombra una columna sin tocar sus valores y agrega una con `DEFAULT` (llena las filas existentes sin `UPDATE`, igual que el precedente).
- `Down` (`RevertSql`, sólo rollback manual): aborta con el conteo si hay filas con `provider_key <> 'siigo'` (quedarían como de Siigo);
  si no, `DROP COLUMN provider_key`, `RENAME COLUMN provider_invoice_id TO siigo_invoice_id` y `SET SCHEMA siigo`. Devuelve todas las filas.
- `HandCallFailuresToInvoicing` (Siigo): sin operaciones en `Up` ni `Down`; sólo saca la entidad del snapshot de Siigo (EF propondría
  `DropTable`).
- **No es aditiva: rompe al código anterior** (un pod viejo escribiría y leería `siigo.call_failures`, que ya no está). Se despliega con
  corte, como `MoveInvoicesFromSiigo` (`build-y-despliegue.md`). No hay tabla vieja que retire la rebanada 7: la tabla se mueve, no se
  copia.

**Purga.** `InvoicingTenantDataPurger` suma `("invoicing", "call_failures")` y su `DELETE … WHERE tenant_id`; `SiigoTenantDataPurger`
los quita. El conteo de la vista previa no cambia (las fallas no se cuentan).

**Paginado.** `InvoiceBatchPaging` se mueve a `InvoicingPaging.cs` con ese nombre (mismos valores, más `TryDate` con
`DateTimeStyles.AssumeUniversal`) y lo usan tandas y fallas; `SiigoCallFailurePaging` se borra (la ruta vieja ya no pagina por su lado).

**Lo que sale de Siigo:** `SiigoCallFailure` (dominio), `ISiigoCallFailureRepository`, `SiigoCallFailureRepository`,
`SiigoCallFailureLog`, el mapeo y el `DbSet` en `SiigoDbContext`, `SiigoCallFailurePaging` y los `From(SiigoCallFailure)` de los DTO
viejos. Quedan: `SiigoCallOperation` (la usan el cliente y `SiigoMetrics`), `ISiigoCallFailureLog` y `SiigoCallFailureReport` (puerto del
cliente), los DTO viejos (los arma el gateway), `ListSiigoCallFailuresValidator` y las dos fachadas.

### Interpretaciones del contrato (no son desviación; se nombran en el cierre)

- **I1.** El 404 de la ruta nueva es `invoicing.call_failure.not_found` (el contrato dice «el detalle de hoy»; hoy es
  `siigo.call_failure.not_found`, y las rutas neutras devuelven códigos neutros, `invoicing.md`). Su gemelo en `SiigoLegacyCodes`
  mantiene el código viejo en la ruta vieja.
- **I2.** Un `provider` que no es la clave de un Proveedor de facturación registrado y una `operation` que ningún proveedor (o el
  filtrado) declara son 422 `validation.failed` con su campo. Hoy, una operación desconocida ya es 422 con campo; ignorarla mostraría
  resultados bajo un filtro que la pantalla cree activo (`ApiKeyRequestFilter`).
- **I3.** `operation` sigue siendo el nombre que guarda el Proveedor de facturación (en Siigo, el de `SiigoCallOperation`, sin cambio de
  datos) y no se traduce: el diccionario lo tiene el frontend (BFF).
- **I4.** Se registra el alias de acceso de `invoicing.calls.read` (lo pedía `invoicing.md` para esta tarjeta) porque la ruta vieja lo
  consulta por el gateway. Cambia `InvoicingAccessRegistrationTests` (Bootstrapper, no `ArchitectureTests`).

### Desviación registrada

Ninguna del contrato (rutas, campos, permiso y filtros como los aprobó el owner). Cambio de arquitectura con ejemplo en el repo: el puerto
`IInvoicingProvider` suma un miembro (precedente `Timings`, `Name`) y nace el puerto `IInvoicingCallFailureLog`, implementado en
Invoicing y llamado por un adaptador de Bootstrapper (precedente `SiigoInvoicingGateway`). Sin referencias nuevas entre módulos. Se nombra
en el cierre para que el owner lo vea en «Code Review».

### Alternativas descartadas

- **Camino corto: dejar la tabla en `siigo` y que la ruta nueva lea `siigo.call_failures` con SQL crudo desde Bootstrapper, con
  `provider = "siigo"` fijo.** No cumple CA-1 (el proveedor ficticio no tiene dónde escribir), mete SQL entre módulos donde el repo ya tiene
  un puerto y deja a Invoicing sin el registro que la tarjeta le asigna. Descartado.
- **Copiar las filas a una tabla nueva (`INSERT … SELECT`) y dejar la vieja.** Duplica datos del cliente, deja la vieja sin vencer (nadie
  escribe en ella, y la expiración corre al escribir) y obliga a la rebanada 7 a un `DROP` con conteo. Mover con `SET SCHEMA` conserva
  filas, ids e índices y ya tiene precedente (`MoveInvoicesFromSiigo`). Descartado.
- **Que Invoicing enmascare el `curl` con la declaración (buscar headers y campos en el texto).** Invoicing tendría que entender el formato
  de un `curl` de cada proveedor; el enmascarado ya vive, probado, en el adaptador (`SiigoCurl`). La declaración se prueba contra lo
  guardado. Descartado.
- **`operation` y `provider` como texto libre, sin validar contra lo declarado.** Más corto, pero un valor desconocido filtraría en silencio
  a cero filas (I2) y la ruta perdería el 422 con campo que hoy tiene. Descartado.
- **Validar `provider`/`operation` dentro del `AbstractValidator` con los proveedores inyectados.** No hay validador con dependencias en el
  repo; la validación contra datos registrados va en el handler con `ValidationException` y campo (`ApiKeyRequestFilter`). Descartado.
- **Un puerto y un gateway nuevos para la ruta vieja de fallas (`ISiigoCallFailures`).** Repetiría el `Translating` y el mapa de códigos;
  `ISiigoInvoicing` y `SiigoInvoicingGateway` ya son «lo que la rebanada 7 retira junto». Se suman dos métodos ahí. Descartado.
- **Miembro por defecto en la interfaz para `CallFailures`.** Dejaría a un proveedor nuevo sin declarar nada sin que nada falle (CA-2).
  Descartado.
- **Un índice nuevo `(tenant_id, provider_key, occurred_at)`.** La tabla vive 7 días y el filtro por tenant ya acota; no hay medición que
  lo pida. Descartado.

## 3. Código a imitar

| Pieza nueva | Archivo a imitar |
| --- | --- |
| `InvoicingCallFailure` | `src/Modules/Siigo/Modules.Siigo.Domain/SiigoCallFailure.cs` (y la validación de clave de `src/Modules/Invoicing/Modules.Invoicing.Domain/CompanyInvoicingProvider.cs`) |
| `InvoicingCallFailureProfile`, `InvoicingCredentialMask` | `src/Modules/Invoicing/Modules.Invoicing.Domain/InvoiceTimings.cs` (record con guardas en el constructor) |
| `IInvoicingCallFailureLog`, `InvoicingCallFailureReport` | `src/Modules/Siigo/Modules.Siigo.Application/ISiigoCallFailureLog.cs` |
| `IInvoicingCallFailureRepository` | `ISiigoCallFailureRepository` en `src/Modules/Siigo/Modules.Siigo.Application/SiigoPorts.cs` |
| `ListInvoicingCallFailures*`, `GetInvoicingCallFailure*` | `src/Modules/Siigo/Modules.Siigo.Application/CallFailures/ListSiigoCallFailures.cs` y `GetSiigoCallFailure.cs`; la autorización con alias de `ListInvoiceBatchesHandler` en `src/Modules/Invoicing/Modules.Invoicing.Application/Batches/InvoiceBatches.cs` |
| `InvoicingCallFailureFilters` (422 con campo desde el handler) | `src/Modules/ApiAccess/Modules.ApiAccess.Application/ListApiKeyRequests.cs` (`ApiKeyRequestFilter`) |
| DTOs de la falla | `src/Modules/Siigo/Modules.Siigo.Application/CallFailures/SiigoCallFailureDtos.cs` (y `InvoicingProviderRefDto` de `InvoicingDtos.cs`) |
| `InvoicingPaging` | `InvoiceBatchPaging` en `src/Modules/Invoicing/Modules.Invoicing.Application/Batches/InvoiceBatches.cs` |
| `InvoicingCallFailureLog` | `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoCallFailureLog.cs` |
| `InvoicingCallFailureRepository` | `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoCallFailureRepository.cs` |
| Mapeo en `InvoicingDbContext` | `ConfigureCallFailure` de `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoDbContext.cs` |
| `MoveCallFailuresFromSiigo` | `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/Migrations/20261215212141_MoveInvoicesFromSiigo.cs` |
| `HandCallFailuresToInvoicing` | `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/Migrations/20261215214615_HandInvoicesToInvoicing.cs` |
| `InvoicingCallFailureEndpoints` | `src/Modules/Invoicing/Modules.Invoicing.Api/ElectronicInvoiceEndpoints.cs` (y el grupo de fallas de `src/Modules/Siigo/Modules.Siigo.Api/SiigoEndpoints.cs`) |
| `SiigoInvoicingCallFailureLog` | `src/Bootstrapper/SiigoInvoicingGateway.cs` |
| Métodos nuevos del gateway | `ListBatchesAsync` y `GetBatchAsync` de `src/Bootstrapper/SiigoInvoicingGateway.cs` |
| Fachadas viejas | `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/GetSiigoInvoices.cs` |
| `SiigoCallFailureMasks` | `src/Modules/Siigo/Modules.Siigo.Application/SiigoPermissions.cs` (clase pública de constantes) |
| `CallFailureMoveMigrationTests` | `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoiceMoveMigrationTests.cs` |
| `InvoicingCallFailureLogTests` | `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoCallFailureLogTests.cs` |
| `InvoicingCallFailuresApiTests` | `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoCallFailuresApiTests.cs` (con `ApiEvidence.WriteAsync` como `InvoicingCompaniesApiTests`) |
| `MultiProviderCallFailuresApiTests` | `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/MultiProviderInvoiceBatchesApiTests.cs` (su `Setup`) y la parte de credenciales de `SiigoNoLeakTests` |
| Pruebas unitarias de los handlers | `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/ListInvoicingCompaniesHandlerTests.cs` con los dobles de `InvoicingTestDoubles.cs` |
| `SiigoInvoicingCallFailureLogTests` | `tests/Bootstrapper/Bootstrapper.UnitTests/SiigoInvoicingGatewayTranslationTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: **el `Up` de una migración nunca borra datos** (el `Up` mueve, renombra y agrega con `DEFAULT`; el `Down`
  puede `DROP COLUMN`); TDD con RED y GREEN literales; no inventar; commits con `Session:` y `Co-Authored-By:`; comprobar la rama antes de
  commitear; antes del merge se revisan los `Up` nuevos y se informa al owner.
- `CLAUDE.md` § Convenciones: BFF (el motivo de `provider` nunca nulo va en el DTO); aislamiento de tenant en doble capa, 403 y nunca 404
  por otro tenant, todo método de repositorio recibe `tenantId`; un caso de uso con texto libre lleva validador (422 `validation.failed`
  con `errors`); ningún status HTTP armado a mano.
- `CLAUDE.md` § Gotchas: editar los `.cs` con la herramienta de edición (nunca `Set-Content`); un subagente en worktree usa rutas
  absolutas; `dotnet build … | tail` no da el exit code real.
- `.claude/rules/invoicing.md` § Puerto y proveedores: Invoicing no nombra a Siigo ni compara su clave (`InvoicingSourceNeverNamesSiigo`);
  las rutas viejas responden por `SiigoInvoicingGateway` y un código `invoicing.*` nuevo necesita su gemelo en `SiigoLegacyCodes`; sólo se
  registra el alias de acceso que un caso de uso consulta («el de `calls.read` lo decide la tarjeta 509»); las rutas viejas autorizan y
  validan dos veces hasta 511; una ruta nueva no pasa por una fachada que autorice antes; las rutas neutras devuelven códigos neutros.
- `.claude/rules/siigo.md`: «Una llamada a Siigo que falla deja su curl y la respuesta…» (lo que cambia de lugar), el cliente HTTP sin
  loggers y `SiigoNoLeakTests`.
- `.claude/rules/sql-entre-modulos.md`: una migración que lee o mueve tablas de otro esquema por nombre se anota ahí (precedente
  `InitialInvoicing` y `MoveInvoicesFromSiigo`).
- `.claude/rules/build-y-despliegue.md`: expand/contract (esta migración no es aditiva: corte); las migraciones se generan con el factory
  de diseño (`dotnet ef migrations add … --project src/Modules/<Modulo>/Modules.<Modulo>.Infrastructure --context <Modulo>DbContext -o
  Persistence/Migrations`).
- `.claude/rules/pruebas-y-entorno-local.md`: harness, hosts compartidos y Testcontainers (integración filtrada por nombre mientras se
  itera; nunca dos corridas de integración a la vez).
- `CLAUDE.md` § Verificación y § Ejecución de planes: bloques con un implementador, RED de compilación sin contenedores, el gate lo corre
  quien cierra la rama.

## 5. Archivos

Rutas relativas a la raíz del worktree. Son las únicas que el implementador toca (lo generado por `dotnet ef`, el `.Designer.cs` y los
snapshots, va con su migración).

Producción, Invoicing:

- `src/Modules/Invoicing/Modules.Invoicing.Domain/InvoicingCallFailure.cs` (nuevo): la entidad.
- `src/Modules/Invoicing/Modules.Invoicing.Domain/InvoicingErrorCodes.cs` (cambia): `CallFailureNotFound`.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingProviderContracts.cs` (cambia): `InvoicingCallFailureProfile`,
  `InvoicingCredentialMask`.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingPorts.cs` (cambia): `IInvoicingProvider.CallFailures`,
  `InvoicingCallFailureReport`, `IInvoicingCallFailureLog`, `IInvoicingCallFailureRepository`.
- `src/Modules/Invoicing/Modules.Invoicing.Application/CallFailures/InvoicingCallFailureDtos.cs` (nuevo): resumen, página y detalle.
- `src/Modules/Invoicing/Modules.Invoicing.Application/CallFailures/ListInvoicingCallFailures.cs` (nuevo): consulta, validador y handler.
- `src/Modules/Invoicing/Modules.Invoicing.Application/CallFailures/GetInvoicingCallFailure.cs` (nuevo): consulta y handler.
- `src/Modules/Invoicing/Modules.Invoicing.Application/CallFailures/InvoicingCallFailureFilters.cs` (nuevo): lectura de los filtros de
  texto y resolución de `provider`/`operation` contra lo declarado.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingPaging.cs` (nuevo, movido de `InvoiceBatchPaging`).
- `src/Modules/Invoicing/Modules.Invoicing.Application/Batches/InvoiceBatches.cs` (cambia): quita `InvoiceBatchPaging` y usa
  `InvoicingPaging`.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingDbContext.cs` (cambia): `CallFailures` y su mapeo.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingCallFailureLog.cs` (nuevo).
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingCallFailureRepository.cs` (nuevo).
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingTenantDataPurger.cs` (cambia): la tabla y su `DELETE`.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/InvoicingInfrastructureExtensions.cs` (cambia): registra log y repositorio
  (scoped).
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/Migrations/<timestamp>_MoveCallFailuresFromSiigo.cs` (nuevo, con su
  `.Designer.cs`) y `InvoicingDbContextModelSnapshot.cs` (cambia, generado).
- `src/Modules/Invoicing/Modules.Invoicing.Api/InvoicingCallFailureEndpoints.cs` (nuevo): el grupo con `invoicing.calls.read`.
- `src/Api/Program.cs` (cambia): `app.MapInvoicingCallFailureEndpoints();` junto a las otras de Invoicing.

Producción, Bootstrapper:

- `src/Bootstrapper/SiigoInvoicingCallFailureLog.cs` (nuevo): el adaptador de `ISiigoCallFailureLog`.
- `src/Bootstrapper/SiigoInvoicingProvider.cs` (cambia): `CallFailures`.
- `src/Bootstrapper/SiigoInvoicingGateway.cs` (cambia): `ListCallFailuresAsync`, `GetCallFailureAsync`.
- `src/Bootstrapper/SiigoLegacyCodes.cs` (cambia): gemelo `CallFailureNotFound`.
- `src/Bootstrapper/Registration/InvoicingRegistration.cs` (cambia): los dos handlers y el alias de `CallsRead` (con su comentario).
- `src/Bootstrapper/Registration/SiigoRegistration.cs` (cambia): registra `ISiigoCallFailureLog` → `SiigoInvoicingCallFailureLog`.

Producción, Siigo:

- `src/Modules/Siigo/Modules.Siigo.Application/SiigoCallFailureMasks.cs` (nuevo).
- `src/Modules/Siigo/Modules.Siigo.Application/SiigoPorts.cs` (cambia): quita `ISiigoCallFailureRepository`; `ISiigoInvoicing` suma los dos
  métodos.
- `src/Modules/Siigo/Modules.Siigo.Application/CallFailures/ListSiigoCallFailures.cs` (cambia): fachada; quita `SiigoCallFailurePaging`.
- `src/Modules/Siigo/Modules.Siigo.Application/CallFailures/GetSiigoCallFailure.cs` (cambia): fachada.
- `src/Modules/Siigo/Modules.Siigo.Application/CallFailures/SiigoCallFailureDtos.cs` (cambia): quita los `From(SiigoCallFailure)`.
- `src/Modules/Siigo/Modules.Siigo.Application/ISiigoCallFailureLog.cs`, `ISiigoApi.cs`, `SiigoApiErrors.cs` y
  `src/Modules/Siigo/Modules.Siigo.Domain/SiigoCallOperation.cs` (cambian, sólo comentarios): la tabla es `invoicing.call_failures`.
- `src/Modules/Siigo/Modules.Siigo.Domain/SiigoCallFailure.cs` (se borra).
- `src/Modules/Siigo/Modules.Siigo.Infrastructure/Api/SiigoCurl.cs` (cambia): usa `SiigoCallFailureMasks`.
- `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoCallFailureLog.cs` y `SiigoCallFailureRepository.cs` (se borran).
- `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoDbContext.cs` (cambia): quita `CallFailures` y su mapeo.
- `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoTenantDataPurger.cs` (cambia): quita la tabla.
- `src/Modules/Siigo/Modules.Siigo.Infrastructure/SiigoInfrastructureExtensions.cs` (cambia): quita las dos registraciones.
- `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/Migrations/<timestamp>_HandCallFailuresToInvoicing.cs` (nuevo, con su
  `.Designer.cs`) y `SiigoDbContextModelSnapshot.cs` (cambia, generado).

Documentación y reglas:

- `README.md` (cambia): § Facturación electrónica, las dos rutas nuevas en la tabla de contratos; § Integración con Siigo, que las fallas
  viven en `invoicing.call_failures` y la ruta vieja responde desde ahí.
- `.claude/rules/invoicing.md` (cambia): sección «Llamadas fallidas» (puerto de escritura, lo que cada proveedor declara, 7 días de todos
  los proveedores, filtros validados contra lo declarado); en «Puerto y proveedores», el alias de `calls.read` y las doce fachadas.
- `.claude/rules/siigo.md` (cambia): el punto de `call_failures` (tabla, adaptador `SiigoInvoicingCallFailureLog`, `SiigoCallFailureMasks`,
  la ruta vieja por el gateway).
- `.claude/rules/sql-entre-modulos.md` (cambia): `MoveCallFailuresFromSiigo` mueve `siigo.call_failures` y renombra `siigo_invoice_id`.

Pruebas, Invoicing:

- `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/InvoicingCallFailureTests.cs` (nuevo).
- `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/InvoicingCallFailureProfileTests.cs` (nuevo).
- `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/InvoicingCallFailureQueriesTests.cs` (nuevo): los dos handlers.
- `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/InvoicingDbContextMappingTests.cs` (cambia): el mapeo de la tabla.
- `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/InvoicingErrorCodesTests.cs` (cambia si lista los códigos).
- `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/InvoicingTestDoubles.cs` (cambia): `FakeProvider.CallFailures` configurable y un
  doble del repositorio de fallas.
- `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/InvoicingUseCaseDoubles.cs`, `IssueInvoiceHandlerTests.cs`,
  `IssueInvoiceProviderPinningTests.cs`, `InvoiceDtoProviderTests.cs` (cambian sólo para compilar: `CallFailures` en sus dobles).
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/FakeInvoicingProvider.cs` (cambia): `CallFailures`, la clave centinela y
  `ScopedFakeInvoicingProvider` (envuelve al ficticio y escribe su falla por el `IInvoicingCallFailureLog` del scope).
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingApiHarness.cs` (cambia): `SeedCallFailureAsync` (SQL a
  `invoicing.call_failures`).
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/CallFailureMoveMigrationTests.cs` (nuevo, CA-3).
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingCallFailureLogTests.cs` (nuevo).
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingCallFailuresApiTests.cs` (nuevo).
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/MultiProviderCallFailuresApiTests.cs` (nuevo, CA-1 y CA-2).
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingTenantDataPurgerTests.cs` (cambia).

Pruebas, Siigo y Bootstrapper:

- `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoCallFailureTests.cs` y `SiigoCallFailurePagingTests.cs` (se borran; sus casos pasan a
  `InvoicingCallFailureTests` y quedan en las pruebas de `InvoicingPaging`/tandas).
- `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoDbContextMappingTests.cs` (cambia): sin la tabla.
- `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoCallFailureLogTests.cs` (se borra; sus casos pasan a
  `InvoicingCallFailureLogTests`).
- `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoCallFailuresApiTests.cs` (cambia): siembra en `invoicing.call_failures`; casos
  nuevos de la ruta vieja.
- `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoNoLeakTests.cs` y `SiigoInvoiceAnnulmentApiTests.cs` (cambian): la tabla es
  `invoicing.call_failures`.
- `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoTestPool.cs` (cambia, sólo comentario) y `SiigoTenantDataPurgerTests.cs`
  (cambia si siembra la tabla).
- `tests/Bootstrapper/Bootstrapper.UnitTests/SiigoInvoicingCallFailureLogTests.cs` (nuevo).
- `tests/Bootstrapper/Bootstrapper.UnitTests/InvoicingAccessRegistrationTests.cs` (cambia): el alias de `calls.read`.
- `tests/Bootstrapper/Bootstrapper.UnitTests/SiigoLegacyCodesTests.cs` (cambia sólo si enumera los gemelos a mano).
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeyTests.cs` y su snapshot (cambian sólo si la prueba lo pide por el validador
  nuevo; ver §8).

## 6. Pasos

Dos bloques, un implementador cada uno, en orden; cada tarea es un commit. RED de compilación con la salida del build, sin contenedores;
integración filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`) con `-e DOCKER_HOST=npipe://./pipe/kiri`; la clase completa una
vez al final del bloque. Antes de una corrida de integración se mira si hay otra (`Get-Process testhost, dotnet`). Datos sólo de seed y del
harness: «Café La Montaña SAS», «Distribuidora Norte SAS», «Siigo principal», la cuenta `api@siigo-test.example.co` con
`siigo-access-key-sentinel`, `FakeSiigoApi.Token`. `send_to_dian` nunca se prende.

**Evidencia.** Cada prueba con archivo lo deja con `ApiEvidence.WriteAsync("<archivo>.json", request, body, response)` (o
`InvoicingHttpSetup.SendAsync(…, evidence: "<archivo>.json")`), en `<raíz del worktree>/TestResults/evidencia/`, con el contrato
`{ prueba, peticion: { metodo, ruta, cabeceras, cuerpo }, respuesta: { status, cabeceras, cuerpo } }` de
`C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.36.0/docs/evidencia.md`. Nombres sólo con letras ASCII minúsculas,
dígitos, `_` y `.`. Nunca una captura ni un `curl` a mano.

### Bloque 1: la tabla pasa a Facturación electrónica (escritura, migración y ruta vieja)

**Tarea 1.1: dominio y contratos.** Pruebas primero (RED: no compila, se pega la salida del build):

- `InvoicingCallFailureTests` (unit): `CreateFitsEveryTextToItsColumn` (un `curl` de 30 001, una respuesta de 8 001, una ruta de 501 y un
  `providerInvoiceId` de 101 caracteres quedan en sus topes; `reason` en blanco es `unknown`, `method` en blanco `?`, `path` en blanco `/`;
  `Id` es v7); `TheProviderKeyIsRequiredAndAtMostForty` (en blanco y de 41 lanzan `ArgumentException`; `"fake"` queda); `ToStringWritesNoData`
  (con un `curl` y una respuesta centinela, `ToString()` no los contiene).
- `InvoicingCallFailureProfileTests` (unit): `AProfileNeedsOperationsAndMasks` (listas vacías lanzan); `AnOperationIsNotBlankAndAtMostForty`;
  `AMaskNeedsItsCredentialAndItsPlaceholder`; `AValidProfileKeepsWhatItWasGiven`.
- `InvoicingErrorCodesTests`, si enumera los códigos: suma `invoicing.call_failure.not_found`.

Cambio: `InvoicingCallFailure` (`Create(Guid tenantId, string providerKey, Guid connectionId, string operation, string method, string path,
int? status, string reason, string? idempotencyKey, string? providerInvoiceId, string requestCurl, string? responseBody, Guid? subjectId,
string? traceId, DateTimeOffset occurredAt)`), `InvoicingCallFailureProfile`, `InvoicingCredentialMask`, `IInvoicingProvider.CallFailures`,
`InvoicingCallFailureReport(string ProviderKey, Guid ConnectionId, string Operation, string Method, string Path, int? Status, string Reason,
string? IdempotencyKey, string? ProviderInvoiceId, string RequestCurl, string? ResponseBody)` con `ToString` sin datos,
`IInvoicingCallFailureLog.RecordAsync(InvoicingCallFailureReport report, CancellationToken cancellationToken)`,
`IInvoicingCallFailureRepository` (`SearchAsync(Guid tenantId, string? providerKey, string? operation, int? status, DateTimeOffset? since,
DateTimeOffset? until, int page, int pageSize, CancellationToken)` → `(IReadOnlyList<InvoicingCallFailure> Items, int Total)`;
`FindAsync(Guid tenantId, Guid id, string? providerKey, CancellationToken)`), `InvoicingErrorCodes.CallFailureNotFound`,
`SiigoCallFailureMasks` y `SiigoCurl` usándolo, `SiigoInvoicingProvider.CallFailures`, y `CallFailures` en los cinco dobles (el
ficticio declara operaciones `["Send"]` y la máscara `("X-Fake-Key", "<FAKE_KEY>")`; los demás, una operación y una máscara cualquiera).
`SiigoApiClientTests` sigue verde sin cambios (el enmascarado no cambió).

**Tarea 1.2: tabla, migración, escritor y purga (CA-3).** Pruebas primero:

- `InvoicingDbContextMappingTests.TheCallFailureMapsToItsTable` (unit): tabla `invoicing.call_failures`, `provider_key` de 40, `operation`
  de 40, `provider_invoice_id` de 100, `request_curl` y `response_body` `text`, índices `IX_call_failures_tenant_occurred` (descendente en
  `occurred_at`) e `IX_call_failures_occurred`, llave `PK_call_failures`. `SiigoDbContextMappingTests` deja de buscar la entidad.
- `CallFailureMoveMigrationTests` (integración; la base del harness migrada; se baja Invoicing a `MoveInvoicesFromSiigo` para tener la
  tabla en `siigo`, se siembra con SQL y se vuelve a subir):
  - `TheMoveKeepsEverySiigoFailureWithTheSameData` (**CA-3**): tres filas en `siigo.call_failures` (una con `siigo_invoice_id`
    `sid-1`, una de hace 8 días, una de otro tenant) → tras subir, `invoicing.call_failures` tiene las tres con los mismos `id` y los
    mismos valores columna por columna, `provider_key = 'siigo'`, `provider_invoice_id = 'sid-1'` donde estaba, y
    `to_regclass('siigo.call_failures')` es nulo.
  - `AMovedFailureStillExpiresAfterSevenDays` (**CA-3**): tras mover, un `RecordAsync` del `InvoicingCallFailureLog` real (reloj fijo en
    ahora, contexto con un tenant) borra la de hace 8 días y deja las otras y la nueva.
  - `TheMoveIsRepeatable`: correr `MoveSql` otra vez no cambia el conteo ni lanza.
  - `TheRollbackRefusesWhileAnotherProviderHasFailures`: con una fila `provider_key = 'fake'`, bajar a `MoveInvoicesFromSiigo` lanza con el
    conteo en el mensaje y la tabla sigue en `invoicing` con las mismas filas.
  - `TheRollbackReturnsTheFailuresToSiigo`: sin filas de otro proveedor, bajar deja `siigo.call_failures` con todas las filas y
    `siigo_invoice_id` de vuelta.
- `InvoicingCallFailureLogTests` (integración, base propia sin host, como `SiigoCallFailureLogTests`): `RecordWritesTheRowWithItsProviderAndTheTenantOfTheContext`;
  `RecordDeletesWhatIsOlderThanSevenDaysOfEveryProvider` (una vencida de `siigo` y una de `fake` se van, las nuevas quedan);
  `RecordDeletesAtMostTwoHundredExpiredRowsPerWrite` (250 vencidas → quedan 50); `RecordSwallowsItsOwnFailureAndLogsAnError` (cadena de
  conexión inválida: no lanza y deja un `Error` que no contiene el `curl`); `WithoutATenantNothingIsWritten`.
- `SiigoInvoicingCallFailureLogTests` (Bootstrapper, unit, con un doble de `IInvoicingCallFailureLog` que guarda el reporte):
  `ASiigoFailureIsRecordedAsSiigoWithTheNameOfItsOperation` (`SiigoCallFailureReport` con `InvoiceStamp` y `SiigoInvoiceId = "sid-9"` →
  `ProviderKey = "siigo"`, `Operation = "InvoiceStamp"`, `ProviderInvoiceId = "sid-9"`, el resto igual).
- `InvoicingTenantDataPurgerTests.ThePurgeLeavesNoInvoicingRowOfTheTenantAndKeepsTheOther` (cambia): siembra una falla del tenant y una
  del testigo; `purged` pasa de 4 a 5 y la del testigo queda. Si `SiigoTenantDataPurgerTests` siembra `call_failures`, deja de hacerlo.
- `SiigoNoLeakTests` y `SiigoInvoiceAnnulmentApiTests` (cambian): leen `invoicing.call_failures` (en `SiigoNoLeakTests`, además
  `provider_key = 'siigo'` en la fila del rechazo).

RED: no compila (las pruebas nombran tipos que no existen); se pega el build. Cambio: mapeo en `InvoicingDbContext`;
`dotnet ef migrations add MoveCallFailuresFromSiigo` (Invoicing) y `HandCallFailuresToInvoicing` (Siigo) con el factory de diseño, y
reemplazar el cuerpo por el SQL de §2 (`MoveSql`/`RevertSql` como constantes públicas, igual que el precedente) y los `Up`/`Down` vacíos de
Siigo; `InvoicingCallFailureLog` e `InvoicingCallFailureRepository` con su registro; el adaptador `SiigoInvoicingCallFailureLog` registrado
en `AddSiigoModuleAdapters`; quitar de Siigo el log, el repositorio de escritura, la entidad, el mapeo y la tabla del purgador; sumar la
tabla al purgador de Invoicing. GREEN: las de esta tarea filtradas por nombre, `InvoiceMoveMigrationTests` (pasa por el `Down` y el `Up`
nuevos) e `InvoicingMigrationTests`.

**Tarea 1.3: casos de uso de lectura y la ruta vieja por la fachada.** Pruebas primero:

- `InvoicingCallFailureQueriesTests` (unit, con `FakeProvider` de claves `"alpha"`/`"beta"` y operaciones distintas y un doble del
  repositorio de fallas):
  - `AnotherTenantIsForbiddenBeforeAnyValidation`: tenant de la ruta distinto y `operation = "nope"` → `RequestForbiddenException`
    `authorization.denied`, el repositorio sin llamadas.
  - `AnUnknownProviderIsAValidationErrorOnProvider`: `provider = "gamma"` → `ValidationException` con el campo `provider`.
  - `AnOperationNoProviderDeclaresIsAValidationErrorOnOperation`.
  - `AnOperationOfAnotherProviderIsRejectedWhenTheProviderIsFiltered`: `provider = "alpha"`, operación sólo de `beta` → campo `operation`.
  - `TheFiltersAreMatchedWithoutCaseAndSearchedWithTheirDeclaredNames`: `provider = "ALPHA"`, `operation = "send"` → el repositorio recibe
    `"alpha"` y `"Send"`.
  - `EachRowNamesItsProviderAndAnUnregisteredOneByItsKey`: filas de `alpha` y de `legacy` (no registrado) → `provider` `{ "alpha",
    "<nombre de alpha>" }` y `{ "legacy", "legacy" }`.
  - `TheDetailOfAnotherProvidersRowIsNotFoundWhenTheProviderIsGiven`: `GetInvoicingCallFailureQuery(…, Provider: "beta")` sobre una fila de
    `alpha` → `ResourceNotFoundException` `invoicing.call_failure.not_found`; sin `Provider`, la devuelve con `RequestCurl` y `ResponseBody`.
- `InvoicingAccessRegistrationTests.TheIssueAndCallsPermissionsAcceptTheOldOnes` (cambia el nombre y una aserción):
  `access.Accepted(CallsRead)` es `["invoicing.calls.read", "siigo.calls.read"]`; lo demás igual.
- `SiigoCallFailuresApiTests` (cambia): `SeedAsync` inserta en `invoicing.call_failures` con `provider_key = 'siigo'` y
  `provider_invoice_id`; las pruebas existentes (cliente con sólo `siigo.calls.read` y sólo el módulo `siigo`) siguen verdes sin tocar sus
  aserciones: prueban el alias de permiso y de módulo. Nuevas: `TheOldRouteShowsOnlySiigoFailures` (una fila `fake` sembrada no sale en la
  lista, y su detalle es 404 `siigo.call_failure.not_found`) y `TheOldRouteStillAnswersTheOldFieldNames` (el detalle trae `siigoInvoiceId`
  y no trae `provider` ni `providerInvoiceId`).

RED: no compila (handlers, métodos del gateway y gemelo inexistentes); se pega el build; con la fachada aún sobre el repositorio viejo,
`SiigoCallFailuresApiTests` no compila. Cambio: DTOs, validador, `InvoicingCallFailureFilters`, los dos handlers con su registro,
`InvoicingPaging` (movido) y el alias; `ISiigoInvoicing` + `SiigoInvoicingGateway` (`ListCallFailuresAsync(Guid tenantId, string? operation,
string? status, string? from, string? to, string? page, string? pageSize, CancellationToken)` y `GetCallFailureAsync(Guid tenantId, Guid id,
CancellationToken)`, dentro de `Translating`), gemelo en `SiigoLegacyCodes`, fachadas viejas; borrar `ISiigoCallFailureRepository`,
`SiigoCallFailureRepository`, `SiigoCallFailurePaging`, los `From` y las dos pruebas unitarias de Siigo que quedan sin sujeto. GREEN: las de
la tarea y `SiigoCallFailuresApiTests`, `SiigoLegacyCodesTests`, `SiigoInvoicingGatewayTranslationTests`.

Al cerrar el bloque: `Modules.Invoicing.UnitTests`, `Modules.Siigo.UnitTests` y `Bootstrapper.UnitTests` completas; las clases completas
`CallFailureMoveMigrationTests`, `InvoicingCallFailureLogTests`, `InvoiceMoveMigrationTests`, `InvoicingMigrationTests`,
`InvoicingTenantDataPurgerTests`, `SiigoCallFailuresApiTests`, `SiigoNoLeakTests`, `SiigoInvoiceAnnulmentApiTests`; y `InvoicingLayerTests`,
`SiigoLayerTests`, `CompositionRootTests` y `ValidationErrorKeyTests` de `ArchitectureTests`.

### Bloque 2: las rutas neutras, los dos proveedores juntos y la documentación

**Tarea 2.1: las rutas `…/invoicing/call-failures`.** Pruebas primero, en `InvoicingCallFailuresApiTests` (`InvoicingWorld` sin
conexiones, filas sembradas con `SeedCallFailureAsync`, cliente con `invoicing.calls.read`):

| Prueba | Qué afirma | Evidencia |
| --- | --- | --- |
| `TheListShowsEachFailureWithItsProviderAndWithoutTheCurlOrTheResponse` | Una fila `siigo` y una `fake` (el ficticio registrado) → 200, `total` 2, `page` 1, `pageSize` 25; cada ítem con `provider` `{ key, name }` (`"Siigo"` y `"Proveedor de pruebas"`), `providerInvoiceId`, sin `requestCurl`, `responseBody` ni `siigoInvoiceId` | `invoicing_call_failures_list.json` |
| `TheProviderFilterKeepsOnlyThatProvider` | `?provider=fake` → sólo la fila `fake`, `total` 1 | `invoicing_call_failures_list_by_provider.json` |
| `TheDetailCarriesTheCurlTheResponseAndTheProvider` | `GET …/{id}` → 200 con `provider`, `providerInvoiceId`, `requestCurl` y `responseBody` sembrados | `invoicing_call_failure_detail.json` |
| `TheListFiltersByOperationStatusAndDatesNewestFirstAndPaged` | Los filtros y el orden de hoy (como `SiigoCallFailuresApiTests`): `operation` sin mayúsculas, `status`, `from`/`to` (una fecha sin hora es medianoche UTC), `pageSize=1&page=2`, y una página enorme recortada y vacía | — |
| `AnUnreadableOrUnknownFilterIs422WithItsField` (teoría) | `provider=nadie` → `errors.provider`; `operation=Nope` → `errors.operation`; `status=abc`, `from=ayer`, `page=x`, `pageSize=x` → su campo; siempre `validation.failed` | `invoicing_call_failures_list_validation.json` (el caso `provider=nadie`) |
| `ADetailIdOfAnotherTenantIs404WithItsCode` | Fila del otro tenant → 404 `invoicing.call_failure.not_found` | `invoicing_call_failure_not_found.json` |
| `AMemberWithoutThePermissionGets403` | Cliente sin `invoicing.calls.read` (con `siigo.calls.read`) → 403 en lista y detalle | — |
| `AnotherTenantsRouteGets403AndNeverLeaksItsRows` | Ruta con el otro tenant → 403 `authorization.denied`, el cuerpo sin sus ids | — |

RED: 404 de la ruta (no mapeada), se pega la salida de la primera prueba. Cambio: `InvoicingCallFailureEndpoints` (`MapGroup("/api/v1/tenants/{tenantId:guid}/invoicing/call-failures")`,
`RequireAuthorization(InvoicingPermissions.CallsRead)`, todo filtro como `string?`, `Produces`/`ProducesProblem` 403, 404, 422) y su mapeo
en `Program.cs`.

**Tarea 2.2: Siigo y el ficticio juntos, sin credenciales (CA-1, CA-2).** Pruebas primero, en `MultiProviderCallFailuresApiTests`
(`Setup` como el de `MultiProviderInvoiceBatchesApiTests`: Siigo simulado con `FakeSiigoApi` para el café en «Siigo principal», el
ficticio para la distribuidora, registrado como `services.AddScoped<IInvoicingProvider>(sp => new ScopedFakeInvoicingProvider(fake,
sp.GetRequiredService<IInvoicingCallFailureLog>()))`; un pedido pagado de cada una; emisión por tanda y `DrainAsync`; cliente con
`invoicing.calls.read` e `invoicing.invoice.issue`):

| Prueba | Qué afirma | Evidencia |
| --- | --- | --- |
| `ASiigoFailureAndAFakeFailureComeTogetherAndTheFilterSeparatesThem` (**CA-1**) | Siigo contesta 400 `invalid_customer` en `/v1/invoices`; el ficticio contesta `Rejected` (y escribe su falla). `GET …/call-failures` → 2 ítems, uno `{ "siigo", "Siigo" }` con `operation` `InvoiceCreate` y la `idempotencyKey` de la factura del café, y uno `{ "fake", "Proveedor de pruebas" }` con `operation` `Send` y la de la distribuidora; `?provider=siigo` → sólo el de Siigo; `?provider=fake` → sólo el del ficticio | `invoicing_call_failures_two_providers.json`, `invoicing_call_failures_two_providers_siigo.json` |
| `NoProviderCredentialIsStoredOrReturned` (**CA-2**) | Un primer intento con `/auth` respondiendo 500 (no 401: no debe marcar la clave como rechazada) deja una falla `Auth` con el cuerpo de `/auth`; un segundo intento con `/auth` bueno y `/v1/invoices` 400 deja una con el header `Authorization`; el ficticio deja la suya habiendo «mandado» `FakeInvoicingProvider.KeySentinel`. Para **cada** `IInvoicingProvider` registrado (resuelto del contenedor, no escrito a mano) y **cada** máscara de su `CallFailures.Masks`: alguna fila de su `provider_key` tiene el marcador en `request_curl`. Ninguna fila (`f::text`) ni ningún `GET …/{id}` contiene `siigo-access-key-sentinel`, `FakeSiigoApi.Token` ni `FakeInvoicingProvider.KeySentinel` (control positivo: Siigo sí recibió el token y la clave, y el ficticio registró el centinela que «mandó») | `invoicing_call_failure_masked_detail.json` (el detalle de la falla `Auth`) |

RED: con `ScopedFakeInvoicingProvider` sin escribir la falla, CA-1 da una sola fila; se pega la salida. Cambio: `ScopedFakeInvoicingProvider`
(delega todo en el ficticio; en `SendAsync`, si la respuesta es `Rejected` o `NoAnswer`, escribe por el log un reporte con `ProviderKey
"fake"`, `Operation "Send"`, `Method "POST"`, `Path "/fake/invoices"`, la clave de idempotencia, un `curl` con `-H "X-Fake-Key: <FAKE_KEY>"`
y una respuesta de prueba) y `KeySentinel`. Si esta prueba encuentra que algo de producción no deja pasar el escenario, se corrige en su
módulo, nunca con un caso para el doble, y se nombra en el cierre.

Nota honesta para el cierre: para el ficticio, el enmascarado lo hace el propio doble; su prueba fija el camino común (puerto → tabla → API)
con un segundo proveedor. Lo que enmascara un proveedor real lo fija la parte de Siigo, que pasa por `SiigoApiClient` y `SiigoCurl` reales.

**Tarea 2.3: documentación.** Sin prueba propia (sólo texto): `README.md`, `.claude/rules/invoicing.md`, `.claude/rules/siigo.md` y
`.claude/rules/sql-entre-modulos.md` según §5. Commit `docs:`.

Al cerrar el bloque: las clases completas `InvoicingCallFailuresApiTests` y `MultiProviderCallFailuresApiTests`, más
`MultiProviderInvoiceBatchesApiTests`, `SecondProviderInvoicingTests` y `ElectronicInvoicesParityApiTests` (comparten el ficticio y el
paginado), e `InvoicingLayerTests`. Los ocho archivos de evidencia nombrados arriba quedan en `TestResults/evidencia/`.

Cobertura de los criterios: CA-1 → `ASiigoFailureAndAFakeFailureComeTogetherAndTheFilterSeparatesThem` (y `TheProviderFilterKeepsOnlyThatProvider`);
CA-2 → `NoProviderCredentialIsStoredOrReturned`, `InvoicingCallFailureProfileTests` y `SiigoNoLeakTests`; CA-3 →
`TheMoveKeepsEverySiigoFailureWithTheSameData` y `AMovedFailureStillExpiresAfterSevenDays`.

## 7. Atajos prohibidos

- Dejar la tabla en `siigo` y leerla desde Invoicing o Bootstrapper con SQL crudo, o copiarla con `INSERT … SELECT` y dejar la vieja.
- Un `DELETE`, `TRUNCATE`, `DROP` o un `UPDATE` que pise valores en el `Up` (llenar `provider_key` con `UPDATE` en vez de `DEFAULT` + `DROP
  DEFAULT` incluido); cambiar el tipo o los valores de una columna movida.
- Escribir «siigo» en `src/Modules/Invoicing` fuera de `Migrations/`, o comparar `ProviderKey == "siigo"` en Invoicing; un caso especial
  para el ficticio en producción.
- Que la ruta vieja lea por su lado (sin el gateway) o deje ver filas de otro Proveedor de facturación; que la ruta nueva pase por la
  fachada de Siigo.
- Ignorar en silencio un `provider` o una `operation` desconocidos (filtrar a cero filas o mostrar todo); validarlos con un parámetro tipado
  que dé 400 sin `errors`.
- `provider` nulo en una fila de un proveedor no registrado; devolver `requestCurl` o `responseBody` en la lista.
- Un miembro por defecto en `IInvoicingProvider` para no tocar los dobles; una declaración de máscaras vacía o que nadie prueba.
- Que Invoicing «enmascare» buscando texto en el `curl`, o que el adaptador de Siigo deje de enmascarar porque «Invoicing lo hace».
- Tragar en el handler un error del repositorio o del log fuera del `catch` ya acordado del escritor (que no propaga, y deja su `Error`).
- Un status HTTP armado a mano; un código de error distinto de `invoicing.call_failure.not_found` para el 404 nuevo, o sin su gemelo.
- Registrar el alias de `calls.read` sin su prueba, o abrir la política de la ruta nueva a `siigo.calls.read`.
- Pruebas tautológicas (el esperado calculado con la misma regla del código: p. ej., la lista de máscaras esperada leída del mismo
  `SiigoCallFailureMasks` para afirmar el `curl`; el marcador se compara con un literal o con lo declarado contra lo guardado) o con dobles
  fuera del borde (sólo `FakeSiigoApi`, `FakeInvoicingProvider`, el reloj y, en las unitarias, los puertos como ya hacen las vecinas).
- Saltarse el RED o escribir la prueba después del código.
- Evidencia tomada a mano.
- Datos reales en un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

Decisiones tomadas en este spec (no se reabren sin motivo escrito): mover la tabla con `SET SCHEMA` (no copiar); el puerto de escritura
`IInvoicingCallFailureLog` con el adaptador de Siigo en Bootstrapper; `CallFailures` abstracto en `IInvoicingProvider` y validado en su
constructor; `provider` y `operation` validados contra lo declarado desde el handler (I2); el 404 neutro con su gemelo (I1); el alias de
`calls.read` (I4); la ruta vieja por `ISiigoInvoicing`/`SiigoInvoicingGateway`; `InvoicingPaging` movido; despliegue con corte.

Al criterio del implementador:

- Los mensajes de las validaciones y del log (en inglés, como los vecinos) y el comentario BFF del DTO (en español, tuteando).
- Si `InvoicingCallFailureFilters` devuelve un record con lo resuelto o una tupla; el nombre de sus métodos.
- Los timestamps de las dos migraciones (generados) y si `MoveSql`/`RevertSql` llevan un mensaje distinto en el `RAISE`, mientras diga el
  conteo.
- Cómo `SeedCallFailureAsync` recibe sus valores (parámetros opcionales) y cómo el `Setup` de las pruebas de dos proveedores reparte
  respuestas de `FakeSiigoApi` entre intentos.
- Si `FakeProvider` de las unitarias recibe el perfil por parámetro o por propiedad.
- Si `ValidationErrorKeyTests` o su snapshot, `PermissionPolicyCoverageTests`, `SiigoLegacyCodesTests` o un catálogo de códigos piden
  cambio (lo dicen las pruebas; se anota en el cierre).

**Requiere autorización del owner** (se registra en el cierre, no bloquea, decisión del 2026-12-06): ninguna prueba de
`tests/ArchitectureTests/` se modifica a propósito (si `ValidationErrorKeyTests` pide sumar el validador nuevo, se nombra); sin referencias
nuevas entre módulos. **Antes del merge**, quien cierra la rama revisa los dos `Up` nuevos (`MoveCallFailuresFromSiigo` y el vacío
`HandCallFailuresToInvoicing`) y le informa al owner que ninguno borra ni pisa datos, y que la migración no es aditiva (corte).

Riesgo: medio (una migración que mueve una tabla y obliga a desplegar con corte, y el puerto del Proveedor de facturación suma un miembro;
el resto es mover lectura y escritura de un módulo a otro con la ruta vieja intacta).
