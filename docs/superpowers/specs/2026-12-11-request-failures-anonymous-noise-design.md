# Ruido anónimo en `platform.request_failures`: diseño

Tarjeta: <https://trello.com/c/kvG5tIz6> · Rama: `fix/request-failures-anonymous-noise` · Base: `develop` `cb720bfe1`

## 1. Qué y por qué

**Pedido (copia literal de lo esencial de la tarjeta, severidad alta):**

> - Cualquier POST/PUT/PATCH/DELETE anónimo que termine en 4xx/5xx escribe una fila en `platform.request_failures`, incluidos
>   un 404 a una ruta inventada o un 401 sin cookie. El tenant_id sale del path (lo controla quien llama). No hay
>   GlobalLimiter: amplificación de escritura gratis.
> - Arreglo propuesto: (1) No capturar fallas ANÓNIMAS (sin SubjectId / usuario no autenticado) con 401/404/405 fuera de las
>   rutas que ya se capturan a propósito. La línea del log estructurado se mantiene. (2) «Evaluar» un limitador global por IP
>   en Valkey para requests anónimos que mutan.

La retención periódica ya está en `develop` (`RequestFailurePurgeWorker`, 15 días, spec `2026-12-11-log-retention-design.md`)
y no es parte de esta tarjeta.

**Lo verificado en `develop` `cb720bfe1`:**

- `RequestFailureLoggingMiddleware` graba toda respuesta `>= 400` que pase `RequestFailureCapture.ShouldCapture`, y
  `ApiExceptionHandler.RecordAsync` llama al mismo `ShouldCapture(httpContext, status)` antes de escribir. Los dos caminos
  pasan por un solo punto de decisión.
- `ShouldCapture` sólo excluye los `GET`, los webhooks, el 401/429 de la API externa y de la tienda, y el 429 del formulario
  público de Soporte. Nada mira si hay un usuario autenticado.
- En producción (sin el stub) la defensa CSRF (`RequireCsrfHeaderMiddleware`) corre **antes** de `UseAuthentication` y
  responde 403 a todo request que muta sin `X-Qep-Client: web`. Así que el ruido más barato hoy no es el 404: es un `POST`
  sin ese header a cualquier ruta, que responde 403 y escribe fila. Con el header (gratis de agregar) el mismo request da 404
  (ruta inventada) o 401 (ruta protegida sin cookie).

**Criterios de aceptación:**

1. Un POST anónimo a una ruta inexistente (`/api/v1/tenants/{guid}/no-existe`) no deja fila en `platform.request_failures`.
   Vale con el stub (404) y con auth real sin `X-Qep-Client` (403 de CSRF).
2. Un POST/PUT/DELETE anónimo que responde 401 o 405 no deja fila.
3. Una falla de un usuario autenticado (p. ej. un 422 o un 404 de un recurso) sigue dejando fila. Una request con API key
   válida es autenticada: su 403/422/502 sigue dejando fila.
4. Las exclusiones existentes (webhooks, API externa, tienda, Soporte) siguen igual.
5. El log estructurado de esas requests se mantiene: no se pierde la línea de log, sólo la fila.
6. El filtro aplica igual al camino del middleware y al del manejador de excepciones.

Prototipo: no aplica
Necesidad: no aplica (tarjeta de la revisión del backend 2026-12-11)
Evidencia: ninguna (no cambia contrato HTTP ni UI)

Contrato HTTP: sin cambios. Ningún status, cuerpo ni header cambia; sólo deja de escribirse una fila.

## 2. Diseño

### D-1. Qué es «anónimo»

**Anónimo = `httpContext.User.Identity?.IsAuthenticated != true` en el momento de decidir.**

- **Sesión por cookie** (`SessionCookieAuthenticationHandler`): con cookie válida devuelve `Success` con una identidad de tipo
  `SessionCookie`; sin cookie o con una inválida, `NoResult`. `UseAuthentication` asigna `HttpContext.User` y no lo restaura al
  volver, así que el middleware (que está afuera) lo ve después de `await next`, y el manejador de excepciones también.
- **Stub de desarrollo** (`DevelopmentAuthenticationHandler`): con `X-Subject-Id` da una identidad autenticada; sin headers,
  `Fail` → anónimo. Es lo que usan las pruebas de integración del pool.
- **API key** (`ApiKeyAuthenticationHandler`): con clave válida, identidad autenticada del esquema `ApiKey` (lleva `qep_sub` =
  id de la clave). El grupo externo fija ese esquema en su política, y el evaluador de políticas de `UseAuthorization` asigna
  `HttpContext.User` al autenticar. Una request con API key válida **no** es anónima. La clave inválida da 401, ya excluido.
