# Compras: deuda de la revisión de productos (tarjeta 686) — diseño

Repo: `qep-backend` · Rama: `chore/review-debt-686` · Base: `develop` `dd6698973` · Tarjeta: 686 `[backend]`.
Spec de origen: [`619`](2026-12-22-purchases-product-review-619-design.md), mergeado en `d6daf5dd5`.

Risk: bajo. Cambia un solo comportamiento: un `split` con más de 200 movimientos responde 422. Lo demás es refactor y pruebas. Sin ruta, permiso ni
código de error nuevo, sin migración y sin cambio de arquitectura.

## 1. Qué y por qué

Hallazgos de la revisión de la 619 que quedaron para después. Los pendientes de la tarjeta:

1. `moves[]` de `POST /product-reviews/{variantId}/split` no tiene tope y los repetidos se buscan de forma cuadrática (`moves.Take(index).Any(...)`).
2. El mismo `array_agg(… ORDER BY …) FILTER (…)` está cuatro veces en `ListUnlinkedSourcesAsync`, y su condición una quinta en el `HAVING`.
3. `ProductReviewResolver.CreateProductAsync` repite el `try/catch` de `LinkPurchaseOrderLine.cs`; sólo cambia el campo.
4. `ConfirmProductReviewHandlerTests` y `SplitProductReviewHandlerTests` repiten el armado del resolutor, `Context` y `PendingSource`.
5. Las pruebas de `confirm` y `split` por HTTP siembran dos productos y afirman que queda el otro; la 619 (§ 6, B3 y C5) pedía «la lista queda en 0».

**Criterios de aceptación (copiados de la tarjeta):**

- **CA-1:** un `split` con más movimientos que el tope responde 422 `validation.failed` con el mapa `errors`, sin recorrer la lista completa; la prueba
  lo demuestra.
- **CA-2:** `ListUnlinkedSourcesAsync` evalúa la condición de líneas recibidas una sola vez y sus pruebas de persistencia siguen en verde.
- **CA-3:** existe un único lugar que traduce `OwnCodeTaken` a `OwnCodeTakenException`, pruebas en verde.
- **CA-4:** las pruebas de confirm y split comparten un fixture, en verde.
- **CA-5:** una prueba que, tras resolver el único producto pendiente, afirma total = 0.

Prototipo: ninguno
Necesidad: https://trello.com/c/Q0NadTgn
Evidencia: API

Archivo de evidencia: `ProductReviews_separar_tope_422.json` (CA-1).

Decisiones pendientes del owner: ninguna.

## 2. Diseño

Todo vive en el módulo Purchases. Sin términos nuevos.

### 2.1 Tope de `moves` y repetidos (CA-1) — Application, validador de FluentValidation

**Tope: 200.** Constante `SplitProductReviewCommand.MaxMoves = 200`, con el mismo valor que `PurchaseOrder.MaxLines` y el tope de página de la lista.
Un movimiento es un origen (proveedor y producto suyo) de **un solo** producto propio, así que 200 queda muy por encima de un caso real. Es
constante propia: el tope de líneas de una orden y éste pueden cambiar por separado.

**Clave: `moves`**, la que ya usa «al menos uno». El cuerpo es `errors["moves"]` con «A split cannot have more than 200 moves.» (el número sale de la
constante).

`SplitProductReviewValidator` queda así:

```csharp
RuleFor(command => command.Moves)
    .Cascade(CascadeMode.Stop)
    .NotEmpty()
    .Must(moves => moves!.Count <= SplitProductReviewCommand.MaxMoves)
    .WithMessage($"A split cannot have more than {SplitProductReviewCommand.MaxMoves} moves.");
When(
    command => command.Moves is not { Count: > SplitProductReviewCommand.MaxMoves },
    () =>
    {
        // NotNull por elemento, los repetidos (Custom con HashSet) y ProductReviewMoveValidator.
    });
```

