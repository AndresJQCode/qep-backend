# 934 - Pedidos: filtrar por nombre del cliente, sin tildes

- **Tarjeta:** 934 (`[backend]`) · **Habilita:** https://trello.com/c/UBftY1Co (frontend)
- **Rama:** `feature/orders-client-name-934` · **Clase:** compleja

## Qué y por qué

`GET /orders` y `POST /orders/export` aceptan `clientName`, para encontrar los pedidos de un cliente por su nombre: hoy sólo se le
busca por CUC. Rebanada 1 de 1.

Contrato aprobado por el owner (2026-12-30): las dos rutas ya existen y conservan su permiso (`quotations.order.read`).
`clientName` va en el query y es texto opcional; ausente o en blanco no filtra. Contiene, sin distinguir mayúsculas ni tildes, en el
nombre o en la razón social. Con `clientName` la exportación no exige `convertedFrom`/`convertedTo`. No hay errores nuevos: exportar
sin coincidencias sigue dando 422 `order.export.empty`. No cambian la respuesta, los demás filtros (se combinan con «y») ni los
trabajos ya en cola.

Criterios de aceptación, copiados de la tarjeta (la numeración es de este spec):

- **CA-1.** «perez» encuentra los pedidos de «Ana Pérez», y «Pérez» los de «Ana Perez»; «munoz» encuentra «Muñoz».
- **CA-2.** Encuentra por razón social («Lulo» trae el pedido de «Lulo SAS», cuyo contacto es Carla Ruiz).
- **CA-3.** `%`, `_` y `\` en el texto se buscan literales.
- **CA-4.** Sólo busca clientes del mismo espacio de trabajo.
- **CA-5.** Un nombre sin coincidencias devuelve cero pedidos, nunca todos.
- **CA-6.** Con `clientName` y `clientCuc`, sólo salen los pedidos del cliente que cumple los dos.
- **CA-7.** `total` y `pendingWholesaleApprovals` respetan el filtro.
- **CA-8.** El Excel trae los mismos pedidos que la lista con ese filtro, y se puede pedir sin fechas.
- **CA-9.** Un trabajo de exportación encolado antes del cambio se procesa igual.
- **CA-10.** La búsqueda sin tildes tiene un índice que la soporta; si se decide no crearlo, el spec dice por qué con una medida.

Fuera de esta rebanada: ignorar tildes en las demás búsquedas (clientes, Mensajería, cotizaciones de proyecto) y el filtro por nombre
en el copiloto.

Prototipo: no (decisión del owner)

Necesidad: https://trello.com/c/M2uBYuMi

Evidencia: ninguna

## Diseño

El nombre no vive en el pedido. Se resuelve a ids de cliente contra Customers y luego se filtra `Order.ClientId`, igual que el CUC.
`IOrderRepository` **no cambia**: `clientIds` ya llega a la lista, al total, a `pendingWholesaleApprovals`, a la pregunta por filas y a
los lotes del Excel.

| Capa | Pieza | Qué hace |
| --- | --- | --- |
| `Modules.Customers.Infrastructure` | Migración `AddCustomerNameSearchIndexes` | Función `customers.fold_accents` y dos índices GIN trigram de expresión |
| `Modules.Customers.Infrastructure` | `CustomerNameSearchSql` (constantes) y `CustomerRepository` | La consulta sin tildes |
| `Modules.Customers.Application` | `ICustomerRepository.SearchIdsByNameOrBusinessNameAsync` | Puerto del repositorio |
| `Modules.Quotations.Application` | `IQuotationCustomerLookup.SearchIdsByNameOrBusinessNameAsync` | Puerto hacia Customers |
| `Bootstrapper` | `QuotationCustomerLookup` | Adaptador; sólo delega |
| `Modules.Quotations.Application` | `OrderListing.ResolveClientIdsAsync` | Resuelve CUC y nombre y los cruza. Lo usan los tres consumidores |
| `Modules.Quotations.Api` | `OrderEndpoints` | `clientName` en las dos rutas |

### Base de datos

`unaccent()` es `STABLE` en sus dos formas (comprobado en `pg_proc`), así que Postgres no la acepta en un índice de expresión. El repo no
tiene un envoltorio: Messaging la usa como diccionario de su configuración de texto `messaging.es_unaccent`, que no sirve para
«contiene». El `Up`, en este orden, con `migrationBuilder.Sql`:

```sql
CREATE EXTENSION IF NOT EXISTS unaccent WITH SCHEMA public;

