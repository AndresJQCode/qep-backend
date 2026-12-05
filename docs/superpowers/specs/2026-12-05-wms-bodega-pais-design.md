# WMS: país, ciudad escrita y región de la bodega

Tarjeta `[backend]` de Lulo CRM. Viene de <https://trello.com/c/TzpH9Bjj>. Contrato aprobado por el owner el 2026-12-04 (D-1 a D-7).
Rama `feature/wms-warehouse-country`, desde `develop` `8a77b151f`. Verificado contra el código de esa base; las citas son
`archivo:línea` de ese commit.

## 1. Pedido literal (descripción de la tarjeta)

> **Qué y por qué.** Al crear o editar una bodega hay que poder elegir el país; por defecto, el del tenant. Hoy la bodega no guarda país y la ciudad sólo puede ser DIVIPOLA, así que una bodega fuera de Colombia no se puede ubicar. Viene de https://trello.com/c/TzpH9Bjj.
>
> **Hoy** (verificado en `develop` `47c0bd505`):
> - `WmsDtos.cs:30` `CreateWarehouseRequest(string Code, string Name, Guid? CityId)`.
> - `WmsDtos.cs:33` `UpdateWarehouseRequest(string Name, Guid? CityId, bool IsActive, long Version)`.
> - `WarehouseDto` (`WmsDtos.cs:11`) no tiene país. `Warehouse.cs:29` sólo guarda `Guid? CityId`.
>
> **Contrato.** Calca el de proveedores (`SuppliersDtos.cs:110-128`, `SupplierWriteRules.cs:89-118`, `Supplier.EnsureValidLocation`). Todo campo nuevo va al final del record y tiene valor por defecto.
> - `CreateWarehouseRequest(…, string? Country = null, string? CityName = null, Guid? RegionId = null)`.
> - `UpdateWarehouseRequest(…, long Version, string? Country = null, string? CityName = null, Guid? RegionId = null)`.
> - `WarehouseDto(…, string Country = "CO", WarehouseRegionDto? Region = null)`, con `WarehouseRegionDto(Guid Id, string Name)`.
>   - `CityName` ya existe en el DTO. Pasa a ser el nombre DIVIPOLA resuelto para CO, o el nombre escrito para otro país.
>   - `DepartmentId` y `DepartmentName` siguen sólo para CO. `Region` va sólo fuera de CO.
> - Rutas y permisos sin cambio: el `POST` y el `PUT` de `/wms/warehouses` actuales.
>
> **Reglas:**
> 1. `Country` ausente o en blanco se lee como `CO` (SPA vieja y Android). Si viene, son 2 letras ASCII y se guarda en mayúsculas; si no, 422 `validation.failed` con `errors.Country`.
> 2. **Con `CO`:** `CityId` es opcional, como hoy, con `wms.warehouse.city_unknown`. `CityName` y `RegionId` deben venir nulos; si no, 422 con `errors.CityName` / `errors.RegionId`.
> 3. **Fuera de `CO`:** `CityId` debe venir nulo. `CityName` es opcional: máximo 120 caracteres, recortado, y vacío se guarda como nulo. `RegionId` es opcional, distinto de `Guid.Empty`, y debe existir en Geography para ese país; si no, 422 **`wms.warehouse.region_unknown`** (código nuevo, D-5).
> 4. La auditoría suma `country`, `cityName` y `regionId` a `WarehouseCreated` y `WarehouseUpdated`.
> 5. Migración aditiva en `wms.warehouses`: `country varchar(2) not null default 'CO'`; `city_name varchar(120) null`; `region_id uuid null`, referencia blanda sin FK, como `city_id`.
> 6. `IWmsGeographyReader` suma la búsqueda de regiones por id, como `ISupplierGeographyLookup.FindRegionsAsync`.
> 7. `PrincipalWarehouseProvisioner` (`:74`) siembra la bodega principal con el país del tenant, y con `CO` si no hay (D-4).
>
> **Lo que no cambia:** la ciudad sigue opcional en todos los países (D-2); no hay `regionName` escrito a mano (D-3); las bodegas existentes quedan en `CO` por el default de la columna, sin backfill (D-7). Coordinadora no lee la ciudad de la bodega (usa `SenderCityId`), y Android ignora las claves nuevas.
>
> **Requisitos:** pruebas para: país ausente, que se lee como `CO`; los carriles por país, con un 422 por campo; una región de otro país, que responde `region_unknown`; el DTO con `country` y `region`; la bodega principal sembrada con el país del tenant.
>
> **Se despliega antes que el frontend:** un backend viejo ignora las claves nuevas y guardaría como colombiana una bodega de otro país.
>
> **Decisiones pendientes del owner:** ninguna. D-1 a D-7 quedaron aprobadas.

## 2. Lo que hay hoy (verificado)