- **Tienda pública y formulario de Soporte**: no autentican un usuario (la tienda valida su clave compartida en un filtro de
  endpoint, `StorefrontKeyFilter`, que no toca `User`). Son anónimos.
- **CSRF y limitador**: corren antes de `UseAuthentication`. Lo que ellos rechacen llega siempre con `User` vacío: es anónimo
  aunque el navegador traiga una cookie válida (ver D-2, 403).

Se descarta usar `SubjectIdOf` (el claim `qep_sub`) como criterio: una identidad autenticada sin usuario QEP resuelto (stub con
un subject sin aprovisionar, alta en curso) pasó la autenticación y no es ruido gratis; y el criterio de la tarjeta es «usuario
no autenticado». `SubjectIdOf` sigue llenando la columna, sin cambios.

### D-2. Qué status se dejan de guardar cuando el llamador es anónimo

**401, 403, 404 y 405.** El resto (400, 409, 413, 415, 422, 429, 5xx) se sigue guardando.

- **401, 404, 405** (los de la tarjeta): los escribe la tubería (autenticación, enrutador) o un handler de una ruta pública
  (credenciales inválidas en `PasswordCredentials`, recurso público inexistente). En todos los casos quien llama elige la ruta y
  el resultado sin costo. El 401 de credenciales inválidas en una ruta anónima (login, sesión de una invitación mayorista) también
  sale: es fuerza bruta, y esas rutas ya tienen limitador por IP; la línea `Warning` de `ApiExceptionHandler` lo sigue mostrando.
- **403** (decisión de este spec): sin él, el criterio 1 no se cumple en producción, porque la defensa CSRF responde 403 antes
  de enrutar y antes de autenticar. Un 403 anónimo sólo puede venir de CSRF o de un handler de una ruta pública: la política de
  autorización con un anónimo responde 401 (challenge), nunca 403 (forbid). **Pérdida aceptada:** un usuario con sesión cuyo
  frontend no mande `X-Qep-Client` también es «anónimo» para el CSRF y su 403 deja de tener fila. Es un bug del frontend que
  rompe todas sus escrituras a la vez (se ve en la pantalla y en la telemetría web), no algo que haga falta reconstruir desde
  el log. Se descarta distinguirlo por la presencia de la cookie: quien manda ruido puede adjuntar cualquier cookie con ese
  nombre y el filtro dejaría de servir.
- **400, 413, 415 y 422** anónimos se siguen guardando: la autorización corre antes del binding y de leer el cuerpo, así que un
  anónimo sólo puede llegar a esos códigos en una ruta que acepta anónimos (login, registro, invitaciones, tienda, Soporte).
  Esas rutas ya llevan limitador por IP y su falla de formulario es justo lo que sirve para depurar «no me deja registrarme».
  Hoy hay pruebas que dependen de ese 422 anónimo (`InvitationAcceptanceApiTests.TheTokenNeverAppearsInAuditOrRequestLogs`).
- **429** se sigue guardando: el limitador corre antes de autenticar, así que todos sus rechazos son «anónimos», incluidos los de
  usuarios con sesión que llegaron a su cupo; quitarlos borraría el caso «no me deja guardar» de un usuario legítimo. Las
  superficies anónimas por diseño (externa, tienda, Soporte) ya excluyen su 429 por prefijo. El 429 anónimo de las demás rutas
  limitadas queda como observación para la tarjeta del limitador global (D-4).

### D-3. Dónde va el filtro

En `RequestFailureCapture.ShouldCapture`, como una condición más (`&& !IsAnonymousNoise(httpContext, statusCode)`), con un
método privado y su `<summary>` con el motivo (D-1, D-2). Es el único punto por el que pasan los dos caminos (criterio 6): el
manejador ya le pasa el status por parámetro, porque decide antes de ponerlo en la respuesta. No se toca la decisión de logging
de `ApiExceptionHandler` (criterio 5): `LogRequestFailure` (4000, `Warning`) y `LogNotFound` (4004, `Debug`) se escriben antes
de `RecordAsync` y no dependen de `ShouldCapture`. El camino del middleware no escribe hoy ninguna línea de log propia para
estas respuestas, y no se le agrega: una línea por request anónimo movería la amplificación de Postgres a Loki.

