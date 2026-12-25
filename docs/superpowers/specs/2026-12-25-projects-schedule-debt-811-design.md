# 811 - Deuda de Proyectos: piezas repetidas del cronograma y orden sin prueba

- Tarjeta: <https://trello.com/c/9NWHc5Qs>. Viene de la 782 (<https://trello.com/c/oQmYNIFs>).
- Rama: `refactor/projects-schedule-debt-811`, desde `develop` `5477f6486`.
- Convive con la 784 (`feat/project-schedule-changes-784`, en curso): ver §2.6.

En las rutas, `P` es `src/Modules/Projects/Modules.Projects`, `Q` es `src/Modules/Quotations/Modules.Quotations`, `T` es
`tests/Modules/Projects/Modules.Projects` y `BT` es `tests/Bootstrapper/Bootstrapper.UnitTests` (`P.Application/X.cs` es
`src/Modules/Projects/Modules.Projects.Application/X.cs`).

## 1. Qué y por qué

Pedido, literal de la tarjeta:

> [backend] Deuda: Proyectos, piezas repetidas del cronograma y orden sin prueba
>
> Deuda. Viene de https://trello.com/c/oQmYNIFs. Necesidad: https://trello.com/c/aw4OxL2E.
>
> Pendientes:
>
> - La lectura del país de la empresa con su error está repetida en tres adaptadores — src/Bootstrapper/ProjectsWorkCalendar.cs,
>   HrBusinessCalendarSource.cs y SchedulingHolidayCalendar.cs. No se hizo porque toca adaptadores de otros módulos.
> - El doble privado de ITenantDirectory está repetido — tests/Bootstrapper/Bootstrapper.UnitTests/ProjectsWorkCalendarTests.cs,
>   HrBusinessCalendarSourceTests.cs y SchedulingHolidayCalendarTests.cs. No se hizo porque toca pruebas de otros módulos.
> - La lectura «ausente, null o valor» de un JsonElement está repetida — ProjectStoryStartDateChoice.cs (Projects) y ProjectCutDayChoice.cs
>   (Quotations). No se hizo porque pide un tipo común en BuildingBlocks.
> - Comprobar si /openapi/v1.json dice que startDate del PUT de una historia es una fecha; al ser JsonElement, puede salir sin tipo —
>   src/Modules/Projects/Modules.Projects.Application/ProjectStoryDtos.cs. No se hizo porque nadie lo verificó y el patrón es el mismo de CutDay
>   en Quotations.
> - Ninguna prueba detecta que falte el orden de épicas (por posición) e historias (por número) en el cronograma —
>   src/Modules/Projects/Modules.Projects.Application/ProjectSchedule.cs. No se hizo porque el dominio siempre agrega al final y una unitaria no
>   puede desordenar la entrada: hace falta una prueba con base de datos.
>
> Criterios de aceptación:
>
> - La lectura del país vive en un solo sitio de Bootstrapper y los tres adaptadores la usan, sin cambiar su comportamiento.
> - Hay un solo doble compartido de ITenantDirectory para esas tres clases de prueba.
> - Projects y Quotations leen «ausente, null o valor» con la misma pieza, y sus pruebas siguen en verde.
> - Queda comentado qué dice el OpenAPI de startDate; si sale sin tipo, se corrige también para CutDay y MinimumBase.
> - Una prueba falla si se quita el orden de épicas o de historias del cronograma.
>
> Decisiones pendientes del owner: ninguna.

- **CA-1:** el país se lee en un solo sitio de Bootstrapper y los tres adaptadores lo usan, sin cambiar su comportamiento.
- **CA-2:** un solo doble compartido de `ITenantDirectory` para las tres clases de prueba.
- **CA-3:** Projects y Quotations leen «ausente, `null` o valor» con la misma pieza, y sus pruebas siguen en verde.
- **CA-4:** queda dicho qué publica el OpenAPI de `startDate` y se corrige, también para `cutDay` y `minimumBase`.
- **CA-5:** una prueba falla si se quita el orden de épicas o el de historias del cronograma.

Prototipo: ninguno.
Necesidad: <https://trello.com/c/aw4OxL2E>
Evidencia: ninguna

## 2. Diseño

### 2.1 El país de la empresa (CA-1)

**Bootstrapper**, `src/Bootstrapper/TenantCountry.cs`, extensión `internal` del puerto `ITenantDirectory`:

```csharp
internal static class TenantCountry
{
    public static async Task<string> RequireCountryAsync(
        this ITenantDirectory tenants, Guid tenantId, CancellationToken cancellationToken);
}
```

