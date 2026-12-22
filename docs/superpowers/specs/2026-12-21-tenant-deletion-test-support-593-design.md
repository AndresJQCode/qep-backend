# Ayudantes de la eliminación de empresas en las pruebas, una sola copia (tarjeta 593) — diseño

Repo: `qep-backend` · Rama: `chore/tenant-deletion-support-593` · Base: `develop` `e3b542d24` ·
Tarjeta: 593 - [backend] Deuda: usar `TenantDeletionTestSupport` en los demás módulos · Viene de la 590 (merge `ce7848ad7`),
spec de origen `docs/superpowers/specs/2026-12-20-deuda-cronometro-590-design.md` §2.2.

## 1. Qué y por qué

**Pedido (copia literal de la descripción de la tarjeta, tal como llegó en el encargo):**

> **Deuda.** Viene de https://trello.com/c/iO8f9mKp (tarjeta 590, bloques A y B ya en develop, merge `ce7848ad7`). Spec de origen: `docs/superpowers/specs/2026-12-20-deuda-cronometro-590-design.md` §2.2. Necesidad: https://trello.com/c/Xz3nDjlk.
>
> **Qué y por qué.** `RemoveTenantDeletionWorker` y `RequestTenantDeletionAsync` están copiados en las pruebas de integración de varios módulos. La 590 dejó una sola copia en `tests/Shared/TenantDeletionTestSupport.cs` (`namespace Qep.Testing`, enlazada a todos los `*.IntegrationTests` desde `tests/Directory.Build.props`) y la usa sólo Projects. Falta migrar el resto para que no se desfasen.
>
> **Pendientes** (copias a reemplazar, verificar la línea en el código antes de tocar):
> - [ ] `SupportApiHarness.cs` (~389-410): ojo, Support llama `RemoveTenantDeletionWorker` dentro de su propio `OpenAsync`; la comprobación `Assert.Single` del ayudante nuevo fallaría con una segunda llamada.
> - [ ] Notifications: `InAppTestSupport.cs` (~30-50).
> - [ ] Geography: `GeographyApiHarness.cs` (~87, sólo la de pedir la eliminación).
> - [ ] En línea dentro de la clase de prueba: `ShopifyTenantDeletionIntakeTests.cs`, `TenantDeletionIntakeTests.cs` (Messaging), `AutomationsTenantDeletionIntakeTests.cs`, `WmsTenantDataPurgerTests.cs`, `InventoryEventsConsumerTests.cs` (Wms) y tres pruebas de Quotations.
> - [ ] Decidir la forma del ayudante: Quotations y Wms usan otro slug y nombre (¿parámetros?); Messaging usa un `completed` (¿parámetro?). Si la forma cambia, ajustar `TenantDeletionTestSupport` sin romper a Projects.
>
> **Criterios de aceptación:**
> - Ninguno de esos módulos conserva su copia: todos llaman a `TenantDeletionTestSupport` (o queda escrito por qué uno no puede).
> - Sin cambio de comportamiento: las pruebas de eliminación de cada módulo tocado siguen en verde, corridas filtradas por nombre por módulo.
> - Sin migración, sin cambio de contrato, sin tocar `src/`.
>
> **Cuidado:** el gate correrá clases de ocho módulos; no se mezcla con otro cambio (`.claude/rules/pruebas-y-entorno-local.md`). Un bloque por módulo (o dos), un implementador por bloque, un solo gate al final.
>
> **Decisiones pendientes del owner:** ninguna.

**Criterios de aceptación** (copiados de la tarjeta):

1. Ninguno de esos módulos conserva su copia: todos llaman a `TenantDeletionTestSupport` (o queda escrito por qué uno no puede).
2. Sin cambio de comportamiento: las pruebas de eliminación de cada módulo tocado siguen en verde, corridas filtradas por nombre
   por módulo.
3. Sin migración, sin cambio de contrato, sin tocar `src/`.

Prototipo: ninguno
Necesidad: https://trello.com/c/Xz3nDjlk
Evidencia: ninguna (no hay UI ni API: el cambio vive sólo en `tests/`).

## 2. Diseño

### 2.1 Lo que dice el código hoy (grep en `e3b542d24`, manda sobre la lista de la tarjeta)

`grep -rn "TenantDeletionWorker\|TenantDeletion.Request\|TenantDeletionTestSupport" tests --include=*.cs` da **más copias que las
que lista la tarjeta**. Son de dos clases: quitar el worker del host (`RemoveTenantDeletionWorker`) y pedir la eliminación por el
agregado (`RequestTenantDeletionAsync`).