CREATE OR REPLACE FUNCTION customers.fold_accents(value text) RETURNS text
LANGUAGE sql IMMUTABLE PARALLEL SAFE STRICT
AS $$ SELECT public.unaccent('public.unaccent'::regdictionary, value) $$;

CREATE INDEX "IX_customers_name_folded_trgm"
    ON customers.customers USING gin (customers.fold_accents(name) gin_trgm_ops);

CREATE INDEX "IX_customers_business_name_folded_trgm"
    ON customers.customers USING gin (customers.fold_accents(business_name) gin_trgm_ops);
```

- El nombre calificado (`public.`) y el diccionario explícito hacen que el resultado no dependa del `search_path`.
- `Down`: `DROP INDEX IF EXISTS` de los dos y luego `DROP FUNCTION IF EXISTS customers.fold_accents(text)`. **No** quita la extensión:
  la usa Messaging.
- **El `Up` no borra ni reescribe datos ni columnas, y es aditivo:** los pods viejos escriben clientes con los índices nuevos sin
  saberlo. No necesita corte.
- **Permisos:** `unaccent` es una extensión de confianza, como `pg_trgm`: basta `CREATE` sobre la base, que el usuario de migraciones ya
  ejerció. La migración de Messaging que la crea ya está en `origin/main`, así que donde esté aplicada el `CREATE EXTENSION` no hace nada.
- Los índices trigram actuales se quedan: sirven a las búsquedas que no cambian.

**Medida** (2026-12-30, contenedor desechable `postgres:18-alpine`, la imagen de las pruebas; 200 000 clientes sintéticos en 10 espacios
de trabajo, 20 000 en el consultado):

| Qué | Resultado |
| --- | --- |
| Construir los dos índices | 554 ms + 216 ms |
| Término raro, sin índice | 18,6 ms (evalúa los 20 000 del espacio de trabajo) |
| Término raro, con índice | 0,4 ms (`BitmapOr` de los dos índices) |
| «perez», 1 449 coincidencias, con índice | 3,5 ms |
| «a», que no forma un trigrama | 15,8 ms por el índice de `tenant_id` |

El plan genérico, con el patrón como parámetro, también usa los dos índices.

`Decisión tomada: crear los dos índices sobre un envoltorio IMMUTABLE propio, customers.fold_accents; alternativa: columnas generadas name_folded y business_name_folded, o no indexar; se deshace con: el Down de la migración; fuente: pg_proc, la medida de arriba y el precedente AddCustomerIdentificationNormalizedIndex. La columna generada reescribe la tabla con bloqueo total y duplica el dato.`

`Decisión tomada: CREATE INDEX normal, dentro de la transacción de la migración; alternativa: CONCURRENTLY con suppressTransaction, como AddMessagesConversationCreatedIndex; se deshace con: una migración nueva que los recree con CONCURRENTLY; fuente: todas las migraciones de Customers indexan así, y la medida: menos de un segundo de bloqueo de escrituras (las lecturas siguen) con 200 000 clientes. CONCURRENTLY se justificó en messaging.messages por su volumen de webhooks y obliga a manejar índices inválidos. El número real de clientes en producción no se miró.`

### Consulta

`CustomerNameSearchSql`, `internal static`, en su propio archivo junto al repositorio, con constantes (así `SqlQueryRaw` recibe un texto
constante):

```csharp
public const string FoldedName = "customers.fold_accents(name)";
public const string FoldedBusinessName = "customers.fold_accents(business_name)";

// {0} es el tenant y {1} el texto ya recortado. Primero se quitan las tildes y después se escapa.
private const string Pattern =
    """'%' || replace(replace(replace(customers.fold_accents({1}), '\', '\\'), '%', '\%'), '_', '\_') || '%'""";

public const string MatchingIds =
    $$"""
    SELECT id AS "Value" FROM customers.customers
    WHERE tenant_id = {0} AND customers.fold_accents({1}) <> ''
      AND ({{FoldedName}} ILIKE {{Pattern}} ESCAPE '\' OR {{FoldedBusinessName}} ILIKE {{Pattern}} ESCAPE '\')
    """;
