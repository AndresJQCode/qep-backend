# 967 - WMS: registro de etiquetas RFID (etiqueta → producto)

- **Tarjeta:** 967 (`[backend]`), https://trello.com/c/Obn2qhsI · **Clase:** compleja
- **Rama:** `feature/wms-rfid-tags-967` (sale de `develop` `d3cc50a55`)
- **Habilita:** https://trello.com/c/2SUIizoH (`[android]`, rama `feature/rfid-product-tags` de `qep-android`)

## Qué y por qué

Pedido de la tarjeta: el owner compró un lector Chainway C72 y quiere contar inventario con RFID. Una etiqueta sólo entrega un número
(EPC) y hoy el backend no guarda a qué producto corresponde. Se pide un registro EPC → variante para que la app de bodega asocie
etiquetas a un producto. Una etiqueta por bulto: 20 bultos de «Cuido X» son 20 EPC de la misma variante.

Contrato de la tarjeta: `POST /rfid-tags/lookup` y `POST /rfid-tags` bajo `/api/v1/tenants/{tenantId}/wms`. Va completo en «Diseño».

Criterios de aceptación (la numeración es de este spec):

- **CA-1.** `lookup` (`wms.document.read`) recibe de 1 a 500 EPC, no escribe y responde sólo las conocidas, con su producto.
- **CA-2.** Asociar (`wms.receipt.perform`) con `reassign=false` guarda las nuevas, cuenta aparte las que ya eran de la variante y deja
  igual las de otra variante, que salen en `conflicts`.
- **CA-3.** Con `reassign=true` las de otra variante cambian y `conflicts` llega vacío.
- **CA-4.** El EPC es hexadecimal, de 4 a 124 caracteres y múltiplo de 4; se guarda en mayúsculas; repetido en el cuerpo cuenta una vez.
- **CA-5.** Errores: 422 `validation.failed` (lista vacía, más de 500, EPC mal formado), 422 `wms.profile.variant_unknown`, 403 sin
  permiso, 428 sin `Idempotency-Key`.
- **CA-6.** Repetir con la misma llave y el mismo cuerpo devuelve la misma respuesta sin volver a escribir.
- **CA-7.** Asociar una etiqueta nunca suma ni resta stock. No cambian ledger, existencias, series, placas ni `Identifier`.
- **CA-8.** Migración sólo aditiva: tabla nueva con índice único por tenant y EPC.
- **CA-9.** Dos teléfonos con el mismo EPC a la vez: gana uno y el otro lo recibe en `conflicts` (o en `unchanged` si es la misma
  variante), nunca un 500.
- **CA-10.** Se auditan la asociación y la reasignación, ésta con la variante anterior.
- **CA-11.** Un EPC de otro tenant no se ve ni choca.
- **CA-12.** Cada etiqueta guarda quién la asoció y cuándo.

Fuera de alcance: conteo por RFID, etiquetas del proveedor, etiquetas de placa o de ubicación, y desasociar una etiqueta.

Prototipo: ninguno

Necesidad: ninguna

Evidencia: ninguna

## Diseño

**Nombres.** En el código, `RfidTag` y `RfidEpc`; en prosa, «etiqueta RFID», nunca «etiqueta» a secas: `docs/glosario.md` ya usa
**Etiqueta** (`Tag`) para la marca de los clientes.

**Lo verificado.** No hay RFID ni EPC en `src/`, `tests/` ni `README.md`; el único rastro es la no-meta de
`docs/superpowers/specs/2026-11-26-wms-tareas-y-operaciones-design.md:72`. `Identifier` nace con el perfil (`Identifier.ForVariant`) y
su kind y simbología están cerrados por `CHECK`. `wms.profile.variant_unknown` existe (`WmsErrorCodes.ProfileVariantUnknown`). El
operario de bodega ya trae los dos permisos (`src/Bootstrapper/Registration/AuthorizationRegistration.cs:527,531`).

### Piezas

| Capa | Pieza | Patrón |
| --- | --- | --- |
| Domain, `Warehousing` | `RfidEpc` | Clase estática: formato, normalización y deduplicado del EPC |
| Domain, `Warehousing` | `RfidTag` | Entidad con constructor privado y fábrica; `ReassignTo` es su única mutación |
| Application, `WmsPorts.cs` | `IRfidTagRepository`, constantes de auditoría | Puerto y constantes donde viven los demás |
| Application, `Warehousing` | `LookupRfidTags`, `AssignRfidTags`, `RfidTagDtos`, `RfidEpcRules`, `RfidTagLock` | Query y command propios con validador de FluentValidation |
| Infrastructure | `RfidTagModel`, `RfidTagRepository`, migración `AddRfidTags` | Modelo EF por archivo, repositorio sin SQL a mano |
| Infrastructure | `WmsUnitOfWork`, `WmsTenantDataPurger`, `WmsUserReferenceProbe` | Índice traducido por nombre, purga de la empresa y retención del usuario |
| Api | `RfidTagEndpoints` | Cuelga del grupo `/wms`; `RequireIdempotencyKey()` en la escritura |
| Bootstrapper | `WmsRegistration` | Registro de los dos handlers. Sin permiso ni política nuevos |