| # | Archivo (`tests/Modules/…`) | Líneas | Qué copia | En la tarjeta |
| - | --- | --- | --- | --- |
| C1 | `Support/…/SupportApiHarness.cs` | 386-410 | las dos, como métodos públicos; la de quitar **no** exige que haya uno | sí |
| C2 | `Support/…/SupportTenantDataPurgerTests.cs` (`SupportTenantDeletionHost`) | 252-265 | quitar el worker, en línea, con `Assert.Single` | **no** |
| C3 | `Notifications/…/InAppTestSupport.cs` | 28-48 | las dos, como métodos públicos; la de quitar no exige uno | sí |
| C4 | `Geography/…/GeographyApiHarness.cs` | 85-96 | pedir la eliminación | sí |
| C5 | `Geography/…/GeographyApiHarness.cs` (`QepApiFactory.ConfigureWebHost`) | 127-139 | quitar el worker, por nombre, en el mismo bucle que `ShopifyCityCorrectionWorker` y `CitySynonymEventsWorker`; no exige uno | **no** (la tarjeta dice «sólo la de pedir») |
| C6 | `Shopify/…/ShopifyTenantDeletionIntakeTests.cs` | 104-116 y 124-131 | las dos, privadas (`StartAsync`, `RequestDeletionAsync`) | sí |
| C7 | `Messaging/…/TenantDeletionIntakeTests.cs` | 323-336 y 412-426 | las dos, privadas; la de pedir con `bool completed = false` | sí |
| C8 | `Messaging/…/TenantDeletionMessagingApiTests.cs` | 179-183 | quitar el worker: `services.Remove(services.Single(d => d.ImplementationType == typeof(TenantDeletionWorker)))` | **no** |
| C9 | `Automations/…/AutomationsTenantDeletionIntakeTests.cs` | 80-87 | pedir la eliminación, privada | sí |
| C10 | `Wms/…/WmsTenantDataPurgerTests.cs` | 297-303 | pedir la eliminación, privada, con slug `wms-api-tests` | sí |
| C11 | `Wms/…/InventoryEventsConsumerTests.cs` | 303-308 | pedir la eliminación, en línea en la prueba, slug `wms-api-tests` | sí |
| C12 | `Quotations/…/WmsOrderPackedConsumerTests.cs` | 203-208 | pedir la eliminación, en línea, slug `quotations-api-tests` | sí |
| C13 | `Quotations/…/QuotationExpirationApiTests.cs` | 199-215 | pedir la eliminación (`RequestDeletionOfTenantOfAsync`, que antes busca el tenant de la cotización), slug `quotations-api-tests` | sí |
| C14 | `Quotations/…/QuotationsSupportEventsConsumerTests.cs` | 354-359 | pedir la eliminación, en línea, slug `quotations-api-tests` | sí |
| C15 | `Purchases/…/Linked/TenantDeletionLinkedApiTests.cs` | 131-136 | quitar el worker por `typeof` + `Single` | **no** (módulo no listado) |
| C16 | `Tenancy/…/TenantDeletionApiTests.cs` (`Host`) | 1122-1137 | quitar el worker por `typeof` + `Single` | **no** (módulo no listado) |
| C17 | `Tenancy/…/TenantDeletionPersistenceTests.cs` (`TheRoleSeedSourceSkipsATenantBeingDeleted`) | 208-211 | quitar el worker por `typeof` + `Single` | **no** (módulo no listado) |

**Lo que el grep encuentra y no es copia** (se queda, con el motivo):

- `Support/…/SupportTenantDataPurgerTests.cs:106-112` (`TheSupportPurgerRunsBeforeTheCompaniesOne`): arma la eliminación y, en el
  **mismo scope**, se la pasa a `TenantDeletionProcessor.ProcessAsync(deletion, Ct)` y afirma `deletion.Status`. Necesita la
  instancia del agregado seguida por el `DbContext` de ese scope; el ayudante abre y cierra su propio scope y no devuelve nada.
  Devolverla sería entregar una entidad de un `DbContext` ya dispuesto (el procesador de otro scope no la ve como seguida).
  **Se queda en línea**, con un comentario de una línea que diga por qué (criterio 1, «queda escrito por qué uno no puede»).
- `Tenancy/…/TenantDeletionPersistenceTests.cs:26` y `:318-319` (`Deletion(tenantId)`), `Tenancy/…UnitTests/TenantDeletionTests.cs:14` y
  `OperatorTestDoubles.cs:234`: el agregado es **el sujeto** de la prueba (se afirman sus valores persistidos o se reclama de la cola);
  los `*.UnitTests` además no enlazan `tests/Shared/TenantDeletionTestSupport.cs`.
- `TenantDeletionApiTests.cs:1119`, `TenantDeletionLinkedApiTests.cs:163`, `TenantDeletionMessagingApiTests.cs:327`: crean el worker
  con `ActivatorUtilities` para drenarlo a mano. Es usar el worker, no copiar el ayudante.
- `tests/ArchitectureTests/…/MultiReplicaInventory.cs:131`: inventario de workers, no prueba de eliminación.

### 2.2 La forma del ayudante: un parámetro opcional `completed`, sin slug ni nombre

`tests/Shared/TenantDeletionTestSupport.cs` queda así (sólo cambia `RequestTenantDeletionAsync`; `RemoveTenantDeletionWorker` no se
toca):

```csharp
/// La eliminación de la empresa pedida (Running) por el agregado y la unidad de trabajo de Tenancy del host, no por INSERT; con
/// completed, ya terminada (Completed), como la deja el procesador.
public static async Task RequestTenantDeletionAsync(IServiceProvider services, Guid tenantId, bool completed = false)
{
    await using var scope = services.CreateAsyncScope();
    var deletion = TenantDeletion.Request(
        new TenantId(tenantId), "empresa-eliminada", "Empresa eliminada", null, Guid.CreateVersion7(), DateTimeOffset.UtcNow);
    if (completed)
    {
        deletion.Complete(DateTimeOffset.UtcNow, new Dictionary<string, int>());
    }

    scope.ServiceProvider.GetRequiredService<ITenantDeletionRepository>().Add(deletion);
    await scope.ServiceProvider.GetRequiredService<ITenancyUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
}
```

- **`completed`, sí.** Messaging lo necesita en `AWebhookAfterTheDeletionCompletedCreatesNoRow` (la guarda pregunta por la
  solicitud en `Running`, `Failed` o `Completed`, `.claude/rules/tenancy-y-servicios.md`). Opcional con `false` por defecto: las
  llamadas de Projects (`TimerRunningLongWorkerTests.cs:159`) compilan y se comportan igual. La forma copia la de Messaging
  (`TenantDeletionIntakeTests.cs:414-425`), que es la única que ya existe.
- **Slug y nombre, no.** Wms (`"wms-api-tests"`, `"Wms API Tests"`) y Quotations (`"quotations-api-tests"`, `"Quotations API Tests"`)
  pasan a `"empresa-eliminada"`, `"Empresa eliminada"`. Evidencia de que no cambia comportamiento: (a) el único índice de
  `tenancy.tenant_deletions` que restringe es `IX_tenant_deletions_tenant_id_open`, único por `tenant_id`
  (`src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenancyDbContext.cs:431-434`), así que el slug no choca aunque dos
  empresas del host compartido lo repitan; (b) la guarda lee por `tenantId` (`ITenantDeletionState.IsDeletionRequestedAsync`); (c) el
  slug sólo se lee al cerrar o reintentar, para la auditoría (`TenantDeletionCompletion.cs:60`, `RetryTenantDeletion.cs:38`), y
  ninguna prueba de esos módulos afirma `slug:` (grep de `slug:|wms-api-tests|quotations-api-tests` en `tests/Modules/{Wms,Quotations}`
  sólo da la siembra del tenant y las propias copias). Projects y Support ya usan `"empresa-eliminada"` para tenants que se llaman
  distinto.

