# Compras: pendientes de la deuda de proveedores (tarjeta 690) — diseño

Repo: `qep-backend` · Rama: `chore/supplier-debt-690` · Base: `develop` `61b6bf596` · Tarjeta: 690 `[backend]`.
Spec de origen: [`680`](2026-12-22-supplier-debt-680-design.md).

Risk: medio. Cambia el orden de los candados en cuatro escrituras; lo demás es refactor, pruebas y comentarios.

## 1. Qué y por qué

**Pedido (tarjeta 690, copia íntegra):**

> Deuda. Viene de la 680 (rama chore/supplier-debt-680, ya mergeada en develop). Pendientes:
> - SupplierDeletionCleanup (Bootstrapper) borra vínculos de un proveedor sin tomar el candado de la variante: misma carrera del pendiente 5 de la 680 (puede quedar una variante sin preferido). Decidir si toma el candado y en qué orden; dejarlo probado.
> - Código duplicado: SupplierOffersReader.Choose (~línea 87) repite la condición `supplier.LinkedTenantId is not null && link.SupplierVariantId is not null`; la regla de mayorista-compras.md dice que SupplierProductCostReader.IsListCost es el único lugar. Usar IsListCost(link, supplier).
> - Orden de candados: DeleteSupplierProductHandler toma variante → fila; ProductReviewResolver.ApplyAsync (~líneas 101-109) toma filas → variantes (documentado en su comentario de clase). Carrera teórica con 40P01 si coinciden tres peticiones; SetPreferredSupplierProductHandler ya tenía el mismo riesgo. Decidir unificar el orden o anotarlo en la regla.
> - Código duplicado en pruebas: ProductSuppliersApiTests.WaitUntilAsync repite el sondeo de DeleteSupplierApiTests, ProductReviewPersistenceTests y PurchaseOrderDraftPersistenceTests; un helper común en PurchasesApiHarness.
> - SupplierCost: el constructor del record es público aunque SupplierCost.From normaliza la moneda; ningún código llama `new SupplierCost(` fuera de From. Decidir si se hace privado/interno o se documenta.
> - Opcional: el resumen de SupplierProductVariantLock.cs dice que serializa «el primer vínculo y cambiarlo» y ahora también lo toma el DELETE.
>
> Criterios de aceptación: Cada pendiente queda corregido con su prueba, o descartado con evidencia escrita en la tarjeta.

Partido por pendiente (numeración de este spec):

- **CA-1.** Eliminar un proveedor se turna con quien decide el preferido de sus variantes, sin abrazarse con un alta. Con prueba.
- **CA-2.** «Costo de lista» está escrito una sola vez. Con prueba.
- **CA-3.** Todos los que bloquean una variante y sus vínculos lo hacen en el mismo orden. Con prueba.
- **CA-4.** El sondeo de esperas de las pruebas de Compras está escrito una sola vez.
- **CA-5.** Un `SupplierCost` sólo se construye con la moneda normalizada. Con prueba.
- **CA-6.** El comentario de `SupplierProductVariantLock` dice quién lo toma.

Los seis se comprobaron en el código y son ciertos: **ninguno se descarta**.

Prototipo: ninguno
Necesidad: https://trello.com/c/Q0NadTgn
Evidencia: ninguna

Decisiones pendientes del owner: ninguna. Atajos aprobados: ninguno.

## 2. Diseño

Términos de `docs/glosario.md`: **Producto del proveedor** (`SupplierProduct`, aquí «vínculo»), **Proveedor** y **Proveedor preferido**. «Costo de
lista», «pendiente» y «huérfano» son los de la 615. Ningún término nuevo.

**Sin cambio de contrato HTTP, sin migración, sin referencia nueva entre proyectos.** Bootstrapper ya referencia Purchases y Suppliers. El puerto
interno `ISupplierDeletionCleanup` gana un método, y `SupplierProductVariantLock` pasa a público, como `InboundSourceLock`.

### 2.1 Orden único de candados

`V` = candado de la variante, `P` = `SupplierReferenceLock` del proveedor, `F` = fila del vínculo.

**Orden de Compras: `V` → `F` (→ órdenes → `inbound-source` del WMS) → `P` al guardar.** El borrado del proveedor toma `V` → `P` → `F`. Las filas
después de `P` no forman ciclo: quien pide `P` es un vínculo nuevo, que todavía no tiene fila que el borrado quiera.

