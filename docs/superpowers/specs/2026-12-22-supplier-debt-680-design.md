# Compras: deuda de los proveedores de un producto (tarjeta 680) — diseño

Repo: `qep-backend` · Rama: `chore/supplier-debt-680` · Base: `develop` `d6daf5dd5` · Tarjeta: 680 `[backend]` (<https://trello.com/c/LoMsluYd>).
Spec de origen: [`615`](2026-12-22-purchases-product-suppliers-615-design.md).

Risk: bajo. Cambian tres comportamientos (qué costo guarda la confirmación, qué 422 gana en un alta con dos errores y el turno del `DELETE`); lo
demás es refactor. Sin ruta, campo ni código nuevo, sin cambio de arquitectura y sin migración.

## 1. Qué y por qué

**Pedido (tarjeta 680, copia íntegra):**

> **Deuda.** Viene de https://trello.com/c/GcHx3wUp (615, Compras: proveedores de un producto). Necesidad: https://trello.com/c/Q0NadTgn.
>
> **Pendientes (hallazgos de la revisión que no cumplían «Qué se corrige ya»):**
> - [ ] `SupplierCostRecorder` (`SupplierCostRecorder.cs:24`) sólo mira `order.IsLinked` (foto de la orden): si el proveedor se vincula después de
>   enviar una orden externa y luego se confirma, escribe costo en vínculos de mayorista (línea ~60) y puede crear un vínculo externo para un
>   mayorista vinculado (línea ~66), cosa que el `POST` rechaza con 422. Decidir (mirar el vínculo vigente del proveedor) y dejar probado o
>   documentado.
> - [ ] `LinkSupplierProductHandler`: en el alta de un vínculo mayorista, la forma del cuerpo se valida antes de `cost_from_wholesaler`; un
>   `unitCost: 0` da `validation.failed` (igual que pasaba en el PUT, corregido en la 615).
> - [ ] Posible código duplicado: `SupplierProductCostRules.cs` (`AddRequiredTo` y `EnsureCostPresent`) expresan la misma regla, «costo y moneda
>   obligatorios».
> - [ ] Posible grupo de datos: `UnitCost` y `Currency` viajan siempre juntos (entidad, comandos, DTO y tuplas de `ProductSuppliersReader`); un
>   tipo pequeño de costo.
> - [ ] Concurrencia: el candado por variante no se toma al quitar un vínculo preferido (`DeleteSupplierProductHandler` sólo bloquea la fila); si
>   se borra el preferido mientras se da de alta otro, la variante puede quedar sin preferido hasta el siguiente cambio. Decidir si se toma el
>   candado en el `DELETE`.
>
> **Criterios de aceptación:**
> - Cada pendiente queda corregido con su prueba, o descartado con evidencia escrita en la tarjeta.
>
> **Bloqueada por** la rama de la 615 hasta que su merge esté en develop.

La 615 ya está en `develop` (merge `53702edd9`).

El criterio, partido por pendiente (la numeración es de este spec):

- **CA-1.** Confirmar una orden externa no escribe el costo de un vínculo cuyo costo sale de la lista de un mayorista, ni crea un vínculo externo
  para un proveedor que hoy es mayorista vinculado. Con prueba.
- **CA-2.** En el alta de un mayorista, `unitCost` o `currency` presentes responden siempre `cost_from_wholesaler`, también con otro error de forma en
  el cuerpo. Con prueba.
- **CA-3.** «Costo y moneda obligatorios» está escrito una sola vez. Con prueba.
- **CA-4.** El costo y su moneda son un solo tipo en el dominio y en Application. Lo que se queda plano lleva su evidencia.
- **CA-5.** Quitar un vínculo se turna con quien decide el preferido de esa variante. Con prueba de la carrera.

Prototipo: ninguno
Necesidad: https://trello.com/c/Q0NadTgn
Evidencia: ninguna

Decisiones pendientes del owner: ninguna.

## 2. Diseño

Términos de `docs/glosario.md`: **Producto del proveedor** (`SupplierProduct`, aquí «vínculo»), **Proveedor** y **Proveedor preferido**. «Costo de
lista», «costo guardado», «pendiente» y «huérfano» son los de la 615. Ningún término nuevo.

| Pendiente | Decisión |
|---|---|
| 1. Costo al confirmar | Se corrige: manda el vínculo vigente del proveedor |
| 2. Orden del 422 en el alta | Se corrige el orden; el caso `unitCost: 0` de la tarjeta no ocurre (evidencia en 2.2) |
| 3. Regla repetida | Se corrige: queda `AddRequiredTo` |
| 4. Tipo de costo | Se corrige en dominio y Application; comandos y DTO HTTP se quedan planos (evidencia en 2.4) |
| 5. Candado en el `DELETE` | Se corrige: el `DELETE` toma el candado |

### 2.1 CA-1: `SupplierCostRecorder` mira el vínculo vigente

`order.IsLinked` es `SupplierTenantId is not null`, una foto del momento en que se creó la orden. `SupplierLinking.EnsureLinkedAsync` vincula un
proveedor que ya existía con el mismo documento, así que una orden externa ya enviada puede confirmarse con su proveedor vinculado. Pasa por los dos
caminos que llaman al registrador.

**Cambio.** `SupplierCostRecorder` recibe `IPurchasesSupplierLookup`. Conserva la salida temprana por `order.IsLinked`. Después de descartar las
variantes que no existen, y antes del candado, lee una vez el proveedor con `FindAsync(order.TenantId, order.SupplierId)`. Por variante:

| Proveedor hoy | Vínculos de ese proveedor con la variante | Qué hace |
|---|---|---|
| sin vincular, o ya no está en el directorio | alguno | registra el costo en todos (igual que hoy) |
| sin vincular, o ya no está en el directorio | ninguno | crea el externo y `MarkIfFirstAsync` (igual que hoy) |
| mayorista vinculado | con `SupplierVariantId` (costo de lista) | **no lo toca**: ni costo, ni versión, ni fecha |
| mayorista vinculado | externo (costo guardado) | registra el costo |
| mayorista vinculado | ninguno | **no crea nada** |

- El externo de un proveedor que hoy es mayorista sí recibe el costo: su costo sigue siendo el de la fila, así lo lee `SupplierProductCostReader` y así
  lo deja editar el `PUT`.
- Sin crear el vínculo no se pierde el dato: el costo confirmado queda en la línea de la orden, y la persona vincula por el catálogo del mayorista.
- La confirmación no falla por esto: el proveedor ya confirmó.

**La condición «costo de lista» se escribe una vez.** Hoy está en `SupplierProductCostReader.ReadAsync` y repetida en
`UpdateSupplierProductHandler` (`costFromList`); el registrador sería la tercera. Sale a
`SupplierProductCostReader.IsListCost(SupplierProduct link, PurchasesSupplierRef? supplier)`, estático y público: `link.SupplierVariantId` con valor y
`supplier?.LinkedTenantId` con valor. La usan los tres. `SupplierOffersReader.Choose` no cambia: decide qué vínculo **se puede pedir**, otra pregunta
que hoy tiene la misma respuesta.

**Carrera que queda, documentada:** si el proveedor se vincula entre esa lectura y el commit, el costo se escribe como hoy. No se cierra: Proveedores
y Compras no comparten un candado de vinculación. El efecto es inocuo mientras siga vinculado, porque la lectura nunca usa la fila de un costo de
lista; un externo creado así se quita con el `DELETE`.

### 2.2 CA-2: `cost_from_wholesaler` antes que la forma, en el alta

**Lo que dice la tarjeta, comprobado.** El orden es cierto: `ValidateAndThrowAsync` va antes de la guarda. El ejemplo no: con el resto del cuerpo
válido, `unitCost: 0` ya responde `cost_from_wholesaler`, porque `LinkSupplierProductValidator` sólo llama a `SupplierProductCostRules.AddShapeTo`
dentro del `Otherwise` (la forma externa). El defecto real es otro: con un costo presente **y** otro error de forma (sin destino, con los dos destinos o
con `supplierCode`), hoy gana `validation.failed`.

**Cambio.** En `LinkSupplierProductHandler.HandleAsync`, la guarda del costo pasa a ir después de la autorización y antes del validador:

```csharp
if (command.SupplierVariantId is not null && (command.UnitCost is not null || command.Currency is not null))
{
    throw SupplierProductCostRules.CostFromWholesaler();
}
```

El orden queda: 403, 422 `cost_from_wholesaler`, 422 de forma, y lo demás igual. Es la misma regla del `PUT`. El comentario XML del handler se
corrige.

**No es un contrato nuevo.** La 615 § 2.2 dice, sin excepción, «`unitCost` o `currency` presentes: 422 `cost_from_wholesaler`», y el README lo repite.
No cambian rutas, status ni códigos; el código deja de desviarse cuando el cuerpo trae dos errores. Se nombra en el comentario de cierre.

### 2.3 CA-3: una sola regla de «obligatorios»

`AddRequiredTo` declara la regla para el alta y `EnsureCostPresent` la reescribe a mano para la edición, con otro mensaje. Queda `AddRequiredTo`:

- `EnsureCostPresent` se borra.
- `UpdateSupplierProductHandler` gana un `private static readonly InlineValidator<UpdateSupplierProductCommand>` armado con
  `SupplierProductCostRules.AddRequiredTo`, y lo corre con `ValidateAndThrow` donde llamaba a `EnsureCostPresent`: sólo con costo guardado y
  después de la forma. No puede ir en `UpdateSupplierProductValidator`, porque que sea obligatorio depende del vínculo leído.
- `AddRequiredTo` lleva los mensajes que ya tenía la edición, «The unit cost is required.» y «The currency is required.».

Las claves de `errors` no cambian. Cambia sólo el texto en inglés del alta externa sin costo, que era el de fábrica de FluentValidation. Un
`InlineValidator` no es un tipo del ensamblado, así que `ValidationErrorKeyTests` no pide registrarlo ni cambia `ValidationErrorKeys.snapshot.txt`.

### 2.4 CA-4: `SupplierCost`, el costo con su moneda

**Estado hoy.** Las tuplas de `ProductSuppliersReader` ya no existen: la 617 creó `SupplierCost(decimal? UnitCost, string? Currency)` en Application.
Pero admite medio costo, y la entidad, `SupplierOffer` y `UpdateSupplierProductHandler` siguen llevando la pareja suelta. «Los dos o ninguno» lo cuida
sólo `CK_supplier_products_cost`.

**Cambio.** El tipo pasa a Domain y la ausencia se expresa con `null`, igual que `CustomColors` en Identity:

```csharp
public sealed record SupplierCost(decimal UnitCost, string Currency)
{
    public static SupplierCost From(decimal unitCost, string currency) => new(unitCost, currency.Trim().ToUpperInvariant());
}
```

- **`SupplierProduct`:** `UnitCost` y `Currency` se reemplazan por `SupplierCost? Cost`. Firmas: `ForExternal(..., string? supplierCode, SupplierCost cost, now)`,
  `Edit(string? supplierCode, SupplierCost? cost, now)`, `RecordCost(SupplierCost cost, now)`. La comparación «no cambió nada» es la igualdad del
  record. `NormalizeCurrency` se va: normaliza `From`, y todo el código construye con `From`.
- **`PurchasesDbContext`:** `link.ComplexProperty(value => value.Cost, …)` con las mismas columnas: `unit_cost` precisión (14, 2) y `currency`
  `char(3)`.
- **`SupplierProductCostReader.ReadAsync`** devuelve `IReadOnlyDictionary<Guid, SupplierCost?>`: `null` es «sin precio visible» o «sin costo guardado».
- **`SupplierOffer`** lleva `SupplierCost? Cost` en vez de los dos campos; `CostKey` recibe `SupplierCost?`. `ListVariantOffers` y `AddDraftLine` leen de ahí.
- **`UpdateSupplierProductHandler`:** con costo de lista pasa `link.Cost` tal cual; si no, `SupplierCost.From(...)` con `Currencies.Normalize`, como hoy.
  La auditoría sigue nombrando `unitCost` y `currency` por separado, sólo el que cambió.

**Sin migración.** Las columnas, tipos, nulabilidad y el `CHECK` son los mismos. Se comprobó al escribir este spec, en un proyecto suelto con EF Core
10.0.16 y Npgsql 10.0.3: `IMigrationsModelDiffer` entre el mapeo plano y el complejo da **0 operaciones** en los dos sentidos, y las dos columnas salen
`numeric(14,2)` y `char(3)`, nulas. En el repo lo vigila `PurchasesDbContextMappingTests`. **Si esa prueba se pone roja, no se genera una migración: se
para y se reporta.** `PurchasesDbContextModelSnapshot.cs` no se toca: describe el mismo esquema y la próxima migración del módulo lo reescribe.

**Las cuatro lecturas con `FOR UPDATE` nombran las columnas del costo.** `SupplierProductRepository` lee la entidad con
`FromSql("SELECT * … FOR UPDATE")` en `FindManyForUpdateAsync`, `FindForUpdateAsync`, `ListByVariantForUpdateAsync` y
`FindBySupplierVariantsForUpdateAsync`. Con `Cost` como `ComplexProperty` las cuatro fallan: «The required column 'Cost_Currency' was not
present in the results of a 'FromSql' operation».

- **Causa.** `FromSql` no busca las columnas de la tabla, sino las del mapeo por defecto de EF. Ahí una propiedad escalar conserva su
  `HasColumnName`, pero la de un tipo complejo se llama `<Propiedad>_<Campo>` y lo ignora. Se comprobó en un proyecto suelto con EF Core 10.0.16
  y Npgsql 10.0.3, sin base (un interceptor entrega las filas): `GetColumnName()` da `currency` y el mapeo por defecto, `Cost_Currency`; `SELECT *`
  falla y con los alias se lee el costo, también nulo. Las consultas LINQ y los guardados usan la tabla y no fallan.
- **Efecto.** Se caen todos los que cargan el vínculo bloqueado: editar, quitar, preferir, vincular y confirmar. Ni el build ni los unitarios
  lo ven, porque sus dobles no pasan por EF.
- **Cambio.** En las cuatro sentencias, `SELECT *` pasa a `SELECT *, unit_cost AS "Cost_UnitCost", currency AS "Cost_Currency"`. Filtro, orden y
  `FOR UPDATE` no cambian, y el mapeo tampoco. Un comentario, una sola vez y sobre la primera, dice por qué.
- **Por qué el alias repetido y no una constante.** `FromSql` recibe un texto interpolado y convierte cada hueco en parámetro: una constante de
  columnas llegaría como valor, no como SQL. Compartirla obliga a pasar a `FromSqlRaw` con parámetros por posición, y las lecturas con candado del
  repo usan `FromSql`. La red de que las cuatro sigan completas es la prueba de A1b.
- **Alcance, revisado en todo `src/`.** No hay otro `FromSql` sobre `supplier_products`. `PurchaseOrderRepository` la lee con `SqlQuery` a una fila propia
  y Bootstrapper sólo borra en ella: no pasan por el mapeo. Las otras entidades con `ComplexProperty` (Identity, Suppliers, Support, Tenancy y Wms) no
  se leen con `FromSql`; por eso el precedente `CustomColors` no mostraba el problema.

**Lo que se queda plano, con su evidencia:**

- `LinkSupplierProductRequest`, `UpdateSupplierProductRequest`, `ProductSupplierDto` y el DTO de `offers`: son el JSON aprobado en la 615 y la 617
  (`unitCost` y `currency` al mismo nivel). Anidarlos cambia el contrato HTTP.
- `LinkSupplierProductCommand` y `UpdateSupplierProductCommand`: son planos a propósito, y su comentario lo dice, para que `errors` traiga `unitCost` y
  `currency`. Además reciben la entrada **sin validar**, donde medio costo sí existe y hay que poder decir cuál falta.
- `PurchaseOrder` y sus líneas: ahí la moneda es de la orden y no de cada costo; no es la misma pareja.

### 2.5 CA-5: el `DELETE` toma el candado de la variante

**La carrera.** El `DELETE` del preferido A está sin confirmar; el alta de B toma el candado, cuenta los demás, todavía ve a A y no marca a B. Se
confirman los dos y queda B solo y sin preferencia, aunque A se haya quitado primero.

**Cambio** en `DeleteSupplierProductHandler`, con el orden de `SetPreferredSupplierProductHandler`:

1. `FindAsync` (sin rastreo), antes de la transacción: 404 si no está. Da la variante.
2. Abre la transacción. Si hay `VariantId`, `LockVariantsAsync(tenantId, [variantId])`. Un pendiente no tiene variante y no toma nada.
3. `FindForUpdateAsync`: 404 si se quitó mientras se esperaba.
4. Compara la versión: 412. Cubre también que el vínculo haya cambiado de variante durante la espera, porque `LinkTo` y `LinkToNewProduct` suben
   `Version`.
5. Borra, audita, guarda y confirma, como hoy.

El candado va **antes** que la fila: al revés, se abrazaría con `preferred` y con `SupplierCostRecorder`, que toman primero la variante. El orden de las
guardas que ve el cliente no cambia (403, 404, 412).

**Se conserva:** quitar el preferido no promueve a otro (615, CA-2). Si el alta de B gana el turno, B no se marca porque A existía, y al quitar A la
variante queda sin preferido. Es el resultado correcto de ese orden, no la carrera.

### 2.6 Alternativas descartadas

- **1, camino corto: sólo documentar.** Dejaría filas que el `POST` rechaza con 422, y un costo viejo que reaparece como guardado al desvincular.
- **1, camino corto: salir si el proveedor está vinculado.** Dejaría sin costo al vínculo externo, que sí es de costo guardado.
- **1, volver vinculada la orden, o rechazar la confirmación:** la orden se pidió como externa; es otra decisión de producto.
- **2, camino corto: descartarlo porque `unitCost: 0` ya funciona.** Dejaría el alta y la edición con reglas distintas para el mismo cuerpo.
- **2, agregar la regla del costo al validador:** respondería `validation.failed`, no el código del contrato.
- **3, camino corto: compartir sólo los textos.** La regla seguiría escrita dos veces.
- **4, camino corto: descartarlo, o usar `SupplierCost` sólo en el handler.** La entidad seguiría admitiendo medio costo, y el repo ya tiene el patrón para
  evitarlo.
- **4, un `Money` en BuildingBlocks:** patrón transversal nuevo, que nadie pidió.
- **4, dejar `UnitCost` y `Currency` como atajos calculados en la entidad:** dos formas de leer lo mismo.
- **4, camino corto: volver a `UnitCost` y `Currency` planos para que `SELECT *` sirva.** Deshace CA-4 por un detalle de lectura.
- **4, renombrar las columnas a `Cost_UnitCost` y `Cost_Currency`:** pide una migración y rompe el SQL que las lee por nombre.
- **4, bloquear los ids y leer después por LINQ** (como `PurchaseOrderRepository`): dos sentencias donde basta una; allá hace falta por las líneas.
- **5, camino corto: dejarlo.** El índice único evita dos preferidos, pero no evita quedar en cero.
- **5, promover a otro al borrar:** contradice la 615, CA-2.
- **5, bloquear la fila y después la variante:** interbloqueo con `preferred`.

### 2.7 Para registrar

- **Fuera de esta tarjeta, misma carrera por otra ruta:** `SupplierDeletionCleanup` (Bootstrapper) borra con SQL los vínculos de un proveedor eliminado, sin el
  candado de sus variantes. Un alta simultánea de otro proveedor puede quedar sin preferencia. La tarjeta sólo nombra `DeleteSupplierProductHandler`, y
  cerrarla toca Bootstrapper y el orden con `SupplierReferenceLock`. Quien cierra la rama crea una tarjeta `[backend]` de deuda.
- **Avisos esperados del gate:** ninguno del cambio. No toca `tests/ArchitectureTests/`, Bootstrapper, BuildingBlocks ni referencias entre proyectos, y sí
  corre integración de Purchases. Sólo puede salir el de un `testhost` de otra sesión.
- **Despliegue:** nada especial; un pod viejo y uno nuevo leen y escriben las mismas columnas.

## 3. Código a imitar

`P/` = `src/Modules/Purchases/Modules.Purchases.`, `TI/` = `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/`.

| Pieza | Archivo del repo que hace lo mismo |
|---|---|
| `SupplierCost` con `From`, y `null` como «no hay» | `src/Modules/Identity/Modules.Identity.Domain/` (`CustomColors`) |
| `ComplexProperty` opcional sobre dos columnas nulas | `src/Modules/Identity/Modules.Identity.Infrastructure/Persistence/IdentityDbContext.cs` (`CustomColors`) |
| `FOR UPDATE` con `FromSql` interpolado (sin precedente de los alias) | `P/Infrastructure/Persistence/SupplierProductRepository.cs` |
| `InlineValidator` estático dentro del caso de uso | `src/Modules/Support/Modules.Support.Application/Tickets/CreateTicket.cs` (`EmailFormat`) |
| `cost_from_wholesaler` antes de la forma, y su prueba | `P/Application/UpdateSupplierProduct.cs`; `ACostOnAWholesalerIsCostFromWholesalerEvenIfItsShapeIsInvalid` |
| Leer, candado de la variante, fila, versión | `P/Application/SetPreferredSupplierProduct.cs` |
| Leer el proveedor de una orden | `P/Application/TransitionPurchaseOrder.cs` |
| Esperar un bloqueo sin pausa fija | `TI/ProductReviewPersistenceTests.cs` (`WaitUntilSearchWaitsAsync`) y `TI/DeleteSupplierApiTests.cs` (`WaitUntilBlockedAsync`) |
| Vincular un proveedor por SQL en una prueba | `TI/Linked/WholesaleCrossTenantGuardTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`:
  - TDD con evidencia literal de RED y GREEN; el implementador no corre el gate y filtra la integración por nombre de prueba.
  - **El `Up` de una migración nunca borra datos.** Aquí no hay migración, y no se genera ninguna.
  - Validador aunque el dominio valide; ningún status HTTP se arma en un handler; 403 y nunca 404 para otro tenant.
  - Auditoría en la misma transacción.
  - Los `.cs` se editan con la herramienta de edición, no con PowerShell.
  - Cada commit lleva la línea `Session:`. `docs/estado.md` no se toca en la rama.
- `.claude/rules/mayorista-compras.md`:
  - el costo es de lista o guardado y nunca se mezclan; el de lista no se guarda en la fila;
  - el preferido lo decide sólo `SupplierProductPreference`, con el candado antes de contar y antes de las filas;
  - confirmar deja el costo por los **dos** caminos, no toca Catalog y no emite auditoría propia del vínculo;
  - las filas de los vínculos se bloquean con `FOR UPDATE` en orden de id: los alias no tocan ni el orden ni el candado;
  - `SupplierOffersReader` es el único que elige el vínculo de una oferta: su orden no cambia.
- `.claude/rules/sql-entre-modulos.md`: `supplier_products` se lee y se borra por nombre de columna desde Bootstrapper; ningún nombre cambia.
- `.claude/rules/build-y-despliegue.md` y `.claude/rules/pruebas-y-entorno-local.md`: Kiri como motor en Windows; lo que no toca base ni HTTP va en
  `*.UnitTests`.

## 5. Archivos

`TU/` = `tests/Modules/Purchases/Modules.Purchases.UnitTests/`.

**Crear**

| Archivo | Responsabilidad |
|---|---|
| `P/Domain/SupplierCost.cs` | El costo sin IVA con su moneda |

**Modificar (producción)**

| Archivo | Cambio |
|---|---|
| `P/Domain/SupplierProduct.cs` | `Cost` y las tres firmas |
| `P/Infrastructure/Persistence/PurchasesDbContext.cs` | `ComplexProperty` |
| `P/Infrastructure/Persistence/SupplierProductRepository.cs` | Alias del costo en los cuatro `FromSql` y su comentario |
| `P/Application/SupplierProductCostReader.cs` | Sin el record viejo, `SupplierCost?` e `IsListCost` |
| `P/Application/ProductSuppliersReader.cs` | Lee `SupplierCost?` y aplana en el DTO |
| `P/Application/SupplierOffersReader.cs` | `SupplierOffer.Cost` y `CostKey` |
| `P/Application/ListVariantOffers.cs`, `P/Application/AddDraftLine.cs` | Leen `offer.Cost` |
| `P/Application/SupplierProductCostRules.cs` | Mensajes en `AddRequiredTo`; se va `EnsureCostPresent` |
| `P/Application/UpdateSupplierProduct.cs` | Regla compartida, `IsListCost` y `SupplierCost` |
| `P/Application/LinkSupplierProduct.cs` | Orden de la guarda, `SupplierCost.From` y comentario |
| `P/Application/SupplierCostRecorder.cs` | Vínculo vigente del proveedor |
| `P/Application/DeleteSupplierProduct.cs` | Candado de la variante y comentario |
| `README.md` | Módulo Compras: confirmar con el proveedor ya vinculado, y el turno del `DELETE` |
| `.claude/rules/mayorista-compras.md` | Las mismas dos reglas, `IsListCost`, `SupplierCost` y los alias que pide un `FromSql` sobre `supplier_products` |

`PurchasesRegistration.cs` no cambia: `SupplierCostRecorder` se registra por tipo y `IPurchasesSupplierLookup` ya está registrado.

**Modificar (pruebas)**

| Archivo | Cambio |
|---|---|
| `TU/SupplierProductTests.cs` | Pruebas de `SupplierCost`; firmas |
| `TU/SupplierCostRecorderTests.cs` | Proveedor vinculado después de enviar; constructor |
| `TU/LinkSupplierProductHandlerTests.cs` | Orden del 422 y mensajes; firmas |
| `TU/UpdateSupplierProductHandlerTests.cs` | Mensajes; firmas |
| `TU/DeleteSupplierProductHandlerTests.cs` | Cambios durante la espera; firmas |
| `TU/PurchasesFakes.cs` | `FakeSupplierProductRepository`: gancho al tomar el candado de la variante |
| `TU/TransitionPurchaseOrderAutoConfirmTests.cs` | El otro camino con proveedor vinculado; constructor |
| `TU/LinkedPurchaseOrderHandlersTests.cs`, `TU/PurchaseOrderReceivedEventTests.cs`, `TU/TransitionPurchaseOrderEmailTests.cs` | Sólo el constructor de `SupplierCostRecorder` |
| `TU/AddDraftLineHandlerTests.cs`, `TU/ListVariantOffersHandlerTests.cs`, `TU/ProductSuppliersReaderTests.cs`, `TU/SetPreferredSupplierProductHandlerTests.cs`, `TU/SupplierCatalogTests.cs`, `TU/SupplierOffersReaderTests.cs` | Sólo firmas y acceso a `Cost` |
| `TI/SupplierProductPersistenceTests.cs` | Ida y vuelta del costo nulo; el costo en las cuatro lecturas con `FOR UPDATE`; firmas |
| `TI/Linked/ProductSuppliersApiTests.cs` | La confirmación con el proveedor ya vinculado y la carrera del `DELETE` |

`TU/PurchasesDbContextMappingTests.cs` no se modifica: es la red de «sin migración».

## 6. Pasos

Dos bloques, un implementador por bloque y un commit por paso. En cada paso va primero la prueba (RED), luego el cambio (GREEN). Si el RED es de
compilación, la evidencia es la salida del build y no se levantan contenedores.

### Bloque A — Un solo costo y una sola regla (pendientes 4 y 3)

**A1. `SupplierCost` en el dominio (CA-4).** Primero:

- en `SupplierProductTests`, `ACostKeepsItsAmountAndNormalizesItsCurrency`: `SupplierCost.From(12500m, " cop ")` da `12500` y `"COP"`. RED de
  compilación;
- en `SupplierProductTests`, `AWholesalerLinkIsBornWithoutACost`: `LinkedTo` deja `Cost` nulo;
- en `SupplierProductPersistenceTests`, `ALinkWithoutCostRoundTripsAsNullAndLaterTakesOne`: guarda un `LinkedTo` y lo lee con `Cost` nulo; le registra 9.000
  COP, guarda y, en otro scope, lo lee con ese costo y versión 2.

Cambio: `SupplierCost`, `SupplierProduct`, el mapeo, los lectores, las ofertas y sus llamadores. Las pruebas que ya existen cambian de firma y de
acceso, **no de valores esperados**. En verde al final: los unitarios de Purchases, con `TheModelHasNoChangesPendingAMigration`, y
`AnExternalLinkRoundTripsItsCostAndCode` de `SupplierProductPersistenceTests`. `ALinkWithoutCostRoundTripsAsNullAndLaterTakesOne` lee con
`FindForUpdateAsync` y queda en verde en A1b.

**A1b. Las lecturas con `FOR UPDATE` traen el costo (CA-4).** Se agregó con la rama ya implementada: es un commit nuevo encima, sin reescribir los
anteriores. Primero, en `SupplierProductPersistenceTests`, la teoría `EveryReadForUpdateBringsTheCost`, con un caso por método
(`FindManyForUpdateAsync`, `FindForUpdateAsync`, `ListByVariantForUpdateAsync` y `FindBySupplierVariantsForUpdateAsync`):

- guarda un `LinkedTo` con 9.000 COP registrados, que las cuatro consultas encuentran;
- en otro scope y dentro de una transacción lo lee con el método del caso, y afirma una sola fila con ese costo.

RED real, de ejecución y contra el código actual: se corre filtrada por su nombre y los cuatro casos fallan con «The required column
'Cost_Currency' was not present…». Un fallo de compilación o de contenedor no vale como RED.

Cambio: los alias en las cuatro sentencias, el comentario y la línea de `.claude/rules/mayorista-compras.md`. En verde al final, filtradas por nombre: los
cuatro casos, `ALinkWithoutCostRoundTripsAsNullAndLaterTakesOne` y `TheRowsForUpdateComeTrackedInIdOrderAndSaveTheirChanges`.

**A2. Una sola regla de obligatorios (CA-3).** Primero:

- en `LinkSupplierProductHandlerTests`, `AnExternalWithoutCostAndCurrencySaysBothAreRequired`: sin ninguno, los errores son exactamente
  `UnitCost` «The unit cost is required.» y `Currency` «The currency is required.». RED: hoy sale el texto de fábrica;
- en `UpdateSupplierProductHandlerTests`, `AnExternalEditWithoutCostAndCurrencySaysBothAreRequired`: los mismos literales. Nace en verde; es la red del
  `EnsureCostPresent` que se borra, y se declara así.

Cambio: `AddRequiredTo` con mensajes, el `InlineValidator` de la edición y el borrado de `EnsureCostPresent`.

Al cerrar el bloque: unitarios de Purchases completos y `ValidationErrorKeyTests` sin tocar su snapshot.

### Bloque B — Comportamiento (pendientes 1, 2 y 5)

**B1. Confirmar con el proveedor ya vinculado (CA-1).** Primero, en `SupplierCostRecorderTests`, con una orden externa y el proveedor vinculado después
de enviarla:

- `ASupplierLinkedAfterSendingKeepsItsListCostUntouched`: el vínculo con variante del mayorista queda con `Cost` nulo, versión 1 y la misma fecha, y
  no nace otro. RED;
- `ASupplierLinkedAfterSendingDoesNotGetAnExternalLink`: sin vínculos previos no queda ninguno. RED;
- `AnExternalLinkOfASupplierLinkedAfterSendingStillTakesTheCost`: con un externo y uno de mayorista a la misma variante, sólo el externo recibe el costo.
  RED.

En `TransitionPurchaseOrderAutoConfirmTests`, `ConfirmingOnSendWithALinkedSupplierCreatesNoExternalLink`: el otro camino, con `AutoConfirmOnSend`, confirma
la orden y no crea vínculo. RED.

En `ProductSuppliersApiTests`, `ConfirmingAfterTheSupplierWasLinkedCreatesNoLink`: crea y envía una orden externa, vincula ese proveedor con otro tenant por
SQL y confirma; la confirmación responde bien y la lista de proveedores del producto llega vacía. RED.

Cambio: `IsListCost` (con sus tres usos) y `SupplierCostRecorder`. `EveryLinkOfTheSupplierToTheVariantGetsTheCost`, el mayorista que se
**desvinculó**, sigue en verde sin cambiar lo que afirma.

**B2. El 422 del costo gana en el alta (CA-2).** Primero, en `LinkSupplierProductHandlerTests`,
`ACostOnAWholesalerIsCostFromWholesalerEvenIfTheBodyIsInvalid`: responden `cost_from_wholesaler`, sin guardar nada,

- costo con el destino ausente, costo con los dos destinos y costo con `supplierCode`: RED;
- `unitCost: 0`, `10.123` y moneda `XXX` con el resto válido: ya en verde. Son la evidencia de 2.2 y se declaran así.

Cambio: el orden de la guarda y el comentario del handler. `ACodeOnAWholesalerIsAFieldError` y `ExactlyOneTargetIsRequired`, sin costo, siguen dando
`validation.failed`.

**B3. El `DELETE` se turna (CA-5).** Primero, en `DeleteSupplierProductHandlerTests`, con el gancho del doble al tomar el candado de la variante:

- `ALinkThatChangedWhileWaitingIsStale`: durante la espera otra petición cambia el vínculo de variante; 412 y no se borra. RED: hoy no espera y
  lo borra;
- `ALinkRemovedWhileWaitingIs404`: durante la espera otra petición lo quita; 404 y sin auditoría. RED.

En `ProductSuppliersApiTests`, `ALinkAddedWhileThePreferredIsRemovedBecomesPreferred`:

1. la variante tiene un solo vínculo, el preferido A; una transacción de la prueba bloquea su fila con `FOR UPDATE`;
2. lanza el `DELETE` de A y espera a que quede detenido en esa fila;
3. lanza el alta del externo B y espera a que termine **o** quede detenida en el candado de la variante;
4. suelta la fila y espera las dos respuestas.

Afirma 204, 201 y una sola fila, B, **preferida**. RED: hoy B no espera, ve a A y queda sin preferencia. Las esperas sondean `pg_locks` y `pg_stat_activity` con
tope, sin pausas fijas; la del candado filtra por `SupplierProductVariantLock.Namespace` y la clave de esa variante.

Cambio: `DeleteSupplierProductHandler`. `RemovingThePreferredDoesNotPromoteAnotherOne`, `APendingOrOrphanLinkCanBeRemoved` y
`TheGuardsComeInOrderForbiddenNotFoundStale` siguen igual.

**B4. Documentación.** README y `.claude/rules/mayorista-compras.md`. Sin prueba: no hay comportamiento.

Al cerrar el bloque: una vez las clases `SupplierProductPersistenceTests` y `ProductSuppliersApiTests` completas, mirando antes si otra sesión corre
integración, y `.\scripts\test-feature.ps1 -DryRun` para leer los avisos. El gate lo corre la sesión que cierra.

Cobertura: pendiente 1 → B1 · 2 → B2 · 3 → A2 · 4 → A1 y A1b · 5 → B3.
Por criterio: CA-1 → B1 · CA-2 → B2 · CA-3 → A2 · CA-4 → A1 y A1b · CA-5 → B3.

## 7. Atajos prohibidos

- Generar una migración, o editar el snapshot de EF, para poner en verde `TheModelHasNoChangesPendingAMigration`.
- Dejar `UnitCost` y `Currency` en la entidad junto a `Cost`, o volver nulos los campos de `SupplierCost`.
- Quitar el `ComplexProperty`, o cambiar el nombre de las columnas, para que `SELECT *` vuelva a servir.
- Poner los alias sólo en la lectura que falló primero, o meter las columnas en un hueco de `FromSql` (llegan como parámetro).
- Quitar el `FOR UPDATE` o el `ORDER BY id`, o pasar esas lecturas a LINQ sin candado.
- Dar por probado A1b con los unitarios: sus dobles no pasan por EF.
- Anidar el costo en un cuerpo o en una respuesta HTTP, o en los comandos.
- Copiar la condición de costo de lista en el registrador en vez de usar `IsListCost`.
- Mirar el proveedor sólo en uno de los dos caminos que confirman, o hacerlo en los handlers y no en `SupplierCostRecorder`.
- Hacer fallar la confirmación porque el proveedor se vinculó.
- Atrapar la `ValidationException` del alta para convertirla en `cost_from_wholesaler`.
- Tomar el candado de la variante después de la fila, o fuera de la transacción.
- Promover otro preferido al borrar, o reintentar a ciegas.
- Afirmar que se llamó a `LockVariantsAsync` en vez de lo que pasa mientras se espera, o usar una pausa fija en la prueba de la carrera.
- Cambiar los valores que afirman las pruebas de la 611, la 613, la 615, la 617 o la 619.
- Tocar `ValidationErrorKeys.snapshot.txt`.
- Arreglar `SupplierDeletionCleanup` en esta rama.

## 8. Lo que queda al criterio del implementador

- Nombres privados y del gancho del doble, y cómo se parte el ciclo de `SupplierCostRecorder`.
- Un ayudante de pruebas para construir vínculos externos sin repetir `SupplierCost.From`, si acorta los cambios de firma.
- El SQL de las dos esperas de B3 y su tope.
- Cómo elige la teoría de A1b el método de cada caso, y la redacción del comentario de los alias.
- Dónde queda el `InlineValidator` dentro de `UpdateSupplierProduct.cs`.
- La redacción del README y de la regla.

No queda a su criterio: cuándo se registra o se crea el vínculo (tabla de 2.1), el orden de las guardas y de los candados, los mensajes de 2.3, las
columnas y sus alias, ni qué se queda plano.
