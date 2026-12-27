# 844 - Clientes: filtrar por etiquetas y exportar con todos los filtros

- Tarjeta: 844 `[backend]` <https://trello.com/c/lPvbbtMs>.
- Rama: `feat/customer-tag-filter-844`, desde `develop` `c05d8f95e`.

## 1. Qué y por qué

El listado de clientes no acepta filtrar por etiqueta, y la exportación ignora Departamento, Ciudad y Ficha: el Excel puede traer clientes que
no están en pantalla.

Necesidad: <https://trello.com/c/VAOkHsLk> (843).
Prototipo: no, decisión del owner.
Evidencia: ninguna.
Habilita: <https://trello.com/c/d6Iypmdl>.

### Contrato aprobado por el owner (2026-12-26)

- `GET /api/v1/tenants/{tenantId}/customers` (permiso `customers.customer.read`): acepta `tagIds`.
- `POST /api/v1/tenants/{tenantId}/customers/export` (mismo permiso): acepta en el query `tagIds`, `departmentIds`, `cityIds` e `isComplete`.
- `tagIds` (uuid repetido, `?tagIds=a&tagIds=b`, opcional): clientes con al menos una de esas etiquetas, en AND con los demás filtros. Ausente o
  vacío no filtra. Una etiqueta borrada o de otro tenant no encuentra a nadie y no da error. `departmentIds`, `cityIds` e `isComplete`
  significan en la exportación lo mismo que en la lista.
- Contactos: sin `contacts`, un `tagIds` con valores incluye los contactos de empresas, como ya hace una búsqueda por texto
  (`CustomerContactsRule`). `contacts=exclude` los sigue ocultando.
- Errores: ninguno nuevo. La exportación valida `isComplete` como la lista (422). `customers.export.empty` y `customers.export.too_many_rows` no
  cambian.
- No cambia: campos de la respuesta, orden, paginación, contenido del Excel y `GET …/customers/tags`.

### Criterios de aceptación

- **CA1.** Con dos etiquetas salen los clientes que tengan cualquiera de las dos, sin repetirse, y `total` coincide.
- **CA2.** `tagIds` se combina en AND con los demás filtros.
- **CA3.** Un contacto de empresa etiquetado sale sin mandar `contacts`, y no sale con `contacts=exclude`; igual en la exportación.
- **CA4.** Una etiqueta borrada o de otro tenant responde 200 sin clientes en la lista.
- **CA5.** La exportación trae los mismos clientes que la lista con los mismos filtros, también con Departamento, Ciudad y Ficha.

Escenarios: ninguno. Fuera: devolver las etiquetas en cada fila; filtrar los clientes sin etiquetas.

## 2. Diseño

**Términos** (de la tarjeta; `docs/glosario.md` todavía no tiene éste y lo escribe `cerrar-rama` en `develop`, no esta rama):

- **Etiqueta** (`Tag`): marca con nombre y color del catálogo del espacio de trabajo que se asigna a los clientes para agruparlos. _Evitar:_ tag.
  Nuevo.

**La causa de la divergencia.** La lista y la exportación declaran sus filtros por separado, y en el repositorio ciudad y ficha se aplican en
`SearchAsync`, fuera de `FilteredQuery`, que es lo único compartido. El arreglo es una sola fuente por capa, con el patrón de Reporting: un
`Filter` crudo, un validador, un `Criteria` resuelto.

### Application

- `CustomerListFilter` (record nuevo): los filtros como llegan del query, **sin valores por defecto**. Así, un filtro nuevo no compila hasta que
  la lista, la exportación y el copiloto decidan qué mandan. Se construye con argumentos con nombre: hay varios `string?` seguidos.

  ```csharp
  public sealed record CustomerListFilter(
      string? Search, string? Name, string? IdentificationNumber, string? Cuc, string? Phone,
      IReadOnlyCollection<Guid>? DepartmentIds, IReadOnlyCollection<Guid>? CityIds,
      string? IsComplete, string? Contacts, IReadOnlyCollection<Guid>? TagIds);
  ```

