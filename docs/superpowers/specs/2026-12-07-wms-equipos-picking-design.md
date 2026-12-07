# WMS: equipos de picking y tipos de equipo (Warehouse Studio, rebanada 3)

- **Tarjeta:** <https://trello.com/c/ofmacSOE> (`[backend]`, rebanada 3 de 8)
- **Necesidad:** https://trello.com/c/hBOTq8Oo
- **Prototipo:** https://claude.ai/artifact/BSN4bBjiApWK7RPz9cRRMT, mesa «Asistente de configuración», paso 4; y mesa «Warehouse Studio»,
  modo Editor › «Agregar» › catálogo.
- **Rama:** `feature/wms-equipos-picking`, desde `develop` `5bcb57fa9` (ya trae la rebanada 1, merge `aa7cb2f38`).
- **Habilita:** <https://trello.com/c/5B1HrS6m> (`[frontend]`, rebanada 3) y lo espera el perfil operativo <https://trello.com/c/B3MxGphC>.
- **Contrato:** aprobado por el owner el 2026-12-06. Este spec lo sigue sin desviarse; lo que el contrato no dice se resuelve en §8
  («Decisiones del spec») con lo que el código ya usa, y lo que no tiene precedente queda en §9 («Decisiones pendientes»).

## 1. Pedido (copia literal de la tarjeta)