| Pieza | Dónde | Qué hace |
| --- | --- | --- |
| DTO de lectura | `src/Modules/Wms/Modules.Wms.Application/WmsDtos.cs:11-25` | `WarehouseDto(Id, Code, Name, CityId, CityName, DepartmentId, DepartmentName, IsActive, Version, LocationCount, IsPrincipal, GeneralLocationId, CrossDockEnabled = false, CrossDockMaxWaitHours = 24)` |
| Cuerpos | `WmsDtos.cs:30`, `WmsDtos.cs:33` | `CreateWarehouseRequest(Code, Name, CityId)`, `UpdateWarehouseRequest(Name, CityId, IsActive, Version)` |
| Agregado | `src/Modules/Wms/Modules.Wms.Domain/Warehousing/Warehouse.cs:29`, `:71`, `:104` | sólo `Guid? CityId`; `Create(id, tenantId, code, name, cityId, now)`; `Update(name, cityId, isActive, now)` |
| Comandos aplanados | `src/Modules/Wms/Modules.Wms.Application/Warehousing/CreateWarehouse.cs:12-21`, `UpdateWarehouse.cs:10-19` | el request no se anida (S25): las claves de `errors` son `Code`, `Name` |
| Validadores | `CreateWarehouse.cs:26-33`, `UpdateWarehouse.cs:21-27` | sólo código y nombre |
| Ciudad desconocida | `CreateWarehouse.cs:46-58` (`WarehouseRules.EnsureCityAsync`) | `WmsDomainException(WmsErrorCodes.WarehouseCityUnknown)` en Application, después del validador |
| Código | `src/Modules/Wms/Modules.Wms.Domain/WmsErrorCodes.cs:17` | `WarehouseCityUnknown = "wms.warehouse.city_unknown"` |
| Auditoría | `CreateWarehouse.cs:83-96`, `UpdateWarehouse.cs:51-80` | `WarehouseCreated` con `code`, `name`, `cityId`; `WarehouseUpdated` sólo con lo que cambió |
| Acciones | `src/Modules/Wms/Modules.Wms.Application/WmsPorts.cs:116-117` | `wms.warehouse.created`, `wms.warehouse.updated` |
| Mapper | `src/Modules/Wms/Modules.Wms.Application/Warehousing/WarehouseDtoMapper.cs:7-42` | `ToDto(warehouse, city)` y `ToDtoAsync(warehouse, geography, ct)` |
| Lista | `src/Modules/Wms/Modules.Wms.Application/Warehousing/ListWarehouses.cs:25-33` | resuelve ciudades en lote y llama `ToDto` |
| Otros que devuelven el DTO | `SetPrincipalWarehouse.cs:64`, `:82`; `SetWarehouseCrossDock.cs:76` | `WarehouseDtoMapper.ToDtoAsync` |
| Puerto | `WmsPorts.cs:313-318` | `WmsCityRef` y `IWmsGeographyReader.FindCitiesAsync` |
| Adaptador | `src/Bootstrapper/WmsGeographyReader.cs:9-37`; registro en `src/Bootstrapper/QepServiceCollectionExtensions.cs:3344` | `ICityRepository` + `IDepartmentRepository` de Geography |
| Mapeo EF | `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsDbContext.cs:142-181` | `city_id` sin FK (`:153-154`); defaults de base para la fila de un pod viejo (`:172-177`) |
| Última migración | `Persistence/Migrations/20261205031323_DeleteExistingWarehouses.cs` | la nueva va después |
| Principal sembrada | `src/Modules/Wms/Modules.Wms.Application/Inventory/PrincipalWarehouseProvisioner.cs:76` | `Warehouse.Create(…, DefaultName, null, now)`; audita en `:83-95` |
| Rutas | `src/Modules/Wms/Modules.Wms.Api/WarehouseEndpoints.cs:21-30` | `POST /warehouses` y `PUT /warehouses/{warehouseId:guid}`, `wms.warehouse.manage`; no son rutas IK/SK |
| Mapeo HTTP | `src/Api/ApiExceptionHandler.cs:187-190` | `ValidationException` → 422 `validation.failed`; `DomainException` → 422 con su código; el resto (incluida `ArgumentException`) → 500 |

**El precedente de proveedores** que calca el contrato: `SupplierWriteRequest` (`src/Modules/Suppliers/Modules.Suppliers.Application/SuppliersDtos.cs:112-128`),
`SupplierRegionDto(Guid Id, string Name)` (`SuppliersDtos.cs:35`, usado en `:69`), los carriles del validador
(`SupplierWriteRules.cs:89-118`), la red del dominio (`src/Modules/Suppliers/Modules.Suppliers.Domain/Supplier.cs:335-366`), la región
resuelta contra el país en el handler (`SupplierMapping.cs:166-184`) y omitida en la respuesta si Geography ya no la devuelve
(`SupplierMapping.cs:64-69`), y el adaptador de regiones (`src/Bootstrapper/SupplierGeographyLookup.cs:80-94`).

**Dónde está el país del tenant:** `Tenant.Country` (`src/Modules/Tenancy/Modules.Tenancy.Domain/Tenant.cs:79`, default `"CO"`,
normalizado a 2 letras ASCII mayúsculas en `Tenant.cs:587-595`). Otros módulos lo leen con
`ITenantDirectory.GetRegionalSettingsAsync(...)` → `TenantRegionalSettings.Country` (`src/Modules/Tenancy/Modules.Tenancy.Application/ITenantDirectory.cs:36`,
`:48`; implementación `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenantDirectory.cs:45-60`). Precedente directo:
`src/Modules/Support/Modules.Support.Application/Tickets/CreateTicket.cs:333`. Wms.Application ya referencia `Modules.Tenancy.Application`
(`Modules.Wms.Application.csproj:10`) y `WmsLayerTests.ApplicationOnlyReferencesTenancyAmongTheModules`
(`tests/ArchitectureTests/ArchitectureTests/WmsLayerTests.cs:42`) lo permite: **hay forma limpia**, sin referencia nueva entre módulos.
`GetRegionalSettingsAsync` da `null` sin fila (tenant simulado del stub): ahí aplica `CO` (D-4).

