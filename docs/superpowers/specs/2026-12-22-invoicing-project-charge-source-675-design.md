# Facturación electrónica: aceptar cobros de proyecto como origen de una factura

Tarjeta 675 (https://trello.com/c/W6oTry22), rebanada 19 de 21. Rama `feature/invoicing-project-charge-source-675`, desde `develop`
`0ec068d3d`. Esta tarjeta sólo enseña a leer y a guardar bien una factura de un cobro; ninguna ruta la crea todavía.

## 1. Qué y por qué

Hoy una factura electrónica siempre nace de un pedido (`invoicing.invoices.order_id` es `NOT NULL`). Los proyectos no tienen pedidos, así que
Facturación tiene que aceptar también un cobro. Va aparte y se despliega antes que la rebanada 21 porque un servidor viejo no sabría leer una
factura sin pedido.

Criterios de aceptación (copiados de la tarjeta):

1. **CA-1.** Las pruebas actuales de facturas y tandas siguen en verde y una factura de pedido se ve igual.
2. **CA-2.** La migración sólo agrega: ninguna factura existente cambia ni se borra.
3. **CA-3.** Las listas, los procesos y los avisos de facturas no fallan con una factura sin pedido (prueba con una sembrada).
4. **CA-4.** Dos facturas vivas para el mismo cobro no caben en la base.

Contrato aprobado por el owner (2026-12-22): sin rutas nuevas y sin cambios en las que ya existen. No cambian las facturas y tandas de pedidos,
sus candados ni sus errores `invoicing.invoice.*`. Arquitectura aprobada (P24): una factura nace de un pedido o de un cobro de proyecto, nunca
de los dos ni de ninguno, y la base lo garantiza; va en dos despliegues.

Fuera: emitir desde un cobro (21), su vista previa (20) y todo código de Projects.

Prototipo: ninguno
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

`Evidencia` es `ninguna` porque no se crea ni cambia un endpoint y nada se ve en pantalla.

### Lo verificado en el código

| Dónde se usa el pedido de una factura | Qué pasa con una factura de cobro |
| --- | --- |
| `Invoice.OrderId` es `Guid` | EF falla al leer un `NULL`: es la causa de los dos despliegues. |
| `AssignmentWriter.EnsureNoOpenInvoicesAsync` lee **por conexión** y agrupa por pedido | Es el único aviso que hoy recibiría una: el 409 `invoicing.assignment.open_invoices`. |
| `IntegrationsConnectionInvoiceUsage` (SQL crudo) filtra por `connection_id` y `status` | Ya la cuenta, y es lo correcto: es un documento legal. |
| `InvoicingOpenInvoiceCheck` (SQL crudo) y `ListByOrderAsync` filtran por un pedido concreto | `order_id = <id>` nunca coincide con `NULL`: no la ven. |
| `ListFreightAsync` y `InvoiceBatchViews.FreightsAsync` usan una lista de pedidos | Hay que descartar las que no tienen pedido. |
| `InvoiceBatchWorker` e `InvoicingBatchItemInvoker` van por el pedido del ítem | No la ven. Un ítem de tanda sigue siendo siempre de un pedido. |
| `InvoicingTenantDataPurger` borra por `tenant_id` | La borra con la empresa, como a las demás. |
| Notifications, Reporting y `QueueMetricsSource` | No leen `invoicing.invoices`; no existe una notificación de facturas. |

## 2. Diseño

**Términos (copiados de la tarjeta):**

- **Facturación electrónica** (`Invoicing`): emisión y seguimiento de las facturas legales de pedidos y de **Cobros** de proyectos. cambia: ya no
  es sólo de pedidos.

**Dominio (`Modules.Invoicing.Domain`).**

- `Invoice.OrderId` pasa a `Guid?` y nace `Invoice.ProjectChargeId` (`Guid?`, nuevo). Exactamente uno tiene valor. Es una referencia blanda: sin FK
  y sin referencia a Projects, como ya son el pedido y la conexión.
- `InvoiceKind` suma `ProjectCharge` (nuevo, al final: se guarda por nombre). Se decide aquí y no en la 21 porque estos servidores tienen que saber
  leer el valor que la 21 escriba. Además toda regla que hoy mira `Kind: InvoiceKind.Order` (marcar el pedido, anulación, recuperación de una
  tanda) deja por fuera la factura de un cobro sin tocarla.
- `Invoice.PendingFor` conserva su firma, para pedido y flete, y rechaza `InvoiceKind.ProjectCharge`. Nace la fábrica
  `Invoice.PendingForProjectCharge`. Las dos comparten un método privado con lo común. La 21 será su primer llamador de producción; aquí la usan
  las pruebas de los lectores.
- `OrderVersion` y `OrderChanged` no cambian de nombre, de tipo ni de columna. En una factura de cobro `OrderVersion` guarda la versión **del
  cobro** (el contrato de la necesidad ya le da `version`). Se documenta en el `<summary>`.

**Infraestructura (`Modules.Invoicing.Infrastructure`).** Una migración, `AddProjectChargeToInvoices`:

- `order_id` pierde el `NOT NULL` y se agrega `project_charge_id uuid NULL`.
- `CHECK` `CK_invoices_source`: `(order_id IS NULL) <> (project_charge_id IS NULL)`.
- Índice único parcial `IX_invoices_tenant_project_charge` sobre `(tenant_id, project_charge_id)`, con filtro
  `project_charge_id IS NOT NULL AND status NOT IN ('Rejected', 'Failed', 'Annulled')`. Es la misma lista de «viva» de `Invoice.IsLive` y de
  `IX_invoices_tenant_order_kind`. No lleva `kind`: un cobro tiene una sola factura, sin flete aparte.
- `IX_invoices_tenant_order_kind` e `IX_invoices_tenant_order` no se tocan. Postgres trata los `NULL` como distintos, así que dos facturas de cobros
  distintos no chocan en el índice único de los pedidos, y las de pedidos siguen chocando igual.
- `InvoicingUnitOfWork.Translate` traduce el índice nuevo, por nombre, a 409 `invoicing.invoice.already_exists`, que ya existe. No hay códigos nuevos,
  así que `SiigoLegacyCodes` no cambia.

**Es aditiva y va sin corte.** Quitar un `NOT NULL`, agregar una columna anulable y un índice no rompe al código viejo: siempre escribe `order_id` y no
menciona la columna nueva, así que cumple el `CHECK`; y nadie escribe un `order_id` nulo hasta la 21. El `CHECK` y el índice se validan con todas las filas
actuales, que tienen pedido. El `Up` no trae `UPDATE`, `DELETE` ni `DROP` de una tabla o columna. Bloquea la tabla mientras la recorre; se acepta por
su tamaño (una fila por documento legal), y por eso no se usa `NOT VALID` ni `CONCURRENTLY`.

**El `Down` se frena si hay facturas de cobros.** El que genera EF llenaría `order_id` con `00000000-…`, es decir, falsearía un documento legal. Se
edita a mano: primero una guarda que aborta con el conteo, y el `AlterColumn` sin `defaultValue`.

**Handoff de despliegue.** Migración aditiva. La 675 tiene que estar en producción, sin ningún pod anterior vivo, antes de desplegar la 21. Después
de emitir la primera factura de un cobro no se vuelve a una imagen anterior a la 675.

**Aplicación (`Modules.Invoicing.Application`).**

- `AssignmentWriter.EnsureNoOpenInvoicesAsync` agrupa por origen (pedido o cobro) y pide etiquetas sólo de los pedidos. Una factura abierta de un
  cobro **sigue frenando** el cambio de proveedor: soltar su conexión la dejaría sin dueño.
- `InvoicingOpenInvoice.OrderId` pasa a `Guid?`: en la entrada de un cobro van `orderId` y `orderNumber` en `null`. No se agrega ningún campo, y las
  entradas de pedidos salen idénticas. Hoy ninguna ruta puede producir el `null`: aparece sólo desde la 21. Leído en `qep-frontend` `develop`
  (`openInvoicesOf`, `invoicing-failures.ts`): una entrada sin `orderId` de texto se descarta sin fallar y el bloque del 409 se sigue mostrando.
- `InvoiceSupport.IsKind` sigue aceptando sólo `Order` y `Freight`. Sin eso, un `kind: "ProjectCharge"` pasaría la validación de las rutas de
  pedidos (sellar, resolver y formas de pago), que hoy lo rechazan con 422.
- Donde el pedido es el del comando o el del ítem se usa ese id, no el de la fila. Donde sólo está la fila (`InvoiceOrderMark`,
  `InvoiceSavedRead.IsQueuedAsync`), una factura sin pedido no pregunta por marca ni por tanda y responde `false`.
- `InvoiceSupport.Audit` no cambia: en una de pedido el JSON sale igual. La 21, que será quien audite un cobro, le suma su id.

**Alternativas descartadas:**

- **Camino corto: guardar el id del cobro en `order_id`.** No cambia la base, pero la marca, la anulación y la lista tratarían un cobro como pedido, y la
  base no podría garantizar el origen.
- **Dos columnas genéricas `source_type` y `source_id`.** Obliga a rellenar o renombrar `order_id`, que leen por nombre los pods viejos y
  `InvoicingOpenInvoiceCheck`, y pierde los índices actuales.
- **Una tabla aparte para las facturas de cobros.** Duplica estados, reenvío, sellado, anulación y las guardas de la conexión.
- **Reusar `InvoiceKind.Order` en un cobro.** Cada regla que marca o suelta el pedido necesitaría además otra condición; olvidar una falla en silencio.
- **Omitir los cobros de la lista del 409.** Dejaría un 409 con la lista vacía sin decir por qué, o soltaría la conexión con una factura abierta.
- **Sumar `projectChargeId` a la lista del 409.** Cambia el contrato de una ruta existente; si la pantalla lo necesita, lo decide la 21.
- **Agregar ya `ListByProjectChargeAsync`, el candado del cobro o un índice para sus facturas no vivas.** Nadie los usaría: son de la 20 y la 21.

## 3. Código a imitar

| Pieza nueva | Archivo que hace lo mismo |
| --- | --- |
| `Invoice.PendingForProjectCharge` | `src/Modules/Invoicing/Modules.Invoicing.Domain/Invoice.cs` (`PendingFor`) |
| `CK_invoices_source` en el modelo | `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingDbContext.cs` (`CK_company_providers_pair`) |
| Índice único parcial | El mismo archivo (`InvoicesTenantOrderKindIndex`) |
| `order_id` anulable en la migración | `src/Modules/Notifications/Modules.Notifications.Infrastructure/Persistence/Migrations/20261027192705_MakeNotificationTenantOptional.cs` (sólo el `Up`; su `Down` rellena con ceros, y aquí no se copia) |
| Guarda del `Down` | `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/Migrations/20261215212141_MoveInvoicesFromSiigo.cs` (`RevertSql`) |
| Traducción del índice | `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingUnitOfWork.cs` (`Translate`) |
| `SeedProjectChargeInvoiceAsync` | `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingApiHarness.cs` (`SeedInvoiceAsync`) |
| Pruebas de la migración | `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoiceMoveMigrationTests.cs` e `InvoicingMigrationTests.cs` |
| Pruebas por HTTP con el proveedor ficticio | `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/ElectronicInvoicesApiTests.cs` (`Setup`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: el `Up` nunca borra ni pisa datos; TDD con RED y GREEN literales; no inventar; la rama no toca `docs/estado.md`.
- `CLAUDE.md`, «Convenciones del backend»: traducir errores de base en Infrastructure y por nombre de índice; todo método de repositorio recibe `tenantId`.
- `.claude/rules/invoicing.md`: la lista de «viva» se decide en todos sus lugares a la vez; la única purga es la de la empresa; `Invoicing` no nombra a un
  proveedor; candados del pedido y de la asignación, que no cambian.
- `.claude/rules/build-y-despliegue.md`: expand/contract, migraciones con el factory de diseño, el handoff dice si es aditiva.
- `.claude/rules/sql-entre-modulos.md`: `order_id`, `status`, `tenant_id` y `connection_id` se leen por nombre desde Bootstrapper; no se renombran.
- `.claude/rules/pruebas-y-entorno-local.md`: harness y bases de las pruebas de integración.
- `README.md`, «Migraciones con pods viejos y nuevos (expand/contract)»: relajar a nullable es seguro sólo si nadie escribe el nulo todavía.

## 5. Archivos

Dominio y aplicación (`src/Modules/Invoicing/`):

| Archivo | Cambio |
| --- | --- |
| `Modules.Invoicing.Domain/Invoice.cs` | `OrderId` anulable, `ProjectChargeId`, `PendingForProjectCharge`, y los `<summary>` de origen y versión. |
| `Modules.Invoicing.Domain/InvoiceKind.cs` | Suma `ProjectCharge`. |
| `Modules.Invoicing.Application/InvoicingPorts.cs` | `InvoicingOpenInvoice.OrderId` anulable y su `<summary>`. |
| `Modules.Invoicing.Application/InvoicingAssignments.cs` | Facturas abiertas agrupadas por origen. |
| `Modules.Invoicing.Application/Invoices/InvoiceSupport.cs` | `IsKind` acepta sólo los tipos de un pedido. |
| `Modules.Invoicing.Application/Invoices/InvoiceOrderMark.cs` | La marca sólo se lee en una factura con pedido. |
| `Modules.Invoicing.Application/Invoices/InvoiceSavedRead.cs` | Una factura sin pedido no está en ninguna tanda. |
| `Modules.Invoicing.Application/Invoices/ResolveInvoice.cs` | Marca con el pedido del comando. |
| `Modules.Invoicing.Application/Invoices/ConfirmInvoiceAnnulment.cs` | Suelta el pedido del comando. |
| `Modules.Invoicing.Application/Batches/InvoiceBatches.cs` | `FreightsAsync` descarta las facturas sin pedido. |

Infraestructura (`src/Modules/Invoicing/Modules.Invoicing.Infrastructure/`):

| Archivo | Cambio |
| --- | --- |
| `Persistence/InvoicingDbContext.cs` | Columna, `CHECK`, índice y la constante `InvoicesTenantProjectChargeIndex`. |
| `Persistence/InvoicingUnitOfWork.cs` | Traduce el índice nuevo. |
| `Persistence/InvoiceRepository.cs` | `ListFreightAsync` con pedido anulable. |
| `Batches/InvoiceBatchWorker.cs` | La recuperación lee la marca con el pedido del ítem. |
| `Persistence/Migrations/<timestamp>_AddProjectChargeToInvoices.cs` | Crear: la migración, con el `Down` editado. |
| `Persistence/Migrations/<timestamp>_AddProjectChargeToInvoices.Designer.cs` | Crear: lo genera EF. |
| `Persistence/Migrations/InvoicingDbContextModelSnapshot.cs` | Lo actualiza EF. |

Bootstrapper (`src/Bootstrapper/`):

| Archivo | Cambio |
| --- | --- |
| `InvoicingBatchItemInvoker.cs` | La marca se lee con el `orderId` del ítem, si hoy la lee de la fila. |
| `InvoicingOpenInvoiceCheck.cs` | Sólo el comentario: una factura de un cobro no bloquea ningún pedido. |
| `IntegrationsConnectionInvoiceUsage.cs` | Sólo el comentario: cuenta también las de cobros, y el índice nuevo lleva la misma lista. |

Pruebas unitarias (`tests/Modules/Invoicing/Modules.Invoicing.UnitTests/`, salvo la última):

| Archivo | Cambio |
| --- | --- |
| `InvoiceTests.cs` | El origen de una factura. |
| `InvoiceKindInputTests.cs` | Crear: qué tipos aceptan los comandos de un pedido. |
| `InvoicingAssignmentsTests.cs` | La factura abierta de un cobro frena el cambio. |
| `InvoicingDbContextMappingTests.cs` | Columna, `CHECK` e índice. |
| `InvoicingUnitOfWorkTranslationTests.cs` | La traducción del índice. |
| `InvoicingTestDoubles.cs`, `InvoiceBatchReadTests.cs`, `InvoiceBatchItemEffectiveStateTests.cs`, `InvoiceBatchItemViewTests.cs` | Sólo compilar con el pedido anulable. |
| `tests/Bootstrapper/Bootstrapper.UnitTests/InvoicingBatchItemInvokerTests.cs` | Sólo si deja de compilar. |

Pruebas de integración (`tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/`):

| Archivo | Cambio |
| --- | --- |
| `InvoicingApiHarness.cs` | `SeedProjectChargeInvoiceAsync`. |
| `ProjectChargeSourceMigrationTests.cs` | Crear: la migración, el `CHECK`, el índice y el `Down`. |
| `ProjectChargeInvoicesApiTests.cs` | Crear: listas, proceso y avisos con una factura de cobro sembrada. |
| `InvoicingTenantDataPurgerTests.cs` | La purga se lleva también la de un cobro. |

Documentación:

| Archivo | Cambio |
| --- | --- |
| `docs/glosario.md` | La definición nueva de **Facturación electrónica**. |
| `.claude/rules/invoicing.md` | Los dos orígenes, `InvoiceKind.ProjectCharge` y el índice nuevo en la lista de «viva». |
| `README.md` | § Facturación electrónica: los dos orígenes, la migración aditiva y el orden con la 21. |

## 6. Pasos

Cada paso escribe primero la prueba, muestra el RED y luego el GREEN. Los nombres de prueba son exactos.

### Bloque 1: el origen en el dominio y en la base

**Paso 1. Una factura tiene un solo origen** (CA-1). Pruebas en `InvoiceTests`:

- `AProjectChargeInvoiceHasTheChargeAsItsOnlySource`: `PendingForProjectCharge(…, projectChargeId: charge, requestJson, chargeVersion: 7, …)` deja
  `ProjectChargeId == charge`, `OrderId == null`, `Kind == ProjectCharge`, `Status == Pending`, `OrderVersion == 7`, e `IsLive` e `IsOpen` en `true`.
- `AnOrderInvoiceHasNoProjectCharge` (`Theory`: `Order`, `Freight`): `OrderId` es el pedido y `ProjectChargeId` es `null`.
- `AnInvoiceOfAnOrderCannotBeOfAProjectCharge`: `PendingFor` con `InvoiceKind.ProjectCharge` lanza `ArgumentOutOfRangeException`.

Cambio:

```csharp
public Guid? OrderId { get; private set; }
public Guid? ProjectChargeId { get; private set; }

public static Invoice PendingForProjectCharge(
    Guid id, Guid tenantId, string providerKey, Guid connectionId, Guid projectChargeId, string requestJson,
    long chargeVersion, Guid createdBy, DateTimeOffset now, InvoiceTimings timings)
```

El compilador señala los demás usos. Se arreglan así, sin `!` ni `.Value` sin comprobar:

- `InvoiceOrderMark.IsMissingAsync` e `IsStillMarkedAfterAnnulmentAsync`: el patrón suma `OrderId: { } orderId`.
- `InvoiceSavedRead.IsQueuedAsync`: `row.OrderId is { } orderId && await batches.FindOpenBatchIdAsync(row.TenantId, orderId, …) is not null`.
- `ResolveInvoiceHandler.TryMarkAsync` y `ConfirmInvoiceAnnulmentHandler.TryUnmarkAsync` reciben el `command.OrderId`.
- `InvoiceBatchWorker.IsOrderMarkedAsync` recibe el `orderId` de `RecoverAsync`; igual en `InvoicingBatchItemInvoker` si lee el de la fila.
- `InvoiceRepository.ListFreightAsync`: `invoice.OrderId.HasValue && orderIds.Contains(invoice.OrderId.Value)`.
- `InvoiceBatchViews.FreightsAsync`: ids con `.OfType<Guid>()`.
- En las pruebas, los ayudantes que reusan `order.OrderId` pasan `order.OrderId!.Value` (son facturas de pedido).

`AssignmentWriter` y `InvoicingOpenInvoice` son el paso 2 y van **en el mismo commit**: así ningún commit queda con el caso sin resolver. Para ver el RED
del paso 2 en ejecución se deja, sólo en local, el agrupado por `OrderId` con `.Value`.

**Paso 2. La factura abierta de un cobro frena el cambio de proveedor** (CA-3, avisos). Pruebas en `InvoicingAssignmentsTests`:

- `AnOpenProjectChargeInvoiceStopsTheMoveWithoutAnOrder`: con una `Pending` de un cobro en la conexión A, `MoveAsync(_connectionA, _companyY)` lanza
  `InvoicingOpenInvoicesException` con una entrada `(null, null, Sending)`; la asignación anterior no cambia y no hay guardados.
- `EachProjectChargeInvoiceCountsOnItsOwnNextToTheOrders`: dos cobros abiertos (uno `Pending`, otro `Unknown`) y un pedido `PED-1001` dan tres entradas:
  la del pedido idéntica a hoy, y dos sin pedido, `Sending` y `ToConfirm`.

Cambio: `InvoicingOpenInvoice(Guid? OrderId, string? OrderNumber, InvoicingOpenInvoiceStatus Status)`; `open.GroupBy(invoice => (invoice.OrderId,
invoice.ProjectChargeId))`; `ListLabelsAsync` recibe sólo los `OrderId` con valor.

**Paso 3. Las rutas de un pedido no aceptan el tipo nuevo** (CA-1). Pruebas en `InvoiceKindInputTests`:

- `TheKindOfAProjectChargeIsRefused` (`Theory`: `ProjectCharge`, `projectcharge`): `StampInvoiceValidator`, `ResolveInvoiceValidator` (con
  `outcome = "missing"`) e `IssueInvoiceValidator` (en `Payments[0].Kind`) fallan en ese campo.
- `TheKindsOfAnOrderAreStillAccepted` (`Theory`: `null`, `""`, `Order`, `freight`): los tres pasan.

Cambio en `InvoiceSupport`:

```csharp
public static bool IsKind(string? kind) =>
    string.IsNullOrWhiteSpace(kind)
    || (Enum.TryParse<InvoiceKind>(kind, ignoreCase: true, out var parsed) && parsed != InvoiceKind.ProjectCharge);
```

**Paso 4. El modelo y la migración** (CA-2, CA-4). Pruebas en `InvoicingDbContextMappingTests`:

- `TheInvoicesMapToTheirTableWithTheColumnsTheMigrationLeft` (existente): suma `project_charge_id` a `InvoiceColumns`, y afirma que `order_id` y
  `project_charge_id` son anulables.
- `AnInvoiceHasExactlyOneSourceInTheModel`: con `IDesignTimeModel`, el `CHECK` `CK_invoices_source` tiene el SQL
  `(order_id IS NULL) <> (project_charge_id IS NULL)`.
- `TheCurrentProjectChargeInvoiceIndexIsUniqueAndLeavesOutTheSameStates`: `IX_invoices_tenant_project_charge` es único, sobre `TenantId` y
  `ProjectChargeId`, con el filtro literal de §2.
- `TheModelHasNoChangesPendingAMigration` (existente): en rojo hasta generar la migración.

En `ProjectChargeSourceMigrationTests` (host propio, porque hace DDL; se baja a `20261216055002_MoveCallFailuresFromSiigo` y se vuelve a subir a la
última con `MigrateAsync(null)`):

- `EveryExistingInvoiceStaysTheSame`: siembra con la base abajo seis facturas de pedido (`Pending`, `Unknown`, `Created`, `Stamped`, `Rejected`, `Annulled`);
  la foto `row_to_json` de las columnas de antes es idéntica después de subir, con el mismo conteo, y `project_charge_id` es `NULL` en todas.
- `AnInvoiceWrittenByThePreviousVersionStillFits`: con la base arriba, un `INSERT` sin mencionar `project_charge_id` entra.
- `AnInvoiceWithoutASourceOrWithBothIsRefused` (`Theory`): ninguno y los dos dan `23514` con `CK_invoices_source`.
- `ASecondLiveInvoiceOfTheSameProjectChargeIsRefused` (`Theory` con el estado de la primera: `Pending`, `Unknown`, `Created`, `Stamped`, `StampRejected`):
  la segunda da `23505` con `IX_invoices_tenant_project_charge`.
- `AProjectChargeCanBeInvoicedAgainAfterItsInvoiceIsReleased` (`Theory`: `Rejected`, `Failed`, `Annulled`): la segunda entra.
- `TwoProjectChargesAndTheSameIdInAnotherTenantDoNotCollide`: dos cobros del mismo tenant, y el mismo id en otro tenant, entran.
- `RevertingStopsWhenAProjectChargeHasAnInvoice`: con una factura de cobro, bajar lanza `PostgresException` `P0001` y la fila sigue igual; con sólo
  facturas de pedido, baja y las conserva.

Cambio: el modelo y la migración, generada con

```bash
dotnet ef migrations add AddProjectChargeToInvoices --project src/Modules/Invoicing/Modules.Invoicing.Infrastructure --context InvoicingDbContext -o Persistence/Migrations
```

`Up`, sólo: `AlterColumn` (`order_id` anulable), `AddColumn`, `CreateIndex` y `AddCheckConstraint`. `Down`, en este orden: la guarda (`RAISE EXCEPTION` con el
conteo de `project_charge_id IS NOT NULL`), quitar el `CHECK`, el índice y la columna, y `AlterColumn` a `NOT NULL` **sin** `defaultValue`.
El `<summary>` dice que es aditiva y que la 21 la necesita desplegada.

**Paso 5. La carrera se responde con el código de siempre** (CA-4). Prueba en `InvoicingUnitOfWorkTranslationTests`:
`ASecondCurrentInvoiceOfTheSameProjectChargeIsAlreadyExists`: la violación de `InvoicesTenantProjectChargeIndex` es `ResourceConflictException` con
`invoicing.invoice.already_exists`. Cambio: un caso nuevo en `Translate`.

### Bloque 2: los lectores con una factura de cobro sembrada, y la documentación

**Paso 6. Sembrar y leer** (CA-3). `InvoicingWorld.SeedProjectChargeInvoiceAsync(Guid connectionId, string status, string providerKey = "siigo")` devuelve
el id del cobro: mismo `INSERT` de `SeedInvoiceAsync`, con `project_charge_id`, `kind = 'ProjectCharge'` y sin `order_id`. En
`ProjectChargeInvoicesApiTests`, con el `Setup` de `ElectronicInvoicesApiTests` como modelo:

- `TheStoredInvoiceIsReadWithItsCharge`: `IInvoiceRepository.ListOpenByConnectionAsync`, resuelto del contenedor, devuelve la fila con su `ProjectChargeId`,
  `OrderId` nulo y `Kind` `ProjectCharge`.
- `TheOrderInvoicesAndBatchesReadTheSameWithAProjectChargeInvoice` (listas; CA-1): se emite la factura de un pedido, se guardan los cuerpos de
  `GET …/electronic-invoices`, `GET /invoicing/batches` y `GET /invoicing/batches/{id}`, se siembra una `Created` de un cobro en la misma conexión, y
  los tres cuerpos salen idénticos.
- `TheWorkerInvoicesABatchNextToAnOpenProjectChargeInvoice` (procesos): con una `Pending` de un cobro en la conexión, una tanda de un pedido termina
  `Finished` con el ítem `Invoiced`, y la fila del cobro no cambia.
- `ChangingTheProviderWithAnOpenProjectChargeInvoiceIs409` (avisos): 409 `invoicing.assignment.open_invoices` con una entrada, `orderId` y `orderNumber`
  en `null`, `status` `Sending`; la asignación no cambia.
- `AConnectionWithAProjectChargeInvoiceIsNotDeleted` (avisos): `DeleteConnectionAsync` responde 409 `integrations.connection.has_invoices`.

En `InvoicingTenantDataPurgerTests`, `ThePurgeTakesInvoicesBatchesAndItemsAndCountsInvoices` siembra además una de un cobro: el conteo pasa a
`Invoices = 3` y no queda ninguna.

Las de lectura son de caracterización: el código que las hace pasar llegó en el bloque 1. Su RED se muestra al escribirlas, antes de crear
`SeedProjectChargeInvoiceAsync`, y para la del 409 deshaciendo en local el agrupado del paso 2. Si una falla por otra razón, se corrige el lector, no la prueba.

**Paso 7. CA-1 completo.** Sin cambiar lo que afirman, corren las unitarias de Invoicing, las de `Bootstrapper.UnitTests`, `ArchitectureTests`, y de
integración las de Invoicing y las `SiigoInvoice*` y `SiigoInvoicingCompatibility*` de Siigo, filtradas por clase. Una prueba existente sólo cambia
en lo que nombra §5.

**Paso 8. Documentación.** `docs/glosario.md`, `.claude/rules/invoicing.md`, `README.md` y los comentarios de los dos adaptadores. No lleva prueba.

## 7. Atajos prohibidos

- Guardar el id del cobro en `order_id`, o un `Guid.Empty` como «sin pedido».
- Dejar la regla «un solo origen» o «una viva por cobro» sólo en C#, sin el `CHECK` y el índice.
- `invoice.OrderId!` o `.Value` en código de producción para que compile: cada uso decide qué hace una factura sin pedido.
- Filtrar los cobros en `ListOpenByConnectionAsync` para no tocar el 409: soltaría la conexión de una factura abierta.
- Dejar el `Down` generado, que pone ceros en `order_id`; o un `UPDATE` o `DELETE` en el `Up`.
- Cambiar lo que afirma una prueba existente para que pase.
- Crear una referencia, una FK o un doble de Projects, o rutas, puertos y métodos para la 20 o la 21.
- Una prueba que arme el valor esperado con la misma lista del código: los estados y el filtro van como literales.

## 8. Lo que queda al criterio del implementador

- El nombre y la forma del método privado que comparten las dos fábricas de `Invoice`.
- Cómo se comparte el `INSERT` entre `SeedInvoiceAsync` y `SeedProjectChargeInvoiceAsync`.
- La redacción de los comentarios, de la documentación y del mensaje de la guarda del `Down`.
- El orden de las entradas sin pedido en la lista del 409, siempre que las de pedidos conserven el suyo.
- Cuántos commits por bloque, con los pasos 1 y 2 juntos.