Lee `GetRegionalSettingsAsync` una vez y devuelve `Country`. Sin ajustes regionales lanza el mismo error de hoy: `InvalidOperationException`,
`Tenant '{tenantId}' has no regional settings.` La usan `ProjectsWorkCalendar`, `HrBusinessCalendarSource` y `SchedulingHolidayCalendar`. Los
constructores, los registros y los puertos no cambian.

Hay una **cuarta copia** que la tarjeta no nombra, con el mismo texto: `SupportBusinessCalendarSource`. Entra, porque si no la lectura no vive «en un
solo sitio». `MemberPhoneDirectory` y `StoreTenantLookup` también leen los ajustes, pero sin ellos no lanzan: es otra regla y no se tocan.

### 2.2 El doble de `ITenantDirectory` (CA-2)

`RegionalTenantDirectory(string? country)`, `internal sealed`, en `BT/TenancyTestDoubles.cs`, donde ya viven los dobles compartidos de Tenancy. Es el
de `ProjectsWorkCalendarTests` tal cual: `Lookups` cuenta las lecturas, `null` es una empresa sin ajustes regionales y los demás métodos lanzan
`NotSupportedException`. No se llama `Directory` para no chocar con `System.IO.Directory`. Los dobles de otras clases (`MemberPhoneDirectoryTests`,
`SupportLetterheadTests`…) responden otra cosa y se quedan.

### 2.3 «Ausente, null o valor» (CA-3)

**BuildingBlocks.Application**, `src/BuildingBlocks/BuildingBlocks.Application/JsonFieldChoice.cs`. Es el proyecto que ya referencian
`P.Application` y `Q.Application`, y el sitio de `IfMatchPrecondition`, el precedente de una lectura del pedido compartida por los módulos. No va en
`BuildingBlocks.Domain`: el JSON es del borde, no del dominio. No agrega referencias ni paquetes.

```csharp
/// Lee el valor cuando ya se sabe que es de la clase de JSON pedida.
public delegate bool JsonFieldReader<T>(JsonElement value, out T result);

public readonly record struct JsonFieldChoice<T>(bool Keeps, T? Value) where T : struct;

public static class JsonFieldChoice
{
    public static bool TryRead<T>(
        JsonElement value, JsonValueKind kind, JsonFieldReader<T> read, out JsonFieldChoice<T> choice) where T : struct;
}
```

| `value` | Devuelve | `choice` |
| --- | --- | --- |
| Ausente (`Undefined`) | `true` | `Keeps: true`, `Value: null` |
| `null` | `true` | `Keeps: false`, `Value: null` |
| De la clase `kind` y `read` lo acepta | `true` | `Keeps: false` y el valor |
| De otra clase, o `read` lo rechaza | `false` | `default` |
| Texto con un escape Unicode inválido (`"\ud800"`) | `false`, sin llamar a `read` | `default` |

El último caso vive **sólo aquí**, en `JsonFieldChoice.TryGetText`, que también usa `PhoneInput`: se prueba `GetString()` y se atrapa su
`InvalidOperationException`, que es la única señal que da `System.Text.Json`. Si `kind` es `String`, corre antes de `read`. El `catch` rodea esa llamada y nada más: no envuelve a `read`, para no esconder un error de quien lee.

Cada módulo conserva su tipo, sus errores y sus mensajes; sólo delegan la lectura:

- `ProjectStoryStartDateChoice.TryRead` usa `JsonValueKind.String` y `DateOnly.TryParseExact("yyyy-MM-dd")`. Se borra su `TryParseDate`. `Read` sigue
  lanzando `ProjectsDomainException` con `ProjectsErrorCodes.ValidationFailed`.
- `ProjectCutDayChoice.TryRead` usa `JsonValueKind.Number` y `TryGetInt32`. `Read` sigue lanzando `quotation.project.cut_day_invalid`.
- `OperationCityChoices.From` usa `JsonValueKind.String` y `TryGetGuid` distinto de `Guid.Empty`, y traduce a `OperationCityChoice.Keep`, `Company` o
  `Explicit`. Su código sigue siendo `{prefijo}.billing.operation_city_invalid`. Entra porque es la misma lectura en Quotations, y CA-3 dice «Quotations
  lee», no «`cutDay` lee».

Con eso `operationCityId: "\ud800"` pasa de 500 a 422 con el código que ya existe. Comprobado el 2026-12-25 en un programa aparte:
`TryGetGuid("\ud800") throws InvalidOperationException: Cannot read incomplete UTF-16 JSON text as string with missing low surrogate.`