## 3. Contrato

Rutas, permisos y verbos **sin cambio**: `POST /api/v1/tenants/{tenantId:guid}/wms/warehouses` (201) y
`PUT /api/v1/tenants/{tenantId:guid}/wms/warehouses/{warehouseId:guid}` (200), las dos con `wms.warehouse.manage`.

### 3.1 Cuerpos (`WmsDtos.cs`)

```csharp
/// <summary>Cuerpo de <c>POST /warehouses</c>. El código lo normaliza el dominio (P-4): «bog» queda «BOG». <c>Country</c> ausente o en
/// blanco es <c>CO</c>: la SPA vieja y Android no lo mandan. Con <c>CO</c> la ciudad va por <c>CityId</c> (DIVIPOLA); fuera de
/// <c>CO</c>, por <c>CityName</c> escrito y <c>RegionId</c> de Geography.</summary>
public sealed record CreateWarehouseRequest(
    string Code,
    string Name,
    Guid? CityId,
    string? Country = null,
    string? CityName = null,
    Guid? RegionId = null);

/// <summary>Cuerpo de <c>PUT /warehouses/{id}</c>. No lleva código: el código es la clave de las etiquetas y no se cambia. Los tres
/// campos de ubicación nuevos van al final y con default para que un cliente viejo siga enlazando.</summary>
public sealed record UpdateWarehouseRequest(
    string Name,
    Guid? CityId,
    bool IsActive,
    long Version,
    string? Country = null,
    string? CityName = null,
    Guid? RegionId = null);
```

### 3.2 Respuesta (`WmsDtos.cs`)

```csharp
public sealed record WarehouseDto(
    Guid Id,
    string Code,
    string Name,
    Guid? CityId,
    string? CityName,
    Guid? DepartmentId,
    string? DepartmentName,
    bool IsActive,
    long Version,
    int LocationCount,
    bool IsPrincipal,
    Guid? GeneralLocationId,
    bool CrossDockEnabled = false,
    int CrossDockMaxWaitHours = 24,
    string Country = "CO",
    WarehouseRegionDto? Region = null);

/// <summary>La región (provincia) de una bodega fuera de Colombia, con su nombre para pintarla sin otra consulta.</summary>
public sealed record WarehouseRegionDto(Guid Id, string Name);
```

El `<summary>` de `WarehouseDto` suma la nota BFF (regla del repo: el motivo va en el DTO): `CityName` es **un solo campo para los dos
carriles** —el nombre DIVIPOLA resuelto con `CO`, el escrito fuera de `CO`— para que la lista pinte la ciudad sin conocer el país;
`DepartmentId`/`DepartmentName` sólo salen con `CO` (los necesita el selector de municipio) y `Region` sólo fuera de `CO`.

| Campo | Con `CO` | Fuera de `CO` |
| --- | --- | --- |
| `Country` | `"CO"` | lo guardado, mayúsculas (`"ES"`) |
| `CityId` | el guardado o `null` | `null` siempre |
| `CityName` | nombre de la ciudad DIVIPOLA resuelta, o `null` | el nombre escrito, o `null` |
| `DepartmentId`, `DepartmentName` | los de la ciudad, o `null` | `null` |
| `Region` | `null` | `{ id, name }` si hay `RegionId` y Geography la devuelve; si no, `null` (referencia blanda, como proveedores) |

Todos los caminos que devuelven `WarehouseDto` lo ganan sin tocarse, porque pasan por el mapper: alta, edición, lista, principal y
cruce (§2).

### 3.3 Códigos de error

| Situación | Status | Código | Clave de `errors` | Capa |
| --- | --- | --- | --- | --- |
| `Country` no es de 2 letras ASCII | 422 | `validation.failed` | `Country` | validador (FluentValidation) |
| `CO` con `CityName` no nulo | 422 | `validation.failed` | `CityName` | validador |
| `CO` con `RegionId` no nulo (incluido `Guid.Empty`) | 422 | `validation.failed` | `RegionId` | validador |
| `CO` con `CityId` que Geography no conoce | 422 | `wms.warehouse.city_unknown` (existe) | — | Application, `WarehouseRules.EnsureCityAsync` (sin cambio) |
| fuera de `CO` con `CityId` no nulo | 422 | `validation.failed` | `CityId` | validador |
| fuera de `CO` con `CityName` de más de 120 caracteres recortado | 422 | `validation.failed` | `CityName` | validador |
| fuera de `CO` con `RegionId = Guid.Empty` | 422 | `validation.failed` | `RegionId` | validador |
| fuera de `CO` con `RegionId` inexistente o de otro país | 422 | **`wms.warehouse.region_unknown`** (nuevo) | — | Application, `WarehouseRules.EnsureRegionAsync` (nuevo), como `city_unknown` |