```

El orden del patrón importa. `unaccent` convierte `％`, `＿` y `＼` (ancho completo) en `%`, `_` y `\`: si se escapa antes de quitar
tildes, esos caracteres entran como comodines, y una barra final da error de Postgres. Por eso el escape va en SQL y no con
`EscapeLikeWildcards`. Y un texto hecho sólo de marcas diacríticas queda vacío: sin `<> ''` el patrón sería `%%` y saldrían todos (CA-5).
Las dos cosas se comprobaron en el contenedor, y también que un nombre con la tilde separada (NFD) se encuentra.

Firma nueva en `ICustomerRepository`, y la misma en `IQuotationCustomerLookup`:

```csharp
Task<IReadOnlySet<Guid>> SearchIdsByNameOrBusinessNameAsync(Guid tenantId, string term, CancellationToken cancellationToken);
```

El repositorio recorta el texto, devuelve un conjunto vacío si queda en blanco y corre
`dbContext.Database.SqlQueryRaw<Guid>(CustomerNameSearchSql.MatchingIds, tenantId, trimmed)`.

`Decisión tomada: un método nuevo en los dos puertos; alternativa: cambiar SearchIdsByNameAsync o FindIdsByNameAsync; se deshace con: borrar el método y sus llamadas; fuente: ListProjectQuotations usa el primero y Mensajería el segundo, y la tarjeta pide que no cambien.`

`Decisión tomada: quitar las tildes en Postgres a los dos lados con la misma función; alternativa: normalizar el texto en C#, como NameMatching de Geography; se deshace con: cambiar CustomerNameSearchSql; fuente: Geography compara en memoria sobre listas de decenas de filas; dos normalizaciones distintas se desalinean sin error.`

`Decisión tomada: sin tope de ids; alternativa: el tope que Mensajería le pasa a FindIdsByNameAsync; se deshace con: un LIMIT en la consulta; fuente: SearchIdsByCucAsync no tiene tope y el comentario de SearchIdsByNameAsync lo explica: un tope deja fuera filas sin avisar, y aquí daría un total equivocado. Costo aceptado: un texto de una letra manda a la consulta de pedidos los ids de casi todos los clientes del espacio de trabajo, igual que hoy un fragmento común del CUC.`

`Decisión tomada: entran los clientes inactivos e incompletos, y el nombre de un fusionado no trae al que quedó; alternativa: sumar al que quedó con WithSurvivors, como el CUC; se deshace con: devolver merged_into_id en la consulta y pasar por WithSurvivors; fuente: el comentario de SearchIdsByNameAsync: la fila muestra el nombre del que quedó, así que buscar el nombre viejo no debe traerla. El id del fusionado sí sale si coincide: un pedido que conserve ese id muestra ese nombre.`

### Pedidos

`OrderListing.ResolveClientIdsAsync` reemplaza a `ResolveClientIdsByCucAsync` en sus tres llamadas:

```csharp
public static async Task<IReadOnlyCollection<Guid>?> ResolveClientIdsAsync(
    IQuotationCustomerLookup customerLookup, Guid tenantId, string? clientCuc, string? clientName, CancellationToken cancellationToken)
```

| `clientCuc` | `clientName` | Devuelve |
| --- | --- | --- |
| en blanco | en blanco | `null`: no filtra y no consulta a Customers |
| con texto | en blanco | los ids del CUC, como hoy |
| en blanco | con texto | los ids del nombre |
| con texto | con texto | la intersección, que puede ser vacía |

Vacío nunca se convierte en `null`: es la diferencia entre «ninguno» y «todos» (CA-5). Las dos consultas van una después de la otra,
porque comparten `DbContext`. `clientId` sigue siendo un filtro aparte y `OrderRepository.Filtered` ya lo combina con «y».

- `ListOrdersQuery`, `ExportOrdersCommand` y `OrdersExportFilters` suman `string? ClientName = null` **al final**. El copiloto
  (`CopilotDocumentTools`) y las pruebas construyen con posicionales y siguen compilando sin tocarlos.
- `ExportOrdersValidator.NarrowsWithoutDates` suma `ClientName` con `IsNullOrWhiteSpace`.
- `ExportOrdersHandler` guarda `ClientName` en el trabajo, y `OrdersExportProcessor` lo vuelve a resolver al correr, como el CUC.
- Un trabajo viejo no trae la propiedad: queda en `null` y no filtra (CA-9).
- **Rollout:** un pod viejo que tome un trabajo con `ClientName` ignoraría el campo. En la práctica no ocurre: nadie manda `clientName`
  hasta que salga el frontend, que va después. El cierre de la tarjeta lo dice: primero el backend desplegado del todo.

