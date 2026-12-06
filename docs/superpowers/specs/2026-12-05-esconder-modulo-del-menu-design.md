# Esconder un módulo del menú del tenant (por ahora sólo `catalog`)

- Tarjeta: https://trello.com/c/lWULWlin (`[backend]`), necesidad https://trello.com/c/zuosIgZX, habilita https://trello.com/c/phA02nVB.
- Contrato aprobado por el owner el 2026-12-05 en la necesidad. Este spec lo implementa sin desviarse: no pide aprobación.
- Rama `feature/catalog-menu-visibility`.

## Pedido (copia literal del contrato de la tarjeta)

> **Qué y por qué.** Guardar por tenant y módulo si su entrada se esconde del menú, exponerlo en los GET de módulos y dar al
> operador una ruta para cambiarlo. Un tenant distribuidor que sólo hace órdenes de compra no debe ver «Productos», pero
> `catalog` no se puede apagar porque `purchases` depende de él (`TenantModuleKeys.Dependencies`).
>
> - Datos: columna `tenancy.tenant_modules.hidden_in_menu boolean NOT NULL DEFAULT false` (migración aditiva; el `Up` no
>   borra nada). Entidad `TenantModule` con método para cambiarla.
> - `GET /api/v1/tenants/{tenantId}/modules`: `TenantModuleResponse` suma `hiddenInMenu: bool` al final; `false` cuando el
>   módulo no tiene fila.
> - `GET /api/v1/tenants/{tenantId}/operator/tenants/{targetTenantId}`: `OperatorTenantModuleDto` suma `HiddenInMenu` al
>   final (no mover el orden posicional).
> - `POST /api/v1/tenants/{tenantId}/operator/tenants/{targetTenantId}/modules/{moduleKey}/menu-visibility`, permiso
>   `operator.modules.manage`. Cuerpo `{ "hidden": bool }` requerido. Responde 200 con `OperatorTenantDetailDto`.
> - Errores: 422 `validation.failed` si falta `hidden` (mapa `errors`, campo `hidden`); 422
>   `tenancy.modules.menu_hiding_not_supported` si `moduleKey` no es `catalog`; 422
>   `tenancy.modules.menu_hiding_requires_active` si `hidden=true` y el módulo no tiene fila activa (`hidden=false` siempre
>   se acepta); 404 `tenancy.tenant.not_found` y 403 del operador, igual que las otras rutas de la consola.
> - Comportamiento: si `hidden` ya tiene ese valor, 200 sin escribir ni auditar. Cuando cambia, auditoría
>   `tenancy.module.menu_hidden` o `tenancy.module.menu_shown` en la misma transacción. Sin `tenant_changes` y sin
>   `ITenantAccessVersion.BumpAsync`.
> - Lo que no cambia: permisos, dependencias, `TenantModuleSet.IsEnabled` / estado efectivo, rutas de Catálogo, historial
>   de la consola.

## Diseño (verificado en el código, `develop` en `68a1b0b96`)

### Dominio

`TenantModule` (`Modules.Tenancy.Domain/TenantModule.cs`) suma `public bool HiddenInMenu { get; private set; }` (las filas
nuevas nacen en `false`) y `public bool ChangeMenuVisibility(bool hidden)`, que devuelve si cambió. La regla «sólo
`catalog`» y «esconder exige fila activa» viven en el dominio con `TenantDomainException` y sus dos códigos como constantes
públicas en `TenantModule`:

- `MenuHidingNotSupportedCode = "tenancy.modules.menu_hiding_not_supported"`, con `TenantModule.SupportsMenuHiding(key)`
  estático (`key == TenantModuleKeys.Catalog`; una sola lista `MenuHideableKeys` para que agregar otro módulo sea una línea).
- `MenuHidingRequiresActiveCode = "tenancy.modules.menu_hiding_requires_active"`: `ChangeMenuVisibility(true)` sobre una fila
  `Inactive` lanza. `false` nunca lanza.

### Persistencia

`TenancyDbContext.ConfigureTenantModule` mapea `HiddenInMenu` a `hidden_in_menu` con `HasDefaultValue(false)` (pods viejos
insertan sin la columna durante el rollout, igual que con `status`). Migración `AddTenantModuleHiddenInMenu`: el `Up` es sólo
`AddColumn<bool>(…, nullable: false, defaultValue: false)`; el `Down`, `DropColumn`. Las filas existentes quedan en `false`.

### Lecturas