`wms.warehouse.region_unknown` es el único código nuevo: `WmsErrorCodes.WarehouseRegionUnknown`, junto a `WarehouseCityUnknown`
(`WmsErrorCodes.cs:17`). Lo lanza `WmsDomainException` desde Application, porque el dominio no puede llamar a Geography; igual que
`city_unknown` hoy (`CreateWarehouse.cs:56`).

## 4. Diseño

### 4.1 Dominio (`Warehouse.cs`)

- Constantes nuevas: `ColombiaCountryCode = "CO"`, `CountryLength = 2`, `CityNameMaxLength = 120`.
- Propiedades nuevas: `string Country` (default `ColombiaCountryCode`), `string? CityName`, `Guid? RegionId`.
- Valor nuevo `WarehouseLocality` (record en `Modules.Wms.Domain.Warehousing`): `(string Country, Guid? CityId, string? CityName,
  Guid? RegionId)`, con `static WarehouseLocality Colombian(Guid? cityId)`. No se llama `WarehouseLocation`: `Location` ya es la
  ubicación del árbol de la bodega.
- `Create(WarehouseId, Guid tenantId, string code, string name, WarehouseLocality locality, DateTimeOffset now)` y
  `Update(string name, WarehouseLocality locality, bool isActive, DateTimeOffset now)`. Las firmas actuales con `Guid? cityId` se
  **conservan** como atajo que delega con `WarehouseLocality.Colombian(cityId)`: las usan una docena de pruebas (por ejemplo
  `tests/Modules/Wms/Modules.Wms.UnitTests/WarehouseTests.cs:12`, `Tasks/TaskWorld.cs:22`,
  `tests/Modules/Wms/Modules.Wms.IntegrationTests/WmsPersistenceTests.cs:43`,
  `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/WarehouseSeedOnActivationTests.cs:200`) y cambiarlas no aporta.
- `EnsureValidLocality` (privado, calca `Supplier.EnsureValidLocation`): país `Trim().ToUpperInvariant()` de 2 letras ASCII; con `CO`,
  `CityName` y `RegionId` nulos; fuera de `CO`, `CityId` nulo, `RegionId` distinto de `Guid.Empty`, `CityName` recortado, vacío → nulo,
  hasta 120. **Viola una regla → `ArgumentException`/`ArgumentOutOfRangeException`, no un código nuevo**: es el precedente de la bodega
  (`NormalizeName`, `Warehouse.cs:319-325`, y la nota de `CreateWarehouse.cs:23-25`): el validador cubre cada caso con su campo y el
  dominio es la red que nunca debería saltar. Un código de dominio nuevo sería un código de error fuera del contrato aprobado.

### 4.2 Application

- **Comandos** (`CreateWarehouseCommand`, `UpdateWarehouseCommand`): suman `string Country`, `string? CityName`, `Guid? RegionId`, al
  final y aplanados como hoy (S25). `From(...)` hace `Country = string.IsNullOrWhiteSpace(request.Country) ? Warehouse.ColombiaCountryCode
  : request.Country.Trim()` (regla 1) y pasa `CityName` y `RegionId` crudos: el validador tiene que ver el valor que llegó.
- **Interfaz** `IWarehouseLocalityCommand { string Country; Guid? CityId; string? CityName; Guid? RegionId; }`, implementada por los dos
  comandos, y **`WarehouseLocalityRules : AbstractValidator<IWarehouseLocalityCommand>`** (internal, en `CreateWarehouse.cs` junto a
  `WarehouseRules` o en su archivo), incluida con `Include(new WarehouseLocalityRules())` en `CreateWarehouseValidator` y
  `UpdateWarehouseValidator`. Mismo patrón que `SupplierWriteRules` (`SupplierWriteRules.cs:12-54`); las claves quedan planas (`Country`,
  `CityName`, `RegionId`, `CityId`).

  ```text
  Country   NotEmpty; Length(2) y todas IsAsciiLetter          → errors.Country
  carril    IsColombian = Country.Trim() == "CO" (sin distinguir caja)
  CO        CityName Null()                                     → errors.CityName
            RegionId Null()                                     → errors.RegionId
  fuera     CityId   Null()                                     → errors.CityId
            CityName Must(null o Trim().Length <= 120)          → errors.CityName
            RegionId NotEqual(Guid.Empty)                       → errors.RegionId
  ```

- **`WarehouseRules.EnsureRegionAsync(IWmsGeographyReader geography, string country, Guid? regionId, CancellationToken ct)`** (nuevo,
  `CreateWarehouse.cs` junto a `EnsureCityAsync`): sin `regionId` no consulta; si `FindRegionsAsync` no lo devuelve o su
  `CountryCode` no es `country.ToUpperInvariant()` (ordinal), lanza `WmsDomainException(WmsErrorCodes.WarehouseRegionUnknown, "The region
  does not exist or does not belong to the country.")`. Como en proveedores (`SupplierMapping.cs:166-184`), un país sin catálogo y un id
  de departamento colombiano mandado como región (lo que devuelve `GET /countries/CO/regions`) fallan igual que uno inexistente.