### 2.3 Dónde va cada llamada

Todas las llamadas usan el nombre calificado `TenantDeletionTestSupport.<Método>` con `using Qep.Testing;`, como
`TimerRunningLongWorkerTests` (Projects), y reciben `factory.Services` (o `host.Services`), nunca la fábrica: cada módulo tiene su
`QepApiFactory`.

- **Support (C1, C2).** Se borran `SupportApiHarness.RemoveTenantDeletionWorker` y `SupportApiHarness.RequestTenantDeletionAsync`.
  `OpenOwnHostAsync` (`SupportApiHarness.cs:371-384`) llama `TenantDeletionTestSupport.RemoveTenantDeletionWorker(services)` en el
  lugar de la de hoy. Las cinco llamadas a pedir la eliminación (`SupportSurveyApiTests.cs:115`, `UnassignedAlertWorkerTests.cs:78`,
  `SupportProjectQuotationEventsConsumerTests.cs:270`, `SupportThreadFollowerTests.cs:65`, `SupportAutoCloseApiTests.cs:92`) pasan a
  `TenantDeletionTestSupport.RequestTenantDeletionAsync(<factory>.Services, <tenant>)`. `SupportTenantDeletionHost.ConfigureServices`
  queda en una línea: `TenantDeletionTestSupport.RemoveTenantDeletionWorker(services)`.
  - **Sobre el «ojo» de la tarjeta.** Lo que llama al ayudante es `OpenOwnHostAsync`, no `OpenAsync` (que no toca workers), y lo
    llama **una vez por colección de servicios**: antes del `configureServices` del que llama, y ningún `configureServices` que se le
    pasa vuelve a quitar el worker (grep de `RemoveTenantDeletionWorker` en `tests/Modules/Support`: sólo el arnés). Un
    `WithWebHostBuilder` (`SupportTicketRepliesApiTests.cs:1006`) arma una colección nueva y vuelve a correr la configuración del
    padre una vez. El worker se registra sin condición (`TenancyInfrastructureExtensions.cs:42`). `Assert.Single` se cumple; lo que
    sí lo rompería es que alguien sume una segunda llamada en un `configureServices` de `OpenOwnHostAsync` (ver §7).
  - `SupportPublicHost` no quita el worker; sólo su derivada `SupportTenantDeletionHost`, así que tampoco hay doble llamada ahí.
- **Notifications (C3).** Se borran `InAppTestSupport.RemoveTenantDeletionWorker` y `InAppTestSupport.RequestTenantDeletionAsync`.
  Llamadas a quitar: `InAppTestSupport.cs:25` (`NewFactory`), `ConversationPushTests.cs:430`, `InAppExportsTests.cs:109` y `:147`,
  `DeliveryWorkersCharacterizationTests.cs:229` (hoy pasa el grupo de método `InAppTestSupport.RemoveTenantDeletionWorker`; pasa a
  `TenantDeletionTestSupport.RemoveTenantDeletionWorker`). Llamadas a pedir: `ConversationPushTests.cs:62`,
  `InAppConversationsTests.cs:99`, `DeliveryWorkersCharacterizationTests.cs:233`. `NotificationsApiFactory` corre el
  `configureServices` del que llama **antes** de quitar sus workers de correo (`NotificationsDeliveryHarness.cs:304-325`), y ésos no
  incluyen el de eliminación: el worker está cuando el ayudante lo busca.
- **Geography (C4, C5).** Se borra `GeographyApiHarness.RequestTenantDeletionAsync`; `ForeignCityReporterTests.cs:50` y
  `UnresolvedCityReporterTests.cs:76` llaman al compartido con `factory.Services`. En `QepApiFactory.ConfigureWebHost`, el
  `ConfigureTestServices` llama primero `TenantDeletionTestSupport.RemoveTenantDeletionWorker(services)` y el bucle por nombre
  queda sólo con `"ShopifyCityCorrectionWorker" or "CitySynonymEventsWorker"`; el comentario de encima se ajusta (el de eliminación
  ya no se quita en el bucle).
- **Shopify (C6).** `StartAsync()` pasa a `Flow.StartAsync(TenantDeletionTestSupport.RemoveTenantDeletionWorker)`. Se borra
  `RequestDeletionAsync`; sus cuatro llamadas (líneas 29, 47, 60, 86) pasan a
  `TenantDeletionTestSupport.RequestTenantDeletionAsync(flow.Factory.Services, …)`.
- **Messaging (C7, C8).** En `TenantDeletionIntakeTests.ArrangeAsync`, el bucle del `ConfigureTestServices` pasa a
  `TenantDeletionTestSupport.RemoveTenantDeletionWorker(services)`. Se borra `RequestDeletionAsync`; las nueve llamadas pasan a
  `TenantDeletionTestSupport.RequestTenantDeletionAsync(f.Host.Services, f.TenantId)` y la de la línea 125 con `completed: true`. En
  `TenantDeletionMessagingApiTests.Arrange` (línea 182), el `configure` pasa a `TenantDeletionTestSupport.RemoveTenantDeletionWorker`.
- **Automations (C9).** Se borra `RequestDeletionAsync`; la llamada de la línea 57 pasa al compartido con `factory.Services`.
  **No** se agrega `RemoveTenantDeletionWorker`: el host del pool no registra `IHostedService` y `Assert.Single` fallaría.
- **Wms (C10, C11).** Se borra `WmsTenantDataPurgerTests.RequestDeletionAsync`; sus seis llamadas (67, 97, 158, 181, 231, 269)
  pasan al compartido con `factory.Services`. En `InventoryEventsConsumerTests.AnInventoryEventOfATenantBeingDeletedPostsNothing`, el
  bloque `await using (var scope …) { … }` de 303-308 pasa a una llamada al compartido. **No** se agrega `RemoveTenantDeletionWorker`:
  sería cambio de comportamiento (ver §2.5).