| Quién | Hoy | Queda |
|---|---|---|
| `SetPreferredSupplierProductHandler`, `DeleteSupplierProductHandler`, `SupplierCostRecorder` | `V` → `F` | igual |
| `LinkSupplierProductHandler`, forma externa | `V` → `P` | igual |
| `LinkSupplierProductHandler`, forma mayorista | `F` → `V` → `P` | `V` → `F` → `P` |
| `LinkPurchaseOrderLineHandler` | `F` → `V` → `P` | `V` → `F` → `P` |
| `ProductReviewResolver` | `F` → `V` → órdenes → `P` | `V` → `F` → órdenes → `P` |
| `WholesaleOrderEventApplier` | `F` → `V` de un producto recién creado | igual (evidencia en 2.3) |
| Eliminar un proveedor | `P` → `F` | `V` → `P` → `F` |

### 2.2 CA-1: eliminar un proveedor toma el candado de sus variantes

**La carrera, comprobada.** `SupplierDeletionCleanup.cs:17-20` es un `DELETE` sin `V`. Con el borrado del preferido A sin confirmar, el alta de B
(otro proveedor) toma `V`, todavía ve a A (`SupplierProductPreference.MarkIfFirstAsync`) y no se marca. Se confirman los dos y B queda sin
preferencia. `P` no ayuda: cada proveedor tiene el suyo.

**Decisión: toma `V`, y antes que `P`.** Tomarlo dentro de `RemoveLinksAsync`, ya con `P` exclusivo, se abraza con el alta: ésta tiene `V` y pide `P`
compartido al guardar. Pasa con un proveedor que fue mayorista, conserva su vínculo a la variante y recibe un alta externa hacia ella.

**Piezas:**

- **`SupplierProductVariantLock`** (Infrastructure de Compras) pasa a `public` y gana
  `TakeAsync(DatabaseFacade database, Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken)`. Es el cuerpo actual de
  `SupplierProductRepository.LockVariantsAsync`: exige transacción, distintas, en orden de id y una por sentencia. El repositorio delega en él. Así
  la clave, el orden y la guarda siguen en un solo lugar.
- **`ISupplierDeletionCleanup.LockLinkedVariantsAsync(tenantId, supplierId, cancellationToken)`**: lee por nombre los `variant_id` no nulos de los
  vínculos del proveedor, en la conexión de `SuppliersDbContext`, y llama a `TakeAsync`.
- **`DeleteSupplierHandler`**: `BeginTransactionAsync` → `LockLinkedVariantsAsync` → `LockSupplierReferencesAsync` → volver a contar órdenes →
  `RemoveLinksAsync` → lo demás igual. Las respuestas no cambian.
- **`RemoveLinksAsync`** vuelve a llamar a `LockLinkedVariantsAsync` antes del `DELETE`. Cubre el vínculo que otra petición confirmó entre la primera
  lectura y `P`; los candados ya tomados no esperan. Con `P` exclusivo ya no entran más.

**Riesgo que queda, documentado:** esa segunda toma va después de `P` y puede pedir una variante fuera de orden. Para abrazarse hace falta que entre un
vínculo en esa ventana **y** que otra petición tenga esa variante y espere al borrado. Postgres aborta una (`40P01`), no queda nada a medias y repetir
la acción sirve.

**`CatalogProductDeletionCleanup` no cambia.** Borra **todos** los vínculos de la variante junto con ella: no queda ninguno que debiera ser preferido.

### 2.3 CA-3: el orden se unifica

**La carrera existe con datos vigentes.** `ProductReviewResolver` lee la revisión; otra persona vincula ese origen al producto revisado y confirma; el
resolutor bloquea esa fila (`:104`) y pide `V` (`:108`). Si a la vez alguien quita o prefiere ese vínculo, tiene `V` y pide la fila: `40P01`, un 500.

**Decisión: unificar en `V` → `F`.** Las variantes que hay que bloquear se saben antes de abrir la transacción.

- **`ProductReviewResolver.ApplyAsync`**: `LockVariantsAsync` (la revisada y las elegidas, en una llamada) pasa antes del ciclo de
  `FindManyForUpdateAsync`. La relectura de la revisión sigue después de los dos. Se corrigen los pasos y «Orden de candados» del comentario de clase.
