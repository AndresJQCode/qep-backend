# `/settings` por sección: una ruta y un etag por card — diseño (backend)

Fecha: 2026-11-30. Tarjeta: <https://trello.com/c/WYyytEeP> (`[backend]`). Tarjeta del frontend que espera:
<https://trello.com/c/RhFNOi02>. Spec del frontend (sólo referencia): `qep-frontend`, `develop`,
`docs/superpowers/specs/2026-11-29-settings-guardado-por-card-design.md`.

**Aprobado.** El owner aprobó el diseño el 2026-11-29 («ok, acepto tu propuesta…»). No hay decisiones pendientes:
las tres decisiones de implementación de la tarjeta se toman con la recomendación que trae.

## Pedido (copia literal de la tarjeta)

> **Qué y por qué.** La pantalla `/settings` del frontend mezcla dos modelos de guardado: «Identidad», «Región y
> formato» y «Clientes» comparten un solo `PUT /settings` con un botón al pie, y «Redondeo de precios» y «Envío por
> WhatsApp» guardan solas. El owner decidió (2026-11-29) que **cada card guarde sola**: cada una es un recurso con su
> ruta y su token de concurrencia. Hoy no se puede, porque el `If-Match` es la `Version` del agregado `Tenant`, que
> suben también el logo, suspender y reactivar: dos administradores que editan cards distintas chocan con un 412, y
> cada card tendría que reenviar campos que no muestra.

## Contrato aprobado (copia literal de la tarjeta)

> Todas bajo `/api/v1/tenants/{tenantId}/settings`, con `tenancy.settings.update`, y todas responden el
> `TenantSettingsResponse` completo, como el `PUT` de hoy.
>
> - `PUT /identity` — cuerpo `{ displayName }`.
> - `PUT /identity/logo` — cuerpo `{ fileId }`. `DELETE /identity/logo` — sin cuerpo. Mismo comportamiento que
>   `/logo` de hoy.
> - `PUT /regional` — cuerpo `{ country, timeZone, dateFormat, defaultCurrency, numberFormat, language? }`.
> - `PUT /customers` — cuerpo `{ personTypeRequirement?, customerFieldPolicy? }`.
> - Campo nuevo en `TenantSettingsResponse`: `sectionETags: { identity: string, regional: string, customers: string }`.
>   Cada valor es opaco para el frontend y sólo lleva caracteres `[A-Za-z0-9_-]`. El de `identity` cubre el nombre
>   **y** el logo.
> - Cada escritura exige `If-Match: "<etag de su sección>"`. Sin header: 428. Con uno que ya no es el vigente: 412
>   `concurrency.conflict`. **Un cambio en otra sección, suspender o reactivar no mueven el etag de ésta.**
> - Una clave opcional ausente (`language`, `personTypeRequirement`, `customerFieldPolicy`) conserva lo guardado,
>   como hoy.
> - Errores 422: los códigos de hoy, cada uno en la ruta de su sección (`tenancy.settings.display_name.invalid` en
>   `identity`; `…time_zone.invalid`, `…date_format.invalid`, `…default_currency.invalid`, `…number_format.invalid`,
>   `…country.invalid`, `…language.invalid` en `regional`; `…customer_field_policy.invalid` en `customers`). 403 sin
>   permiso.
> - Un `PUT` que no cambia nada responde 200 con los mismos etags.
> - Auditoría y eventos: los de hoy (`tenancy.settings.updated` con `changedFields`,
>   `TenantSettingsUpdatedDomainEvent`, los eventos del logo), sólo por los campos de la sección.
>
> **Lo que no cambia:** `GET /settings`, `PUT /settings`, `PUT`/`DELETE /settings/logo`, `version` en la respuesta y
> `/price-rounding`. El frontend desplegado los sigue usando hasta que salga el nuevo. `defaultCulture` no entra en
> ninguna sección: conserva su valor.

## Decisiones de implementación

1. **El etag es un hash del contenido de la sección, sin columnas ni migración** (recomendación de la tarjeta). Es
   `SHA-256` sobre el nombre de la sección y sus campos ya normalizados, separados por `U+001F`; se toman los
   primeros 16 bytes en base64url sin relleno (22 caracteres de `[A-Za-z0-9_-]`). Campos por sección:
   - `identity`: `DisplayName` y `LogoFileId` (vacío sin logo).
   - `regional`: `Country`, `TimeZone`, `DateFormat`, `DefaultCurrency`, `NumberFormat`, `Language`.
   - `customers`: `PersonTypeRequirement` y las cuatro banderas de `CustomerFieldPolicy`.

   Motivo: lo que no está en la sección no entra al hash, así que suspender, reactivar o tocar otra sección no lo
   mueve, sin contadores que mantener. Un contenido que vuelve a un valor anterior vuelve al etag anterior: es
   correcto, porque quien lo tenía vio exactamente ese contenido. La `Version` del agregado sigue subiendo igual
   (es el `If-Match` de las rutas viejas y el token de concurrencia de EF, que sigue frenando dos escrituras
   simultáneas en la base).
2. **`PUT /settings` y `PUT`/`DELETE /settings/logo` quedan intactos.** Se retiran con otra tarjeta cuando el
   frontend nuevo esté en producción.
3. **Nombres:** los de la tarjeta (`identity`, `regional`, `customers`, `sectionETags`), sin cambios.
4. **Cómo se aplica.** `Tenant` gana `UpdateIdentity`, `UpdateRegional` y `UpdateCustomerRequirements`, que llaman a
   `UpdateSettings` con los valores guardados de las demás secciones: `changedFields`, el evento y la auditoría
   salen solos con los campos de la sección. Los comandos del logo ganan un `ExpectedIdentityETag` opcional; con él
   se compara el etag de `identity` en vez de la `Version`, y el resto del handler (orden con Storage) no cambia.
5. **`If-Match` de sección.** Sin header o vacío: 428 `precondition.if_match_required` (el código de hoy). Acepta
   `"<etag>"` y `W/"<etag>"`. Cualquier otro valor (incluida una `version` numérica) no coincide: 412.
6. **`PUT /regional` exige** `country`, `timeZone`, `dateFormat`, `defaultCurrency` y `numberFormat` (validador:
   422 `validation.failed` con el mapa `errors`); sólo `language` es opcional. A diferencia del `PUT /settings`, no
   hay ventana de despliegue que cubrir: ningún frontend viejo llama a esta ruta.
7. **El header `ETag` de la respuesta** de las rutas nuevas sigue siendo la `version`, igual que el resto de
   `/settings`; el etag de cada sección viaja en `sectionETags`.

## Qué no cambia

`GET /settings` (sólo gana `sectionETags`), `PUT /settings`, `PUT`/`DELETE /settings/logo`, `version`, `ETag` del
header, `/price-rounding`, permisos y políticas (`tenancy.settings.update`), `defaultCulture`, la base de datos (sin
migración) y las referencias entre módulos.
