# 936 - Pedidos: el carácter NUL en `clientCuc` y `orderNumber`

- **Tarjeta:** 936 (`[backend]`) · **Viene de:** https://trello.com/c/wXj00x0V (934)
- **Rama:** `fix/orders-nul-filters-936`
- **Spec de origen:** `docs/superpowers/specs/2026-12-30-orders-client-name-filter-934-design.md`

## 1. Qué y por qué

`GET /orders` y `POST /orders/export` con `clientCuc=%00` u `orderNumber=%00` llevan el texto como parámetro hasta Postgres, que rechaza
el carácter NUL (`22021`), y probablemente responden 500. En la 934 se reprodujo y corrigió con `clientName`; con estos dos **no se ha
reproducido**: se dedujo leyendo el código. El RED de cada prueba lo confirma o lo desmiente.

Criterios de aceptación, copiados de la tarjeta (la numeración es de este spec):

- **CA-1.** Una prueba HTTP por parámetro reproduce primero el 500, o demuestra que no ocurre.
- **CA-2.** `GET /orders` con NUL en `clientCuc` u `orderNumber` responde 200 con cero pedidos y `total` 0.
- **CA-3.** `POST /orders/export` con NUL en cualquiera de los dos responde 422 `order.export.empty`.
- **CA-4.** Sin códigos de error nuevos, y las demás búsquedas por CUC y por número siguen igual.

Prototipo: ninguno

Necesidad: https://trello.com/c/M2uBYuMi

Evidencia: ninguna

## 2. Diseño

Regla, la misma de la 934: Postgres no puede guardar un NUL, así que un texto que lo tenga no coincide con nadie y no se manda como
parámetro. No cambian firmas, contrato, esquema ni migraciones.

| Capa | Pieza | Cambio |
| --- | --- | --- |
| `Modules.Customers.Infrastructure` | `CustomerRepository.SearchIdsByCucAsync` | La guarda pasa a `pattern is null \|\| pattern.Contains('\0')`: devuelve el conjunto vacío sin consultar |
| `Modules.Quotations.Infrastructure` | `OrderRepository.Filtered` | Dentro del `if (orderNumberPattern is not null)`: si el patrón contiene `'\0'`, `orders.Where(_ => false)`; si no, el `ILike` de hoy |

Cada guarda lleva un comentario corto con el porqué, como en `SearchIdsByNameOrBusinessNameAsync`.

**Un NUL nunca trae todos los pedidos.** En los dos `LikePattern`, `null` significa «no filtrar», así que `LikePattern` **no se toca**. Por
el lado del CUC, `OrderListing.ResolveClientIdsAsync` distingue `null` (no filtra) de vacío (ninguno); `"\0"` no es espacio en blanco,
de modo que se busca y vuelve vacío, también si se cruza con `clientName`.

**Quién queda cubierto por los dos cambios:**

- `Filtered` lo usan la página y su total (`SearchAsync`), `pendingWholesaleApprovals` (`CountAwaitingWholesaleApprovalAsync`),
  `AnyForExportAsync` y `ListForExportAsync`. Los cuatro dan cero.
- `SearchIdsByCucAsync` sólo llega a `OrderListing.ResolveClientIdsAsync` (por `QuotationCustomerLookup`), que usan la lista, el alta de
  la exportación y su procesador.
- La herramienta `search_orders` del copiloto usa `ListOrdersQuery` con `orderNumber`: queda corregida sin tocarla.

**Exportación.** `ExportOrdersHandler` llama a `AnyForExportAsync` antes de encolar: sin filas responde 422 `order.export.empty` y no
llega a `queue.Add`. Importa, porque los filtros se guardan en `export_jobs.filters`, que es `jsonb` y también rechaza el NUL (`\u0000`):
no puede haber trabajos guardados con uno y el procesador no cambia. El validador ya admite un CUC o un número sin fechas, y `"\0"` cuenta
como texto.

**Queda igual, a propósito** (mismo riesgo, sin reproducir, fuera de la tarjeta): las búsquedas del listado de clientes, el filtro de
cotizaciones por documento (`SearchIdsByIdentificationNumberAsync`) y por número (`QuotationRepository`), y los `LikePattern` de Catálogo,
Compañías, Proyectos y Tenancy.

`Decisión tomada: poner la guarda en cada repositorio, donde el texto se vuelve parámetro; alternativa: un validador que responda 422 validation.failed; se deshace con: quitar las dos guardas; fuente: los CA-2 y CA-3 piden 200 vacío y order.export.empty, y el commit 1c2c399c1 lo resolvió así para clientName.`

`Decisión tomada: Where(_ => false) en Filtered; alternativa: retornar vacío en cada uno de los cuatro métodos que lo usan; se deshace con: volver al ILike directo; fuente: OrderRepository.Filtered es el único punto común, y ConversationQueries.cs ya usa Where(_ => false) para «no encuentra nada».`

`Decisión tomada: convertir las dos pruebas de NUL de clientName en Theory por parámetro; alternativa: cuatro Fact copiados; se deshace con: separarlas de nuevo; fuente: las dos pruebas del commit 1c2c399c1 sólo cambiarían el nombre del parámetro, y atajos.md pide parametrizar en vez de copiar.`

Otras alternativas descartadas:

- **Camino corto: que `LikePattern` devuelva `null` con NUL.** Quita el filtro y trae todos los pedidos.
- **Quitar el NUL del texto y buscar el resto.** Buscaría algo que nadie pidió; con `%00` solo, el patrón vacío traería todo.
- **Atrapar el `22021`.** Arregla el síntoma, no la causa.
- **Un helper compartido para todos los `LikePattern`.** Amplía el alcance a otros módulos con comportamientos distintos.

## 3. Código a imitar

