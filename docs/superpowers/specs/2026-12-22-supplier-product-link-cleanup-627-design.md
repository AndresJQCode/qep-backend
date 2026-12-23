# Compras: ordenar el vínculo del producto del proveedor (tarjeta 627) — diseño

Repo: `qep-backend` · Rama: `refactor/supplier-product-link-cleanup-627` · Base: `develop` `93f8ff25b` · Tarjeta: 627 `[backend]`.
Spec de origen: `docs/superpowers/specs/2026-12-22-purchases-supplier-product-link-611-design.md`.

Risk: bajo. No cambia comportamiento. Lo delicado es la fila huérfana, que se reutiliza y no se duplica, y que `CreateVariantAsync` siga sin
buscar por código; las pruebas de la 611 cubren las dos cosas.

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta, tal como llegó en el encargo):**

> **Deuda.** Viene de https://trello.com/c/hjOWWB4h (611). Necesidad: https://trello.com/c/Q0NadTgn.
> Pendientes:
> - M5: `LinkSupplierProductHandler.LinkAsync` repite la forma `if (existing is null) { crear; Add } else { link = existing; … }` en las ramas `variantId` y `newProduct` — src/Modules/Purchases/Modules.Purchases.Application/.
> - M6: `PostLinkAsync` y `EnsureCreatedAsync` duplicados en `SupplierProductApiTests` y `SupplierProductConfirmationTests`; `SupplierProductsMigrationTests` repite el mismo arranque en cinco pruebas (un contenedor cada una); `BuyingTheSameVariantFromAnExternalSupplierDoesNotCreateDoubt` afirma lo que ya cubren otras dos. Solo preparación de pruebas.
> - M7: `(tenantId, code, name, currency, unitCost, now)` viaja junto por `EnsureVariantAsync`, `CreateVariantAsync`, `RunAsync` y `WriteAsync` en el aplicador de la confirmación y el writer del catálogo de Compras, ahora con `reuseByCode`; un record con los datos del producto por crear lo ordena.
> - Vínculos automáticos al confirmar una orden (`WholesaleOrderEventApplier`) no emiten `purchases.supplier_product.linked`; esa acción solo registra los de una persona. Decidir si deben auditarse (si sí, es contrato de auditoría: decisión del owner).

**Criterios de aceptación:**

- **CA-1.** Handler y helpers de pruebas sin la forma duplicada, mismas pruebas en verde.
- **CA-2.** El grupo de datos del producto por crear viaja como un solo valor.
- **CA-3.** La decisión sobre auditar los vínculos automáticos queda escrita (y con prueba sólo si es sí).

Sin cambio de comportamiento, contrato HTTP ni migración.

Prototipo: ninguno
Necesidad: https://trello.com/c/Q0NadTgn
Evidencia: ninguna

## 2. Diseño

Módulo Purchases. Términos de `docs/glosario.md`: **Producto del proveedor** (`SupplierProduct`) y **Proveedor** (`Supplier`). Ninguno nuevo.
«Vínculo huérfano» es el de la 611: su variante propia ya no existe, se lee como «sin vincular» y la fila se reutiliza.

### 2.1 M5: una sola forma de guardar el vínculo (Application)

Método privado en `LinkSupplierProductHandler`:

```csharp
// Sin fila, la crea; con una huérfana, le cambia el destino: el índice único no deja una segunda.
private SupplierProduct AddOrRelink(
    SupplierProduct? existing, Func<SupplierProduct> create, Action<SupplierProduct> relink)
```

- Con `existing` nulo: `create()`, `supplierProducts.Add(...)` y devuelve el nuevo. Con valor: `relink(existing)` y devuelve esa fila.
- La rama `variantId` pasa `SupplierProduct.LinkedTo(...)` y `row => row.LinkTo(variantId, now)`; la de `newProduct` pasa `ForNewProduct(...)` y
  `row => row.LinkToNewProduct(newProduct.Name!, code, now)`.
- Cada rama conserva su validación **antes** de llamarlo (422 en `variantId`, 409 `OwnCodeTakenException`) y su valor de `changed`.
- La fila reutilizada conserva su `SupplierCode`, como hoy: no se refresca.

Descartado:

- Crear siempre y después llamar a `LinkTo`: obliga a un `SupplierProduct` sin destino, estado que el agregado prohíbe.
- Partir el handler en dos `if` por separado (`link ??= …`): sigue repitiendo la decisión en las dos ramas.
- Llevarlo al repositorio: `ISupplierProductRepository` sólo lee y agrega; la decisión es del caso de uso.

