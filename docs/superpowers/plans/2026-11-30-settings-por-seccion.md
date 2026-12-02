# Plan: `/settings` por sección

Spec: [`2026-11-30-settings-por-seccion-design.md`](../specs/2026-11-30-settings-por-seccion-design.md). Tarjeta:
<https://trello.com/c/WYyytEeP>. Rama `feat/settings-por-seccion`. Un commit por tarea; TDD (RED antes de GREEN).

Las pruebas de integración van en `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantSettingsSectionsApiTests.cs`
(clase nueva, `SharedTenancyHost` y `RentAsync()` donde se lee la base), y se corren filtradas por esa clase.

## Tarea 1 — Etag por sección

- `Modules.Tenancy.Application/TenantSettingsSectionETags.cs`: `TenantSettingsSection` (`Identity`, `Regional`,
  `Customers`) y `TenantSettingsSectionETags.Of(tenant, section)` / `All(tenant)`.
- `TenantSettingsDto` y `TenantSettingsResponse` ganan `SectionETags` (`identity`, `regional`, `customers`).
- Unitarias (`TenantSettingsSectionETagsTests`): formato `[A-Za-z0-9_-]`, estable; cada sección cambia sólo con
  sus campos; logo mueve `identity`; suspender/reactivar no mueven ninguno; `defaultCulture` no mueve ninguno.
- Integración: `GetReturnsTheThreeSectionETags`.

## Tarea 2 — Dominio por sección

- `Tenant.UpdateIdentity`, `Tenant.UpdateRegional`, `Tenant.UpdateCustomerRequirements` sobre `UpdateSettings`.
- Unitarias (`TenantSettingsSectionsTests`): cada una cambia sólo sus campos, `ChangedFields` sólo de la sección, sin
  cambios devuelve `false` y no sube la versión; claves opcionales nulas conservan lo guardado.

## Tarea 3 — Comandos y handlers de sección

- `UpdateTenantSettingsSections.cs`: `UpdateTenantIdentityCommand`, `UpdateTenantRegionalSettingsCommand`,
  `UpdateTenantCustomerRequirementsCommand`, con validador y handler cada uno; registro en
  `QepServiceCollectionExtensions`.
- Logo: `ExpectedIdentityETag` opcional en `SetTenantLogoCommand` y `RemoveTenantLogoCommand`.
- Unitarias (`TenantSettingsSectionHandlerTests`, validadores): etag viejo → `concurrency.conflict` sin commit;
  etag vigente → cambia, audita `tenancy.settings.updated` sólo con los campos de la sección y escribe el evento;
  sin cambios → sin commit ni auditoría; otro tenant → 403; logo con etag de `identity`.

## Tarea 4 — Endpoints

- `PUT /identity`, `PUT|DELETE /identity/logo`, `PUT /regional`, `PUT /customers` en `TenantSettingsEndpoints`;
  `IfMatchHeader.RequireETag`.
- Integración (`TenantSettingsSectionsApiTests`): 428 sin header, 412 con etag viejo, 200 y etags; cambio en una
  sección no mueve las otras; logo mueve `identity` y no `regional`; un PUT sin cambios → mismos etags y sin
  outbox; claves opcionales ausentes conservan; 422 por sección; 403 otro tenant y sin permiso; auditoría sólo con
  los campos de la sección; `PUT /settings` sigue con `version`.
