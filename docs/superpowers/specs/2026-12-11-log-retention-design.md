# Retención de `platform.request_failures` y `shopify.webhook_deliveries`: diseño

Tarjeta: <https://trello.com/c/fuV7Sk3V> · Rama: `feature/log-retention` · Base: `develop` `c2984880e`

## 1. Qué y por qué

**Pedido (copia literal de lo esencial de la tarjeta):**

> - `platform.request_failures` no tiene worker de retención. Sólo se purga a mano por tenant (`PurgeRequestFailures`) o al
>   borrar el tenant (`PlatformTenantDataPurger`). Guarda `exception.ToString()` y el path enmascarado. Crece sin límite.
> - `shopify.webhook_deliveries` guarda el jsonb completo de cada webhook (datos personales del comprador) para siempre. Ley 1581.
> - Propuesta original: worker diario que borre en lotes.

**Decisión del owner (2026-12-11), literal:** «aprobado: plazo 15 días, borra fila». Interpretación registrada en la tarjeta, sin
objeción: el plazo de 15 días aplica a las dos tablas; en `webhook_deliveries` se borra la fila entera y sólo las ya procesadas
(`processed_at` no nulo) con más de 15 días; las pendientes nunca se borran. Worker diario, borra en lotes, nunca en una migración.

**Criterios de aceptación:**

1. Un proceso periódico (diario) borra de `platform.request_failures` las filas con `occurred_at` anterior a ahora − 15 días, de
   todos los tenants.
2. El mismo tipo de proceso borra de `shopify.webhook_deliveries` las filas con `processed_at` no nulo y anterior a ahora − 15 días.
   Una fila pendiente (`processed_at IS NULL`) nunca se borra, por vieja que sea.
3. El borrado va en lotes acotados (no una sola sentencia sobre toda la tabla) y usa el reloj inyectable (`IClock`), no
   `DateTimeOffset.UtcNow`.
4. El plazo (15 días) es configurable por opciones con 15 por defecto, o constante nombrada; la elección sigue el patrón del repo y
   se justifica (§2, D-3).
5. Con varias réplicas no hay dos purgas corriendo a la vez de forma dañina, o se justifica por qué es seguro (§2, D-4).
6. Ninguna migración nueva borra datos. Los índices que el `DELETE` por fecha necesita para no recorrer la tabla se agregan en
   migraciones que sólo crean índice (§2, D-5).

Prototipo: no aplica
Necesidad: no aplica (tarjeta de la revisión del backend 2026-12-11)
Evidencia: ninguna (no cambia UI ni contrato HTTP)

Contrato HTTP: sin cambios. `DELETE /request-log` (purga manual por tenant, ventana de 7 días,
`PurgeRequestFailuresHandler.RetentionDays`) sigue igual: la purga automática de 15 días es un piso adicional, no la reemplaza.

## 2. Diseño

**Resumen.** Un `BackgroundService` por módulo, cada uno en la Infrastructure del módulo dueño de la tabla, calcado de
`ApiKeyRequestPurgeWorker` (ApiAccess), que ya hace exactamente esto: `DELETE` por corte de edad, 15 días como constante, lotes de
1000, intervalo de 24 h como constante, primera pasada al arrancar, `DrainAsync` `internal` para las pruebas.

| Pieza | Módulo / capa | Patrón |
| --- | --- | --- |
| `RequestFailurePurgeWorker` | `Modules.Platform.Infrastructure/Retention/` | `ApiKeyRequestPurgeWorker` |
| `ShopifyWebhookDeliveryPurgeWorker` | `Modules.Shopify.Infrastructure/Workers/` | `ApiKeyRequestPurgeWorker` + filtro de procesadas de `WebhookPurgeWorker` (Messaging) |
| Índice `IX_request_failures_occurred_at` (`occurred_at`) | `PlatformDbContext` + migración EF | `IX_api_key_requests_occurred` en `ApiAccessDbContext` |
| Índice `IX_webhook_deliveries_processed_at` (`processed_at`) | `ShopifyDbContext` + migración EF | ídem |
| Clasificación multi-réplica | `MultiReplicaInventory` | entradas `Idempotent` de `WebhookPurgeWorker` y `ApiKeyRequestPurgeWorker` |