`IWmsCatalogReader.GetVariantsAsync` ya da nombre, variante y código por id: no hay SQL nuevo entre módulos.

### Tabla `wms.rfid_tags`

| Columna | Tipo | Nota |
| --- | --- | --- |
| `id` | `uuid`, PK | `Guid.CreateVersion7()`, `ValueGeneratedNever` |
| `tenant_id` | `uuid` | |
| `epc` | `varchar(124)` | En mayúsculas |
| `variant_id` | `uuid` | Referencia blanda a Catalog, sin FK, como `identifiers.target_id` |
| `assigned_by` | `uuid` | **Membresía** de quien la dejó en su variante actual |
| `assigned_at` | `timestamptz` | Cuándo |

- `IX_rfid_tags_tenant_epc`, único por `(tenant_id, epc)`.
- `CK_rfid_tags_epc`: `epc ~ '^([0-9A-F]{4}){1,31}$'`. Repite lo que valida el dominio, como los demás `CHECK` del módulo.
- Migración `AddRfidTags`: el `Up` sólo trae `CreateTable` y `CreateIndex`. **Aditiva**: un pod viejo no conoce la tabla. El `Down` la
  quita (sólo rollback manual).

### Contrato HTTP final

Es el de la tarjeta, sin cambios. Los dos responden 200.

`POST /rfid-tags/lookup`, `wms.document.read`, sin `Idempotency-Key`:

```json
{ "epcs": ["E28011700000021902C74370"] }
{ "items": [{ "epc": "E28011700000021902C74370", "variantId": "…", "productName": "Cuido X", "variantName": "20 kg", "code": "CX-20" }] }
```

`POST /rfid-tags`, `wms.receipt.perform`, con `Idempotency-Key` (UUID):

```json
{ "variantId": "…", "epcs": ["…"], "reassign": false }
{ "assigned": 18, "unchanged": 2, "conflicts": [{ "epc": "…", "variantId": "…", "productName": "…", "variantName": "…", "code": "…" }] }
```

- `epcs` sale en mayúsculas y en el orden del cuerpo, contando la primera aparición. `assigned` incluye las nuevas y las reasignadas.
  `assigned + unchanged + conflicts.length` es la cantidad de EPC distintos.
- El tope de 500 se mide sobre la lista recibida, antes de quitar repetidos.
- `reassign` ausente es `false`. `variantId` ausente llega como `Guid.Empty`, que Catalog no conoce: `wms.profile.variant_unknown`.
- Claves del mapa `errors`: `epcs` (cantidad) y `epcs[3]` (formato): el manejador central (`ApiExceptionHandler`) las pasa a camelCase.
- Las dos rutas cortan el cuerpo en 128 KB (`RequestSizeLimitAttribute`) con 413; el lote válido más grande pesa unos 64 KB. Como en
  `HrEndpoints`, el 413 no se declara en `ProducesProblem`.
- Lo que ya da el filtro de idempotencia y el contrato de la tarjeta no nombra: 409 `wms.idempotency_key_reused` si la llave se repite
  con otro cuerpo, y 428 también si no es un UUID.

**Contra la app.** Leído `RfidTagsApi.kt` de su worktree: las rutas, los campos, `reassign`, el tope de 500 por envío y
`wms.profile.variant_unknown` coinciden. Sella llave y cuerpo juntos, así que el reintento repite los mismos bytes.

### Flujo de `AssignRfidTagsHandler`

1. `WmsAuthorization.EnsureAsync` con `ReceiptPerform`; validador; `WmsCaller.RequireAsync` (la membresía de `assigned_by`).
2. La variante existe según `IWmsCatalogReader.GetVariantsAsync`; si no, `WmsDomainException(ProfileVariantUnknown)`. Una inactiva se
   acepta: puede tener bultos en bodega, y el perfil logístico hace lo mismo.
3. Con `reassign=false`, **antes** de la transacción: una lectura sin candado de las etiquetas existentes por `epc` (`ListAsync`) y, si hay
   de otra variante, una lectura a Catalog con las variantes de esas etiquetas.
