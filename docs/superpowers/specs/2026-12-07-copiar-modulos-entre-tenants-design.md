# Copiar los módulos activos de un tenant a otro desde la consola de operador

- Tarjeta: https://trello.com/c/fnch1xCo (`[backend]`). Rama `feature/copiar-modulos-tenant`.
- Contrato HTTP nuevo: no pide aprobación (CLAUDE.md, decisión del 2026-12-06); se nombra en el cierre.

## Pedido (copia literal; la descripción de la tarjeta está vacía)

> [backend] En la consola de la plataforma, quiero poder agregar funcionalidad de copiar los módulos que tiene activado un tenant a otro tenant

## Contexto verificado (rama `feature/copiar-modulos-tenant`, sobre `develop` 4f9f3553f)

- La consola prende y apaga módulos por lote: `POST …/operator/tenants/{targetTenantId}/modules/changes`
  (`src/Modules/Tenancy/Modules.Tenancy.Api/OperatorEndpoints.cs:35-41`), permiso `operator.modules.manage`, cuerpo
  `ChangeTenantModulesRequest(Changes, Reason, Note)` (`OperatorEndpoints.cs:242`).
- Su handler (`Modules.Tenancy.Application/ChangeTenantModules.cs`) es la receta que hay que repetir: doble capa
  `OperatorAuthorization.EnsureAuthorized` (:60, `OperatorAuthorization.cs:14-25`), candado del destino antes de leer
  (`BeginTenantChangeScopeAsync`, :66; `ITenancyUnitOfWork.cs:35`), `TenantModuleChangeBatch.Plan` (:78), fila nueva con
  origen `operator` (:89-90), una fila de `tenant_changes` por clave con un solo `batchId` (:101-103), auditoría
  `tenancy.tenant_modules.changed` (:108-119), `ITenantAccessVersion.BumpAsync` antes y después del commit (:123, :128),
  `ITenantModulesActivated` sólo con lo que pasó a activo (:131-138; siembra las plantillas de rol de `wms`) y el detalle
  del destino como respuesta (:141).
- `TenantModuleChangeBatch` es estricto (`Modules.Tenancy.Domain/TenantModuleChangeBatch.cs`): activar lo activo es
  `tenancy.modules.no_changes` (:60-65), una sola dirección por lote (:38-42), motivo según la dirección (:45-53;
  activar admite `contract`, `courtesy`, `correction`, `TenantChangeVocabulary.cs:37-38`) y consistencia de dependencias
  directas (:80-105). `TenantModuleGrantService.cs:42-52` ya resuelve «pedir sólo las que faltan» para no chocar con
  `no_changes`.
- Contratado ≠ efectivo: `TenantModuleSet.FromStored` (`TenantModuleSet.cs:33-46`) sólo da por efectivo un módulo con
  todas sus dependencias efectivas. El grafo vive en `TenantModuleKeys` (`TenantModuleKey.cs:148-186`).
- El detalle de la consola trae por módulo `Status` (contratado), `Enabled` (efectivo) y `HiddenInMenu`
  (`OperatorDtos.cs:49-51`); lo arma `OperatorTenantDetails.LoadAsync` desde `IOperatorTenantReader.FindAsync`
  (`OperatorTenantDetails.cs:10-16`, `IOperatorTenantReader.cs:17`), lectura sin candado.
- Esconder del menú es aparte, sólo `catalog` (`TenantModule.cs:57`), sin historial ni bump
  (`ChangeModuleMenuVisibility.cs:92`).
- Frontend (`qep-frontend`, rama `develop`, 13d1e1f3): la pantalla del tenant
  (`src/routes/_authenticated/operator/tenants/$targetTenantId/index.tsx`) calcula la cascada en el cliente
  (`utils/module-cascade.ts`) y confirma con `ModuleChangeDialog` + `change-confirmation-fields.tsx` (motivo y nota). El
  listado de tenants para elegir el origen ya existe (`hooks/use-operator-tenants.ts`, `GET …/operator/tenants?search=`).

**Por qué no basta con componer los endpoints que hay (regla BFF).** La pantalla tendría que pedir el detalle del origen,
saber que se copia el efectivo y no el contratado, restar lo que el destino ya tiene para no chocar con `no_changes` y
ordenar el lote. Es lógica de dominio en el cliente y cualquier error deja un lote que el backend rechaza. Un endpoint
propio además deja en la auditoría de dónde salió la copia.

## Semántica (decisiones técnicas, tomadas)

1. **Sólo agrega** (ver decisión de producto P1): se prende en el destino lo que el origen tiene **efectivo** y el destino
   no tiene activo. Nada se apaga en el destino.
2. **Se copia el efectivo (`Enabled`), no el contratado.** Es lo que ven los usuarios del origen, y es cerrado por
   dependencias: con eso el lote nunca falla por `inconsistent_dependencies` (toda dependencia de una clave copiada es
   efectiva en el origen, luego está en el lote o ya activa en el destino). Un par roto heredado del origen (D9) no viaja.