`Decisión tomada: sin longitud máxima ni regla nueva en los validadores; alternativa: MaximumLength(200) con 422; se deshace con: una regla en ExportOrdersValidator y un validador para la lista; fuente: el contrato dice «Errores: ninguno nuevo», y clientCuc y orderNumber tampoco tienen tope. Recortar el texto en silencio cambiaría lo que se busca.`

`Decisión tomada: un solo resolvedor que cruza los dos filtros; alternativa: un segundo parámetro de ids en IOrderRepository; se deshace con: separar el método; fuente: IOrderRepository recibe un único clientIds en cuatro métodos, y tres copias del cruce podrían desalinear el Excel de la lista.`

### Alternativas descartadas

- **Camino corto: reutilizar `SearchIdsByNameAsync`.** No mira la razón social ni ignora tildes; incumple CA-1 y CA-2.
- **SQL de Quotations sobre `customers.customers`.** Salta el puerto `IQuotationCustomerLookup` que ya existe para esto.
- **Traer los nombres y compararlos en memoria.** Carga el padrón entero en cada búsqueda.
- **`HasDbFunction` para escribirlo en LINQ.** El repo no lo usa; su patrón para expresiones es SQL con constantes.

## Código a imitar

| Pieza | Archivo |
| --- | --- |
| Migración con índice de expresión | `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/Migrations/20261024061856_AddCustomerIdentificationNormalizedIndex.cs` |
| Extensión creada por Customers | `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/Migrations/20260829034102_AddCustomersNameTrigramIndex.cs` |
| Constantes SQL compartidas con la prueba del índice | `CustomerIdentificationSql`, en `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/CustomerDuplicateQueries.cs` |
| Consulta de ids con alias `"Value"` | `FindIdsMergedIntoAsync`, en `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/CustomerMergeStore.cs` |
| Método de los puertos y adaptador | `SearchIdsByCucAsync`, en `CustomerRepository.cs`, `IQuotationCustomerLookup.cs` y `src/Bootstrapper/QuotationCustomerLookup.cs` |
| Pruebas de índice y de consulta | `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerDuplicateQueriesTests.cs` |
| Prueba de `Up` y `Down` | `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerCompletenessMigrationTests.cs` |
| Filtro en lista y Excel | `ListFiltersByClientCuc`, en `OrderListApiTests.cs`, y `ExportByOrderNumberNeedsNoDates`, en `OrderExportApiTests.cs` |

## Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: el `Up` no borra datos; TDD; `docs/estado.md` no se toca en la rama. § Convenciones: todo método de
  repositorio recibe `tenantId`; Application no referencia EF Core ni Npgsql.
- `CLAUDE.md` § Verificación y § Ejecución de planes: por bloques, integración filtrada por nombre de prueba, sin gate.
- `.claude/rules/customers.md`: la expresión de un índice vive en la constante y en la migración, iguales carácter por carácter, y sólo
  una prueba con `EXPLAIN` lo detecta; una ficha puede ser incompleta o fusionada.
- `.claude/rules/build-y-despliegue.md`: migración expand/contract, generada con el factory de diseño; una extensión sin esquema falla
  con `3F000` si no existe `public`.
- `.claude/rules/pruebas-y-entorno-local.md`: hosts prestados o propios; quien corre el procesador de exportaciones usa `RentAsync`.
- `.claude/rules/sql-entre-modulos.md`: no se agrega SQL entre módulos; el cruce va por el puerto.
- `.claude/rules/quotations-pos-catalog.md`: se abre antes de tocar Quotations.

## Archivos