- **`LinkPurchaseOrderLineHandler.LinkAsync` y `LinkSupplierProductHandler.LinkAsync`**: si el cuerpo trae `VariantId`, `LockVariantsAsync` va justo
  después de `BeginTransactionAsync` y antes de `FindManyForUpdateAsync`. Con `NewProduct` no se toma: la variante no existe aún. El orden de sus
  409, 412 y 422 no cambia.
- **Por qué los tres y no sólo el resolutor:** los tres bloquean la fila huérfana de un mismo origen. Con uno solo en `V` → `F`, resolver una revisión y
  vincular esa línea al mismo producto se abrazarían **de a dos**, cosa que hoy no pasa.
- **`SupplierProductPreference` no cambia.** Vuelve a pedir el candado; en la misma transacción no espera.

**`WholesaleOrderEventApplier` se queda como está.** Sólo pide `V` para el vínculo pendiente cuyo producto acaba de crear
(`WholesaleOrderEventApplier.cs`, `LinkByProductAsync`). Ese id nació en su transacción sin confirmar: nadie más puede tener su candado, y nunca
espera con filas tomadas. Su comentario lo dirá.

`UpdateSupplierProductHandler` toma sólo la fila y nunca `V`: no entra en ningún ciclo.

### 2.4 CA-2: `IsListCost` en `SupplierOffersReader`

`SupplierOffersReader.cs:87` pasa a `.OrderByDescending(link => SupplierProductCostReader.IsListCost(link, supplier))`. Mismo resultado. La 680 la dejó
aparte por ser «otra pregunta» (qué vínculo se puede pedir); la tarjeta decide lo contrario, y la regla y el comentario de la clase ya definen las dos
con las mismas palabras. El comentario de `IsListCost` dirá que también responde «se puede pedir».

### 2.5 CA-4: un solo sondeo en `PurchasesApiHarness`

- `WaitUntilWaitingAsync(QepApiFactory factory, Task request, FormattableString probe, string what)`: sondea cada 50 ms, con tope de 30 s, hasta que la
  consulta dé más de 0. Si la petición termina antes, la espera (para que salga su excepción) y falla diciendo que no esperó a `what`.
- `WaitUntilVariantLockWaitsAsync(factory, request, tenantId, variantId)`: el anterior con la consulta de `pg_locks` del candado de la variante, con
  `SupplierProductVariantLock.Namespace` y `Key`. Lo usan la carrera de la 680 y las nuevas.

Los cuatro métodos privados desaparecen; cada clase conserva su consulta. `ProductSuppliersApiTests` se vuelve más estricta: hoy tolera que la petición
termine sin esperar, y las otras tres no. Las pruebas de otros módulos quedan fuera: cada uno tiene su harness.

### 2.6 CA-5: constructor privado

`SupplierCost` deja de ser posicional: constructor `private SupplierCost(decimal unitCost, string currency)` y propiedades de sólo lectura. El
comentario «todo el código construye el costo por acá» pasa a garantizarlo el compilador, y tampoco se salta con `with`. La igualdad sigue siendo la del
record.

EF materializa por un constructor privado si sus parámetros se llaman como las propiedades, y las dos ya están nombradas en el `ComplexProperty` de
`PurchasesDbContext`. El modelo no debe cambiar: lo vigilan `TheModelHasNoChangesPendingAMigration` y las pruebas de `SupplierProductPersistenceTests`.
**Si la primera se pone roja no se genera una migración: se para y se reporta.**

### 2.7 CA-6: comentario

`SupplierProductVariantLock.cs:4-6` y el de `AdvisoryLockNamespaces.SupplierProductVariant` dirán que lo toman el primer vínculo, cambiar el preferido,
quitar un vínculo, guardar el costo confirmado, resolver una revisión y eliminar un proveedor, y que va antes que las filas y que el proveedor.

### 2.8 Alternativas descartadas

- **CA-1, camino corto: tomar `V` dentro de `RemoveLinksAsync` y no tocar el handler.** Cierra la carrera y crea un interbloqueo con el alta.
- **CA-1, camino corto: anotarlo en la regla.** La variante quedaría sin preferido hasta que alguien lo note.
- **CA-1, copiar en Bootstrapper el SQL del candado.** Dos textos de la misma clave: si uno cambia, dejan de excluirse sin avisar.
- **CA-1, enrolar `PurchasesDbContext` en la transacción de Suppliers para usar el repositorio.** Deja ese contexto inservible en el scope por dos
  sentencias; `TakeAsync` recibe la conexión y basta.