`WholesaleOrderEventApplier.LinkByCodeAsync` tiene una forma parecida (huérfano o `Add`), una sola vez en esa clase y con otra fuente (el
diccionario de huérfanos). La tarjeta no la pide y no se toca.

### 2.2 M7: `PurchasesCatalogDraft` (puerto en Application, adaptador en Bootstrapper)

Record nuevo en `WholesalePorts.cs`, junto a `PurchasesCatalogEntry`:

```csharp
public sealed record PurchasesCatalogDraft(
    Guid TenantId,
    string Code,
    string Name,
    string Currency,
    decimal? UnitCost,
    DateTimeOffset OccurredAt);
```

Lleva el tenant y la fecha, como `ExternalProductDraft` de Catalog, que es a lo que se traduce. `IPurchasesCatalogWriter` queda:

```csharp
Task<PurchasesCatalogEntry> EnsureVariantAsync(PurchasesCatalogDraft draft, CancellationToken cancellationToken);
Task<PurchasesCatalogEntry> CreateVariantAsync(PurchasesCatalogDraft draft, CancellationToken cancellationToken);
```

- **`PurchasesCatalogWriter`:** `RunAsync(draft, reuseByCode, ct)` y `WriteAsync(transaction, draft, reuseByCode, ct)`. `RunAsync` valida
  `draft.Code` y pasa `draft with { Code = draft.Code.Trim() }`, como hoy recorta. El recorte del nombre, el costo sólo si es mayor que 0 y el
  punto de guardado no cambian.
- **`WholesaleOrderEventApplier`:** `CreatePendingProductAsync` arma el draft una vez, con el código elegido, y el reintento usa
  `draft with { Code = free }`. `LinkByCodeAsync` arma el suyo con `group.Key` y `first.Name`.
- **`reuseByCode` queda fuera del record:** no es un dato del producto sino la diferencia entre los dos métodos públicos.
- El `<paramref name="code"/>` y el `<paramref name="unitCost"/>` del comentario del puerto pasan a `<see cref="PurchasesCatalogDraft.Code"/>` y
  `<see cref="PurchasesCatalogDraft.UnitCost"/>`.

Descartado:

- Pasar `ExternalProductDraft`: es de Catalog y Compras (Application) no lo ve.
- Un solo método con `reuseByCode` público: borra del puerto la garantía «`CreateVariantAsync` nunca reutiliza» que la regla del repo protege.
- Dejar `TenantId` y la fecha como parámetros aparte: el grupo seguiría viajando partido (CA-2).

### 2.3 M6: preparación de pruebas

- **Ayudantes HTTP:** una copia de `PostLinkAsync(client, tenantId, body, evidence = null)` (la de `SupplierProductApiTests`, que ya escribe la
  evidencia si se le pide) y otra de `EnsureCreatedAsync(response)`, en `LinkedPurchasesHarness`. Las dos clases las llaman con el nombre de la
  clase adelante: un segundo `using static` chocaría con `PurchasesApiHarness` (`NewTenantAsync` existe en las dos).
- **`SupplierProductsMigrationTests`:** fixture anidado `MigratedDatabase : IAsyncLifetime` con `IClassFixture`. Levanta un contenedor, migra
  hasta la versión anterior, crea la réplica de Catalog, siembra, **guarda las huellas de `purchase_orders` y `purchase_order_lines` antes de
  migrar** y migra. Lo usan las tres pruebas que sólo leen el resultado: `TheMigrationLinksAVariantCreatedByAPurchaseFromASingleWholesaler`,
  `TheMigrationSkipsTheDoubtfulOnes` y `TheMigrationLeavesOrdersAndLinesUntouched`.
- `TheMigrationRunsWithoutTheCatalogSchema` se queda con su contenedor: su caso es que el esquema `catalog` no exista. Comparte con el fixture
  un ayudante que recibe si se crea la réplica, así la secuencia de arranque queda escrita una sola vez. De cinco contenedores se pasa a dos.
- **Se borra** `BuyingTheSameVariantFromAnExternalSupplierDoesNotCreateDoubt`: la primera prueba ya afirma la fila completa de
  `AlsoBoughtExternally` y la segunda, el conjunto exacto de variantes sembradas. La línea 11 de la siembra (la compra externa) y su comentario
  se quedan: son el caso que esas dos cubren.