Bloque A, Customers y adaptador:

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/Migrations/<fecha>_AddCustomerNameSearchIndexes.cs` y su `.Designer.cs` (crear) | Extensión, función e índices; `Down` |
| `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/Migrations/CustomersDbContextModelSnapshot.cs` | Lo regenera `dotnet ef`; no debe traer cambios de modelo |
| `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/CustomerNameSearchSql.cs` (crear) | Las expresiones y la consulta, una sola vez |
| `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/CustomerRepository.cs` | `SearchIdsByNameOrBusinessNameAsync` |
| `src/Modules/Customers/Modules.Customers.Application/ICustomerRepository.cs` | Firma y comentario |
| `src/Modules/Quotations/Modules.Quotations.Application/IQuotationCustomerLookup.cs` | Firma y comentario: razón social, sin tildes, sin tope, sin el que quedó |
| `src/Bootstrapper/QuotationCustomerLookup.cs` | Delegar |
| `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerNameSearchTests.cs` (crear) | Consulta, índices y migración |
| `tests/Bootstrapper/Bootstrapper.UnitTests/PosCustomerLookupTests.cs` | Doble: `NotSupportedException` |
| `tests/Bootstrapper/Bootstrapper.UnitTests/ShopifyAdaptersTestDoubles.cs` | Doble: `NotSupportedException` |
| `tests/Modules/Customers/Modules.Customers.UnitTests/CustomerWhatsAppDirectoryRaceTests.cs` | Doble: `NotSupportedException` |
| `tests/Modules/Customers/Modules.Customers.UnitTests/CustomerWriteDoubles.cs` | Doble: `NotSupportedException` |
| `tests/Modules/Customers/Modules.Customers.UnitTests/EngagementTestBed.cs` | Doble: `NotSupportedException` |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsTestDoubles.cs` | `StubQuotationCustomerLookup`: `IdsByNameOrBusinessName` y `LastNameOrBusinessNameTerm`. Bloque B: `StubOrderListRepository.LastAwaitingClientIds` |
| `.claude/rules/customers.md` | Regla: expresión en dos lugares, quitar tildes antes de escapar, `REINDEX` si cambian las reglas de `unaccent` |