- `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/CustomerRepository.cs`, `SearchIdsByNameOrBusinessNameAsync`: la
  guarda y su comentario.
- `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/ConversationQueries.cs`, `AssignedFilter.Mine`: `Where(_ => false)`.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderListApiTests.cs`, `ListByAClientNameWithANulCharacterFindsNothing` y
  `ListByClientNameCountsOnlyItsPendingWholesaleApprovals` (pedido mayorista con `CreateWholesaleOrderAsync`).
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderExportApiTests.cs`, `ExportByAClientNameWithANulCharacterIsUnprocessable`.

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal de RED y GREEN; no inventar códigos de error; editar los `.cs` con la herramienta de edición;
  el implementador corre sólo la integración filtrada por nombre, nunca el gate; cada commit termina con la línea `Session:`.
- `.claude/rules/quotations-pos-catalog.md`: toda lectura de `quotations.orders` parte de `Live`. `Filtered` ya lo hace; no se cambia.
- `.claude/rules/customers.md`: la lista y la exportación comparten el punto del filtro. Es de clientes, pero el criterio es el mismo de
  `Filtered`. La búsqueda por nombre sin tildes (934) no se toca.
- `.claude/rules/pruebas-y-entorno-local.md`: estas pruebas usan `sharedHost.StartTestAsync()`, porque no corren el procesador ni tocan
  nada global; con Kiri, `-e DOCKER_HOST=npipe://./pipe/kiri` va antes de cualquier `--`.

## 5. Archivos

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/CustomerRepository.cs` | Modificar: guarda en `SearchIdsByCucAsync` |
| `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/OrderRepository.cs` | Modificar: rama de NUL en `Filtered` |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderListApiTests.cs` | Modificar: la prueba de NUL de la lista pasa a `Theory` |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderExportApiTests.cs` | Modificar: la prueba de NUL de la exportación pasa a `Theory` |

No se crean archivos.

## 6. Pasos

Los comandos corren desde el worktree. `<IT>` es
`tests/Modules/Quotations/Modules.Quotations.IntegrationTests/Modules.Quotations.IntegrationTests.csproj`.

1. **Pruebas primero, sin tocar `src`** (CA-1).
   - `ListByAClientNameWithANulCharacterFindsNothing` pasa a `[Theory] ListByATextFilterWithANulCharacterFindsNothing(string filter)`, con
     `[InlineData]` de `clientName`, `clientCuc` y `orderNumber`. Prepara un pedido con `CreateWholesaleOrderAsync` y comprueba que sin
     filtro la lista trae `Total` 1 y `PendingWholesaleApprovals` 1. Luego afirma que `?{filter}=%00` responde 200, sin `Items`, con
     `Total` 0 y `PendingWholesaleApprovals` 0.
   - `ExportByAClientNameWithANulCharacterIsUnprocessable` pasa a `[Theory] ExportByATextFilterWithANulCharacterIsUnprocessable(string
     filter)`, con los mismos tres valores. Afirma que `export?{filter}=%00`, sin fechas y con un pedido existente, responde 422
     `order.export.empty`.
   - Corre y guarda la salida:
     `dotnet test <IT> --filter "FullyQualifiedName~WithANulCharacter" -e DOCKER_HOST=npipe://./pipe/kiri`.
     Se espera `clientName` en verde y los otros cuatro casos en rojo por 500. Si uno no da 500, no se toca su código de producción: el
     caso se queda como prueba y se reporta.
2. **CUC** (CA-2, CA-3). Rojos: los dos casos `clientCuc`. Cambio: la guarda de `SearchIdsByCucAsync`. Mismo comando: `clientCuc` pasa a
   verde y `orderNumber` sigue en rojo. Commit con las pruebas de `clientCuc`:
   `fix(customers): treat a CUC with a NUL character as matching nobody (936)`.
3. **Número** (CA-2, CA-3). Rojos: los dos casos `orderNumber`. Cambio: la rama de NUL en `Filtered`. Mismo comando: los seis casos en
   verde. Commit con los `[InlineData]` de `orderNumber`, para que ningún commit quede en rojo:
   `fix(quotations): treat an order number with a NUL character as matching no order (936)`.
4. **Lo demás sigue igual** (CA-4). No hay prueba nueva: lo cubren las que ya existen, que deben quedar en verde sin editarlas.
   - `dotnet test <IT> --filter "FullyQualifiedName~ListFiltersByClientCuc|FullyQualifiedName~ListFiltersByOrderNumberAsPartialText|FullyQualifiedName~ListCombinesClientNameAndCuc|FullyQualifiedName~ExportByOrderNumberNeedsNoDates" -e DOCKER_HOST=npipe://./pipe/kiri`
   - `dotnet test tests/Modules/Customers/Modules.Customers.IntegrationTests/Modules.Customers.IntegrationTests.csproj --filter "FullyQualifiedName~TheCucOfAMergedFindsTheSurvivorsOrdersToo" -e DOCKER_HOST=npipe://./pipe/kiri`

## 7. Atajos prohibidos

- Devolver `null` desde `LikePattern` cuando hay NUL, o limpiar el NUL del texto.
- Un `catch` de `PostgresException` 22021, o un caso especial en `ApiExceptionHandler`, el endpoint o el handler.
- Un código de error o un validador nuevo.
- Escribir el arreglo antes de ver el 500, o dar el RED por hecho porque la 934 lo vio con `clientName`.
- Probar con un doble del repositorio: el error lo da Postgres, así que la prueba va por HTTP contra la base real.
- Arreglar de paso las búsquedas que «quedan igual».

## 8. Lo que queda al criterio del implementador

- El texto exacto de los comentarios y los nombres de las variables locales.
- Escribir la rama de `Filtered` como ternario o como `if`/`else`.