- `CustomerListFilterValidator : AbstractValidator<CustomerListFilter>`: reemplaza a `ListCustomersValidator`, con las mismas dos reglas y los
  mismos mensajes. Lo usan los dos handlers sobre el filtro, no sobre la query: con `RuleFor(query => query.Filter.IsComplete)` la clave del 422
  pasaría de `isComplete` a `filter.isComplete`. Se registra solo (`AddValidatorsFromAssemblyContaining<CreateCustomerValidator>`).
- `CustomerListCriteria` (record nuevo, sin valores por defecto): lo ya resuelto, que es lo que ve el repositorio.

  ```csharp
  public sealed record CustomerListCriteria(
      string? Search, string? Name, string? IdentificationNumber, string? Cuc, string? Phone,
      IReadOnlyCollection<Guid>? CityIds, bool? IsComplete, IReadOnlyCollection<Guid>? TagIds, bool IncludeContacts);
  ```

  `CityIds`: `null` no filtra y vacía no encuentra a nadie, como hoy (departamento y ciudad sin intersección). `TagIds`: `null` no filtra; el
  traductor convierte la lista vacía en `null`.
- `CustomerListing` (clase `internal static` nueva), el único traductor de filtro a criterio. `ResolveCityIdsAsync` se muda aquí desde
  `ListCustomersHandler`, sin cambios:

  ```csharp
  public static Task<CustomerListCriteria> ResolveAsync(
      CustomerListFilter filter, ICustomerGeographyLookup geographyLookup, CancellationToken cancellationToken);
  ```

- `CustomerContactsRule.IncludeContacts(CustomerContactsFilter contacts, CustomerListFilter filter)`: recibe el filtro entero y suma
  `filter.TagIds is { Count: > 0 }` a lo que cuenta como búsqueda. Departamento, Ciudad y Ficha siguen sin contar.
- `ListCustomersQuery(Guid TenantId, CustomerListFilter Filter, int Page, int PageSize)` y
  `ExportCustomersCommand(Guid TenantId, CustomerListFilter Filter)`. Los dos handlers hacen, en este orden: `EnsureAuthorized`,
  `ValidateAndThrowAsync(Filter)`, `CustomerListing.ResolveAsync`, repositorio. `ExportCustomersHandler` suma
  `IValidator<CustomerListFilter>` (ya tiene `ICustomerGeographyLookup`) y resuelve el criterio una vez, antes de recorrer los lotes.

### Puerto y repositorio

```csharp
Task<(IReadOnlyList<Customer> Items, int Total)> SearchAsync(
    Guid tenantId, CustomerListCriteria criteria, int page, int pageSize, CancellationToken cancellationToken);
Task<IReadOnlyList<Customer>> ListForExportAsync(
    Guid tenantId, CustomerListCriteria criteria, int skip, int take, CancellationToken cancellationToken);
```

- `tenantId` sigue aparte y primero, como pide el encabezado de `ICustomerRepository`.
- `CustomerRepository.FilteredQuery(Guid tenantId, CustomerListCriteria criteria, bool matchBusinessName)` aplica **todos** los filtros; ciudad y
  ficha entran desde `SearchAsync`. `SearchSelectableAsync` (POS) la llama con un criterio que sólo trae `Search` e `IncludeContacts: true`, y su
  consulta no cambia. Los órdenes no se tocan: relevancia en la lista, CUC e id en la exportación.
- La etiqueta se filtra con `EXISTS`, no con un join, para no repetir al cliente que tiene las dos (CA1):

  ```csharp
  var tags = criteria.TagIds.Select(id => new TagId(id)).ToArray();
  query = query.Where(customer => dbContext.CustomerTagAssignments.Any(assignment =>
      assignment.TenantId == tenantId && assignment.CustomerId == customer.Id && tags.Contains(assignment.TagId)));
  ```

  El `TenantId` de la asignación deja sin resultados a la etiqueta ajena, y borrar una etiqueta borra sus asignaciones (`CASCADE` en
  `FK_customer_tags_tags_tag_id`): CA4 sale sin consultar el catálogo.