**D-1. Un worker por módulo, no uno central en Bootstrapper.** Cada módulo es dueño de su tabla y de su `DbContext`; los cuatro
precedentes de purga (`WebhookPurgeWorker`, `ApiKeyRequestPurgeWorker`, `OrderBrowserIpPurgeWorker`, `InAppNotificationRetentionWorker`)
viven en la Infrastructure del módulo. Un worker en Bootstrapper que borre tablas de dos módulos por SQL crudo cae en
`.claude/rules/sql-entre-modulos.md` (columnas leídas por nombre desde fuera del módulo: renombrar compila y rompe) sin necesidad.
Las piezas no tocan Application ni Domain: la constante, el SQL y el `BackgroundService` son mecanismo de infraestructura, así que
`Application` sigue sin referenciar EF ni Npgsql (lo verifica `tests/ArchitectureTests`).

**D-2. La sentencia.** Una por lote, con el corte calculado en cada vuelta desde `IClock` (como `ApiKeyRequestPurgeWorker`):

```sql
-- Platform
DELETE FROM platform.request_failures
WHERE id IN (SELECT id FROM platform.request_failures
             WHERE occurred_at < {cutoff} ORDER BY occurred_at LIMIT {BatchSize})

-- Shopify
DELETE FROM shopify.webhook_deliveries
WHERE id IN (SELECT id FROM shopify.webhook_deliveries
             WHERE processed_at IS NOT NULL AND processed_at < {cutoff} ORDER BY processed_at LIMIT {BatchSize})
```

- **`ORDER BY` la columna del corte, no `id`** (única diferencia con el modelo, a propósito): con el índice nuevo, Postgres recorre
  el índice en orden y para a las 1000 filas. Con `ORDER BY id` y el filtro por fecha, la primera pasada sobre una tabla que nunca se
  purgó tendría que ordenar todas las filas viejas para tomar 1000 (o recorrer la PK entera en el último lote, que sale incompleto).
  En `webhook_deliveries` el `id` es la llegada, no el procesado, así que ni siquiera están alineados.
- **`processed_at IS NOT NULL` explícito** aunque `processed_at < x` ya excluye los nulos: la regla de la pendiente queda escrita
  en la sentencia, no implícita en la semántica de `NULL`.
- **Repetir hasta que un lote salga incompleto** (`while (deleted == BatchSize)`), un scope nuevo por lote: idéntico al modelo.
- **«Más de 15 días» es `<` estricto:** la fila que cae justo en el corte se queda (como `ADeliveryProcessedExactlyAtTheCutoffStays`).
- **`request_failures` incluye las filas con `tenant_id` nulo** (fallos anónimos, la columna es nullable): hoy ni la purga manual
  por tenant ni la del tenant borrado las alcanzan. El criterio 1 dice «de todos los tenants»; la sentencia no filtra por tenant.

**D-3. 15 días como constante nombrada, no opción.** `internal const int RetentionDays = 15;` en cada worker, con el comentario de
que la fijó el owner (2026-12-11, tarjeta fuV7Sk3V). El repo usa constante cuando la ventana es una decisión del owner o legal:
`ApiKeyRequest.RetentionDays = 15`, `OrderBrowserIpPurgeProcessor.RetentionDays = 180` («la fijó el owner (D-10) y no es
configurable»), `PurgeRequestFailuresHandler.RetentionDays = 7`. Las opciones (`Messaging:Workers:DeliveryRetentionDays`,
`Notifications:InApp:RetentionDays`) son para afinación operativa. Esta ventana es de Ley 1581: una opción permitiría estirarla por
configuración sin pasar por el owner. El intervalo (24 h) también es constante (`IntervalHours`, como `ApiKeyRequestPurgeWorker`):
Platform no tiene clase de opciones y crear una sólo para el intervalo es configuración sin consumidor.