- **Handlers**: orden autorizar → validar → (edición: cargar y `WmsVersions.Ensure`) → `EnsureCityAsync` (sin cambio) →
  `EnsureRegionAsync` → dominio. Arman el `WarehouseLocality` desde el comando.
- **Auditoría** (regla 4):
  - `WarehouseCreated` del alta: suma `["country"] = warehouse.Country`, `["cityName"] = warehouse.CityName`,
    `["regionId"] = warehouse.RegionId?.ToString()` a `code`, `name`, `cityId` (`CreateWarehouse.cs:90-95`).
  - `WarehouseUpdated` de la edición: `before` pasa a `(Name, Country, CityId, CityName, RegionId, IsActive)` y cada uno de los tres
    nuevos entra en `changed` **sólo si cambió**, como el resto (`UpdateWarehouse.cs:55-70`).
  - `WarehouseCreated` de `PrincipalWarehouseProvisioner`, en la rama que crea (`PrincipalWarehouseProvisioner.cs:67-79`): suma
    `["country"]` al payload de `isPrincipal`/`generalLocationId`. La rama que promueve una bodega existente (`WarehouseUpdated`) no
    cambia el país y no lo audita.
- **Puerto** (`WmsPorts.cs:312-318`):

  ```csharp
  /// <summary>Una región de Geography (provincia) para una bodega fuera de Colombia: el país al que pertenece y su nombre.</summary>
  public sealed record WmsRegionRef(Guid Id, string CountryCode, string Name);

  public interface IWmsGeographyReader
  {
      Task<IReadOnlyDictionary<Guid, WmsCityRef>> FindCitiesAsync(IReadOnlyCollection<Guid> cityIds, CancellationToken ct);

      /// <summary>Regiones por id, en lote y con una consulta. Los ids que no existen no salen. Sin ids no consulta.</summary>
      Task<IReadOnlyDictionary<Guid, WmsRegionRef>> FindRegionsAsync(IReadOnlyCollection<Guid> regionIds, CancellationToken ct);
  }
  ```

- **Mapper** (`WarehouseDtoMapper.cs`): `ToDto(Warehouse warehouse, WmsCityRef? city, WmsRegionRef? region)`. Con `CO`: `CityName =
  city?.Name`, departamento de la ciudad, `Region = null`. Fuera de `CO`: `CityName = warehouse.CityName`, departamento `null`, `Region =
  region is null ? null : new WarehouseRegionDto(region.Id, region.Name)`. `Country = warehouse.Country`. `ToDtoAsync` resuelve la
  ciudad (como hoy) y, fuera de `CO` y con `RegionId`, la región con `FindRegionsAsync`.
- **Lista** (`ListWarehouses.cs:25-33`): además de las ciudades, junta los `RegionId` distintos de las bodegas fuera de `CO` y los
  resuelve en **una** llamada a `FindRegionsAsync` (sin N+1, como las ciudades).

### 4.3 Bootstrapper (`WmsGeographyReader.cs`)

Suma `IRegionRepository` al constructor y `FindRegionsAsync` con el mismo cuerpo que `SupplierGeographyLookup.FindRegionsAsync`
(`SupplierGeographyLookup.cs:80-94`): `Distinct`, sin ids no toca el repositorio, `regionRepository.ListByIdsAsync`, y
`new WmsRegionRef(region.Id.Value, region.CountryCode, region.Name)`. El registro de `QepServiceCollectionExtensions.cs:3344` no cambia
(el contenedor resuelve el parámetro nuevo).

**No es SQL crudo**: el adaptador usa los repositorios de Geography (`ICityRepository`, `IDepartmentRepository`, `IRegionRepository`),
igual que el de proveedores. No lee columnas por nombre, así que `.claude/rules/sql-entre-modulos.md` no gana entrada.

### 4.4 `PrincipalWarehouseProvisioner` (regla 7, D-4)

Suma `ITenantDirectory tenantDirectory` al constructor (registro sin cambio: `WmsInfrastructureExtensions.cs:47`, `AddScoped`). En la
rama que crea (`PrincipalWarehouseProvisioner.cs:76`):

```csharp
var country = (await tenantDirectory.GetRegionalSettingsAsync(new TenantId(tenantId), ct))?.Country ?? Warehouse.ColombiaCountryCode;
principal = Warehouse.Create(WarehouseId.New(), tenantId, code, DefaultName, new WarehouseLocality(country, null, null, null), now);
```

- La consulta va **sólo** en la rama que crea: la reparación perezosa del primer evento de inventario (`InventoryEventApplier`) no paga
  una lectura a Tenancy cuando la principal ya existe.
- Lee por la conexión de `TenancyDbContext`, fuera de la transacción de Wms: es una lectura de una fila ya confirmada. La activación
  corre después del commit de quien prende el módulo (`WmsModuleActivation.cs:15`), y el primer evento llega de un tenant que ya existe.
- El país de `Tenant` ya viene normalizado (`Tenant.cs:587-595`), así que `EnsureValidLocality` no puede saltar con él.
- La rama que promueve la bodega activa más antigua **no** le cambia el país: ya tiene el suyo.

### 4.5 Persistencia y migración