**Aplica a todas las rutas, sin excepción por prefijo, salvo los webhooks**, que ya se excluyen enteros. Las cuatro exclusiones
existentes quedan como están (criterio 4); en la tienda y en Soporte el filtro nuevo además deja de guardar sus 403/404/405
anónimos. Se descarta eximir esos prefijos: un `POST /api/v1/public/stores/x/no-existe` no tiene endpoint, así que tampoco
limitador, y la exención reabriría el agujero justo en las superficies públicas. Ninguna prueba ni spec depende de esas filas
(buscado en `tests/` por `request_failures`). Se registra como desviación visible en el cierre: «la tienda y Soporte dejan de
guardar sus 403/404/405 anónimos».

### D-4. El limitador global (punto 2 de la tarjeta): evaluado, fuera de esta rama

- **Cambia contrato:** respondería 429 donde hoy no hay ninguno (rutas anónimas sin política, rutas inexistentes). Las reglas
  piden decirlo y registrarlo, y no es lo que la tarjeta pide implementar (sólo evaluar).
- **No hay patrón en el repo:** `AddRateLimiter` sólo registra políticas por endpoint (`options.AddPolicy` con
  `Shared(httpContext).FixedWindow`); no existe `options.GlobalLimiter`. Una ruta inexistente no tiene endpoint, así que una
  política por endpoint no la alcanza: haría falta un `GlobalLimiter` (patrón nuevo, cambio de arquitectura).
- **El orden de la tubería lo complica:** `UseRateLimiter` va antes de CSRF y de `UseAuthentication`, así que un limitador global
  no sabe si el request es anónimo. Filtrar por «sin cookie» lo esquiva cualquiera; moverlo detrás de la autenticación cambia la
  partición de todas las políticas existentes.
- **Con D-2 el costo que queda es otro:** sin fila, el request anónimo cuesta CPU y una conexión, no una escritura. Eso se frena
  mejor en el borde (nginx `limit_req`, Cloudflare), que está en el repo de infraestructura, no acá.

Recomendación: tarjeta aparte si el owner la quiere, con el 429 anónimo de las rutas limitadas (D-2) como dato.

### Alternativas descartadas

- **Filtrar sólo en el middleware** (el camino corto: la condición en `InvokeAsync`). Deja el camino del manejador grabando el 401
  de credenciales inválidas y el 404 de recurso público, y rompe el criterio 6. Además duplica la regla cuando se quiera tocar.
- **Filtrar por ruta inexistente** (`GetEndpoint() is null`). No cubre el 401 de rutas protegidas ni el 403 de CSRF.
- **Un `GlobalLimiter`.** Ver D-4.

## 3. Código a imitar

- `RequestFailureCapture.ShouldCapture` (`src/Api/RequestFailureCapture.cs`): cada exclusión es una condición con un comentario
  de por qué y de qué spec sale. La nueva sigue la misma forma.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/RequestFailureCaptureTests.cs`: teorías sobre
  `ShouldCapture` con `DefaultHttpContext`, sin contenedores.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ApiExceptionLoggingTests.cs`: construye `ApiExceptionHandler` con
  un `ILogger` que captura y un `IProblemDetailsService` nulo, sin contenedores. Para el camino del manejador.
- `WebhookApiTests.AMissingOrInvalidSignatureIs401WithoutTouchingTheDatabase`: un request anónimo por el host del pool
  (`RentAsync`, `FactoryFor`) y `SELECT count(*) FROM platform.request_failures` = 0.
- `ExternalApiSurfaceTests.A403OnTheExternalApiWritesAFailureRow`: host propio con `WithRealAuthentication` y su comentario de una
  línea del motivo; control positivo de que la fila sí se escribe.
- Controles positivos antes de afirmar una ausencia: `ExternalApiEndToEndTests` («así que "no aparece" no es "no se escribió"»).

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED antes de GREEN y evidencia literal; no inventar; commits con `Session:` y
  `Co-Authored-By:`; comprobar la rama antes de commitear; no tocar `main`.
- `CLAUDE.md` § Verificación: el implementador corre build, unitarias y la integración **filtrada por el nombre** de sus pruebas;
  nunca `test-feature.ps1`. Kiri en Windows (`-e DOCKER_HOST=npipe://./pipe/kiri` en corridas a mano).
- `.claude/rules/pruebas-y-entorno-local.md`: Messaging usa el pool (`RentAsync()`); una prueba que deriva el host
  (`WithRealAuthentication`) va con host propio y un comentario de una línea del motivo. En modo stub no hay CSRF: el 403 de CSRF
  sólo se prueba con auth real.
