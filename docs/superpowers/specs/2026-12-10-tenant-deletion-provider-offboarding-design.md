# Eliminar una empresa: avisar a Meta y Shopify (rebanada 5 de 5): diseño

Tarjeta: [backend] Eliminar empresa: avisar a Meta y Shopify, <https://trello.com/c/lsZ6CYqK> · Rama:
`feature/tenant-deletion-provider-offboarding` · Base: `develop` `e91911375` (rebanadas 1 a 4 mergeadas:
[`2026-12-08-tenant-deletion-core-design.md`](2026-12-08-tenant-deletion-core-design.md),
[`2026-12-09-tenant-deletion-sales-design.md`](2026-12-09-tenant-deletion-sales-design.md),
[`2026-12-09-tenant-deletion-messaging-design.md`](2026-12-09-tenant-deletion-messaging-design.md),
[`2026-12-10-tenant-deletion-payroll-wms-design.md`](2026-12-10-tenant-deletion-payroll-wms-design.md))

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> Qué y por qué. Hoy no hay ninguna llamada que dé de baja una conexión ante el proveedor, así que Meta y Shopify seguirían enviando
> eventos de una empresa que ya no existe. Al eliminar: baja de la suscripción en Meta (WhatsApp e Instagram) y desinstalación de la app
> en Shopify, antes de borrar las credenciales. Necesidad: https://trello.com/c/eGkNd96U. Rebanada 5 de 5.

**Contrato aprobado por el owner (2026-12-08), copiado:**

- Rutas, campos y errores: sin cambios.
- Si el proveedor falla, la eliminación termina igual y el fallo queda anotado en el registro de la eliminación.

**Criterios de aceptación (copiados):**

1. Al eliminar una empresa con conexiones, se hace la llamada de baja a cada proveedor.
2. Con el proveedor fallando, la empresa se elimina y el registro dice qué conexión no se pudo dar de baja.
3. Una cuenta o tienda que otra empresa también usa no se da de baja.

Decisión de la necesidad que aplica (P13): «Llamadas nuevas a Meta y Shopify para darse de baja; si fallan, la eliminación sigue». Y la
de arquitectura: «Cada módulo borra lo suyo por un puerto (mismo patrón que `IUserReferencePurger`), orquestado en segundo plano y
reintentable».

Fuera: otros proveedores (Zenvia, Siigo, Coordinadora, API externa, claves de IA). Habilita: ninguna. Decisiones pendientes del owner en
la tarjeta: ninguna.

Prototipo: no aplica (backend; esta rebanada no cambia pantallas)
Necesidad: https://trello.com/c/eGkNd96U
Evidencia: ninguna. No se crea ni cambia ningún endpoint, campo, permiso ni código de error. El registro nuevo es una columna de
`tenancy.tenant_deletions` que ningún DTO expone; se prueba por el agregado, la base y los dobles HTTP.

Regla dura: el `Up` de la única migración nueva **no borra datos**. Es un `AddColumn` nulable (`provider_offboarding jsonb NULL`) sobre
`tenancy.tenant_deletions`: sin `DELETE`, `TRUNCATE`, `DROP`, conversión con pérdida ni `UPDATE`. El `Down` hace `DropColumn` (permitido:
sólo corre en un rollback manual). Antes del merge se le informa al owner el resultado de revisar ese `Up`.

## 2. Diseño

### 2.1 Términos (copiados de la tarjeta; el repo no tiene glosario, se nombra como el código)

- **Empresa** (`Tenant`): Espacio de trabajo con sus propios datos y usuarios.
- **Eliminación de empresa** (`TenantDeletion`): Borrado irreversible de una **Empresa**, distinto de inactivarla.

En el texto, «baja ante el proveedor» (en código *offboarding*) es la llamada que le dice a Meta o a Shopify que QEP deja de atender esa
cuenta o tienda. «Cuenta» es la WABA (WhatsApp), la cuenta de Instagram (`igUserId`) o la tienda (`*.myshopify.com`).

### 2.2 Las llamadas (verificadas en la documentación del proveedor y en el cliente que ya tiene el repo)