- `UpdateTaxRateRequestMapping.ToCommand` (Catalog) usa `JsonValueKind.Number` y `TryGetDecimal` para `minimumBase`, con el mismo error y mensaje.
  Lo protege `UpdateTaxRateRequestTests`.

Las otras lecturas parecidas no usan `TryRead`, porque su regla es otra:

| Campo | Módulo | Por qué no |
| --- | --- | --- |
| `expectedRate` (`SaveIpcRateValidator`) | ServiceContracts | Ausente es un **error**, no «conserva» |
| `phone` (`PhoneInput`) | Tenancy | Lo que no es texto pasa como texto crudo para que falle el validador |

El texto ilegible de `phone` (`"\ud800"`) daba 500: ahora también pasa como texto crudo y es el mismo 422 en `Phone` de un teléfono inválido.

### 2.4 Lo que dice el OpenAPI (CA-4)

`src/Api/Program.cs` llama `AddOpenApi()` sin transformadores y `MapOpenApi()` publica `/openapi/v1.json`. Comprobado el 2026-12-25 con un host mínimo
fuera del repo, con `Microsoft.AspNetCore.OpenApi` 10.0.16 (la versión del repo), `AddOpenApi()` sin opciones y los cuerpos reales de esta rama. Hoy
sale **sin tipo**:

```text
UpdateProjectStoryRequest.startDate    = { "$ref": "#/components/schemas/JsonElement" }
SaveProjectPricingRequest.cutDay       = { "$ref": "#/components/schemas/JsonElement" }
UpdateTaxRateRequest.minimumBase       = { "$ref": "#/components/schemas/JsonElement" }
CreateQuotationRequest.operationCityId = { "$ref": "#/components/schemas/JsonElement" }
components.schemas.JsonElement         = { }
```

`dueDate`, un `DateOnly?` del mismo cuerpo, sale `{ "type": ["null", "string"], "format": "date" }`. Eso debe decir `startDate`.

Son dos piezas:

- **BuildingBlocks.Application**, `JsonFieldTypeAttribute(Type valueType)`: `sealed`, sólo en propiedades. Dice qué valor lleva un campo `JsonElement`
  cuando no es `null`. Con `Required = true`, además, que la ausencia es un error. Va junto a la propiedad, para que el contrato se lea en el DTO.
- **Api**, `src/Api/JsonFieldTypeSchemaTransformer.cs`, `internal sealed`, `IOpenApiSchemaTransformer`. Trabaja sobre el esquema de **cada objeto**, sea
  el cuerpo o uno anidado: por cada `context.JsonTypeInfo.Properties` con el atributo, reemplaza `schema.Properties[property.Name]` (y agrega el nombre a
  `required` si el atributo lo pide). Con un tipo de valor genera `Nullable<valueType>`; con uno de referencia, que `Nullable<>` no admite, agrega `null`
  al `type` de una copia del esquema. No edita el esquema de la propiedad: es una referencia al componente `JsonElement`, que comparten los demás
  cuerpos. Se registra con `AddOpenApi(options => options.AddSchemaTransformer<JsonFieldTypeSchemaTransformer>())`.

Un número sale por defecto como `["null", "integer", "string"]` con un `pattern`, porque las opciones web leen números desde texto. Estos campos **no**
lo aceptan (`"15"` es 422), así que el transformador quita `String` y `Pattern` cuando el tipo es `Integer` o `Number`. Con el prototipo salió, literal:

```text
DateOnly -> {"type":["null","string"],"format":"date"}
int      -> {"type":["null","integer"],"format":"int32"}
Guid     -> {"type":["null","string"],"format":"uuid"}
decimal  -> {"type":["null","number"],"format":"double"}
```

En la misma corrida, un `int?` y un `decimal?` normales conservaron su esquema y un `JsonElement` sin atributo siguió como referencia.

| Campo | Cuerpos | Atributo |
| --- | --- | --- |
| `startDate` | `UpdateProjectStoryRequest` | `DateOnly` |
| `cutDay` | `SaveProjectPricingRequest` | `int` |
| `minimumBase` | `UpdateTaxRateRequest` | `decimal` |
| `operationCityId` | `CreateQuotationRequest`, `SaveQuotationRequest`, `SaveOrderEditsRequest` y las vistas previas que los heredan | `Guid` |
| `expectedRate` | `SaveIpcRateRequest` | `decimal`, `Required = true`: ausente es 422 y `null` se acepta |
| `phone` | `MembershipProfileUpdateRequest` | `string`: ausente conserva, `null` borra |