3. **Fuera del alcance:** visibilidad en el menú (P2), proveedores (`zenvia`), el interruptor de workspaces, roles,
   configuración y datos. Ninguno es «módulo activado».
4. **Un solo lote de activación** reusando `TenantModuleChangeBatch.Plan` con el motivo elegido: historial `kind = module`
   (ya existe, sin el riesgo de rollout de un `kind` nuevo), una fila por clave con un `batchId`, filas nuevas con origen
   `operator`, nota del operador tal cual.
5. **Candado sólo del destino**, tomado antes de leer nada; el origen se lee con `IOperatorTenantReader.FindAsync` dentro
   de la transacción, sin candado. Tomar los dos podría bloquearse en cruz (A→B y B→A a la vez); la copia es una foto del
   origen y eso basta.
6. **Auditoría** en la misma transacción, acción nueva `tenancy.tenant_modules.copied`, mismos detalles que la consola
   (`<clave>:<de>-><a>`, `reason:<motivo>`) más `source:<sourceTenantId>`. Bump de `ITenantAccessVersion` del destino antes
   y después del commit; el origen no se toca. `ITenantModulesActivated` después del commit con las claves prendidas.
7. **Vista previa** para el diálogo: la misma función de dominio la sirve, así la pantalla muestra exactamente lo que se
   va a prender.

## Contrato HTTP (todo bajo `/api/v1/tenants/{tenantId:guid}/operator`, tenant operador en la ruta)

**Nuevo — vista previa.** `GET /tenants/{targetTenantId:guid}/modules/copy-preview?sourceTenantId={guid}`, política
`operator.tenants.read` (existe). 200 con `OperatorModuleCopyPreviewDto` (nuevo):
`{ sourceTenantId, sourceDisplayName, toActivate: string[], alreadyActive: string[] }`, claves en el orden de
`TenantModuleKeys.All`. `toActivate` vacío es 200: la pantalla deshabilita «Copiar».

**Nuevo — copia.** `POST /tenants/{targetTenantId:guid}/modules/copy`, política `operator.modules.manage` (existe). Cuerpo
`CopyTenantModulesRequest` (nuevo), todo nullable como el resto de la consola:
`{ "sourceTenantId": "guid", "reason": "contract" | "courtesy" | "correction", "note": "…" | null }`. Sin `If-Match`
(igual que `modules/changes`). 200 con `OperatorTenantDetailDto` del destino (existe; la SPA reemplaza su caché).

**Errores** (los dos endpoints, salvo donde se dice):

| Status | `code` | Cuándo | ¿Existe? |
| --- | --- | --- | --- |
| 403 | `authorization.denied` | no es el tenant operador o falta el permiso; antes de buscar nada | sí |
| 404 | `tenancy.tenant.not_found` | el destino no existe | sí |
| 422 | `validation.failed` | `errors.sourceTenantId` (falta o igual al destino), `errors.reason` (sólo POST: falta o desconocido), `errors.note` (> 300) | sí (claves nuevas, forzadas en camelCase) |
| 422 | `tenancy.modules.copy_source_not_found` | el origen no existe (va en el cuerpo/query, por eso no es 404) | **nuevo** |
| 422 | `tenancy.modules.reason_not_allowed` | sólo POST: motivo de apagado (`nonpayment`, `cancellation`) | sí |
| 422 | `tenancy.modules.no_changes` | sólo POST: el destino ya tiene activo todo lo efectivo del origen; no escribe nada | sí |
| 400 | — | GUID mal formado o tipo JSON equivocado (binder) | sí |

`tenancy.modules.inconsistent_dependencies` no puede salir por la semántica 2; si saliera, es un defecto.

## Decisiones de producto

- **P1. ¿Copiar sólo agrega o además apaga en el destino lo que el origen no tiene?** El pedido dice «copiar los módulos
  que tiene activado […] a otro tenant»: habla de llevar los activos, no de igualar. Hay una lectura razonable y es la
  conservadora: **sólo agregar**. Igualar apagaría módulos del destino: sus usuarios pierden el acceso al instante (los
  datos no se borran y se revierte reactivando), y el historial quedaría con un motivo de apagado que nadie eligió. Si el
  owner quiere el espejo, se suma después como `mode` del mismo endpoint sin romper el contrato. **No es abierta.**
- **P2. ¿Copiar la visibilidad en el menú (`hiddenInMenu`)?** No es activación, sólo aplica a `catalog` y es un switch
  reversible de un clic. Recomendación: no copiarla. Equivocarse sólo esconde o muestra «Productos». **No es abierta.**

**Abiertas: ninguna.** El owner puede cambiar P1 o P2 con `CAMBIAR:` en la tarjeta.

## Plan de implementación (TDD: RED y GREEN con evidencia literal)