4. `await using` de `BeginTransactionAsync` y, como **primera** sentencia, `LockAsync(RfidTagLock.KeyFor(tenantId))`.
5. Se relee con `ListForUpdateAsync`: la clasificación sale **sólo** de esta lectura. Catalog se consulta otra vez únicamente si apareció
   una variante que no se había pedido (la pedida que Catalog no conoce es de una etiqueta libre). Así quien tiene el candado no necesita
   una segunda conexión, que con muchas peticiones esperando agota el pool del pod. Con `reassign=true` no hay lectura previa.
6. Cada EPC distinto cae en uno de estos casos:

| Etiqueta | `reassign=false` | `reassign=true` |
| --- | --- | --- |
| No existe | Se crea → `assigned` | Se crea → `assigned` |
| De esta variante | Nada → `unchanged` | Nada → `unchanged` |
| De otra variante que Catalog conoce | Nada → `conflicts` | `ReassignTo` → `assigned` |
| De una variante que ya no está en Catalog | `ReassignTo` → `assigned` | `ReassignTo` → `assigned` |

7. Auditoría, `IOperationReceipts.Record(dto)` y `SaveChangesAsync`, en ese orden. El recibo se graba también si nada cambió.

`unchanged` no toca `assigned_by` ni `assigned_at`.

### Idempotencia

La que ya tiene el módulo: `RequireIdempotencyKey()`, cuerpo marcado con `IIdempotentRequest` y `IOperationReceipts.Record`. Dos
peticiones iguales a la vez: la segunda espera el candado, choca con la PK del recibo, `await using` deshace su transacción y el filtro
devuelve la respuesta de la ganadora. La respuesta se guarda en `jsonb`: la repetición es el mismo documento, no los mismos bytes.

### Concurrencia

Un candado de transacción por empresa: `RfidTagLock.KeyFor(tenantId)` = `rfid-tags:{tenantId:N}`, con `IWmsUnitOfWork.LockAsync`.

- La segunda petición espera a que la primera confirme y sólo entonces lee: ve las etiquetas ya guardadas y las clasifica como
  `conflicts` o `unchanged`. No hay violación de unicidad ni transacción abortada.
- Dos lotes solapados en orden distinto no se traban: cada petición toma **un** candado, antes de tocar filas.
- La sección crítica es una lectura, a lo sumo una consulta a Catalog y un guardado de 500 filas. Empresas distintas no se esperan.
- `IX_rfid_tags_tenant_epc` queda como último recurso si algo escribe sin el candado: `WmsUnitOfWork` lo traduce a
  `RequestConcurrencyException` (`concurrency.conflict`, 412), como los demás índices que un candado protege.

### Auditoría y outbox

`IWmsAuditRecorder`, en la misma transacción, con `Resources.RfidTag` = `wms.rfid_tag` y el id de la **variante destino** como recurso:

- `wms.rfid_tag.assigned`: una fila por petición con las etiquetas nuevas. Campos `variantId`, `count`, `epcs` (separados por coma).
- `wms.rfid_tag.reassigned`: una fila por cada **variante anterior**. Los mismos campos más `previousVariantId`.
- Sin cambios, sin fila. El actor es `SubjectId`, como en el resto del módulo.

Outbox: no aplica. Ningún otro módulo reacciona a una etiqueta y no hay aviso en vivo.

### Decisiones

- Decisión tomada: tabla propia `wms.rfid_tags`; alternativa: un kind nuevo en `Identifier`; se deshace con: otra migración que copie las filas; fuente: `Identifier.cs`, `CK_identifiers_kind` y `CK_identifiers_symbology` en `WmsDbContext.cs`.
- Decisión tomada: un candado de transacción por empresa serializa las asociaciones; alternativa: `INSERT … ON CONFLICT DO NOTHING` ordenado más `SELECT … FOR UPDATE`; se deshace con: cambiar el handler y el repositorio, sin tocar el esquema; fuente: `CommitInitialBalances.cs:92` y `WmsUnitOfWork.cs:124`.
- Decisión tomada: una etiqueta cuya variante ya no está en Catalog se trata como libre: `lookup` no la devuelve y asociarla la reasigna sin `reassign`; alternativa: devolverla en `conflicts` sin nombre; se deshace con: cambiar esa rama en los dos handlers; fuente: el contrato exige nombre y código, y no hay ruta para desasociar.
- Decisión tomada: tener etiquetas no impide borrar un producto; alternativa: sumar `wms.rfid_tags` a `WmsUsageSql`; se deshace con: agregar esa rama al SQL; fuente: `CatalogVariantUsageChecker.cs:90`, que mira mercancía y documentos vivos, y que sin ruta para desasociar el producto quedaría imborrable.
- Decisión tomada: `assigned_by` guarda la membresía y entra en `WmsUserReferenceProbe`; alternativa: guardar el `SubjectId`; se deshace con: una migración que traduzca la columna; fuente: `.claude/rules/wms.md` («Toda columna nueva con id de membresía…») y `HandlingUnit.created_by`.
- Decisión tomada: la fila guarda sólo la asociación vigente y la historia vive en la auditoría; alternativa: una tabla de historia; se deshace con: crear esa tabla; fuente: la tarjeta pide «quién y cuándo asoció cada etiqueta» y auditar la variante anterior.
- Decisión tomada: una fila de auditoría por petición y por variante anterior; alternativa: una por etiqueta, hasta 500; se deshace con: mover el `Record` al ciclo; fuente: `LayoutRacksGenerated` en `WmsPorts.cs` («Una fila por generación, no una por ubicación»).
- Decisión tomada: asociar no exige que la recepción esté encendida; alternativa: llamar `ReceivingGate`; se deshace con: agregar esa llamada al handler; fuente: `ReceivingGate.cs` protege documentos de entrada, y etiquetar no crea ninguno ni el contrato trae ese error.