- **Quotations (C12-C14).** Los dos bloques en línea pasan a una llamada al compartido con `factory.Services` /
  `setup.Factory.Services`. `RequestDeletionOfTenantOfAsync` conserva su consulta del tenant de la cotización (eso es de la prueba)
  y la parte de pedir la eliminación pasa a una llamada al compartido con `factory.Services`. Tampoco se agrega
  `RemoveTenantDeletionWorker` (hosts del pool, sin `IHostedService`).
- **Purchases (C15) y Tenancy (C16, C17).** El `services => services.Remove(services.Single(… typeof(TenantDeletionWorker)))` pasa
  a `TenantDeletionTestSupport.RemoveTenantDeletionWorker` (grupo de método o llamada dentro de la lambda). Mismo efecto: hoy
  `Single` sobre el tipo de implementación ya falla si no hay exactamente uno, y `AddHostedService<TenantDeletionWorker>()` sólo deja
  ese descriptor. El `using Modules.Tenancy.Infrastructure` se queda (lo usa el `DrainAsync` con `ActivatorUtilities`).

`tests/Directory.Build.props` no cambia: el `ItemGroup` de los `*.IntegrationTests` ya enlaza `Shared/TenantDeletionTestSupport.cs`
en todos (Purchases y Tenancy incluidos), y ya compila en todos desde la 590.

### 2.4 Alcance y costo del gate

Once proyectos de integración: Support, Notifications, Geography, Shopify, Messaging, Automations, Wms, Quotations, **Purchases** y
**Tenancy** (los dos que la tarjeta no lista: el grep manda) y **Projects** (cambia la firma del ayudante que usa). Es más que los
ocho de la tarjeta; el costo extra es el de las clases de Purchases y Tenancy en el gate.

### 2.5 Fuera de alcance (visto al leer, no se toca)

- Los hosts de Wms (`WmsApiHarness.OpenAsync`) **corren** `TenantDeletionWorker` (cada 10 s, `PollInterval`) mientras
  `WmsTenantDataPurgerTests` e `InventoryEventsConsumerTests` registran eliminaciones. Quitarlo cambiaría el comportamiento de esas
  pruebas, y el criterio 2 pide que no cambie. Va en el comentario de cierre como observación.

### 2.6 Alternativas descartadas

- *Camino corto: dejar las copias de los arneses (Support, Notifications) delegando en la compartida.* Dos nombres para lo mismo;
  la duplicación cambia de forma y no desaparece (mismo motivo que la 590 dio para Projects).
- *Camino corto: migrar sólo los ocho módulos de la tarjeta.* Deja cinco copias que el grep sí ve (C2, C5, C8, C15-C17) y el
  criterio 1 no se cumpliría en Support, Geography y Messaging.
- *Parámetros `slug` y `displayName` en el ayudante.* Nadie los lee (§2.2): serían parámetros sin efecto observable.
- *Un `TenantDeletionStatus status` en vez de `bool completed`.* `Failed` necesita `Fail` con su error y no lo pide nadie; un enum
  abre casos que ninguna prueba usa.
- *Un segundo método `RecordCompletedTenantDeletionAsync`.* Una llamada lo usa; el parámetro opcional ya existe con esa forma en
  Messaging y no rompe a Projects.
- *Devolver el `TenantDeletion` desde el ayudante para cubrir `TheSupportPurgerRunsBeforeTheCompaniesOne`.* Entregaría una entidad
  de un scope cerrado (§2.1); esa prueba se queda en línea con su comentario.
- *Un `using static Qep.Testing.TenantDeletionTestSupport` para no tocar las llamadas sin calificar.* En Support y Notifications ya
  hay `using static` de los arneses; si alguien vuelve a declarar un método con ese nombre en el arnés, la llamada cambia de dueño sin
  aviso. El nombre calificado es el de Projects.
- *Mantener `typeof(TenantDeletionWorker)` en Purchases y Tenancy* (detecta un renombre al compilar). El ayudante compartido lo
  detecta al arrancar (`Assert.Single`) y es una sola copia; dejar la variante por `typeof` es la duplicación que la tarjeta quita.

## 3. Código a imitar