Mapeo (`WmsDbContext.cs`, después de `:154`):

```csharp
// Con default en la base: la fila que inserta un pod viejo (sin conocer la columna) nace colombiana, y las bodegas que ya existen
// quedan en CO sin backfill (D-7).
warehouse.Property(value => value.Country).HasColumnName("country").HasMaxLength(Warehouse.CountryLength)
    .HasDefaultValue(Warehouse.ColombiaCountryCode);
warehouse.Property(value => value.CityName).HasColumnName("city_name").HasMaxLength(Warehouse.CityNameMaxLength);
// Referencia blanda a geography.regions, como city_id: otro esquema, otro contexto.
warehouse.Property(value => value.RegionId).HasColumnName("region_id");
```

Migración `AddWarehouseCountry` (con el factory de diseño: `dotnet ef migrations add AddWarehouseCountry --project
src/Modules/Wms/Modules.Wms.Infrastructure --context WmsDbContext -o Persistence/Migrations`), con su `Designer` y el snapshot:

```text
Up:   ALTER TABLE wms.warehouses ADD country   character varying(2)   NOT NULL DEFAULT 'CO';
      ALTER TABLE wms.warehouses ADD city_name character varying(120) NULL;
      ALTER TABLE wms.warehouses ADD region_id uuid NULL;
Down: DropColumn region_id, city_name, country.
```

**Revisión del `Up` (regla dura del repo):** sólo `AddColumn`. No hay `DELETE`, `TRUNCATE`, `DROP`, conversión ni `UPDATE`. El
`DEFAULT 'CO'` con `NOT NULL` en PostgreSQL ≥ 11 es un cambio de catálogo: las filas existentes **leen** `CO` sin reescritura, y no se
pisa ningún valor guardado (la columna no existía). Sin FK ni índice nuevo. El `Down` sí quita las tres columnas: sólo corre en un
rollback manual. Se le informa este resultado al owner antes del merge, como pide la regla.

**Expand/contract** (`.claude/rules/build-y-despliegue.md`): aditiva. Un pod viejo que inserta una bodega no nombra `country` y la base
pone `CO`; uno que la edita sólo actualiza las columnas que conoce (EF manda las propiedades modificadas), así que no borra el país ni
la ciudad escrita de una bodega de afuera. No necesita corte.

## 5. Criterios de aceptación

1. `POST` sin `country` (o con `""`/`"  "`) crea la bodega con `country = 'CO'` y responde `"country": "CO"`, `"region": null`.
2. `POST` con `country: "es"` guarda `ES` y responde `"country": "ES"`.
3. `country` de 1 o 3 caracteres, o con algo que no sea letra ASCII (`"C1"`, `"ÑA"`), responde 422 `validation.failed` con `errors.Country`.
4. Con `CO`: `cityName` no nulo → 422 con `errors.CityName`; `regionId` no nulo → 422 con `errors.RegionId`; `cityId` desconocido → 422
   `wms.warehouse.city_unknown` (sin cambio).
5. Fuera de `CO`: `cityId` no nulo → 422 con `errors.CityId`; `cityName` de 121 caracteres tras recortar → 422 con `errors.CityName`;
   `regionId = Guid.Empty` → 422 con `errors.RegionId`; región inexistente, de otro país o un departamento colombiano → 422
   `wms.warehouse.region_unknown`.
6. Fuera de `CO`: `cityName` se guarda recortado y `"   "` se guarda `NULL`; sin ciudad ni región la bodega se crea igual (D-2).
7. La respuesta de una bodega `ES` con Madrid lleva `cityId: null`, `cityName` escrito, `departmentId`/`departmentName` nulos y
   `region: { id, name: "Madrid" }`; la lista dice lo mismo. Una bodega `CO` con ciudad lleva `departmentId`/`departmentName` y
   `region: null`.
8. Los mismos carriles valen en el `PUT`; pasar una bodega de `ES` a `CO` limpia `city_name` y `region_id` (el cuerpo los manda nulos).
9. `wms.warehouse.created` guarda `country`, `cityName` y `regionId`; `wms.warehouse.updated` guarda los que cambiaron.
10. Prender `wms` en un tenant con `country = 'ES'` siembra `PRINCIPAL` con `country = 'ES'`; sin ajustes regionales (stub), con `CO`.
11. Una fila insertada sin nombrar `country` (pod viejo) queda en `CO`; `city_name` y `region_id` quedan nulos.
12. Rutas, permisos y códigos existentes sin cambio; `WmsDbContextMappingTests` sin cambios de modelo pendientes.

## 6. Plan de pruebas

Unitarias (`tests/Modules/Wms/Modules.Wms.UnitTests/`):

- `WarehouseTests.cs` (existe): `CreateWithoutLocalityIsColombian`; `ACountryIsStoredUppercase`; `AForeignCityNameIsTrimmedAndBlankIsNull`;
  `AColombianLocalityRejectsCityNameAndRegion` (red: `ArgumentException`); `AForeignLocalityRejectsACityId`;
  `UpdateMovesAWarehouseFromSpainToColombiaAndClearsCityNameAndRegion`.