`operationCityId`, `expectedRate` y `phone` entran porque son el mismo caso: salían igual de vacíos.
Los `JsonElement` que sí son JSON libre (`flow`, `layout`, `variables`) están
bien sin tipo.

El contrato en ejecución no cambia: sólo su descripción.

### 2.5 El orden del cronograma (CA-5)

`GetProjectScheduleHandler` ordena con `project.Epics.OrderBy(epic => epic.Position)` y `project.Stories.OrderBy(story => story.Number)`. La entrada viene
de `ProjectRepository.FindAsync` (`Include` con `AsSplitQuery`, sin ningún `OrderBy`). El SQL que emite EF, capturado el 2026-12-25 sin base:

```text
INNER JOIN projects.project_epics AS p0 ON p3.id = p0.project_id
ORDER BY p3.id
INNER JOIN projects.project_stories AS p1 ON p4.id = p1.project_id
ORDER BY p4.id, p1.id
```

- **Las historias llegan por `id`**, no por número: EF lo agrega para casar los criterios. Los `id` son UUIDv7 y dentro del mismo milisegundo su orden
  es al azar, así que cambiar dos números a mano no garantiza el desorden: hay que numerarlas **al revés de su `id`**.
- **Las épicas llegan sin orden propio**: el que dé el plan de Postgres. El índice único `IX_project_epics_project_position` (`project_id`, `position`) puede
  entregarlas **ya ordenadas**, y entonces quitar el `OrderBy` no haría fallar nada. La prueba tiene que impedir ese plan.

La prueba, `T.IntegrationTests/ProjectScheduleOrderApiTests.cs`, lo hace así:

1. Base propia con `StartDatabaseAsync()` y `QepApiFactory` con la cadena de conexión más
   `Options = "-c enable_indexscan=off -c enable_bitmapscan=off"` (`NpgsqlConnectionStringBuilder`). Así `project_epics` se lee en el orden de la tabla. No
   se toca el esquema ni se borra el índice.
2. `OpenedBoard.OpenAsync` (épicas «Descubrimiento» y «App móvil», historias HU-1 a HU-4) y una tercera épica por HTTP, «Soporte posterior».
3. Con `ProjectsQuotationSeed.ExecuteSqlAsync`, sobre las filas del proyecto:
   - `project_epics.position`: tres `UPDATE` que intercambian la 1 y la 3 pasando por 100, porque el índice es único. Cada `UPDATE` reescribe la fila al final
     de la tabla: queda 2, 1, 3. Leída al revés (3, 1, 2) tampoco está en orden.
   - `project_stories.number`: dos `UPDATE`. El primero suma 100; el segundo pone `row_number() OVER (ORDER BY id DESC)`. Por `id` quedan 4, 3, 2, 1.
4. **Comprobación previa:** `IProjectRepository.FindAsync`, en un scope nuevo, devuelve las historias como `[4, 3, 2, 1]` y las épicas en un orden
   distinto de `[1, 2, 3]`. Si un día EF, el repositorio o el plan ordenan antes, la prueba falla ahí con su mensaje en vez de quedar verde sin proteger.
5. `GET …/schedule`: épicas «Soporte posterior», «App móvil», «Descubrimiento»; historias `HU-1`, `HU-2`, `HU-3`, `HU-4`.

Sin el primer `OrderBy`, las épicas salen en el orden de la tabla y falla la primera afirmación. Sin el segundo, las historias salen `HU-4` a `HU-1` y
falla la segunda. **No se corrió**, porque este spec se escribió sin contenedores: lo de las épicas se razonó desde el plan, y el paso 6 lo demuestra
quitando cada `OrderBy`.

### 2.6 Convivencia con la 784

Mirado en `6913e6b70`. La 784 mueve el armado del cronograma a `ProjectScheduleComposer`, dentro de `P.Application/ProjectSchedule.cs`, y su spec prevé,
aún sin hacer, cambiar el recorrido de `ProjectsWorkCalendar` a `DayNumber` y sumar `ProjectsWorkCalendarTests.TheRangeCanEndOnTheLastDate`.

