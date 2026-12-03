# Columnas y orden de una tabla, guardados por usuario (empieza por pedidos) — diseño

Fecha: 2026-12-02. Tarjeta: <https://trello.com/c/oWS2TsrE>. Habilita: <https://trello.com/c/2lnc3Swa> (`[frontend]`).
Rama: `feature/identity-preferencias-tabla` (desde `develop` `57da3cdca`). Repo: `qep-backend`, módulo Identity y `src/Api`.

**Estado.** Aprobado por el owner el 2026-12-02, por chat: «Aprobado los tres», con P-1 y P-2 según la recomendación (contrato y
migración aprobados; lo guardado se queda al quitar a un miembro cuyo usuario se conserva). Agrega contrato HTTP. **Arquitectura: sin cambios** (mismo módulo, sin
referencias nuevas). **Permisos: ninguno nuevo. Migración: una, aditiva.**

## 1. Pedido

Decisión del owner, literal (2026-12-02, comentario en <https://trello.com/c/2lnc3Swa>):

> «CAMBIAR: La idea es que iniciemos con la tabla de orders, crear nueva api para guardar y qeu sobreviva al cierre de session»

De la tarjeta, literal:

> «El owner quiere que el orden y las columnas visibles de la tabla de `/orders` se guarden en el servidor, para que sobrevivan al
> cierre de sesión. Hoy viven sólo en el `localStorage` del navegador.»

## 2. Hallazgos del código

Backend en `57da3cdca`; el módulo Identity y `AuthPreferenceEndpoints` no cambiaron desde `b7ee65d4f`, el commit que leyó la tarjeta.
`Endpoints` = `src/Api/AuthPreferenceEndpoints.cs`; `Infra` = `src/Modules/Identity/Modules.Identity.Infrastructure`.

### Confirmado

- **H-1** `GET` y `PUT /api/v1/auth/preferences` exigen sesión, sin permiso de catálogo, sin auditoría, con el tenant tomado del claim
  (`Endpoints:30-45`, `:108-127`) y clave `(UserId, TenantId)` (`Infra/Persistence/IdentityDbContext.cs:86`). Sin tenant en el claim
  responden un 403 sin `code` (`Endpoints:133-136`).
- **H-2** `IExecutionContext.TenantId` lanza `InvalidOperationException` si falta el claim
  (`src/Bootstrapper/Authentication/HttpExecutionContext.cs:21` y `:28-35`), y `ApiExceptionHandler.cs:191-194` la convierte en
  `500 server.unexpected`. Por eso estas rutas leen el claim con `TryResolveScope`, no con `IExecutionContext`.
- **H-3** El claim de tenant sólo existe con una membresía activa (`ExternalClaimsTransformation.cs:104-121`).
- **H-4** `UserPreference` valida la forma del esquema de color, no el catálogo (`UserPreference.cs:26-32`).
- **H-5** El frontend (`develop` `e70c0e2f`) guarda lo que dice la tarjeta: ocho ids, sin `number`, y «Restablecer» borra la clave
  (`src/features/orders/utils/order-table-columns.ts`, `…-storage.ts`). Su lectura ya tolera ids desconocidos, retirados o faltantes.

### Lo que la tarjeta dice mal o deja a medias

- **E-1 `OrphanUserCleanupWorker` no limpia preferencias.** Sólo las nombra en un comentario: `user_preferences` cae por la FK
  `ON DELETE CASCADE` (`OrphanUserCleanupWorker.cs:46-47`; migración `20260818153515_AddUserPreferences`). Con la misma FK, la tabla
  nueva se limpia sola y el worker no cambia de lógica. Además, sólo borra a quien no deja huella en ningún módulo: quitar a un
  miembro no siempre borra sus filas (§ 5).
- **E-2 El patrón `^[a-zA-Z0-9_-]{1,32}$` acepta un salto de línea final en .NET.** `$` casa antes de un `\n` al final. El esquema de
  color se salva porque antes hace `Trim()` (`UserPreference.cs:145`). Aquí va `\z`.
- **E-3 «403 como en `/auth/preferences`» no siempre es 403.** Con el stub, sin `X-Tenant-Id` válido la respuesta es 401
  (`DevelopmentAuthenticationHandler.cs:31-36`).
- **E-4 El upsert de `/auth/preferences` no sirve de modelo.** Lee y luego inserta (`Infra/Persistence/UserPreferenceService.cs:53-89`):
  dos primeros `PUT` a la vez chocan contra la clave primaria y uno sale 500. No se corrige aquí; la tabla nueva usa `ON CONFLICT`.
- **E-5 (de la tarjeta de frontend) `null` no distingue «nunca eligió» de «restableció».** Si cada navegador sube su copia local
  cuando el servidor responde `null`, un «Restablecer» en el equipo A lo deshace el equipo B con su copia vieja. Se resuelve en el
  frontend (§ 8), sin cambiar este contrato.

## 3. Contrato (todo nuevo)

| Ruta | Headers | Cuerpo | Respuesta |
|---|---|---|---|
| `GET /api/v1/auth/preferences/tables/{table}` | cookie de sesión, `X-Tenant-Id` | — | `200 { "columns": [{ "id", "visible" }] }` o `200 { "columns": null }` |
| `PUT` a la misma ruta | los mismos y `X-Qep-Client: web` | `{ "columns": [{ "id", "visible" }] }` | `200`, lo guardado, con la forma del `GET` |
| `DELETE` a la misma ruta | los mismos y `X-Qep-Client: web` | — | `204`, también si no había nada |

```json
{ "columns": [{ "id": "client", "visible": true }, { "id": "date", "visible": false }] }
```

- **`{table}`**: sólo `orders`, exacto (`Orders` no vale).
- **`columns: null` en el `GET`**: no hay nada guardado. Es 200 y no 404, para que un 404 signifique sólo «backend viejo». El campo
  viaja siempre. El motivo queda escrito en el DTO.
- **`PUT`** reemplaza la lista entera y conserva el orden recibido. Repetirlo da lo mismo. No se recortan ni cambian mayúsculas.
  `columns: null` o ausente es 422, no un borrado: para restablecer existe `DELETE`.
- **Reglas de `columns`**: entre 1 y 50 elementos, ninguno `null`; `id` cumple `^[a-zA-Z0-9_-]{1,32}\z` y no se repite (comparación
  ordinal); `visible` es obligatorio. Todas ocultas es válido: `number` no viaja y siempre se ve. El backend no conoce el catálogo de
  columnas: un id bien formado que no exista se guarda y lo descarta el cliente.
- Sin `If-Match` ni `ETag`. Sin paginación.

### Errores

| Caso | Respuesta |
|---|---|
| Sin sesión (y stub sin `X-Subject-Id` o `X-Tenant-Id` válidos) | `401` |
| Sesión sin tenant activo: falta `X-Tenant-Id`, no es miembro o la membresía no está activa | `403` genérico, sin `code`, el mismo de `/auth/preferences` |
| `PUT` o `DELETE` sin `X-Qep-Client: web` | `403` del middleware CSRF, sin `code` (`RequireCsrfHeaderMiddleware.cs:80-92`) |
| `{table}` desconocida, en los tres métodos | `422 identity.preference.table.invalid` |
| `columns` inválido | `422 identity.preference.columns.invalid` |

Se revisa primero el tenant, luego la tabla y luego las columnas. Los 422 son `IdentityDomainException` por el mapeo central y **no
llevan `errors`** (D-6). Un JSON ilegible o con tipos equivocados (`"id": 5`) falla en el binder de minimal API, como hoy en
`PUT /auth/preferences`; no es parte del contrato. El parámetro del cuerpo es anulable (`null` o vacío llega como 422), y `id` y
`visible` también: sin eso, un `visible` ausente se guardaría como `false`.

### Tamaño

50 columnas con ids de 32 caracteres son unos 3 KB de JSON. El `PUT` lleva `RequestSizeLimitAttribute(16_384)`, como
`AiEndpoints.cs:72`. Es un tope que aplica Kestrel: el `TestServer` no lo ejerce, así que no lleva prueba. Con la lista cerrada de
tablas, hay como máximo una fila por usuario y tenant. Sin limitador propio, igual que `/auth/preferences`.

## 4. Almacenamiento y código

Tabla nueva `identity.user_table_preferences`:

| Columna | Tipo | Nota |
|---|---|---|
| `user_id` | `uuid not null` | FK a `identity.users(id)`, `ON DELETE CASCADE` |
| `tenant_id` | `uuid not null` | sin FK: `tenants` es de Tenancy, mismo criterio que `user_preferences` |
| `table_key` | `varchar(32) not null` | `table` es palabra reservada en SQL |
| `columns` | `jsonb not null` | `[{ "id", "visible" }]`; `jsonb` conserva el orden del arreglo |
| `updated_at` | `timestamptz not null` | `IClock.UtcNow` |

Clave primaria `(user_id, tenant_id, table_key)`. Sin más índices: todo acceso va por la clave completa.

- **Dominio:** `UserTablePreference`, con la lista cerrada de tablas, las reglas de § 3 y los dos códigos de error.
- **Application:** `IUserTablePreferenceService` con `GetAsync`, `SaveAsync` y `DeleteAsync`; todos reciben `userId`, `tenantId` y `table`.
- **Infrastructure:** el guardado es una sola sentencia `INSERT … ON CONFLICT (user_id, tenant_id, table_key) DO UPDATE`
  (precedente: `QuickReplyRepository.cs:39-45`) y el borrado un `DELETE` directo.
- **Api:** las tres rutas cuelgan del grupo de `AuthPreferenceEndpoints` y reutilizan `TryResolveScope` y `ForbidTenant`.

**Migración** `AddUserTablePreferences` (contexto `IdentityDbContext`): sólo `CREATE TABLE` con su FK. **Aditiva**, sin datos que
rellenar; los pods viejos la ignoran. Se genera con el factory de diseño. Entra por la migración de Identity que ya corre bajo
el candado de arranque. Sin hosted service ni singleton con estado: `MultiReplicaInventory` no cambia.

## 5. Comportamiento

- **Dos `PUT` a la vez:** ninguno falla; queda la lista completa del último que confirma, nunca una mezcla. Cada respuesta
  devuelve lo que guardó su petición.
- **`PUT` contra `DELETE`:** cada uno es una sentencia. Si el `DELETE` queda de último, no hay fila; si queda el `PUT`, está su lista. Los dos
  responden bien. El orden lo decide la base, no el clic: el cliente encadena sus propias escrituras.
- **Aislamiento:** usuario y tenant salen sólo de los claims; ni la ruta ni el cuerpo los nombran, así que no hay id ajeno que pedir.
  Todas las consultas filtran por ambos.
- **Cerrar sesión:** no toca esta tabla.
- **Borrado del usuario:** cascada de la FK. En `OrphanUserCleanupWorker` sólo se actualiza el comentario de la línea 47; no hay sonda
  (retendría al usuario por una preferencia visual) ni purgador.
- **Membresía suspendida, quitada o vencida:** pierde el claim y recibe 403. Si el usuario se conserva, la fila también, como
  `user_preferences` hoy, y reaparece si vuelve a ese tenant con el mismo usuario (P-2).
- **Carrera con el borrado del usuario:** un `PUT` que ya pasó la autenticación puede chocar con la FK y salir 500, igual que hoy en
  `/auth/preferences`. Se acepta: esa persona ya no tiene membresía.
- **Stub de desarrollo:** funciona con `X-Subject-Id` y `X-Tenant-Id`, sin CSRF (`Program.cs:319-322`). El sujeto tiene que existir en
  `identity.users`: si no, el `PUT` sale 500 por la FK (`GET` y `DELETE` no). Un tenant con fila y no activo sí da 403 con el stub.

## 6. Qué no cambia

`GET` y `PUT /auth/preferences` (forma, códigos y upsert), `GET /auth/me`, `GET /orders`, `user_preferences`, el catálogo de permisos y
los roles, CORS (ya permite `PUT`, `DELETE` y los dos headers), el outbox y la auditoría. El tema, el sonido y el idioma no se mueven.
Fuera de alcance: otras tablas, anchos, filtros, orden de filas, una preferencia por defecto del tenant y qep-android.

## 7. Decisiones

**Ya tomadas por el owner** (§ 1): se guarda en el servidor, con una API nueva, se empieza por pedidos y sobrevive al cierre de sesión.

**De diseño** (quedan con la aprobación de P-1):

| | Recomendación | Alternativa descartada |
|---|---|---|
| D-1 | Tabla propia con `jsonb` | Sumar campos a `user_preferences`: mezcla dos `PUT` con reglas distintas y cada tabla nueva pide migración |
| D-2 | Validar la forma del id, hasta 50 | Catálogo en el backend: cada columna nueva del frontend pediría un despliegue |
| D-3 | `{table}` en lista cerrada, sólo `orders` | Texto libre: filas sin tope por usuario. El costo es un despliegue, sin migración, por tabla nueva |
| D-4 | Gana la última escritura, con `ON CONFLICT` | `If-Match`: obliga a resolver conflictos por una preferencia visual |
| D-5 | Tenant desde el claim, sin `{tenantId}` en la ruta | `/tenants/{tenantId}/…`: se aparta del recurso hermano sin ganar aislamiento |
| D-6 | 422 con código de dominio, sin `errors` | Validador de FluentValidation: es para texto libre de un formulario; aquí no hay input que marcar y `/auth/preferences` tampoco lo usa |

**Pendientes del owner:**

- **P-1 Aprobar el contrato de § 3 y la migración de § 4.** Recomendación: aprobar.
- **P-2 ¿Qué pasa con lo guardado al quitar a un miembro cuyo usuario se conserva?** Recomendación: se queda, como el tema y el
  idioma; son ids de columna, no datos de clientes. Alternativa: borrarlo al consumir `tenancy.membership-removed.v1`, que suma un
  consumidor y trata distinto a dos preferencias hermanas.

## 8. Pruebas y despliegue

TDD, RED antes que GREEN.

- **Unitarias** (`Modules.Identity.UnitTests`): tabla desconocida y con otra caja; lista `null`, vacía, de 50 y de 51; elemento `null`;
  id repetido, vacío, de 33, con espacio, con tilde y con `\n` final; `visible` ausente; todas ocultas; orden conservado.
- **Integración con stub** (clase nueva en `Modules.Identity.IntegrationTests`): `GET` sin nada da 200 con `columns: null`; `PUT` y `GET`
  conservan orden y ocultas; `PUT` repetido y reemplazo; `DELETE` con y sin fila; aislamiento por tenant y por usuario, también en el `DELETE`;
  los dos códigos 422 (la tabla, en los tres métodos); cuerpo vacío y `columns: null` dan 422 y no borran; varios `PUT`
  simultáneos sobre una fila inexistente responden todos 200; `PUT` y `DELETE` simultáneos no dan 5xx; 401 sin sesión;
  `PUT /auth/preferences` no toca esta tabla, ni al revés.
- **Integración con sesión real** (`PasswordAuthApiHarness`): sobrevive a cerrar sesión y volver a entrar; 403 sin `X-Tenant-Id` y con un
  tenant ajeno, nunca 500; 403 sin `X-Qep-Client` en `PUT` y `DELETE`.
- **`OrphanUserCleanupTests`:** borrar al usuario borra su fila. Hoy ninguna prueba de esa clase cubre la cascada de preferencias.
- **Gate:** `.\scripts\test-feature.ps1`, lo corre quien cierra la rama. No se espera ningún aviso «Requiere autorización del owner».

**Orden de despliegue:** backend primero, con la migración al arrancar; frontend después. Durante el rollout, un pod viejo responde
404: el frontend se queda con su copia local y no la borra. Reversa: volver a la imagen anterior; la tabla queda sin uso y no se corre
el `Down`, que perdería lo guardado. README: las tres rutas junto a `/auth/preferences`.

**Para la tarjeta de frontend:** (1) subir la copia local **una sola vez por navegador**, con marca propia, y no cada vez que llegue
`null`; aun así, un navegador que nunca la subió puede reponer una elección vieja una vez. (2) Encadenar las escrituras, porque
arrastrar y ocultar rápido puede llegar desordenado. (3) El contrato no lleva `version`: la respuesta pasa por la misma
tolerancia de `parseOrderColumns`, que hoy exige `version: 1`.

## 9. Qué verifiqué y qué supongo

- **Leído en el código:** § 2, los 403, los topes, el CORS, la configuración del stub y los precedentes citados. No compilé ni corrí nada.
- **Supuesto, sin ejecutar:** el comportamiento de `\z` frente a `$`, el del binder con cuerpo anulable y las carreras de § 5, que salen
  de la semántica de .NET y PostgreSQL; las pruebas de § 8 los fijan. Los 3 KB son un cálculo a mano.
- **No revisado:** qué versión corre en producción, ni si hay filas de prueba o copias de la base que deban conocer la tabla nueva.

Risk: bajo. Tabla y rutas nuevas, aditivas, sin permisos ni datos sensibles; lo más delicado es el aislamiento por usuario y tenant, que
sale de los claims ya verificados y se cubre con pruebas. El riesgo funcional está en el frontend: subir una copia local vieja (E-5).