Descartado: un ayudante de arranque sin fixture (quita el texto repetido, no los contenedores) y una base por prueba con `CREATE DATABASE`
(las tres leen el mismo resultado, así que no hace falta aislarlas).

### 2.4 Decisión: los vínculos automáticos no se auditan aparte

`purchases.supplier_product.linked` registra sólo los vínculos que hace una persona. Los que deja o completa la confirmación del mayorista
**no la emiten**. Motivos, verificados en el código:

- El spec 611 § 2.6 ya lo decía: «los cubre `purchases.order.confirmed`, como hoy `LinkLineToCatalog`».
- La confirmación audita `purchases.order.confirmed` con actor `Guid.Empty` en el mismo guardado, y crear el producto audita
  `catalog.product.created` (`ExternalProductWriter.CreateAsync`), también firmado por el sistema. Otra entrada no agrega quién decidió.
- El vínculo pendiente que se completa ya se auditó cuando la persona lo eligió.
- El rastro del vínculo queda en `purchases.supplier_products` (`created_at`, `updated_at`) y en la línea (`created_in_catalog`).
- Emitirla sería cambiar el contrato de auditoría, que es decisión del owner.

Se escribe en `.claude/rules/mayorista-compras.md` y en el comentario de `PurchasesAuditActions.SupplierProductLinked`. No lleva prueba nueva
(CA-3). `WholesaleOrderEventApplierTests.ApprovalConfirmsAndCreatesMissingProducts` ya afirma una única entrada de auditoría en una aprobación
que crea el producto y deja el vínculo.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
|---|---|
| `PurchasesCatalogDraft` | `src/Modules/Catalog/Modules.Catalog.Application/IExternalProductWriter.cs` (`ExternalProductDraft`) |
| Comentario y sitio del record | `src/Modules/Purchases/Modules.Purchases.Application/WholesalePorts.cs` (`PurchasesCatalogEntry`, `PendingProductImage`) |
| `AddOrRelink` | El cuerpo actual de `LinkAsync` en `src/Modules/Purchases/Modules.Purchases.Application/LinkSupplierProduct.cs`; no hay un ayudante igual en el repo |
| Fixture `MigratedDatabase` | `tests/Modules/Support/Modules.Support.IntegrationTests/SupportTaskOriginMigrationTests.cs` |
| Ayudantes HTTP compartidos | `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/LinkedPurchasesHarness.cs` (`PostAsync`, `EnsureSuccessAsync`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia literal; `.cs` con la herramienta de edición, sin mojibake; commits convencionales con la línea `Session:`; las
  ramas no tocan `docs/estado.md`; el implementador no corre el gate; un subagente trabaja con rutas absolutas del worktree.
- `.claude/rules/mayorista-compras.md`: `CreateVariantAsync` nunca reutiliza por código; el vínculo va antes que el código; el choque del índice
  único no se atrapa en el aplicador; un punto de guardado por producto dentro de la transacción de Compras (ruling X2); el producto creado
  nace sin precio ni origen externo.
- `.claude/rules/pruebas-y-entorno-local.md`: una prueba de migración arranca de una base vacía, no de `StartDatabaseAsync` (que ya viene
  migrada); en Windows, Testcontainers necesita `npipe://./pipe/kiri` o cae a Docker Desktop sin avisar.
- `.claude/rules/sql-entre-modulos.md`: nombra `SupplierProductsMigrationTests`, `SupplierProductApiTests` y `SupplierProductConfirmationTests` como
  las que amarran el SQL por nombre: las clases y las pruebas que cita conservan su nombre.

## 5. Archivos

**Crear:** ninguno, aparte de este spec.

**Modificar (producción)**

| Archivo | Responsabilidad del cambio |
|---|---|
| `src/Modules/Purchases/Modules.Purchases.Application/LinkSupplierProduct.cs` | `AddOrRelink` y las dos ramas de `LinkAsync` que lo usan |
| `src/Modules/Purchases/Modules.Purchases.Application/WholesalePorts.cs` | `PurchasesCatalogDraft`, firmas y comentarios de `IPurchasesCatalogWriter` |
| `src/Modules/Purchases/Modules.Purchases.Application/WholesaleOrderEventApplier.cs` | Arma el draft en `CreatePendingProductAsync` y `LinkByCodeAsync` |
| `src/Modules/Purchases/Modules.Purchases.Application/PurchasesAuditActions.cs` | Sólo el comentario de `SupplierProductLinked` |
| `src/Bootstrapper/PurchasesCatalogWriter.cs` | Recibe el draft en sus cuatro métodos |

**Modificar (pruebas)**

| Archivo | Responsabilidad del cambio |
|---|---|
| `tests/Modules/Purchases/Modules.Purchases.UnitTests/LinkedPurchasesFakes.cs` | `FakePurchasesCatalogWriter` con las firmas nuevas; `Calls` y `CreateCalls` conservan su forma |
| `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/LinkedPurchasesHarness.cs` | `PostLinkAsync` y `EnsureCreatedAsync` |
| `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/SupplierProductApiTests.cs` | Usa los del harness; borra sus copias |
| `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/Linked/SupplierProductConfirmationTests.cs` | Lo mismo |
| `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/SupplierProductsMigrationTests.cs` | Fixture, arranque único y la prueba repetida fuera |

**Modificar (documentación):** `.claude/rules/mayorista-compras.md`, con la decisión de § 2.4. `README.md` no cambia: sólo nombra
`CreateVariantAsync`, que conserva nombre y garantía. `docs/glosario.md` y `docs/estado.md` no se tocan en la rama.

## 6. Pasos

Cada paso es un commit. En un refactor la «prueba roja» es otra: las pruebas existentes, filtradas por nombre, quedan verdes **antes** y
**después** sin cambiar lo que afirman. Se guarda la salida literal de las dos corridas.

PowerShell, desde el worktree. Antes de la integración: `$env:Seed__Enabled = "false"`. A cada comando de integración se le agrega en Windows
`-e DOCKER_HOST=npipe://./pipe/kiri`. Abreviaturas de esta sección:

- `UNIT` = `tests/Modules/Purchases/Modules.Purchases.UnitTests`
- `INT` = `tests/Modules/Purchases/Modules.Purchases.IntegrationTests`

### Bloque A — Producción (M5 y M7)

**A1. M5, el handler (CA-1).**

1. Antes: `dotnet test UNIT --filter "FullyQualifiedName~LinkSupplierProductHandlerTests"` en verde. Cubren las cuatro combinaciones:
   `LinkingToAnOwnVariantSavesTheLinkAndAudits`, `ANewProductIsSavedPendingAndNothingIsCreatedInTheCatalog`, `AnOrphanLinkIsReused` y
   `AnOrphanLinkCanBecomeANewProduct`.
2. Cambio: `AddOrRelink` y las dos ramas (§ 2.1).
3. Después: el mismo comando en verde, sin tocar el archivo de pruebas.
4. Commit: `refactor(purchases): share the add-or-relink step of the supplier link (627)`.

**A2. M7, el draft (CA-2).**

1. Antes: `dotnet test UNIT --filter "FullyQualifiedName~WholesaleOrderEventApplierTests"` en verde.
2. Rojo de compilación: cambiar primero `FakePurchasesCatalogWriter` a las firmas nuevas y correr `dotnet build UNIT`. Falla porque
   `PurchasesCatalogDraft` no existe. No hace falta contenedor.
3. Cambio: el record, el puerto, `PurchasesCatalogWriter` y el aplicador (§ 2.2).
4. Después: `dotnet build src/Api` sin errores y el comando del punto 1 en verde. Ninguna aserción de `WholesaleOrderEventApplierTests` cambia.
5. Adaptador real, que las unitarias no ejercitan:
   `dotnet test INT --filter "FullyQualifiedName~MissingProductsAreCreatedWithCostAndNoPrice|FullyQualifiedName~ExistingProductsStayByteForByte|FullyQualifiedName~ThePendingProductIsBornWithTheChosenCodeOnApproval|FullyQualifiedName~ThePendingProductGetsTheNextFreeCodeWhenTheChosenOneWasTakenMeanwhile"`.
   Cubren crear, reutilizar por código, crear el pendiente y el código tomado.
6. Commit: `refactor(purchases): carry the catalog product to create as one draft (627)`.

Cierre del bloque: `dotnet test UNIT` completo y `dotnet test tests/ArchitectureTests/ArchitectureTests --filter "FullyQualifiedName~Purchases"`.

### Bloque B — Pruebas (M6) y decisión

**B1. Ayudantes HTTP (CA-1).**

1. Antes: `dotnet test INT --filter "FullyQualifiedName~SupplierProductApiTests|FullyQualifiedName~SupplierProductConfirmationTests"` en verde.
2. Cambio: mover los dos ayudantes a `LinkedPurchasesHarness`, borrar las copias y quitar los `using` que sobren.
3. Después: el mismo comando en verde y con el mismo número de pruebas. Una búsqueda de `Task<HttpResponseMessage> PostLinkAsync` y de
   `Task EnsureCreatedAsync` en `INT` da una sola definición de cada uno.
4. Commit: `test(purchases): share the supplier link helpers in the linked harness (627)`.

**B2. Prueba de la migración (CA-1).**

1. Antes: `dotnet test INT --filter "FullyQualifiedName~SupplierProductsMigrationTests"` en verde, 5 pruebas.
2. Cambio: el fixture, el arranque único y la prueba repetida fuera (§ 2.3).
3. Después: el mismo comando en verde, 4 pruebas.
4. Comprobar que la cobertura de la prueba borrada sigue: cambiar en la siembra el `supplier_variant_id` nulo de `ExternalLine` por
   `SupplierSecondOfTwo`, correr el comando y ver en rojo las dos pruebas de § 2.3. Deshacer el cambio y volver a verde. Esta edición no se
   commitea.
5. Commit: `test(purchases): run the supplier product migration once per class (627)`.

**B3. La decisión (CA-3).** Sin prueba: no hay comportamiento.

1. Cambio: en `.claude/rules/mayorista-compras.md`, después de la viñeta «El vínculo del producto del proveedor… va antes que el código al
   confirmar», una viñeta corta: la confirmación no emite `purchases.supplier_product.linked`, por qué (§ 2.4) y que cambiarlo es contrato de
   auditoría y lo decide el owner. Y el comentario de `PurchasesAuditActions.SupplierProductLinked`: sólo los vínculos de una persona.
2. Verificación: `dotnet build src/Api` sin errores y `git diff --cached` sin mojibake.
3. Commit: `docs(purchases): record that automatic supplier links are not audited on their own (627)`.

Cobertura: CA-1 → A1, B1, B2 · CA-2 → A2 · CA-3 → B3. El gate (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama.

## 7. Atajos prohibidos

Ante dos caminos, el que respeta los patrones del repo, aunque sea más largo (`docs/atajos.md` del plugin `qcode-dev-ai`). En esta tarjeta:

- Cambiar lo que afirman `LinkSupplierProductHandlerTests` o `WholesaleOrderEventApplierTests` para que pasen.
- Unir `EnsureVariantAsync` y `CreateVariantAsync`, exponer `reuseByCode` en el puerto o hacer que `CreateVariantAsync` busque por código.
- Dejar las firmas viejas como sobrecargas que arman el draft: el grupo seguiría viajando suelto.
- Usar `ExternalProductDraft` en Compras, o agregar una referencia de proyecto para lograrlo.
- Aflojar el agregado (`SupplierProduct` sin destino, setters públicos) para ahorrar una rama en el handler.
- Tomar las huellas de las órdenes **después** de migrar: la prueba pasaría siempre.
- Usar `PurchasesApiHarness.StartDatabaseAsync` en la prueba de la migración: esa base ya viene migrada.
- Emitir `purchases.supplier_product.linked` desde el aplicador, o agregar una prueba nueva para la decisión de no emitirla.
- Una prueba que sólo compruebe las propiedades de `PurchasesCatalogDraft`: es tautológica.
- Mezclar aquí otra limpieza de Compras que la tarjeta no nombra.

## 8. Lo que queda al criterio del implementador

- Nombre de `AddOrRelink` y de sus parámetros, y el orden de los métodos privados.
- Si el draft de `LinkByCodeAsync` va en una variable o directo en la llamada.
- Nombres internos del fixture y del ayudante de arranque, y si las consultas (`RowsAsync`, `ScalarAsync`, `FingerprintAsync`) quedan en la clase o
  pasan al fixture.
- La redacción de la viñeta de la regla, con los motivos de § 2.4.

No queda a su criterio: el nombre y los campos de `PurchasesCatalogDraft`, las dos firmas del puerto, qué prueba se borra ni la decisión de § 2.4.

Sobre auditar los vínculos automáticos: no apareció evidencia de que el código o el spec 611 lo exijan; el § 2.6 de ese spec dice lo contrario.
Si el owner los quiere en la auditoría, es otra tarjeta.