- **Sin migración.** `IX_customer_tags_tenant_tag` (`tenant_id, tag_id`) existe desde `20261012013630_AddCustomerNotesTagsAndMarketingConsent`, y
  la clave de `customer_tags` es (`customer_id`, `tag_id`).

### Api

`ListCustomersAsync` suma `Guid[]? tagIds = null`. `ExportCustomersAsync` suma `departmentIds`, `cityIds`, `isComplete` (`string?`, para que un
valor raro sea 422 y no 400) y `tagIds`. Rutas, permisos y `Produces` no cambian. Un uuid mal escrito es el 400 del binding, igual que hoy en
`departmentIds`. También lo es `?tagIds=` (la clave sin valor), comprobado con `Guid[]?` en .NET 10: «vacío» en el contrato es una lista sin
valores, que en el query es no mandar la clave.

### Consumidores revisados

- **Copiloto** (`SearchCustomersTool`): única construcción de `ListCustomersQuery` fuera de la Api. Se adapta a la firma, con `TagIds: null`; su
  herramienta no gana parámetros.
- **Exportación en segundo plano:** no aplica. La de clientes corre dentro del request; `ExportJobWorker` es de cotizaciones y pedidos.
- **Conteo de la exportación:** no hay método aparte; cuenta las filas leídas.
- **POS:** usa `SearchSelectableAsync`, cuya firma no cambia.

### Alternativas descartadas

- **Camino corto:** agregar parámetros sueltos a los dos métodos y copiar los `Where` y `ResolveCityIdsAsync` en la exportación. Duplica código y
  repite la causa: el próximo filtro se vuelve a olvidar en un lado.
- **Validar `isComplete` a mano en la exportación** (`ParseOrThrow`, como hoy `contacts`): deja dos copias de la regla.
- **Un join con `customer_tags` y `Distinct`:** repite filas y rompe el orden por relevancia y el conteo.
- **Compartir el `Any` con `CustomerAudienceRepository.InAudience`:** ahí va dentro de un OR con otras condiciones y EF no traduce una expresión
  invocada; el mismo motivo por el que `FilteredQuery` repite sus bloques.
- **`[AsParameters]` en los dos endpoints:** ningún endpoint del repo lo usa; sería un patrón nuevo.
- **422 para una etiqueta que no existe:** contradice el contrato.

Decisión tomada: agrupar los filtros en `CustomerListFilter` y `CustomerListCriteria`; alternativa: parámetros sueltos en `SearchAsync` y `ListForExportAsync`; se deshace con: volver a desplegar los campos en las firmas, sin tocar datos ni contrato.

Decisión tomada: el copiloto no gana filtro por etiqueta; alternativa: agregar `tagIds` al esquema de `search_customers`; se deshace con: sumar el parámetro a la herramienta y pasarlo en `CustomerListFilter`.

## 3. Código a imitar