### Alternativas descartadas

- **Camino corto, `Identifier` con otro kind:** pide aflojar dos `CHECK`, no guarda quién asoció y mezcla miles de filas con los códigos
  escaneables de los que depende el perfil.
- **`SerialUnit`:** obliga a cambiar la política de control de la variante y a leer cada unidad en recepción y picking.
- **Atrapar el `23505` y releer:** la transacción queda abortada y hay que repetir la petición entera.
- **`ON CONFLICT` a mano:** correcto si se ordena por EPC, pero saca la entidad del camino para una espera que aquí es de milisegundos.
- **`GET` para `lookup`:** 500 EPC no caben en una URL.

## Código a imitar

| Pieza nueva | Archivo |
| --- | --- |
| `RfidTag` | `src/Modules/Wms/Modules.Wms.Domain/Warehousing/Identifier.cs` |
| `LookupRfidTags.cs` | `src/Modules/Wms/Modules.Wms.Application/Warehousing/SearchWmsVariants.cs` |
| Validador de lista de 1 a 500 | `src/Modules/Wms/Modules.Wms.Application/Warehousing/RenderLocationLabels.cs` |
| `AssignRfidTags.cs` (ruta con llave, membresía, transacción, recibo) | `src/Modules/Wms/Modules.Wms.Application/Inbound/OpenReceiptHandlingUnit.cs` |
| Candado por empresa tras abrir la transacción | `src/Modules/Wms/Modules.Wms.Application/Control/CommitInitialBalances.cs` |
| `RfidTagLock` | `src/Modules/Wms/Modules.Wms.Application/Inbound/InboundSourceLock.cs` |
| Variante desconocida | `src/Modules/Wms/Modules.Wms.Application/Warehousing/UpdateVariantProfile.cs` |
| `RfidTagModel` | `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/IntelligenceAiRequestModel.cs` |
| `RfidTagRepository` | `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/IdentifierRepository.cs` |
| `RfidTagEndpoints` | `src/Modules/Wms/Modules.Wms.Api/VariantProfileEndpoints.cs` y, para la llave, `InboundEndpoints.cs` |
| Pruebas de rutas y políticas | `tests/Modules/Wms/Modules.Wms.UnitTests/Inbound/InboundRoutesTests.cs` |
| Handler con dobles de los puertos | `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/IntelligenceAiWorld.cs` |
| API e idempotencia | `tests/Modules/Wms/Modules.Wms.IntegrationTests/IdempotencyTests.cs` y `VariantSearchApiTests.cs` |
| Operaciones de la migración | `tests/Modules/Wms/Modules.Wms.IntegrationTests/IntelligenceAiMigrationTests.cs` (sólo la parte de `UpOperations`) |

## Reglas del repo que aplican

- `CLAUDE.md`: aislamiento de tenant en doble capa y 403, nunca 404; validador aunque el dominio valide; errores de base traducidos en
  Infrastructure por nombre de índice; auditoría en la misma transacción; TDD con evidencia; el `Up` nunca borra datos; español tuteando.
- `.claude/rules/wms.md`: rutas con llave (recibo antes de `SaveChangesAsync`), `await using` de la transacción, membresías en
  `WmsUserReferenceProbe`, nada escribe `stock_balances` fuera del ledger.
- `.claude/rules/build-y-despliegue.md`: expand/contract; migraciones con el factory de diseño, sin `--startup-project`.
- `.claude/rules/pruebas-y-entorno-local.md`: lo que no toca base ni HTTP va en `UnitTests`; en integración, `RentAsync()`.
- `.claude/rules/sql-entre-modulos.md`: se leyó y no se activa, porque no hay SQL entre módulos nuevo.
- `tests/ArchitectureTests/ArchitectureTests/WmsLayerTests.cs`: Application sin EF, Audit ni Catalog. No se modifica.