| Archivo | Qué hace la 811 | Cómo se resuelve |
| --- | --- | --- |
| `P.Application/ProjectSchedule.cs` | **No lo toca** | Sin choque. La prueba de orden entra por HTTP y cubre igual al compositor |
| `src/Bootstrapper/ProjectsWorkCalendar.cs` | Sólo la lectura del país; el `for` queda igual | Si choca, se toman las dos: `RequireCountryAsync` arriba y el recorrido por `DayNumber` abajo |
| `BT/ProjectsWorkCalendarTests.cs` | Quita el doble privado y cambia `new Directory(` | Se conserva la prueba nueva de la 784, con `new RegionalTenantDirectory("US")`; el doble privado no vuelve |
| `ProjectScheduleApiTests.cs`, `ProjectScheduleHandlerTests.cs`, `.claude/rules/projects.md` | **No los toca** | Sin choque |

Lo resuelve la rama que mergee de segunda, al traer `develop`. Si git no marca choque en las pruebas, el compilador señala el `new Directory("US")` que falte.

### 2.7 Decisiones tomadas

Decisión tomada: `SupportBusinessCalendarSource` también usa `RequireCountryAsync`; alternativa: dejar la cuarta copia, que incumple «un solo sitio»; se deshace con: devolverle su lectura.

Decisión tomada: la pieza común es `JsonFieldChoice` en `BuildingBlocks.Application`, y cada módulo conserva su tipo y sus errores; alternativa: que los módulos usen `JsonFieldChoice<T>` directo, que obliga a cambiar sus pruebas; se deshace con: devolver el `switch` a cada tipo.

Decisión tomada: `OperationCityChoices` también usa la pieza, y un escape Unicode inválido en `operationCityId` pasa de 500 a 422 con el código que ya existe; alternativa: dejarlo por fuera, con la lectura repetida y el 500; se deshace con: devolverle su `switch`.

Decisión tomada: el tipo se declara con `JsonFieldTypeAttribute` y lo publica un transformador de esquemas en Api, el primero del repo; alternativa: una lista de cuerpos y campos dentro de `Program.cs`, lejos del DTO y fácil de olvidar; se deshace con: quitar el atributo y el transformador.

Decisión tomada: el OpenAPI se corrige en `startDate`, `cutDay`, `minimumBase`, `operationCityId`, `expectedRate` y `phone`, todos los campos `JsonElement` que no son JSON libre; alternativa: sólo los que nombra la tarjeta, que deja dos campos sin tipo y una deuda que ya no genera tarjeta; se deshace con: quitar el atributo del campo.

Decisión tomada: la prueba de orden apaga `indexscan` y `bitmapscan` en su cadena de conexión y comprueba antes que la entrada llega desordenada; alternativa: borrar el índice en la base de la prueba, que cambia el esquema; se deshace con: borrar la prueba.

### 2.8 Descartadas

- **El camino corto:** que Quotations use el tipo de Projects, o al revés. Es una referencia entre módulos que no existe.
- Una clase base o un servicio inyectado para el país: una extensión del puerto alcanza y no agrega un registro.
- Cambiar `startDate` a `DateOnly?` para que el OpenAPI salga solo: ausente y `null` volverían a ser lo mismo y el frontend anterior borraría fechas.
- Un `JsonConverter` con un tipo propio en vez de `JsonElement`: cambia cómo falla un valor mal escrito (400 del binding en vez de 422 con campo).
- Editar el componente `JsonElement` del OpenAPI, o devolver `null` en `CreateSchemaReferenceId`: afecta a todos los cuerpos que lo usan.
- Probar el orden con una unitaria que desordena `_epics` por reflexión: se acopla a un campo privado, y la tarjeta pide base de datos.
- Poner el `OrderBy` en el repositorio: cambia lo que cargan todos los casos de uso, y la tarjeta pide una prueba, no otro orden.

## 3. Código a imitar

