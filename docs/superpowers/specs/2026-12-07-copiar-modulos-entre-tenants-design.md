# Copiar los módulos activos de un tenant a otro desde la consola de operador

- Tarjeta: https://trello.com/c/fnch1xCo (`[backend]`). Rama `feature/copiar-modulos-tenant`.
- Contrato HTTP nuevo: no pide aprobación (CLAUDE.md, decisión del 2026-12-06); se nombra en el cierre.

## Pedido (copia literal; la descripción de la tarjeta está vacía)

> [backend] En la consola de la plataforma, quiero poder agregar funcionalidad de copiar los módulos que tiene activado un tenant a otro tenant

Comentario del owner en la tarjeta (copia literal), que cambia la primera versión de este spec («sólo agrega»):

> cambiar: clona los módulo, apaga o enciende para que quede los dos tenants igual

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

## Semántica

1. **Espejo** (decisión del owner, P1): después de copiar, las claves `Active` del destino son las claves **efectivas**
   (`Enabled`) del origen. Activar = efectivas(origen) − activas(destino). Apagar = activas(destino, incluidas las de pares
   rotos, no efectivas) − efectivas(origen).
2. **Se copia el efectivo (`Enabled`), no el contratado.** Es lo que ven los usuarios del origen, y es cerrado por
   dependencias: ni el lote de activación ni el de apagado que le sigue pueden fallar por `inconsistent_dependencies`. Un par
   roto heredado del origen (D9) no viaja.
3. **Fuera del alcance:** visibilidad en el menú (P2), proveedores (`zenvia`), el interruptor de workspaces, roles,
   configuración y datos. Ninguno es «módulo activado».
4. **Dos lotes de `TenantModuleChangeBatch.Plan` en una transacción:** primero las activaciones y, sobre el estado que
   dejan, los apagados; un lote vacío no se planea. Historial `kind = module` con **un solo `batchId`** y cada fila con el
   motivo de su dirección; filas nuevas con origen `operator`, apagadas con `row.Deactivate`, nota del operador tal cual.
   `ITenantModulesActivated` sólo recibe lo prendido.
5. **Candado sólo del destino**, tomado antes de leer nada; el origen se lee con `IOperatorTenantReader.FindAsync` dentro
   de la transacción, sin candado. Tomar los dos podría bloquearse en cruz (A→B y B→A a la vez); la copia es una foto del
   origen y eso basta.
6. **Auditoría** en la misma transacción, acción nueva `tenancy.tenant_modules.copied`: `<clave>:<de>-><a>` por cada cambio,
   `activationReason:<motivo>` y `deactivationReason:<motivo>` según las direcciones que hubo, y `source:<sourceTenantId>`.
   Bump de `ITenantAccessVersion` del destino antes y después del commit; el origen no se toca.
7. **Vista previa** para el diálogo: la misma función de dominio la sirve, así la pantalla muestra exactamente lo que se
   va a prender y a apagar.

## Contrato HTTP (todo bajo `/api/v1/tenants/{tenantId:guid}/operator`, tenant operador en la ruta)

**Nuevo — vista previa.** `GET /tenants/{targetTenantId:guid}/modules/copy-preview?sourceTenantId={guid}`, política
`operator.tenants.read` (existe). 200 con `OperatorModuleCopyPreviewDto` (nuevo):
`{ sourceTenantId, sourceDisplayName, toActivate: string[], toDeactivate: string[], unchanged: string[] }`, claves en el orden
de `TenantModuleKeys.All`; `unchanged` son las activas del destino que se conservan. `toActivate` y `toDeactivate` vacíos es
200: la pantalla deshabilita «Copiar».

**Nuevo — copia.** `POST /tenants/{targetTenantId:guid}/modules/copy`, política `operator.modules.manage` (existe). Cuerpo
`CopyTenantModulesRequest` (nuevo), todo nullable como el resto de la consola:
`{ "sourceTenantId": "guid", "activationReason": "contract" | "courtesy" | "correction",
"deactivationReason": "nonpayment" | "cancellation" | "correction", "note": "…" | null }`. Cada motivo es obligatorio **sólo
si hay cambios en su dirección**; si no los hay, un motivo conocido se ignora. Sin `If-Match` (igual que `modules/changes`).
200 con `OperatorTenantDetailDto` del destino (existe; la SPA reemplaza su caché).

**Errores** (los dos endpoints, salvo donde se dice):

| Status | `code` | Cuándo | ¿Existe? |
| --- | --- | --- | --- |
| 403 | `authorization.denied` | no es el tenant operador o falta el permiso; antes de buscar nada | sí |
| 404 | `tenancy.tenant.not_found` | el destino no existe | sí |
| 422 | `validation.failed` | `errors.sourceTenantId` (falta o igual al destino), `errors.note` (> 300) y, sólo POST, `errors.activationReason` / `errors.deactivationReason` (texto desconocido, o falta y hay cambios en esa dirección) | sí (claves nuevas, forzadas en camelCase) |
| 422 | `tenancy.modules.copy_source_not_found` | el origen no existe (va en el cuerpo/query, por eso no es 404) | **nuevo** |
| 422 | `tenancy.modules.reason_not_allowed` | sólo POST: motivo de la otra dirección, en una dirección con cambios | sí |
| 422 | `tenancy.modules.no_changes` | sólo POST: no hay nada que prender ni apagar; no escribe nada | sí |
| 400 | — | GUID mal formado o tipo JSON equivocado (binder) | sí |