## Archivos

Rutas relativas a la raíz del worktree. `W/` es `src/Modules/Wms/`, `U/` es `tests/Modules/Wms/Modules.Wms.UnitTests/` e `I/` es
`tests/Modules/Wms/Modules.Wms.IntegrationTests/`.

Crear:

- `W/Modules.Wms.Domain/Warehousing/RfidEpc.cs`: formato, normalización y deduplicado del EPC.
- `W/Modules.Wms.Domain/Warehousing/RfidTag.cs`: la entidad.
- `W/Modules.Wms.Application/Warehousing/RfidTagDtos.cs`: cuerpos, respuestas y el paso de etiqueta y variante a DTO.
- `W/Modules.Wms.Application/Warehousing/RfidEpcRules.cs`: reglas de FluentValidation que comparten los dos validadores.
- `W/Modules.Wms.Application/Warehousing/RfidTagLock.cs`: la clave del candado por empresa.
- `W/Modules.Wms.Application/Warehousing/LookupRfidTags.cs`: query, validador y handler.
- `W/Modules.Wms.Application/Warehousing/AssignRfidTags.cs`: command, validador y handler.
- `W/Modules.Wms.Infrastructure/Persistence/RfidTagModel.cs`: mapeo EF, nombres de índice y de `CHECK`.
- `W/Modules.Wms.Infrastructure/Persistence/RfidTagRepository.cs`: implementación del puerto.
- `W/Modules.Wms.Infrastructure/Persistence/Migrations/<fecha>_AddRfidTags.cs` y su `.Designer.cs`: generados con `dotnet ef`.
- `W/Modules.Wms.Api/RfidTagEndpoints.cs`: las dos rutas.
- `U/Warehousing/RfidEpcTests.cs`: formato, normalización y deduplicado.
- `U/Warehousing/RfidTagValidatorTests.cs`: los dos validadores.
- `U/Warehousing/RfidTagWorld.cs`: dobles en memoria de los puertos para los dos handlers.
- `U/Warehousing/LookupRfidTagsHandlerTests.cs` y `U/Warehousing/AssignRfidTagsHandlerTests.cs`: las reglas de cada handler.
- `U/Warehousing/RfidTagRoutesTests.cs`: rutas y políticas.
- `I/RfidTagApiTests.cs`: contrato HTTP, idempotencia, carrera, tenant y auditoría contra Postgres.

Modificar:

- `W/Modules.Wms.Application/WmsPorts.cs`: `IRfidTagRepository`, `Resources.RfidTag`, `RfidTagAssigned` y `RfidTagReassigned`.
- `W/Modules.Wms.Infrastructure/Persistence/WmsDbContext.cs`: `DbSet<RfidTag> RfidTags` y `RfidTagModel.Configure`.
- `W/Modules.Wms.Infrastructure/Persistence/Migrations/WmsDbContextModelSnapshot.cs`: lo regenera `dotnet ef`.
- `W/Modules.Wms.Infrastructure/Persistence/WmsUnitOfWork.cs`: traducir `RfidTagModel.TenantEpcIndex`.
- `W/Modules.Wms.Infrastructure/Persistence/WmsTenantDataPurger.cs`: `rfid_tags` en `Tables` y en `PurgeAsync`.
- `W/Modules.Wms.Infrastructure/Persistence/WmsUserReferenceProbe.cs`: `rfid_tags.assigned_by`, en el SQL y en el comentario.
- `W/Modules.Wms.Infrastructure/WmsInfrastructureExtensions.cs`: registrar `IRfidTagRepository`.
- `W/Modules.Wms.Api/WmsEndpoints.cs`: `RfidTagEndpoints.Map(group)`.
- `src/Bootstrapper/Registration/WmsRegistration.cs`: los dos handlers. Los validadores entran solos por ensamblado.
- `U/WmsDbContextMappingTests.cs`: índice, `CHECK` y operaciones de `AddRfidTags`.
- `I/WmsUnitOfWorkTests.cs`, `I/WmsUserReferenceProbeTests.cs` e `I/WmsTenantDataPurgerTests.cs`: índice traducido, retención y purga.
- `README.md`, § «Módulo Wms (bodegas)»: subsección «Etiquetas RFID» con el contrato, los errores y la migración, y la frase de permisos,
  que hoy dice que las rutas de Bodegas usan cuatro.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: las claves `epcs` y `epcs[]` de los dos validadores
  nuevos; sin ellas falla `ValidationErrorKeyTests.EveryValidatorRuleKeepsItsHttpKey`. El simulacro del gate lo avisa como
  «Requiere autorización del owner».