- **CA-1, promover otro preferido al borrar.** Contradice la 615, CA-2.
- **CA-3, camino corto: anotarlo en la regla.** Deja un 500 alcanzable y dos órdenes que cada handler nuevo tendría que adivinar.
- **CA-3, cambiar sólo `ProductReviewResolver`.** Crea el abrazo de dos de 2.3.
- **CA-3, unificar en `F` → `V`.** `preferred` busca sus filas por variante: necesita `V` antes para que la lista no cambie.
- **CA-3, traducir `40P01` a 412 o reintentar.** Tapa el síntoma.
- **CA-4, un helper en `Qep.Testing` para todos los módulos.** La tarjeta pide el harness de Compras.
- **CA-5, camino corto: sólo documentar.** Ya está documentado, y no impide nada.
- **CA-5, `internal`.** El Domain de Compras seguiría pudiendo saltarse `From`.
- **CA-5, cambiar también `CustomColors`.** Es de Identity; nadie lo pidió.

### 2.9 Para registrar

- Avisos posibles de `test-feature.ps1`: toca Bootstrapper y un comentario de BuildingBlocks. No se modifica `tests/ArchitectureTests/`.
- Despliegue: mientras convivan un pod viejo y uno nuevo quedan las carreras de hoy y, además, los dos órdenes de 2.3 a la vez: un `40P01` raro, sin
  datos a medias.

## 3. Código a imitar

`P/` = `src/Modules/Purchases/Modules.Purchases.`, `TI/` = `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/`,
`TU/` = `tests/Modules/Purchases/Modules.Purchases.UnitTests/`.