| Pieza | Archivo que ya lo hace |
| --- | --- |
| `TenantCountry` | `src/Bootstrapper/HrBusinessCalendarSource.cs`, `CalendarAsync` |
| `RegionalTenantDirectory` | El `Directory` privado de `BT/ProjectsWorkCalendarTests.cs`; sitio, `BT/TenancyTestDoubles.cs` |
| `JsonFieldChoice` | `Q.Application/ProjectCutDayChoice.cs`; sitio, `src/BuildingBlocks/BuildingBlocks.Application/IfMatchPrecondition.cs` |
| El escape Unicode inválido | `P.Application/ProjectStoryStartDateChoice.cs`, `TryParseDate` |
| `JsonFieldTypeAttribute`, `JsonFieldTypeSchemaTransformer` | Sin ejemplo en el repo; la firma y el resultado comprobados están en §2.4 |
| Prueba de una pieza de BuildingBlocks | `BT/Preconditions/IfMatchPreconditionTests.cs` |
| Prueba del documento OpenAPI | `ServiceContractsPriceReviewApiTests.TheOpenApiDocumentStillBuildsWithTheRateAndReviewRoutes` |
| Prueba de orden por HTTP | `T.IntegrationTests/ProjectEpicsApiTests.cs`, `ANewEpicGoesLast` |
| Opciones de Postgres en la cadena | `tests/Shared/TestHostPool/PoolSchema.cs`, `Options = "-c …"` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Convenciones del backend»: capas y `tests/ArchitectureTests`; el 422 con el campo; ningún status armado a mano.
- `CLAUDE.md`, «Reglas duras»: TDD con evidencia literal; un cambio de contrato o de arquitectura se registra con su archivo y su motivo.
- `CLAUDE.md`, «Verificación» y «Ejecución de planes: por bloques»: pruebas filtradas por nombre; el implementador no corre el gate. La excepción temporal
  sin integración **no** incluye la 811.
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición; rutas absolutas del worktree.
- `.claude/rules/projects.md`: las fechas de una historia y el cronograma (782); los días no laborables salen de `IProjectsWorkCalendar`.
- `.claude/rules/quotations-pos-catalog.md`: revisada por `cutDay`, `operationCityId` y `minimumBase`; nada la contradice.
- `.claude/rules/pruebas-y-entorno-local.md`: lo nuevo va en unitarias, y un host con Postgres sólo para HTTP y base; el contenedor arranca por el harness.
- `.claude/rules/rrhh.md`: no aplica; el adaptador de Hr cambia por dentro y su puerto no.
- `docs/glosario.md`: **Cronograma** (`ProjectSchedule`), **Historia**, **Épica**. No cambia.

## 5. Archivos

**Crear en `src`**

- `src/Bootstrapper/TenantCountry.cs`: la lectura del país con su error.
- `src/BuildingBlocks/BuildingBlocks.Application/JsonFieldChoice.cs`: la lectura «ausente, `null` o valor».
- `src/BuildingBlocks/BuildingBlocks.Application/JsonFieldTypeAttribute.cs`: el tipo que declara un campo `JsonElement` y si es obligatorio.
- `src/Api/JsonFieldTypeSchemaTransformer.cs`: lo publica en el OpenAPI.

**Modificar en `src`**

- `src/Bootstrapper/ProjectsWorkCalendar.cs`, `HrBusinessCalendarSource.cs`, `SchedulingHolidayCalendar.cs` y `SupportBusinessCalendarSource.cs`: usan
  `RequireCountryAsync`.
- `P.Application/ProjectStoryStartDateChoice.cs`, `Q.Application/ProjectCutDayChoice.cs` y `Q.Application/OperationCityChoices.cs`: delegan la lectura.
- `P.Application/ProjectStoryDtos.cs`, `Q.Application/ProjectPricingContract.cs`, `Q.Application/QuotationsDtos.cs`, `Q.Application/OrdersDtos.cs` y
  `src/Modules/Catalog/Modules.Catalog.Application/CatalogDtos.cs`: el atributo en su campo.
- `src/Api/Program.cs`: registra el transformador.
- `src/Modules/Catalog/Modules.Catalog.Application/UpdateTaxRate.cs`: delega la lectura.
- `src/Modules/ServiceContracts/Modules.ServiceContracts.Application/SaveIpcRate.cs`: el atributo en `expectedRate`.
- `src/Modules/Tenancy/Modules.Tenancy.Api/MembershipEndpoints.cs`: el atributo en `phone` y la lectura del texto con `TryGetText`.

**Crear en pruebas**

- `BT/TenantCountryTests.cs`: el país, una sola lectura y el error.
- `BT/Json/JsonFieldChoiceTests.cs`: la tabla de §2.3.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/OperationCityChoicesTests.cs`: las tres respuestas y el código de error.
- `T.IntegrationTests/OpenApiRequestFieldsTests.cs`: lo que publica `/openapi/v1.json`.
- `T.IntegrationTests/ProjectScheduleOrderApiTests.cs`: el orden del cronograma.

**Modificar en pruebas**

- `BT/TenancyTestDoubles.cs`: `RegionalTenantDirectory`.
- `BT/ProjectsWorkCalendarTests.cs`, `HrBusinessCalendarSourceTests.cs` y `SchedulingHolidayCalendarTests.cs`: usan el doble compartido; ninguna
  afirmación cambia.
- `BT/SupportBusinessCalendarTests.cs`: el adaptador de Soporte, que hoy no tiene prueba unitaria.
- `tests/Modules/Catalog/Modules.Catalog.UnitTests/UpdateTaxRateRequestTests.cs`: lo que llega al comando con `minimumBase` ausente, `null`, número y otra cosa.
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/MembershipProfileRequestTests.cs`: el teléfono con un escape Unicode inválido.
- `tests/ArchitectureTests/ArchitectureTests/JsonFieldTypeSchemaTransformerTests.cs` (nuevo): el tipo de referencia y el cuerpo anidado, sobre un host
  mínimo; es el proyecto unitario que ve el interior de Api. Su `.csproj` habilita `InterceptorsNamespaces` para el generador de OpenAPI.