**Bloque 1 — dominio y aplicación (unitarias).**
1. `TenantModuleCopy.Plan(source, target)` en Domain: devuelve `ToActivate` y `AlreadyActive`. Pruebas: copia el efectivo
   y no el contratado (par roto excluido), excluye lo ya activo, respeta el orden de `All`, vacío si es subconjunto, nunca
   devuelve apagados.
2. `CopyTenantModulesCommand` + validador + handler. Pruebas: 403 antes del candado y de buscar; validador (origen
   ausente o igual al destino, motivo, nota) con las claves camelCase; candado del destino antes de leer; origen ausente
   → `copy_source_not_found`; vacío → `no_changes` sin escribir ni bump; caso feliz: filas `operator`, historial con un
   `batchId`, motivo y nota, auditoría `copied` con `source:`, bump antes y después del commit, activaciones sólo con lo
   prendido, respuesta = detalle del destino.
3. `GetModuleCopyPreviewQuery` + handler. Pruebas: 403, 404 del destino, `copy_source_not_found`, mismo tenant, listas.

**Bloque 2 — API, integración y documentación.**
4. Endpoints, `CopyTenantModulesRequest`, registro de los dos handlers y del validador en
   `QepServiceCollectionExtensions` (junto a :188-198).
5. Integración (`CopyTenantModulesApiTests`, filtrada por nombre): POST feliz contra Postgres (filas, `tenant_changes`,
   `audit.entries`), 403 desde un tenant no operador, 422 con el mapa `errors`, `no_changes`, y el GET de vista previa.
6. README § Consola de operador y la fila de la tabla de rutas (README.md:1529).

Archivos: `src/Modules/Tenancy/Modules.Tenancy.Domain/TenantModuleCopy.cs` (nuevo);
`Modules.Tenancy.Application/CopyTenantModules.cs` y `GetModuleCopyPreview.cs` (nuevos), `OperatorDtos.cs`;
`Modules.Tenancy.Api/OperatorEndpoints.cs`; `src/Bootstrapper/QepServiceCollectionExtensions.cs`;
`tests/Modules/Tenancy/Modules.Tenancy.UnitTests/{TenantModuleCopyTests,CopyTenantModulesHandlerTests,GetModuleCopyPreviewHandlerTests}.cs`;
`tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/CopyTenantModulesApiTests.cs`; `README.md`. Sin migración, sin
permiso nuevo, sin `kind` nuevo, sin referencias nuevas entre módulos.

## Criterios de aceptación

- Copiar de A a B deja activo en B todo lo efectivo de A, conserva lo que B ya tenía y no apaga nada.
- Un solo lote en el historial de B (`kind = module`, motivo y nota elegidos) y una entrada `tenancy.tenant_modules.copied`
  con `source:<A>`, todo en la misma transacción; A no cambia.
- Los permisos de B reflejan los módulos nuevos sin esperar la caché; al prender `wms` se siembran sus plantillas de rol.
- La vista previa y la copia coinciden en las claves; los errores son exactamente los de la tabla.

## Para la tarjeta `[frontend]`

En la pantalla del tenant (destino), una acción «Copiar módulos de otro tenant»: elegir el origen con el listado que ya
existe (excluyendo el propio), pedir la vista previa y mostrar `toActivate` (y `alreadyActive` como informativo),
deshabilitar la confirmación si `toActivate` está vacío, pedir motivo y nota con `change-confirmation-fields`, y con el
200 reemplazar la caché del detalle. Códigos nuevos para el diccionario: `tenancy.modules.copy_source_not_found`; reusa
`no_changes`, `reason_not_allowed` y `validation.failed` (campos `sourceTenantId`, `reason`, `note`). Sugerencia de UI:
prellenar la nota con el nombre del origen.

## Desviaciones y precisiones de la implementación

- Archivo no listado en «Archivos»: `Modules.Tenancy.Application/ModuleCopySource.cs`, la lectura del origen (y su
  `copy_source_not_found`) que comparten la vista previa y la copia. En las pruebas, `StepsOperatorTenantReader` se agregó a
  `OperatorTestDoubles.cs` para comprobar que el origen se lee después del candado.
- Los validadores no se registran uno por uno: entran con `AddValidatorsFromAssemblyContaining<UpdateTenantSettingsValidator>`
  (`QepServiceCollectionExtensions.cs`). Sólo se registran a mano los dos handlers. La vista previa tiene validador propio
  (`GetModuleCopyPreviewValidator`).
- `reason_not_allowed` sale sólo cuando hay algo que copiar: con el destino al día, `TenantModuleChangeBatch.Plan` responde
  `no_changes` antes de mirar el motivo.
- Contrato HTTP nuevo (no pide aprobación): `GET …/modules/copy-preview` y `POST …/modules/copy`, y el código
  `tenancy.modules.copy_source_not_found` (`Modules.Tenancy.Api/OperatorEndpoints.cs`, `Modules.Tenancy.Domain/TenantModuleCopy.cs`).