- Consola: `TenantModuleState` suma `bool HiddenInMenu = false` al final; `OperatorTenantReader.FindAsync` lo proyecta;
  `OperatorTenantModuleDto` suma `bool HiddenInMenu` al final y `OperatorTenantDetails.From` pone `row?.HiddenInMenu ?? false`.
- `/modules`: `ITenantModules` tiene ~40 implementaciones de prueba, así que no se toca. Puerto nuevo en Application,
  `ITenantModuleMenuVisibility.ListHiddenAsync(Guid tenantId, CancellationToken) → IReadOnlySet<TenantModuleKey>` (las claves
  con fila y `hidden_in_menu = true`, sin mirar el estado: el GET devuelve lo guardado), implementado en Infrastructure
  (`TenantModuleMenuVisibility`, `AsNoTracking`, una consulta) y registrado en `TenancyInfrastructureExtensions`.
  `TenantModulesEndpoints.GetModulesAsync` lo pide y `TenantModulesResponse.From` recibe el conjunto;
  `TenantModuleResponse` suma `bool HiddenInMenu` al final. Sin tenant (stub de desarrollo), `false` en todos.

### Escritura

`ChangeModuleMenuVisibilityCommand(TenantId TenantId, TenantId TargetTenantId, string ModuleKey, bool? Hidden)` en
`Modules.Tenancy.Application/ChangeModuleMenuVisibility.cs`, mismo molde que `ChangeWorkspaceCreation.cs`:

1. `OperatorAuthorization.EnsureAuthorized(…, OperatorPermissions.ModulesManage, …)`.
2. Validador: `RuleFor(Hidden).NotNull().OverridePropertyName("hidden")` (en Tenancy las claves de `errors` salen en
   PascalCase si no se fuerza; el contrato dice `errors.hidden`).
3. `moduleKey` que no es `catalog` (incluida una clave desconocida) → `TenantDomainException(MenuHidingNotSupportedCode)`,
   antes de tomar el candado. Se compara el texto con `TenantModuleKeys.Catalog.Value`, sin `Parse` (una clave inventada no
   puede dar 500).
4. `BeginTenantChangeScopeAsync(target)`, `ITenantRepository.GetAsync` → 404 `tenancy.tenant.not_found`,
   `ITenantModuleRepository.ListByTenantAsync` y la fila de `catalog`.
5. Sin fila: `hidden=true` → `MenuHidingRequiresActiveCode`; `hidden=false` → nada que escribir.
6. Con fila: `ChangeMenuVisibility`. Si no cambió, no se guarda ni se audita. Si cambió, `IAuditRecorder.Record(target,
   subject, hidden ? "tenancy.module.menu_hidden" : "tenancy.module.menu_shown", "tenant", target, "success",
   ["module:catalog", "hidden_in_menu:<antes>-><después>"], now)`, `SaveChangesAsync` y commit.
7. Responde `OperatorTenantDetails.LoadAsync(…)`. Sin `tenant_changes` ni `BumpAsync`.

`OperatorEndpoints` suma `MapPost("/tenants/{targetTenantId:guid}/modules/{moduleKey}/menu-visibility")` con
`OperatorPermissions.ModulesManage` y `ChangeModuleMenuVisibilityRequest(bool? Hidden)`: nullable para que el campo ausente sea
422 del validador y no 400 del binder.

## Pruebas

- Unitarias (`Modules.Tenancy.UnitTests`): `TenantModuleTests` (nace en `false`, cambia y devuelve `true`, mismo valor
  devuelve `false`, esconder una inactiva lanza, mostrar una inactiva no lanza, `SupportsMenuHiding`), validador y handler
  (`ChangeModuleMenuVisibilityHandlerTests`: no `catalog` → código, sin fila + `true` → código, sin fila + `false` → 200 sin
  auditoría, mismo valor → sin guardar ni auditar, cambio → acción `menu_hidden`/`menu_shown`, tenant inexistente → 404,
  no operador → 403), y `TenantModulesResponse.From` con el conjunto escondido.
- Integración (`Modules.Tenancy.IntegrationTests`, filtradas por nombre): migración (columna con default `false`), punta a
  punta `POST … { "hidden": true }` → detalle y `GET /modules` con `hiddenInMenu: true` y `enabled: true`, cuerpo sin
  `hidden` → 422 `validation.failed` con `errors.hidden`, sin `operator.modules.manage` → 403, y repetir el valor no escribe
  una segunda fila de auditoría.