> **Contrato aprobado por el owner (2026-12-06, https://trello.com/c/hBOTq8Oo)** (base `/api/v1/tenants/{tenantId}/wms`):
> - Tipos de equipo, catálogo del tenant (recomendación D2):
>   - `GET /equipment-types`, `wms.document.read`. propuesto. `items[]`: `{ id, name, isSeed, inUse, version }`.
>   - `POST /equipment-types`, `PUT /equipment-types/{id}`, `DELETE /equipment-types/{id}`, `wms.warehouse.manage`. propuestos. Cuerpo `{ name, version }`.
>   - Semillas al activar el módulo: Carro de picking, Estibador manual, Transpaleta eléctrica, Canastilla, Contenedor, Montacargas. Se pueden renombrar; `inUse` lo decide el backend.
> - Equipos de una bodega:
>   - `GET /warehouses/{warehouseId}/equipment`, `wms.document.read`. propuesto.
>   - `POST /warehouses/{warehouseId}/equipment`, `PUT …/equipment/{equipmentId}`, `DELETE …/equipment/{equipmentId}`, `wms.warehouse.manage`. propuestos.
>   - Campos: `{ id, code, name, typeId, typeName, quantity, maxWeightKg, maxVolumeL, lengthCm, widthCm, heightCm, compartments, restrictions, pickingModes, status, basePosition, version }`.
>   - `restrictions[]`: `NoRackAisles`, `RequiresCertifiedOperator`, `FloorLevelOnly`, `NoFragile`. `pickingModes[]`: `SingleOrder`, `BatchSortAfter`, `BatchSortOnCart`. `status`: `Active`, `Maintenance`, `Retired`.
>   - `basePosition: { x, z, rotationDeg } | null`: dónde se dibuja en el plano. Es un puesto base fijo, no un seguimiento en tiempo real.
> - Errores propuestos: 409 `wms.equipment_type.name_taken`; 422 `wms.equipment_type.in_use` (no se borra un tipo con equipos); 409 `wms.equipment.code_taken`; 422 `validation.failed` con mapa `errors` por campo. Versión vieja: el conflicto que ya usan las escrituras de WMS.
> - Lo que no cambia: tareas, operarios y turnos.

**Criterios de aceptación (copia literal):**

> - Un tenant nuevo con el módulo `wms` ve las semillas sin crear nada.
> - Borrar un tipo con equipos responde `wms.equipment_type.in_use`.
> - Dos equipos con el mismo código en una bodega: `wms.equipment.code_taken`; en bodegas distintas se permite.
> - Cada escritura deja auditoría.
> - Trae su prueba de capas (`ArchitectureTests`) si agrega carpeta nueva al módulo.

> **Fuera de esta rebanada:** asignar un equipo a una tarea, mantenimiento programado, ubicación en tiempo real.

## 2. Lo que hay hoy (verificado en `5bcb57fa9`)

| Pieza | Dónde | Qué dice para este cambio |
| --- | --- | --- |
| Equipos y tipos | — | No existe ninguna entidad, ruta, tabla ni permiso (`grep` de `Equipment` en `src/` vacío). |
| Permisos | `Modules.Wms.Application/WmsPermissions.cs` | `wms.document.read` (`DocumentRead`) y `wms.warehouse.manage` (`WarehouseManage`) ya existen. |
| Políticas | `src/Bootstrapper/QepServiceCollectionExtensions.cs:3719-3742` | Las dos ya tienen política (la «segunda mitad»). **No hay permiso nuevo.** |
| Autorización en el handler | `WmsSupport.cs`, `WmsAuthorization.EnsureAsync` | Tenant de la ruta ≠ activo o sin permiso → 403 `authorization.denied`; módulo apagado → 403 `tenancy.module_not_enabled`. |
| Bodega ajena o inexistente | `WmsWarehouseFilter.EnsureOwnedAsync` (403, precedente del plano) e `IWarehouseRepository.ExistsAsync` (consulta liviana, sin árbol) | 403 `authorization.denied`, nunca 404. |
| Auditoría atómica | `WmsPorts.cs:51`, `IWmsAuditRecorder` | La entrada viaja en el `WmsDbContext` y commitea con el cambio; `changedFields` es un objeto. Acciones y recursos en `WmsAuditActions`. |
| Concurrencia | `WmsSupport.cs:130`, `WmsVersions.Ensure` | `version` en el cuerpo (no `If-Match`); distinta → 412 `concurrency.conflict` (`RequestConcurrencyException`). `WmsUnitOfWork` traduce `DbUpdateConcurrencyException` al mismo 412. |
| Traducción de errores de base | `Modules.Wms.Infrastructure/Persistence/WmsUnitOfWork.cs:555-700`, `UniqueViolation`, `ForeignKeyViolation` | Por **nombre de índice o FK**, no por `SqlState` suelto. `ForeignKeyViolation.Is` acepta `23503` y `23001`. |
| 409 | `src/Api/ApiExceptionHandler.cs:173`, `ResourceConflictException` | Los `code_taken` de WMS de hoy son 422 (`WmsDomainException`); el contrato pide **409**, así que estos dos salen por `ResourceConflictException` (ya lo usa WMS: `TaskMemberBusyException`, `ReleaseOutboundOrder`). |
| Activación del módulo | `Inventory/WmsModuleActivation.cs` (`ITenantModulesActivated`, registrada en `WmsInfrastructureExtensions.cs:49`) | Tenancy la llama **después** de su commit; un fallo se registra y no sube. No corre para la semilla de desarrollo (`TenancySeeder`) ni para tenants que ya tenían `wms`. |
| Aprovisionamiento perezoso | `IWmsProvisioner` (`WmsPorts.cs:252`), `Persistence/WmsProvisioner.cs` | `INSERT … ON CONFLICT DO NOTHING` en SQL crudo para no arrastrar cambios rastreados; los listados lo llaman tras autorizar (P-8, «un GET que escribe»). |
| Semilla con marca por tenant | README § Multi-tenancy (`authorization.role_seeds`, `role_template_seeds`) | «Con marca no se vuelve a sembrar (ni duplica al apagar y prender, ni revive un rol borrado)». Es el precedente de §4.3. |
| Texto como arreglo | `WmsDbContext.cs:244-249`, `locations.storage_classes` | `text[]` con `PrimitiveCollection<List<string>>` sobre un campo privado. |
| Nombre único sin mayúsculas | `IX_warehouse_shifts_name` (`.claude/rules/wms.md`, turnos) | Índice único por `lower(name)` escrito a mano en la migración; el snapshot no lo conoce. |
| Código de bodega/ubicación | `Domain/Warehousing/LocationCodes.cs`, `Normalize` | `Trim` + mayúsculas, `[A-Z0-9._-]{1,32}`; único por `(warehouse_id, code)` (`IX_locations_warehouse_code`). |
| Pruebas de capas | `tests/ArchitectureTests/ArchitectureTests/WmsLayerTests.cs` | Áreas de dominio: `Inventory`, `Warehousing`, `Inbound`, `Internal`, `Control`, `Outbound`, `Tasks`, `Availability`. |

## 3. Diseño por capas

Todo vive en el área `Warehousing`, que ya existe en las cuatro capas: **no se agrega carpeta nueva** al módulo, así que
`WmsLayerTests` no cambia (criterio 5: no aplica; se deja anotado en el cierre). `Warehousing` sólo puede depender de `Inventory`, y estas
clases no dependen de nadie: la bodega va como `Guid`, igual que en `WarehouseLayout`.

### 3.1 Domain (`src/Modules/Wms/Modules.Wms.Domain/Warehousing/`)

Archivos nuevos:

- `EquipmentType.cs`: `Id` (`Guid`, v7), `TenantId`, `Name`, `IsSeed`, `Version`, `CreatedAt`, `UpdatedAt`.
  - `const int NameMaxLength = 80`.
  - `static Create(Guid id, Guid tenantId, string name, DateTimeOffset now)` → `IsSeed = false`, `Version = 1`.
  - `static CreateSeed(...)` → `IsSeed = true` (lo usan las pruebas; la siembra real es SQL, §4.3, con los mismos valores).
  - `Rename(string name, DateTimeOffset now)` → `Trim`, `Version++`, `UpdatedAt`. `IsSeed` no cambia al renombrar.
  - Nombre vacío o de más de 80 → `ArgumentException` (patrón de `Owner`: el validador lo frena antes, para que sea 422 y no 500).
- `Equipment.cs`: `Id` (`Guid`, v7), `TenantId`, `WarehouseId` (`Guid`), `TypeId` (`Guid`), `Code`, `Name`, `Quantity`, `MaxWeightKg?`,
  `MaxVolumeL?`, `LengthCm?`, `WidthCm?`, `HeightCm?`, `Compartments?`, `Restrictions` (`IReadOnlyList<EquipmentRestriction>`),
  `PickingModes` (`IReadOnlyList<PickingMode>`), `Status`, `BasePosition` (`EquipmentBasePosition?`), `Version`, `CreatedAt`, `UpdatedAt`.
  - `const int CodeMaxLength = 32`, `const int NameMaxLength = 80`.
  - `static Create(...)` y `Update(...)` reciben todos los campos editables (el `PUT` reemplaza la ficha entera). `Update` hace `Version++`.
  - El código se guarda con `Trim().ToUpperInvariant()` y el formato de `LocationCodes` (`[A-Z0-9._-]{1,32}`); fuera de formato →
    `ArgumentException` (el validador da el 422 con el campo; no se reutiliza `LocationCodes.Normalize` porque lanza un `WmsDomainException`
    con un código de bodega o ubicación, y el contrato no tiene uno para equipos).
  - Restricciones y modalidades: se guardan **sin repetir y en el orden del enum** (las casillas de la pantalla salen siempre igual).
    Por dentro son dos `List<string>` privadas (`_restrictions`, `_pickingModes`), mismo patrón que `Location._storageClasses`; la propiedad
    pública es la vista tipada.
  - `Quantity < 1`, medidas `<= 0`, `Compartments < 1` → `ArgumentOutOfRangeException` (el validador lo frena antes).
- `EquipmentRestriction.cs`: `NoRackAisles`, `RequiresCertifiedOperator`, `FloorLevelOnly`, `NoFragile`.
- `PickingMode.cs`: `SingleOrder`, `BatchSortAfter`, `BatchSortOnCart`.
- `EquipmentStatus.cs`: `Active`, `Maintenance`, `Retired`.
- `EquipmentBasePosition.cs`: `sealed record EquipmentBasePosition(decimal X, decimal Z, decimal RotationDeg)`; el constructor exige
  `X >= 0`, `Z >= 0` y `0 <= RotationDeg < 360`. Por dentro, `Equipment` guarda tres columnas nulables (todas o ninguna, §4.1).

`Modules.Wms.Domain/WmsErrorCodes.cs` suma:

```csharp
public const string EquipmentTypeNameTaken = "wms.equipment_type.name_taken"; // 409
public const string EquipmentTypeInUse = "wms.equipment_type.in_use";         // 422
public const string EquipmentCodeTaken = "wms.equipment.code_taken";          // 409
```

(Y los dos 404 de §9, DP-1, si se aceptan.)

### 3.2 Application (`src/Modules/Wms/Modules.Wms.Application/Warehousing/`)

**Puertos** (en `WmsPorts.cs`, junto a `IOwnerRepository`):

```csharp
public sealed record EquipmentTypeUsage(EquipmentType Type, bool InUse);

public interface IEquipmentTypeRepository
{
    void Add(EquipmentType type);
    void Remove(EquipmentType type);
    Task<EquipmentType?> FindAsync(Guid tenantId, Guid id, CancellationToken ct);                 // rastreado
    Task<IReadOnlyList<EquipmentTypeUsage>> ListAsync(Guid tenantId, CancellationToken ct);       // sin rastreo, con InUse
    Task<bool> IsInUseAsync(Guid tenantId, Guid id, CancellationToken ct);
}

public interface IEquipmentRepository
{
    void Add(Equipment equipment);
    void Remove(Equipment equipment);
    Task<Equipment?> FindAsync(Guid tenantId, Guid warehouseId, Guid id, CancellationToken ct);  // rastreado
    Task<IReadOnlyList<Equipment>> ListAsync(Guid tenantId, Guid warehouseId, CancellationToken ct); // sin rastreo
}

/// Los seis tipos de equipo de nacimiento, una sola vez por tenant (marca en wms.equipment_type_seeds).
public interface IEquipmentTypeSeeds
{
    Task EnsureAsync(Guid tenantId, CancellationToken ct);
}
```

Todo método recibe `tenantId`. `WmsAuditActions` suma `Resources.EquipmentType = "wms.equipment_type"`, `Resources.Equipment = "wms.equipment"`
y las acciones `wms.equipment_type.created|updated|deleted` y `wms.equipment.created|updated|deleted`. El resumen de `IWmsProvisioner`
(«la segunda y última es `TeamProductivityAudit`») se corrige para nombrar a `IEquipmentTypeSeeds` como otro caso de P-8.

**DTOs y requests** (archivo nuevo `Warehousing/EquipmentDtos.cs`). El motivo BFF va escrito en el DTO (regla del repo):

```csharp
public sealed record EquipmentTypeDto(Guid Id, string Name, bool IsSeed, bool InUse, long Version);
public sealed record EquipmentTypesDto(IReadOnlyList<EquipmentTypeDto> Items);
public sealed record CreateEquipmentTypeRequest(string Name);
public sealed record UpdateEquipmentTypeRequest(string Name, long Version);

public sealed record EquipmentBasePositionDto(decimal X, decimal Z, decimal RotationDeg);
public sealed record EquipmentDto(
    Guid Id, string Code, string Name, Guid TypeId, string TypeName, int Quantity,
    decimal? MaxWeightKg, decimal? MaxVolumeL, decimal? LengthCm, decimal? WidthCm, decimal? HeightCm, int? Compartments,
    IReadOnlyList<string> Restrictions, IReadOnlyList<string> PickingModes, string Status,
    EquipmentBasePositionDto? BasePosition, long Version);
public sealed record WarehouseEquipmentDto(IReadOnlyList<EquipmentDto> Items);
public sealed record CreateEquipmentRequest(/* los campos editables, sin Id, TypeName ni Version */);
public sealed record UpdateEquipmentRequest(/* los mismos + long Version */);
```

- `inUse` lo calcula el backend para que la pantalla no ofrezca «Eliminar» sin contar equipos (tarjeta de frontend).
- `typeName` viaja en cada equipo para que la lista no cruce con el catálogo.
- Los enums viajan por nombre; `restrictions` y `pickingModes` vuelven siempre como arreglo (vacío, nunca `null`).

**Casos de uso** (un archivo por caso, patrón `CreateOwner.cs` / `UpdateOwner.cs` / `DeleteLocation.cs`; comandos aplanados, S25, para que la
clave del mapa `errors` sea `Name` y no `Request.Name`):

| Archivo | Comando o consulta | Permiso | Pasos |
| --- | --- | --- | --- |
| `ListEquipmentTypes.cs` | `ListEquipmentTypesQuery(TenantId)` → `EquipmentTypesDto` | `DocumentRead` | autoriza → `seeds.EnsureAsync` → `ListAsync` |
| `CreateEquipmentType.cs` | `CreateEquipmentTypeCommand(TenantId, Name)` → `EquipmentTypeDto` | `WarehouseManage` | autoriza → siembra → valida → `Create` → audita → guarda (409 por índice) |
| `UpdateEquipmentType.cs` | `UpdateEquipmentTypeCommand(TenantId, Id, Name, Version)` | `WarehouseManage` | autoriza → siembra → valida → `FindAsync` (DP-1) → `WmsVersions.Ensure` → `Rename` → audita sólo lo que cambió → guarda → `IsInUseAsync` para el DTO |
| `DeleteEquipmentType.cs` | `DeleteEquipmentTypeCommand(TenantId, Id)` → `bool` | `WarehouseManage` | autoriza → siembra → `FindAsync` (DP-1) → `IsInUseAsync` → 422 `in_use` → `Remove` → audita → guarda (FK, §4.2) |
| `ListWarehouseEquipment.cs` | `ListWarehouseEquipmentQuery(TenantId, WarehouseId)` → `WarehouseEquipmentDto` | `DocumentRead` | autoriza → bodega (403) → `ListAsync` + nombres de tipo |
| `CreateEquipment.cs` | `CreateEquipmentCommand(TenantId, WarehouseId, …)` → `EquipmentDto` | `WarehouseManage` | autoriza → bodega (403) → valida → tipo del tenant (si no, 422 `TypeId`) → `Create` → audita → guarda (409 por índice) |
| `UpdateEquipment.cs` | `UpdateEquipmentCommand(TenantId, WarehouseId, EquipmentId, …, Version)` | `WarehouseManage` | autoriza → bodega (403) → valida → `FindAsync` (DP-1) → `WmsVersions.Ensure` → tipo del tenant → `Update` → audita sólo lo que cambió → guarda |
| `DeleteEquipment.cs` | `DeleteEquipmentCommand(TenantId, WarehouseId, EquipmentId)` → `bool` | `WarehouseManage` | autoriza → bodega (403) → `FindAsync` (DP-1) → `Remove` → audita → guarda |

- **Doble capa de tenant:** la ruta lleva `{tenantId:guid}` y `RequireAuthorization(permiso)`, y el handler llama
  `WmsAuthorization.EnsureAsync(executionContext, tenantId, permiso, warehouseId: …)` antes de tocar un repositorio.
- **Bodega:** `IWarehouseRepository.ExistsAsync(tenantId, new WarehouseId(id))`; `false` → `throw WmsAuthorization.Denied()` (403, misma
  semántica que `WmsWarehouseFilter.EnsureOwnedAsync`, pero sin cargar el árbol de ubicaciones).
- **Tipo de otro tenant:** la FK `type_id` no mira tenant (igual que `task_lines.lot_id`), así que el handler busca el tipo con
  `FindAsync(tenantId, typeId)` antes de guardar; si no está → `ValidationException([new ValidationFailure("TypeId", …)])`, que sale como
  422 `validation.failed` con `errors.TypeId` (patrón de `RecordReceiptCount.cs:212`).
- **Validadores** (FluentValidation, entran solos por `AddValidatorsFromAssemblyContaining`): `CreateEquipmentTypeValidator`,
  `UpdateEquipmentTypeValidator`, `CreateEquipmentValidator`, `UpdateEquipmentValidator`, con las reglas compartidas en
  `Warehousing/EquipmentRules.cs` (también `Snapshot`/`Diff` para auditar sólo lo que cambió, como `LocationRules`, y el mapeo a DTO). Los
  enums se validan con `LocationRules.MustBeAnEnumName<…>` (nombre exacto, sin `ignoreCase`). Rangos en §8.
- **Auditoría:** cada escritura llama `IWmsAuditRecorder.Record(tenantId, executionContext.SubjectId, WmsActorType.Human, acción, recurso, id,
  changedFields, now)` **antes** de `SaveChangesAsync`. `created`: todos los campos; `updated`: el id (y `warehouseId` en equipos) más sólo lo
  que cambió; `deleted`: id, código o nombre y `warehouseId`.

**Activación** (`Inventory/WmsModuleActivation.cs`): recibe `IEquipmentTypeSeeds` y, **después** del bloque de la principal, en un
`try/catch` propio, llama `EnsureAsync(tenantId)` con su propio `LoggerMessage` de `Error`. Un fallo de una semilla no deshace la otra; la
cancelación pedida por quien llama sigue subiendo. La reparación de un fallo (y de los tenants que no pasan por el gancho: la semilla de
desarrollo y los que ya tenían `wms`) es la primera llamada a cualquiera de las cuatro rutas de tipos (P-8).

### 3.3 Infrastructure (`src/Modules/Wms/Modules.Wms.Infrastructure/`)

- `Persistence/EquipmentModel.cs` (nuevo, patrón `WarehouseLayoutModel`): mapeo de las tres tablas de §4 y las constantes de nombres
  (`TypeNameIndex = "IX_equipment_types_name"`, `CodeIndex = "IX_equipment_warehouse_code"`, `TypeForeignKey = "FK_equipment_type"`,
  `WarehouseForeignKey = "FK_equipment_warehouse"`). `Version` con `HasColumnType("bigint").IsConcurrencyToken()`; enums como texto.
- `Persistence/WmsDbContext.cs`: `DbSet<EquipmentType> EquipmentTypes`, `DbSet<Equipment> Equipment` y `EquipmentModel.Configure(modelBuilder)`.
- `Persistence/EquipmentRepositories.cs` (nuevo): `EquipmentTypeRepository` e `EquipmentRepository`. `ListAsync` de tipos calcula `InUse`
  con un `Any` correlacionado (una sola consulta) y ordena por `lower(name)` y luego `id`; el de equipos filtra por tenant **y** bodega y
  ordena por `code` (ordinal: el código ya está en mayúsculas).
- `Persistence/EquipmentTypeSeeds.cs` (nuevo, §4.3).
- `Persistence/WmsUnitOfWork.cs`, en `PersistAsync`, antes de los `catch` genéricos:

  ```csharp
  catch (DbUpdateException e) when (UniqueViolation.Is(e, EquipmentModel.TypeNameIndex))
      → throw new ResourceConflictException(WmsErrorCodes.EquipmentTypeNameTaken, "…", e);   // 409
  catch (DbUpdateException e) when (UniqueViolation.Is(e, EquipmentModel.CodeIndex))
      → throw new ResourceConflictException(WmsErrorCodes.EquipmentCodeTaken, "…", e);       // 409
  catch (DbUpdateException e) when (ForeignKeyViolation.Is(e, EquipmentModel.TypeForeignKey))
      → 23001 (borrar el tipo con equipos, RESTRICT): WmsDomainException(EquipmentTypeInUse)  // 422
        23503 (guardar un equipo cuyo tipo se borró en paralelo): ValidationException TypeId   // 422 validation.failed
  ```

  No hay comprobación previa de nombre ni de código en el handler: el índice es la única autoridad (dos peticiones a la vez la pasarían).
- `WmsInfrastructureExtensions.cs`: registra los dos repositorios e `IEquipmentTypeSeeds` (scoped).

### 3.4 Api (`src/Modules/Wms/Modules.Wms.Api/`)

`EquipmentEndpoints.cs` (nuevo, patrón `OwnerEndpoints`/`LocationEndpoints`), mapeado en `WmsEndpoints.cs` después de `LayoutEndpoints`:

| Ruta | Política | Respuesta |
| --- | --- | --- |
| `GET /equipment-types` | `wms.document.read` | 200 `EquipmentTypesDto` |
| `POST /equipment-types` | `wms.warehouse.manage` | 201 `EquipmentTypeDto`, `Location: /api/v1/tenants/{t}/wms/equipment-types/{id}` |
| `PUT /equipment-types/{id:guid}` | `wms.warehouse.manage` | 200 `EquipmentTypeDto` |
| `DELETE /equipment-types/{id:guid}` | `wms.warehouse.manage` | 204 |
| `GET /warehouses/{warehouseId:guid}/equipment` | `wms.document.read` | 200 `WarehouseEquipmentDto` |
| `POST /warehouses/{warehouseId:guid}/equipment` | `wms.warehouse.manage` | 201 `EquipmentDto`, `Location: …/warehouses/{w}/equipment/{id}` |
| `PUT /warehouses/{warehouseId:guid}/equipment/{equipmentId:guid}` | `wms.warehouse.manage` | 200 `EquipmentDto` |
| `DELETE /warehouses/{warehouseId:guid}/equipment/{equipmentId:guid}` | `wms.warehouse.manage` | 204 |

`.Produces`/`.ProducesProblem` con 403, 404 (DP-1), 409, 412 y 422 donde apliquen.

### 3.5 Bootstrapper

`src/Bootstrapper/QepServiceCollectionExtensions.cs`: los ocho handlers uno por uno (no hay auto-registro), junto a los del plano (comentario
«Spec 2026-12-07 (equipos de picking)»). Ningún permiso ni política nueva, ningún adaptador nuevo.

### 3.6 Diccionario de errores de esta rebanada

| Status | Código | Cuándo |
| --- | --- | --- |
| 403 | `authorization.denied` | tenant de la ruta ajeno, permiso faltante, bodega ajena o inexistente |
| 403 | `tenancy.module_not_enabled` | `wms` apagado |
| 404 | DP-1 | tipo o equipo inexistente en el tenant, o equipo de otra bodega |
| 409 | `wms.equipment_type.name_taken` | nombre repetido en el tenant, sin distinguir mayúsculas |
| 409 | `wms.equipment.code_taken` | código repetido en la bodega |
| 412 | `concurrency.conflict` | `version` vieja (el conflicto que ya usan las escrituras de WMS) |
| 422 | `wms.equipment_type.in_use` | borrar un tipo con al menos un equipo |
| 422 | `validation.failed` + `errors` | cualquier campo inválido, `TypeId` inexistente o de otro tenant incluido |

## 4. Datos y migración

### 4.1 Migración `AddPickingEquipment` (aditiva)

Se genera con el factory de diseño:

```powershell
dotnet ef migrations add AddPickingEquipment --project src/Modules/Wms/Modules.Wms.Infrastructure --context WmsDbContext -o Persistence/Migrations
```

Va después de `20261206202356_AddWarehouseLayout`. **Orden de migración y snapshot:** si antes del merge `develop` recibe otra migración de
Wms (la rebanada 2, `Lblpbjie`, puede traer una), no se fusiona el snapshot a mano: se borra esta migración, se trae `develop` y se vuelve a
generar encima. `WmsDbContextMappingTests.TheModelHasNoChangesPendingAMigration` lo vigila.

`Up` (sólo crea):

- `wms.equipment_types`: `id uuid` PK, `tenant_id uuid`, `name varchar(80)`, `is_seed boolean NOT NULL DEFAULT false`, `version bigint`,
  `created_at`, `updated_at timestamptz`. Índice `IX_equipment_types_tenant (tenant_id)`.
- `wms.equipment_type_seeds`: `tenant_id uuid` PK, `seeded_at timestamptz`. La marca de §4.3.
- `wms.equipment`: `id uuid` PK, `tenant_id`, `warehouse_id`, `type_id uuid`, `code varchar(32)`, `name varchar(80)`, `quantity int`,
  `max_weight_kg numeric(12,3) NULL`, `max_volume_l numeric(12,3) NULL`, `length_cm`, `width_cm`, `height_cm numeric(9,2) NULL`,
  `compartments int NULL`, `restrictions text[] NOT NULL DEFAULT '{}'`, `picking_modes text[] NOT NULL DEFAULT '{}'`,
  `status varchar(16)`, `base_x_m numeric(9,3) NULL`, `base_z_m numeric(9,3) NULL`, `base_rotation_deg numeric(6,2) NULL`, `version bigint`,
  `created_at`, `updated_at`.
  - `CHECK`s: `CK_equipment_quantity` (`quantity >= 1`), `CK_equipment_capacity` (peso y volumen nulos o `> 0`), `CK_equipment_size`
    (cada medida nula o `> 0`), `CK_equipment_compartments` (nulo o `>= 1`), `CK_equipment_status` (`IN ('Active','Maintenance','Retired')`),
    `CK_equipment_restrictions` (`restrictions <@ ARRAY['NoRackAisles','RequiresCertifiedOperator','FloorLevelOnly','NoFragile']::text[]`),
    `CK_equipment_picking_modes` (`picking_modes <@ ARRAY['SingleOrder','BatchSortAfter','BatchSortOnCart']::text[]`),
    `CK_equipment_base_position` (las tres nulas, o las tres no nulas con `base_x_m >= 0`, `base_z_m >= 0` y
    `base_rotation_deg >= 0 AND base_rotation_deg < 360`).
  - Índices: `IX_equipment_warehouse_code` único `(warehouse_id, code)`; `IX_equipment_type (type_id)` (la FK y el `inUse`).
  - `FK_equipment_type` → `equipment_types(id)` `ON DELETE RESTRICT` (EF la declara: las dos claves son `Guid`).
- A mano (el snapshot no los conoce, igual que en el plano y en los turnos):
  - `migrationBuilder.AddForeignKey("FK_equipment_warehouse", …, principalTable: "warehouses", onDelete: Restrict)`: la clave de
    `Warehouse` es un `WarehouseId` y el dominio guarda `Guid`.
  - `migrationBuilder.Sql("CREATE UNIQUE INDEX \"IX_equipment_types_name\" ON wms.equipment_types (tenant_id, lower(name));")`.

`Down`: borra el índice a mano y las tres tablas (sólo corre en un rollback manual).

**Revisión del `Up` (regla dura):** no borra, no trunca, no quita columnas ni pisa valores: sólo `CREATE TABLE`, `CREATE INDEX` y `ADD
CONSTRAINT` sobre tablas nuevas. No siembra datos (la siembra es perezosa, §4.3), así que tampoco hay `INSERT` en el despliegue. Expand puro:
los pods viejos no leen estas tablas. El resultado se le informa al owner antes del merge.

### 4.2 Borrados

- Un **equipo** se borra físicamente: nada lo referencia todavía (asignarlo a tareas está fuera de la rebanada) y su `basePosition` vive en
  la misma fila, así que desaparece del plano con él.
- Un **tipo** se borra físicamente si no tiene equipos. Con equipos: 422 `wms.equipment_type.in_use` por la consulta previa y, si dos
  peticiones se cruzan, por `FK_equipment_type` (`23001`) traducida en `WmsUnitOfWork`. Una prueba que pase por la consulta previa no ejercita
  la FK: la de la FK se arma saltando la consulta (regla del repo).

### 4.3 Semillas: una vez por tenant, con marca

`EquipmentTypeSeeds.EnsureAsync(tenantId)` (Infrastructure, SQL crudo para no arrastrar cambios rastreados, como `WmsProvisioner`):

1. Camino caliente: `AnyAsync` sobre `wms.equipment_type_seeds` por tenant; si está, sale.
2. Si no, **una sola sentencia** (atómica sin abrir transacción):

   ```sql
   WITH marked AS (
       INSERT INTO wms.equipment_type_seeds (tenant_id, seeded_at) VALUES (@tenant, @now)
       ON CONFLICT (tenant_id) DO NOTHING
       RETURNING tenant_id)
   INSERT INTO wms.equipment_types (id, tenant_id, name, is_seed, version, created_at, updated_at)
   SELECT v.id, @tenant, v.name, TRUE, 1, @now, @now
   FROM marked CROSS JOIN (VALUES (@id1, 'Carro de picking'), (@id2, 'Estibador manual'), (@id3, 'Transpaleta eléctrica'),
                                  (@id4, 'Canastilla'), (@id5, 'Contenedor'), (@id6, 'Montacargas')) AS v(id, name)
   ON CONFLICT DO NOTHING;
   ```

   Dos primeras lecturas a la vez esperan la PK de la marca: una siembra y la otra no hace nada. Los nombres van en una constante
   `EquipmentTypeSeeds.Names` (ids v7 generados en C#). Ojo con la tilde de «eléctrica»: se revisa en `git diff --cached`.

Por qué con marca y no con `ON CONFLICT` sobre el nombre: las semillas se pueden **renombrar y borrar** (la tarjeta de frontend ofrece
«Eliminar» a un tipo sin uso). Sin marca, un tipo renombrado o borrado volvería a aparecer en la siguiente lectura. Es el mismo criterio de
`authorization.role_template_seeds` («ni revive un rol borrado»). Apagar y prender `wms` no siembra dos veces.

Quién la llama: `WmsModuleActivation` (al prender `wms`, §3.2) y los cuatro handlers de tipos tras autorizar (reparación perezosa: el gancho
puede fallar, la semilla de desarrollo no pasa por él y un tenant que ya tenía `wms` nunca lo recibe). Así un tenant nuevo con `wms` ve
las seis semillas en su primer `GET /equipment-types` sin crear nada (criterio 1).

## 5. Lo que no cambia

Tareas, operarios, turnos, `Location` y sus rutas, el plano de la rebanada 1, permisos y plantillas de rol, `WmsLayerTests`,
`IWmsProvisioner` (sólo su comentario) y `WmsUserReferenceProbe` (las tablas nuevas no guardan ids de membresía ni de usuario: el actor va en
la auditoría).

## 6. Pruebas (RED primero, con evidencia literal)

Filtro del implementador: `dotnet test tests/Modules/Wms/Modules.Wms.UnitTests --filter "FullyQualifiedName~Equipment"` y
`dotnet test tests/Modules/Wms/Modules.Wms.IntegrationTests --filter "FullyQualifiedName~Equipment"`.

### 6.1 Unitarias (`tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/`)

`EquipmentTypeTests.cs`
- `CreateTrimsTheNameStartsAtVersionOneAndIsNotASeed`
- `ASeedKeepsItsMarkWhenRenamed`
- `RenamingTrimsAndBumpsTheVersion`
- `AnEmptyOrTooLongNameThrows`

`EquipmentTests.cs`
- `CreateStoresTheCodeTrimmedAndUppercase`
- `RestrictionsAndModesAreStoredOnceAndInEnumOrder`
- `UpdateReplacesEveryFieldAndBumpsTheVersion`
- `ABasePositionOutsideItsRangesThrows`
- `AQuantityBelowOneOrANonPositiveMeasureThrows`

`EquipmentValidatorTests.cs`
- `AnEmptyOrTooLongTypeNameIsAFieldErrorOnName`
- `ALowercaseCodeIsAcceptedAndACodeOutsideTheFormatIsAFieldErrorOnCode`
- `AnEmptyTypeIdIsAFieldErrorOnTypeId`
- `AQuantityOutsideOneToNineThousandNineHundredNinetyNineIsAFieldError`
- `NonPositiveOrOversizedMeasuresAreFieldErrors`
- `AnUnknownRestrictionIsAFieldErrorWithItsIndex` (clave `Restrictions[0]`)
- `AnUnknownPickingModeOrStatusIsAFieldError`
- `ABasePositionOutsideItsRangesIsAFieldError`

`tests/Modules/Wms/Modules.Wms.UnitTests/Inventory/WmsModuleActivationTests.cs` (se amplía con un doble de `IEquipmentTypeSeeds`)
- `TurningOnWmsSeedsTheEquipmentTypes`
- `AFailedEquipmentSeedIsLoggedAndKeepsThePrincipal`
- `TurningOnOtherModulesSeedsNoEquipmentTypes`

### 6.2 Integración (`tests/Modules/Wms/Modules.Wms.IntegrationTests/`)

`EquipmentTypeApiTests.cs`
- `ATenantWithWmsListsTheSixSeedsWithoutCreatingAnything` (criterio 1: nombres exactos, `isSeed = true`, `inUse = false`)
- `ConcurrentFirstReadsSeedOnlyOnce`
- `ARenamedSeedStaysASeedAndADeletedSeedDoesNotComeBack`
- `ATakenNameIs409NameTakenRegardlessOfCase`
- `TwoCreatesWithTheSameNameAtOnceGiveOne201AndOne409`
- `RenamingWithAStaleVersionIs412`
- `DeletingATypeWithEquipmentIs422InUseAndTheListSaysInUse` (criterio 2)
- `TheForeignKeyAloneAnswersInUseWhenTheCheckIsSkipped` (borra el tipo por el repositorio sin la consulta previa, o inserta el equipo por
  SQL tras la consulta, para que el 23001 salga de la base)
- `DeletingAnUnusedTypeIs204`
- `EveryTypeWriteLeavesAnAuditEntry` (criterio 4, con `CountAuditEntriesAsync`)
- `AnEmptyNameIs422WithTheNameField`
- `AReaderListsButCannotWriteAndAnotherTenantsRouteIs403`
- `AnUnknownTypeIs404` (DP-1)

`EquipmentApiTests.cs`
- `CreatingEquipmentAnswers201WithEveryFieldAndTheTypeName`
- `TheSameCodeInOneWarehouseIs409CodeTakenAndInAnotherWarehouseIsAllowed` (criterio 3)
- `ALowercaseCodeCollidesWithItsUppercaseTwin`
- `UpdatingReplacesEveryFieldAndAStaleVersionIs412`
- `TheBasePositionRoundTripsAndNullClearsIt`
- `DeletingEquipmentIs204AndFreesItsType`
- `EveryEquipmentWriteLeavesAnAuditEntry` (criterio 4)
- `ATypeOfAnotherTenantOrUnknownIs422OnTypeId`
- `AWarehouseOfAnotherTenantOrUnknownIs403`
- `EquipmentOfAnotherWarehouseIs404` (DP-1)
- `TheListHasOnlyTheWarehouseEquipmentOrderedByCode`
- `InvalidFieldsAre422WithTheErrorsMap`
- `AReaderCannotWrite`

`PickingEquipmentMigrationTests.cs`
- `TheUpOnlyAddsTablesAndKeepsEveryExistingRow` (bodegas y ubicaciones sembradas antes siguen iguales; existen las tres tablas, los
  `CHECK`, `IX_equipment_types_name` y `FK_equipment_warehouse`)

`tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/WarehouseSeedOnActivationTests.cs`
- `TurningOnWmsSeedsTheEquipmentTypes`
- `TurningWmsOffAndOnAgainDoesNotSeedTheTypesTwice`

### 6.3 Arquitectura

Sin cambios: `WmsLayerTests` sigue verde (no hay área de dominio nueva; Application sin EF ni Npgsql; el SQL de la siembra vive en
Infrastructure). `CompositionRootTests` no cambia (no hay permiso, política ni hosted nuevo; `MultiReplicaInventory` no aplica).

## 7. Plan para el implementador (4 pasos, un commit por paso)

1. **Dominio y validación.** RED de `EquipmentTypeTests`, `EquipmentTests` y `EquipmentValidatorTests`; luego las seis clases de §3.1,
   los tres códigos en `WmsErrorCodes`, `EquipmentDtos.cs`, `EquipmentRules.cs` y los cuatro validadores. `feat(wms): equipment types and
   equipment domain with their validators`.
2. **Persistencia.** `EquipmentModel`, `WmsDbContext`, `EquipmentRepositories`, `EquipmentTypeSeeds`, puertos en `WmsPorts.cs`, traducción en
   `WmsUnitOfWork`, registro en `WmsInfrastructureExtensions`, migración `AddPickingEquipment` con lo escrito a mano y
   `PickingEquipmentMigrationTests` (RED → GREEN). Revisar el `Up` contra §4.1. `feat(wms): picking equipment tables, seeds and
   repositories`.
3. **Casos de uso y rutas.** Los ocho handlers, `EquipmentEndpoints`, `WmsEndpoints`, `QepServiceCollectionExtensions`, auditoría y
   `WmsModuleActivation`; RED → GREEN de `EquipmentTypeApiTests`, `EquipmentApiTests`, `WmsModuleActivationTests` y
   `WarehouseSeedOnActivationTests` (filtradas por nombre). `feat(wms): CRUD of equipment types and warehouse equipment`.
4. **Cierre.** Regla nueva en `.claude/rules/wms.md` (la marca de semillas, que los tipos de otro tenant los filtra el handler y no la FK, y
   el índice `lower(name)` fuera del snapshot), comentario de P-8 en `IWmsProvisioner`, `dotnet build src/Api` sin pipe, `git diff --cached`
   sin mojibake («Transpaleta eléctrica»), y el resultado de la revisión del `Up` para el comentario de cierre. `docs(wms): …`.

El implementador no corre el gate ni la suite completa (§ Verificación del `CLAUDE.md`).

## 8. Decisiones del spec (lo que el contrato no fija, resuelto con lo que el código ya usa)

| # | Tema | Decisión | Precedente |
| --- | --- | --- | --- |
| S-1 | Dónde viven | Área `Warehousing` en las cuatro capas, sin carpeta nueva; `WmsLayerTests` no cambia | `WarehouseLayout`, `Owner` |
| S-2 | Semillas | Siembra única por tenant con marca `wms.equipment_type_seeds`; al prender `wms` y, como reparación, en las rutas de tipos (P-8) | `role_template_seeds`, `WmsProvisioner`, `PrincipalWarehouseProvisioner` |
| S-3 | Auditoría de la siembra | No se audita (escritura del sistema por SQL crudo, como el `Self` y las unidades de `WmsProvisioner`); el criterio 4 cubre las escrituras de personas | `WmsProvisioner` |
| S-4 | Nombre del tipo | `Trim`, 1–80 caracteres, único por tenant **sin distinguir mayúsculas** (`lower(name)`); renombrar a la misma palabra con otra capitalización es válido | `IX_warehouse_shifts_name` |
| S-5 | `isSeed` | `true` sólo para las seis semillas y se conserva al renombrar | contrato («se pueden renombrar») |
| S-6 | `inUse` | `true` si al menos un equipo del tenant, en cualquier bodega y estado (también `Retired`), tiene ese tipo; coincide con lo que frena la FK | — |
| S-7 | Borrar una semilla | Se permite si no está en uso, y no vuelve | tarjeta de frontend («un tipo en uso no ofrece Eliminar») |
| S-8 | Cuerpo del `POST` de tipo | `{ name }`; un `version` que llegue se ignora (el contrato da `{ name, version }` para ambos: sólo el `PUT` la compara) | `CreateOwnerRequest` sin versión |
| S-9 | `DELETE` | Sin cuerpo ni `version`; 204 | `DeleteLocation` |
| S-10 | Código del equipo | `Trim` + mayúsculas, `[A-Z0-9._-]{1,32}`; único por bodega, así que la comparación es sin mayúsculas | `LocationCodes`, `IX_locations_warehouse_code` |
| S-11 | Nombre del equipo | Obligatorio, `Trim`, 1–80 (lo que se dibuja en el plano) | `layout_elements.name varchar(80)` |
| S-12 | Obligatorios del equipo | `code`, `name`, `typeId`, `quantity`, `status`. Nulables: capacidades, medidas, `compartments`, `basePosition`. `restrictions` y `pickingModes` pueden venir vacíos o `null` (= vacío) | — |
| S-13 | Rangos | `quantity` 1–9999; `maxWeightKg` y `maxVolumeL` `> 0` y hasta 999 999 999,999 (`numeric(12,3)`); `lengthCm`, `widthCm`, `heightCm` `> 0` y hasta 9 999 999,99 (`numeric(9,2)`); `compartments` 1–999; `basePosition.x` y `.z` 0–999 999,999 m (`numeric(9,3)`, metros desde la esquina del edificio); `rotationDeg` en `[0, 360)`. El tope superior evita el 22003 (500) | `LocationRules.MustFitTheWeightColumn`, plano |
| S-14 | Enums | Nombre exacto, sin `ignoreCase`; repetidos se aceptan y se guardan una vez, en el orden del enum | `LocationRules.MustBeAnEnumName` |
| S-15 | `basePosition` contra el edificio | No se valida contra el plano (la bodega puede no tener plano todavía) | rebanada 1: `building` puede ser `null` |
| S-16 | Orden de los listados | Tipos por nombre sin mayúsculas y luego `id`; equipos por `code` | — |
| S-17 | Mover un equipo de bodega | No se puede: el `PUT` no cambia la bodega (no está en el contrato) | — |
| S-18 | Tipo de otro tenant | 422 `validation.failed` con `errors.TypeId` (la FK no mira tenant) | `task_lines.lot_id` |
| S-19 | Bodega inactiva | Sus equipos se listan y se editan igual (el contrato no lo restringe) | — |
| S-20 | `PUT` sin cambios | Sube la versión y audita sólo el id (como `UpdateOwner`) | `UpdateOwner` |

## 9. Decisiones pendientes

- **DP-1. 404 de un tipo o un equipo que no está.** El contrato no trae el código para `PUT`/`DELETE` de un id que no existe en el tenant
  (o de un equipo de otra bodega del mismo tenant). El patrón del módulo para ids dentro del tenant es 404 con código por recurso
  (`WmsNotFound`: `wms.owner.not_found`, `wms.location.not_found`); la regla de 403 aplica al tenant y a la bodega, que sí la cumplen.
  **Propuesta del spec (para no frenar):** `wms.equipment_type.not_found` y `wms.equipment.not_found`, 404 por
  `ResourceNotFoundException` en `WmsNotFound`. Son **dos códigos nuevos fuera del contrato aprobado**: se registran en el comentario de
  cierre para que el owner los vea en «Code Review». La alternativa sin códigos nuevos es 403 `authorization.denied`, que en la pantalla se
  leería como «no tienes permiso» ante un equipo que otra persona acaba de borrar.

## 10. Desviaciones del contrato

Ninguna en rutas, campos, permisos ni en los códigos aprobados. Lo que el contrato dejaba abierto se resuelve en §8 sin cambiar un campo
aprobado. La única adición posible es DP-1 (dos 404), que queda señalada aparte.

## 11. Tamaño

Unos 40 archivos: 7 de Domain (6 nuevos), 13 de Application (10 nuevos), 9 de Infrastructure (5 nuevos, migración y Designer incluidos),
2 de Api, 1 de Bootstrapper, 9 de pruebas (6 nuevos) y la regla de `wms.md`. `docs/estado.md` y su registro los toca quien mergea, en
`develop`.