| Pieza | Ejemplo |
| --- | --- |
| `CustomerListFilter`, `CustomerListCriteria` y su validador | `src/Modules/Reporting/Modules.Reporting.Application/ReportingFilters.cs` (`OrdersReportFilter`, `OrdersReportCriteria`, `OrdersReportFilterValidator`) |
| Query con `Filter`, página y tamaño | `src/Modules/Reporting/Modules.Reporting.Application/ListOrdersReport.cs` |
| `CustomerListing` | `src/Modules/Quotations/Modules.Quotations.Application/OrderListing.cs` |
| `EXISTS` por etiqueta | `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/CustomerAudienceRepository.cs` (`InAudience`) |
| Parámetro repetido en la ruta | `departmentIds` en `src/Modules/Customers/Modules.Customers.Api/CustomerEndpoints.cs` |
| Integración de la lista | `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerContactsListApiTests.cs` |
| Integración de la exportación | `TheExportFollowsTheSameContactsRule` en `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerExportApiTests.cs` |
| Crear, asignar y borrar etiquetas por HTTP | `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerEngagementApiTests.cs` (`PostTagAsync`, `PutTagsAsync`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Convenciones del backend»: aislamiento de tenant en doble capa (el handler revalida antes del repositorio y todo método recibe
  `tenantId`), 422 con el mapa `errors` y ningún status armado a mano.
- `CLAUDE.md`, «Reglas duras»: TDD con evidencia; la rama no toca `docs/estado.md`.
- `CLAUDE.md`, «Verificación»: el implementador filtra por nombre de prueba y no corre el gate.
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición; rutas absolutas del worktree.
- `.claude/rules/customers.md`: un cliente puede ser `Incomplete`, sin ciudad ni CUC; no cambies el `null` de esos campos.
- `.claude/rules/pruebas-y-entorno-local.md`: lógica en unitarias; integración con `RentAsync()`, y host propio sólo con motivo escrito (la
  exportación cambia `ICustomerExportStorage` por un doble); `Seed__Enabled=false`; `DOCKER_HOST=npipe://./pipe/kiri` en Windows.

## 5. Archivos

Crear:

- `src/Modules/Customers/Modules.Customers.Application/CustomerListFilters.cs`: `CustomerListFilter`, `CustomerListFilterValidator`,
  `CustomerListCriteria` y `CustomerListing`.
- `tests/Modules/Customers/Modules.Customers.UnitTests/CustomerListingTests.cs`: la traducción de filtro a criterio.
- `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerTagFilterApiTests.cs`: `tagIds` en la lista.

Modificar, en `src/`:

- `src/Modules/Customers/Modules.Customers.Application/ListCustomers.cs`: nueva forma de la query, sin validador propio ni `ResolveCityIdsAsync`.
- `src/Modules/Customers/Modules.Customers.Application/ExportCustomers.cs`: nueva forma del comando, validador y criterio.
- `src/Modules/Customers/Modules.Customers.Application/CustomerContactsFilter.cs`: `IncludeContacts` con el filtro y las etiquetas.
- `src/Modules/Customers/Modules.Customers.Application/ICustomerRepository.cs`: las dos firmas y sus comentarios.
- `src/Modules/Customers/Modules.Customers.Infrastructure/Persistence/CustomerRepository.cs`: todos los filtros en `FilteredQuery`.
- `src/Modules/Customers/Modules.Customers.Api/CustomerEndpoints.cs`: los parámetros de los dos endpoints.
- `src/Bootstrapper/Copilot/CopilotDirectoryTools.cs`: construcción de la query.

Modificar, en `tests/` (los cinco dobles que implementan `ICustomerRepository`, verificados con grep, y las llamadas directas):

- `tests/Modules/Customers/Modules.Customers.UnitTests/CustomerWriteDoubles.cs`: `FakeCustomerRepository`; `SearchCalls` sigue guardando
  `criteria.IncludeContacts`.
- `tests/Modules/Customers/Modules.Customers.UnitTests/EngagementTestBed.cs`: `FakeCustomers`, firmas.
- `tests/Modules/Customers/Modules.Customers.UnitTests/CustomerWhatsAppDirectoryRaceTests.cs`: `FakeRepository`, firmas.
- `tests/Bootstrapper/Bootstrapper.UnitTests/PosCustomerLookupTests.cs`: `PosFakeCustomers`, firmas.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ShopifyAdaptersTestDoubles.cs`: `FakeCustomerRepository`, firmas.
- `tests/Modules/Customers/Modules.Customers.UnitTests/ListCustomersContactsTests.cs`: ayudante `Query`, validador nuevo y casos de etiqueta.
- `tests/Bootstrapper/Bootstrapper.UnitTests/CopilotDirectoryToolsTests.cs`: `ACustomerListIsCappedAt20` lee `query.Filter.Search`.
- `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerMergeExclusionTests.cs`: su llamada directa a `ListForExportAsync`.
- `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerExportApiTests.cs`: las pruebas nuevas de la exportación.

Documentos:

- `README.md`: sección corta «Clientes: filtros de la lista y de la exportación», antes de «Clientes: documento repetido, coincidencias y
  anomalías», y su enlace en la fila `…/customers` de la tabla de rutas.
- `.claude/rules/customers.md`: una regla: un filtro nuevo del listado entra en `CustomerListFilter`, `CustomerListCriteria` y `FilteredQuery`,
  nunca en `SearchAsync` ni en `ListForExportAsync` solos.

No se tocan `docs/estado.md` ni `docs/glosario.md` (van en `develop`), migraciones, `ArchitectureTests` ni el registro de dependencias.

## 6. Pasos

Un commit por paso. Unitarias: `Modules.Customers.UnitTests`, salvo donde se diga. Integración: `Modules.Customers.IntegrationTests`, con
Testcontainers y siempre filtrada por nombre: `dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>"`. Un RED de compilación se
demuestra con la salida del build, sin contenedores.

### Bloque 1: una sola fuente de filtros y la exportación completa

1. **Filtro, criterio y traductor.**
   - RED (no compila), en `CustomerListingTests`:
     - `DepartmentsBecomeTheirCitiesAndNarrowTheChosenCities`: departamento con ciudades 1 y 2 más `cityIds` 2 y 3 da sólo la 2; sin intersección
       da una colección vacía, no `null`; sin ninguno de los dos da `null`.
     - `CompletenessIsReadFromItsText`: `TRUE` da `true`, `false` da `false`, ausente da `null`.
     - `AnUnknownCompletenessOrContactsFailsOnItsOwnKey`: `yes` y `all` fallan en `CustomerListFilterValidator` con las claves `IsComplete` y
       `Contacts`.
   - GREEN: `CustomerListFilters.cs`, `IncludeContacts(contacts, filter)`, la nueva forma de `ListCustomersQuery` y `ExportCustomersCommand`, las
     firmas de `SearchAsync` y `ListForExportAsync`, `FilteredQuery` con ciudad y ficha adentro, el copiloto y los cinco dobles. `TagIds` se
     declara aquí en los dos records para no cambiar las firmas dos veces; los endpoints mandan `null`, el repositorio todavía no lo aplica y
     `IncludeContacts` todavía no lo mira.
   - Siguen en verde sin cambiar lo que afirman: `ListCustomersContactsTests` y `ACustomerListIsCappedAt20` (`Bootstrapper.UnitTests`); y en
     integración `ContactsExcludeWinsOverASearch`, `AnUnknownIsCompleteIsAValidationErrorOnThatKey` y `TheRepositoryReadsLeaveTheMergedOut`.
2. **La exportación acepta Departamento, Ciudad y Ficha (CA5).**
   - RED (falla la aserción: hoy el query se ignora), en `CustomerExportApiTests`, integración:
     - `TheExportBringsTheSameCustomersAsTheList`: clientes en dos departamentos y uno incompleto. Para `departmentIds`, `cityIds`, los dos
       cruzados sobre la misma ciudad, `isComplete=true` e `isComplete=false`, los nombres del Excel (columna `Nombre`, con `HeaderColumns`) son
       los esperados, escritos a mano, y los mismos de `ListAsync` con ese query.
     - `TheExportRejectsAnUnknownIsCompleteOnItsKey`: `?isComplete=yes` da 422 con `isComplete` en `errors` (`ValidationFieldsAsync`) y no sube
       ningún archivo.
   - GREEN: los tres parámetros en `ExportCustomersAsync`.

### Bloque 2: etiquetas

3. **Una etiqueta cuenta como búsqueda para los contactos (CA3).**
   - RED, en `ListCustomersContactsTests`:
     - `ATagFilterUnhidesContactsUnlessTheyAreExcluded`, teoría: con una etiqueta, `contacts` ausente da `true`, `include` da `true` y `exclude` da
       `false`.
     - `AnEmptyTagListIsNotASearch`: lista vacía da `false`.

     Y en `CustomerListingTests`, `AnEmptyTagListDoesNotFilter`: lista vacía da `TagIds` `null`; con valores llegan los mismos ids.
   - GREEN: la condición de `TagIds` en `CustomerContactsRule.IncludeContacts` y la normalización en `CustomerListing.ResolveAsync`.
4. **La lista filtra por etiqueta (CA1 a CA4).**
   - RED (falla la aserción), en `CustomerTagFilterApiTests`, integración con `RentAsync()`:
     - `CustomersWithAnyOfTheTagsAreListedOnce`: uno con A, uno con B, uno con las dos y uno sin ninguna; `?tagIds=A&tagIds=B` trae tres filas
       distintas y `total` 3. Con `pageSize=2`, `total` sigue en 3.
     - `TagsNarrowTheOtherFilters`: con `name`, `cityIds` e `isComplete`, cada uno junto a `tagIds`, sale sólo quien cumple los dos.
     - `ATaggedContactIsListedUnlessContactsAreExcluded`: el contacto etiquetado sale sin `contacts`; con `contacts=exclude`, lista vacía y
       `total` 0.
     - `ADeletedOrForeignTagFindsNobody`: 200, sin filas y `total` 0 con una etiqueta asignada y luego borrada, y con una de otro tenant asignada
       a un cliente de ese tenant.
   - GREEN: el `EXISTS` en `FilteredQuery` y `tagIds` en `ListCustomersAsync`.
5. **La exportación filtra por etiqueta (CA3 y CA5).**
   - RED, en `CustomerExportApiTests`, integración, `TheExportFollowsTheTagFilterLikeTheList`: con dos etiquetas, con una etiqueta más
     `departmentIds` y con un contacto etiquetado sin `contacts`, el Excel trae los nombres esperados, sin repetir, y los mismos de la lista. El
     contacto con `contacts=exclude` y una etiqueta borrada dan 422 `customers.export.empty`.
   - GREEN: `tagIds` en `ExportCustomersAsync`.
6. **Cierre del bloque.** README y regla de `customers.md`. Una corrida de las clases `CustomerTagFilterApiTests`, `CustomerExportApiTests`,
   `CustomerContactsListApiTests` y `CustomerSelectableSearchTests` (el POS comparte `FilteredQuery`), las unitarias de Customers y Bootstrapper,
   `dotnet build src/Api/Api.csproj` y `.\scripts\test-feature.ps1 -DryRun`.

## 7. Atajos prohibidos

- Copiar en `ListForExportAsync` o en `ExportCustomersHandler` los `Where` de ciudad y ficha, o `ResolveCityIdsAsync`.
- Exportar llamando a `SearchAsync` por páginas: su orden por relevancia empata y puede saltar o repetir filas entre lotes.
- Filtrar en memoria después de leer: rompe `total` y el tope de filas.
- Resolver ids de clientes por etiqueta en el handler y mandarlos en un `IN`.
- Quitar el `TenantId` de la asignación en el `EXISTS`, o consultar el catálogo de etiquetas para responder un error.
- Dar valores por defecto a los records nuevos, o construirlos por posición, para tocar menos archivos.
- Declarar `isComplete` como `bool?` en la exportación: un valor raro pasaría de 422 a 400.
- Comparar la exportación sólo contra la lista, sin nombres esperados escritos a mano: si las dos fallan igual, la prueba pasa.
- Cambiar lo que afirma una prueba existente para que pase; sólo se adaptan firmas y construcciones.

## 8. Lo que queda al criterio del implementador

- Los nombres privados, los datos de las pruebas y si los ayudantes de etiquetas se copian en la clase nueva o suben a `CustomersApiHarness`.
- El orden de los bloques dentro de `FilteredQuery` y dónde se calculan los patrones que también usa `OrderByRelevance`.
- La redacción de los comentarios XML, del README y de la regla, en español con tuteo.