- `.claude/rules/wms.md`: una entrada con lo que no se ve en el código: no es `Identifier`, el candado va antes de leer, la etiqueta de
  una variante borrada cuenta como libre, no bloquea borrar el producto y la auditoría va por lote.

## Pasos

Cada paso es RED y luego GREEN, con evidencia literal, y cierra con su commit. Un RED de compilación se prueba con el build, sin levantar
contenedores. Al terminar cada bloque, un revisor.

### Bloque 1: dominio, tabla y persistencia

**1. El EPC** (CA-4). Primero `RfidEpcTests`:

- `AValidEpcIsUppercased`: `e28011700000021902c74370` da `E28011700000021902C74370`; valen `ABCD` y 124 caracteres.
- `AMalformedEpcIsRejected`: `null`, vacío, `ABC`, `ABCDE`, `GHIJ`, `" ABCD"`, `"ABCD\n"` y 128 caracteres.
- `RepeatedEpcsCountOnceInTheirFirstOrder`: `["bbbb", "AAAA", "BBBB"]` da `["BBBB", "AAAA"]`.

Cambio, en `RfidEpc`: `const int MinLength = 4`, `MaxLength = 124`, `GroupLength = 4`; `bool IsValid(string? value)`;
`string Normalize(string value)`, que lanza `ArgumentException` si no es válido; `IReadOnlyList<string> Distinct(IEnumerable<string>)`,
normalizados y ordinales. Sólo dígitos ASCII (`char.IsAsciiHexDigit`) y sin `Trim`.

**2. La entidad y la tabla** (CA-8, CA-12). Primero, en `WmsDbContextMappingTests`:

- `AnRfidTagIsOnePerTenantAndEpc`: `IX_rfid_tags_tenant_epc` es único sobre `tenant_id, epc`, y existe `CK_rfid_tags_epc`.
- `AddRfidTagsOnlyAddsItsTable`: `new AddRfidTags().UpOperations` son exactamente un `CreateTableOperation` de `rfid_tags` y un
  `CreateIndexOperation`.

Cambio: `RfidTag.Create(Guid id, Guid tenantId, string epc, Guid variantId, Guid assignedBy, DateTimeOffset now)` y
`void ReassignTo(Guid variantId, Guid assignedBy, DateTimeOffset now)`; `RfidTagModel`; el `DbSet`; y la migración, generada así:

```powershell
dotnet ef migrations add AddRfidTags --project src/Modules/Wms/Modules.Wms.Infrastructure --context WmsDbContext -o Persistence/Migrations
```

`TheModelHasNoChangesPendingAMigration` tiene que quedar en verde.

**3. El repositorio y el índice** (CA-9, último recurso). Primero, en `WmsUnitOfWorkTests`,
`TwoTagsWithTheSameEpcOutsideTheLockAreAConcurrencyConflict`: dos scopes agregan el mismo EPC del mismo tenant sin candado; el segundo
`SaveChangesAsync` lanza `RequestConcurrencyException`, y el mismo EPC en otro tenant sí guarda.

Cambio: `IRfidTagRepository` con `void AddRange(IEnumerable<RfidTag> tags)`,
`Task<IReadOnlyList<RfidTag>> ListForUpdateAsync(Guid tenantId, IReadOnlyCollection<string> epcs, CancellationToken ct)` (rastreadas; quien
las pide ya tiene el candado) y `Task<IReadOnlyList<RfidTag>> ListAsync(…)` (los mismos parámetros, sin rastreo); su registro en
`WmsInfrastructureExtensions`; y el `catch` de `RfidTagModel.TenantEpcIndex` en `WmsUnitOfWork`.

**4. Purga y retención** (CA-12). Primero:

- `WmsUserReferenceProbeTests.AnRfidTagAssignedByTheUserRetainsIt`: sin etiqueta es `false`; con una a nombre de su membresía, `true`.
- `WmsTenantDataPurgerTests`: `SeedEverythingAsync` y `SeedWitnessAsync` insertan una etiqueta cada uno con el **mismo** EPC, por SQL.
  `ThePurgeLeavesNoWmsRowOfTheTenantAndKeepsTheOtherOne` falla mientras falte el `DELETE`. No se agrega a `NotSeeded`.

Cambio: la rama `EXISTS` de la sonda; `new("wms", "rfid_tags")` en `Tables` y `DeleteInBatchesAsync("rfid_tags", tenantId, ["id"], …)`
junto a `identifiers`. `TenantDeletionCoverageTests` (Tenancy) exige la tabla declarada: córrela por nombre.

### Bloque 2: casos de uso

**5. Validadores** (CA-4, CA-5). Primero `RfidTagValidatorTests`, sobre los dos:

- `BetweenOneAndFiveHundredEpcs`: 0 y 501 fallan en `Epcs`; 1 y 500 pasan.
- `AMalformedEpcNamesItsPosition`: `["ABCD", "XYZ"]` falla en `Epcs[1]`; un elemento `null`, también.
- `MoreThanFiveHundredAnswersOneErrorOnly`: 501 mal formados dan un solo error.
- `AnAbsentListIsAnEmptyOne`: `From` con `Epcs` nulo falla en `Epcs`, sin excepción.

Cambio: `LookupRfidTagsRequest(IReadOnlyList<string>? Epcs)`;
`AssignRfidTagsRequest(Guid VariantId, IReadOnlyList<string>? Epcs, bool Reassign = false) : IIdempotentRequest`;
`LookupRfidTagsQuery(Guid TenantId, IReadOnlyList<string> Epcs)`;
`AssignRfidTagsCommand(Guid TenantId, Guid VariantId, IReadOnlyList<string> Epcs, bool Reassign)`, los dos con `From`; y `RfidEpcRules` con
`MaxPerRequest = 500`. El formato sólo se revisa si la cantidad es válida.

**6. Consultar** (CA-1). Primero `LookupRfidTagsHandlerTests`:

- `OnlyKnownTagsComeBackInTheOrderAsked`: se piden tres, una en minúsculas y repetida; salen las dos conocidas con producto, variante y código.
- `ATagOfAVariantGoneFromTheCatalogIsNotKnown`: no sale.
- `NothingKnownDoesNotAskTheCatalog`: lista vacía.
- `WithoutDocumentReadItIsDenied`: `RequestForbiddenException`.

Cambio: `RfidTagDto(string Epc, Guid VariantId, string ProductName, string VariantName, string Code)`,
`RfidTagLookupDto(IReadOnlyList<RfidTagDto> Items)`, `RfidTagDtoMapper.ToDto(RfidTag, WmsVariantSnapshot)` y `LookupRfidTagsHandler`.

**7. Asociar** (CA-2, CA-3, CA-10, CA-12). Primero `AssignRfidTagsHandlerTests`:

- `NewTagsAreAssignedWithWhoAndWhen`: 20 EPC dan `assigned = 20`; cada etiqueta queda con la membresía y la hora del reloj.
- `ARepeatedEpcCountsOnce`: `["aaaa", "AAAA"]` da `assigned = 1`.
- `TagsOfTheSameVariantAreUnchanged`: `unchanged` sube, conserva su autor y su hora, y no hay auditoría, pero sí recibo.
- `TagsOfAnotherVariantConflictAndTheRestAreSaved`: una nueva, una propia y una ajena dan 1, 1 y un conflicto con el nombre y el
  código de la **otra** variante; la ajena no cambia.
- `ReassignMovesThemAndLeavesNoConflicts`: `assigned` las cuenta, cambian variante, autor y hora, y `conflicts` llega vacío.
- `ATagOfAVariantGoneFromTheCatalogIsFree`: con `reassign=false` cambia, y se audita como reasignada.
- `TheAuditNamesEachPreviousVariant`: dos ajenas de variantes distintas y una nueva dan una fila `assigned` y dos `reassigned`, cada una
  con su `previousVariantId` y sus `epcs`.
- `AnUnknownVariantIsRejectedBeforeWriting`: `WmsDomainException` con `wms.profile.variant_unknown` y nada escrito.
- `WithoutReceiptPerformItIsDenied` y `WithoutAMembershipItIsDenied`: `RequestForbiddenException`.

Cambio: `RfidTagAssignmentDto(int Assigned, int Unchanged, IReadOnlyList<RfidTagDto> Conflicts)`, `RfidTagLock.KeyFor(Guid tenantId)`, las
constantes de auditoría y `AssignRfidTagsHandler`, según «Flujo».

### Bloque 3: API y contrato real

**8. Rutas** (CA-1, CA-2, CA-5). Primero `RfidTagRoutesTests.EachRouteAsksForItsPermission`: `POST /rfid-tags` con `wms.receipt.perform` y
`POST /rfid-tags/lookup` con `wms.document.read`.

Cambio: `RfidTagEndpoints.Map`, con `Accepts`, `Produces` y `ProducesProblem` (403 y 422 en las dos; 409, 412 y 428 en la escritura);
su llamada en `WmsEndpoints`; y los handlers en `WmsRegistration`.

**9. De punta a punta** en `RfidTagApiTests`, con `RentAsync()` y `SeedCallerMembershipAsync`. Estas pruebas ejercitan lo ya construido: si
una nace en verde, demuestra el RED quitando un momento la pieza que protege (el candado, el recibo, el filtro por tenant) y restáurala
con Edit.