| Qué | Dónde |
| --- | --- |
| Una llamada al ayudante compartido, calificada y con `factory.Services` | `tests/Modules/Projects/Modules.Projects.IntegrationTests/TimerRunningLongWorkerTests.cs:31` (grupo de método en `configureServices`) y `:159` (pedir la eliminación) |
| El parámetro `completed` y `deletion.Complete(…, new Dictionary<string, int>())` | `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/TenantDeletionIntakeTests.cs:412-425` |
| El ayudante compartido, su comentario y su `Assert.Single` | `tests/Shared/TenantDeletionTestSupport.cs` |
| Cómo se borró la copia del arnés en la 590 (y los `using` que quedan sin uso) | commit `75459e4b9` (`test(shared): one copy of the tenant-deletion helpers, used by Projects`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras — **TDD obligatorio** (RED antes que GREEN, con evidencia literal); en un refactor de pruebas el RED
  es el build roto al borrar la copia y la red es la corrida filtrada antes y después (§6).
- `CLAUDE.md` § Reglas duras — **No inventar** y **La autoridad es el código**: las líneas de §2.1 son del grep; si al tocar un
  archivo no coinciden, gana el código y se anota.
- `CLAUDE.md` § Reglas duras — **Commits**: conventional commits en inglés, terminados en `Session: <nombre>` (la línea la pasa quien
  lanza al implementador); sin `Co-Authored-By` (decisión del owner, 2026-12-19). Comprobar la rama con `git branch --show-current`
  antes de cada commit.
- `CLAUDE.md` § Reglas duras — sin tocar `src/`, sin migración (criterio 3).
- `CLAUDE.md` § Verificación — el implementador corre build y la integración **filtrada por nombre**, nunca el gate; el gate
  (`.\scripts\test-feature.ps1`) lo corre una vez la sesión que cierra la rama. Dos corridas de integración a la vez, sólo con el
  visto bueno del owner.
- `CLAUDE.md` § Ejecución de planes: por bloques — tres bloques, un implementador por bloque, una revisión por bloque, cada tarea su
  commit.
- `CLAUDE.md` § Gotchas generales — editar los `.cs` con la herramienta de edición, nunca con `Set-Content`/`Out-File` (BOM y
  mojibake en las tildes de los comentarios); revisar `git diff --cached` antes de commitear. `dotnet build | tail` esconde el exit
  code. `Api.exe` (o `Api.dll` desde el debugger) corriendo traba las pruebas que referencian `src/Api`: todas las de este cambio.
- `CLAUDE.md` § Gotchas generales — un subagente en un worktree arranca con el cwd en el checkout principal: rutas absolutas del
  worktree y `git status --short` también en el checkout principal tras cada tarea.
- `CLAUDE.md` § Cómo se escriben los mensajes — los comentarios que se toquen, en español tuteando.
- `.claude/rules/pruebas-y-entorno-local.md` — migrar pruebas existentes no se mezcla con un cambio funcional (esta rama es sólo
  eso); los hosts del pool arrancan **sin workers** (por eso Automations y Quotations no llaman `RemoveTenantDeletionWorker`);
  `$env:Seed__Enabled = "false"` y el `DOCKER_HOST` del motor (Kiri en Windows: `-e DOCKER_HOST=npipe://./pipe/kiri`; Docker
  Desktop en el Mac); repetir por nombre lo que quede rojo antes de culpar al código.
- `.claude/rules/tenancy-y-servicios.md` § La guarda de eliminación — la guarda pregunta por la solicitud (`Running`, `Failed` o
  `Completed`) y las pruebas la piden por el agregado `TenantDeletion`, no por `INSERT`: el ayudante conserva eso.

## 5. Archivos

Todos bajo el worktree `/Users/andresjaramillo/datos/repositories/qep/qep-backend-worktrees/tenant-deletion-support-593`. Ninguno de
`src/`, ninguna migración, ni `tests/Directory.Build.props`, ni `docs/estado.md` (lo actualiza la sesión que mergea, en `develop`).

| Archivo | Responsabilidad del cambio |
| --- | --- |
| `tests/Shared/TenantDeletionTestSupport.cs` | Modificar: `RequestTenantDeletionAsync(IServiceProvider, Guid, bool completed = false)` y su comentario (§2.2). |
| `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/TenantDeletionIntakeTests.cs` | Modificar: `ArrangeAsync` llama al compartido para quitar el worker; borrar `RequestDeletionAsync` y sus `using` sin uso; nueve llamadas al compartido (una con `completed: true`). |
| `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/TenantDeletionMessagingApiTests.cs` | Modificar: `Arrange` pasa `TenantDeletionTestSupport.RemoveTenantDeletionWorker`. |
| `tests/Modules/Shopify/Modules.Shopify.IntegrationTests/ShopifyTenantDeletionIntakeTests.cs` | Modificar: `StartAsync` con el compartido; borrar `RequestDeletionAsync` y `using` sin uso; cuatro llamadas. |
| `tests/Modules/Automations/Modules.Automations.IntegrationTests/AutomationsTenantDeletionIntakeTests.cs` | Modificar: borrar `RequestDeletionAsync` y `using` sin uso; una llamada. |
| `tests/Modules/Support/Modules.Support.IntegrationTests/SupportApiHarness.cs` | Modificar: borrar las dos copias; `OpenOwnHostAsync` llama al compartido. |
| `tests/Modules/Support/Modules.Support.IntegrationTests/SupportSurveyApiTests.cs`, `UnassignedAlertWorkerTests.cs`, `SupportProjectQuotationEventsConsumerTests.cs`, `SupportThreadFollowerTests.cs`, `SupportAutoCloseApiTests.cs` | Modificar: la llamada a pedir la eliminación pasa al compartido (`using Qep.Testing;` donde falte). |
| `tests/Modules/Support/Modules.Support.IntegrationTests/SupportTenantDataPurgerTests.cs` | Modificar: `SupportTenantDeletionHost.ConfigureServices` llama al compartido; comentario de una línea en `TheSupportPurgerRunsBeforeTheCompaniesOne` que diga por qué arma el agregado en línea. |
| `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/InAppTestSupport.cs` | Modificar: borrar las dos copias y `using` sin uso; `NewFactory` llama al compartido. |
| `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/ConversationPushTests.cs`, `InAppExportsTests.cs`, `InAppConversationsTests.cs`, `DeliveryWorkersCharacterizationTests.cs` | Modificar: las llamadas de §2.3 pasan al compartido (`using Qep.Testing;`). |
| `tests/Modules/Geography/Modules.Geography.IntegrationTests/GeographyApiHarness.cs` | Modificar: borrar `RequestTenantDeletionAsync`; el `ConfigureTestServices` quita el de eliminación con el compartido y el bucle queda con los otros dos; ajustar su comentario. |
| `tests/Modules/Geography/Modules.Geography.IntegrationTests/ForeignCityReporterTests.cs`, `UnresolvedCityReporterTests.cs` | Modificar: la llamada pasa al compartido (`using Qep.Testing;`). |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/WmsTenantDataPurgerTests.cs` | Modificar: borrar `RequestDeletionAsync` y `using` sin uso; seis llamadas. |
| `tests/Modules/Wms/Modules.Wms.IntegrationTests/InventoryEventsConsumerTests.cs` | Modificar: el bloque en línea pasa a una llamada (`using Qep.Testing;`; quitar `using Modules.Tenancy.Application` si queda sin uso). |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/WmsOrderPackedConsumerTests.cs`, `QuotationsSupportEventsConsumerTests.cs`, `QuotationExpirationApiTests.cs` | Modificar: el bloque en línea (o la mitad de `RequestDeletionOfTenantOfAsync`) pasa a una llamada (`using Qep.Testing;`; `using` de Tenancy sin uso fuera). |
| `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/TenantDeletionLinkedApiTests.cs` | Modificar: `Host` con el compartido (`using Qep.Testing;`). |
| `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantDeletionApiTests.cs`, `TenantDeletionPersistenceTests.cs` | Modificar: `Host` y `TheRoleSeedSourceSkipsATenantBeingDeleted` con el compartido (`using Qep.Testing;` donde falte). |
| `docs/superpowers/specs/2026-12-21-tenant-deletion-test-support-593-design.md` | Este spec. Se corrige si el código manda otra cosa. |

## 6. Pasos

Comandos en PowerShell desde el worktree, con `$env:Seed__Enabled = "false"` y, según el motor, el `DOCKER_HOST` de
`.claude/rules/pruebas-y-entorno-local.md`. Ningún paso corre `.\scripts\test-feature.ps1`. Cada paso sigue el mismo ciclo:

1. **Red antes:** corre el filtro del paso sobre el código sin tocar y guarda el conteo literal («Passed: N, Failed: 0»). Si algo ya
   está rojo antes, se para y se reporta: no es de esta rama.
2. **RED:** borra la copia (método o bloque) **sin** cambiar las llamadas y corre `dotnet build` del proyecto: copia literal de los
   `CS0103`/`CS0117` (nombre que ya no existe). Para las copias en línea dentro de una lambda o una prueba (C2, C5, C8, C11, C12,
   C14-C17) no hay RED de compilación posible: el RED es la red del punto 1 y se dice así en el reporte.
3. **GREEN:** las llamadas pasan al compartido; build sin errores y el mismo filtro con el mismo conteo, todo verde.
4. Commit (`test(<módulo>): …`), `git branch --show-current` antes, `git status --short` en el worktree y en el checkout principal
   después.

Los filtros usan `FullyQualifiedName~<Clase>` o `~<Clase>.<Prueba>`; son las pruebas de eliminación de cada módulo más una prueba
por cada camino de arranque cuyo quitar-worker cambia (en Support, Notifications y Geography el ayudante pasa de tolerante a exigir
uno: hay que ver arrancar el host).

### Bloque A — el ayudante y los que piden la eliminación en línea (Messaging, Shopify, Automations)

**Paso A1 — `completed` en el ayudante y Messaging migrado (criterios 1 y 2).**

- *Red antes:* `dotnet test tests/Modules/Messaging/Modules.Messaging.IntegrationTests --filter
  "FullyQualifiedName~Modules.Messaging.IntegrationTests.TenantDeletionIntakeTests|FullyQualifiedName~Modules.Messaging.IntegrationTests.TenantDeletionMessagingApiTests"`
  (13 pruebas: un entrante, un cambio, una campaña, un programado, una copia de medio o un pedido de historial de una empresa en
  eliminación no escribe filas, también con la eliminación `Completed`; la eliminación por el operador borra la empresa con sus
  archivos aunque Meta se niegue). Y Projects:
  `dotnet test tests/Modules/Projects/Modules.Projects.IntegrationTests --filter "FullyQualifiedName~TimerRunningLongWorkerTests"`.
- *RED:* en `TenantDeletionIntakeTests` borra `RequestDeletionAsync` y cambia la llamada de la línea 125 a
  `TenantDeletionTestSupport.RequestTenantDeletionAsync(f.Host.Services, f.TenantId, completed: true)` (las otras ocho igual, sin
  `completed`). El build falla con `CS1739` (`no parameter named 'completed'`): copia literal.
- *GREEN:* agrega `bool completed = false` al ayudante (§2.2) y actualiza su comentario; `ArrangeAsync` y
  `TenantDeletionMessagingApiTests.Arrange` llaman a `TenantDeletionTestSupport.RemoveTenantDeletionWorker`. Los dos filtros de
  arriba, verdes con el mismo conteo (Projects prueba que el parámetro opcional no lo rompe).
- *Commit:* `test(messaging): use the shared tenant-deletion helpers, with a completed deletion`.

**Paso A2 — Shopify (criterios 1 y 2).**

- *Red antes:* `dotnet test tests/Modules/Shopify/Modules.Shopify.IntegrationTests --filter
  "FullyQualifiedName~Modules.Shopify.IntegrationTests.ShopifyTenantDeletionIntakeTests"` (4 pruebas: el webhook de pedido no crea
  espejo, la conexión deja de ser operativa, un sinónimo no crea trabajo de corrección y un cambio de envío no encola push, todo
  para la empresa en eliminación).
- *RED:* borra `RequestDeletionAsync`: `CS0103` en las líneas 29, 47, 60 y 86.
- *GREEN:* llamadas al compartido y `StartAsync` con `Flow.StartAsync(TenantDeletionTestSupport.RemoveTenantDeletionWorker)`;
  `using` sin uso fuera. Filtro verde.
- *Commit:* `test(shopify): use the shared tenant-deletion helpers`.

**Paso A3 — Automations (criterios 1 y 2).**

- *Red antes:* `dotnet test tests/Modules/Automations/Modules.Automations.IntegrationTests --filter
  "FullyQualifiedName~Modules.Automations.IntegrationTests.AutomationsTenantDeletionIntakeTests"` (1 prueba,
  `AnInboundQueuedBeforeTheDeletionRunsNoBot`: un entrante encolado antes de la eliminación no arranca el bot ni deja corridas,
  unidades ni mensajes).
- *RED:* borra `RequestDeletionAsync`: `CS0103` en la línea 57.
- *GREEN:* la llamada al compartido con `factory.Services`; sin `RemoveTenantDeletionWorker` (host del pool). Filtro verde.
- *Commit:* `test(automations): use the shared tenant-deletion helper`.

### Bloque B — los arneses (Support, Notifications, Geography)

**Paso B1 — Support (criterios 1 y 2).**

- *Red antes:* `dotnet test tests/Modules/Support/Modules.Support.IntegrationTests --filter
  "FullyQualifiedName~SupportSurveyApiTests.ATenantBeingDeletedGetsNoSurvey|FullyQualifiedName~UnassignedAlertWorkerTests.ATenantBeingDeletedGetsNoAlert|FullyQualifiedName~SupportProjectQuotationEventsConsumerTests.AnEventOfATenantBeingDeletedIsProcessedWithoutEffect|FullyQualifiedName~SupportThreadFollowerTests.AnInboundOfATenantBeingDeletedIsNotLinked|FullyQualifiedName~SupportAutoCloseApiTests.ATicketOfATenantBeingDeletedIsNotClosed|FullyQualifiedName~Modules.Support.IntegrationTests.SupportTenantDataPurgerTests"`
  (la encuesta, el aviso de sin asignar, el consumidor de cotizaciones, el seguimiento del hilo y el cierre automático no tocan a la
  empresa en eliminación; el purgador de Soporte la deja sin filas y corre antes que el de Companies). Las cinco primeras arrancan
  por `OpenOwnHostAsync` (directo o por `SupportHostWithoutWorkers`), que es el camino que pasa a exigir un worker.
- *RED:* borra `SupportApiHarness.RemoveTenantDeletionWorker` y `RequestTenantDeletionAsync`: `CS0103` en `SupportApiHarness.cs:380`
  y en las cinco llamadas.
- *GREEN:* `OpenOwnHostAsync` y las cinco llamadas al compartido; `SupportTenantDeletionHost.ConfigureServices` en una línea; el
  comentario en `TheSupportPurgerRunsBeforeTheCompaniesOne` (§2.1). Filtro verde con el mismo conteo.
- *Commit:* `test(support): use the shared tenant-deletion helpers`.

**Paso B2 — Notifications (criterios 1 y 2).**

- *Red antes:* `dotnet test tests/Modules/Notifications/Modules.Notifications.IntegrationTests --filter
  "FullyQualifiedName~ConversationPushTests.AnInboundOfATenantBeingDeletedPushesNothing|FullyQualifiedName~InAppConversationsTests.AnEventOfATenantBeingDeletedCreatesNoNotification|FullyQualifiedName~DeliveryWorkersCharacterizationTests.AnEventOfATenantBeingDeletedSendsNoEmailAndRecordsNothing|FullyQualifiedName~InAppExportsTests.ACustomerExportReadyStoresTheAppLinkAndTheFileId|FullyQualifiedName~InAppExportsTests.AQuotationsExportReadyStoresTheAppLinkAndTheFileId"`
  (el push, la campana y el correo no salen para la empresa en eliminación; las dos de exportación arrancan por los dos
  `configureServices` de `InAppExportsTests` que quitan el worker; `InAppConversationsTests` arranca por `NewFactory`).
- *RED:* borra las dos copias de `InAppTestSupport`: `CS0103`/`CS0117` en las ocho llamadas de §2.3.
- *GREEN:* las ocho llamadas al compartido; `using` sin uso fuera de `InAppTestSupport`. Filtro verde.
- *Commit:* `test(notifications): use the shared tenant-deletion helpers`.

**Paso B3 — Geography (criterios 1 y 2).**

- *Red antes:* `dotnet test tests/Modules/Geography/Modules.Geography.IntegrationTests --filter
  "FullyQualifiedName~ForeignCityReporterTests.ATenantBeingDeletedReportsNoOccurrence|FullyQualifiedName~UnresolvedCityReporterTests.ATenantBeingDeletedReportsNoOccurrence|FullyQualifiedName~Modules.Geography.IntegrationTests.CityOperatorApiTests"`
  (los dos reporteros no anotan ocurrencias de la empresa en eliminación; `CityOperatorApiTests` deriva el host con
  `WithWebHostBuilder`, el caso que volvería a correr el quitar-worker).
- *RED:* borra `GeographyApiHarness.RequestTenantDeletionAsync`: `CS0103` en `ForeignCityReporterTests.cs:50` y
  `UnresolvedCityReporterTests.cs:76`.
- *GREEN:* las dos llamadas al compartido; el `ConfigureTestServices` de `QepApiFactory` llama
  `TenantDeletionTestSupport.RemoveTenantDeletionWorker(services)` y el bucle por nombre queda con los otros dos workers; comentario
  ajustado. Filtro verde.
- *Commit:* `test(geography): use the shared tenant-deletion helpers`.

### Bloque C — Wms, Quotations, Purchases y Tenancy, y el cierre del criterio 1

**Paso C1 — Wms (criterios 1 y 2).**

- *Red antes:* `dotnet test tests/Modules/Wms/Modules.Wms.IntegrationTests --filter
  "FullyQualifiedName~Modules.Wms.IntegrationTests.WmsTenantDataPurgerTests|FullyQualifiedName~InventoryEventsConsumerTests.AnInventoryEventOfATenantBeingDeletedPostsNothing"`
  (8 pruebas: el purgador deja sin filas de la bodega a la empresa y no toca a la otra, por lotes, con el ledger inmutable de nuevo
  después, y rechaza una empresa sin eliminación pedida; un evento de inventario de la empresa en eliminación no escribe nada).
- *RED:* borra `WmsTenantDataPurgerTests.RequestDeletionAsync`: `CS0103` en las seis llamadas.
- *GREEN:* las seis llamadas y el bloque de `InventoryEventsConsumerTests` al compartido con `factory.Services`. Filtro verde. En
  particular `ThePurgeRefusesATenantWithoutADeletionRequest` sigue en verde: prueba que el slug nuevo no cambia nada.
- *Commit:* `test(wms): use the shared tenant-deletion helper`.

**Paso C2 — Quotations (criterios 1 y 2).**

- *Red antes:* `dotnet test tests/Modules/Quotations/Modules.Quotations.IntegrationTests --filter
  "FullyQualifiedName~WmsOrderPackedConsumerTests.APackedEventOfATenantBeingDeletedIsProcessedWithoutEffect|FullyQualifiedName~QuotationsSupportEventsConsumerTests.AnEventOfATenantBeingDeletedIsProcessedWithoutEffect|FullyQualifiedName~QuotationExpirationApiTests.SweepSkipsTheQuotationsOfATenantBeingDeleted"`
  (3 pruebas: el evento de empacado y el de Soporte se marcan procesados sin efecto, y el barrido de vencimiento salta las
  cotizaciones de la empresa en eliminación).
- *RED:* no hay RED de compilación en las dos en línea; en `RequestDeletionOfTenantOfAsync`, quitar el `Add` + `SaveChangesAsync`
  deja el filtro de `SweepSkipsTheQuotationsOfATenantBeingDeleted` **rojo** (la cotización de la empresa vence): copia literal del
  fallo, y luego el GREEN.
- *GREEN:* las tres pasan al compartido; `RequestDeletionOfTenantOfAsync` conserva la consulta del tenant y llama al compartido.
  Filtro verde.
- *Commit:* `test(quotations): use the shared tenant-deletion helper`.

**Paso C3 — Purchases y Tenancy (criterios 1 y 2).**

- *Red antes:* `dotnet test tests/Modules/Purchases/Modules.Purchases.IntegrationTests --filter
  "FullyQualifiedName~Modules.Purchases.IntegrationTests.Linked.TenantDeletionLinkedApiTests"` (2 pruebas: borrar una de las dos
  empresas enlazadas deja los pedidos de la otra sin el enlace) y `dotnet test tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests
  --filter "FullyQualifiedName~TenantDeletionApiTests.RequestingTheDeletionLeavesItRunningAndRefusesASecondOne|FullyQualifiedName~TenantDeletionApiTests.TheDeletedTenantLeavesNoRowInTheCoveredTables|FullyQualifiedName~TenantDeletionApiTests.AFailureLeavesFailedAndTheRetryFinishes|FullyQualifiedName~TenantDeletionPersistenceTests.TheRoleSeedSourceSkipsATenantBeingDeleted"`
  (la solicitud queda `Running` y rechaza la segunda, la empresa borrada no deja filas, una falla queda `Failed` y el reintento
  termina, y la siembra de roles salta a la empresa en eliminación; las tres de `TenantDeletionApiTests` arrancan por `Host`, la
  última con `testServices` propios).
- *RED:* no hay RED de compilación (sustitución dentro de una lambda); se dice así.
- *GREEN:* `Host` de Purchases, `Host` de `TenantDeletionApiTests` y la lambda de `TheRoleSeedSourceSkipsATenantBeingDeleted` con
  `TenantDeletionTestSupport.RemoveTenantDeletionWorker`. Los dos filtros verdes.
- *Commit:* `test(purchases,tenancy): use the shared tenant-deletion helper`.

**Paso C4 — comprobación final del criterio 1 y del 3 (sin commit si no cambia nada).**

- `git grep -n -e '"TenantDeletionWorker"' -e 'typeof(TenantDeletionWorker)' -e 'TenantDeletion.Request(' -- tests` sólo da: el
  ayudante compartido, `MultiReplicaInventory.cs`, los `*.UnitTests` de Tenancy, `TenantDeletionPersistenceTests.cs:26` y `:319`, y
  `SupportTenantDataPurgerTests.cs` en `TheSupportPurgerRunsBeforeTheCompaniesOne` (las excepciones escritas de §2.1). Copia literal
  de la salida en el reporte.
- `git diff --stat develop...HEAD -- src` vacío y sin archivos en `Migrations/` (criterio 3).
- `dotnet build src/Api/Api.csproj` y el build de los once proyectos tocados, sin `CS****` (los `MSB3021`/`MSB3027` son bloqueo, no
  error).

## 7. Atajos prohibidos

- **Dejar un método del arnés que delegue en el compartido** (`SupportApiHarness.RemoveTenantDeletionWorker => TenantDeletionTestSupport…`)
  para no tocar las llamadas: dos nombres para lo mismo.
- **Ablandar `Assert.Single` del compartido** (o agregarle un `bool required`) porque un host no tiene el worker. Si un host no lo
  tiene (los del pool de Automations y Quotations), ahí no se llama: no se esconde un renombre.
- **Agregar `RemoveTenantDeletionWorker` donde hoy no se quita el worker** (Wms, Automations, Quotations): cambia el comportamiento,
  y en los hosts del pool falla.
- **Sumar una segunda llamada a `RemoveTenantDeletionWorker` en un `configureServices` que se le pasa a `OpenOwnHostAsync`** o a
  `NewFactory`: la colección ya no lo tiene y `Assert.Single` falla.
- **Parametrizar slug y nombre «por si acaso»**: nadie los lee (§2.2).
- **Devolver el agregado desde el ayudante** para absorber `TheSupportPurgerRunsBeforeTheCompaniesOne` (§2.1).
- **Cambiar una aserción o un dato de una prueba** para que pase: el refactor no toca lo que se afirma. Si una prueba se pone roja,
  se diagnostica (¿estaba roja antes? ¿el host arranca?), no se ajusta.
- **Mezclar en la rama otro cambio** (una prueba nueva, un arreglo del worker de Wms, normalizar finales de línea o BOM con
  `dotnet format` fuera de un commit `style:` propio): la regla de `pruebas-y-entorno-local.md` lo prohíbe.
- **Correr `.\scripts\test-feature.ps1` o los proyectos completos** desde el implementador, o dos corridas de integración a la vez.
- **Editar los `.cs` con `Set-Content`/`Out-File`** o un script que reescriba con BOM.

## 8. Lo que queda al criterio del implementador

- Si en una lambda escribe `TenantDeletionTestSupport.RemoveTenantDeletionWorker(services)` dentro del cuerpo o pasa el grupo de
  método cuando la lambda no hace nada más (Purchases, `TenantDeletionMessagingApiTests`, `DeliveryWorkersCharacterizationTests`).
- La redacción del comentario del ayudante (`completed`) y del comentario de una línea en `TheSupportPurgerRunsBeforeTheCompaniesOne`,
  en español y tuteando si se dirige al lector.
- Qué `using` quedan sin uso en cada archivo y se quitan (el compilador avisa con `IDE0005` si está prendido; si no, a ojo).
- El orden de los pasos dentro de un bloque, siempre que cada paso conserve su commit.
- Si los números de línea de §2.1 se corrieron, ubicar la copia por su contenido; si una copia no existe o hay otra, anotarlo en
  el reporte y corregir este spec en un commit `docs:`.
