# Compras: deuda de vincular una línea de la orden (tarjeta 628) — diseño

Repo: `qep-backend` · Rama: `chore/purchases-link-debt-628` · Base: `develop` `03d169e92` · Tarjeta: 628 `[backend]`
(<https://trello.com/c/mcBxfcBQ>).
Specs de origen: `2026-12-22-purchases-receive-linked-613-design.md` y `2026-12-22-supplier-product-link-cleanup-627-design.md`.

Risk: bajo. Cambian dos comportamientos: un 409 equivocado pasa a 412, y una foto que el comprador ya no puede ver deja de copiarse. Lo demás
es refactor. Sin cambio de contrato HTTP, de arquitectura ni migración.

## 1. Qué y por qué

**Pedido (tarjeta 628, copia de sus pendientes):**

> - 412 que sale como 409 con un producto ajeno a la línea: los `EnsureVersion` de `LinkAsync` lanzan `RequestConcurrencyException` y el `catch`
>   de `HandleAsync` la pasa por `ThrowIfWonByAnotherAsync`. […] exige decidir el caso: línea con variante viva X, vínculo del producto en Y y
>   versión vieja.
> - Copia de foto sin comprobar visibilidad: al vincular con `newProduct`, `LinkPurchaseOrderLine` encola la foto del producto del mayorista
>   aunque éste ya haya bloqueado la relación u ocultado el producto; el detalle sí filtra con `FindVisibleImagesAsync`. Preexistente en la
>   confirmación (611); no explotable entre tenants. […]
> - Posible código duplicado: `EnsureCodeIsFreeAsync` repite las dos lecturas de `OwnCodeSuggester.TakenAsync`, y `LinkPurchaseOrderLineValidator`
>   copia de `LinkSupplierProductValidator` la regla «Exactly one of variantId or newProduct is required.» y el `NotEqual(Guid.Empty)`. […]
> - Generalidad especulativa: `PurchasesCatalogEntry.Created` quedó siempre `true` y `ProductId` nullable sin caso nulo. […]
> - `PurchaseOrder.LinkSupplierProduct` devuelve `bool` que el handler ignora. […]

**Criterios de aceptación:**

- **CA-1.** Una versión vieja en `link` responde siempre 412, salvo cuando otro ganó el vínculo (409 con su producto), con prueba de la línea con
  variante viva X y vínculo en Y.
- **CA-2.** La foto del mayorista no se copia al vincular si ya no es visible para el comprador, y el vínculo se guarda igual, con prueba.
  La decisión ya está tomada: se omite la copia sin bloquear el vínculo, y la regla queda escrita en `.claude/rules/`.
- **CA-3.** Las reglas del validador y las lecturas de códigos tomados viven en un solo lugar.
- **CA-4.** `Created` y el `ProductId` nulable salen de `PurchasesCatalogEntry`, o quedan documentados con su caso real.
- **CA-5.** `LinkSupplierProduct` no devuelve un valor que nadie usa.

Prototipo: ninguno
Necesidad: https://trello.com/c/Q0NadTgn
Evidencia: ninguna

## 2. Diseño

Módulo Purchases. Términos de `docs/glosario.md`: **Producto del proveedor** (`SupplierProduct`) y **Proveedor** (`Supplier`). «Vínculo pendiente» y
«huérfano» son los de la 611. Ningún término nuevo.

### 2.1 CA-1: la línea que ya tiene producto propio se resuelve antes de la carrera (Application)

**Qué pasa hoy.** La línea tiene la variante viva X, el vínculo de su producto del proveedor apunta a Y, y llega `variantId = X` con una versión
vieja. Se llega ahí porque una línea que ya tiene producto propio vivo no se toca cuando el vínculo se guarda después con otro. La guarda de la
línea lanza el 412 dentro de `LinkAsync`; el `catch` de `HandleAsync` la confunde con una carrera perdida, relee el vínculo y responde 409 con Y,
que no es el producto de esa línea.

**Cambio.** La guarda «la línea ya tiene un producto propio vivo» sale de `LinkAsync` y pasa a `HandleAsync`, después del 409
`invalid_transition` y **antes del `try`**:

1. `HandleAsync` lee `ownVariants` con `PurchaseOrderComposer.OwnVariantsAsync(catalog, order, ct)`, la única lectura, y la pasa a `LinkAsync`.
2. Si `line.VariantId` está en `ownVariants`: con otro producto pedido, 409 con el de la línea; con el mismo, `EnsureVersion` (412) y el detalle.
   Nada de esto pasa por el `catch`.
3. Si no, el `try` con `LinkAsync` y el `catch` quedan como están.

La orden ya se lee antes de la transacción, así que evaluar aquí `line.VariantId` usa el mismo dato que hoy. De paso, un 200 sin cambios o un
409 de la línea ya no abren transacción ni toman el candado del vínculo.

**Qué cambia del spec 613 (§ 2.7).** Nada en la tabla ni en el orden visible: el 409 sigue antes que el 412 (punto 6). Cambia dónde se evalúa la
primera fila de la tabla (punto 5: fuera de la transacción) y a quién aplica «Dos personas a la vez»: sólo a una línea sin producto propio vivo.

| Línea | Vínculo | Se pide | Versión vieja: hoy | Versión vieja: con este cambio |
|---|---|---|---|---|
| X viva | Y vivo | X | **409 con Y** | **412** |
| X viva | X, pendiente, huérfano o ninguno | X | 412 | 412 |
| X viva | cualquiera | otra cosa | 409 con X | igual |
| sin producto vivo | Y vivo | Y | 412 | igual |
| sin producto vivo | Y vivo | otra cosa | 409 con Y | igual |
| sin producto vivo | pendiente, huérfano o ninguno | cualquiera | 412 | igual |

En la última fila, si otra persona confirma su vínculo justo entre el candado y la comprobación de versión, el `catch` sigue respondiendo el 409
con su producto: es la salvedad del criterio, y por eso los `EnsureVersion` que quedan en `LinkAsync` siguen dentro del `try`.

Descartado:

- **Camino corto:** una condición más en `ThrowIfWonByAnotherAsync` («si la línea ya tenía producto, no hagas nada»). Arregla el síntoma: el 412 de una
  guarda seguiría entrando a la rutina de la carrera, y `line.VariantId` allí puede estar ya cambiado en memoria por el guardado fallido.
- Un tipo de excepción propio para la versión vieja, o un filtro del `catch` por versión: una versión vieja con un ganador en la ventana de la última
  fila pasaría de 409 a 412.
- El 412 antes que el 409: contradice la regla de la 613 (quien llega con versión vieja suele ser quien debe ver el producto ya vinculado).

### 2.2 CA-2: la foto sólo se copia si el comprador la puede ver (Application)

`CreatedProductImageCopier` recibe además `IWholesaleCatalog`. Por cada `PendingProductImage`, dentro del `try` que ya existe, llama:

```csharp
FindVisibleImagesAsync(image.BuyerTenantId, image.SupplierTenantId, [image.SupplierVariantId], cancellationToken)
```

Si la variante no viene en el resultado, registra un log de nivel `Information` y sigue con la siguiente; si viene, copia como hoy. Es la misma lectura
que filtra el detalle, así que «visible» se define en un solo lugar (`WholesaleOffers.ImagesVisibleAsync`): relación activa, módulo del mayorista
prendido, producto vendible y no oculto por la lista.

- Corre después del commit: el vínculo ya está guardado y el copiador nunca lanza.
- Si la lectura de visibilidad falla, no se copia: sin saber si es visible, se omite. Queda en el aviso que ya existe.
- **Vale también para la confirmación** (`WholesaleOrderEventApplier.CopyPendingImagesAsync`), que usa el mismo copiador. La tarjeta dice que la falla es
  «preexistente en la confirmación (611)»: es la misma copia y la misma regla. El producto se crea y la orden se confirma igual, sin foto.
- Una variante visible sin foto sí viene en el resultado, con las URLs nulas. El criterio es que **venga**, no que tenga URL: el adaptador ya resuelve
  «sin foto».

Se registra como desviación menor: el criterio de la tarjeta sólo nombra vincular. Se nombra en el comentario de cierre.

Descartado:

- Filtrar sólo en `LinkPurchaseOrderLineHandler`: deja la misma copia sin filtro en la confirmación y reparte la regla.
- Filtrar en `PurchasesProductImages.ReadSourceAsync` (Bootstrapper): el adaptador no tiene prueba automática, y la regla es del caso de uso.
- `IWholesaleCatalog.PriceAsync`: lanza 403 o 422 y exige pensar en precios; `FindVisibleImagesAsync` es la lectura que no lanza por eso.
- Una sola lectura para todas las fotos: si falla, se pierden todas. Cada copia ya baja y sube un archivo, así que una lectura por foto no pesa.

### 2.3 CA-3: un solo lugar para los códigos tomados y para las reglas del destino (Application)

**Códigos.** `OwnCodeSuggester.TakenAsync` recibe el vínculo cuyo código elegido no cuenta como ocupado:

```csharp
public async Task<IReadOnlySet<string>> TakenAsync(
    Guid tenantId, IReadOnlyCollection<string> codes, SupplierProduct? except, CancellationToken cancellationToken)
```

- `except` pendiente quita su `NewProductCode` **sólo de los códigos pendientes**, nunca de los del catálogo: si una variante propia ya lo usa, está
  tomado. El índice único `(tenant_id, new_product_code)` de los pendientes garantiza que no hay otro vínculo con ese código.
- `SuggestAsync` y `LinkSupplierProductHandler` pasan `null`. En la 611 el vínculo que llega a esa línea es nulo o huérfano, nunca pendiente.
- `LinkPurchaseOrderLineHandler` recibe `OwnCodeSuggester`, pasa `existing` y lanza `OwnCodeTakenException`. `EnsureCodeIsFreeAsync` se borra.

**Validadores.** Interfaz `ISupplierProductTarget { Guid? VariantId; NewSupplierProductRequest? NewProduct }` en `SupplierProductTargetRules.cs`, que
implementan los dos comandos sin cambiar sus propiedades. `SupplierProductTargetRules.AddTo<TCommand>(AbstractValidator<TCommand> validator)
where TCommand : ISupplierProductTarget` declara todo: uno solo de los dos (con el mismo mensaje), `NotEqual(Guid.Empty)` si viene y las reglas de
nombre y código si hay producto nuevo. Los validadores quedan en `SupplierProductTargetRules.AddTo(this)`, y el de la 611 conserva sus dos ids.

Claves y mensajes no cambian. `ValidationErrorKeys.snapshot.txt` lista cada regla de cada validador con su clave HTTP y **no se modifica**: ya tiene
`newProduct.code`, `newProduct.name` y dos veces `variantId` para cada uno.

Descartado:

- Un validador hijo (`SetValidator` o `Include`): cambia el recorrido que guarda el snapshot, y el comentario de la clase ya explica por qué no se usa.
- Más expresiones por parámetro en `AddTo`: cuatro lambdas por llamada para decir lo mismo que la interfaz, que es el patrón de Préstamos.
- Otro método en `OwnCodeSuggester` sólo para vincular la línea: serían otra vez dos juegos de lecturas.

### 2.4 CA-4: `PurchasesCatalogEntry` sólo con lo que existe (puerto en Application, adaptador en Bootstrapper)

```csharp
public sealed record PurchasesCatalogEntry(Guid VariantId, Guid ProductId);
```

Verificado: el único que la construye en producción es `PurchasesCatalogWriter.WriteAsync`, con `Created: true` y `ExternalProductResult.ProductId`, que es
`Guid`. No hay caso real para `Created = false` ni para un producto nulo desde que la 613 quitó la reutilización por código; se quitan en vez de
documentarse.

- `WholesaleOrderEventApplier.LinkByProductAsync`: `order.LinkLineToCatalog(line.Id, entry.VariantId, created: line.Id == first.Id)`, y la foto depende sólo de
  `order.SupplierTenantId`.
- `LinkPurchaseOrderLineHandler`: lo mismo con `image`. Su variable local `created` se queda: distingue producto existente de nuevo.
- `SupplierTenantId` sí es nulable de verdad (se libera al eliminar la empresa del mayorista) y su comprobación no se toca.

Descartado: devolver una tupla o sólo el id de la variante. Compras necesita los dos ids y el record ya los nombra.

### 2.5 CA-5: `PurchaseOrder.LinkSupplierProduct` devuelve `void` (Domain)

El handler es el único llamador de producción e ignora el valor; lo lee una sola prueba. El `changed` interno se queda, porque decide si sube la
versión. Reemplaza la firma del spec 613 § 2.2. `LinkSupplierProductHandler` y `LinkSupplierProductCommand` se llaman parecido y no tienen que ver.

Descartado: que el handler use el `bool` para decidir si audita. Ese caso no ocurre: una línea con producto vivo ya salió en § 2.1.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
|---|---|
| Guardas antes de la transacción, en orden | `src/Modules/Purchases/Modules.Purchases.Application/TransitionPurchaseOrder.cs` |
| Filtro con `FindVisibleImagesAsync` | `src/Modules/Purchases/Modules.Purchases.Application/PurchaseOrderComposer.cs` (`LineImagesAsync`) |
| Log del copiador | `src/Modules/Purchases/Modules.Purchases.Application/CreatedProductImageCopier.cs` (`LogImageCopyFailed`) |
| `ISupplierProductTarget` y `AddTo` con restricción | `src/Modules/Loans/Modules.Loans.Application/PayInstallment.cs` (`IInstallmentPaymentInput`, `InstallmentPaymentRules`) |
| Uso de `TakenAsync` en un handler | `src/Modules/Purchases/Modules.Purchases.Application/LinkSupplierProduct.cs` |
| Prueba nueva de las reglas | `tests/Modules/Purchases/Modules.Purchases.UnitTests/PurchaseOrderWriteRulesTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal; `.cs` y `.md` con la herramienta de edición, sin mojibake; commits convencionales con la línea `Session:`;
  la rama no toca `docs/estado.md`; el implementador no corre el gate; rutas absolutas del worktree.
- `.claude/rules/mayorista-compras.md`: en `link` el 409 va antes que el 412; una sola lectura con `OwnVariantsAsync`; no se exige la relación activa
  para vincular; `CreateVariantAsync` nunca reutiliza por código; la foto se copia después del commit y nunca lanza.
- `.claude/rules/pruebas-y-entorno-local.md`: en Windows, la integración lleva `-e DOCKER_HOST=npipe://./pipe/kiri` o cae a Docker Desktop sin avisar.
- `.claude/rules/sql-entre-modulos.md`: se carga al editar Bootstrapper. No aplica al cambio: no se toca SQL ni nombres de columnas.

## 5. Archivos

`P` = `src/Modules/Purchases/Modules.Purchases`, `UNIT` = `tests/Modules/Purchases/Modules.Purchases.UnitTests`,
`INT` = `tests/Modules/Purchases/Modules.Purchases.IntegrationTests`.

**Crear**

| Archivo | Responsabilidad |
|---|---|
| `UNIT/SupplierProductTargetRulesTests.cs` | Los dos validadores dan el mismo campo, código y mensaje para el destino |

**Modificar (producción)**

| Archivo | Responsabilidad del cambio |
|---|---|
| `P.Application/LinkPurchaseOrderLine.cs` | Guarda de la línea antes del `try`; usa `OwnCodeSuggester` y las reglas compartidas; comentario de las guardas al día |
| `P.Application/CreatedProductImageCopier.cs` | Comprueba la visibilidad antes de copiar |
| `P.Application/OwnCodeSuggester.cs` | `TakenAsync` con `except` |
| `P.Application/SupplierProductTargetRules.cs` | `ISupplierProductTarget` y todas las reglas del destino |
| `P.Application/LinkSupplierProduct.cs` | El comando implementa la interfaz, el validador usa las reglas y `TakenAsync` recibe `null` |
| `P.Application/WholesalePorts.cs` | `PurchasesCatalogEntry` sin `Created` y con `ProductId` no nulable |
| `P.Application/WholesaleOrderEventApplier.cs` | Se ajusta al record |
| `P.Domain/PurchaseOrder.cs` | `LinkSupplierProduct` devuelve `void`; comentario al día |
| `src/Bootstrapper/PurchasesCatalogWriter.cs` | Construye el record nuevo |

`src/Bootstrapper/Registration/PurchasesRegistration.cs` no cambia: `OwnCodeSuggester`, `IWholesaleCatalog` y el copiador ya están registrados.

**Modificar (pruebas)**

| Archivo | Responsabilidad del cambio |
|---|---|
| `UNIT/LinkPurchaseOrderLineHandlerTests.cs` | Pruebas de CA-1 y CA-2; construcción del handler; las que esperan copia siembran la foto visible |
| `UNIT/WholesaleOrderEventApplierTests.cs` | Pruebas de CA-2 en la confirmación; construcción del copiador; siembra de la foto visible |
| `UNIT/OwnCodeSuggesterTests.cs` | `except` en `TakenAsync` |
| `UNIT/PurchaseOrderLinkingTests.cs` | Sin el `bool`; línea ya vinculada que no sube la versión |
| `UNIT/LinkedPurchasesFakes.cs` | `PurchasesCatalogEntry` nuevo; falla opcional de la lectura de visibilidad en `FakeWholesaleCatalog` |
| `INT/Linked/PurchaseOrderLinkApiTests.cs` | Visibilidad real sin sesión y vínculo con la relación bloqueada |

**Modificar (documentación):** `.claude/rules/mayorista-compras.md`, viñetas del 409 antes que el 412 y de la foto. `docs/glosario.md`, `README.md` y
`docs/estado.md` no se tocan en la rama.

## 6. Pasos

Cada paso es un commit. PowerShell, desde el worktree. Los comandos usan las abreviaturas de § 5. La integración lleva antes
`$env:Seed__Enabled = "false"` y, en Windows, `-e DOCKER_HOST=npipe://./pipe/kiri`. **El implementador no corre el gate.**

### Bloque A — Comportamiento (CA-1 y CA-2)

**A1. Versión vieja con la línea ya vinculada (CA-1).**

1. Prueba primero, en `LinkPurchaseOrderLineHandlerTests`: `AnOldVersionOnALineWithItsOwnProductIs412EvenIfTheLinkPointsToAnother`. Línea con X
   (`order.LinkLineToCatalog`), vínculo sembrado en Y, se pide X con `order.Version - 1`. Afirma `RequestConcurrencyException` con código
   `concurrency.conflict`, cero guardados, sin auditoría, y que línea y vínculo siguen en X y en Y.
   `dotnet test UNIT --filter "FullyQualifiedName~AnOldVersionOnALineWithItsOwnProductIs412EvenIfTheLinkPointsToAnother"`. Rojo esperado: llega
   `SupplierProductAlreadyLinkedException`.
2. Cambio: § 2.1.
3. Verde: el mismo comando y después `--filter "FullyQualifiedName~LinkPurchaseOrderLineHandlerTests"`. Siguen sin cambiar lo que afirman
   `ALinkedSupplierProductIs409WithItsProductEvenWithAnOldVersion`, `ALineWithAnotherProductIs409WithItsProduct`,
   `ALineThatAlreadyHasThatProductChangesNothing`, `ALosingRaceAnswersTheWinnersProduct` y `ALosingRaceForTheSameProductIs412`.
4. En la viñeta del 409 antes que el 412 de la regla: la línea con producto propio vivo se resuelve antes de la transacción y su 412 no pasa por la
   relectura del vínculo; meterla de nuevo en el `try` la convierte en un 409 con un producto ajeno.
5. Commit: `fix(purchases): answer 412 for a stale link on an already linked line (628)`.

**A2. La foto que ya no es visible no se copia (CA-2).**

1. Pruebas primero, con la construcción de hoy:
   - `LinkPurchaseOrderLineHandlerTests.APhotoTheBuyerCanNoLongerSeeIsNotCopiedAndTheLinkIsSaved`, `[Theory]` con dos casos: relación bloqueada
     (`_wholesale.Forbidden = true`) y producto oculto (sin entrada en `_wholesale.Images`). Vincula con `newProduct`; afirma `_images.Copies` vacío, un
     guardado, un vínculo y la línea con su variante.
   - `WholesaleOrderEventApplierTests.APhotoTheBuyerCanNoLongerSeeIsNotCopiedAndTheOrderIsConfirmed`: vínculo pendiente sin foto visible; afirma orden
     confirmada, producto creado y `_images.Copies` vacío.

   `dotnet test UNIT --filter "FullyQualifiedName~APhotoTheBuyerCanNoLongerSee"`. Rojo esperado: hay una copia.
2. Cambio: § 2.2. En las pruebas, el copiador recibe el `FakeWholesaleCatalog`, y las que esperan una copia siembran la foto visible:
   `ANewProductIsCreatedNowWithTheConfirmedCostAndItsPhotoIsCopiedAfterTheCommit`, `AFailedPhotoDoesNotFailTheLink`,
   `AStorageTimeoutAfterTheCommitDoesNotFailTheLink`, `APendingLinkCreatesTheProductWithTheChosenNameAndCodeAndCompletesTheLink`,
   `TheImageOfACreatedProductIsCopiedAfterTheApprovalIsApplied` y `AFailingImageCopyNeverThrowsAndTheOtherCopiesStillRun`. También
   `ARepeatedApprovalLeavesNoImageToCopy`, que sin la siembra pasaría por la razón equivocada. Sus afirmaciones no cambian.
3. Otra prueba del aplicador: `AFailedVisibilityCheckSkipsThePhotoAndNeverThrows`. Con la lectura fallando, `CopyPendingImagesAsync` no lanza y no copia.
   Protege que la lectura quede dentro del `try`: se comprueba en rojo sacándola de ahí un momento.
4. Verde: `dotnet test UNIT --filter "FullyQualifiedName~LinkPurchaseOrderLineHandlerTests|FullyQualifiedName~WholesaleOrderEventApplierTests"`.
5. Integración, en `PurchaseOrderLinkApiTests`: `ABlockedRelationshipHidesThePhotoFromTheReadAndTheNewProductIsLinked`. En un scope sin sesión (como el del
   procesador), `IWholesaleCatalog.FindVisibleImagesAsync` trae `world.VariantB`; tras `world.BlockRelationshipAsync()` no la trae, y vincular con
   `newProduct` responde 200. No nace en rojo: protege algo que el copiador callaría, una lectura que lanzara sin sesión dejaría a todos sin foto.
   `dotnet test INT --filter "FullyQualifiedName~ABlockedRelationshipHidesThePhotoFromTheReadAndTheNewProductIsLinked"`.
6. En la viñeta de la foto de la regla: la foto se copia sólo si `FindVisibleImagesAsync` trae la variante, al vincular y al confirmar; si no, o si la lectura
   falla, el producto queda sin imagen y ni el vínculo ni la confirmación se frenan.
7. Commit: `fix(purchases): skip the wholesaler photo the buyer can no longer see (628)`.

Cierre del bloque: `dotnet test UNIT` completo.

### Bloque B — Un solo lugar y sin sobras (CA-3, CA-4 y CA-5)

**B1. Códigos tomados (CA-3).**

1. Pruebas primero, en `OwnCodeSuggesterTests`:
   - `APendingLinkDoesNotTakeItsOwnChosenCode`: con el vínculo en `except`, su código no sale; con `null`, sí.
   - `ACodeOfAnOwnVariantIsTakenEvenIfThePendingLinkChoseIt`: con el vínculo en `except` y una variante propia con ese código, sale.

   Rojo de compilación con `dotnet build UNIT`: `TakenAsync` no recibe `except`.
2. Cambio: § 2.3, «Códigos».
3. Verde: `dotnet test UNIT --filter "FullyQualifiedName~OwnCodeSuggesterTests|FullyQualifiedName~LinkPurchaseOrderLineHandlerTests|FullyQualifiedName~LinkSupplierProductHandlerTests"`.
   `APendingLinkCanReuseItsOwnChosenCode` y `ACodeInUseIs409OnTheCodeField` no cambian.
4. Commit: `refactor(purchases): read the taken own codes in one place (628)`.

**B2. Reglas del destino (CA-3).**

1. Prueba primero: `SupplierProductTargetRulesTests.BothLinksRejectABadTargetWithTheSameFieldAndMessage`, sobre los dos validadores reales. Con
   ninguno o los dos destinos: `VariantId` y «Exactly one of variantId or newProduct is required.», escrito literal. Con `Guid.Empty`: `VariantId` y
   `ErrorCode` `NotEqualValidator`. Con nombre y código vacíos: `NewProduct.Name` y `NewProduct.Code`. Es un refactor: queda **verde antes y después**, y
   se guarda la salida de las dos corridas.
2. Antes: esa prueba y `dotnet test tests/ArchitectureTests/ArchitectureTests --filter "FullyQualifiedName~ValidationErrorKeyTests"`.
3. Cambio: § 2.3, «Validadores».
4. Después: los mismos dos comandos en verde y `git diff --stat` sin `ValidationErrorKeys.snapshot.txt`.
5. Commit: `refactor(purchases): share the link target rules between both validators (628)`.

**B3. `PurchasesCatalogEntry` (CA-4).**

1. Rojo de compilación: `FakePurchasesCatalogWriter` devuelve `new PurchasesCatalogEntry(created, ProductId: created)`; `dotnet build UNIT` falla porque falta
   `Created`. Las pruebas que protegen el comportamiento ya existen:
   `ANewProductIsCreatedNowWithTheConfirmedCostAndItsPhotoIsCopiedAfterTheCommit` y
   `APendingLinkCreatesTheProductWithTheChosenNameAndCodeAndCompletesTheLink`.
2. Cambio: § 2.4.
3. Verde: `dotnet build src/Api` sin errores y
   `dotnet test UNIT --filter "FullyQualifiedName~WholesaleOrderEventApplierTests|FullyQualifiedName~LinkPurchaseOrderLineHandlerTests"`.
4. Adaptador real: `dotnet test INT --filter "FullyQualifiedName~ANewProductIsCreatedAtOnceAndLinked|FullyQualifiedName~MissingProductsAreCreatedWithCostAndNoPrice"`.
5. Commit: `refactor(purchases): drop the unused cases of the catalog entry (628)`.

**B4. `LinkSupplierProduct` (CA-5).**

1. Prueba primero, en `PurchaseOrderLinkingTests`: `LinkingALineThatAlreadyHasAProductChangesNothing`. Línea con producto propio vivo; al llamar con otra
   variante, la línea, la versión y `UpdatedAt` siguen igual. Conserva por el estado lo que decía el `false`; nace en verde.
2. Rojo de compilación: cambiar la firma a `void`; `dotnet build UNIT` falla en `LinkingALineResolvesItsSiblingsAndBumpsTheVersionOnce`.
3. Cambio: quitar los `return` y el comentario del valor; en esa prueba, quitar `var changed` y `Assert.True(changed)`. Ya afirma variantes y versión.
4. Verde: `dotnet test UNIT --filter "FullyQualifiedName~PurchaseOrderLinkingTests"`.
5. Commit: `refactor(purchases): stop returning an unused flag from the line link (628)`.

Cierre del bloque: `dotnet test UNIT` completo,
`dotnet test tests/ArchitectureTests/ArchitectureTests --filter "FullyQualifiedName~Purchases|FullyQualifiedName~ValidationErrorKeyTests"` y, una vez,
`dotnet test INT --filter "FullyQualifiedName~PurchaseOrderLinkApiTests"`.

Cobertura: CA-1 → A1 · CA-2 → A2 · CA-3 → B1 y B2 · CA-4 → B3 · CA-5 → B4.

No probado de forma automática: que los bytes de la foto se copien o no en Storage. `PurchasesProductImages` no tiene prueba automática (regla del
repo) y aquí no cambia.

## 7. Atajos prohibidos

Ante dos caminos, el que respeta los patrones del repo (`docs/atajos.md` del plugin `qcode-dev-ai`). No hay atajo aprobado. En esta tarjeta:

- Parchar `ThrowIfWonByAnotherAsync` con un caso especial, o quitar `RequestConcurrencyException` del `catch`: rompe la carrera de dos personas.
- Poner el 412 antes que el 409.
- Leer otra vez las variantes propias dentro de `LinkAsync`: es una sola lectura y se pasa.
- Exigir la relación activa, o llamar a `LinkedSupplierGuard` o a `PriceAsync`, para vincular.
- Filtrar la foto sólo en el handler, repetir la regla de visibilidad en Compras o dejar la lectura fuera del `try`.
- Hacer que `FakeWholesaleCatalog` devuelva todo como visible por defecto para no sembrar las pruebas.
- Quitar el código de `except` también de los códigos del catálogo.
- Editar o regenerar `ValidationErrorKeys.snapshot.txt`, usar `OverridePropertyName` o cambiar un mensaje.
- Dejar `Created` con valor por defecto, un constructor viejo o una sobrecarga de `TakenAsync` sin `except` para no tocar llamadores.
- Una prueba que sólo compruebe las propiedades de `PurchasesCatalogEntry`: es tautológica.
- Debilitar una prueba que esta sección 6 no nombre, o mezclar otra limpieza de Compras.

## 8. Lo que queda al criterio del implementador

- Si la guarda de la línea va en el cuerpo de `HandleAsync` o en un método privado que éste llama antes del `try`.
- Nombre y texto del log de la foto omitida, en inglés y con tenant y producto, como el vecino.
- Forma de la siembra de fotos visibles en las pruebas y nombre de la falla opcional del doble.
- Cómo se quita el código propio de los pendientes en `TakenAsync`.
- La redacción de las dos viñetas de la regla, con lo que dicen A1 y A2.

No queda a su criterio: qué responde cada fila de § 2.1, que la regla de la foto viva en el copiador, la firma de `TakenAsync`, los campos de
`PurchasesCatalogEntry` ni que el snapshot no cambie.