| Pieza | Archivo del repo que hace lo mismo |
|---|---|
| `TakeAsync` sobre un `DatabaseFacade`, con guarda de transacción | `src/BuildingBlocks/BuildingBlocks.Infrastructure/ReferenceLock.cs` (`HoldAsync`) y el cuerpo de `P/Infrastructure/Persistence/SupplierProductRepository.cs` (`LockVariantsAsync`) |
| Clave de candado pública que usa Bootstrapper | `src/Modules/Wms/Modules.Wms.Application/Inbound/InboundSourceLock.cs` y `src/Bootstrapper/PurchasesStartedReceptions.cs` |
| Leer por nombre en la conexión de Suppliers | `src/Bootstrapper/SupplierPurchaseOrders.cs` |
| `V` antes que la fila | `P/Application/DeleteSupplierProduct.cs`, `P/Application/SetPreferredSupplierProduct.cs` |
| Constructor privado y fábrica | `src/Modules/Tenancy/Modules.Tenancy.Domain/TenantModuleKey.cs` |
| Prueba de carrera sin pausa fija | `TI/Linked/ProductSuppliersApiTests.cs` (`ALinkAddedWhileThePreferredIsRemovedBecomesPreferred`) |
| Sondeo que falla si no hubo espera | `TI/DeleteSupplierApiTests.cs` (`WaitUntilBlockedAsync`) |
| Orden de pasos del borrado, en unitarias | `tests/Modules/Suppliers/Modules.Suppliers.UnitTests/DeleteSupplierHandlerTests.cs` |
| Vínculo huérfano por SQL | `TI/Linked/SupplierProductApiTests.cs` (`InsertLinkAsync`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`:
  - TDD con evidencia literal de RED y GREEN; integración filtrada por nombre de prueba; el implementador no corre el gate.
  - El `Up` de una migración nunca borra datos: aquí no hay migración y no se genera ninguna.
  - Los `.cs` se editan con la herramienta de edición. Cada commit lleva la línea `Session:`. `docs/estado.md` no se toca en la rama.
- `.claude/rules/mayorista-compras.md`:
  - el preferido lo decide sólo `SupplierProductPreference`, con el candado antes de contar, y quitarlo no promueve a otro;
  - `IsListCost` es el único lugar de «costo de lista», y `SupplierOffersReader` el único que elige el vínculo de una oferta;
  - el borrado del proveedor cuenta las órdenes antes de la transacción y otra vez bajo `SupplierReferenceLock`;
  - resolver una revisión es una transacción que relee con los candados tomados;
  - en vincular una línea, el 409 `already_linked` va antes que el 412.
- `.claude/rules/sql-entre-modulos.md`: el borrado pasa a leer también `variant_id` por nombre; se anota y lo amarra `SupplierProductCleanupTests`.
- `.claude/rules/build-y-despliegue.md` y `.claude/rules/pruebas-y-entorno-local.md`: Kiri en Windows; lo que no toca base ni HTTP va en
  `*.UnitTests`.

## 5. Archivos

**Crear:** ninguno.

**Modificar (producción)**

| Archivo | Responsabilidad del cambio |
|---|---|
| `P/Infrastructure/Persistence/SupplierProductVariantLock.cs` | Público, `TakeAsync` y quién lo toma |
| `P/Infrastructure/Persistence/SupplierProductRepository.cs` | `LockVariantsAsync` delega en `TakeAsync` |
| `src/BuildingBlocks/BuildingBlocks.Application/AdvisoryLockNamespaces.cs` | Sólo el comentario de `SupplierProductVariant` |
| `src/Modules/Suppliers/Modules.Suppliers.Application/ISupplierDeletionCleanup.cs` | `LockLinkedVariantsAsync` y su orden |
| `src/Modules/Suppliers/Modules.Suppliers.Application/DeleteSupplier.cs` | Variantes antes que el proveedor |
| `src/Bootstrapper/SupplierDeletionCleanup.cs` | Lee las variantes, las bloquea y borra |
| `P/Application/ProductReviewResolver.cs` | Variantes antes que filas; comentario de clase |
| `P/Application/LinkPurchaseOrderLine.cs` | Variante elegida antes que la fila |
| `P/Application/LinkSupplierProduct.cs` | Lo mismo en la forma mayorista |
| `P/Application/WholesaleOrderEventApplier.cs` | Sólo comentario: por qué no puede abrazarse |
| `P/Application/Ports.cs` | Comentario de `FindManyForUpdateAsync` y `LockVariantsAsync`: el orden |
| `P/Application/SupplierOffersReader.cs` | Usa `IsListCost` |
| `P/Application/SupplierProductCostReader.cs` | Sólo comentario de `IsListCost` |
| `P/Domain/SupplierCost.cs` | Constructor privado |
| `README.md` | Módulo Compras: eliminar un proveedor también se turna |
| `.claude/rules/mayorista-compras.md` | Orden único; fuera «Pendiente aparte»; orden del resolutor y del borrado; `IsListCost` y `SupplierCost` |
| `.claude/rules/sql-entre-modulos.md` | `SupplierDeletionCleanup` lee `variant_id` y toma el candado |

**Modificar (pruebas)**

| Archivo | Responsabilidad del cambio |
|---|---|
| `TI/PurchasesApiHarness.cs` | Las dos esperas comunes |
| `TI/DeleteSupplierApiTests.cs`, `TI/ProductReviewPersistenceTests.cs`, `TI/PurchaseOrderDraftPersistenceTests.cs` | Usan la espera común |
| `TI/Linked/ProductSuppliersApiTests.cs` | Usa las dos esperas comunes |
| `TI/Linked/SupplierProductCleanupTests.cs` | Las tres carreras de eliminar un proveedor |
| `TI/Linked/ProductReviewApiTests.cs` | Orden de candados al resolver |
| `TI/Linked/PurchaseOrderLinkApiTests.cs` | Orden de candados al vincular una línea |
| `TI/Linked/SupplierProductApiTests.cs` | Orden de candados en el alta de mayorista |
| `tests/Modules/Suppliers/Modules.Suppliers.UnitTests/DeleteSupplierHandlerTests.cs` | El paso nuevo y su lugar |
| `TU/SupplierOffersReaderTests.cs` | El vínculo de un mayorista que se desvinculó |
| `TU/SupplierProductTests.cs` | Sólo `From` construye un costo |

## 6. Pasos

Dos bloques, un implementador por bloque y un commit por paso. Primero la prueba (RED), luego el cambio (GREEN). Un RED de compilación se evidencia con
el build, sin contenedores.

### Bloque A — Limpieza (CA-2, CA-4 y CA-5)

**A1. `SupplierCost` sólo por `From` (CA-5).** Primero, en `SupplierProductTests`, `ACostIsBuiltOnlyThroughFrom`: el tipo no tiene constructores públicos
de instancia. RED: hoy tiene uno. Cambio: constructor privado. Siguen en verde `ACostKeepsItsAmountAndNormalizesItsCurrency`,
`TheModelHasNoChangesPendingAMigration` y, filtradas por nombre, `ALinkWithoutCostRoundTripsAsNullAndLaterTakesOne`, `EveryReadForUpdateBringsTheCost` y
`AnExternalLinkRoundTripsItsCostAndCode`.

**A2. `IsListCost` en las ofertas (CA-2).** Primero, en `SupplierOffersReaderTests`, `AFormerWholesalerDoesNotPutItsOldListLinkFirst`: un proveedor **no**
vinculado tiene un vínculo con variante del mayorista y costo guardado, y otro externo preferido; la oferta usa el externo. Nace en verde y se declara así:
con `ALinkedSupplierPrefersTheLinkItCanOrder` cubre las dos mitades de la condición que se reemplaza. Cambio: la línea 87 y el comentario.

**A3. Un solo sondeo (CA-4).** Es refactor de pruebas: no hay RED. Cambio: `WaitUntilWaitingAsync` y `WaitUntilVariantLockWaitsAsync` en el harness, y los
cuatro métodos privados fuera. Para usar `SupplierProductVariantLock.Key` no hace falta esperar a B1: el proyecto de pruebas ya ve los internos de
Infrastructure. En verde, filtradas por nombre, las seis que esperan: `AnOrderCreatedWhileTheDeleteHoldsTheLockSeesTheSupplierGone`,
`ADeleteThatWaitsForAnOrderInFlightSeesItAndIs409`, `AnOrderReceivedWhileWaitingIsLeftOut`, `ADraftSentWhileWaitingIsNotChosen`,
`AChangeCommittedWhileWaitingIsRead` y `ALinkAddedWhileThePreferredIsRemovedBecomesPreferred`. Lo que afirman no cambia.

### Bloque B — Candados (CA-1, CA-3 y CA-6)

**B1. Eliminar un proveedor toma `V` → `P` → `F` (CA-1 y CA-6).** Primero, en `DeleteSupplierHandlerTests`, el doble registra `LockLinkedVariants(...)`, y
`DeleteASupplierWithoutOrdersRemovesItInOneTransactionAndAudits` y `DeleteWhenAnOrderAppearsUnderTheLockIs409InUseAndRollsBack` lo esperan entre `Begin` y
`LockSupplierReferences`. RED de compilación: el método no existe. Se agrega al puerto, con el adaptador, y las de integración se escriben antes de darle
cuerpo. En `SupplierProductCleanupTests`:

- `ALinkAddedWhileThePreferredSupplierIsDeletedBecomesPreferred`: A, preferido, es el único vínculo de la variante y otra transacción tiene su fila. Se
  lanza el `DELETE` del proveedor de A y se espera a que se detenga en ella; se lanza el alta externa de B y se espera a que se detenga en `V`; se suelta la
  fila. Afirma 204, 201 y un solo vínculo, B, preferido. RED: B no espera.
- `DeletingASupplierWaitsForTheVariantBeforeTakingTheSupplier`: otra transacción tiene `V` de una variante del proveedor. Se lanza el `DELETE` y se espera a
  que se detenga en `V`; esa transacción toma entonces `P` compartido, como un alta al guardar, y confirma. Afirma que lo consigue y que el `DELETE`
  responde 204. RED: hoy el `DELETE` no espera a `V`. Con `V` después de `P`, falla con `40P01`.
- `ALinkThatArrivesWhileTheDeleteWaitsIsRemovedUnderItsVariant`: una transacción tiene `P` compartido y el `DELETE` espera ahí; ella inserta un vínculo
  del proveedor hacia la variante B y confirma, mientras otra tiene `V` de B. El `DELETE` se detiene en `V` de B; al soltarlo responde 204 y el proveedor no
  deja vínculos. RED: sin la segunda toma no espera.

Cambio: `SupplierProductVariantLock`, repositorio, puerto, adaptador, handler y comentarios. `DeletingAnUnlinkedSupplierRemovesItsLinks`,
`DeletingAnExternalSupplierWithoutOrdersRemovesItsLinks` y las dos carreras de `DeleteSupplierApiTests` siguen iguales.

**B2. Un solo orden de candados (CA-3).** Primero, tres pruebas con la misma forma: el origen tiene una fila huérfana sembrada por SQL; otra transacción
toma `V` de la variante destino; se lanza la petición y se espera a que se detenga en `V`; esa transacción bloquea la fila con `FOR UPDATE` y confirma.
Afirman que lo consigue, que la petición responde bien y que la fila quedó en la variante destino. RED en las tres: hoy la petición ya tiene la fila y
Postgres aborta una con `40P01`.

- `ProductReviewApiTests.ResolvingAReviewDoesNotHoldTheLinkWhileItWaitsForTheVariant`: `confirm`, 204.
- `PurchaseOrderLinkApiTests.LinkingALineDoesNotHoldTheLinkWhileItWaitsForTheVariant`: `lines/{lineId}/link` con `variantId`, 200.
- `SupplierProductApiTests.LinkingAWholesalerProductDoesNotHoldTheLinkWhileItWaitsForTheVariant`: `POST /supplier-products` con `variantId`, 201.

Cambio: los tres casos de uso **en el mismo commit** (2.3) y los comentarios de `Ports.cs` y del aplicador. Siguen iguales
`TwoPeopleAtTheSameTimeResolveItOnce`, `TwoPeopleLinkingAtTheSameTimeLeaveOneLink`, `TwoLinksAtTheSameTimeLeaveOneAndTheOtherIs409`,
`AnAlreadyLinkedProductIs409AndCanBeApplied`, `AReviewResolvedWhileWaitingIs409AndSavesNothing` y `AnOrphanLinkIsReused`.

**B3. Documentación.** README y las dos reglas. Sin prueba: no hay comportamiento.

Al cerrar cada bloque: los unitarios de Compras (y de Proveedores en el B) y, una vez, las clases de integración que el bloque tocó, mirando antes si otra
sesión corre integración. El gate lo corre la sesión que cierra la rama.

Cobertura: CA-1 → B1 · CA-2 → A2 · CA-3 → B2 · CA-4 → A3 · CA-5 → A1 · CA-6 → B1.

## 7. Atajos prohibidos

- Tomar `V` sólo dentro de `RemoveLinksAsync`, o después de `LockSupplierReferencesAsync`, y dar CA-1 por hecho.
- Escribir en Bootstrapper el namespace, la clave o el ciclo del candado en vez de llamar a `TakeAsync`.
- Quitar o adelantar el segundo conteo de órdenes, que va bajo `P`.
- Cambiar el orden sólo en `ProductReviewResolver`, o en commits separados que dejen los dos órdenes a la vez.
- Atrapar `40P01`, reintentar o traducirlo a 412 para poner en verde una carrera.
- Mover la relectura de la revisión antes de los candados.
- Mover el 409, el 412 o el 422 de los handlers de vincular para acomodar el candado.
- Promover otro preferido al eliminar un proveedor.
- Quitar el `FOR UPDATE` o el `ORDER BY id` de las lecturas de vínculos.
- Usar una pausa fija en una carrera, o aflojar el sondeo para que tolere una petición que no esperó.
- Dejar un segundo constructor accesible en `SupplierCost`, generar una migración o tocar el snapshot de EF.
- Volver a escribir la condición de costo de lista, aunque sea en una prueba.
- Cambiar lo que afirman las pruebas existentes, salvo el paso nuevo en las dos de `DeleteSupplierHandlerTests`.
- Modificar `tests/ArchitectureTests/`.

## 8. Lo que queda al criterio del implementador

- Nombres privados, y los mensajes de las esperas del harness.
- Un ayudante privado para «otra transacción que tiene un candado» si acorta las pruebas, y con qué contexto o conexión se abre.
- El SQL de la espera sobre la fila en B1.
- Cómo se siembra cada vínculo huérfano, con los ayudantes que ya tiene cada clase.
- Si las propiedades de `SupplierCost` son `get` o `get; private init;`, según lo que acepte EF.
- La redacción de comentarios, README y reglas.

No queda a su criterio: la tabla de 2.1, la segunda toma en `RemoveLinksAsync`, que el candado viva sólo en `SupplierProductVariantLock`, ni que los tres
casos de uso de 2.3 cambien juntos.