- `TagsAreAssignedAndLookedUpWithTheirProduct` (CA-1, CA-2, CA-7): asocia dos, las consulta en minúsculas y `wms.stock_movements`,
  `wms.stock_balances`, `wms.serial_units`, `wms.identifiers` y `wms.handling_units` tienen las mismas filas que antes.
- `ReassignChangesTheProductAndAuditsThePreviousOne` (CA-3, CA-10): lo confirma `lookup`, y `audit.entries` trae `previousVariantId`.
- `BadRequestsAnswerTheirCode` (CA-5): lista vacía, 501 y EPC mal formado dan 422 `validation.failed` con `errors`; variante inventada, 422
  `wms.profile.variant_unknown`; sin llave, 428 `wms.idempotency_key_required`.
- `EachRouteNeedsItsPermission` (CA-5): 403 con el permiso de la otra ruta.
- `TheSameKeyAndBodyReplayWithoutWritingAgain` (CA-6): entre las dos, otra petición reasigna la etiqueta; la repetición devuelve la
  primera respuesta y no la devuelve a su variante. Con otro cuerpo, 409 `wms.idempotency_key_reused`.
- `TwoSimultaneousRequestsWithTheSameKeyAnswerTheSame` (CA-6): dos 200 iguales, un recibo y una fila de auditoría.
- `ASecondPhoneWaitsAndGetsTheTagAsAConflict` (CA-9): tras un `lookup` que calienta el host, un scope abre transacción, toma `RfidTagLock.KeyFor` y agrega el EPC a la variante A
  sin guardar; la petición HTTP para la variante B no ha terminado tras 500 ms; al guardar el scope, responde 200 con el EPC en
  `conflicts` y la variante A. Con la misma variante, `unchanged = 1`.
- `OverlappingBatchesInOppositeOrderNeverFail` (CA-9): los mismos 200 EPC, uno al derecho y otro al revés, a dos variantes en paralelo;
  las dos dan 200, `assigned` suma 200 y los conflictos suman 200.
- `AnotherTenantNeitherSeesNorClashesWithATag` (CA-11): el otro tenant no la ve en `lookup`, la asocia a su propia variante sin conflicto y
  la primera sigue igual. Con la ruta del primer tenant, 403 `authorization.denied`.

**10. Documentación.** `README.md` y `.claude/rules/wms.md`, en un commit `docs(wms):`. Sin prueba: no hay comportamiento.

**11. Cierre.** Build de `src/Api`, `Modules.Wms.UnitTests` completo, `WmsLayerTests`, las clases de integración tocadas, filtradas, y
`.\scripts\test-feature.ps1 -DryRun` leyendo sus avisos.

Cobertura:

| Criterio | Pasos |
| --- | --- |
| CA-1 | 6, 8, 9 |
| CA-2 | 7, 8, 9 |
| CA-3 | 7, 9 |
| CA-4 | 1, 5 |
| CA-5 | 5, 8, 9 |
| CA-6 | 9 |
| CA-7 | 9 |
| CA-8 | 2 |
| CA-9 | 3, 9 |
| CA-10 | 7, 9 |
| CA-11 | 3, 9 |
| CA-12 | 2, 4, 7 |

## Atajos prohibidos

- Guardar los EPC en `Identifier` o en `SerialUnit`.
- Atrapar la violación de unicidad y reintentar, o convertirla en `conflicts`, en vez de tomar el candado.
- Leer las etiquetas antes del candado, o tomar un candado por EPC.
- Guardar etiqueta por etiqueta, o consultar Catalog una vez por etiqueta.
- Validar el formato sólo en el endpoint, o repetir la regla en cada validador en vez de usar `RfidEpc`.
- Leer `catalog.*` por SQL desde el módulo: se usa `IWmsCatalogReader`.
- Escribir la migración a mano, o agregar `rfid_tags` a `NotSeeded` para que la prueba de purga pase.
- Omitir el recibo cuando nada cambió: el reintento dejaría de ser idempotente.
- Devolver sólo contadores en la auditoría: sin los EPC no se sabe qué etiqueta cambió.
- Probar la carrera sólo con `Task.WhenAll`: puede pasar sin candado. La prueba que manda es la que lo retiene.

## Lo que queda al criterio del implementador

- La forma interna de `RfidEpcRules` y de `RfidTagWorld`, y los textos de los mensajes de validación, en inglés como los vecinos.
- Usar LINQ o ciclos al clasificar, mientras se conserve el orden del cuerpo.
- Los valores de EPC y los nombres de producto de las pruebas.
- Dividir `RfidTagApiTests` en archivos parciales si crece.
- La redacción de `README.md` y de `.claude/rules/wms.md`, con el contenido que pide «Archivos».

Cualquier otro cambio de contrato, tabla, permiso o código de error no es criterio: se detiene y se informa.