| Proveedor | Llamada | Cliente del repo | Referencia |
| --- | --- | --- | --- |
| WhatsApp (Meta) | `DELETE https://graph.facebook.com/{v}/{wabaId}/subscribed_apps`, `Authorization: Bearer <token de la conexión>`, sin cuerpo ni parámetros. Éxito: 2xx (`{"success":true}`) | `MetaGraphClient` (`integrations.meta-graph`, 10 s, sin redirecciones, `GraphApiVersion` de `Meta:App`, hoy `v24.0`) | Meta, *WhatsApp Business Account Subscribed Apps* (<https://developers.facebook.com/docs/graph-api/reference/whats-app-business-account/subscribed_apps>) y *Manage webhooks* de solution providers. Es la contraparte del `POST` que ya hace `MetaGraphSignupGateway.SubscribeAppAsync` |
| Instagram (Meta, Instagram Login) | `DELETE https://graph.instagram.com/{v}/{igUserId}/subscribed_apps`, `Authorization: Bearer <token de la conexión>`, sin cuerpo | `InstagramGraphClient` (`integrations.instagram-graph`) | **Supuesto sin verificar (S1):** la documentación de Instagram Platform sólo publica `POST`/`GET` sobre `/{ig-user-id}/subscribed_apps` con Instagram Login; el `DELETE` está documentado para `/{page-id}/subscribed_apps` y para la WABA, no para el usuario de Instagram. Se llama igual: si Meta lo rechaza, el registro lo dice (`failed`, `graph_<code>`) y la eliminación sigue, que es justo lo que pide el contrato. No se inventa otra llamada (ni `DELETE /me/permissions`, que revoca la autorización del usuario y no está pedido) |
| Shopify | `POST https://{shop}/admin/api/{ApiVersion}/graphql.json`, header `X-Shopify-Access-Token: <token offline de la conexión>`, cuerpo `{"query":"mutation { appUninstall { app { id } userErrors { field message code } } }"}` | `ShopifyAdminGateway` (`integrations.shopify-admin`, 10 s, sin redirecciones; `ApiVersion` de `IShopifyAppSettings`, hoy `2026-10`) | Shopify, mutation `appUninstall` (Admin GraphQL desde `2025-07`; <https://shopify.dev/docs/api/admin-graphql/latest/mutations/appUninstall>) y la guía *Uninstall an app with an API request* (<https://shopify.dev/docs/apps/build/authentication-authorization/app-installation/uninstall-app-api-request>): «`appUninstall` takes no arguments and uninstalls only the calling app». Shopify borra solo las suscripciones de webhooks. Se elige GraphQL y no el REST `DELETE /admin/api_permissions/current.json` porque el gateway sólo habla GraphQL (la Admin REST es legado) |

`appUninstall` es irreversible para esa instalación, y por eso §2.5 la frena si otra empresa tiene la tienda o una instalación en curso.

### 2.3 Piezas, capa y patrón

| Pieza | Capa / módulo | Patrón del repo |
| --- | --- | --- |
| `ITenantProviderOffboarding` (`Source`, `OffboardAsync`), `ProviderOffboardingResult`, `ProviderOffboardingOutcome` | `BuildingBlocks.Application` (archivo nuevo `ITenantProviderOffboarding.cs`) | Puerto entre módulos en el mismo lugar y forma que `ITenantDataPurger` e `IUserReferencePurger`: Tenancy resuelve `IEnumerable<ITenantProviderOffboarding>` sin referenciar a Integrations |
| `TenantDeletion.ProviderOffboarding` + `RecordProviderOffboarding(entries)` + record `TenantDeletionProviderEntry` | `Modules.Tenancy.Domain` | Estado del agregado guardado como jsonb, como `PurgedRows` y `Complete(...)` |
| Columna `provider_offboarding jsonb NULL` y migración `AddTenantDeletionProviderOffboarding` | `Modules.Tenancy.Infrastructure/Persistence` (`TenancyDbContext.ConfigureTenantDeletion` + `Migrations/`) | Conversión jsonb de `PurgedRows`; migración aditiva como `AddTenantDeletions` |
| Paso de baja en `TenantDeletionProcessor.ProcessAsync` | `Modules.Tenancy.Application` | El orquestador que ya corre los purgadores; guarda con `ITenancyUnitOfWork` como `TenantDeletionCompletion` |
| `IntegrationsTenantProviderOffboarding` | `Modules.Integrations.Infrastructure/Offboarding/` (carpeta nueva) | Adaptador del puerto sobre `IntegrationsDbContext`, como `IntegrationsTenantDataPurger`; descifra con `ISecretProtector` como `ShopifyTokenRefreshWorker`; aísla cada llamada y registra sólo id y código fijo, como `ShopifyTokenRefreshWorker.RefreshGuardedAsync` |
| `IWhatsAppSignupGateway.UnsubscribeAppAsync`, `IInstagramLoginGateway.UnsubscribeAsync` | puerto en `Modules.Integrations.Application`, implementación en `MetaGraphSignupGateway` e `InstagramLoginGateway` | Método hermano de `SubscribeAppAsync`/`SubscribeAsync`: devuelve `GraphResult<bool>` y no lanza por un error del proveedor |
| `IShopifyAdminGateway.UninstallAppAsync` | puerto en `Modules.Integrations.Application/Shopify`, implementación en `ShopifyAdminGateway` | Método hermano de `CreateWebhookAsync`: GraphQL, `userErrors` ⇒ `ShopifyGatewayException(Rejected)` |

Firmas (el implementador no las cambia):

```csharp
// BuildingBlocks.Application/ITenantProviderOffboarding.cs
public interface ITenantProviderOffboarding
{
    /// Módulo que da de baja (hoy sólo "integrations").
    string Source { get; }

    /// Da de baja ante cada proveedor las cuentas de la empresa que ninguna otra usa. Un fallo del proveedor NO lanza: vuelve como
    /// Failed con su motivo. Lo que lanza (la base, un bug) sube y cuenta como intento fallido de la eliminación.
    Task<IReadOnlyList<ProviderOffboardingResult>> OffboardAsync(Guid tenantId, CancellationToken cancellationToken);
}

/// Provider: clave del catálogo ("whatsapp-cloud", "instagram", "shopify"). Account: wabaId, igUserId o dominio de la tienda; nunca un
/// token. Reason: código corto fijo (§2.6); null si Done.
public sealed record ProviderOffboardingResult(string Provider, string Account, ProviderOffboardingOutcome Outcome, string? Reason);

public enum ProviderOffboardingOutcome { Done, Failed, KeptShared, AlreadyGone }

// Modules.Tenancy.Domain
public sealed record TenantDeletionProviderEntry(string Provider, string Account, string Outcome, string? Reason);
// en TenantDeletion:
public IReadOnlyList<TenantDeletionProviderEntry>? ProviderOffboarding { get; private set; }  // null = todavía no se dio de baja
public void RecordProviderOffboarding(IReadOnlyList<TenantDeletionProviderEntry> entries);   // EnsureRunning; lanza
                                                                                             // InvalidOperationException si ya está

// Modules.Integrations.Application
Task<GraphResult<bool>> UnsubscribeAppAsync(string wabaId, string accessToken, CancellationToken cancellationToken);   // IWhatsAppSignupGateway
Task<GraphResult<bool>> UnsubscribeAsync(string igUserId, string accessToken, CancellationToken cancellationToken);    // IInstagramLoginGateway
Task UninstallAppAsync(string shop, string accessToken, CancellationToken cancellationToken);                         // IShopifyAdminGateway

// Modules.Integrations.Infrastructure/Offboarding
internal sealed partial class IntegrationsTenantProviderOffboarding(
    IntegrationsDbContext dbContext, ISecretProtector protector, IWhatsAppSignupGateway whatsApp, IInstagramLoginGateway instagram,
    IShopifyAdminGateway shopify, IClock clock, ILogger<IntegrationsTenantProviderOffboarding> logger) : ITenantProviderOffboarding
{
    internal static readonly TimeSpan DefaultBudget = TimeSpan.FromMinutes(3);
    internal TimeSpan Budget { get; set; } = DefaultBudget;   // la prueba del presupuesto lo baja
    public string Source => "integrations";
    // ...
}
```

`TenantDeletionProcessor` suma dos dependencias: `IEnumerable<ITenantProviderOffboarding> offboardings` e `ITenancyUnitOfWork unitOfWork`.

### 2.4 Flujo en el procesador (criterios 1 y 2)

```
ProcessAsync(deletion):
  1. TenantDeletionGuard.EnsureNoPendingDataAsync              (como hoy: una eliminación bloqueada no avisa a nadie)
  2. si deletion.ProviderOffboarding es null:
       entries = concatenar, en orden de registro, offboarding.OffboardAsync(tenantId) de cada ITenantProviderOffboarding
       deletion.RecordProviderOffboarding(entries mapeadas a TenantDeletionProviderEntry, Outcome = enum.ToString())
       unitOfWork.SaveChangesAsync()                           (se commitea ANTES de purgar)
  3. purgadores por Stage                                      (como hoy; IntegrationsTenantDataPurger borra los tokens aquí)
  4. completion.CompleteAsync                                  (como hoy)
```

- **Antes de borrar credenciales.** El paso 2 corre antes de todos los purgadores, así que los tokens y las rutas todavía existen. No se
  usa `Stage`: una baja no es un purgador (no devuelve filas, no lanza por el proveedor y su resultado va al registro).
- **Un fallo del proveedor no reintenta la eliminación.** `OffboardAsync` lo devuelve como `Failed`; el procesador lo anota y sigue.
- **Idempotencia.** El registro se commitea antes de purgar. Si un purgador falla después, el reintento (del worker o del operador) ve
  `ProviderOffboarding` no nulo y **no** vuelve a llamar: repetir un `appUninstall` con un token ya revocado daría un `401` falso, y para
  entonces los tokens pueden estar borrados. Si el proceso muere en mitad del paso 2, antes del guardado, el reintento repite las
  llamadas (R2).
- **Lo que lanza** (la base de Integrations, un bug) sube sin guardar nada y cuenta como intento, como cualquier purgador.
- **El registro.** `tenancy.tenant_deletions.provider_offboarding` = lista JSON `[{"Provider":"whatsapp-cloud","Account":"222","Outcome":"Failed","Reason":"http_500"}, …]`.
  Es «el registro de la eliminación» del contrato: sobrevive a la empresa, como `purged_rows` y `last_error`. `[]` = no había nada que
  dar de baja; `null` = el paso no corrió (eliminaciones `Completed` antes de esta rebanada, o una abierta que todavía no llegó). Ningún DTO
  lo expone y el contrato HTTP no cambia.
- La auditoría `tenancy.tenant.deleted` no cambia (D4).

### 2.5 Qué se da de baja y qué no (criterios 1 y 3)

`IntegrationsTenantProviderOffboarding.OffboardAsync(tenantId)` lee de `integrations.connections` y `integrations.connection_routes` (y de
`shopify_installs` para Shopify): todo es del esquema `integrations`, sin SQL entre módulos.

| Proveedor | Cuentas de la empresa | «Otra empresa también la usa» ⇒ `KeptShared`, sin llamada | Token |
| --- | --- | --- | --- |
| WhatsApp | Los `account_id` distintos (WABA) de las rutas `provider_key = 'whatsapp-cloud'` de la empresa. **Una llamada por WABA**, aunque la empresa tenga varios números en ella | Existe una ruta `whatsapp-cloud` con el mismo `account_id` y otro `tenant_id`. Es el caso real: `IX_connection_routes_provider_account` no es único (una WABA tiene varios números, D-M2) | `accessToken` de la primera conexión de la empresa con esa WABA cuyo secreto se descifra |
| Instagram | Los `external_id` (`igUserId`) de las rutas `provider_key = 'instagram'` de la empresa | Nunca: `IX_connection_routes_provider_external` es único por `(provider_key, external_id)`, así que dos empresas no pueden tener la misma cuenta. No se escribe una consulta que el índice hace imposible (se nombra en el XML) | `accessToken` de esa conexión |
| Shopify | Los `external_id` (dominio) de las rutas `provider_key = 'shopify'` de la empresa | La misma tienda tiene en `integrations.shopify_installs` una instalación canjeada (`access_token_protected IS NOT NULL`), vigente (`expires_at > now`) e iniciada por otra empresa o desde Shopify (`initiated_tenant_id IS DISTINCT FROM tenantId`): alguien la está enlazando a otra empresa, y `appUninstall` le quitaría la app. Otra conexión de la misma tienda no puede existir (índice único de la ruta) | `accessToken` de esa conexión |

Antes de llamar, por conexión:

- **Shopify con `NeedsAttention` y `last_failure_code = app_uninstalled`** ⇒ `AlreadyGone`, sin llamada: la app ya no está en la tienda.
- **Token de Shopify vencido** (`tokenExpiresAt` ≤ `clock.UtcNow`, leído con `ShopifyTokenRefresh`) ⇒ `Failed`/`token_expired`, sin llamada.
  No se refresca: refrescar es adquirir token, y eso sólo lo hacen el worker, el canje y el reenlace bajo `ShopifyTokenLock`
  (`shopify.md`). Mismo criterio que `ShopifyConnectionTester` (`AnExpiredTokenIsUnreachableWithoutCallingShopify`).
- **Token de Instagram vencido** (`tokenExpiresAt` ≤ ahora) ⇒ `Failed`/`token_expired`, sin llamada.
- **Secreto ilegible o ausente** ⇒ `Failed`/`no_token`.
- **Estado `Paused` o `NeedsAttention` por otra causa:** se llama igual. Pausar es de QEP; Meta y Shopify siguen mandando.

Las demás conexiones (Zenvia, Siigo, Coordinadora, API externa, Anthropic, OpenAI) no se tocan: fuera de la tarjeta. Las instalaciones de
Shopify de la empresa que nunca se enlazaron tampoco (D5).

### 2.6 Resiliencia, motivos y logs

- **Timeouts.** Los tres clientes ya tienen 10 s por llamada y no siguen redirecciones (`MetaGraphClient.ConfigureClient`,
  `ShopifyAdminGateway.ConfigureClient`, `InstagramGraphClient`). No se cambian ni se suma Polly: ningún cliente de Integrations reintenta.
- **Presupuesto total de 3 min** (`DefaultBudget`). El peor caso es 5 WhatsApp + 5 Instagram + 20 Shopify (`maxConnections`) × 10 s = 5 min,
  y el lease del primer intento es de 10 min, que también tienen que cubrir las purgas de R2. Con un `CancellationTokenSource` enlazado
  (`CancelAfter(Budget)`), lo que no alcanzó a llamarse vuelve `Failed`/`budget_exhausted`. Una cancelación del token de afuera (apagado)
  sí sube.
- **Aislamiento por cuenta.** Cada llamada va en su propio `try`: `ShopifyGatewayException`, un `GraphResult` fallido o cualquier otra
  excepción (salvo la cancelación de afuera) se vuelve una entrada `Failed`, y la siguiente cuenta se intenta igual.
- **Motivos (`Reason`), códigos fijos, nunca el mensaje del proveedor:**
  - Meta: `graph_<error.code>` si Graph mandó código; si no, `GraphFailure.Reason` (`http_<status>`, `timeout`, `network`).
  - Shopify: `user_errors` (200 con `userErrors`), `http_<status>` (otro `Rejected`), `unreachable` (red, timeout, 429, 5xx sin status) o
    `http_<status>` si lo hay, `invalid_response` (`Invalid`).
  - Propios: `token_expired`, `no_token`, `budget_exhausted`, `unexpected_error`.
- **Logs.** Un `LoggerMessage` `Information` por entrada: `Provider offboarding of tenant {TenantId}: {Provider} {Account} {Outcome} ({Reason})`.
  Nunca el token, el cuerpo de la respuesta ni el mensaje de una excepción (el de `unexpected_error` se registra sólo con el tipo, como
  `ShopifyTokenRefreshWorker`). Los gateways ya registran sólo operación, status y códigos.
- `Account` no es secreto: la WABA y el `igUserId` ya viajan en las rutas, y el dominio de la tienda es público.

### 2.7 Pruebas de arquitectura y referencias

- No hay referencias nuevas entre proyectos: `Modules.Integrations.Infrastructure` y `Modules.Tenancy.Application` ya referencian
  `BuildingBlocks.Application` (los dos usan `ITenantDataPurger`).
- No se modifica nada en `tests/ArchitectureTests/`. `IntegrationsLayerTests` sigue igual: la pieza nueva vive en Infrastructure y usa
  puertos de Application de su módulo. Si `test-feature.ps1` avisa «Requiere autorización del owner», se nombra en el cierre.
- El registro: `services.AddScoped<ITenantProviderOffboarding, IntegrationsTenantProviderOffboarding>()` en
  `IntegrationsInfrastructureExtensions`, junto al purgador.

### 2.8 Riesgos residuales y decisiones registradas (van en el comentario de cierre)

- **D1 — Puerto nuevo `ITenantProviderOffboarding` en BuildingBlocks y un paso nuevo en el procesador.** Sigue la forma de
  `ITenantDataPurger` (aprobada en la necesidad: «cada módulo … por un puerto»), pero es un puerto más. Se nombra como cambio de
  arquitectura menor.
- **D2 — Columna nueva `tenancy.tenant_deletions.provider_offboarding` (migración aditiva).** El contrato pide anotar el fallo «en el
  registro»; `last_error` es de la eliminación entera (y se pisa en cada `Failed`) y `purged_rows` es `{fuente: filas}`.
- **D3 — Instagram con `DELETE /{igUserId}/subscribed_apps` sin documentación pública (S1).** Si Meta no lo acepta, todas las bajas de
  Instagram quedarán `Failed` en el registro y Meta seguirá mandando; lo que llegue lo descarta la guarda (`unknown_route`/`tenant_deleted`).
- **D4 — La auditoría `tenancy.tenant.deleted` no lleva las bajas.** El contrato nombra el registro de la eliminación, no la auditoría.
- **D5 — Instalaciones de Shopify sin conexión no se desinstalan.** La tarjeta habla de conexiones; `IntegrationsTenantDataPurger` las borra
  y el barrido de instalaciones ya las vence.
- **D6 — Shopify con token vencido no se refresca para desinstalar** (§2.5): queda `Failed`/`token_expired`.
- **R1 — Eliminaciones anteriores a esta rebanada.** Sus tokens ya se borraron (D1 de la rebanada 3): no hay con qué darlas de baja, y
  su `provider_offboarding` queda `null`.
- **R2 — Un intento que muere entre las llamadas y el guardado del registro** repite las llamadas en el reintento; un `appUninstall`
  repetido sale `Failed` aunque la app ya se fue.
- **R3 — Coexistencia con lulo chat u otro sistema sobre la misma WABA.** El `DELETE` quita sólo la app dueña del token (la de QEP), y una
  WABA compartida con otra app de Meta sigue suscrita a esa otra. Si lulo chat usa la **misma** app de Meta, la baja también le corta los
  webhooks; QEP no puede verlo (no está en `integrations`). El número sigue registrado en la Cloud API: desregistrarlo
  (`/{phone}/deregister`) no está pedido.
- **R4 — Carrera con un enlace en curso de otra empresa** entre la consulta de §2.5 y la llamada: milisegundos, se acepta como la R1 de la
  rebanada 3.

### 2.9 Alternativas descartadas

- **Camino corto: llamar a Meta y Shopify dentro de `IntegrationsTenantDataPurger.PurgeAsync`, antes del `DELETE`, con un `catch` que siga.**
  Rompe el contrato de `ITenantDataPurger` («un fallo sube: tragarlo dejaría la empresa eliminada con datos adentro»), y el purgador sólo
  devuelve un `int`: el fallo no llega al registro. No hay atajo aprobado en la tarjeta.
- **Un evento `tenancy.tenant.deletion-requested` consumido por Integrations.** Corre en carrera con el purgador que borra los tokens y no
  tiene cómo escribir el resultado en el registro de Tenancy.
- **Un adaptador en Bootstrapper con SQL crudo sobre `integrations`.** Los tokens se descifran con `ISecretProtector` de Integrations y los
  gateways son `internal` de su módulo; sería SQL entre módulos sin necesidad.
- **Un purgador con `Stage` anterior a `Default`.** Mezcla dos contratos (filas y bajas) y obliga a que la baja lance para contar.
- **Reintentar la baja en cada intento de la eliminación.** Repetir un `appUninstall` exitoso da un `401` falso, y desde el segundo intento
  los tokens pueden no existir.
- **Guardar el resultado en `last_error` o en `purged_rows`.** El primero lo pisa el siguiente `Failed` y es de 512 caracteres; el segundo
  es `Dictionary<string,int>`.
- **REST `DELETE /admin/api_permissions/current.json` para Shopify.** Equivalente, pero el gateway sólo habla GraphQL y la Admin REST es
  legado.
- **Refrescar el token de Shopify vencido para poder desinstalar.** Sumaría otro escritor del token bajo `ShopifyTokenLock` para una tienda
  que se borra en el mismo intento.

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
| --- | --- |
| `ITenantProviderOffboarding` y su resolución por `IEnumerable<>` | `src/BuildingBlocks/BuildingBlocks.Application/ITenantDataPurger.cs`, `src/Modules/Tenancy/Modules.Tenancy.Application/TenantDeletionProcessor.cs` |
| Estado jsonb en el agregado y su mapeo | `src/Modules/Tenancy/Modules.Tenancy.Domain/TenantDeletion.cs` (`PurgedRows`, `Complete`), `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenancyDbContext.cs` (`ConfigureTenantDeletion`, conversión de `PurgedRows`) |
| Migración aditiva de Tenancy | `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/Migrations/20261209024259_AddTenantDeletions.cs` |
| Guardado con la unidad de trabajo de Tenancy desde Application | `src/Modules/Tenancy/Modules.Tenancy.Application/TenantDeletionCompletion.cs` |
| Adaptador sobre `IntegrationsDbContext` registrado en el módulo | `src/Modules/Integrations/Modules.Integrations.Infrastructure/Persistence/IntegrationsTenantDataPurger.cs`, `IntegrationsInfrastructureExtensions.cs` |
| Descifrar el token de una conexión y aislar cada una con log sin mensaje | `src/Modules/Integrations/Modules.Integrations.Infrastructure/Shopify/ShopifyTokenRefreshWorker.cs` (`RefreshGuardedAsync`, `RefreshOneAsync`, `protector.TryUnprotect`) |
| `UnsubscribeAppAsync` / `UnsubscribeAsync` | `src/Modules/Integrations/Modules.Integrations.Infrastructure/Meta/MetaGraphSignupGateway.cs` (`SubscribeAppAsync`), `Meta/InstagramLoginGateway.cs` (`SubscribeAsync`) |
| `UninstallAppAsync` | `src/Modules/Integrations/Modules.Integrations.Infrastructure/Shopify/ShopifyAdminGateway.cs` (`CreateWebhookAsync`, `GraphQlAsync`, `userErrors`) |
| Presupuesto con token enlazado | `src/Modules/Automations/Modules.Automations.Infrastructure/Http/HttpBlockExecutor.cs` (`CreateLinkedTokenSource` + `CancelAfter`) |
| Pruebas unitarias de gateway con handler HTTP | `tests/Modules/Integrations/Modules.Integrations.UnitTests/MetaGraphSignupGatewayWebhookOverrideTests.cs`, `ShopifyAdminGatewayTests.cs`, `InstagramConnectionTesterTests.cs` |
| Dobles de los gateways en unitarias | `tests/Modules/Integrations/Modules.Integrations.UnitTests/IntegrationsTestBed.Writes.cs` (`FakeWhatsAppSignupGateway`, `FakeInstagramLoginGateway`), `CompleteShopifyInstallHandlerTests.cs` (`FakeShopifyAdminGateway`) |
| Prueba de integración del adaptador con dobles HTTP | `tests/Modules/Integrations/Modules.Integrations.IntegrationTests/IntegrationsTenantDataPurgerTests.cs` (siembra por repositorio, `SeedInstallAsync`), `IntegrationsApiHarness.cs` (`MetaHandler`, `InstagramHandler`, `ShopifyHandler`, `SeedWhatsAppConnectionAsync`, `WithCapturedLogs`), `ConnectionSecretLeakTests.cs` (centinelas de token en logs) |
| Prueba del procesador | `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantDeletionProcessorTests.cs` (`Fixture`, `RecordingPurger`, `StepsUnitOfWork`) |
| Prueba de persistencia del agregado | `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantDeletionPersistenceTests.cs` |
| Punta a punta con Meta interceptado | `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/TenantDeletionMessagingApiTests.cs` (`Arrange`, `SeedAsync`, `DeleteTenantAsync`), `MessagingApiHarness.cs` (clientes `integrations.meta-graph` e `integrations.instagram-graph` interceptados) |

Todas las piezas tienen modelo en el repo. La única forma sin precedente exacto es el paso de baja dentro del procesador (D1), que reusa
la forma de los purgadores.

## 4. Reglas del repo que aplican

- `CLAUDE.md`:
  - el `Up` nunca borra datos (§1) y se informa la revisión al owner antes del merge;
  - TDD con evidencia literal; no inventar (el supuesto S1 está marcado);
  - nunca imprimir un secreto (tokens fuera de logs, del registro y de los mensajes de las pruebas);
  - commits con `Session:` y `Co-Authored-By:`; editar los `.cs` con la herramienta de edición; rutas absolutas del worktree.
- `.claude/rules/shopify.md`:
  - Integrations no usa el `IAuditRecorder` compartido (la baja no audita en Integrations);
  - el token de Shopify sólo lo refresca `ShopifyTokenRefreshWorker` bajo `ShopifyTokenLock` (D6: la baja sólo lee);
  - con el token vencido quien llama a la Admin API mira `AccessToken`/vencimiento, no `IsOperational`;
  - entrada «Eliminar una empresa» (se actualiza: la baja ya existe).
- `.claude/rules/messaging.md`: el override del webhook vive en la WABA (el `DELETE` también lo quita) y la guarda `tenant_deleted`.
- `.claude/rules/tenancy-y-servicios.md`, entrada «Eliminar una empresa»: el orden lo declara el procesador; el lease no se renueva (por eso
  el presupuesto de §2.6); la guarda de eliminación.
- `.claude/rules/sql-entre-modulos.md`: la pieza nueva sólo lee el esquema `integrations` desde Integrations; no se escribe SQL entre módulos.
- `.claude/rules/build-y-despliegue.md`: migración aditiva; un pod viejo ignora la columna.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre, nunca dos corridas a la vez, Kiri en Windows
  (`-e DOCKER_HOST=npipe://./pipe/kiri`).

## 5. Archivos

**Tenancy y BuildingBlocks**
- `src/BuildingBlocks/BuildingBlocks.Application/ITenantProviderOffboarding.cs` (crear): el puerto, `ProviderOffboardingResult` y
  `ProviderOffboardingOutcome`, con el XML de §2.3.
- `src/Modules/Tenancy/Modules.Tenancy.Domain/TenantDeletion.cs` (modificar): `ProviderOffboarding`, `RecordProviderOffboarding`.
- `src/Modules/Tenancy/Modules.Tenancy.Domain/TenantDeletionProviderEntry.cs` (crear): el record.
- `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenancyDbContext.cs` (modificar): columna `provider_offboarding` jsonb.
- `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/Migrations/<timestamp>_AddTenantDeletionProviderOffboarding.cs`, su
  `.Designer.cs` y `TenancyDbContextModelSnapshot.cs` (crear/modificar con `dotnet ef migrations add`): sólo `AddColumn` nulable / `DropColumn`.
- `src/Modules/Tenancy/Modules.Tenancy.Application/TenantDeletionProcessor.cs` (modificar): el paso 2 de §2.4.

**Integrations**
- `src/Modules/Integrations/Modules.Integrations.Application/IWhatsAppSignupGateway.cs` (modificar): `UnsubscribeAppAsync`.
- `src/Modules/Integrations/Modules.Integrations.Application/InstagramLogin.cs` (modificar): `IInstagramLoginGateway.UnsubscribeAsync`.
- `src/Modules/Integrations/Modules.Integrations.Application/Shopify/IShopifyAdminGateway.cs` (modificar): `UninstallAppAsync`.
- `src/Modules/Integrations/Modules.Integrations.Infrastructure/Meta/MetaGraphSignupGateway.cs` (modificar): el `DELETE` de la WABA.
- `src/Modules/Integrations/Modules.Integrations.Infrastructure/Meta/InstagramLoginGateway.cs` (modificar): el `DELETE` del usuario, con el XML
  del supuesto S1.
- `src/Modules/Integrations/Modules.Integrations.Infrastructure/Shopify/ShopifyAdminGateway.cs` (modificar): `UninstallMutation` y
  `UninstallAppAsync`.
- `src/Modules/Integrations/Modules.Integrations.Infrastructure/Offboarding/IntegrationsTenantProviderOffboarding.cs` (crear): §2.5 y §2.6.
- `src/Modules/Integrations/Modules.Integrations.Infrastructure/IntegrationsInfrastructureExtensions.cs` (modificar): el registro.
- `src/Modules/Integrations/Modules.Integrations.Infrastructure/Persistence/IntegrationsTenantDataPurger.cs` (modificar): el XML deja de
  decir «hasta la rebanada 5»; la baja corre antes, en el procesador.

**Pruebas**
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantDeletionTests.cs` (modificar): casos de `RecordProviderOffboarding`.
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantDeletionProcessorTests.cs` (modificar): `RecordingOffboarding` y los casos de §6;
  el `Fixture` pasa las dependencias nuevas a los casos que ya están.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantDeletionPersistenceTests.cs` (modificar): ida y vuelta de la columna.
- `tests/Modules/Integrations/Modules.Integrations.UnitTests/ProviderOffboardingGatewayTests.cs` (crear): los tres métodos de gateway.
- `tests/Modules/Integrations/Modules.Integrations.UnitTests/IntegrationsTestBed.Writes.cs` y `CompleteShopifyInstallHandlerTests.cs`
  (modificar): los tres dobles implementan el método nuevo (lanzan `NotSupportedException` si nadie lo usa).
- `tests/Modules/Integrations/Modules.Integrations.IntegrationTests/IntegrationsTenantProviderOffboardingTests.cs` (crear): el adaptador
  contra la base y los dobles HTTP.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/TenantDeletionMessagingApiTests.cs` (modificar): la punta a punta de §6.

**Reglas**
- `.claude/rules/shopify.md`: la entrada «Eliminar una empresa» (la app se desinstala antes de purgar; la tienda con una instalación de otra
  empresa se conserva; token vencido = `Failed`).
- `.claude/rules/messaging.md`: viñeta de la baja de la WABA al eliminar (quita también el override; WABA compartida = `KeptShared`; R3).
- `.claude/rules/tenancy-y-servicios.md`: la entrada «Eliminar una empresa» suma el paso de baja (`ITenantProviderOffboarding`, no lanza
  por el proveedor, corre una sola vez y se commitea antes de los purgadores, columna `provider_offboarding`).

## 6. Pasos

Tres bloques; cada tarea con su commit.

- **RED.** Si falla por compilación (miembro o clase inexistente), la evidencia es la salida del build, sin contenedores.
- **Integración.** Filtrada por el nombre de la prueba (`--filter "FullyQualifiedName~<Nombre>"`), una clase a la vez y nunca dos corridas a
  la vez. Los dobles HTTP: el `FakeMetaGraphHandler` y compañía de `IntegrationsApiHarness`, y los de `MessagingApiHarness`; ninguna prueba
  sale a Meta ni a Shopify.

### Bloque A: el registro y el paso en el procesador (Tenancy y BuildingBlocks)

**Tarea 1. Registro de la baja en el agregado y en la base.**
- RED:
  - `TenantDeletionTests.TheProviderOffboardingIsRecordedOnce` (unitaria): `RecordProviderOffboarding` con dos entradas las deja en
    `ProviderOffboarding`; una segunda llamada lanza `InvalidOperationException`; sobre una `Completed` o `Failed` lanza.
  - `TenantDeletionTests.ANewDeletionHasNotOffboardedYet`: `TenantDeletion.Request(...)` deja `ProviderOffboarding` en `null`.
  - `TenantDeletionPersistenceTests.TheProviderOffboardingRoundTripsAsJsonb` (integración): guardar una eliminación con
    `[whatsapp-cloud/222/Failed/http_500, shopify/tienda-a.myshopify.com/Done/null]` y releer en otro scope da la misma lista; la columna
    es `jsonb` y una eliminación sin baja queda `NULL`.

  Falla por compilación.
- GREEN: `TenantDeletionProviderEntry`, el miembro y el método en `TenantDeletion`, el mapeo en `ConfigureTenantDeletion` (misma forma que
  `PurgedRows`) y la migración `AddTenantDeletionProviderOffboarding`. Revisar que el `Up` sólo tenga `AddColumn`.
- Commit: `feat: record the provider offboarding of a tenant deletion`.

**Tarea 2. El puerto y el paso de baja en el procesador.**
- RED (unitarias, `TenantDeletionProcessorTests`, con un `RecordingOffboarding(List<string> steps, params ProviderOffboardingResult[] results)`
  que anota `offboard:{source}:{tenantId}` y puede lanzar):
  - `TheProvidersAreOffboardedBeforeAnyPurgerRuns` (criterio 1): pasos = `offboard:integrations:…`, `save`, luego los `purge:…`, luego el
    cierre.
  - `AProviderFailureIsRecordedAndTheDeletionStillCompletes` (criterio 2): con un resultado `Failed`/`http_500` de `whatsapp-cloud`/`222`,
    la eliminación queda `Completed` y `ProviderOffboarding` contiene esa entrada con `Outcome = "Failed"`.
  - `ARetryDoesNotOffboardAgain`: con `ProviderOffboarding` ya registrado, no hay paso `offboard:` y los purgadores corren.
  - `APurgerFailureAfterTheOffboardingKeepsTheRecord`: con un purgador que lanza, `ProcessAsync` lanza, el registro ya se guardó (paso `save`
    antes del `purge` que falla) y la eliminación sigue `Running`.
  - `AnOffboardingThatThrowsSavesNothingAndPurgesNothing`: si `OffboardAsync` lanza (no es un fallo del proveedor), `ProcessAsync` lanza, no
    hay `save` ni `purge`, y `ProviderOffboarding` sigue `null`.
  - `APendingTableStopsTheDeletionBeforeTheOffboarding`: con `ITenantPendingData` con filas, lanza el 422 de siempre y no hay `offboard:`.

  Falla por compilación.
- GREEN: `ITenantProviderOffboarding.cs`, las dos dependencias nuevas de `TenantDeletionProcessor` y el paso de §2.4. El registro en DI no
  cambia (`TenantDeletionProcessor` ya se resuelve por el contenedor; `IEnumerable<>` vacío si nadie implementa el puerto).
- Commit: `feat: offboard the providers of a tenant before purging it`.

### Bloque B: las llamadas y el adaptador de Integrations

**Tarea 3. Los tres métodos de gateway.**
- RED (unitarias, `ProviderOffboardingGatewayTests`, con el handler HTTP de las pruebas vecinas):
  - `TheWabaUnsubscribeIsADeleteWithTheTokenInTheHeader`: `UnsubscribeAppAsync("222", token)` manda `DELETE` a `…/v24.0/222/subscribed_apps`,
    `Authorization: Bearer <token>`, sin cuerpo y sin el token en la URL; 200 ⇒ `Succeeded`.
  - `AWabaUnsubscribeErrorComesBackAsAFailureWithItsCode`: 400 con `{"error":{"code":100}}` ⇒ `Failure.Code == 100`, sin lanzar.
  - `TheInstagramUnsubscribeIsADeleteOnTheIgUser`: `UnsubscribeAsync("9001", token)` manda `DELETE` a `graph.instagram.com/…/9001/subscribed_apps`
    con el bearer.
  - `TheShopifyUninstallSendsAppUninstallWithTheStoreToken`: `UninstallAppAsync("tienda-a.myshopify.com", token)` manda `POST` a
    `https://tienda-a.myshopify.com/admin/api/2026-10/graphql.json` con `X-Shopify-Access-Token` y un `query` que contiene `appUninstall`;
    200 con `userErrors: []` no lanza.
  - `AShopifyUninstallWithUserErrorsIsRejected`: 200 con un `userError` ⇒ `ShopifyGatewayException(Rejected)`; 401 ⇒ `Rejected` con
    `Status == 401`; 503 ⇒ `Unreachable`.

  Falla por compilación.
- GREEN: los métodos en los tres puertos y sus implementaciones; los tres dobles de unitarias implementan el método nuevo.
- Commit: `feat: add the provider calls that unsubscribe a WABA, an Instagram account and uninstall the Shopify app`.

**Tarea 4. El adaptador `IntegrationsTenantProviderOffboarding`.**
- RED (integración, filtrada, `IntegrationsTenantProviderOffboardingTests`, sembrando por repositorio como `IntegrationsTenantDataPurgerTests`;
  Instagram y Shopify con `IntegrationConnection.Create` + `IntegrationConnectionRoute.Create` como `SeedWhatsAppConnectionAsync`, con
  `tokenExpiresAt` en el futuro; el adaptador se resuelve por `GetServices<ITenantProviderOffboarding>()` con `Source == "integrations"`):
  - `EachWabaInstagramAccountAndStoreOfTheTenantIsCalledOnce` (criterio 1): la empresa tiene dos números en la WABA `222`, uno en `224`, la
    cuenta de Instagram `9001` y la tienda `tienda-a.myshopify.com`, más una conexión de Siigo. Los dobles reciben exactamente un `DELETE`
    `/222/subscribed_apps`, uno `/224/subscribed_apps`, uno `/9001/subscribed_apps` y un `appUninstall` a `tienda-a`, cada uno con el token
    de su conexión; nada para Siigo. Las cuatro entradas son `Done`.
  - `AProviderThatFailsComesBackAsFailedWithItsReason` (criterio 2): Meta responde 500 a `/222`, Shopify 401; las entradas son
    `Failed`/`http_500` y `Failed`/`http_401`, las demás `Done`, y `OffboardAsync` no lanza.
  - `AWabaThatAnotherTenantAlsoUsesIsNotUnsubscribed` (criterio 3): otra empresa tiene un número en la WABA `222`; no hay `DELETE` a `/222`
    y la entrada es `KeptShared`. La WABA `224`, sólo de la empresa, sí se llama.
  - `AStoreThatAnotherTenantIsLinkingIsNotUninstalled` (criterio 3): una instalación canjeada y vigente de `tienda-a` iniciada por otra
    empresa (`SeedInstallAsync`); no hay `appUninstall` y la entrada es `KeptShared`. Con la instalación vencida, sí se llama.
  - `AnExpiredShopifyTokenOrAnUninstalledAppIsNotCalled`: tienda con `tokenExpiresAt` pasado ⇒ `Failed`/`token_expired`; tienda en
    `NeedsAttention`/`app_uninstalled` ⇒ `AlreadyGone`; ninguna llamada a Shopify.
  - `TheCallsStopWhenTheBudgetRunsOut`: con `Budget` en 1 s y un doble de Meta que tarda más, la primera cuenta y las que siguen vuelven
    `Failed`/`budget_exhausted` y `OffboardAsync` termina sin lanzar.
  - `NoTokenReachesTheLogsOrTheResult`: con `WithCapturedLogs` y los tokens centinela (`SentinelMetaAccessToken` y uno de Shopify), ni los
    logs ni ninguna entrada contienen un token, también con Meta respondiendo un error que lo repite en el mensaje.
  - `ATenantWithoutMetaOrShopifyConnectionsCallsNobody`: sólo Siigo ⇒ lista vacía y ningún request en los dobles.

  Falla por compilación.
- GREEN: `IntegrationsTenantProviderOffboarding` (§2.5 y §2.6), su registro y el XML de `IntegrationsTenantDataPurger`.
- Commit: `feat: offboard the tenant's WABAs, Instagram accounts and Shopify stores before deleting it`.

### Bloque C: punta a punta y reglas

**Tarea 5. Punta a punta (criterios 1, 2 y 3) y reglas.**
- RED (integración, `TenantDeletionMessagingApiTests`, con `Arrange`, `SeedAsync` y `DeleteTenantAsync` del archivo):
  - `ATenantIsDeletedEvenWhenMetaRefusesAndTheRecordSaysWhich`: empresa sembrada con `SeedAsync(…, "111", "222", "113", "224")` y testigo
    con `SeedAsync(…, "333", "444", "335", "224")` (comparte la WABA del bot). El doble de `integrations.meta-graph` responde 500 al `DELETE
    /222/subscribed_apps`. Después de eliminar:
    - la eliminación queda `Completed` (`tenancy.tenant_deletions.status`);
    - `provider_offboarding` dice `whatsapp-cloud`/`222`/`Failed`/`http_500` y `whatsapp-cloud`/`224`/`KeptShared` (criterios 2 y 3);
    - el doble recibió el `DELETE` a `/222` (criterio 1) y ninguno a `/224` ni a `/444`;
    - las conexiones de la empresa ya no están y las de la testigo sí, con sus rutas.
  - `ATenantWithConversationsBotsIntegrationsAndTicketsIsDeletedWithItsFiles` sigue en verde: el doble responde 200 a los `DELETE` que no
    tiene guionados, o se guionan en `Arrange` (§8).

  Falla por la aserción del registro (`provider_offboarding` es `null` si el adaptador no está registrado en ese host) o por el doble.
- GREEN: lo que falte; las tres reglas de §5. Al final del bloque corren completas, una a la vez, `TenantDeletionMessagingApiTests`,
  `IntegrationsTenantProviderOffboardingTests` y `TenantDeletionProcessorTests`.
- Commit: `test: delete a tenant whose provider refuses the offboarding end to end`.

**Cobertura de criterios:**
- Criterio 1: tarea 2 (`TheProvidersAreOffboardedBeforeAnyPurgerRuns`), tarea 3, tarea 4 (`EachWabaInstagramAccountAndStoreOfTheTenantIsCalledOnce`)
  y tarea 5.
- Criterio 2: tarea 1, tarea 2 (`AProviderFailureIsRecordedAndTheDeletionStillCompletes`), tarea 4 (`AProviderThatFailsComesBackAsFailedWithItsReason`,
  `TheCallsStopWhenTheBudgetRunsOut`) y tarea 5.
- Criterio 3: tarea 4 (`AWabaThatAnotherTenantAlsoUsesIsNotUnsubscribed`, `AStoreThatAnotherTenantIsLinkingIsNotUninstalled`) y tarea 5.

## 7. Atajos prohibidos

- Llamar a Meta o Shopify desde un `ITenantDataPurger` o tragar ahí el fallo (`catch` y seguir).
- Que un fallo del proveedor lance y reintente la eliminación entera, o que `OffboardAsync` trague lo que no es del proveedor (la base,
  un bug).
- Volver a llamar a los proveedores en cada intento en vez de mirar `ProviderOffboarding`.
- Guardar el resultado en `last_error`, en `purged_rows`, en un log solamente o en un campo nuevo de un DTO (cambiaría el contrato).
- Poner un token, el cuerpo de una respuesta o el mensaje de una excepción en un log, en el registro o en el mensaje de una aserción.
- Refrescar el token de Shopify fuera de `ShopifyTokenRefreshWorker` y del candado, o llamar a `appUninstall` con un token vencido.
- Dar de baja una WABA, sin consultar las rutas de las otras empresas; o hacer una llamada por número en vez de una por WABA.
- Leer `shopify.stores` u otro esquema desde Integrations (SQL entre módulos), o escribir un adaptador en Bootstrapper para esto.
- Inventar otra llamada para Instagram (`/me/permissions`, `DELETE /{app-id}/subscriptions`) en lugar de la de §2.2 marcada como supuesto.
- Dejar que una prueba salga a `graph.facebook.com`, `graph.instagram.com` o a una tienda real; o una prueba que sólo mire el status sin
  afirmar el request en el doble y el registro.
- Borrar o actualizar filas en el `Up` de la migración.

## 8. Lo que queda al criterio del implementador

- El texto en inglés de los `LoggerMessage` y del XML, respetando lo que §2.6 permite registrar.
- Cómo se consulta en el adaptador (LINQ sobre `Routes`/`Connections`/`ShopifyInstalls` o `SqlQuery`), siempre en el esquema `integrations`
  y con el orden: WhatsApp, Instagram, Shopify.
- El timestamp de la migración.
- Cómo guiona los dobles HTTP en cada prueba (por ruta y método), incluido si `MessagingApiHarness` responde 200 por defecto a los `DELETE`
  `subscribed_apps` o si se guionan en `Arrange` de `TenantDeletionMessagingApiTests` para que el caso existente no cambie.
- Cómo arma las conexiones de Instagram y Shopify en las pruebas (helper local o en el harness), sin red.
- Nada de §2.8: son decisiones registradas y se nombran en el comentario de cierre.

## Decidido por el agente

- **Cambio de arquitectura menor (D1):** puerto nuevo `ITenantProviderOffboarding` en `BuildingBlocks.Application` y un paso nuevo en
  `TenantDeletionProcessor`, antes de los purgadores, que corre una sola vez por eliminación.
- **Migración (D2):** `AddTenantDeletionProviderOffboarding` agrega `tenancy.tenant_deletions.provider_offboarding jsonb NULL`. El `Up` no
  borra datos (sólo `AddColumn`); el `Down` hace `DropColumn`.
- **Supuesto sin verificar (D3/S1):** la baja de Instagram usa `DELETE /{igUserId}/subscribed_apps`, que Meta no documenta para Instagram
  Login; si falla, queda `Failed` en el registro.
- **Shopify por GraphQL `appUninstall`** (no el REST equivalente) y sin refrescar un token vencido (D6).
- **«Otra empresa también la usa»:** WhatsApp por WABA compartida en las rutas; Shopify por una instalación canjeada y vigente de otra
  empresa o sin empresa; Instagram no puede compartirse (índice único).
- **Fuera:** auditoría sin las bajas (D4); instalaciones de Shopify sin conexión (D5); desregistrar el número de WhatsApp (R3); presupuesto
  total de 3 min para no comerse el lease.
- **Contrato:** el spec **no** se desvía del contrato aprobado: no hay rutas, campos, códigos de error ni permisos nuevos.