En Platform conviven dos ventanas y eso es correcto: 7 días a mano por tenant (`DELETE /request-log`), 15 automática para todos. El
comentario de la constante nombra la otra para que nadie las «unifique».

**D-4. Varias réplicas: `Idempotent`, sin candado.** Es la clasificación de `WebhookPurgeWorker` y `ApiKeyRequestPurgeWorker` en
`MultiReplicaInventory` («DELETE por corte»). Dos pods a la vez: el segundo `DELETE` espera la fila bloqueada, la encuentra borrada y
cuenta menos; su bucle termina antes y el otro pod sigue. No hay efecto externo ni auditoría que se duplique. Un deadlock entre dos
lotes (órdenes de bloqueo distintos) es posible y raro: cae en el `catch` del worker, se loguea y la purga corre en el próximo
intervalo, como en los precedentes. Un advisory lock (`ShopifyTokenRefreshWorker`) se descarta: protege un efecto externo que aquí
no existe.

**D-5. Índices, en migraciones que sólo crean índice.**

- `platform.request_failures`: hoy tiene `(tenant_id, occurred_at)`, `(tenant_id, module)` y `(tenant_id, error_code)`; ninguno
  sirve a un corte global por `occurred_at`. Nuevo `IX_request_failures_occurred_at (occurred_at)`.
- `shopify.webhook_deliveries`: hoy tiene `webhook_id` único, el parcial de pendientes (`id` con `processed_at IS NULL`, justo lo
  contrario) y `shop_domain`. Nuevo `IX_webhook_deliveries_processed_at (processed_at)`.
- Se declaran con `HasIndex(...).HasDatabaseName(...)` en el `DbContext` y la migración se genera con el factory de diseño
  (`.claude/rules/build-y-despliegue.md`). El `Up` de cada una contiene **sólo** `CreateIndex`; el `Down`, sólo `DropIndex`. Son
  aditivas (expand): el código viejo las ignora y se despliegan sin corte.
- `CREATE INDEX` normal, no `CONCURRENTLY`: el único precedente de `CONCURRENTLY`
  (`20261203125545_AddMessagesConversationCreatedIndex`) existe por `messaging.messages`, la tabla de más tráfico, y trae ~100 líneas
  de reparación de índices inválidos y riesgo de colgar el arranque. Estas dos tablas reciben fallos de request y webhooks de
  Shopify: el bloqueo de escritura dura lo que tarda en construirse un índice sobre una columna `timestamptz`, y un webhook que
  espera esos segundos no se pierde (y si fallara, Shopify reintenta). Las migraciones con índice del repo (p. ej. el parcial de
  `browser_ip`, `fb9400695`) van con `CreateIndex` normal.

**D-6. Lo que no cambia en Shopify, verificado en el código.**

- **Deduplicación por `webhook_id`:** borrar la fila permite que el mismo `webhook_id` vuelva a entrar. Shopify reintenta una entrega
  durante horas, no semanas; 15 días después ya no reintenta. Messaging hace lo mismo con `body_sha256` a los 7 días.
- **Una fila procesada es terminal:** el reclamo (`WebhookDeliveries.TryClaimAsync`) exige `processed_at IS NULL` y sólo
  `MarkProcessedAsync` pone `processed_at`. Las que agotaron intentos quedan procesadas (con `last_error`) y también se purgan, como en
  Messaging.
- **Nadie lee filas procesadas:** `QueueMetricsSource` sólo cuenta `processed_at IS NULL`; `QueueDoorbellInterceptor` sólo timbra
  `INSERT`; `shop/redact` (`DeleteByShopDomainAsync`) y `ShopifyTenantDataPurger` también borran y no chocan (borrar lo ya borrado
  no falla).

**Alternativas descartadas:**

- **Camino corto: un solo `ExecuteDeleteAsync` sin lotes** (como `RequestFailureRepository.PurgeOlderThanAsync`). La primera pasada
  sobre una tabla que nunca se purgó borraría todo en una transacción larga: bloqueos, WAL de golpe y riesgo de timeout. El criterio 3
  pide lotes.