- `WarehouseLocalityValidatorTests.cs` (nuevo): teorías sobre `CreateWarehouseValidator` **y** `UpdateWarehouseValidator`, una fila por
  carril y campo: país inválido → `Country`; `CO` + `CityName` → `CityName`; `CO` + `RegionId` (`Guid.Empty` incluido) → `RegionId`;
  `ES` + `CityId` → `CityId`; `ES` + 121 caracteres → `CityName`; `ES` + `Guid.Empty` → `RegionId`; y los válidos de cada carril.
- `CreateWarehouseValidatorTests.cs` (existe): `Valid` gana el país; `AnAbsentCountryReadsAsColombia` sobre `CreateWarehouseCommand.From`
  con `Country = null`, `""` y `"  "`.
- `Inventory/WmsModuleActivationTests.cs` (existe): el `World` recibe un `FakeTenantDirectory` (implementa `ITenantDirectory`; los demás
  métodos lanzan `NotSupportedException`); `TurningOnWmsSeedsThePrincipalWithTheTenantCountry` (`ES`) y
  `WithoutRegionalSettingsThePrincipalIsColombian` (`null`). El primero mira también `audit.Changes["country"]`.
- `WmsDbContextMappingTests.cs` (existe): `TheWarehouseLocalityColumnsAreMapped` (`country` `varchar(2)` con default `CO`, `city_name`
  `varchar(120)`, `region_id`); la prueba de cambios pendientes del modelo (`:20`) amarra el snapshot.

Unitarias de Bootstrapper (`tests/Bootstrapper/Bootstrapper.UnitTests/GeographyLookupTests.cs`, existe; dobles en
`GeographyTestDoubles.cs:64`): `WmsFindRegionsWithoutIdsDoesNotReachGeography` y `WmsFindRegionsReturnsCountryAndName` (con
`Region.Create`, `Region.cs:33`).

Integración (`tests/Modules/Wms/Modules.Wms.IntegrationTests/`):

- `WarehouseCountryApiTests.cs` (nuevo, mismo arnés que `WarehouseApiTests`: `OpenAsync`, `CreateManager`, `Write`, `CodeOfAsync`):
  - `AnAbsentCountryCreatesAColombianWarehouse` (criterio 1).
  - `EachLaneRejectsTheFieldThatDoesNotBelongWithItsKey` (teoría: criterios 3, 4 y 5 con `errors.<Campo>`).
  - `ARegionOfAnotherCountryIsRegionUnknown` (Madrid con `country: "FR"`) y `AColombianDepartmentAsRegionIsRegionUnknown`. El id de Madrid
    sale de `GET /api/v1/countries/ES/regions` con `code == "28"`, como `SuppliersApiHarness.MadridRegionIdAsync`
    (`tests/Modules/Suppliers/Modules.Suppliers.IntegrationTests/SuppliersApiHarness.cs:125-132`); se copia al arnés de Wms.
  - `ASpanishWarehouseComesBackWithCountryCityNameAndRegion` (criterio 7, alta y lista).
  - `UpdatingToColombiaClearsTheForeignFields` (criterio 8).
  - `CreateAndUpdateAuditTheLocality` (criterio 9, `changed_fields ->> 'country'` en `audit.entries`, como
    `InitialBalanceImportTests.cs:598`).
- `WarehouseCountryMigrationTests.cs` (nuevo, como `CrossDockMigrationTests.cs`): `AWarehouseInsertedByAnOldPodIsColombian` (criterio 11).
- `WarehouseApiTests.cs` y `WarehouseDepartmentTests.cs` (existen): siguen verdes sin tocarlos; prueban que el carril `CO` no cambió.

Integración de Tenancy (`tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/WarehouseSeedOnActivationTests.cs`, existe):
`TurningOnWmsSeedsThePrincipalWithTheTenantCountry`: registra el tenant, `UPDATE tenancy.tenants SET country = 'ES'` (como
`CustomersApiHarness.cs:277`), prende `wms` y lee `country` de `wms.warehouses`.

Arquitectura: ninguna prueba de `tests/ArchitectureTests/` cambia; no hay referencia nueva entre módulos.

## 7. Archivos que se tocan

- `src/Modules/Wms/Modules.Wms.Domain/Warehousing/Warehouse.cs`
- `src/Modules/Wms/Modules.Wms.Domain/Warehousing/WarehouseLocality.cs` (nuevo)
- `src/Modules/Wms/Modules.Wms.Domain/WmsErrorCodes.cs`
- `src/Modules/Wms/Modules.Wms.Application/WmsDtos.cs`
- `src/Modules/Wms/Modules.Wms.Application/WmsPorts.cs`
- `src/Modules/Wms/Modules.Wms.Application/Warehousing/CreateWarehouse.cs`
- `src/Modules/Wms/Modules.Wms.Application/Warehousing/UpdateWarehouse.cs`
- `src/Modules/Wms/Modules.Wms.Application/Warehousing/WarehouseDtoMapper.cs`
- `src/Modules/Wms/Modules.Wms.Application/Warehousing/ListWarehouses.cs`
- `src/Modules/Wms/Modules.Wms.Application/Inventory/PrincipalWarehouseProvisioner.cs`
- `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsDbContext.cs`
- `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/Migrations/<timestamp>_AddWarehouseCountry.cs` y `.Designer.cs` (nuevos)
- `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/Migrations/WmsDbContextModelSnapshot.cs`
- `src/Bootstrapper/WmsGeographyReader.cs`
- Pruebas de §6.
- `.claude/rules/wms.md`: una línea al cerrar (el país de la bodega se lee de `Tenant` sólo al sembrar; el `PUT` sin `country` la
  vuelve `CO`, ver §9).