- `.claude/rules/infra-valkey-sesiones.md`: una política nueva de ventana fija iría por `SharedRateLimitPartitions.FixedWindow`.
  No aplica en esta rama (D-4), se cita para la tarjeta aparte.
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición (UTF-8 sin BOM), nunca con `Set-Content`.
- Mensajes y comentarios en español colombiano, tuteando; los identificadores y códigos no se traducen.
- `docs/estado.md` no se toca en la rama (se actualiza en `develop` al mergear).

## 5. Archivos

| Archivo | Cambio |
| --- | --- |
| `src/Api/RequestFailureCapture.cs` | Condición nueva en `ShouldCapture` y método privado `IsAnonymousNoise` con su `<summary>` (D-1 a D-3). Actualizar el `<summary>` de `ShouldCapture` con una línea que lo nombre. |
| `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/RequestFailureCaptureTests.cs` | El ayudante `ShouldCapture` recibe si el llamador está autenticado. Teorías nuevas (paso 1). Los casos que hoy representan a un llamador legítimo (`AnInternal401IsStillCaptured`; 403/422/502 de `TheExternalApiOnlySkipsAnonymousNoise`) pasan a usar un principal autenticado. |
| `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ApiExceptionLoggingTests.cs` | Pruebas del camino del manejador (paso 2), con dobles del puerto `IRequestFailureLog` y de `IClock` en `RequestServices`. |
| `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/AnonymousRequestFailureNoiseTests.cs` (nuevo) | Punta a punta por HTTP (pasos 3 y 4). |
| `tests/Modules/Wholesale/Modules.Wholesale.IntegrationTests/InvitationAcceptanceApiTests.cs` | `TheEmailProofNeverAppearsInAuditOrRequestLogs` hoy espera la fila del 401 anónimo de «otro correo». Pasa a esperar la fila del 422 y ninguna del 401 (paso 5). |
| `README.md` | Una frase bajo «Pipeline HTTP», junto a «El middleware guarda cada fallo…»: los 401/403/404/405 de un llamador sin autenticar no se guardan. |

## 6. Pasos

Un solo bloque, un implementador. Cada paso con su commit (`test:` + `fix:` pueden ir juntos si el RED queda en el mensaje).

1. **Unitarias de `ShouldCapture` (RED por aserción, sin contenedores).** En `RequestFailureCaptureTests`:
   - `AnAnonymousCallerIsNotCapturedForAccessAndRoutingNoise` (teoría, `POST`/`PUT`/`DELETE` × 401/403/404/405, ruta
     `/api/v1/tenants/{guid}/no-existe`, `DefaultHttpContext` sin usuario): afirma `false`. Criterios 1 y 2.
   - `AnAuthenticatedCallerIsStillCapturedForTheSameStatuses` (misma teoría, `User` con `new ClaimsIdentity(claims, "Test")`):
     afirma `true`. Criterio 3.
   - `AnAnonymousCallerIsStillCapturedForFormAndServerFailures` (anónimo, 400/413/415/422/500): afirma `true`. D-2.
   - `AnAnonymousRateLimitIsStillCapturedOutsideTheExcludedSurfaces` (anónimo, 429, ruta interna): afirma `true`. D-2.
   - Las existentes (webhooks, externa, tienda por prefijo ordinal) siguen en verde con sus mismos valores esperados; los casos
     de llamador legítimo usan el principal autenticado. Criterio 4.
   RED: las dos primeras de anónimo dan `true`. GREEN: la condición en `ShouldCapture`.
2. **Camino del manejador (sin contenedores).** En `ApiExceptionLoggingTests`, con `RequestServices` que resuelve un doble de
   `IRequestFailureLog` que cuenta lo recibido y un `IClock` fijo:
   - `AnAnonymous401KeepsItsLogLineButWritesNoFailureRow`: `POST`, sin usuario, `RequestUnauthorizedException`. Afirma una
     entrada `Warning` con el código y cero filas recibidas. Criterios 5 y 6.
   - `AnAuthenticated401IsLoggedAndWritesAFailureRow`: igual con un principal autenticado. Afirma la entrada y una fila. Criterio 3.
   - `AnAnonymous404KeepsItsDebugLineButWritesNoFailureRow`: `ResourceNotFoundException`. Afirma la entrada `Debug` y cero filas.
   RED antes del paso 1 GREEN (o se escriben juntas y el RED es el de esta clase con el `ShouldCapture` viejo).