- `Cascade(Stop)` sólo detiene las validaciones de **su** regla. Lo que detiene a las demás es el `When`.
- **Repetidos:** una regla `RuleFor(command => command.Moves).Custom(...)` con un `HashSet<(Guid SupplierId, Guid SupplierVariantId)>`, una sola
  pasada. Conserva lo de hoy: falla desde la segunda aparición, en `Moves[i]`, con «The same source cannot be moved twice.»; una lista nula y un
  movimiento nulo se saltan (tienen su regla); dos movimientos con ids vacíos sí cuentan como repetidos. `IsFirstOfItsSource` se borra.
- El `command?.VariantId` del `SetValidator` se queda: lo pide el recorrido de `ValidationErrorKeyTests`.

**Efecto en `ValidationErrorKeys.snapshot.txt`, corrigiendo la tarjeta.** El snapshot tiene una línea por regla, no por condición. El tope va en la
regla de `NotEmpty`, que ya está, y no agrega línea. La que cambia es la de los repetidos, que pasa de `RuleForEach` a `RuleFor`: en
`SplitProductReviewValidator | .` quedan **dos** líneas `moves` y **dos** `moves[]` (hoy una y tres). Las claves que ve el cliente no cambian: los
repetidos siguen saliendo en `moves[i]`.

**Alternativas descartadas**
- *Corto: sólo `.Must(Count <= …)`, como `PurchaseOrderWriteRules`.* Las demás reglas recorrerían igual toda la lista; no cumple CA-1.
- *`ClassLevelCascadeMode = Stop`.* Cambia el contrato: un cuerpo con dos errores distintos dejaría de traerlos juntos.
- *`DependentRules`.* Las reglas dependientes no salen en el descriptor: desaparecerían del snapshot y nadie vigilaría sus claves.
- *Tope en el resolutor o el dominio.* La forma del cuerpo la decide el validador, que da el campo.

### 2.2 `ListUnlinkedSourcesAsync` (CA-2) — Infrastructure, SQL en el repositorio

Misma firma, mismo `UnlinkedSourceRow` y mismos parámetros. La sentencia pasa a tres CTE:

```sql
WITH matched AS (
    -- el FROM, los JOIN y el WHERE de hoy, una fila por línea
    SELECT l.variant_id, o.supplier_id, l.supplier_variant_id, p.variant_id AS link_variant_id, l.created_in_catalog,
           o.created_at, o.id AS order_id, l.ordinal, o.status, l.confirmed_quantity,
           l.code, l.name, o.currency::text AS currency, l.confirmed_unit_cost
    FROM … WHERE …),
latest_purchase AS (
    SELECT DISTINCT ON (variant_id, supplier_id, supplier_variant_id)
           variant_id, supplier_id, supplier_variant_id, code, name, currency, confirmed_unit_cost
    FROM matched
    WHERE status IN ('Confirmed', 'Received') AND confirmed_quantity > 0
    ORDER BY variant_id, supplier_id, supplier_variant_id, created_at DESC, order_id DESC, ordinal DESC),
origins AS (
    SELECT variant_id, supplier_id, supplier_variant_id, link_variant_id,
           bool_or(created_in_catalog) AS created, min(created_at) AS first_ordered_at
    FROM matched
    GROUP BY variant_id, supplier_id, supplier_variant_id, link_variant_id)
SELECT … FROM origins JOIN latest_purchase USING (variant_id, supplier_id, supplier_variant_id)
```

Por qué da lo mismo:

- **El `JOIN` interno reemplaza al `HAVING`:** un origen sin ninguna línea comprada no está en `latest_purchase`. La condición queda escrita y
  evaluada en un solo sitio.
- **`Created` y `FirstOrderedAt` siguen mirando todas las líneas**, también las canceladas: salen de `origins`, que no filtra.
- **No se multiplican filas:** `IX_supplier_products_tenant_supplier_variant` es único por tenant, proveedor y producto del proveedor, así que cada
  terna tiene un solo `link_variant_id`. Las tres columnas del `USING` no son nulas (dos las filtra el `WHERE`; `supplier_id` es de la orden).
- **Nulos:** `confirmed_quantity` nula no cumple el `WHERE`, igual que en el `FILTER`; un `confirmed_unit_cost` nulo de la última compra sigue viajando
  nulo.
- **El orden de las filas no importa:** hoy tampoco hay `ORDER BY`, y `ProductReviewReader` ordena.

