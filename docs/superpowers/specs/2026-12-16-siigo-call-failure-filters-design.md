# Siigo: los filtros de las llamadas fallidas viajan en un solo tipo por la fachada vieja

- Fecha: 2026-12-16
- Tarjeta: 527 — «[backend] Deuda: filtros de las llamadas fallidas agrupados en la fachada de Siigo» (https://trello.com/c/dwgcP3Zp)
- Rama: `feature/siigo-call-failure-filters` (worktree `qep-backend-worktrees/siigo-call-failure-filters`, desde `develop` `db05689a7`)
- Spec de origen: [`2026-12-16-llamadas-fallidas-de-facturacion-design.md`](2026-12-16-llamadas-fallidas-de-facturacion-design.md)
  (tarjeta 509, que fijó la firma de hoy)
- Estado: plan cerrado (los specs no piden aprobación, decisión del owner del 2026-12-06)

## 1. Qué y por qué

Copia literal del pedido (tarjeta):

> Deuda. Viene de https://trello.com/c/F05jHfjR. Necesidad: https://trello.com/c/5uc6XOmg.
> Pendiente: los seis filtros de texto de las llamadas fallidas viajan sueltos por la fachada vieja (posible grupo de datos): juntarlos
> en un tipo — `src/Modules/Siigo/Modules.Siigo.Application/SiigoPorts.cs` (`ISiigoInvoicing.ListCallFailuresAsync`) y
> `src/Bootstrapper/SiigoInvoicingGateway.cs`. No se hizo porque cambia la firma que fija el plan. Si la tarjeta
> https://trello.com/c/S4DrND1u (retirar rutas viejas de Siigo, bloqueada, no tomada) retira antes la ruta vieja, el pendiente desaparece.

Criterios de aceptación:

- `ISiigoInvoicing.ListCallFailuresAsync` recibe el tenant, **un solo tipo** con los seis filtros (`operation`, `status`, `from`, `to`,
  `page`, `pageSize`) y el `CancellationToken`. La tarjeta S4DrND1u sigue bloqueada y sin tomar, así que la fachada existe y se cambia.
- `GET /api/v1/tenants/{tenantId}/siigo/call-failures` responde igual: mismos parámetros, mismos campos, mismos 403 y 422 con el mapa
  `errors` y las mismas claves de campo.

Prototipo: ninguno.
Necesidad: https://trello.com/c/5uc6XOmg.
Evidencia: ninguna — no cambia contrato HTTP ni pantalla; la ruta queda amarrada por `SiigoCallFailuresApiTests`.

## 2. Diseño

- **Capa y módulo:** puerto de Siigo en `Modules.Siigo.Application` (`ISiigoInvoicing`, la fachada vieja) y su adaptador en Bootstrapper
  (`SiigoInvoicingGateway`). El handler `ListSiigoCallFailuresHandler` arma el tipo; el endpoint, la query, el validador y el
  `ApiExceptionHandler` no cambian.
- **Patrón:** el registro de filtros de lista que el repo ya usa entre capas (`PosSaleFilter`, `CashSessionFilter`, `ShopifyOrderFilter`):
  un `sealed record SiigoCallFailureFilter(string? Operation, string? Status, string? From, string? To, string? Page, string? PageSize)`
  en `Modules.Siigo.Application.CallFailures`. Va **sin** `TenantId` porque el puerto ya lo recibe aparte, como sus demás métodos.
  Los nombres son los de la ruta y de `ListInvoicingCallFailuresQuery` (`From`/`To`); hoy el puerto dice `since`/`until`, que no
  aparece en ningún otro lado. `Operation` es el nombre canónico de `SiigoCallOperation` (lo normaliza el handler, como hoy).
- **Descartado:**
  - Pasar `ListSiigoCallFailuresQuery` al puerto: llevaría la operación sin normalizar y el tenant duplicado, y ataría el puerto a un
    mensaje del dispatcher.
  - Filtros tipados (`int?`, `DateTimeOffset?`): `ListInvoicingCallFailuresQuery` recibe texto y vuelve a validar; parsear en Siigo
    duplicaría la lectura y cambiaría qué falla dónde.
  - Esperar a S4DrND1u (retirar la ruta): está bloqueada y no es de esta tarjeta.
  - Cambiar la query o el validador: sus campos son las claves del 422 (`ValidationErrorKeys.snapshot.txt`) y moverlos cambiaría contrato.

## 3. Código a imitar

- `SiigoCallFailureFilter`: `src/Modules/Pos/Modules.Pos.Application/PosListFilters.cs` (record de filtros con `<param>` en la doc).
- Prueba del adaptador: `tests/Bootstrapper/Bootstrapper.UnitTests/InvoicingBatchItemInvokerTests.cs` (dobles de `IRequestDispatcher`
  privados de la clase, `IssuedDispatcher`) y `SiigoInvoicingGatewayTranslationTests.cs` (mismo proyecto, ya entra a lo `internal`).

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: las APIs son BFF y el 422 lleva el mapa `errors`; aquí no se toca la forma, sólo la firma interna.
- `.claude/rules/siigo.md` (paths `src/Modules/Siigo/**`, `src/Bootstrapper/SiigoInvoicingGateway.cs`): las rutas viejas responden desde
  Invoicing por `SiigoInvoicingGateway`; el puerto recibe y devuelve sólo tipos de Siigo (`SiigoLayerTests`: Siigo no referencia
  Invoicing).
- `.claude/rules/invoicing.md`: la lista de fallas y su filtro por proveedor son de `ListInvoicingCallFailuresQuery`; no cambia.
- `CLAUDE.md` § Gotchas: editar los `.cs` con la herramienta de edición (sin mojibake ni BOM nuevo); un `dotnet build | tail` no es
  evidencia del exit code.

## 5. Archivos

- `src/Modules/Siigo/Modules.Siigo.Application/CallFailures/SiigoCallFailureFilter.cs` (nuevo): el record y su doc.
- `src/Modules/Siigo/Modules.Siigo.Application/SiigoPorts.cs` (cambia): `ListCallFailuresAsync(Guid tenantId, CallFailures.SiigoCallFailureFilter
  filter, CancellationToken cancellationToken)` y su `<summary>`.
- `src/Modules/Siigo/Modules.Siigo.Application/CallFailures/ListSiigoCallFailures.cs` (cambia): el handler arma el filtro con la operación
  canónica y lo pasa.
- `src/Bootstrapper/SiigoInvoicingGateway.cs` (cambia): lee el filtro y arma `ListInvoicingCallFailuresQuery` con la clave de Siigo.
- `tests/Bootstrapper/Bootstrapper.UnitTests/SiigoInvoicingGatewayCallFailuresTests.cs` (nuevo): el filtro llega entero a Invoicing.
- Sin cambio y en verde: `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoCallFailuresApiTests.cs`,
  `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` (no se regenera: la query y el validador no cambian).

## 6. Pasos

1. **RED — `SiigoInvoicingGatewayCallFailuresTests.TheFilterReachesTheInvoicingListWithTheSiigoProvider`.** Construye
   `SiigoInvoicingGateway` con un `IRequestDispatcher` privado que guarda la query que recibe y devuelve una
   `InvoicingCallFailurePageDto` vacía, y un `IInvoiceBatchRepository` que lanza `NotSupportedException`. Llama
   `ListCallFailuresAsync(tenant, new SiigoCallFailureFilter("InvoiceCreate", "502", "2026-12-01", "2026-12-15T23:59:59-05:00", "2",
   "25"), ct)` y afirma, con literales, que la `ListInvoicingCallFailuresQuery` capturada lleva `TenantId` = tenant, `Provider` = `"siigo"`
   y cada filtro en su campo (`Operation`, `Status`, `From`, `To`, `Page`, `PageSize`). Evidencia del RED: la salida del build con
   `CS0246` por `SiigoCallFailureFilter` (fallo de compilación: sin contenedores).
2. **GREEN — el tipo y la firma.** Crea `SiigoCallFailureFilter.cs`, cambia la firma en `SiigoPorts.cs` y en `SiigoInvoicingGateway`
   (mismo `Translating`, mismo mapeo de la página), y en `ListSiigoCallFailuresHandler` pasa
   `new SiigoCallFailureFilter(operation, query.Status, query.From, query.To, query.Page, query.PageSize)`. Corre el paso 1 en verde y
   `dotnet build src/Api` sin errores `CS`.
3. **La ruta responde igual (criterio 2).** Sin prueba nueva: la amarran las que ya existen. Corre filtrado
   `Modules.Siigo.IntegrationTests` con `--filter "FullyQualifiedName~SiigoCallFailuresApiTests"` (motor Kiri,
   `-e DOCKER_HOST=npipe://./pipe/kiri`), en verde: filtros por operación, estado y fechas, paginado, página enorme, 422 con su campo,
   fecha sin hora como UTC, sólo las de Siigo, nombres de campo viejos, 403 y 404. Corre también `ArchitectureTests` (capas de Siigo y
   `ValidationErrorKeyTests` sin regenerar el snapshot).

## 7. Atajos prohibidos

- Pasar `null!` por el `IInvoiceBatchRepository` del adaptador en la prueba: va un doble mínimo que lanza.
- Meter `TenantId` en el filtro o pasar la query del dispatcher al puerto «para ahorrarse un tipo».
- Tipar los filtros o mover la validación al adaptador: duplica la de Invoicing y cambia el 422.
- Renombrar los campos de `ListSiigoCallFailuresQuery` o regenerar `ValidationErrorKeys.snapshot.txt`.
- Una prueba que compare la query capturada con otra armada con el mismo código del adaptador (tautológica): los valores esperados son
  literales.
- Tocar el resto de `ISiigoInvoicing` (`ListBatchesAsync` también lleva `page`/`pageSize` sueltos): fuera de la tarjeta.

## 8. Lo que queda al criterio del implementador

- El nombre del doble del dispatcher y si el doble del repositorio vive en el mismo archivo de prueba.
- La redacción de la doc del record y del `<summary>` del puerto (tuteo, que diga que los valores llegan como texto y ya validados).
- Si el paso 1 y el 2 van en un commit (`refactor(siigo): …`) o en dos (`test` + `refactor`).