`tenancy.modules.inconsistent_dependencies` no puede salir por la semántica 2; si saliera, es un defecto.

## Decisiones de producto

- **P1. ¿Copiar sólo agrega o además apaga en el destino lo que el origen no tiene?** **Decidida por el owner:** «cambiar:
  clona los módulo, apaga o enciende para que quede los dos tenants igual». Es espejo.
- **P2. ¿Copiar la visibilidad en el menú (`hiddenInMenu`)?** No es activación, sólo aplica a `catalog` y es un switch
  reversible de un clic. No se copia. El owner puede cambiarlo con `CAMBIAR:` en la tarjeta.

**Pendiente (no bloquea el contrato de la copia):** `GET …/history` expone un solo `reason` por lote
(`OperatorHistoryBatchDto`) y `OperatorHistoryChangeDto` no lleva motivo. En un lote que prende y apaga, el historial
muestra el motivo de la primera fila (orden de `TenantModuleKeys.All`); el de la otra dirección queda en la base y en la
auditoría, pero no en la pantalla. Opciones: agregar `reason` por cambio al historial, o dejarlo así.

## Plan de implementación (TDD: RED y GREEN con evidencia literal)

**Bloque 1 — dominio y aplicación (unitarias).** `TenantModuleCopy.Plan(source, target)` (`ToActivate`, `ToDeactivate`,
`Unchanged`), `CopyTenantModulesCommand` con validador y handler, y `GetModuleCopyPreviewQuery` con handler.

**Bloque 2 — API, integración y documentación.** Endpoints, `CopyTenantModulesRequest`, registro de los dos handlers,
`CopyTenantModulesApiTests` (filtrada por nombre) y README § Consola de operador con la fila de la tabla de rutas.

Archivos: `src/Modules/Tenancy/Modules.Tenancy.Domain/TenantModuleCopy.cs` (nuevo);
`Modules.Tenancy.Application/CopyTenantModules.cs`, `GetModuleCopyPreview.cs` y `ModuleCopySource.cs` (nuevos),
`OperatorDtos.cs`, `ListTenantHistory.cs` (sólo un comentario); `Modules.Tenancy.Api/OperatorEndpoints.cs`;
`src/Bootstrapper/QepServiceCollectionExtensions.cs`;
`tests/Modules/Tenancy/Modules.Tenancy.UnitTests/{TenantModuleCopyTests,CopyTenantModulesHandlerTests,GetModuleCopyPreviewHandlerTests,OperatorTestDoubles}.cs`;
`tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/CopyTenantModulesApiTests.cs`; `README.md`. Sin migración, sin
permiso nuevo, sin `kind` nuevo, sin referencias nuevas entre módulos.

## Criterios de aceptación

- Copiar de A a B deja activas en B exactamente las claves efectivas de A: prende lo que falta y apaga lo que sobra.
- Un solo lote en el historial de B (`kind = module`, un `batchId`, motivo de cada dirección y nota) y una entrada
  `tenancy.tenant_modules.copied` con `source:<A>`, todo en la misma transacción; A no cambia.
- Los permisos de B reflejan los módulos nuevos y apagados sin esperar la caché; al prender `wms` se siembran sus plantillas
  de rol.
- La vista previa y la copia coinciden en las claves; los errores son exactamente los de la tabla.

## Para la tarjeta `[frontend]`

En la pantalla del tenant (destino), una acción «Copiar módulos de otro tenant»: elegir el origen con el listado que ya
existe (excluyendo el propio), pedir la vista previa y mostrar `toActivate`, **`toDeactivate` destacado como lo que sus
usuarios van a perder** y `unchanged` como informativo; deshabilitar la confirmación si `toActivate` y `toDeactivate` están
vacíos. Pedir el motivo de activación sólo si `toActivate` no está vacío y el de apagado sólo si `toDeactivate` no está vacío
(cada uno con su lista), más la nota; con el 200, reemplazar la caché del detalle. Códigos nuevos para el diccionario:
`tenancy.modules.copy_source_not_found`; reusa `no_changes`, `reason_not_allowed` y `validation.failed` (campos
`sourceTenantId`, `activationReason`, `deactivationReason`, `note`). Un lote del historial puede mezclar prendidos y apagados.
Sugerencia de UI: prellenar la nota con el nombre del origen.

## Desviaciones y precisiones de la implementación

- La primera versión («sólo agrega», un solo `reason`) se reemplazó por la semántica espejo antes del merge, por el comentario
  del owner.
- Archivo que no estaba en el plan: `Modules.Tenancy.Application/ModuleCopySource.cs`, la lectura del origen (y su
  `copy_source_not_found`) que comparten la vista previa y la copia. En las pruebas, `StepsOperatorTenantReader` se agregó a
  `OperatorTestDoubles.cs` para comprobar que el origen se lee después del candado.
- Los validadores no se registran uno por uno: entran con `AddValidatorsFromAssemblyContaining<UpdateTenantSettingsValidator>`
  (`QepServiceCollectionExtensions.cs`). Sólo se registran a mano los dos handlers.
- El motivo faltante lo decide el handler (después de leer los dos tenants), no el validador. Con los dos tenants iguales la
  respuesta es `no_changes` aunque no se mande ningún motivo.
- Contrato HTTP nuevo (no pide aprobación): `GET …/modules/copy-preview` y `POST …/modules/copy`, y el código
  `tenancy.modules.copy_source_not_found` (`Modules.Tenancy.Api/OperatorEndpoints.cs`, `Modules.Tenancy.Domain/TenantModuleCopy.cs`).