El comentario de arriba del método se reescribe, porque describe el `array_agg` y el `HAVING`.

**Alternativas descartadas**
- *Corto: `CROSS JOIN LATERAL (SELECT … AS purchased)`.* Escribe la condición una vez, pero deja los cuatro `array_agg` con su orden y su `FILTER`.
- *Interpolar el fragmento en C#.* `SqlQuery` convertiría el texto en parámetro, y la condición se seguiría evaluando cinco veces.
- *LINQ.* La 619 eligió SQL para esta consulta; cambiarlo no es de esta tarjeta.

### 2.3 Un solo traductor de `OwnCodeTaken` (CA-3) — Application, guarda estática que recibe el puerto

Archivo nuevo `OwnProductCreation.cs`:

```csharp
internal static class OwnProductCreation
{
    public static Task<PurchasesCatalogEntry> CreateAsync(
        IPurchasesCatalogWriter catalogWriter, PurchasesCatalogDraft draft, string codeField, CancellationToken cancellationToken);
}
```

Llama a `CreateVariantAsync` y convierte la `DomainException` con código `PurchasesErrorCodes.OwnCodeTaken` en
`OwnCodeTakenException(codeField, exception)`. Conserva la excepción interna y deja pasar cualquier otra.

- `LinkPurchaseOrderLineHandler` lo llama con `OwnCodeTakenException.CodeField`; `ProductReviewResolver`, con `CodeFieldOf(index)`. Los dos `catch`
  desaparecen. Los `CreateProductAsync` privados pueden quedar sólo armando el `PurchasesCatalogDraft`.
- **Dos sitios parecidos no se tocan, porque no hacen esa traducción.** `WholesaleOrderEventApplier.CreatePendingProductAsync` atrapa el código para
  **reintentar** con uno libre. `PurchasesUnitOfWork` traduce la violación de un índice de Compras (`DbUpdateException`), y eso va en
  Infrastructure.
- Los `throw new OwnCodeTakenException(...)` que siguen a `codes.TakenAsync` tampoco: son la consulta previa, sin excepción que traducir.

**Alternativas descartadas**
- *Corto: dejar los dos `catch`.* Es la duplicación que la tarjeta quita.
- *Traducir en el adaptador de `IPurchasesCatalogWriter`.* No conoce el campo, y rompería el reintento de `WholesaleOrderEventApplier`.
- *Un servicio inyectado.* No tiene estado; sumaría un colaborador a dos constructores y un registro en Bootstrapper.

### 2.4 Fixture de las pruebas de resolver (CA-4) — pruebas unitarias

Clase `ProductReviewFixture` (`internal sealed`), una instancia por prueba (`private readonly ProductReviewFixture _fixture = new();`):

- Propiedades con los dobles de hoy: `Catalog`, `Links`, `Orders`, `UnitOfWork`, `Audit`, `Writer`, `Started`, `Suppliers`, `Wholesale`, `Images`.
- `TenantId` y `Now`, los de `PurchaseOrderTestData`.
- `Context(Guid? tenantId, string[] permissions)`: sin permisos, `purchases.order.manage`.
- `Resolver(FakeExecutionContext context, IPurchasesProductImages? images = null)`.
- `PendingSource(...)`, con la firma de `SplitProductReviewHandlerTests`, que ya cubre la de `confirm`.

Cada clase conserva su `Handler`, su `RunAsync` y lo que es sólo suyo (`MoveTo`, `ConfirmedOrderWith`, `CommitAwareImages`).

**Alternativas descartadas**
- *Clase base abstracta.* Obliga a heredar para compartir datos y esconde de dónde sale cada doble.
- *`IClassFixture`.* Comparte la instancia entre pruebas: los dobles acumulan estado y se contaminarían.
- *Incluir `ListProductReviewsHandlerTests`.* Arma otro handler, sin el resolutor; no es la duplicación de la tarjeta.

### 2.5 Lista en 0 (CA-5) — pruebas de integración