No se tocan `SetPrincipalWarehouse.cs` ni `SetWarehouseCrossDock.cs` (ganan los campos por el mapper), ni rutas, permisos o políticas.

## 8. Plan en bloques (TDD, un commit por tarea)

**Bloque 1: dominio y persistencia**

1. *Dominio.* RED: las pruebas nuevas de `WarehouseTests`. GREEN: `WarehouseLocality`, constantes, propiedades, `EnsureValidLocality`,
   sobrecargas de `Create`/`Update` (las viejas delegan). `test(wms)`/`feat(wms)`.
2. *Mapeo y migración.* RED: `TheWarehouseLocalityColumnsAreMapped` y `WarehouseCountryMigrationTests`. GREEN: mapeo en `WmsDbContext`,
   `dotnet ef migrations add AddWarehouseCountry`; revisar a mano que el `Up` sólo agregue columnas.

**Bloque 2: contrato, validación, región y auditoría**

3. *Puerto y adaptador.* RED: las dos pruebas de `GeographyLookupTests`. GREEN: `WmsRegionRef`, `FindRegionsAsync` en el puerto y en
   `WmsGeographyReader`.
4. *Cuerpos, comandos y validador.* RED: `WarehouseLocalityValidatorTests` y `AnAbsentCountryReadsAsColombia`. GREEN: campos nuevos en
   los records, `IWarehouseLocalityCommand`, `WarehouseLocalityRules` con `Include` en los dos validadores, `From` con el default `CO`.
5. *Handlers, DTO y lista.* RED: `WarehouseCountryApiTests`. GREEN: `WmsErrorCodes.WarehouseRegionUnknown`,
   `WarehouseRules.EnsureRegionAsync`, handlers con `WarehouseLocality`, auditoría, `WarehouseDto`/`WarehouseRegionDto` con su nota BFF,
   mapper y lista con regiones en lote.

**Bloque 3: semilla con el país del tenant**

6. *Provisionador.* RED: las dos pruebas nuevas de `WmsModuleActivationTests` y `TurningOnWmsSeedsThePrincipalWithTheTenantCountry`.
   GREEN: `ITenantDirectory` en `PrincipalWarehouseProvisioner`, país en la rama que crea y en su auditoría.

El implementador corre build, unitarias e integración **filtrada** por sus clases (`WarehouseCountryApiTests`,
`WarehouseCountryMigrationTests`, `WarehouseApiTests`, `WarehouseDepartmentTests`, `WarehouseSeedOnActivationTests`). El gate
(`.\scripts\test-feature.ps1`) lo corre quien cierra la rama.

## 9. Riesgos

- **Un cliente viejo que edita una bodega de afuera la vuelve colombiana.** Es la consecuencia directa de la regla 1 aprobada: un `PUT`
  sin `country` se lee `CO`, y como `cityName`/`regionId` también llegan nulos, la bodega queda `CO`, sin ciudad escrita ni región. El
  repo ya documentó este patrón para la zona horaria de los turnos (`.claude/rules/wms.md:335-337`: «una consola vieja que no la mande
  la borraría en cada edición de la bodega»). Hoy no hay bodegas fuera de `CO` (el frontend que las crea no existe todavía), así que el
  riesgo empieza con el frontend nuevo y dura lo que tarde en actualizarse una pestaña vieja de la SPA o, si edita bodegas, la app
  Android. Se implementa tal cual el contrato; si el owner prefiere que un `PUT` sin `country` conserve el guardado, es un cambio de la
  regla 1 y se le pregunta en la tarjeta, no se decide acá.
- **Ventana del despliegue**: un pod viejo puede poner `city_id` a una bodega de afuera durante el rollout (no conoce el carril). Dura
  el rollout y no rompe nada: el mapper nuevo no muestra la ciudad DIVIPOLA de una bodega de afuera, y la próxima edición la limpia.
- **Backend antes que frontend** (de la tarjeta): sin este backend, el frontend nuevo vería sus claves ignoradas.

## 10. Desviaciones del contrato aprobado

Ninguna en ruta, campo, código de error ni permiso. Dos precisiones que no cambian el contrato:

- La tarjeta cita `PrincipalWarehouseProvisioner` (`:74`); en `8a77b151f` el `Warehouse.Create` está en la línea 76.
- El encargo describe `WmsGeographyReader` como SQL crudo sobre Geography: no lo es. Usa los repositorios de Geography, igual que
  `SupplierGeographyLookup` (§4.3), y `FindRegionsAsync` sigue ese camino.

## 11. Decisiones abiertas

Ninguna. El país del tenant se lee limpio desde Wms (`ITenantDirectory.GetRegionalSettingsAsync`, §2), y el riesgo de §9 es una
consecuencia de la regla 1 ya aprobada, no una decisión que falte para construir.
