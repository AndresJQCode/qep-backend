# Facturación electrónica: tandas con varios proveedores e historial (rebanada 4 de 7)

- Fecha: 2026-12-15
- Tarjeta: 505 — «[backend] Facturación electrónica: tandas con varios proveedores e historial» (https://trello.com/c/9tPFWRtD)
- Rama: `feature/electronic-invoices-multi-provider-batches` (worktree `qep-backend-worktrees/multi-provider-batches`, desde `develop`
  `5079795ec`, que ya trae la rebanada 3)
- Spec anterior: [`2026-12-15-electronic-invoices-routes-design.md`](2026-12-15-electronic-invoices-routes-design.md) (rebanada 3)
- Estado: plan cerrado (los specs no piden aprobación, decisión del owner del 2026-12-06)

## 1. Qué y por qué

Copia literal del pedido (tarjeta):

> **Qué y por qué.** Una tanda puede mezclar pedidos de empresas con proveedores distintos, y el historial dice cuáles. Necesidad:
> https://trello.com/c/5uc6XOmg. Rebanada 4 de 7.
>
> **Prototipo:** https://claude.ai/artifact/HU3wRGeDbtNrDJuCZhvn8X, mesas `8-despues-dialogo`, `9-despues-historial`, `10-despues-tanda`.
>
> **Contrato aprobado por el owner (2026-12-15):** bajo `/api/v1/tenants/{tenantId}`, con `invoicing.invoice.issue`.
> - `GET /invoicing/batches` (propuesto) → la página de hoy de `/siigo/invoice-batches` (`items`, `total`, `page`, `pageSize`); cada tanda
>   suma `providers: [{ key, name }]`, sin repetir y vacío si ningún pedido tenía proveedor.
> - `POST /invoicing/batches` y `GET /invoicing/batches/{batchId}` (ya existe desde la rebanada 3, cambia: admite pedidos de varios
>   proveedores). Cada ítem trae `provider: { key, name } | null`; nulo = la empresa no tenía proveedor.
> - Un pedido sin proveedor queda `Skipped` con `invoicing.invoice.no_connection`, sin frenar a los demás.
> - Lo que no cambia: el tope de 50 pedidos por tanda y las rutas `/siigo/invoice-batches` hasta la rebanada 7.
>
> **Fuera de esta rebanada:** cambiar de proveedor (5). **Habilita:** https://trello.com/c/tYUfBKpm. **Decisiones pendientes del owner:**
> ninguna.

Criterios de aceptación (los de la tarjeta, tal cual):

- **CA-1.** Con Siigo y el proveedor ficticio de las pruebas, una sola tanda emite cada pedido por el proveedor de su empresa.
- **CA-2.** Que un proveedor no conteste no impide facturar los pedidos del otro.
- **CA-3.** Un pedido sin proveedor sale `Skipped` con su código, y la tanda termina.
- **CA-4.** El ítem conserva el proveedor con el que salió aunque la empresa cambie después.

Prototipo: https://claude.ai/artifact/HU3wRGeDbtNrDJuCZhvn8X, mesas `8-despues-dialogo`, `9-despues-historial`, `10-despues-tanda`

Necesidad: https://trello.com/c/5uc6XOmg

Evidencia: API

### Lo verificado en el código (develop `5079795ec`)

Buena parte del contrato ya la dejaron las rebanadas 2 y 3. Este spec planea lo que falta y fija con pruebas lo que existe sin prueba.

| Hecho | Dónde |
| --- | --- |
| H1. `POST /invoicing/batches` y `GET /invoicing/batches/{batchId}` existen, con `invoicing.invoice.issue`. **No** existe `GET /invoicing/batches`. | `src/Modules/Invoicing/Modules.Invoicing.Api/ElectronicInvoiceEndpoints.cs` 83-97 |
| H2. Crear una tanda no mira pedidos ni proveedores: guarda los ítems `Pending`. Cada ítem lo factura `IssueInvoiceHandler`, que lee la asignación de la empresa **de ese pedido** al procesarlo. Una tanda con empresas de proveedores distintos ya funciona; ninguna prueba lo recorre. | `Batches/InvoiceBatches.cs` 315-374; `Invoices/IssueInvoice.cs` 196-236 |
| H3. Sin asignación, la emisión lanza `InvoicingDomainException(invoicing.invoice.no_connection)` y el ejecutor de la tanda la vuelve `Skipped` con ese código, sin frenar a los demás. Ninguna prueba lo fija para la tanda. | `Invoices/InvoiceSupport.cs` 81-82; `src/Bootstrapper/InvoicingBatchItemInvoker.cs` 82-87; `tests/Bootstrapper/Bootstrapper.UnitTests/InvoicingBatchItemInvokerTests.cs` (sin el caso) |
| H4. El worker procesa de a un pedido y todo lo que le pasa a un pedido es un resultado, nunca una excepción que frene la tanda. Un envío sin respuesta deja la fila `Pending`/`Unknown` y el ítem `ToConfirm`. | `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Batches/InvoiceBatchWorker.cs` 13-25 y 106-129; `InvoicingBatchItemInvoker.Map` 162-186 |
| H5. `InvoiceBatchItemDto.Provider` sale de la fila enlazada al ítem (`Invoice.ProviderKey`), `null` si el ítem no tiene fila. La fila guarda la clave con que salió, así que el ítem ya la conserva aunque la empresa cambie; ninguna prueba lo recorre con una reasignación. | `Batches/InvoiceBatches.cs` 127 y 166 |
| H6. `ListInvoiceBatchesQuery`, `ListInvoiceBatchesValidator`, `ListInvoiceBatchesHandler` e `InvoiceBatchPageDto` (`items`, `total`, `page`, `pageSize`) existen y están registrados. Hoy sólo los usa `SiigoInvoicingGateway.ListBatchesAsync`, que copia **campo por campo** a `SiigoInvoiceBatchSummaryDto`: un campo nuevo no llega a la ruta vieja. | `Batches/InvoiceBatches.cs` 179-214 y 421-477; `src/Bootstrapper/Registration/InvoicingRegistration.cs` 51; `src/Bootstrapper/SiigoInvoicingGateway.cs` 60-71 |
| H7. `InvoiceBatchSummaryDto` no trae proveedores. El handler de la lista sólo carga las filas de los ítems `ToConfirm` o `Invoiced` (463-469). `InvoiceBatchItem.Effective` devuelve lo guardado en cualquier otro estado, así que cargar también las filas de los ítems `Failed` no cambia los contadores. | `Batches/InvoiceBatches.cs` 182-210 y 463-473; `src/Modules/Invoicing/Modules.Invoicing.Domain/InvoiceBatch.cs` 235-261 |
| H8. `InvoiceDtoReader.ProviderRefOf(key)` da `{ key, name }`: el nombre del registrado o, si ya no está registrado, la clave. Ya lo usa el ítem. | `src/Modules/Invoicing/Modules.Invoicing.Application/InvoiceDtoReader.cs` |
| H9. El proveedor de Siigo tiene clave `siigo` y nombre «Siigo»; el ficticio, `fake` y «Proveedor de pruebas». | `src/Bootstrapper/SiigoInvoicingProvider.cs` 37-39; `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/FakeInvoicingProvider.cs`; `ElectronicInvoicesParityApiTests.TheInvoiceListIsTheSame` |
| H10. El harness ya combina Siigo (`FakeSiigoApi`) y el ficticio en un mismo mundo, con dos empresas (`CafeCompany`, `NorthCompany`) y dos conexiones de Siigo. `SeedPaidOrderAsync` siembra catálogo, cliente y pedido, **sólo** para el café, y no se puede llamar dos veces (repite el código de producto `SKU-100` y el NIT del cliente). | `InvoiceProviderPinningTests.Setup`; `InvoicingApiHarness.cs` 411-460; `InvoicingOrderSeed.cs` 48-121 |
| H11. `docs/glosario.md` ya tiene **Proveedor de facturación** y **Tanda de facturación**. | `docs/glosario.md` 98 y 124 |

## 2. Diseño

### Glosario

| Término | Nombre en código | Dónde |
| --- | --- | --- |
| **Proveedor de facturación** (`InvoicingProvider`): Servicio externo con el que una **Empresa** emite sus facturas. _Evitar:_ proveedor, a secas. | `IInvoicingProvider`; en las respuestas `provider` y `providers` (`InvoicingProviderRefDto`) | `Modules.Invoicing.Application` |
| **Tanda de facturación** (`InvoiceBatch`): Grupo de pedidos que se mandan a facturar juntos. | `InvoiceBatch`, `InvoiceBatchSummaryDto`, `InvoiceBatchPageDto`; rutas `/invoicing/batches` | `Modules.Invoicing.Domain`, `.Application`, `.Api` |

Los dos términos ya están en `docs/glosario.md` (H11): no se toca.

### Piezas, capa y patrón

| Pieza | Capa / módulo | Patrón |
| --- | --- | --- |
| `GET /api/v1/tenants/{tenantId:guid}/invoicing/batches` (`page`, `pageSize` como texto) en el grupo `batches` de `ElectronicInvoiceEndpoints`, que ya exige `invoicing.invoice.issue` | `Modules.Invoicing.Api` | Minimal API delgada que despacha `ListInvoiceBatchesQuery` (existe) por `IRequestDispatcher`, sin pasar por la fachada vieja (regla de `invoicing.md`) |
| `InvoiceBatchSummaryDto.Providers` (`IReadOnlyList<InvoicingProviderRefDto>`) y `From(…, InvoiceDtoReader reader, …)` | `Modules.Invoicing.Application/Batches/InvoiceBatches.cs` | DTO BFF; el motivo va en su comentario |
| `ListInvoiceBatchesHandler`: recibe `InvoiceDtoReader` y carga las filas enlazadas de **todos** los ítems con factura | `Modules.Invoicing.Application/Batches/InvoiceBatches.cs` | CQ propio; doble capa (`InvoiceSupport.AuthorizeAsync`), sin cambio |
| Pruebas que fijan lo que ya existe (mezcla, `Skipped`, sin respuesta, proveedor conservado) | `Bootstrapper.UnitTests`, `Modules.Invoicing.IntegrationTests` | Caracterización con sabotaje (ver «Pasos») |

Nada cambia en `CreateInvoiceBatchHandler`, `GetInvoiceBatchHandler`, `IssueInvoiceHandler`, el ejecutor ni el worker: el contrato de
`POST` y `GET …/{batchId}` ya se cumple (H2-H5). El tope de 50 (`InvoiceBatch.MaxItems`) no se toca.

### `providers` de cada tanda

```csharp
public sealed record InvoiceBatchSummaryDto(
    Guid Id,
    string Status,
    int Total,
    IReadOnlyList<InvoiceBatchStatusCountDto> StatusCounts,
    DateTimeOffset CreatedAt,
    DateTimeOffset? FinishedAt,
    IReadOnlyList<InvoicingProviderRefDto> Providers)
{
    public static InvoiceBatchSummaryDto From(
        InvoiceBatch batch,
        IReadOnlyDictionary<Guid, Invoice> invoices,
        DateTimeOffset now,
        InvoiceDtoReader reader,
        IReadOnlyDictionary<Guid, Invoice>? freights = null);
}
```

- `Providers` son los proveedores de las filas enlazadas a los ítems de la tanda (`InvoiceBatchViews.Linked`), recorridos por `Position`,
  sin repetir la clave (`StringComparer.Ordinal`), cada uno por `reader.ProviderRefOf(invoice.ProviderKey)` (H8). Es **la misma regla
  del `provider` de cada ítem** (H5): la lista de la tanda es la unión, sin repetir, de los `provider` no nulos de sus ítems. Vacía si
  ningún ítem tiene fila.
- Nota BFF del DTO: «La pantalla del historial dice con qué proveedores salió cada tanda sin pedir el detalle de cada una; sale de la
  factura de cada pedido, no de la empresa de hoy, así que no cambia si la empresa cambia de proveedor. Viaja vacía, nunca nula».
- `ListInvoiceBatchesHandler` carga con `InvoiceBatchViews.LinkedInvoicesAsync` las filas de **todos** los ítems de la página que tienen
  `InvoiceId` (hoy sólo las de `ToConfirm`/`Invoiced`): una fila `Rejected` de un ítem `Failed` también dice con qué proveedor se intentó.
  `FreightsAsync` sigue igual (filtra solo con `InvoiceAtProviderOf`) y los contadores no cambian (H7); una prueba lo amarra. Sigue siendo
  **una** consulta de filas para toda la página.
- `SiigoInvoicingGateway.ListBatchesAsync` no cambia: copia campo por campo (H6), así que la ruta vieja no trae `providers`.

### La ruta

```csharp
batches.MapGet("/", ListBatchesAsync)
    .Produces<InvoiceBatchPageDto>()
    .ProducesProblem(StatusCodes.Status403Forbidden)
    .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

private static async Task<IResult> ListBatchesAsync(
    Guid tenantId, string? page, string? pageSize, IRequestDispatcher dispatcher, CancellationToken cancellationToken) =>
    Results.Ok(await dispatcher.QueryAsync(new ListInvoiceBatchesQuery(tenantId, page, pageSize), cancellationToken));
```

Igual a su gemela de `SiigoEndpoints` (212-216 y 251-254): `page` y `pageSize` como texto para que un valor ilegible sea 422
`validation.failed` con su campo; por defecto página 1 y 25 por página, tope 100 (`InvoiceBatchPaging`). Todas las tandas del tenant, de
la más nueva a la más vieja (lo que ya hace el handler).

### Interpretación del contrato (no es desviación)

«`provider` nulo = la empresa no tenía proveedor» y «`providers` vacío si ningún pedido tenía proveedor» se leen con la regla que ya fijó
la rebanada 3 para el ítem (H5, `ABatchOfOneIssuesWithTheFakeProvider`): el proveedor de un pedido es el de su factura. Por eso también
sale nulo en un ítem todavía `Pending` (no se ha procesado) y en uno `Failed` sin fila (por ejemplo `invoicing.batch.forbidden` o
`invoicing.connection_unavailable` antes de crearla), y una tanda en curso suma proveedores a medida que avanza. Leerlo de la asignación
vigente de la empresa rompería CA-4. Se nombra en el cierre.

### Alternativas descartadas

- **Camino corto: no publicar la lista y que el frontend pida el detalle de cada tanda para sacar sus proveedores.** N+1 desde la
  pantalla y contra la regla BFF (un agregado que la pantalla no puede calcular es un endpoint).
- **Camino corto: `providers` desde la asignación vigente de las empresas de los pedidos.** Cambia cuando la empresa cambia (rompe CA-4),
  pide leer Companies por pedido y no dice con qué salió.
- **Guardar el proveedor en `invoicing.invoice_batch_items`** (columna nueva). Duplica `invoices.provider_key`, pide migración y un valor
  para las filas viejas; la fila enlazada ya lo tiene.
- **Una consulta SQL aparte que agrupe proveedores por tanda.** Lógica de lectura repartida y dos reglas para lo mismo; el handler ya lee
  las filas de la página en una consulta y el ítem ya resuelve su proveedor así.
- **Publicar la lista por la fachada vieja (`ListSiigoInvoiceBatchesQuery`).** La regla de `invoicing.md` prohíbe que una ruta nueva pase por
  una fachada que autoriza antes que el caso de uso, y respondería sin `providers`.
- **Validar en `CreateInvoiceBatchHandler` que los pedidos compartan proveedor, o agruparlos por proveedor.** El contrato pide lo
  contrario: cada pedido se revalida al procesarse con su propia empresa (H2).

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| Ruta `GET /invoicing/batches` | `src/Modules/Siigo/Modules.Siigo.Api/SiigoEndpoints.cs` 212-216 y 251-254; el grupo `batches` de `src/Modules/Invoicing/Modules.Invoicing.Api/ElectronicInvoiceEndpoints.cs` 83-97 |
| `Providers` en el resumen y `From` con `reader` | `InvoiceBatchItemDto.From` en `src/Modules/Invoicing/Modules.Invoicing.Application/Batches/InvoiceBatches.cs` 132-168 (`reader.ProviderRefOf(invoice.ProviderKey)`) |
| Pruebas del resumen (sin base) | `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/InvoiceBatchTests.cs` 156-171 (`InvoiceBatchSummaryDto.From` directo) e `InvoiceBatchItemViewTests.cs` 12-34 y 110-132 (`Invoice.PendingFor`, `ScriptedProvider { Name = … }`) |
| Prueba del handler de la lista | `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/InvoiceBatchReadTests.cs` (su `Harness` y `ListAsync`) |
| Caso del ejecutor | `tests/Bootstrapper/Bootstrapper.UnitTests/InvoicingBatchItemInvokerTests.cs` (`ConflictingDispatcher`, `InvokeAsync`) |
| Mundo con Siigo y el ficticio | `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoiceProviderPinningTests.cs` (`Setup`) y `ElectronicInvoicesParityApiTests.cs` (`Setup`, `DrainAsync`) |
| HTTP, evidencia y `DrainAsync` con reloj | `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/ElectronicInvoicesApiTests.cs` (`Setup.SendAsync` con `ApiEvidence.WriteAsync`) |
| Siembra de un segundo pedido | `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingOrderSeed.cs` 48-121 |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (campos, rutas y códigos son los del contrato y del código);
  la autoridad es el código (H1-H11); commits con `Session:` y `Co-Authored-By:`; nada a `main` ni push; specs no piden aprobación. Sin
  migraciones: ningún `Up`.
- `CLAUDE.md` § Convenciones del backend: **BFF** (el motivo de `providers` va en el comentario del DTO; colección siempre presente, vacía y
  no nula); **aislamiento de tenant en doble capa** (política del grupo + `InvoiceSupport.AuthorizeAsync` en el handler; 403, nunca 404);
  **ningún status a mano** (el 422 sale del validador por `ApiExceptionHandler`); **un permiso nuevo necesita dos mitades** (no aplica:
  `invoicing.invoice.issue` ya tiene las dos).
- `CLAUDE.md` § Gotchas generales: `.cs` con la herramienta de edición; `dotnet build | tail` esconde el exit code; rutas absolutas del
  worktree y `git status --short` también en el checkout principal; `Api.exe` bloquea la integración.
- `CLAUDE.md` § Ejecución de planes por bloques y § Verificación: dos bloques, un implementador cada uno, un commit por tarea, integración
  filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`, `-e DOCKER_HOST=npipe://./pipe/kiri`), la clase completa una vez por
  bloque; el gate lo corre quien cierra la rama.
- `.claude/rules/invoicing.md`: Invoicing no nombra a un proveedor (`InvoicingSourceNeverNamesSiigo`); lo que habla de una factura existente
  usa el proveedor de la fila (el `provider` y los `providers` salen de `ProviderKey`, no de la asignación); una ruta nueva no pasa por la
  fachada vieja; la facturación es una tanda con worker y tope de 50; un ítem no sale `Failed` mientras su factura pueda existir; pruebas
  con tanda y `DrainAsync`, worker con `PollSeconds` 3600.
- `.claude/rules/siigo.md`: las tandas son de Facturación electrónica; `send_to_dian` apagado en la siembra (`ConfigureSiigoAsync`).
- `.claude/rules/sql-entre-modulos.md`: no aplica: no se agrega SQL crudo entre módulos ni se renombra una columna.
- `.claude/rules/pruebas-y-entorno-local.md`: lógica en `*.UnitTests`; Postgres sólo para base o HTTP; Kiri en Windows.
- `qcode-dev-ai/docs/atajos.md`: camino largo; dobles sólo en el borde (`IInvoicingProvider`, `FakeSiigoApi`, el reloj); sin pruebas
  tautológicas (los esperados son literales: `"invoicing.invoice.no_connection"`, `("siigo", "Siigo")`, `("fake", "Proveedor de pruebas")`).
- `qcode-dev-ai/docs/evidencia.md`: `Evidencia: API`; cada `.json` nombrado en «Pasos», dejado por una prueba automática en
  `TestResults/evidencia/` con `ApiEvidence.WriteAsync`, sólo datos de seed.

## 5. Archivos

Producción:

- `src/Modules/Invoicing/Modules.Invoicing.Api/ElectronicInvoiceEndpoints.cs` (cambia): `GET /` en el grupo `batches` y su método.
- `src/Modules/Invoicing/Modules.Invoicing.Application/Batches/InvoiceBatches.cs` (cambia): `InvoiceBatchSummaryDto.Providers` con su nota
  BFF y `From(…, reader, …)`; `ListInvoiceBatchesHandler` recibe `InvoiceDtoReader` y carga las filas de todos los ítems con factura.

Documentación y reglas:

- `README.md` (cambia): `GET /invoicing/batches` junto a las rutas neutras de la rebanada 3, con su permiso, su paginado y `providers`; las
  tandas pueden mezclar Proveedores de facturación.
- `.claude/rules/invoicing.md` (cambia), en «Tandas»: «Una tanda puede mezclar Proveedores de facturación: cada pedido se factura con el de su
  empresa cuando le toca, y uno sin proveedor sale `Skipped` con `invoicing.invoice.no_connection` (`MultiProviderInvoiceBatchesApiTests`).
  El `provider` de un ítem y los `providers` de una tanda salen de la fila enlazada, nunca de la asignación vigente». `paths` sin cambios.

Pruebas:

- `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/InvoiceBatchSummaryProvidersTests.cs` (nuevo): `providers` del resumen.
- `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/InvoiceBatchReadTests.cs` (cambia): el handler de la lista con `reader` y el caso nuevo.
- `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/InvoiceBatchTests.cs` (cambia sólo para compilar: `From` con `reader`).
- `tests/Bootstrapper/Bootstrapper.UnitTests/InvoicingBatchItemInvokerTests.cs` (cambia): el pedido sin proveedor sale `Skipped`.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingOrderSeed.cs` (cambia): un pedido pagado de otra empresa con el mismo
  catálogo y cliente.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/MultiProviderInvoiceBatchesApiTests.cs` (nuevo): HTTP con Siigo y el ficticio,
  la lista y la evidencia.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/ElectronicInvoicesApiTests.cs` (cambia): la lista entra en las rutas que dan 403.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/ElectronicInvoicesParityApiTests.cs` (cambia): la lista vieja y la nueva dan lo
  mismo salvo `providers`.

## 6. Pasos

Dos bloques, un implementador cada uno, en orden; cada tarea es un commit. RED de compilación con la salida del build, sin contenedores;
integración filtrada por nombre; la clase completa una vez al final del bloque. Datos sólo de seed y del harness (nombres inventados, NIT
de prueba). `send_to_dian` nunca se prende.

**Pruebas de caracterización.** Las marcadas «(caracterización)» fijan un comportamiento que ya existe (H2-H5), así que pueden pasar al
escribirlas. Para cumplir «RED antes que GREEN» con evidencia literal: se escribe la prueba, se corre y se pega la salida (verde de
entrada); luego se sabotea **en local** la línea que la sostiene (la indicada en cada una), se corre y se pega el rojo, y se revierte el
sabotaje antes del commit (`git diff` sin cambios de producción de ese sabotaje). Un sabotaje por prueba, nombrado en el comentario de
cierre. Si una de ellas sale roja de entrada, es un hallazgo: se corrige en Invoicing (nunca con un caso para el doble) y se nombra en el
cierre.

### Bloque 1: la lista y sus proveedores, y el pedido sin proveedor (sin base)

**Tarea 1.1: `providers` del resumen y la lista.** Primero, en `InvoiceBatchSummaryProvidersTests` (filas con `Invoice.PendingFor` y el
`reader` con `ScriptedProvider("scripted") { Name = "Proveedor guionado" }` y `ScriptedProvider("other") { Name = "Otro proveedor" }`):

- `EachProviderAppearsOnceInTheOrderOfItsItems`: tanda de tres pedidos; ítem 0 facturado con una fila `scripted`, ítem 1 facturado con una
  fila `other`, ítem 2 facturado con otra fila `scripted` → `Providers == [("scripted", "Proveedor guionado"), ("other", "Otro proveedor")]`.
- `ABatchWhoseOrdersHadNoProviderHasNone`: tanda de dos pedidos, los dos `MarkSkipped("invoicing.invoice.no_connection", [], …)` →
  `Providers` vacío (no nulo).
- `AFailedOrderWithItsRejectedRowNamesItsProvider`: ítem `MarkFailed("invoicing.invoice.rejected", …, invoiceId)` enlazado a una fila
  `Rejected` de `scripted` → `Providers == [("scripted", "Proveedor guionado")]`.
- `AnUnregisteredProviderIsNamedByItsKey`: fila de `gone` sin proveedor registrado → `Providers == [("gone", "gone")]`.

Y en `InvoiceBatchReadTests`:

- `TheListNamesTheProviderOfALinkedFailedOrder`: el `Harness` con el ítem guardado `Failed` y enlazado a una fila `Rejected` (hoy la lista no
  la lee) → `Providers` con la clave de esa fila, y los contadores siguen diciendo un `Failed` (H7).

RED: no compila (`Providers` y el parámetro `reader` no existen). Cambio: `InvoiceBatchSummaryDto.Providers` y `From(batch, invoices, now,
reader, freights)`; `ListInvoiceBatchesHandler` con `InvoiceDtoReader` y `LinkedInvoicesAsync` sobre todos los ítems de la página con
`InvoiceId`; `InvoiceBatchTests` y el `Harness` de `InvoiceBatchReadTests` pasan el `reader` para compilar. `SiigoInvoicingGateway` compila
sin cambios.

**Tarea 1.2: el pedido sin proveedor sale `Skipped` (CA-3, caracterización).** En `InvoicingBatchItemInvokerTests`:

- `AnOrderWhoseCompanyHasNoProviderIsSkippedWithItsCode`: el despachador de la prueba lanza
  `InvoicingDomainException(InvoicingErrorCodes.InvoiceNoConnection, "…")` (un doble como `ConflictingDispatcher`) → `outcome ==
  new InvoiceBatchItemOutcome.Skipped("invoicing.invoice.no_connection", [])`, con el literal del contrato.

Sabotaje para el rojo: en `InvoicingBatchItemInvoker.IssueAsync`, que `catch (DomainException)` devuelva `Failed(domain.Code)`.

Al cerrar el bloque: `Modules.Invoicing.UnitTests` y `Bootstrapper.UnitTests` completas en verde, más `InvoicingLayerTests`.

### Bloque 2: la ruta, la tanda mezclada y la paridad (con base)

**Tarea 2.1: la siembra de otro pedido.** Sin prueba propia (es infraestructura de pruebas; la ejercen las de 2.2). En
`InvoicingOrderSeed`: `SeedPaidOrderAsync(this InvoicingWorld world, Guid companyId, PaidOrder sameCatalogAs)`, que crea sólo el pedido
pagado de esa empresa (cuenta de cobro COP de la empresa, la misma variante y el mismo cliente). Para reutilizar el cliente, `PaidOrder`
suma `Guid ClientId` al final. La sobrecarga de hoy sigue igual para quien la usa.

**Tarea 2.2: la lista, la tanda mezclada y la evidencia (CA-1 a CA-4).** En `MultiProviderInvoiceBatchesApiTests`, por HTTP contra la base
real. `Setup` (imitando `InvoiceProviderPinningTests.Setup`): `FakeSiigoApi` y `FakeInvoicingProvider` registrados; `CafeCompany` asignada a
`MainConnection` (Siigo) con `ConfigureSiigoAsync` y las respuestas de Siigo de `ElectronicInvoicesParityApiTests.Setup` (cliente, factura
`FV-1-123`); `NorthCompany` asignada a la conexión del ficticio; una tercera empresa, «Ferretería El Roble SAS» (NIT `901444555`, por
`InvoicingApiHarness.CreateCompanyAsync`), sin proveedor; un pedido pagado de cada una (2.1); reloj `ShiftedTime`; cliente con
`invoicing.invoice.issue`. Ningún cuerpo de estas respuestas lleva un **código** `siigo.*`: `AssertNoProviderCodes` falla si el cuerpo
contiene `"siigo.` (el nombre «Siigo» del proveedor sí aparece y es correcto).

| Prueba | Qué afirma | Evidencia |
| --- | --- | --- |
| `TheListNamesTheProvidersOfEachBatch` | Una tanda con los tres pedidos (café, norte, ferretería), drenada; después otra sólo con el de la ferretería, drenada. `GET /invoicing/batches` 200 `{ items, total: 2, page: 1, pageSize: 25 }`: primero la más nueva, con `providers: []`; luego la mezclada, con `providers: [{ key: "siigo", name: "Siigo" }, { key: "fake", name: "Proveedor de pruebas" }]` en el orden de sus pedidos, `status: "Finished"` y en `statusCounts` `Invoiced` 2 y `Skipped` 1 | `invoicing_batches_list.json` |
| `AnUnreadablePageIsAValidationError` | `GET /invoicing/batches?page=abc` → 422 `validation.failed` con `errors.page` | `invoicing_batches_list_validation.json` |
| `ABatchMixingProvidersInvoicesEachOrderWithItsCompanysProvider` (**CA-1**, **CA-3**, caracterización) | `POST /invoicing/batches` con los tres pedidos → 202, los tres ítems `Pending` con `provider: null`. Tras `DrainAsync`, `GET /invoicing/batches/{id}` 200 `Finished`: café `Invoiced` `FV-1-123` con `provider: { siigo, Siigo }`; norte `Invoiced` `FAKE-1` con `provider: { fake, Proveedor de pruebas }`; ferretería `Skipped` con `errorCode: "invoicing.invoice.no_connection"` y `provider: null`. En los bordes: una sola llamada a `/v1/invoices` de `FakeSiigoApi` y un solo envío en `FakeInvoicingProvider.Sent` | `invoicing_batches_mixed_create.json`, `invoicing_batches_mixed_get.json` |
| `AProviderThatDoesNotAnswerDoesNotStopTheOther` (**CA-2**, caracterización, `[Theory]` `"fake"` y `"siigo"`) | Tanda con el pedido del proveedor que falla **primero** y el del otro después. `"fake"`: `Provider.Answer = NoAnswer(Timeout, MayHaveLeft: true)` → norte `ToConfirm` con `errorCode: "invoicing.invoice.timeout"` y `provider` fake; café `Invoiced` `FV-1-123`. `"siigo"`: `FakeSiigoApi` contesta 500 en `/v1/invoices` (la misma señal de `TheErrorsKeepTheirStatusWithANeutralCode`: la factura queda por confirmar) → café `ToConfirm` con `provider` siigo; norte `Invoiced` `FAKE-1`. En los dos la tanda queda `Finished` | `invoicing_batches_fake_without_answer.json`, `invoicing_batches_siigo_without_answer.json` |
| `AnItemKeepsTheProviderItWasIssuedWithAfterTheCompanyMoves` (**CA-4**, caracterización) | Tanda mezclada drenada; después el café pasa a la conexión del ficticio (`AssignAsync(CafeCompany, fake.ConnectionId, expectedVersion: 1)`) y el norte a «Sin proveedor» (`PutProviderAsync(NorthCompany, null, "\"1\"")`, 200). `GET /invoicing/batches/{id}`: café sigue con `provider: { siigo, Siigo }` y norte con `{ fake, … }`; `GET /invoicing/batches`: la tanda sigue con `providers` `[siigo, fake]` | `invoicing_batches_after_company_moves.json` |

RED: `TheListNamesTheProvidersOfEachBatch` y `AnUnreadablePageIsAValidationError` dan 405/404 (la ruta `GET /` no existe), con la salida
literal de una filtrada. Cambio: `GET /` en `ElectronicInvoiceEndpoints`. Para las tres de caracterización, sabotajes:
`ABatchMixing…` y `AnItemKeeps…` → que `InvoiceBatchItemDto.From` resuelva el proveedor con una clave fija (`reader.ProviderRefOf("fake")`);
`AProviderThatDoesNotAnswer…` → que `InvoiceBatchWorker.ProcessNextAsync` devuelva `false` cuando el pedido procesado no quedó
`Invoiced` (la pasada se corta tras el primero: el segundo queda `Pending` y la tanda `InProgress`).

En la misma tarea, en `ElectronicInvoicesApiTests.AssertForbiddenAsync`: `(HttpMethod.Get, batches, null)` se suma a las rutas (once), así
`WithoutTheIssuePermissionItIsForbidden` y `AnotherTenantsRouteIsForbidden` cubren la lista (403, nunca 404). Su RED es el mismo 404/405.

**Tarea 2.3: la lista vieja no cambia.** En `ElectronicInvoicesParityApiTests`:

- `TheBatchListIsTheSame`: tras `IssueAsync`, `GET /siigo/invoice-batches` y `GET /invoicing/batches` 200; `AssertSameAsLegacy` (que ahora
  también quita `providers` en `ToLegacy`) da igual; la nueva trae `providers: [{ key: "siigo", name: "Siigo" }]` y la vieja no trae el
  campo.

RED: 404/405 si se corre antes de 2.2; si 2.2 ya está, la primera ejecución sale roja porque `ToLegacy` todavía no quita `providers` (se
pega literal) y el cambio es esa línea del helper. Nunca se toca la ruta vieja.

**Tarea 2.4: cierre del bloque.** Sin pruebas nuevas: corren una vez completas `MultiProviderInvoiceBatchesApiTests`,
`ElectronicInvoicesApiTests`, `ElectronicInvoicesParityApiTests`, `SecondProviderInvoicingTests`, `InvoiceProviderPinningTests` y, de
Siigo, `SiigoInvoiceBatchApiTests` (la lista vieja, sin tocar sus aserciones), más `PermissionPolicyCoverageTests` e `InvoicingLayerTests`.
Después, documentación: `README.md` y `.claude/rules/invoicing.md` (§5), en un commit `docs:` aparte.

**Cobertura:** CA-1 → 2.2 (`ABatchMixing…`, `TheListNames…`); CA-2 → 2.2 (`AProviderThatDoesNotAnswer…`, los dos sentidos); CA-3 → 1.2,
2.2 (`ABatchMixing…`: la ferretería `Skipped` y la tanda `Finished`); CA-4 → 1.1 (la regla de la fila), 2.2 (`AnItemKeeps…`). Lo que no
cambia: 2.3 (la lista vieja) y el tope de 50 (`CreateInvoiceBatchValidator`, sin cambios, ya probado).

**Evidencia** (la dejan las pruebas de 2.2 al correr, en `<raíz del worktree>/TestResults/evidencia/`, contrato de
`qcode-dev-ai/docs/evidencia.md` por `ApiEvidence.WriteAsync`): `invoicing_batches_list.json`, `invoicing_batches_list_validation.json`,
`invoicing_batches_mixed_create.json`, `invoicing_batches_mixed_get.json`, `invoicing_batches_fake_without_answer.json`,
`invoicing_batches_siigo_without_answer.json`, `invoicing_batches_after_company_moves.json`. En la `[Theory]` cada caso deja el suyo (el
nombre lleva el caso).

## 7. Atajos prohibidos

- `providers` leído de la asignación vigente de la empresa, o de Companies; o el `provider` de un ítem sacado de algo que no sea su fila.
- Una columna o migración nueva para guardar el proveedor en el ítem o en la tanda.
- Publicar la lista despachando `ListSiigoInvoiceBatchesQuery` o cualquier fachada vieja; tocar `SiigoEndpoints`,
  `SiigoInvoicingGateway` o una aserción de `Modules.Siigo.IntegrationTests` para que la paridad cuadre.
- Validar, agrupar o partir la tanda por proveedor en `CreateInvoiceBatchHandler`, o subir o tocar el tope de 50.
- Escribir «siigo» en `src/Modules/Invoicing` o comparar `ProviderKey == "siigo"`; un caso especial para el proveedor ficticio dentro de
  Invoicing.
- Calcular `providers` con una consulta por tanda (N+1) o una segunda lectura de filas aparte de la de la página.
- Que un error de un pedido frene la tanda (`throw` desde el ejecutor o el worker) para «simplificar» la prueba de CA-2.
- Pruebas tautológicas (el esperado calculado con `reader.ProviderRefOf` o con la misma regla del DTO) o con dobles fuera del borde
  (sólo `IInvoicingProvider`, `FakeSiigoApi`, el reloj y, en el ejecutor, el despachador como ya hacen sus vecinas).
- Dejar commiteado un sabotaje, o saltarse el rojo de una prueba de caracterización.
- Saltarse el RED o escribir la prueba después del código.
- Evidencia tomada a mano.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

Decisiones tomadas en este spec (no se reabren sin motivo escrito): la lista despacha `ListInvoiceBatchesQuery` en el grupo `batches` que
ya exige `invoicing.invoice.issue`; `providers` sale de las filas enlazadas, en el orden de los ítems y sin repetir clave; la lista carga las
filas de todos los ítems con factura en una consulta; sin migraciones; ningún cambio en crear, procesar ni leer el detalle de una tanda.

Al criterio del implementador:

- La forma exacta de la sobrecarga de siembra de 2.1 (nombre, si reutiliza el cliente por id o por otro dato del pedido), mientras no
  repita producto ni cliente y la de hoy siga igual.
- El sabotaje exacto de cada prueba de caracterización, nombrado en el cierre.
- Los nombres de los helpers de prueba (`AssertNoProviderCodes`, el `Setup`) y si las respuestas de Siigo se comparten con
  `ElectronicInvoicesParityApiTests` o se copian en el `Setup` nuevo.
- Si el código de la fila del caso `"siigo"` de `AProviderThatDoesNotAnswer…` se afirma además del estado (lo dice la corrida; si no es
  `ToConfirm`, es hallazgo y se nombra en el cierre).
- Si `ValidationErrorKeys.snapshot.txt` o `PermissionPolicyCoverageTests` piden cambio (lo dicen las pruebas).

**Requiere autorización del owner** (se registra en el cierre, no bloquea, decisión del 2026-12-06): ninguna prueba de
`tests/ArchitectureTests/` se modifica a propósito; sin referencias nuevas entre módulos.

Riesgo: bajo (una ruta de lectura y un campo nuevo en un DTO que la ruta vieja no copia; el resto son pruebas de lo que ya existe).