- **Borrar en una migración:** prohibido por la regla dura del `Up` (`CLAUDE.md`).
- **Worker central en Bootstrapper:** D-1.
- **Ventana por opciones:** D-3.
- **Reusar `IRequestFailureRepository` / el puerto de Shopify en Application:** el purgado es mecanismo sin regla de negocio; los
  precedentes lo resuelven con SQL en el worker de Infrastructure. Subirlo a Application sería una capa más sin consumidor.
- **Procesador + worker** (`OrderBrowserIpPurgeProcessor`): válido, pero `ApiKeyRequestPurgeWorker` es el precedente más cercano
  (mismo `DELETE`, misma ventana) y es una sola clase.

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
| --- | --- |
| `RequestFailurePurgeWorker`, `ShopifyWebhookDeliveryPurgeWorker` | `src/Modules/ApiAccess/Modules.ApiAccess.Infrastructure/ApiKeyRequestPurgeWorker.cs` |
| Filtro «sólo procesadas» | `src/Modules/Messaging/Modules.Messaging.Infrastructure/Webhook/WebhookPurgeWorker.cs` |
| Constante de ventana fijada por el owner, con comentario | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Retention/OrderBrowserIpPurgeProcessor.cs` (`RetentionDays`) |
| Registro del hosted service | `src/Modules/ApiAccess/Modules.ApiAccess.Infrastructure/ApiAccessInfrastructureExtensions.cs` (`AddHostedService<ApiKeyRequestPurgeWorker>`) y `src/Modules/Shopify/Modules.Shopify.Infrastructure/ShopifyInfrastructureExtensions.cs` |
| Índice por fecha para la purga | `src/Modules/ApiAccess/Modules.ApiAccess.Infrastructure/Persistence/ApiAccessDbContext.cs` (`IX_api_key_requests_occurred`) |
| Entrada `Idempotent` del inventario | `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` (`WebhookPurgeWorker`, `ApiKeyRequestPurgeWorker`) |
| Proyecto de integración nuevo de Platform | `tests/Modules/ApiAccess/Modules.ApiAccess.IntegrationTests/` (csproj, `ApiAccessApiHarness.cs`) |
| Prueba de purga que llama `DrainAsync` | `tests/Modules/ApiAccess/Modules.ApiAccess.IntegrationTests/ApiKeyRequestPersistenceTests.cs` (`ThePurgeDeletesOnlyRowsOlderThanFifteenDays`) |
| Prueba del borde con reloj fijo | `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/WebhookPurgeTests.cs` (`ADeliveryProcessedExactlyAtTheCutoffStays`, `WithTestClock`/`TestClock` de `MessagingApiHarness.cs`) |
| Prueba de más de un lote | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderBrowserIpPurgeTests.cs` (`MoreThanOneBatchIsClearedInOnePass`) |
| Worker de Shopify creado a mano en un host del pool | `tests/Modules/Shopify/Modules.Shopify.IntegrationTests/CitySynonymEndToEndTests.cs:253` (`ActivatorUtilities.CreateInstance<...>(...).DrainAsync`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: **el `Up` de una migración nunca borra datos**; antes del merge se revisan los `Up` nuevos y se le
  informa el resultado al owner. TDD con RED y GREEN literales. Commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Convenciones: capas verificadas por `tests/ArchitectureTests`; Application no referencia EF ni Npgsql.
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición (UTF-8 sin BOM), nunca con `Set-Content`.
- `.claude/rules/build-y-despliegue.md`: migraciones expand/contract; generarlas con el factory de diseño
  (`dotnet ef migrations add <Nombre> --project src/Modules/<Modulo>/Modules.<Modulo>.Infrastructure --context <Modulo>DbContext -o Persistence/Migrations`);
  **todo hosted service nuevo se clasifica en `MultiReplicaInventory` en el mismo commit**; un `.csproj` nuevo trae su
  `packages.lock.json` (el `Dockerfile` restaura en `--locked-mode`).
- `.claude/rules/pruebas-y-entorno-local.md`: en Shopify se presta par con `RentAsync()`; los hosts del pool arrancan sin workers
  (el worker se crea con `ActivatorUtilities`); una prueba que cambia `IClock` o deriva el host usa host propio
  (`StartDatabaseAsync` + `new QepApiFactory`) con un comentario de una línea del motivo. El implementador corre integración
  filtrada por el nombre de sus pruebas; el gate lo corre quien cierra la rama.
- `.claude/rules/shopify.md` (eliminación de empresa): `ShopifyTenantDataPurger` ya borra `webhook_deliveries` por `shop_domain`;
  la purga nueva no lo toca ni lo reemplaza.
- `.claude/rules/sql-entre-modulos.md`: no aplica por diseño (D-1); cada worker borra sólo la tabla de su módulo.
- Workspace `CLAUDE.md` § Presupuesto de pruebas: integración filtrada mientras se itera, nunca dos corridas a la vez.

## 5. Archivos

Producción, Platform:

- `src/Modules/Platform/Modules.Platform.Infrastructure/Retention/RequestFailurePurgeWorker.cs` (nuevo): `BackgroundService` que
  borra en lotes los fallos con más de 15 días, cada 24 h.
- `src/Modules/Platform/Modules.Platform.Infrastructure/PlatformInfrastructureExtensions.cs`: `AddHostedService<RequestFailurePurgeWorker>()`.
- `src/Modules/Platform/Modules.Platform.Infrastructure/Persistence/PlatformDbContext.cs`: `HasIndex(OccurredAt)` con nombre
  `IX_request_failures_occurred_at` y comentario «para que la purga diaria no recorra toda la tabla».
- `src/Modules/Platform/Modules.Platform.Infrastructure/Persistence/Migrations/<ts>_AddRequestFailuresOccurredAtIndex.cs` y
  `.Designer.cs` (nuevos, generados) y `PlatformDbContextModelSnapshot.cs` (regenerado): sólo `CreateIndex`/`DropIndex`.
- `src/Modules/Platform/Modules.Platform.Infrastructure/Modules.Platform.Infrastructure.csproj`:
  `<InternalsVisibleTo Include="Modules.Platform.IntegrationTests" />`.

Producción, Shopify:

- `src/Modules/Shopify/Modules.Shopify.Infrastructure/Workers/ShopifyWebhookDeliveryPurgeWorker.cs` (nuevo): `BackgroundService`
  que borra en lotes las entregas procesadas con más de 15 días, cada 24 h; nunca una pendiente.
- `src/Modules/Shopify/Modules.Shopify.Infrastructure/ShopifyInfrastructureExtensions.cs`: `AddHostedService<ShopifyWebhookDeliveryPurgeWorker>()`.
- `src/Modules/Shopify/Modules.Shopify.Infrastructure/Persistence/ShopifyDbContext.cs` (`ConfigureDelivery`): `HasIndex(ProcessedAt)`
  con nombre `IX_webhook_deliveries_processed_at` y el mismo comentario.
- `src/Modules/Shopify/Modules.Shopify.Infrastructure/Persistence/Migrations/<ts>_AddWebhookDeliveriesProcessedAtIndex.cs` y
  `.Designer.cs` (nuevos, generados) y `ShopifyDbContextModelSnapshot.cs` (regenerado): sólo `CreateIndex`/`DropIndex`.

Pruebas:

- `tests/Modules/Platform/Modules.Platform.IntegrationTests/Modules.Platform.IntegrationTests.csproj` (nuevo): copia del de
  ApiAccess (referencia a `src/Api/Api.csproj`, Testcontainers, xunit.v3).
- `tests/Modules/Platform/Modules.Platform.IntegrationTests/packages.lock.json` (nuevo, generado por `dotnet restore`).
- `tests/Modules/Platform/Modules.Platform.IntegrationTests/PlatformApiHarness.cs` (nuevo): `StartDatabaseAsync` (con
  `MigratedPostgres`), `QepApiFactory` con `IClock` opcional, `ScalarAsync`/`ExecuteAsync`; recortado de `ApiAccessApiHarness`.
- `tests/Modules/Platform/Modules.Platform.IntegrationTests/RequestFailurePurgeTests.cs` (nuevo): casos de la purga de Platform.
- `tests/Modules/Shopify/Modules.Shopify.IntegrationTests/ShopifyWebhookDeliveryPurgeTests.cs` (nuevo): casos de la purga de Shopify.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`: dos entradas `Idempotent` con su evidencia.
- `Backend.slnx`: el proyecto `Modules.Platform.IntegrationTests` en la carpeta de pruebas de Platform.

Documentación:

- `README.md`: una línea en el flujo de webhooks de Shopify («las procesadas se purgan a los 15 días») y una en la sección del log
  de fallos de peticiones (purga automática a 15 días, además de la manual de 7). `docs/estado.md` y su registro se actualizan en
  `develop` al mergear, no en la rama.

## 6. Pasos

Dos bloques, un implementador cada uno (o uno solo en secuencia); cada paso, su commit.

**Bloque A — Platform**

1. **Proyecto de integración de Platform.** Crear csproj, `PlatformApiHarness.cs`, entrada en `Backend.slnx`, `InternalsVisibleTo`,
   y `dotnet restore` para su `packages.lock.json`. Sin prueba propia: lo prueba el paso 2. Commit `test(platform): add the
   integration test project`.
2. **Purga de Platform (criterios 1 y 3).** RED: `RequestFailurePurgeTests` no compila sin `RequestFailurePurgeWorker` (la evidencia
   es la salida del build). Pruebas, todas con host propio (`StartDatabaseAsync` + `new QepApiFactory`), arrancando el host para que
   migre, sembrando por SQL (`INSERT INTO platform.request_failures ...`) y llamando
   `factory.Services.GetServices<IHostedService>().OfType<RequestFailurePurgeWorker>().Single().DrainAsync(ct)`:
   - `ThePurgeDeletesFailuresOlderThanFifteenDaysOfEveryTenant`: reloj fijo (`2026-12-11T12:00Z`); filas de 16 días de dos tenants
     distintos y una con `tenant_id` nulo se borran; una de 14 días se queda. Afirma los ids que quedan.
   - `AFailureExactlyAtTheCutoffStays`: reloj fijo; `occurred_at = cutoff − 1 µs` se borra, `occurred_at = cutoff` se queda.
   - `ThePurgeUsesTheInjectedClock`: reloj fijo en `2020-01-15T00:00Z`; filas en `2020-01-10` (5 días) y `2019-12-20` (26 días). Sólo
     la de 2019 se borra. Con `DateTimeOffset.UtcNow` se borrarían las dos: la prueba falla si el worker no usa `IClock`.
   - `MoreThanOneBatchIsDeletedInOnePass`: 1050 filas de 20 días (`generate_series`) y una de 1 día; tras un `DrainAsync` quedan 1.
   GREEN: `RequestFailurePurgeWorker` con esta forma:

   ```csharp
   internal sealed partial class RequestFailurePurgeWorker(
       IServiceScopeFactory scopeFactory, ILogger<RequestFailurePurgeWorker> logger) : BackgroundService
   {
       internal const int BatchSize = 1000;
       internal const int IntervalHours = 24;
       internal const int RetentionDays = 15; // owner 2026-12-11; la purga manual por tenant guarda 7 (PurgeRequestFailuresHandler)
       protected override Task ExecuteAsync(CancellationToken stoppingToken);
       internal Task DrainAsync(CancellationToken cancellationToken);
   }
   ```

   Registro en `PlatformInfrastructureExtensions`. Integración filtrada: `--filter "FullyQualifiedName~RequestFailurePurgeTests"`.
   Commit `feat(platform): purge request failures older than 15 days`.
3. **Inventario multi-réplica (criterio 5).** RED: `MultiReplicaInventoryTests` en rojo por el hosted service sin clasificar
   (`ArchitectureTests` no necesita contenedores para esa aserción; si la prueba corre en el contenedor real, se ejecuta filtrada).
   GREEN: entrada `Idempotent` `Modules.Platform.Infrastructure.Retention.RequestFailurePurgeWorker` con
   «`Modules/Platform/.../Retention/RequestFailurePurgeWorker.cs:<línea> — DELETE por corte en lotes`». Va en el mismo commit que el
   paso 2 si la prueba ya está roja ahí (regla de build-y-despliegue).
4. **Índice de Platform (criterio 6).** Sin prueba de comportamiento nueva (el índice no cambia resultados): `HasIndex` en
   `PlatformDbContext`, `dotnet ef migrations add AddRequestFailuresOccurredAtIndex ...`, revisar a mano que el `Up` sólo tenga
   `CreateIndex(name: "IX_request_failures_occurred_at", schema: "platform", table: "request_failures", column: "occurred_at")`.
   Verde: `RequestFailurePurgeTests` sigue en verde (el host aplica la migración al arrancar). Commit
   `feat(platform): index request failures by occurrence for the purge`.

**Bloque B — Shopify**

5. **Purga de Shopify (criterios 2 y 3).** RED: `ShopifyWebhookDeliveryPurgeTests` no compila sin el worker. Pruebas, sembrando por
   `ExecuteAsync(connectionString, "INSERT INTO shopify.webhook_deliveries (webhook_id, topic, shop_domain, api_version, payload,
   received_at, attempts, processed_at) ...")` y llamando `ActivatorUtilities.CreateInstance<ShopifyWebhookDeliveryPurgeWorker>(factory.Services).DrainAsync(ct)`:
   - `OnlyDeliveriesProcessedMoreThanFifteenDaysAgoAreDeleted` (par prestado, `RentAsync()`; tiempos relativos al `IClock` del host):
     procesada hace 16 días se borra; procesada hace 14 se queda; pendiente recibida hace 40 días (`processed_at` nulo) se queda;
     pendiente con `attempts > 0` y `lease_until` vencido de hace 40 días se queda. Afirma los `webhook_id` que quedan.
   - `ADeliveryProcessedExactlyAtTheCutoffStays` (host propio con reloj fijo, comentario del motivo): `cutoff − 1 µs` se borra,
     `cutoff` se queda.
   - `ThePurgeUsesTheInjectedClock` (host propio, reloj en `2020-01-15T00:00Z`): procesada el `2020-01-10` se queda, el `2019-12-20`
     se borra.
   - `MoreThanOneBatchIsDeletedInOnePass` (par prestado): 1050 procesadas de hace 20 días (`generate_series`, `webhook_id` distinto
     por fila) y una pendiente; tras un `DrainAsync` queda sólo la pendiente.
   El reloj fijo se cambia en el host propio con `WithWebHostBuilder` + `ConfigureTestServices` (reemplazo de `IClock`), como
   `WithTestClock` de `MessagingApiHarness`. GREEN: `ShopifyWebhookDeliveryPurgeWorker` con la misma forma del paso 2 y la sentencia
   de D-2. Registro en `ShopifyInfrastructureExtensions`. Integración filtrada por
   `FullyQualifiedName~ShopifyWebhookDeliveryPurgeTests`. Commit `feat(shopify): purge processed webhook deliveries older than 15 days`.
6. **Inventario multi-réplica (criterio 5).** Igual que el paso 3, con
   `Modules.Shopify.Infrastructure.Workers.ShopifyWebhookDeliveryPurgeWorker`, evidencia «DELETE por corte en lotes, sólo
   `processed_at IS NOT NULL`». En el commit del paso 5.
7. **Índice de Shopify (criterio 6).** Como el paso 4: `HasIndex(ProcessedAt)` en `ConfigureDelivery`,
   `dotnet ef migrations add AddWebhookDeliveriesProcessedAtIndex ... --context ShopifyDbContext`, `Up` sólo con
   `CreateIndex(name: "IX_webhook_deliveries_processed_at", schema: "shopify", table: "webhook_deliveries", column: "processed_at")`.
   Verde: `ShopifyWebhookDeliveryPurgeTests` sigue en verde. Commit `feat(shopify): index webhook deliveries by processing time for the purge`.
8. **README.** Las dos líneas de §5. Commit `docs: describe the 15-day purge of request failures and shopify deliveries`.

Cobertura: criterio 1 → paso 2; 2 → paso 5; 3 → pasos 2 y 5 (`ThePurgeUsesTheInjectedClock`, `MoreThanOneBatchIsDeletedInOnePass`;
el tamaño acotado del lote se ve en el `LIMIT {BatchSize}` del código, revisado por el bloque); 4 → D-3, constantes de los pasos 2 y
5; 5 → pasos 3 y 6; 6 → pasos 4 y 7, más la revisión de los `Up` antes del merge.

## 7. Atajos prohibidos

- Borrar filas viejas en una migración (aunque sea «una sola vez para ponerse al día»): regla dura del `Up`.
- Un `DELETE` o `ExecuteDeleteAsync` sin lotes sobre toda la tabla, o reutilizar `RequestFailureRepository.PurgeOlderThanAsync` en un
  bucle por tenant (no alcanza las filas sin tenant y no tiene lotes).
- `DateTimeOffset.UtcNow` (o `now()` de Postgres en la sentencia) en vez de `IClock`.
- Borrar entregas de Shopify pendientes (`processed_at IS NULL`), o filtrar por `received_at` en vez de `processed_at`.
- Poner la ventana en `appsettings` / opciones (D-3) o cambiar `PurgeRequestFailuresHandler.RetentionDays` (7) para «alinearla».
- Un worker en Bootstrapper que borre las dos tablas (D-1).
- Agregar el hosted service sin su entrada en `MultiReplicaInventory`, o clasificarlo `Unsafe`.
- Probar con `Task.Delay` o esperando el temporizador del worker: se llama `DrainAsync`.
- Pruebas que afirmen cuántas veces corrió el bucle o simulen el `DbContext`: se afirma lo que queda en la tabla.
- Mezclar en la migración del índice cualquier otra operación del modelo que EF detecte pendiente: si aparece, se para y se avisa.
- Probar la purga de Platform desde el proyecto de integración de otro módulo para no crear el de Platform.

## 8. Lo que queda al criterio del implementador

- Los textos de los `LoggerMessage` (en inglés, sólo conteos, nunca contenido de filas), y sus nombres.
- Si el harness de Platform expone el reloj como parámetro de `QepApiFactory` o como `WithTestClock` aparte; y si en Shopify el
  reloj fijo va en un ayudante privado del archivo de pruebas (preferible: cambiar `ShopifyApiHarness` dispara el aviso «Apoyo de
  pruebas cambiado» del gate).
- Una prueba de plan (`EXPLAIN` con `enable_seqscan = off`, como `TheLastReceivedQueryUsesTheProviderIndex`) que demuestre que la
  sentencia usa el índice nuevo: opcional, y sólo si la consulta del lote queda en una constante que la prueba pueda reutilizar (no
  copiar el SQL en la prueba).
- Orden de los bloques y si van en uno o dos implementadores.
- Los nombres exactos de las clases de prueba y de las filas sembradas, mientras cubran los casos de §6.

## Para el cierre

- `.\scripts\test-feature.ps1` dará el aviso «Requiere autorización del owner: cambió una prueba de arquitectura» por
  `MultiReplicaInventory.cs`: es la clasificación obligatoria de dos hosted services nuevos (regla de build-y-despliegue), se registra
  en el comentario de cierre y no frena el merge (decisión del owner 2026-12-06).
- Antes del merge: revisar los dos `Up` nuevos (sólo `CreateIndex`) e informarlo al owner, como manda la regla dura.
- Al desplegar, la primera pasada de cada worker borra todo el histórico de más de 15 días de las dos tablas, en lotes. Es lo
  aprobado; se menciona en el comentario de cierre para que el owner no se sorprenda con el conteo del log.