3. **Punta a punta con el stub (pool, `RentAsync`).** `AnonymousRequestFailureNoiseTests.AnonymousAccessAndRoutingNoiseWritesNoRow`:
   con un cliente sin headers, `POST /api/v1/tenants/{guid}/no-existe` → 404; un `POST` a una ruta protegida existente de
   Messaging → 401; `DELETE /health/live` → 405. Después, como control positivo, el mismo `POST` a `no-existe` con
   `CreateClient(factory, subject, tenant)` → 404 autenticado, y espera a que **su** fila exista (por `trace_id` del cuerpo o por
   `subject_id`). Afirma que esa fila existe y que no hay ninguna con `subject_id IS NULL`. Criterios 1, 2, 3 y 6 (middleware).
4. **Punta a punta con auth real (host propio, comentario de una línea del motivo).**
   `AnonymousRequestFailureNoiseTests.AnAnonymousPostWithoutTheClientHeaderIsRejectedByCsrfWithoutARow`: `POST
   /api/v1/tenants/{guid}/no-existe` sin `X-Qep-Client` → 403; con `X-Qep-Client: web` y sin cookie → 404. Afirma cero filas
   en `platform.request_failures`. Como control positivo puede reutilizar el patrón de `ExternalApiSurfaceTests` (una clave válida
   con su 403 que sí deja fila). Criterio 1 en producción.
5. **Ajuste de la prueba mayorista.** En `TheEmailProofNeverAppearsInAuditOrRequestLogs`, la espera de dos filas por `trace_id`
   pasa a: una fila para `withoutTermsTrace` (422 anónimo, D-2) y cero para `anotherEmailTrace` (401 anónimo). El conteo de fugas
   de `emailProof` queda igual. Criterio 2 por el camino del manejador.
6. **Documentación.** La frase del README (§5) y los `<summary>` de `RequestFailureCapture`.
7. **Verificación del implementador.** `dotnet build` de la solución; las unitarias y de manejador por nombre
   (`--filter "FullyQualifiedName~RequestFailureCaptureTests|FullyQualifiedName~ApiExceptionLoggingTests"`); las de integración
   filtradas por nombre: `AnonymousRequestFailureNoiseTests`, `TheEmailProofNeverAppearsInAuditOrRequestLogs`,
   `TheTokenNeverAppearsInAuditOrRequestLogs`, `ExternalApiSurfaceTests.A403OnTheExternalApiWritesAFailureRow`,
   `ExternalApiSurfaceTests.A401AndA429OnTheExternalApiWriteNoFailureRow` y `WebhookApiTests` (criterio 4). El gate no lo corre.

Cobertura de criterios: 1 → pasos 1, 3, 4 · 2 → pasos 1, 3, 5 · 3 → pasos 1, 2, 3 y las de la API externa del paso 7 · 4 → paso 1
y las existentes del paso 7 · 5 → paso 2 · 6 → pasos 2 y 3.

## 7. Atajos prohibidos

- Poner el filtro sólo en `RequestFailureLoggingMiddleware` o sólo en `ApiExceptionHandler`: va en `ShouldCapture`, el punto
  común (criterio 6).
- Quitar o bajar de nivel las líneas `LogRequestFailure`/`LogNotFound`, o agregarle al middleware una línea de log por request
  anónimo (D-3).
- Decidir «anónimo» por `qep_sub`, por la presencia de una cookie o de un header (D-1, D-2).
- Eximir por prefijo la tienda, Soporte o las invitaciones del filtro nuevo (D-3).
- Agregar un `GlobalLimiter` o una política de limitador en esta rama (D-4).
- Debilitar las pruebas existentes para que pasen: los casos de llamador legítimo pasan a un principal autenticado con el mismo
  valor esperado; la prueba mayorista cambia sólo la espera del 401 (paso 5). Ninguna se borra.
- Afirmar «cero filas» sin un control positivo en la misma prueba, o con un `Task.Delay` en lugar de esperar la fila del control.
- Editar `.cs` con `Set-Content`/`Out-File`, o tocar `docs/estado.md` en la rama.

## 8. Lo que queda al criterio del implementador

- El nombre exacto del método privado y si los status van en un `switch`/patrón `is … or …` o en un arreglo, siguiendo el estilo
  de `MutatingMethods`.
- La ruta protegida de Messaging del paso 3 y la forma del control positivo (por `trace_id` o por `subject_id`).
- Si el paso 4 reutiliza la fábrica de `ExternalApiSurfaceTests` o arma la suya con `WithRealAuthentication` de
  `MessagingApiHarness`.
- Si ajusta el texto de `DescriptionForStatus(403)`, que menciona la defensa CSRF (con el filtro, una fila de CSRF ya no se
  escribe). No es necesario: el texto no es contrato y cubre los otros 403.