No cambian: las pruebas que ya había en `tests/ArchitectureTests` (`MultiReplicaInventoryTests` mira el nombre `AddOpenApi`, que sigue igual), migraciones, `README.md`,
`.claude/rules/` ni `docs/estado.md`, que se actualiza en `develop` al mergear.

## 6. Pasos

Cada paso deja su commit, con RED y GREEN literales. Si el fallo esperado es de compilación, el RED es la salida del build. Filtro:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>"`. Los esperados son literales.

### Bloque A: las piezas repetidas

1. **El doble compartido (CA-2).** Refactor de pruebas, sin prueba nueva: lo protegen las tres clases, en verde antes y después. Cambio:
   `RegionalTenantDirectory` y se borran los tres `Directory` privados.
2. **El país (CA-1).**
   - `SupportBusinessCalendarTests.TheSourceReadsTheCountryOfTheTenant`: con `CO`, el lunes 2026-11-16 no es hábil; con `ES`, sí. Y
     `TheSourceFailsForATenantWithoutRegionalSettings`: `InvalidOperationException`. Son de caracterización: pasan antes del cambio y protegen la
     cuarta copia; su RED se ve rompiendo el adaptador un momento.
   - `TenantCountryTests.ItReadsTheCountryOnce`: con `"CO"` devuelve `"CO"` y `Lookups` es 1.
   - `TenantCountryTests.ATenantWithoutRegionalSettingsFailsWithItsId`: el mensaje es exactamente
     `Tenant '0193b6a2-0000-7000-8000-000000008111' has no regional settings.`

   Cambio: `TenantCountry` y los cuatro adaptadores. Siguen en verde las tres clases del paso 1, incluidas las que cuentan una sola lectura
   (`CounterResolvesTheCalendarOnceAndCountsLikeCountBusinessDays`, `NonWorkingDaysAreWeekendsAndColombianHolidays`).
3. **La pieza común (CA-3).** `JsonFieldChoiceTests`, con lectores de prueba de un entero (`TryGetInt32`) y de un `Guid` (`TryGetGuid`):
   - `AnAbsentFieldIsKept`: `default` → `true`, `(true, null)`.
   - `NullIsAChoiceWithoutValue`: `null` → `true`, `(false, null)`.
   - `AValueOfTheKindIsRead`: `15` → `(false, 15)`.
   - `AnythingElseIsNotRead`, teoría para el entero: `"15"`, `15.5`, `true`, `{}` y `[]` → `false` y `default`, sin lanzar.
   - `ATextWithABrokenEscapeIsNotRead`: `"\ud800"` con el lector de `Guid` → `false`, sin lanzar.

   Cambio: `JsonFieldChoice`.
4. **Projects y Quotations la usan (CA-3).**
   - `OperationCityChoicesTests.AbsentNullAndACityAreThreeAnswers`: ausente → `Keep`; `null` → `Company`; `"0193b6a2-0000-7000-8000-000000002105"` →
     `Explicit` con ese id.
   - `OperationCityChoicesTests.AnythingElseIsTheInvalidCityOfItsDocument`, teoría por `quotation` y `order`: `"bogota"`, `15`, el GUID en ceros y
     `"\ud800"` → `QuotationsDomainException` con `{prefijo}.billing.operation_city_invalid`. El RED es el último, que hoy lanza
     `InvalidOperationException`.

   Cambio: los tres tipos delegan. Protegen el refactor, sin tocarlas: `ProjectStoryValidatorTests.TheStartDateIsMarkedOnItsField` (trae `"\ud800"`),
   `UpdateProjectStoryRequestTests`, `ProjectStoriesHandlerTests.AnAbsentStartDateKeepsTheSavedOneAndNullClearsIt` y `SaveProjectPricingRequestTests`.

