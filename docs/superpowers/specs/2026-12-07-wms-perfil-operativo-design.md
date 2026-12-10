# WMS: perfil operativo de la bodega (Warehouse Intelligence, rebanada 5)

- **Tarjeta:** <https://trello.com/c/B3MxGphC> (`[backend]`, rebanada 5 de 8)
- **Necesidad:** https://trello.com/c/hBOTq8Oo
- **Prototipo:** https://claude.ai/artifact/BSN4bBjiApWK7RPz9cRRMT, mesa «Asistente de configuración», pasos 1 a 8 y 10 (no se abrió
  para este spec: la guía y las capturas de la maqueta viven en `qep-frontend` `develop` de otro PC, merge `10e00d90`, que todavía no
  está en el remoto; verificado con `gh api …/git/trees/develop` el 2026-12-07).
- **Rama:** `feature/wms-perfil-operativo`, desde `develop` `0298f4e1a` (ya trae la rebanada 3, equipos de picking).
- **Habilita:** <https://trello.com/c/nnkDCVPo> (`[frontend]`, rebanada 5). La esperan el diagnóstico y la simulación
  (<https://trello.com/c/X0SDZwDW>) y la reubicación (<https://trello.com/c/U1uPkBT2>), que leen el perfil activo.
- **Contrato:** aprobado por el owner el 2026-12-06 (D3, D4, D6 y D7). Este spec lo sigue; lo que agrega o cambia está nombrado en §11
  («Desviaciones del contrato aprobado») y lo que el contrato dejaba abierto, en §12 («Decisiones menores»). Por la regla del owner del
  2026-12-06 nada de eso bloquea: se registra en el comentario de cierre para que el owner lo vea en «Code Review».

## 1. Pedido (copia literal del encargo)

> CONTRATO APROBADO POR EL OWNER (copia literal; es la fuente, no lo cambies). Base `/api/v1/tenants/{tenantId}/wms`:
> - `GET /warehouses/{warehouseId}/operating-profile`, `wms.intelligence.read` (permiso nuevo). Responde `{ active, versions, catalogs }`: `active` es la versión activa o `null`; `versions[]`: `{ number, status, createdByName, createdAt, activatedAt }` con `status` `Saved` / `Active` / `Superseded`; `catalogs` trae las listas que el asistente ofrece (reglas, objetivos, modalidades, métodos de identificación, validaciones) con su clave y su texto.
> - `GET /warehouses/{warehouseId}/operating-profile/facts`, `wms.intelligence.read`. Lo que QEP calcula del historial (90 días): pedidos por día, líneas por pedido, unidades por línea, porcentaje de urgentes, productos por clase, cada uno con `value`, `source` y `sampleSize`. Se calcula en el backend; la pantalla no promedia nada.
> - `POST /warehouses/{warehouseId}/operating-profile/versions`, `wms.intelligence.manage` (nuevo), con `Idempotency-Key`. Cuerpo `{ profile, activate }`. Responde la lectura entera.
> - `POST /warehouses/{warehouseId}/operating-profile/versions/{number}/activate`, `wms.intelligence.manage`.
> - `profile`: `{ overrides, cutoffTimes[], cutoffMarginMin, maxGroupWaitMin, pickFromLocationTypes[], allocation, equipmentIds[], sorting: { zoneLocationId, positions, simultaneousGroups, maxOrdersPerGroup, idMethod, checks[], readers, staff, unitsPerHour }, operators: [{ memberId, picks, shiftId, zoneLocationIds[], equipmentTypeIds[] }], rules[], splitPolicy, goals[] }`. `goals[]` es la lista ordenada de los 7 objetivos; `rules[]` son claves del catálogo.
> - `PUT /variant-profiles/…`: ya existe, cambia: suma `isFragile`, `isBulky` y `specialHandling` (bool, `false` por defecto).
> - Errores (422): `wms.operating_profile.invalid` con mapa `errors` (la clave es la ruta del campo), `wms.operating_profile.cutoff_duplicated`, `wms.operating_profile.goals_incomplete` (faltan o sobran objetivos), `wms.operating_profile.version_not_found` (404).
> - El borrador en curso no vive en el servidor (localStorage del frontend). Lo que no cambia: turnos, estrategia de asignación de salidas y tareas. Activar un perfil no crea ni cambia tareas.
>
> Criterios de aceptación: guardar sin activar deja `active` como estaba y suma versión `Saved`; activar deja la anterior `Superseded` con quién y cuándo; una versión guardada no se edita; `facts` de bodega sin historial responde datos `null` con `sampleSize: 0` (no error); un equipo u operario inexistente se rechaza por su campo; auditoría en guardar y activar. Fuera de alcance: diagnóstico/simulación, reubicación, IA, ejecutar picking agrupado. Prototipo en la tarjeta (no lo abras): pasos 1 a 8 y 10 del asistente.
> Decisiones aprobadas: D3 permisos nuevos `wms.intelligence.read/manage`, D4 picking agrupado sólo configurado, D6 horarios de corte, D7 habilitaciones del operario.

**Criterios de aceptación de la tarjeta (copia literal):**

> - Guardar sin activar deja `active` como estaba y suma una versión `Saved`.
> - Activar una versión deja la anterior en `Superseded`, con quién y cuándo.
> - Una versión guardada no se edita: un cambio es otra versión.
> - `facts` de una bodega sin historial responde los datos en `null` con `sampleSize: 0`, no un error.
> - Un equipo o un operario que ya no existe se rechaza por su campo.
> - Auditoría en guardar y en activar.

> **Fuera de esta rebanada:** diagnóstico y simulación (6), reubicación (7), IA (8) y ejecutar picking agrupado (D4: otra necesidad).

## 2. Lo que hay hoy (verificado en `0298f4e1a`)

| Pieza | Dónde | Qué dice para este cambio |
| --- | --- | --- |
| Perfil operativo | — | No existe ninguna entidad, tabla, ruta ni permiso (`grep -ri "operating\|intelligence" src/Modules/Wms` vacío). |
| Permisos de WMS | `Modules.Wms.Application/WmsPermissions.cs` | 26 constantes; ninguna `wms.intelligence.*`. |
| Las dos mitades de un permiso | `src/Bootstrapper/QepServiceCollectionExtensions.cs`: `PermissionDefinition` con `Shape` (~5450), lista de `admin` (~3767), política (~6137) | Las tres se escriben a mano. `CompositionRootTests` cuenta 143 constantes (línea 456), lista las formas (`Shape`, ~1083) y vigila que los permisos de bodega que ninguna plantilla lleva sean sólo de `admin` (~1100). |
| Autorización en el handler | `WmsSupport.cs`, `WmsAuthorization.EnsureAsync` | Tenant ajeno o sin permiso → 403 `authorization.denied`; módulo apagado → 403 `tenancy.module_not_enabled`. |
| Bodega ajena o inexistente | `IWarehouseRepository.ExistsAsync` / `GetAsync`, `WmsWarehouseFilter.EnsureOwnedAsync` | 403 `authorization.denied`, nunca 404. |
| Idempotencia | `Modules.Wms.Api/IdempotencyKeyFilter.cs`, `RequireIdempotencyKey()`, `IIdempotentRequest`, `IOperationReceipts.Record` | Clave UUID; sin clave o no UUID → 428 `wms.idempotency_key_required`; misma clave con otro cuerpo → 409 `wms.idempotency_key_reused`; repetir devuelve la respuesta guardada con **200** aunque el original fuera 201. El recibo se escribe **antes** de `SaveChangesAsync` (regla de `wms.md`). Precedente de handler: `ReleaseOutboundOrder.cs:168`. |
| Candado de negocio | `IWmsUnitOfWork.LockAsync(key)` dentro de `BeginTransactionAsync` | Precedente: `shift-schedule:{id:N}` en `WarehouseShiftSchedules.cs:276`. |
| Error de dominio con campos | `BuildingBlocks.Domain/IHasFieldErrors.cs`, `ApiExceptionHandler.cs:78` | Un `DomainException` que implementa `IHasFieldErrors` sale 422 **con su código y** el mapa `errors`. `WmsDomainException` hoy no lo implementa; `CatalogDomainException` es el precedente. |
| Claves de `errors` en camelCase | `WarehouseShiftSchedules.cs:132-200` (`shifts[0].name`, `timeZone`) | WMS ya arma rutas camelCase a mano con `context.AddFailure(path, …)`. Las horas `HH:mm` se leen con `ShiftClock.TryParse`. |
| Equipos y tipos | `IEquipmentRepository.ListAsync(tenant, warehouse)`, `IEquipmentTypeRepository.ListAsync(tenant)` | Rebanada 3, ya en `develop`. |
| Turnos de la bodega | `IWarehouseShiftScheduleRepository.FindAsync(tenant, warehouse)` → `WarehouseShift.Id` | `Id` estable entre ediciones (lo copia el turno del operario sin FK). |
| Zonas | `Warehouse.Locations` (`GetAsync` trae el árbol), `Location.Kind == LocationKind.Zone`, `IsVirtual` | `LocationKind`: `Zone`, `Aisle`, `Rack`, `Level`, `Bin`, `Dock`, `Virtual`. |
| Membresías | `IWmsMemberDirectory` (`Tasks/IWmsMemberDirectory.cs`), adaptador `src/Bootstrapper/WmsMemberDirectory.cs`; `WmsCaller.RequireAsync` | `FindNamesAsync` (nombres en cualquier estado), `CanPerformAsync` (una membresía activa con un permiso). **No hay** «¿cuáles de estos ids son membresías activas?». |
| Historial de salidas | `wms.outbound_orders` (`tenant_id`, `warehouse_id`, `status`, `released_at`), `wms.outbound_order_lines` (`variant_id`, `quantity_requested`, `line_status`) | Índice `IX_outbound_orders_warehouse_status (tenant_id, warehouse_id, status)`. |
| Urgencia | `wms.tasks.urgent` (bool); el `Pick` de un pedido lleva `type = 'Pick'`, `source_type = 'OutboundOrder'`, `source_id = outbound_orders.id` | Índice `IX_tasks_source (tenant_id, source_type, source_id)`. El pedido de salida no guarda urgencia propia: la marca el supervisor en la tarea. |
| Perfil de variante | `VariantLogisticsProfile`, `ProfileChanges`, `UpdateVariantProfile.cs`, `VariantProfileDtoMapper`, tabla `wms.variant_profiles` | Sin frágil, voluminoso ni manejo especial. `UpdateVariantProfileRequest` es **posicional**. |
| Retención de usuarios | `Persistence/WmsUserReferenceProbe.cs` | «Toda columna nueva con id de membresía o de usuario en el esquema `wms` entra en esa sonda» (`wms.md`). |
| Última migración de Wms | `20261207034939_AddPickingEquipment` | La nueva va encima. |

## 3. Diseño

### 3.1 Dónde vive

Todo en el área `Warehousing`, que ya existe en las cuatro capas (como el plano y los equipos): **no hay carpeta nueva** y
`WmsLayerTests` no cambia. El dominio guarda bodega, equipos, turnos, zonas y membresías como `Guid`, así que `Warehousing` sigue sin
depender de `Shifts` ni de `Tasks` (`DomainAreasOnlyDependDownwards`).

### 3.2 Modelo de datos: una tabla de versiones con el perfil en `jsonb`

**Decisión: `jsonb`, no normalizado.** Motivos, en orden de peso:

1. **Una versión es una foto inmutable** (decisión de arquitectura aprobada: «perfil operativo versionado e inmutable»). Nunca se
   actualiza un campo suelto; se escribe una vez y se lee entera. Normalizar daría ocho tablas hijas (cortes, tipos de ubicación,
   equipos, validaciones, operarios, zonas por operario, tipos de equipo por operario, reglas, objetivos) que sólo se insertan y se leen
   juntas.
2. **Las referencias no deben ser FK.** La versión 3 tiene que seguir legible cuando un equipo, un turno o una zona que nombraba se borra
   después: es historia. Con FK habría que elegir entre impedir borrar el equipo (`RESTRICT`, rompe el CRUD de la rebanada 3) o perder la
   historia (`SET NULL`/`CASCADE`). La validez de cada id se comprueba **al guardar** (§5.3), que es lo que pide el criterio.
3. **Lo leen entero** la rebanada 6 (diagnóstico y simulación) y la 7 (reubicación): ninguna consulta filtra por un campo del perfil.
4. **Evolución:** la columna `schema_version` (1 hoy) deja que un corte futuro lea una forma vieja sin migrar datos (el `Up` no puede
   reescribir valores guardados: regla dura).

Lo que se pierde (y se acepta): no se puede consultar «qué versiones usan el equipo X» con un índice. Nadie lo pide.

#### Tabla `wms.operating_profile_versions`

| Columna | Tipo | Nota |
| --- | --- | --- |
| `id` | `uuid` PK | v7 |
| `tenant_id` | `uuid NOT NULL` | |
| `warehouse_id` | `uuid NOT NULL` | FK a mano `FK_operating_profile_versions_warehouse` → `wms.warehouses(id)` `ON DELETE RESTRICT` (el dominio guarda `Guid` y la clave de `Warehouse` es `WarehouseId`, como `FK_equipment_warehouse`; el snapshot no la conoce) |
| `number` | `integer NOT NULL` | 1, 2, 3… por bodega |
| `status` | `varchar(16) NOT NULL` | `Saved`, `Active`, `Superseded` |
| `schema_version` | `smallint NOT NULL DEFAULT 1` | forma del `jsonb` |
| `profile` | `jsonb NOT NULL` | `OperatingProfileSettings` serializado (§3.3), claves camelCase |
| `created_by` | `uuid NOT NULL` | **membresía** (`WmsCaller.RequireAsync`) |
| `created_at` | `timestamptz NOT NULL` | |
| `activated_by` | `uuid NULL` | membresía de la última activación |
| `activated_at` | `timestamptz NULL` | |
| `superseded_by` | `uuid NULL` | membresía de quien activó la que la reemplazó |
| `superseded_at` | `timestamptz NULL` | |
| `version` | `bigint NOT NULL` | token de concurrencia (`IsConcurrencyToken`) |

`CHECK`s:

- `CK_operating_profile_versions_status`: `status IN ('Saved','Active','Superseded')`.
- `CK_operating_profile_versions_number`: `number >= 1`.
- `CK_operating_profile_versions_stamps`:
  `(status = 'Saved' AND activated_at IS NULL AND activated_by IS NULL AND superseded_at IS NULL AND superseded_by IS NULL)
   OR (status = 'Active' AND activated_at IS NOT NULL AND activated_by IS NOT NULL AND superseded_at IS NULL AND superseded_by IS NULL)
   OR (status = 'Superseded' AND activated_at IS NOT NULL AND activated_by IS NOT NULL AND superseded_at IS NOT NULL AND superseded_by IS NOT NULL)`.
- `CK_operating_profile_versions_profile`: `jsonb_typeof(profile) = 'object'`.

Índices:

- `IX_operating_profile_versions_number`: único `(tenant_id, warehouse_id, number)`; también sirve la lista ordenada.
- `IX_operating_profile_versions_active`: único parcial `(tenant_id, warehouse_id) WHERE status = 'Active'`: a lo sumo una activa por
  bodega, garantizado por la base.

No hay tabla de cabecera: el número siguiente y el cambio de activa se serializan con el candado `operating-profile:{warehouseId:N}`
(§5.4), y los dos índices únicos son la red si alguien se lo salta.

#### Columnas nuevas en `wms.variant_profiles`

`is_fragile`, `is_bulky`, `special_handling`: `boolean NOT NULL DEFAULT false`. En EF, `.HasDefaultValue(false)` (precedente:
`outbound_orders.partial`). Expand puro: un pod viejo que inserta un perfil sin ellas recibe `false` de la base, y uno que lo actualiza
no las toca (EF sólo escribe las propiedades que conoce y cambió).

### 3.3 Domain (`src/Modules/Wms/Modules.Wms.Domain/Warehousing/`)

Archivos nuevos:

- `OperatingProfileStatus.cs`: `Saved`, `Active`, `Superseded` (se persisten por nombre; un valor nuevo va al final y al `CHECK`).
- `OperatingProfileSettings.cs`: el perfil, inmutable, tal como se guarda. Records sellados:

  ```csharp
  public sealed record OperatingProfileSettings(
      OperatingProfileOverrides Overrides,
      IReadOnlyList<string> CutoffTimes,          // "HH:mm", sin repetir, ascendentes
      int CutoffMarginMin,
      int MaxGroupWaitMin,
      IReadOnlyList<string> PickFromLocationTypes, // nombres de LocationKind, sin Virtual, en el orden del enum
      string Allocation,                           // clave del catálogo (Fefo | Fifo)
      IReadOnlyList<Guid> EquipmentIds,            // sin repetir, en el orden recibido
      SortingSettings? Sorting,
      IReadOnlyList<OperatorQualification> Operators,
      IReadOnlyList<string> Rules,                 // claves, sin repetir, en el orden del catálogo
      string SplitPolicy,
      IReadOnlyList<string> Goals);                // las 7 claves, en el orden recibido (es el dato)

  public sealed record OperatingProfileOverrides(
      decimal? OrdersPerDay, decimal? LinesPerOrder, decimal? UnitsPerLine, decimal? UrgentPercent, ProductClassCounts? ProductsByClass);
  public sealed record ProductClassCounts(int A, int B, int C);
  public sealed record SortingSettings(
      Guid? ZoneLocationId, int Positions, int SimultaneousGroups, int MaxOrdersPerGroup, string IdMethod,
      IReadOnlyList<string> Checks, int Readers, int Staff, int UnitsPerHour);
  public sealed record OperatorQualification(
      Guid MemberId, bool Picks, Guid? ShiftId, IReadOnlyList<Guid> ZoneLocationIds, IReadOnlyList<Guid> EquipmentTypeIds);
  ```

- `OperatingProfileCatalog.cs`: las **claves** de cada catálogo (los textos viven en Application, §3.4), con el orden canónico:
  `Goals` (7), `Rules` (con su grupo), `RuleGroups`, `IdMethods`, `Checks`, `SplitPolicies`, `Allocations`. Valores en §6.
  `PickLocationKinds` = `LocationKind` sin `Virtual`.
- `OperatingProfileVersion.cs`: la entidad.
  - Propiedades de §3.2 (`Profile` es `OperatingProfileSettings`).
  - `static Save(Guid id, Guid tenantId, Guid warehouseId, int number, OperatingProfileSettings profile, Guid by, DateTimeOffset now)` →
    `Saved`, `Version = 1`. Invariantes (lanzan `ArgumentException`; el handler ya las frenó antes con su 422, así que llegar acá es un
    defecto): `number >= 1`; `Goals` es una permutación de `OperatingProfileCatalog.Goals`; `CutoffTimes` sin repetir.
  - `Activate(Guid by, DateTimeOffset now)`: desde `Saved` o `Superseded` → `Active`, fija `ActivatedBy/At`, limpia `SupersededBy/At`,
    `Version++`. Desde `Active` → `InvalidOperationException` (el handler responde antes sin escribir, §5.5).
  - `Supersede(Guid by, DateTimeOffset now)`: sólo desde `Active` → `Superseded`, fija `SupersededBy/At`, `Version++`. Desde otro estado
    → `InvalidOperationException`.
  - **No hay método que cambie `Profile`**: es lo que hace cumplir «una versión guardada no se edita».

Cambios:

- `VariantLogisticsProfile.cs`: `IsFragile`, `IsBulky`, `SpecialHandling` (`bool`). `ProfileChanges` suma un parámetro **final y
  opcional** `ProductHandling? Handling = null` (record nuevo `ProductHandling(bool? IsFragile, bool? IsBulky, bool? SpecialHandling)`
  en `ProfileChanges.cs`); `Apply` toma cada `bool?` no nulo y deja el valor actual con `null` (al crear, `null` = `false`). Opcional
  para que `CreateDefault`, la carga inicial y las pruebas existentes no cambien.
- `WmsErrorCodes.cs`:

  ```csharp
  public const string OperatingProfileInvalid = "wms.operating_profile.invalid";                 // 422 + errors
  public const string OperatingProfileCutoffDuplicated = "wms.operating_profile.cutoff_duplicated"; // 422 + errors
  public const string OperatingProfileGoalsIncomplete = "wms.operating_profile.goals_incomplete";   // 422 + errors
  public const string OperatingProfileVersionNotFound = "wms.operating_profile.version_not_found";  // 404
  ```

- `WmsDomainException.cs`: implementa `IHasFieldErrors` con un constructor `(string code, string message,
  IReadOnlyDictionary<string, string[]> fieldErrors)`, igual que `CatalogDomainException`. Los constructores existentes dejan el mapa
  vacío, así que ningún 422 de hoy cambia de forma.

### 3.4 Application (`src/Modules/Wms/Modules.Wms.Application/Warehousing/`)

**Permisos** (`WmsPermissions.cs`):

```csharp
/// <summary>Ver el perfil operativo de una bodega y lo que QEP calcula de su historial (Warehouse Intelligence, D3).</summary>
public const string IntelligenceRead = "wms.intelligence.read";

/// <summary>Guardar y activar versiones del perfil operativo (Warehouse Intelligence, D3). Activar no crea ni cambia tareas.</summary>
public const string IntelligenceManage = "wms.intelligence.manage";
```

**Puertos** (`WmsPorts.cs`, junto a `IEquipmentRepository`):

```csharp
public interface IOperatingProfileRepository
{
    void Add(OperatingProfileVersion version);
    Task<IReadOnlyList<OperatingProfileVersion>> ListAsync(Guid tenantId, Guid warehouseId, CancellationToken ct);   // sin rastreo, number desc
    Task<OperatingProfileVersion?> FindAsync(Guid tenantId, Guid warehouseId, int number, CancellationToken ct);    // rastreado
    Task<OperatingProfileVersion?> FindActiveAsync(Guid tenantId, Guid warehouseId, CancellationToken ct);          // rastreado
    Task<int> MaxNumberAsync(Guid tenantId, Guid warehouseId, CancellationToken ct);                                 // 0 sin versiones
}

public sealed record OperatingProfileFactsSample(
    int Orders, DateTimeOffset? FirstReleasedAt, int Lines, decimal Units, int UrgentOrders,
    IReadOnlyList<int> LinesPerVariant);   // una cifra por variante con líneas, en cualquier orden

public interface IOperatingProfileFactsReader
{
    Task<OperatingProfileFactsSample> ReadAsync(Guid tenantId, Guid warehouseId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
}
```

`IWmsMemberDirectory` (`Tasks/IWmsMemberDirectory.cs`) suma:

```csharp
/// <summary>De los ids pedidos, las membresías activas del tenant. Para validar a quién nombra un perfil operativo.</summary>
Task<IReadOnlySet<Guid>> FindActiveAsync(Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken ct);
```

`WmsAuditActions`: `Resources.OperatingProfile = "wms.operating_profile"`, acciones `OperatingProfileSaved = "wms.operating_profile.saved"` y
`OperatingProfileActivated = "wms.operating_profile.activated"`.

`WmsNotFound.OperatingProfileVersion(int number)` → `ResourceNotFoundException(OperatingProfileVersionNotFound, …)` (404).

**DTOs** (archivo nuevo `OperatingProfileDtos.cs`). El motivo BFF va escrito en cada DTO (regla del repo):

```csharp
/// La lectura entera del asistente: la activa con su perfil (para precargar el paso 1 al 8), la lista de versiones del paso 10 y los
/// catálogos con sus textos, para que la pantalla no escriba ni un texto de regla, objetivo o modalidad. La responden también guardar y
/// activar: la lista se repinta sin otra llamada.
public sealed record OperatingProfileDto(
    OperatingProfileActiveDto? Active, IReadOnlyList<OperatingProfileVersionDto> Versions, OperatingProfileCatalogsDto Catalogs);

/// Una fila de la lista del paso 10, de la más nueva a la más vieja. Los nombres los resuelve el servidor (la pantalla no ve membresías).
/// SupersededAt/SupersededByName dicen quién y cuándo la reemplazó (criterio 2); ActivatedByName, quién la activó.
public sealed record OperatingProfileVersionDto(
    int Number, string Status, string? CreatedByName, DateTimeOffset CreatedAt,
    DateTimeOffset? ActivatedAt, string? ActivatedByName, DateTimeOffset? SupersededAt, string? SupersededByName);

public sealed record OperatingProfileActiveDto(
    int Number, string Status, string? CreatedByName, DateTimeOffset CreatedAt,
    DateTimeOffset? ActivatedAt, string? ActivatedByName, OperatingProfileSettingsDto Profile);

/// Misma forma que el cuerpo: la pantalla precarga el borrador con lo que lee y lo devuelve tal cual. Las listas vuelven siempre (vacías,
/// nunca null) y en el orden que se guardó (cortes ascendentes, objetivos en el orden elegido).
public sealed record OperatingProfileSettingsDto(...);   // espejo de OperatingProfileSettings, con DTOs anidados

public sealed record CatalogItemDto(string Key, string Text);
public sealed record RuleCatalogItemDto(string Key, string Text, string Group);
public sealed record OperatingProfileCatalogsDto(
    IReadOnlyList<RuleCatalogItemDto> Rules, IReadOnlyList<CatalogItemDto> RuleGroups, IReadOnlyList<CatalogItemDto> Goals,
    IReadOnlyList<CatalogItemDto> PickingModes, IReadOnlyList<CatalogItemDto> IdMethods, IReadOnlyList<CatalogItemDto> Checks,
    IReadOnlyList<CatalogItemDto> SplitPolicies, IReadOnlyList<CatalogItemDto> Allocations, IReadOnlyList<CatalogItemDto> FactSources);

/// Lo que QEP calcula del historial. Cada dato trae su fuente y el tamaño de la muestra porque el paso 2 los muestra junto al valor y
/// deja corregirlo; con muestra 0 el valor es null (no 0: cero pedidos al día no es lo mismo que «no sé»).
public sealed record OperatingProfileFactsDto(
    int WindowDays, DateTimeOffset From, DateTimeOffset To,
    FactDto<decimal?> OrdersPerDay, FactDto<decimal?> LinesPerOrder, FactDto<decimal?> UnitsPerLine,
    FactDto<decimal?> UrgentPercent, FactDto<ProductClassCountsDto?> ProductsByClass);
public sealed record FactDto<T>(T Value, string Source, int SampleSize);
public sealed record ProductClassCountsDto(int A, int B, int C);

public sealed record SaveOperatingProfileRequest(OperatingProfileSettingsRequest? Profile, bool Activate) : IIdempotentRequest;
public sealed record OperatingProfileSettingsRequest(...);   // mismos campos que el DTO, todos nulables para que el validador nombre el que falta
```

`OperatingProfileCatalogTexts.cs`: arma `OperatingProfileCatalogsDto` desde `OperatingProfileCatalog` con los textos de §6 (un
diccionario clave → texto; `EveryCatalogKeyHasAText` lo vigila).

**Casos de uso** (un archivo por caso):

| Archivo | Comando o consulta | Permiso | Pasos |
| --- | --- | --- | --- |
| `GetOperatingProfile.cs` | `GetOperatingProfileQuery(TenantId, WarehouseId)` → `OperatingProfileDto` | `IntelligenceRead` | autoriza → `ExistsAsync` (403) → `ListAsync` → nombres (`FindNamesAsync`, una llamada con todos los ids) → `OperatingProfileComposer` |
| `GetOperatingProfileFacts.cs` | `GetOperatingProfileFactsQuery(TenantId, WarehouseId)` → `OperatingProfileFactsDto` | `IntelligenceRead` | autoriza → `ExistsAsync` (403) → `from = now − 90 d`, `to = now` → `IOperatingProfileFactsReader.ReadAsync` → `OperatingProfileFactsCalculator` (puro, §7) |
| `SaveOperatingProfileVersion.cs` | `SaveOperatingProfileVersionCommand(TenantId, WarehouseId, Profile, Activate)` → `OperatingProfileDto` | `IntelligenceManage` | §5.4 |
| `ActivateOperatingProfileVersion.cs` | `ActivateOperatingProfileVersionCommand(TenantId, WarehouseId, Number)` → `OperatingProfileDto` | `IntelligenceManage` | §5.5 |

Piezas compartidas:

- `OperatingProfileValidator.cs`: `AbstractValidator<SaveOperatingProfileVersionCommand>` con **rutas camelCase escritas a mano**
  (`context.AddFailure("profile.cutoffTimes[1]", …)`, precedente `ReplaceWarehouseShiftsValidator`), mensajes en español con tuteo. Sólo
  la forma de §5.2; no mira la base. **No** se llama con `ValidateAndThrowAsync` (daría `validation.failed`): el handler llama
  `ValidateAsync` y, si falla, lanza `WmsDomainException(OperatingProfileInvalid, …, errores agrupados por ruta)`.
- `OperatingProfileChecks.cs` (puro): `CutoffDuplicates(...)` y `GoalsProblem(...)`, §5.2 pasos 2 y 3.
- `OperatingProfileReferences.cs`: comprueba los ids contra la base (§5.3) y devuelve el mapa de errores.
- `OperatingProfileComposer.cs`: versiones + nombres + catálogos → `OperatingProfileDto`.
- `OperatingProfileFactsCalculator.cs` (puro): §7.
- `OperatingProfileMapper.cs`: request → `OperatingProfileSettings` (normaliza: recorta, ordena cortes, quita repetidos donde §5.2 lo
  permite) y `OperatingProfileSettings` → DTO.

**Perfil de variante** (`WmsDtos.cs`, `UpdateVariantProfile.cs`, `VariantProfileDtoMapper.cs`):

- `UpdateVariantProfileRequest` suma al final `bool? IsFragile = null, bool? IsBulky = null, bool? SpecialHandling = null`.
- `UpdateVariantProfileCommand` los copia; el handler los pasa como `ProductHandling` y audita en `changedFields` sólo los que cambiaron
  (`isFragile`, `isBulky`, `specialHandling` con `"true"`/`"false"`), y al crear, los tres.
- `VariantProfileDto` suma `bool IsFragile, bool IsBulky, bool SpecialHandling` (el default sin fila: `false`). Lo heredan
  `GET /variant-profiles`, `GET /variant-profiles/list` y la respuesta del `PUT`.

### 3.5 Infrastructure (`src/Modules/Wms/Modules.Wms.Infrastructure/`)

- `Persistence/OperatingProfileModel.cs` (nuevo, patrón `EquipmentModel`): mapeo de la tabla de §3.2 y constantes de nombres
  (`NumberIndex`, `ActiveIndex`, `WarehouseForeignKey`). `Profile` con `HasConversion` a `jsonb` por `System.Text.Json`
  (`JsonSerializerDefaults.Web`, sin `WriteIndented`) y un `ValueComparer` por igualdad del JSON serializado (el valor nunca cambia,
  pero EF exige un comparador para un tipo de referencia convertido). Leer tolera propiedades desconocidas (un pod más nuevo puede
  haber escrito más campos).
- `Persistence/WmsDbContext.cs`: `DbSet<OperatingProfileVersion> OperatingProfileVersions`, `OperatingProfileModel.Configure(modelBuilder)`,
  y en `ConfigureVariantProfile` las tres columnas con `.HasDefaultValue(false)`.
- `Persistence/OperatingProfileRepository.cs` (nuevo): todo por `tenantId` **y** `warehouseId`.
- `Persistence/OperatingProfileFactsReader.cs` (nuevo): el SQL de §7 con `Database.SqlQuery`, tablas del propio esquema `wms` (no es SQL
  entre módulos), columnas por nombre (renombrarlas compila y rompe: la prueba de integración de §9 lo amarra).
- `Persistence/WmsUnitOfWork.cs`, en `PersistAsync`, antes de los `catch` genéricos:
  `UniqueViolation.Is(e, OperatingProfileModel.NumberIndex)` o `(…ActiveIndex)` → `RequestConcurrencyException` (412
  `concurrency.conflict`). Con el candado tomado no ocurre; si ocurre, alguien escribió sin él (precedente: `PK_settings` → 412).
- `Persistence/WmsUserReferenceProbe.cs`: suma
  `OR EXISTS (SELECT 1 FROM wms.operating_profile_versions WHERE created_by = ANY({membershipIds}) OR activated_by = ANY({membershipIds}) OR superseded_by = ANY({membershipIds}))`
  y el resumen nombra las tres columnas. Los `memberId` **dentro** del `jsonb` no se retienen (§12, M-14).
- `WmsInfrastructureExtensions.cs`: registra `IOperatingProfileRepository` e `IOperatingProfileFactsReader` (scoped).
- Migración `AddOperatingProfile` (§8).

### 3.6 Api (`src/Modules/Wms/Modules.Wms.Api/`)

`OperatingProfileEndpoints.cs` (nuevo), mapeado en `WmsEndpoints.cs` después de `EquipmentEndpoints`:

| Ruta | Política | Filtro | Respuesta |
| --- | --- | --- | --- |
| `GET /warehouses/{warehouseId:guid}/operating-profile` | `wms.intelligence.read` | — | 200 `OperatingProfileDto` |
| `GET /warehouses/{warehouseId:guid}/operating-profile/facts` | `wms.intelligence.read` | — | 200 `OperatingProfileFactsDto` |
| `POST /warehouses/{warehouseId:guid}/operating-profile/versions` | `wms.intelligence.manage` | `RequireIdempotencyKey()` | 201 `OperatingProfileDto`, `Location: /api/v1/tenants/{t}/wms/warehouses/{w}/operating-profile`; repetir con la misma clave y cuerpo, 200 con la respuesta guardada |
| `POST /warehouses/{warehouseId:guid}/operating-profile/versions/{number:int}/activate` | `wms.intelligence.manage` | — | 200 `OperatingProfileDto` |

`.Produces`/`.ProducesProblem` con 403, 404, 409, 412, 422 y 428 donde apliquen. `PUT /variant-profiles/{variantId}` no cambia de ruta.

### 3.7 Bootstrapper

`src/Bootstrapper/QepServiceCollectionExtensions.cs`:

- Los cuatro handlers, uno por uno, con el comentario «Spec 2026-12-07 (perfil operativo)».
- Dos `PermissionDefinition` en la categoría «Bodegas», `RequiredModules: [ModuleKeys.Wms]`:
  - `wms.intelligence.read`, «Ver el perfil operativo de las bodegas», «Permite ver cómo está configurada la operación de cada bodega y
    las cifras que QEP calcula de su historial.», riesgo `low`, `Shape = new("wms.intelligence", "Inteligencia de bodega", "read")`.
  - `wms.intelligence.manage`, «Configurar el perfil operativo de las bodegas», «Permite guardar y activar versiones del perfil
    operativo de cada bodega.», riesgo `medium`, `Shape = new("wms.intelligence", "Inteligencia de bodega", "manage")`.
- Los dos en la lista de `admin` (después de `ProductivityRead`).
- Las dos políticas en `AddAuthorization`, junto a la de `ProductivityRead` (sin ellas el síntoma es 500, no 403).
- **Ninguna plantilla de rol** los lleva (§12, M-12).

`src/Bootstrapper/WmsMemberDirectory.cs`: implementa `FindActiveAsync` (una consulta a `tenancy.memberships` por `tenant_id`, ids y
`State == Active`; vacío sin consultar si no hay ids).

## 4. Estados y transiciones de una versión

```
               POST versions (activate=false)
                        │
                        ▼
                     Saved ──── activate ────┐
                                             ▼
   POST versions (activate=true) ───────► Active ──── otra se activa ───► Superseded
                                             ▲                                 │
                                             └──────────── activate ───────────┘
```

| Desde | Acción | Hasta | Efecto en la que estaba activa |
| --- | --- | --- | --- |
| (nada) | guardar sin activar | `Saved` | ninguno (criterio 1) |
| (nada) | guardar y activar | `Active` (`activatedAt = createdAt`) | pasa a `Superseded` con `supersededBy/At` (criterio 2) |
| `Saved` | activar | `Active` | pasa a `Superseded` |
| `Superseded` | activar (volver a una anterior) | `Active`; se limpian `supersededBy/At` y se pisan `activatedBy/At` | pasa a `Superseded` |
| `Active` | activar | sin cambio: 200 con la lectura, sin escribir ni auditar | — |

Nunca: `Saved` → `Superseded` (sólo se reemplaza lo que estuvo activo), cambiar el `profile` de una versión, borrar una versión.
Activar **no** crea, cambia ni cancela tareas, ni toca turnos, reglas de salida ni la estrategia de asignación (contrato): ningún
handler de esta rebanada llama al ledger, a `OutboundAllocator` ni a repositorios de tareas.

## 5. Reglas

### 5.1 Autorización y bodega (todas las rutas)

1. `RequireAuthorization(permiso)` en la ruta y `WmsAuthorization.EnsureAsync(executionContext, tenantId, permiso, warehouseId: …)` en
   el handler, antes de cualquier repositorio (doble capa).
2. `IWarehouseRepository.ExistsAsync(tenantId, new WarehouseId(warehouseId))`; `false` → `throw WmsAuthorization.Denied()` (403, nunca
   404). `SaveOperatingProfileVersion` usa `GetAsync` (necesita el árbol para las zonas, §5.3) con la misma respuesta.
3. Las escrituras resuelven la membresía de quien llama con `WmsCaller.RequireAsync` (sin membresía activa → 403).

### 5.2 Forma del perfil (`OperatingProfileValidator` → 422 `wms.operating_profile.invalid` con `errors`)

Rutas relativas al cuerpo, camelCase. Un campo ausente llega `null` aunque el record lo declare no nulo: el validador lo nombra.

| Ruta | Regla |
| --- | --- |
| `profile` | obligatorio |
| `profile.overrides` | opcional (`null` = sin correcciones; se guarda como objeto con los cinco en `null`) |
| `profile.overrides.ordersPerDay` | `null` o `0`–`1 000 000`, hasta 2 decimales |
| `profile.overrides.linesPerOrder` | `null` o `0`–`10 000`, hasta 2 decimales |
| `profile.overrides.unitsPerLine` | `null` o `0`–`1 000 000`, hasta 2 decimales |
| `profile.overrides.urgentPercent` | `null` o `0`–`100`, hasta 1 decimal |
| `profile.overrides.productsByClass.{a,b,c}` | si el objeto viene: cada uno `0`–`1 000 000` |
| `profile.cutoffTimes` | lista (vacía vale: sin cortes), hasta 24 |
| `profile.cutoffTimes[i]` | `HH:mm` en minutos enteros (`ShiftClock.TryParse`). Hora local de la bodega (§12, M-6) |
| `profile.cutoffMarginMin` | `0`–`240` |
| `profile.maxGroupWaitMin` | `0`–`240` |
| `profile.pickFromLocationTypes` | al menos 1; cada uno nombre exacto de `LocationKind` sin `Virtual`; repetidos se aceptan y se guardan una vez, en el orden del enum |
| `profile.pickFromLocationTypes[i]` | clave fuera de la lista |
| `profile.allocation` | clave de `Allocations` |
| `profile.equipmentIds` | lista (vacía vale), hasta 500; `Guid.Empty` → error en `profile.equipmentIds[i]`; repetidos → error en el segundo |
| `profile.sorting` | opcional (`null` = la bodega no clasifica: sólo picking por pedido) |
| `profile.sorting.zoneLocationId` | opcional |
| `profile.sorting.positions` | `1`–`500` |
| `profile.sorting.simultaneousGroups` | `1`–`50` |
| `profile.sorting.maxOrdersPerGroup` | `1`–`100` |
| `profile.sorting.idMethod` | clave de `IdMethods` |
| `profile.sorting.checks` | claves de `Checks`, sin repetir (repetida → error en su índice) |
| `profile.sorting.readers` | `0`–`100` |
| `profile.sorting.staff` | `0`–`100` |
| `profile.sorting.unitsPerHour` | `1`–`100 000` |
| `profile.operators` | lista (vacía vale), hasta 500 |
| `profile.operators[i].memberId` | no vacío; repetido en la lista → error en el segundo |
| `profile.operators[i].shiftId` | opcional |
| `profile.operators[i].zoneLocationIds` | hasta 100, sin vacíos ni repetidos (error en `…zoneLocationIds[j]`) |
| `profile.operators[i].equipmentTypeIds` | hasta 50, sin vacíos ni repetidos (error en `…equipmentTypeIds[j]`) |
| `profile.rules` | claves de `Rules`, sin repetir (lista vacía vale); se guardan en el orden del catálogo |
| `profile.splitPolicy` | clave de `SplitPolicies` |

Los topes superiores evitan un `jsonb` desmedido; no hay columnas numéricas que desbordar.

Si la forma pasa, en este orden:

2. **Cortes repetidos** → 422 `wms.operating_profile.cutoff_duplicated`, `errors` con la ruta de cada repetido a partir del segundo
   (`profile.cutoffTimes[3]`). Igualdad por minuto (`"7:00"` no entra: `HH:mm` exige dos dígitos).
3. **Objetivos** → 422 `wms.operating_profile.goals_incomplete` si `profile.goals` es `null` o no es exactamente una permutación de las 7
   claves (falta una, sobra una, una desconocida o una repetida). `errors`: `{ "profile.goals": ["Ordena los 7 objetivos: …"] }`.
4. **Referencias** (§5.3).

Las tres primeras son puras (sin base) y corren antes de abrir la transacción.

### 5.3 Referencias (→ 422 `wms.operating_profile.invalid` con la ruta exacta)

Se juntan todas las fallas y se lanza una sola excepción. Una consulta por conjunto, nunca una por id:

| Ruta | Válido si | Mensaje |
| --- | --- | --- |
| `profile.equipmentIds[i]` | es un equipo de **esta** bodega (`IEquipmentRepository.ListAsync`), en cualquier estado | «El equipo ya no existe en esta bodega.» |
| `profile.sorting.zoneLocationId` | es una ubicación de esta bodega, `Kind == Zone`, no virtual | «Elige una zona de esta bodega.» |
| `profile.operators[i].memberId` | membresía **activa** del tenant (`IWmsMemberDirectory.FindActiveAsync`) | «La persona ya no está activa en la empresa.» |
| `profile.operators[i].shiftId` | es un turno del horario de esta bodega (`IWarehouseShiftScheduleRepository.FindAsync`) | «El turno no es de esta bodega.» |
| `profile.operators[i].zoneLocationIds[j]` | zona de esta bodega, como `sorting.zoneLocationId` | «Elige una zona de esta bodega.» |
| `profile.operators[i].equipmentTypeIds[j]` | tipo de equipo del tenant (`IEquipmentTypeRepository.ListAsync`) | «El tipo de equipo ya no existe.» |

La comprobación corre **antes** del candado: no lee nada que el candado proteja, y así una petición inválida no espera a otra.

### 5.4 Guardar (`SaveOperatingProfileVersionHandler`)

1. §5.1 (`IntelligenceManage`) y la membresía de quien llama.
2. §5.2 y §5.3.
3. `await using var tx = await unitOfWork.BeginTransactionAsync(ct);` y `LockAsync($"operating-profile:{warehouseId:N}")`.
4. `number = MaxNumberAsync + 1`; `OperatingProfileVersion.Save(...)`; `repository.Add`.
5. Si `activate`: `FindActiveAsync` → `Supersede(member, now)` si hay; la nueva `Activate(member, now)` (mismo `now`: `activatedAt =
   createdAt`). Antes de agregar la nueva activa, `FlushAsync` del `Supersede` (el índice parcial `IX_operating_profile_versions_active`
   no le dice a EF en qué orden escribir; mismo motivo que `ReleaseNames` en turnos).
6. Auditoría (§10): `saved` y, si activa, `activated`.
7. `FlushAsync`, se compone la lectura entera con `ListAsync` (sin rastreo, ve lo enviado), `receipts.Record(dto)`, `SaveChangesAsync`
   (confirma la transacción). Devuelve el DTO.

### 5.5 Activar (`ActivateOperatingProfileVersionHandler`)

1. §5.1 y la membresía.
2. Transacción y el mismo candado.
3. `FindAsync(number)`; `null` → 404 `wms.operating_profile.version_not_found` (un número de otra bodega del mismo tenant también: la
   búsqueda es por bodega). Un `number <= 0` también es 404.
4. Si ya está `Active`: se compone la lectura y se responde 200 **sin escribir ni auditar** (repetir es inocuo; por eso la ruta no
   necesita `Idempotency-Key`, §11).
5. Si no: `FindActiveAsync` → `Supersede`; `FlushAsync`; `version.Activate(member, now)`; auditoría `activated`; `SaveChangesAsync`;
   lectura entera.

### 5.6 Concurrencia

- Las dos escrituras de una bodega se serializan por el candado `operating-profile:{warehouseId:N}`: dos guardados a la vez reciben
  números consecutivos distintos y dos activaciones a la vez terminan con una sola activa (gana la última).
- `version` es token de concurrencia: un `UPDATE` que no lo respete (fuera del candado) sale 412 `concurrency.conflict` por
  `DbUpdateConcurrencyException`, que `WmsUnitOfWork` ya traduce. Los índices únicos, también 412 (§3.5).
- El cuerpo **no** lleva `version`: guardar sólo agrega (nunca pisa lo de otro) y activar es absoluto (el contrato no la trae).

## 6. Catálogos (claves y textos)

Reemplazado por `2026-12-07-wms-catalogos-perfil-operativo-design.md` §2.4 (tarjeta Y1tbITwQ).

**Decisión menor (M-1):** el contrato pide las listas con «su clave y su texto» pero no fija valores ni textos, y la maqueta no se pudo
leer (está en `qep-frontend` de otro PC). Estos son los valores del spec; si la maqueta muestra otros, la tarjeta de frontend se bloquea
con la pregunta y se cambian **acá** (es una constante y un diccionario: sin migración, porque las claves viven en el `jsonb` y una clave
retirada sólo deja de ofrecerse).

Las claves viajan por nombre (PascalCase, como los enums del repo); los textos en español con tuteo.

**`goals` (7, orden por defecto):**

| Clave | Texto |
| --- | --- |
| `MeetCutoffs` | Cumplir los horarios de corte |
| `UrgentFirst` | Despachar primero los pedidos urgentes |
| `PickAccuracy` | Evitar errores de picking |
| `ShortenTravel` | Recorrer menos distancia |
| `CompleteOrders` | Despachar pedidos completos |
| `BalanceWorkload` | Repartir la carga entre los operarios |
| `UseEquipmentCapacity` | Aprovechar la capacidad de los equipos |

**`ruleGroups` y `rules`** («lo que nunca debe pasar, por grupos»):

| Grupo | Texto del grupo | Clave | Texto |
| --- | --- | --- | --- |
| `Products` | Productos | `NoFragileUnderHeavy` | Un producto frágil nunca va debajo de uno pesado |
| `Products` | | `NoFragileWithBulky` | Los frágiles nunca van en el mismo contenedor que los voluminosos |
| `Products` | | `SpecialHandlingByQualifiedStaff` | Los productos de manejo especial sólo los recoge personal habilitado |
| `Equipment` | Equipos | `RespectEquipmentCapacity` | Nunca superar el peso ni el volumen máximo del equipo |
| `Equipment` | | `RespectEquipmentRestrictions` | Respetar las restricciones de cada equipo |
| `Staff` | Personal | `OperatorsOnlyInTheirZones` | Un operario sólo recoge en sus zonas habilitadas |
| `Staff` | | `OperatorsOnlyWithTheirEquipment` | Un operario sólo usa los tipos de equipo en que está habilitado |
| `Orders` | Pedidos | `UrgentNeverWaitsForGroup` | Un pedido urgente nunca espera a que se complete un grupo |
| `Orders` | | `NoGroupPastCutoff` | Ningún grupo se cierra después del horario de corte |

**`splitPolicies`** («qué pedidos no se dividen»): `SplitAny` «Cualquier pedido se puede dividir», `KeepUrgentWhole` «Los pedidos urgentes
no se dividen», `KeepAllWhole` «Ningún pedido se divide».

**`idMethods`** (cómo se identifica la posición de cada pedido al clasificar): `PrintedLabel` «Etiqueta impresa», `ContainerBarcode`
«Código de barras del contenedor», `PositionColor` «Color de la posición», `PutToLight` «Luz en la posición».

**`checks`** (validaciones antes de empaque): `ScanEachUnit` «Escanear cada unidad», `CountUnits` «Contar las unidades», `WeighOrder`
«Pesar el pedido», `PhotoOfOrder` «Tomar una foto del pedido», `SupervisorReview` «Revisión del supervisor».

**`pickingModes`** (las «modalidades» del contrato; mismos valores que `PickingMode` de la rebanada 3): `SingleOrder` «Un pedido a la
vez», `BatchSortAfter` «Varios pedidos, clasificar después», `BatchSortOnCart` «Varios pedidos, clasificar en el carro».

**`allocations`**: `Fefo` «Primero lo que vence primero (FEFO)», `Fifo` «Primero lo que entró primero (FIFO)». Se guarda en el perfil;
**no** cambia `PickAllocationStrategy` (contrato: «la estrategia de asignación de salidas no cambia»), que sigue con FEFO para las
variantes que vigilan vencimiento y FIFO para el resto.

**`factSources`** (la `source` de cada dato de `facts`): `OutboundOrders` «Pedidos de salida liberados a esta bodega en los últimos 90
días», `PickTasks` «Tareas de picking marcadas urgentes en los últimos 90 días».

`pickFromLocationTypes` **no** tiene catálogo: son nombres de `LocationKind`, cuyo diccionario ya tiene el frontend (regla BFF: «los enums
viajan con su nombre porque el diccionario lo tiene el frontend»).

## 7. Cálculo de `facts`

Ventana: `from = now − 90 días`, `to = now` (UTC, deslizante; §12, M-7). Universo: los pedidos de salida de la bodega **liberados** en la
ventana y **no cancelados**; sus líneas no canceladas. Es el historial que el WMS tiene; un pedido que nunca se liberó a la bodega no
pasó por ella.

`OperatingProfileFactsReader.ReadAsync` (dos consultas, en Infrastructure):

```sql
-- 1. Agregados
WITH o AS (
    SELECT id, released_at
    FROM wms.outbound_orders
    WHERE tenant_id = @tenant AND warehouse_id = @warehouse
      AND status <> 'Cancelled' AND released_at >= @from AND released_at < @to),
l AS (
    SELECT ol.outbound_order_id, ol.variant_id, ol.quantity_requested
    FROM wms.outbound_order_lines ol JOIN o ON o.id = ol.outbound_order_id
    WHERE ol.line_status <> 'Cancelled')
SELECT
    (SELECT count(*) FROM o)                                   AS "Orders",
    (SELECT min(released_at) FROM o)                           AS "FirstReleasedAt",
    (SELECT count(*) FROM l)                                   AS "Lines",
    (SELECT coalesce(sum(quantity_requested), 0) FROM l)       AS "Units",
    (SELECT count(*) FROM o WHERE EXISTS (
         SELECT 1 FROM wms.tasks t
         WHERE t.tenant_id = @tenant AND t.source_type = 'OutboundOrder' AND t.source_id = o.id
           AND t.type = 'Pick' AND t.urgent))                  AS "UrgentOrders";

-- 2. Líneas por variante (para la clasificación)
SELECT count(*) AS "Value"
FROM wms.outbound_order_lines ol JOIN wms.outbound_orders o ON o.id = ol.outbound_order_id
WHERE o.tenant_id = @tenant AND o.warehouse_id = @warehouse AND o.status <> 'Cancelled'
  AND o.released_at >= @from AND o.released_at < @to AND ol.line_status <> 'Cancelled'
GROUP BY ol.variant_id;
```

Índices que sirven: `IX_outbound_orders_warehouse_status` (tenant, bodega; `released_at` se filtra encima), la FK de líneas
`IX_outbound_order_lines_order_line` (empieza por `outbound_order_id`) e `IX_tasks_source`. **Sin índice nuevo** (§12, M-8).

`OperatingProfileFactsCalculator` (puro, unitario):

| Dato | `value` | `source` | `sampleSize` |
| --- | --- | --- | --- |
| `ordersPerDay` | `Orders / días`, con `días = clamp(ceil((to − FirstReleasedAt) / 1 día), 1, 90)`; 2 decimales | `OutboundOrders` | `Orders` |
| `linesPerOrder` | `Lines / Orders`; 2 decimales | `OutboundOrders` | `Orders` |
| `unitsPerLine` | `Units / Lines`; 2 decimales (cantidades en la unidad base de cada variante) | `OutboundOrders` | `Lines` |
| `urgentPercent` | `100 × UrgentOrders / Orders`; 1 decimal | `PickTasks` | `Orders` |
| `productsByClass` | `{ a, b, c }`: clasificación ABC por número de líneas (§ abajo) | `OutboundOrders` | variantes con líneas |

Con `sampleSize = 0` el `value` es `null` (criterio 4: no es error, y `0` mentiría). Redondeo `MidpointRounding.AwayFromZero`.

**ABC (M-9):** variantes ordenadas por líneas de mayor a menor; con `acumulado` = la participación de las anteriores en el total de
líneas, una variante es `A` si `acumulado < 80 %`, `B` si `acumulado < 95 %` y `C` en otro caso. Así la primera siempre es `A` y un
empate en el borde no depende del orden de la base (el cálculo sólo usa las cifras, no el id).

## 8. Migración `AddOperatingProfile` (aditiva)

```powershell
dotnet ef migrations add AddOperatingProfile --project src/Modules/Wms/Modules.Wms.Infrastructure --context WmsDbContext -o Persistence/Migrations
```

Va después de `20261207034939_AddPickingEquipment`. Si antes del merge `develop` recibe otra migración de Wms (la rebanada 2,
`Lblpbjie`, puede traer una), no se fusiona el snapshot a mano: se borra ésta, se trae `develop` y se genera encima
(`WmsDbContextMappingTests.TheModelHasNoChangesPendingAMigration` lo vigila).

`Up` (sólo crea):

- `CREATE TABLE wms.operating_profile_versions` con columnas, `CHECK`s e índices de §3.2 (EF los emite, incluido el filtro del índice
  parcial).
- A mano: `migrationBuilder.AddForeignKey("FK_operating_profile_versions_warehouse", …, principalTable: "warehouses", onDelete:
  ReferentialAction.Restrict)`.
- `ALTER TABLE wms.variant_profiles ADD COLUMN is_fragile boolean NOT NULL DEFAULT false` (y `is_bulky`, `special_handling`). En
  PostgreSQL 11+ un `ADD COLUMN … DEFAULT` constante no reescribe la tabla.

`Down`: borra la FK, la tabla y las tres columnas (sólo corre en un rollback manual).

**Revisión del `Up` (regla dura):** no borra, no trunca, no quita columnas, no acorta ni convierte tipos y no pisa valores guardados: sólo
`CREATE TABLE`, `CREATE INDEX`, `ADD CONSTRAINT` sobre la tabla nueva y tres `ADD COLUMN` con default `false` (los perfiles existentes
quedan en `false`, que es lo que el contrato fija por defecto). Sin `INSERT` ni `UPDATE`. Expand puro: los pods viejos no leen la tabla
nueva ni las columnas. Se despliega sin corte. El resultado se le informa al owner antes del merge.

## 9. Pruebas (TDD: RED primero, con evidencia literal)

Filtros del implementador:
`dotnet test tests/Modules/Wms/Modules.Wms.UnitTests --filter "FullyQualifiedName~OperatingProfile|FullyQualifiedName~VariantLogisticsProfile"` y
`dotnet test tests/Modules/Wms/Modules.Wms.IntegrationTests --filter "FullyQualifiedName~OperatingProfile|FullyQualifiedName~VariantProfile"`.

### 9.1 Unitarias (`tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/`)

`OperatingProfileVersionTests.cs`
- `SaveStartsSavedAtVersionOneWithoutActivationStamps`
- `ActivatingASavedVersionStampsWhoAndWhen`
- `SupersedingStampsWhoAndWhenAndOnlyAnActiveVersionCanBeSuperseded`
- `ReactivatingASupersededVersionClearsItsSupersededStamps`
- `ActivatingAnActiveVersionThrows`
- `SaveRejectsGoalsThatAreNotAPermutationAndRepeatedCutoffs`
- `TheProfileHasNoSetter` (reflexión: ninguna propiedad pública escribible ni método que reciba `OperatingProfileSettings` salvo `Save`)

`OperatingProfileCatalogTests.cs`
- `ThereAreExactlySevenGoalsWithUniqueKeys`
- `EveryRuleBelongsToAKnownGroup`
- `EveryCatalogKeyHasAText` (contra `OperatingProfileCatalogTexts`)
- `PickLocationKindsAreEveryLocationKindButVirtual`

`OperatingProfileValidatorTests.cs`
- `AValidProfilePasses`
- `AMissingProfileIsAnErrorOnProfile`
- `ACutoffOutsideHhMmIsAnErrorWithItsIndex` (clave `profile.cutoffTimes[1]`)
- `MarginAndWaitOutsideZeroToTwoHundredFortyAreFieldErrors`
- `AnEmptyOrUnknownPickLocationTypeIsAFieldError` (incluye `Virtual`)
- `AnUnknownAllocationSplitPolicyIdMethodCheckOrRuleIsAFieldError`
- `ARepeatedEquipmentIdOperatorOrZoneIsAnErrorOnTheSecond`
- `SortingRangesAreFieldErrorsAndANullSortingIsValid`
- `OverridesOutOfRangeOrWithTooManyDecimalsAreFieldErrors`

`OperatingProfileChecksTests.cs`
- `RepeatedCutoffsAreReportedFromTheSecondOccurrence`
- `GoalsMissingExtraUnknownOrRepeatedAreIncomplete`
- `TheSevenGoalsInAnyOrderAreComplete`

`OperatingProfileMapperTests.cs`
- `CutoffsAreSortedAndListsKeepTheirAgreedOrder` (cortes ascendentes, tipos de ubicación y reglas en el orden canónico, objetivos y
  equipos en el recibido)
- `ANullOverridesBecomesAllNull`

`OperatingProfileFactsCalculatorTests.cs`
- `AnEmptySampleGivesNullValuesWithSampleZero` (criterio 4)
- `OrdersPerDayDividesByTheDaysSinceTheFirstOrderCappedAtNinety`
- `AnOrderReleasedAMinuteAgoCountsAsOneDay`
- `LinesUnitsAndUrgentPercentAreRoundedAwayFromZero`
- `AbcPutsTheFirstVariantInAAndSplitsAtEightyAndNinetyFive`
- `AbcDoesNotDependOnTheOrderOfTheInput`

`VariantLogisticsProfileTests.cs` (se amplía)
- `HandlingFlagsStartFalse`
- `ANullHandlingKeepsTheCurrentFlags`
- `HandlingFlagsChangeOneByOne`

`tests/Modules/Wms/Modules.Wms.UnitTests/WmsDomainExceptionTests.cs` (nuevo o el existente que cubra el código)
- `FieldErrorsAreEmptyUnlessGiven`

### 9.2 Integración (`tests/Modules/Wms/Modules.Wms.IntegrationTests/`)

`OperatingProfileApiTests.cs`
- `AWarehouseWithoutVersionsReadsNullActiveEmptyVersionsAndTheCatalogs`
- `SavingWithoutActivatingAddsASavedVersionAndKeepsActiveAsItWas` (criterio 1, con una activa previa)
- `SavingAndActivatingSupersedesThePreviousWithWhoAndWhen` (criterio 2: `supersededAt`, `supersededByName`)
- `ActivatingASavedVersionSupersedesTheActiveOne`
- `ReactivatingASupersededVersionMakesItActiveAgain`
- `ActivatingTheActiveVersionIs200AndWritesNothing` (sin auditoría nueva, `version` igual)
- `AnUnknownNumberIs404VersionNotFoundAndANumberOfAnotherWarehouseToo`
- `ASavedVersionNeverChanges` (guardar otra vez con cambios: la versión 1 conserva su `profile` byte a byte; no hay ruta de edición:
  `PUT …/versions/1` es 405)
- `VersionsComeNewestFirstWithResolvedNames`
- `TheActiveVersionReturnsItsProfileAsSaved`
- `AnInvalidFieldIs422InvalidWithItsPath` (código `wms.operating_profile.invalid`, `errors["profile.sorting.positions"]`)
- `RepeatedCutoffsAre422CutoffDuplicatedWithTheirPaths`
- `MissingOrExtraGoalsAre422GoalsIncomplete`
- `EquipmentOfAnotherWarehouseOrDeletedIsRejectedByItsField` (criterio 5: `profile.equipmentIds[0]`)
- `ARemovedOrUnknownMemberIsRejectedByItsField` (criterio 5: `profile.operators[0].memberId`; una membresía `Removed` y un id inventado)
- `AShiftOfAnotherWarehouseIsRejectedByItsField`
- `AZoneThatIsNotAZoneOrOfAnotherWarehouseIsRejectedByItsField`
- `AnEquipmentTypeOfAnotherTenantIsRejectedByItsField`
- `SavingWithoutIdempotencyKeyIs428`
- `RepeatingTheSameKeyAndBodyReturnsTheStored200AndAddsNoVersion`
- `TheSameKeyWithAnotherBodyIs409Reused`
- `TwoSavesAtOnceGetConsecutiveNumbers`
- `TwoActivationsAtOnceLeaveExactlyOneActive`
- `EverySaveAndActivationLeavesAnAuditEntry` (criterio 6, con `CountAuditEntriesAsync`: guardar y activar a la vez deja dos)
- `ActivatingCreatesOrChangesNoTask` (cuenta `wms.tasks` antes y después)
- `AReaderCannotWriteAndWithoutReadNothingIsReadable` (sin `wms.intelligence.read` → 403; con read y sin manage → 403 al guardar)
- `AnotherTenantsRouteOrWarehouseIs403`
- `WithWmsOffItIs403ModuleNotEnabled`

`OperatingProfileFactsApiTests.cs` (siembra con `OutboundTestSupport` y `FakeOrderReader`)
- `AWarehouseWithoutHistoryAnswersNullsWithSampleZero` (criterio 4)
- `FactsComeFromTheReleasedNotCancelledOrdersOfTheWarehouse`
- `CancelledOrdersAndLinesOlderOrdersAndOtherWarehousesDoNotCount`
- `AnOrderWhosePickIsUrgentCountsAsUrgent`
- `ProductsAreClassifiedAbcByLines`
- `TheReaderReadsTheMigratedSchema` (amarra los nombres de columna del SQL)

`VariantProfileApiTests.cs` (se amplía)
- `HandlingFlagsDefaultFalseAndRoundTrip`
- `APutWithoutTheFlagsKeepsThem` (cliente viejo)
- `ChangingAFlagIsAudited`

`OperatingProfileMigrationTests.cs`
- `TheUpOnlyAddsAndExistingVariantProfilesReadFalse` (perfiles sembrados antes quedan con los tres en `false`; existen la tabla, los
  `CHECK`, `IX_operating_profile_versions_active` y `FK_operating_profile_versions_warehouse`)

`WmsMemberDirectoryAdapterTests` (junto a las pruebas del adaptador que ya existan; si no hay archivo, nuevo en el mismo proyecto)
- `FindActiveReturnsOnlyActiveMembershipsOfTheTenant`

`WmsUserReferenceProbe` (en el archivo de pruebas de la sonda que ya exista)
- `AVersionCreatedActivatedOrSupersededByTheUserRetainsIt`

### 9.3 Arquitectura

- `CompositionRootTests` (**prueba de `tests/ArchitectureTests/` modificada**: `test-feature.ps1` avisará «Requiere autorización del
  owner»; se registra en el cierre, §11): la cuenta pasa de 143 a 145 con su línea de comentario, las dos formas en la lista de
  `Shape`, y los dos permisos quedan en el grupo «sólo `admin`» (no se tocan las plantillas).
- `WmsLayerTests` sin cambios (no hay área nueva; Application no ve EF ni Npgsql; el SQL vive en Infrastructure).
- `MultiReplicaInventory` no aplica (no hay hosted service ni singleton con estado).

## 10. Auditoría

Atómica con el cambio (`IWmsAuditRecorder.Record`, antes de `SaveChangesAsync`), actor `executionContext.SubjectId`, `WmsActorType.Human`,
recurso `wms.operating_profile`, `resourceId` = id de la versión:

| Acción | Cuándo | `changedFields` |
| --- | --- | --- |
| `wms.operating_profile.saved` | cada guardado | `warehouseId`, `number`, `activate` (`"true"`/`"false"`) |
| `wms.operating_profile.activated` | guardar con `activate` y cada activación efectiva | `warehouseId`, `number`, `previousActiveNumber` (o `null`) |

El perfil no va en la auditoría: ya está guardado, inmutable, en la fila. Activar la que ya está activa no audita (no cambió nada).

## 11. Desviaciones del contrato aprobado

Ninguna cambia una ruta, un permiso ni un código aprobado. Lo que se agrega:

| # | Qué | Dónde | Motivo |
| --- | --- | --- | --- |
| DV-1 | `versions[]` suma `activatedByName`, `supersededAt`, `supersededByName` | `OperatingProfileDtos.cs`, `OperatingProfileComposer.cs` | El criterio 2 pide «con quién y cuándo»; los cinco campos del contrato no lo dicen. Aditivos y nulables. |
| DV-2 | `active` es la versión con su `profile` (campos de la fila + `activatedByName` + `profile`) | `OperatingProfileDtos.cs` | El contrato sólo dice «la versión activa»; sin el perfil el asistente no puede precargar los pasos. |
| DV-3 | `catalogs` suma `ruleGroups`, `splitPolicies`, `allocations`, `factSources`; las «modalidades» son `pickingModes`; cada regla lleva `group` | `OperatingProfileCatalogTexts.cs` | El paso 7 agrupa las reglas y el paso 3 ofrece FIFO/FEFO; sin estos textos la pantalla tendría que escribirlos (lo prohíbe la tarjeta de frontend). |
| DV-4 | `facts` suma `windowDays`, `from` y `to`; `productsByClass.value` es `{ a, b, c }`; `source` es una clave de `factSources` | `OperatingProfileDtos.cs` | La pantalla muestra el período del cálculo; la clase ABC es un reparto, no un número. |
| DV-5 | Errores fuera del contrato: 403 `authorization.denied` (tenant, permiso, bodega ajena o inexistente) y `tenancy.module_not_enabled`; 428 `wms.idempotency_key_required`; 409 `wms.idempotency_key_reused`; 412 `concurrency.conflict` (escritura fuera del candado) | `WmsAuthorization`, `IdempotencyKeyFilter`, `WmsUnitOfWork` | Son los que ya da toda ruta de WMS con esas piezas; el contrato no los lista. |
| DV-6 | `cutoff_duplicated` y `goals_incomplete` también llevan el mapa `errors` | `SaveOperatingProfileVersion.cs` | El contrato sólo se lo pide a `invalid`, pero el 422 que el formulario sabe leer es el que trae `errors`, y el asistente lleva al paso del campo. |
| DV-7 | `version_not_found` es 404 aunque el contrato lo liste entre los «Errores (422)» | `WmsNotFound` | El mismo contrato lo marca «(404)»; se sigue la marca. |
| DV-8 | `POST …/versions` responde **201** (repetido con la misma clave, 200); `activate` responde **200** con la lectura entera y **sin** `Idempotency-Key` | `OperatingProfileEndpoints.cs` | El contrato no fija los status ni qué responde activar. Activar es idempotente por estado (repetirlo no escribe), así que no necesita clave. |
| DV-9 | En `PUT /variant-profiles/{id}` los tres campos son `bool?` en el cuerpo: `null` (o ausente) conserva el valor guardado; al crear, `false`. En la respuesta son `bool` | `WmsDtos.cs`, `UpdateVariantProfile.cs` | `UpdateVariantProfileRequest` es posicional: con `bool` a secas, una consola que no los manda los pondría en `false` en cada edición (el mismo riesgo que `wms.md` documenta para la zona horaria y el país). |
| DV-10 | Puerto: `IWmsMemberDirectory.FindActiveAsync` y su implementación en `src/Bootstrapper/WmsMemberDirectory.cs` | `Tasks/IWmsMemberDirectory.cs` | El criterio 5 necesita saber qué membresías siguen activas; ninguna consulta actual lo da sin pedir un permiso. No es referencia nueva entre módulos (el adaptador ya existe). |
| DV-11 | `CompositionRootTests` cambia (cuenta, formas, grupo de sólo `admin`) | `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` | Un permiso nuevo lo exige. `test-feature.ps1` lo marcará «Requiere autorización del owner»: por la regla del 2026-12-06 se registra, no bloquea. |

**Lo que apareció al implementar (el código manda sobre el spec):**

- Con `wms` apagado las rutas responden **403 sin cuerpo**: la máscara de entitlements quita el permiso y la política frena antes del
  handler, así que `tenancy.module_not_enabled` (DV-5 y la prueba de §9.2) no llega al cliente. Es lo mismo que hace toda ruta de WMS
  (`WithTheModuleOffTheWarehousesAre403`); la prueba quedó como `WithWmsOffItIs403`.
- `PUT`, `PATCH` y `DELETE …/versions/{number}` no tienen ruta: responden 404 o 405 (§9.2 decía 405, `ASavedVersionNeverChanges`).
- `OperatingProfileComposer` y `OperatingProfileReferences` son clases con dependencias, registradas en `WmsInfrastructureExtensions`
  como los demás compositores (§3.5 sólo nombraba el repositorio y el lector).

**Lo que el contrato no cubre y queda sin hacer (no se inventa):** no hay ruta para leer el `profile` de una versión que no es la activa.
Una versión `Saved` sólo se ve en la lista; para mirarla o retomarla hay que activarla (o rehacerla desde el borrador local). Si el
asistente lo necesita, es un `GET …/versions/{number}` que pide la decisión del owner (contrato nuevo).

## 12. Decisiones menores (lo que el contrato dejó abierto, resuelto con lo que el código ya usa)

| # | Tema | Decisión | Precedente |
| --- | --- | --- | --- |
| M-1 | Valores y textos de los catálogos | Los de §6 | — (maqueta no disponible) |
| M-2 | Almacenamiento | Una tabla de versiones con el perfil en `jsonb` + `schema_version`; sin FK a lo que nombra | §3.2; `incidents.raw_payload`, `operation_receipts.response_json` |
| M-3 | Número | Entero por bodega desde 1, bajo el candado `operating-profile:{id:N}` | `shift-schedule:{id:N}` |
| M-4 | Una activa por bodega | Índice único parcial `WHERE status = 'Active'` | `IX_operator_shifts_open`, `IX_tasks_open_pick` |
| M-5 | Rutas de `errors` | camelCase relativas al cuerpo (`profile.operators[0].memberId`) | `ReplaceWarehouseShiftsValidator` (`shifts[0].name`) |
| M-6 | Zona de los cortes | Hora local de la bodega (la del horario de turnos o la del tenant), sólo guardada: nada la convierte en esta rebanada | turnos: horas locales, zona en el horario |
| M-7 | Ventana de `facts` | 90 días deslizantes en UTC hasta ahora; no días calendario locales | — |
| M-8 | Índices para `facts` | Ninguno nuevo; si con volumen real hace falta, `(tenant_id, warehouse_id, released_at)` en una migración aparte | regla de `location-full` en `wms.md` |
| M-9 | «Productos por clase» | ABC por número de líneas en la ventana (80 / 95 %). La alternativa leída (contar productos frágiles, voluminosos y de manejo especial) no es «historial»: esos datos los marca la persona en el paso 3 | «clasificación ABC» en la lista de lo que no existe hoy de la necesidad |
| M-10 | «Urgente» | Un pedido cuyo `Pick` tiene `urgent = true` (la marca del supervisor en la tarea; el pedido no guarda urgencia) | `TaskPriority`, `ChangePriority` |
| M-11 | Pedidos que cuentan | Liberados a la bodega en la ventana y no cancelados; líneas no canceladas; unidades en la unidad base de cada variante | T5 |
| M-12 | Plantillas de rol | Los dos permisos sólo en `admin`; ninguna plantilla los lleva (el administrador los marca en la consola de roles) | `wms.inventory_event.manage` |
| M-13 | Riesgo de los permisos | `read` bajo (configuración de la bodega, sin datos de personas fuera de nombres que ya ve quien la configura); `manage` medio | `wms.task.manage` medio |
| M-14 | Retención de usuarios | `created_by`, `activated_by`, `superseded_by` en `WmsUserReferenceProbe`; los `memberId` dentro del `jsonb` no retienen (quien lea el perfil ignora una membresía que ya no existe) | `wms.md`, sonda |
| M-15 | Equipo `Retired` o en mantenimiento | Se acepta: «inexistente» es «borrado o de otra bodega» | rebanada 3 (el estado cambia en cualquier momento) |
| M-16 | Membresía suspendida | Se rechaza: sólo cuentan las activas | `CanPerformAsync` |
| M-17 | `sorting` y `overrides` | Nulables: `sorting = null` es «no clasifica»; `overrides = null`, sin correcciones | D4 (picking agrupado sólo configurado) |
| M-18 | Orden de las listas guardadas | Cortes ascendentes; tipos de ubicación y reglas en el orden canónico; objetivos, equipos y operarios en el orden recibido | «una colección que se edita vuelve entera y en orden» (CLAUDE.md) |
| M-19 | Volver a una versión anterior | Se permite activar una `Superseded`; se limpian sus marcas de reemplazo | — |
| M-20 | Lista de versiones | Todas, de la más nueva a la más vieja, sin paginar (se esperan pocas por bodega) | — |
| M-21 | `PUT /variant-profiles` en lote | No se agrega: el paso 3 marca producto por producto con la ruta existente | contrato («ya existe, cambia») |

## 13. Plan para el implementador (3 bloques)

Un implementador por bloque, un commit por tarea, una revisión por bloque. El implementador no corre el gate ni la suite completa
(§ Verificación del `CLAUDE.md`); corre sólo los filtros de §9.

### Bloque 1: dominio, catálogos y validación (sin base)

1. **Estados y entidad.** RED de `OperatingProfileVersionTests`; luego `OperatingProfileStatus.cs`, `OperatingProfileSettings.cs`,
   `OperatingProfileVersion.cs`. Archivos: `Modules.Wms.Domain/Warehousing/`.
2. **Catálogos.** RED de `OperatingProfileCatalogTests`; `OperatingProfileCatalog.cs` (Domain) y `OperatingProfileCatalogTexts.cs`
   (Application/Warehousing).
3. **Códigos y excepción con campos.** `WmsErrorCodes.cs` (cuatro códigos), `WmsDomainException.cs` (`IHasFieldErrors`),
   `WmsNotFound.OperatingProfileVersion`, prueba `FieldErrorsAreEmptyUnlessGiven`.
4. **DTOs y mapeo.** `OperatingProfileDtos.cs` y `OperatingProfileMapper.cs` con RED de `OperatingProfileMapperTests`.
5. **Validación.** RED de `OperatingProfileValidatorTests` y `OperatingProfileChecksTests`; `OperatingProfileValidator.cs` y
   `OperatingProfileChecks.cs`.
6. **Cálculo de `facts`.** RED de `OperatingProfileFactsCalculatorTests`; `OperatingProfileFactsCalculator.cs`.

Commit sugerido por tarea, p. ej. `feat(wms): operating profile version and its states`.

### Bloque 2: persistencia, migración y perfil de variante

1. **Columnas de variante en el dominio.** RED de los tres casos de `VariantLogisticsProfileTests`; `VariantLogisticsProfile.cs`,
   `ProfileChanges.cs` (`ProductHandling`).
2. **Mapeo y repositorio.** `OperatingProfileModel.cs`, `WmsDbContext.cs` (`DbSet`, `Configure`, tres columnas en `ConfigureVariantProfile`),
   `OperatingProfileRepository.cs`, puertos en `WmsPorts.cs`, registro en `WmsInfrastructureExtensions.cs`, traducción de los dos índices
   en `WmsUnitOfWork.cs`.
3. **Lector de `facts`.** `IOperatingProfileFactsReader` (puerto) y `OperatingProfileFactsReader.cs` con el SQL de §7.
4. **Migración.** `AddOperatingProfile` con la FK a mano; RED → GREEN de `OperatingProfileMigrationTests`; revisar el `Up` contra §8.
5. **Sonda de usuarios.** `WmsUserReferenceProbe.cs` y su prueba.
6. **Membresías activas.** `IWmsMemberDirectory.FindActiveAsync`, `src/Bootstrapper/WmsMemberDirectory.cs` y
   `FindActiveReturnsOnlyActiveMembershipsOfTheTenant`. Revisar que ningún otro implementador de `IWmsMemberDirectory` (dobles en
   pruebas) quede sin compilar.

### Bloque 3: casos de uso, rutas, permisos y cierre

1. **Permisos.** `WmsPermissions.cs` (dos constantes), `QepServiceCollectionExtensions.cs` (definiciones, `admin`, políticas) y
   `CompositionRootTests.cs` (RED: la cuenta en 143 falla → GREEN en 145).
2. **Lecturas.** `OperatingProfileComposer.cs`, `GetOperatingProfile.cs`, `GetOperatingProfileFacts.cs`, `OperatingProfileEndpoints.cs`
   (las dos `GET`), `WmsEndpoints.cs`, handlers en `QepServiceCollectionExtensions.cs`; RED → GREEN de las pruebas de lectura de
   `OperatingProfileApiTests` y de `OperatingProfileFactsApiTests`.
3. **Guardar.** `OperatingProfileReferences.cs`, `SaveOperatingProfileVersion.cs`, ruta `POST …/versions` con `RequireIdempotencyKey()`;
   RED → GREEN de guardar, errores, referencias, idempotencia, auditoría y concurrencia de guardado.
4. **Activar.** `ActivateOperatingProfileVersion.cs` y su ruta; RED → GREEN de activar, `version_not_found`, reactivar, activaciones a la
   vez y `ActivatingCreatesOrChangesNoTask`.
5. **Perfil de variante por la API.** `WmsDtos.cs` (request y DTO), `UpdateVariantProfile.cs`, `VariantProfileDtoMapper.cs`; RED → GREEN
   de los tres casos de `VariantProfileApiTests`.
6. **Cierre.** Regla nueva en `.claude/rules/wms.md` (perfil inmutable sin FK a lo que nombra y validado al guardar; candado
   `operating-profile:{id:N}` y `FlushAsync` del `Supersede` antes de la nueva activa; la FK a mano fuera del snapshot; los `bool?` de
   `UpdateVariantProfileRequest`; el SQL de `facts` lee columnas por nombre), `dotnet build src/Api` sin pipe, `git diff --cached` sin
   mojibake en las tildes de los textos de §6, y el resultado de la revisión del `Up` para el comentario de cierre.

`docs/estado.md` y su registro los toca quien mergea, en `develop`. Al cerrar, el comentario de la tarjeta nombra DV-1 a DV-11 y crea la
tarjeta `[frontend]` con el contrato verificado en el código (ya existe `nnkDCVPo`: se le comenta).

## 14. Al desplegar

- Sin corte (migración aditiva).
- Los dos permisos nuevos sólo llegan a `admin`: en cada tenant, quien administre roles los marca a quien configure la bodega.
- Nada que encender: el perfil no cambia la operación hasta que las rebanadas 6 y 7 lo lean.

## 15. Tamaño

Unos 45 archivos: 6 de Domain (4 nuevos), 14 de Application (11 nuevos), 8 de Infrastructure (4 nuevos, migración y Designer
incluidos), 2 de Api, 2 de Bootstrapper, 12 de pruebas (8 nuevos) y la regla de `wms.md`.