Bloque B, pedidos:

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Quotations/Modules.Quotations.Application/OrderListing.cs` | `ResolveClientIdsAsync` |
| `src/Modules/Quotations/Modules.Quotations.Application/ListOrders.cs` | `ClientName` en la consulta y su uso |
| `src/Modules/Quotations/Modules.Quotations.Application/ExportOrders.cs` | Comando, filtros guardados, validador y handler |
| `src/Modules/Quotations/Modules.Quotations.Application/OrdersExportProcessor.cs` | Resolver `ClientName` al correr |
| `src/Modules/Quotations/Modules.Quotations.Api/OrderEndpoints.cs` | `clientName` en lista y exportación |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/ListOrdersHandlerTests.cs` | Resolución y cruce |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/ExportOrdersValidatorTests.cs` | Fechas opcionales |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/ExportOrdersHandlerTests.cs` | Trabajo guardado, vacío y JSON viejo |
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/OrdersExportProcessorTests.cs` | Filtro al correr y trabajo viejo |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationsApiHarness.cs` | `businessName` opcional en `CreateActiveCustomerAsync`; recibe `CreateWholesaleOrderAsync` con `clientId` opcional |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderEditsApiTests.cs` | Usa el `CreateWholesaleOrderAsync` del harness |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderListApiTests.cs` | Lista de punta a punta |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderExportApiTests.cs` | Excel de punta a punta |
| `README.md` | `clientName` en la fila de `/orders` y en «Pedidos: datos propios y pedido manual» |

## Pasos

Un solo implementador, dos bloques y una revisión por bloque. Cada paso es un commit. El RED por compilación se muestra con la salida del
build, sin contenedores.

### Bloque A: búsqueda en Customers

**Paso 1. Migración (CA-10).** En `CustomerNameSearchTests`, primero:

- `TheFoldedIndexesExistOnNameAndBusinessName`: `pg_indexes.indexdef` de los dos índices contiene `fold_accents` y `gin_trgm_ops`.
- `FoldAccentsRemovesAccentsAndIsImmutable`: `fold_accents('Muñoz PÉREZ')` da `Munoz PEREZ` y `pg_proc.provolatile` es `i`.
- `RevertingDropsTheIndexesAndTheFunctionAndKeepsTheExtension`: en una base propia, migra hasta esta migración y vuelve a la anterior;
  no quedan índices ni función, `unaccent` sigue y un cliente sembrado antes conserva nombre y razón social.

Cambio: la migración, generada con
`dotnet ef migrations add AddCustomerNameSearchIndexes --project src/Modules/Customers/Modules.Customers.Infrastructure --context CustomersDbContext -o Persistence/Migrations`.
Sale vacía, porque EF no modela índices de expresión; se llena a mano.

**Paso 2. Consulta (CA-1 a CA-5, CA-10).** En `CustomerNameSearchTests`, contra el repositorio real:

- `ANameMatchesWithoutAccentsOrCase` (`Theory`): `perez`→`Ana Pérez`, `Pérez`→`Ana Perez`, `munoz`→`Luis Muñoz`, `MUÑOZ`→`Luis Munoz`,
  y ` perez ` con espacios→`Ana Pérez`.
- `ABusinessNameMatches`: `lulo` trae a Carla Ruiz, con razón social `Lulo SAS`; un cliente sin razón social no rompe la consulta.
- `WildcardsAreLiteral` (`Theory`): con `Aseo 100% Puro`, `Aseo 100 Puro`, `Red_Norte`, `RedXNorte`, `Sur\Este` y `SurEste`, el texto
  `100%` trae sólo el primero, `d_N` sólo `Red_Norte` y `r\E` sólo `Sur\Este`. Con los mismos datos, `％` trae sólo `Aseo 100% Puro` y
  `＼` sólo `Sur\Este`, sin error.
- `ATermThatMatchesNobodyIsEmpty` (`Theory`): `zzzz`, `"   "` y `"\u0301"` dan un conjunto vacío.
- `OnlyTheTenantsCustomersMatch`: el mismo nombre en dos espacios de trabajo devuelve sólo el propio.
- `InactiveCustomersMatchAndAMergedNameDoesNotBringTheSurvivor`: el inactivo sale; con `Marta Vieja` fusionada en `Marta Nueva`, `vieja`
  no devuelve el id de `Marta Nueva`.
- `TheSearchUsesBothFoldedIndexes`: con `SET enable_seqscan = off`, `EXPLAIN` de `CustomerNameSearchSql.MatchingIds` (cambiando `{0}` y
  `{1}` por `@tenant` y `@term`) nombra los dos índices. Si el planificador elige el índice de `tenant_id` por las pocas filas, la
  prueba siembra más clientes de otro espacio de trabajo y corre `ANALYZE`; no se relaja lo que afirma.

Cambio: `CustomerNameSearchSql`, el método en `ICustomerRepository` y `CustomerRepository`, y los cinco dobles.

**Paso 3. Puerto y adaptador.** No lleva prueba propia: el adaptador es una delegación de una línea y la cubren los pasos 5 y 7 por HTTP.
Cambio: el método en `IQuotationCustomerLookup`, `QuotationCustomerLookup` y `StubQuotationCustomerLookup`, y la regla en `customers.md`.

Cierre del bloque: build, unitarias de Customers y Bootstrapper, y la clase `CustomerNameSearchTests` una vez. También
`RefsAndIdsByNameReadOnlyThisTenant`, sin cambios: Mensajería sigue igual.

### Bloque B: filtro en pedidos

**Paso 4. Lista, unitarias (CA-5, CA-6, CA-7).** En `ListOrdersHandlerTests`:

- `ListResolvesTheNameFilterToClientIdsBeforeSearching`: `ClientName = "perez"` llega al puerto y sus ids al repositorio.
- `ListWithCucAndNameKeepsOnlyTheClientsThatMeetBoth`: CUC {A, B} y nombre {B, C} buscan sólo {B}.
- `ListWithANameThatMatchesNoCustomerSearchesForNoClient`: `LastClientIds` es vacío y **no** `null`.
- `ABlankNameDoesNotFilterNorTouchCustomers` (`Theory`: `null`, `""`, `"  "`): `LastClientIds` es `null` y el puerto no se llamó.
- `PendingWholesaleApprovalsUseTheSameClients`: `LastAwaitingClientIds` trae los mismos ids.

Cambio: `ResolveClientIdsAsync`, `ListOrdersQuery.ClientName` y el handler. Las pruebas del CUC siguen en verde sin tocarlas.

**Paso 5. Lista, HTTP (CA-1, CA-2, CA-4 a CA-7).** En `OrderListApiTests`:

- `ListFiltersByClientNameIgnoringAccents`: pedidos de `Ana Pérez` y de `Carla Ruiz` (razón social `Lulo SAS`). `clientName=perez` trae
  sólo el primero con `total` 1, `clientName=Lulo` sólo el segundo, y `clientName=nadie` trae cero con `total` 0.
- `ListCombinesClientNameAndCuc`: dos clientes `Ana Pérez` y `Ana Perez`; con el nombre y el CUC del segundo sale sólo su pedido, y con el
  CUC de un tercero que no se llama así salen cero.
- `ListByClientNameCountsOnlyItsPendingWholesaleApprovals`: un pedido mayorista sin aprobar de cada uno de dos clientes; con el nombre de
  uno, `pendingWholesaleApprovals` es 1, y sin filtro es 2.
- `ListByClientNameStaysInsideTheTenant`: el mismo nombre con pedido en otro espacio de trabajo no aparece.

Cambio: `clientName` en `ListOrdersAsync` y los dos ayudantes del harness.

**Paso 6. Exportación, unitarias (CA-5, CA-6, CA-8, CA-9).**

- `ExportOrdersValidatorTests`: sumar `ClientName` a `AcceptsNoDatesWhenFilteringBy…` (renombrar a
  `AcceptsNoDatesWhenFilteringByOrderNumberCucOrName`) y a `ABlankOrderNumberOrCucStillRequiresBothDates`, con `"  "`.
- `ExportOrdersHandlerTests.ExportByClientNameStoresTheTermAndAsksForItsClients`: sin fechas, el trabajo guarda `ClientName` y
  `LastExportSearch.ClientIds` son los del nombre.
- `ExportOrdersHandlerTests.ExportWithANameThatMatchesNoCustomerIsRejectedAsEmpty`: `order.export.empty` y nada en cola.
- `ExportOrdersHandlerTests.AJobSerializedBeforeTheNewFiltersStillReads`: el mismo JSON viejo deja `ClientName` en `null`.
- `OrdersExportProcessorTests.FiltersByTheStoredClientNameAndCuc`: con los dos guardados, el repositorio recibe la intersección.
- `OrdersExportProcessorTests.AJobStoredBeforeTheClientNameRunsWithoutThatFilter`: JSON sin la propiedad, `ClientIds` es `null` y sale la
  fila.

Cambio: `ExportOrdersCommand`, `OrdersExportFilters`, `NarrowsWithoutDates`, el handler y el procesador. Se borra
`ResolveClientIdsByCucAsync`, que ya no tiene llamadores.

**Paso 7. Exportación, HTTP (CA-8).** En `OrderExportApiTests`, con `RentAsync` porque corre el procesador:

- `ExportByClientNameNeedsNoDatesAndMatchesTheList`: dos pedidos de `Ana Pérez` y uno de otro cliente. `export?clientName=perez`, sin
  fechas, responde 202, y los números de pedido del Excel son los mismos que da la lista con `clientName=perez`.
- `ExportByAClientNameWithoutMatchesIsUnprocessable`: 422 `order.export.empty`.

Cambio: `clientName` en `ExportOrdersAsync` y el README.

Cierre del bloque: build, unitarias de Quotations, ArchitectureTests, y `OrderListApiTests` y `OrderExportApiTests` una vez cada una.
`ProjectQuotationListApiTests` corre filtrada por nombre: su búsqueda no cambia.

## Atajos prohibidos

- Cambiar `SearchIdsByNameAsync`, `FindIdsByNameAsync` o `CustomerRepository.FilteredQuery` para que ignoren tildes.
- Declarar `IMMUTABLE` la función `public.unaccent`, o indexar sin el envoltorio.
- Escapar comodines en C# antes de quitar las tildes, o copiar `EscapeLikeWildcards` a otro archivo.
- Poner un `LIMIT` a los ids o recortar el texto en silencio.
- Convertir un conjunto vacío en `null`, o escribir `if (ids.Count > 0)` antes de filtrar.
- Repetir el cruce de CUC y nombre en el handler de la lista, en el de la exportación y en el procesador.
- Guardar en el trabajo los ids resueltos en vez del texto.
- Meter `ClientName` en medio de los parámetros posicionales.
- Comprobar el índice sólo por su existencia, sin `EXPLAIN` de la consulta real.
- Que las pruebas de la consulta usen un doble de `ICustomerRepository` que imite a `unaccent`.
- Editar una migración ya aplicada o quitar los índices trigram actuales.

## Lo que queda al criterio del implementador

- Nombres de variables y ayudantes privados, y la redacción de los comentarios.
- Cómo siembra `CustomerNameSearchTests`: por dominio o por SQL, como sus vecinas.
- Los datos de ejemplo que no nombra un criterio.
- Si `ResolveClientIdsAsync` evita la segunda consulta cuando el CUC ya dio vacío.
- Cuántas filas siembra la prueba del `EXPLAIN`.

No queda a su criterio: las firmas, los nombres de función e índices, el orden de quitar tildes y escapar, ni los casos de prueba.