### Bloque B: el OpenAPI y el orden

5. **El OpenAPI dice el tipo (CA-4).** `OpenApiRequestFieldsTests.FieldsThatTellAbsentFromNullPublishTheirType`, un solo host, sobre `GET /openapi/v1.json`
   y `components.schemas`:

   | Esquema y campo | `type`, sin importar el orden | `format` |
   | --- | --- | --- |
   | `UpdateProjectStoryRequest.startDate` | `null`, `string` | `date` |
   | `SaveProjectPricingRequest.cutDay` | `null`, `integer` | `int32` |
   | `UpdateTaxRateRequest.minimumBase` | `null`, `number` | `double` |
   | `CreateQuotationRequest.operationCityId` | `null`, `string` | `uuid` |
   | `SaveQuotationRequest.operationCityId` | `null`, `string` | `uuid` |
   | `SaveOrderEditsRequest.operationCityId` | `null`, `string` | `uuid` |

   El RED es la salida con `"$ref": "#/components/schemas/JsonElement"`: confirma en la API real lo de §2.4 y va literal al comentario de cierre.
   Cambio: el atributo, el transformador, su registro y los seis campos. Siguen en verde los `ItsJsonSchemaCanBeExported` de los tres módulos.
6. **El orden (CA-5).** `ProjectScheduleOrderApiTests.EpicsGoByPositionAndStoriesByNumberWhateverTheDatabaseReturns`, como en §2.5. Es de
   caracterización: pasa con el código actual. Su RED se demuestra dos veces, y las dos salidas van en la evidencia: quitando un momento
   `.OrderBy(epic => epic.Position)` y, aparte, `.OrderBy(story => story.Number)` en `P.Application/ProjectSchedule.cs`. El archivo se restaura y
   `git diff` sobre él queda vacío. Si la comprobación previa falla, se corrige cómo se desordena; nunca se quita la comprobación.
7. **Cierre del bloque.** Completos: `Bootstrapper.UnitTests`, `Modules.Projects.UnitTests`, `Modules.Quotations.UnitTests`,
   `Modules.Catalog.UnitTests`, `Modules.ServiceContracts.UnitTests`, `Modules.Tenancy.UnitTests` y `ArchitectureTests`. De integración, filtradas: las
   dos clases nuevas, `ProjectScheduleApiTests`, `ProjectStoryStartDateApiTests` y `TheOpenApiDocumentStillBuildsWithTheRateAndReviewRoutes`. El gate lo
   corre la sesión que cierra la rama.

   El comentario de cierre dice qué publicaba el OpenAPI y qué publica, y los dos pasos de 500 a 422: `operationCityId` y `phone`.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 2 |
| CA-2 | 1 |
| CA-3 | 3, 4 |
| CA-4 | 5 |
| CA-5 | 6 |

## 7. Atajos prohibidos

- Referenciar Quotations desde Projects, o al revés, para compartir la lectura.
- Subir a `BuildingBlocks` los códigos o los mensajes de un módulo.
- Atrapar `InvalidOperationException` alrededor del lector que pasa el módulo, o dejar una segunda copia de ese `catch` en `ProjectStoryStartDateChoice`.
- Cambiar las afirmaciones de `ProjectStoryValidatorTests`, `SaveProjectPricingRequestTests` o las tres clases del calendario para que pasen.
- Dejar un adaptador con su propia lectura del país «porque es de otro módulo».
- Volver `startDate`, `cutDay`, `minimumBase` u `operationCityId` un tipo anulable para arreglar el OpenAPI.
- Publicar `cutDay` o `minimumBase` como si aceptaran texto.
- Dar por probado el orden sin haber visto fallar la prueba con cada `OrderBy` quitado, o quitar la comprobación previa si estorba.
- Desordenar por reflexión, mover el `OrderBy` al repositorio o tocar `P.Application/ProjectSchedule.cs` en el commit final.
- Borrar un índice o una restricción para armar la prueba.

## 8. Lo que queda al criterio del implementador

- Si los lectores de cada módulo son lambdas estáticas o métodos privados.
- Cómo se escribe por dentro `JsonFieldChoice.TryRead`, mientras cumpla la tabla de §2.3 y el `catch` rodee sólo a `GetString()`.
- Los ayudantes privados de las pruebas y el texto exacto del SQL que desordena, mientras deje los órdenes de §2.5.
- El texto de los comentarios. Los de los DTO conservan su motivo y suman para qué sirve el atributo.