`ProductReviewApiTests` gana una siembra con un solo producto pendiente. `SeedAsync` se parte: la primera mitad (los dos mayoristas y el producto
compartido) sale a `SeedSharedAsync`, y `SeedAsync` la llama y agrega «Guante vinilo». Las pruebas de hoy no cambian.

*Descartado, el corto: cambiar las aserciones de las dos pruebas actuales.* Se perdería que resolver un producto no saca a los demás.

## 3. Código a imitar

| Pieza | Archivo |
|---|---|
| Tope con `Cascade(Stop)` y constante en el comando | `src/Modules/Customers/Modules.Customers.Application/BulkDeleteCustomers.cs` |
| Repetidos con `Custom` y `HashSet` | `src/Modules/Purchases/Modules.Purchases.Application/PurchaseOrderWriteRules.cs` |
| Reglas dentro de `When` | `src/Modules/Purchases/Modules.Purchases.Application/SupplierProductTargetRules.cs` |
| CTE en `SqlQuery` | `src/Bootstrapper/SupportThreadFeed.cs` |
| `DISTINCT ON` en un repositorio | `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/OutboundRepositories.cs` (`FindPickingBinsAsync`) |
| Guarda estática que recibe el puerto | `src/Modules/Purchases/Modules.Purchases.Application/LinkedSupplierGuard.cs` |
| Datos compartidos por las pruebas unitarias | `tests/Modules/Purchases/Modules.Purchases.UnitTests/PurchaseOrderTestData.cs` y `LinkedPurchasesFakes.cs` |
| Prueba HTTP con evidencia | `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/ProductReviewApiTests.cs` (`AnInvalidMoveIs422OnItsField`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con evidencia literal, no inventar, commits con la línea `Session:`.
- `CLAUDE.md` § Convenciones del backend: el validador da el campo del 422; ningún status se arma a mano; los errores de base se traducen en
  Infrastructure.
- `CLAUDE.md` § Verificación y § Ejecución de planes: integración filtrada por nombre; el gate no lo corre el implementador; un implementador y una
  revisión por bloque.
- `CLAUDE.md` § Gotchas generales: los `.cs` se editan con la herramienta de edición; el código de salida del build no se lee detrás de un pipe.
- `.claude/rules/mayorista-compras.md`: qué se revisa vive sólo en `ProductReviewReader` y cómo se resuelve sólo en `ProductReviewResolver`; el orden
  de candados y de guardas no cambia.
- `.claude/rules/pruebas-y-entorno-local.md`: motor de contenedores y `DOCKER_HOST` en Windows.
- `.claude/rules/sql-entre-modulos.md` no aplica: la consulta sólo lee tablas de `purchases`.

## 5. Archivos

**Producción**

| Archivo | Cambio |
|---|---|
| `src/Modules/Purchases/Modules.Purchases.Application/SplitProductReview.cs` | `MaxMoves`, el validador de 2.1 y su comentario XML (nombra el tope) |
| `src/Modules/Purchases/Modules.Purchases.Application/OwnProductCreation.cs` | **Nuevo.** Crea el producto propio y traduce el código en uso al campo que recibe |
| `src/Modules/Purchases/Modules.Purchases.Application/LinkPurchaseOrderLine.cs` | Usa `OwnProductCreation`; sale su `catch` |
| `src/Modules/Purchases/Modules.Purchases.Application/ProductReviewResolver.cs` | Usa `OwnProductCreation`; sale su `catch` |
| `src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchaseOrderRepository.cs` | La sentencia de `ListUnlinkedSourcesAsync` y su comentario |

**Pruebas**

| Archivo | Cambio |
|---|---|
| `tests/Modules/Purchases/Modules.Purchases.UnitTests/ProductReviewFixture.cs` | **Nuevo.** El fixture de 2.4 |
| `tests/Modules/Purchases/Modules.Purchases.UnitTests/ConfirmProductReviewHandlerTests.cs` | Usa el fixture |
| `tests/Modules/Purchases/Modules.Purchases.UnitTests/SplitProductReviewHandlerTests.cs` | Usa el fixture; pruebas del tope y de la carrera del código |
| `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/ProductReviewPersistenceTests.cs` | Prueba de caracterización de la última compra |
| `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/ProductReviewApiTests.cs` | `SeedSharedAsync`, el 422 del tope y la lista en 0 |
| `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` | Una línea `moves[]` de `SplitProductReviewValidator` pasa a `moves` |

**Documentación**

| Archivo | Cambio |
|---|---|
| `README.md` | Fila de `…/split`: «más de 200 movimientos» entre los `422`, en `errors["moves"]` |
| `.claude/rules/mayorista-compras.md` | En la entrada de la 619: el tope y que `OwnProductCreation` es el único traductor de `OwnCodeTaken` |

`docs/estado.md` no se toca en la rama: se actualiza en `develop` al mergear.

## 6. Pasos

Dos bloques; cada paso es un commit. Los pasos 1, 3 y 4 son refactor: su prueba es de **caracterización**, pasa antes y después, y la evidencia son
las dos salidas literales. No se fabrica un RED donde el comportamiento no cambia.

### Bloque 1 — Application y unitarias

**Paso 1. Fixture (CA-4).**
- *Prueba primero:* no nace ninguna. La red son las 7 de `ConfirmProductReviewHandlerTests` y las 11 de `SplitProductReviewHandlerTests`, corridas
  antes y después, sin cambiar qué afirman.
- *Cambio:* `ProductReviewFixture`; las dos clases lo usan y pierden sus dobles, `Context`, `Resolver` y `PendingSource`.

**Paso 2. Tope y repetidos (CA-1).** En `SplitProductReviewHandlerTests`:
- `TooManyMovesAreRejectedWithoutReadingThem`: 201 movimientos (número literal) del **mismo** origen, en un `IReadOnlyList<ProductReviewMove>` de prueba
  que cuenta los elementos leídos por indexador o enumerador. Afirma `ValidationException` con `Moves` como **única** clave, a lo sumo **un**
  elemento leído (`NotEmpty` puede mirar el primero) y ninguna transacción abierta. RED: hoy lee toda la lista y falla en `Moves[1]`, `Moves[2]`…
- `TheMaximumOfMovesIsAccepted`: 200 movimientos de orígenes distintos que no están pendientes, sobre un producto en revisión. Afirma que pasa la
  validación y responde 409 `purchases.product_review.resolved`. Fija el borde: pasa antes y después.
- `EmptyRepeatedOrSameProductMovesAreFieldErrors`, la que ya está, sigue igual y cubre los repetidos (`Moves[1]`).
- *Cambio:* 2.1. Después, `ValidationErrorKeyTests.EveryValidatorRuleKeepsItsHttpKey` falla sólo por la línea descrita; se actualiza el snapshot y
  queda en verde. Si aparece otra diferencia, el error está en el validador, no en el snapshot.
- En el mismo commit, el README y la regla del módulo dicen el tope.

**Paso 3. Un solo traductor (CA-3).** En `SplitProductReviewHandlerTests`:
- `ACodeTakenBetweenTheCheckAndTheCreationIs409OnItsMove`: dos movimientos a productos nuevos; el código del segundo está en `Writer.Existing` y no en
  el catálogo (otra persona lo tomó después de la consulta). Afirma `OwnCodeTakenException` con el campo `moves[1].newProduct.code` y nada guardado.
  Hoy ese camino no tiene prueba en `split`; en vincular una línea ya lo cubre el caso `raced` de `LinkPurchaseOrderLineHandlerTests`.
- *Cambio:* `OwnProductCreation` y sus dos llamadores. `catch … OwnCodeTaken` debe quedar en `OwnProductCreation` y en
  `WholesaleOrderEventApplier` (el reintento), y en ningún otro sitio del módulo.

Cierre del bloque: unitarias de Purchases y `ArchitectureTests` completas.

### Bloque 2 — Consulta e integración

**Paso 4. La consulta (CA-2).** En `ProductReviewPersistenceTests`:
- `TheDataComeFromTheLatestPurchasedLine`: un origen con una orden `Confirmed` que trae dos líneas suyas (distinto código, nombre y costo) y una orden
  **posterior** `Cancelled` con otros datos. Afirma una sola fila, con código, nombre, moneda y costo de la línea de mayor `ordinal` de la
  confirmada, nunca los de la cancelada. Verde antes de tocar el SQL: fija el desempate y el filtro, que hoy ninguna prueba cubre.
- *Cambio:* 2.2. Después corren por nombre la nueva y las cuatro de la consulta: `SourcesWithoutALinkAreGroupedByProductAndSupplierVariant`,
  `ALinkToTheSameProductOrAPendingLinkIsNotASource`, `CancelledOrRejectedLinesAreNotPurchasesButStillTellWhoCreatedTheProduct` y
  `ExternalOrdersAndOtherTenantsAreLeftOut`.

**Paso 5. Por HTTP (CA-1 y CA-5).** En `ProductReviewApiTests`:

| Prueba | Afirma | Evidencia |
|---|---|---|
| `TooManyMovesAre422OnTheList` | 201 movimientos: 422, código `validation.failed`, `errors` sólo con `moves` | `ProductReviews_separar_tope_422.json` |
| `ConfirmingTheOnlyPendingProductLeavesTheListEmpty` | Antes `total = 1`; tras `confirm` (204), `total = 0` e `items` vacío | — |
| `SplittingTheOnlyPendingProductLeavesTheListEmpty` | Antes `total = 1`; tras `split` (204), `total = 0` e `items` vacío | — |

- La primera deja su archivo en `TestResults/evidencia` con `ApiEvidence.WriteAsync`, por el parámetro `evidence` de `SplitAsync`. Le basta
  `LinkedPurchasesHarness.NewWorldAsync` y una variante cualquiera: el 422 sale antes de buscar el producto.
- *Cambio:* `SeedSharedAsync`. Las tres nacen en verde: el RED del tope es el del paso 2, y las otras dos cubren lo que faltó en la 619.

Cierre del bloque: las clases `ProductReviewPersistenceTests` y `ProductReviewApiTests` completas, una vez, si no hay otra corrida de integración en
la máquina.

```powershell
dotnet test tests/Modules/Purchases/Modules.Purchases.IntegrationTests --filter "FullyQualifiedName~TheDataComeFromTheLatestPurchasedLine" -e DOCKER_HOST=npipe://./pipe/kiri
```

El gate (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama, no el implementador.

Cobertura: CA-1 → pasos 2 y 5 · CA-2 → paso 4 · CA-3 → paso 3 · CA-4 → paso 1 · CA-5 → paso 5.

## 7. Atajos prohibidos

- Evidencia tomada a mano: sólo vale la que deja la prueba.
- Datos reales en una captura o `.json`: sólo datos de seed.
- Poner el tope sin detener las demás reglas, o probarlo sólo por el status: la prueba tiene que contar lecturas.
- Medir «no recorre la lista» con un cronómetro.
- Actualizar el snapshot copiando `ValidationErrorKeys.actual.txt` sin mirar qué líneas cambiaron.
- Dar por hecho CA-2 dejando los cuatro `array_agg`, o con una prueba que busque texto dentro del SQL.
- Cambiar una aserción de `ProductReviewPersistenceTests` para que la consulta nueva pase.
- Copiar el `catch` en un tercer sitio, o meter en el traductor el reintento de `WholesaleOrderEventApplier`.
- Cambiar qué afirman las pruebas de `confirm` y `split` al pasarlas al fixture, o borrar alguna.
- Presentar como RED una prueba de caracterización que nació en verde.

## 8. Lo que queda al criterio del implementador

- Los nombres de las CTE y de las variables locales, y el formato del SQL.
- Si los `CreateProductAsync` privados se quedan armando el borrador o se integran en su llamador.
- El nombre y el sitio de la lista que cuenta lecturas (clase privada de la prueba o en `LinkedPurchasesFakes.cs`).
- Cómo expresa `SeedSharedAsync` el producto que falta (otro record o `Seeded` compuesto), sin campos nulos que obliguen a las pruebas de hoy a usar `!`.
- La redacción de los comentarios, del README y de la regla.

Lo que **no** queda a criterio: el valor del tope, su clave, los mensajes de 2.1, el campo de cada 409 y el resultado de la consulta. Si algo de eso no
se puede cumplir, se para y se registra en la tarjeta.
