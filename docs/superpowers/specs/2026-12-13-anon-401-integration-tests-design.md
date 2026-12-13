# Dos pruebas de integración esperan 415/404 donde la política de respaldo responde 401

Tarjeta: Trello `CjVdx6ac` (<https://trello.com/c/CjVdx6ac>), «[backend] Bug: dos pruebas de integración fallan en develop
con 401 (registro con text/plain y pedido del comprador con id no GUID)». Rama: `fix/anon-401-integration-tests`. Sin
Necesidad ni Prototipo. Sólo pruebas: no cambia código de producción, ni contratos HTTP, ni migraciones.

## 1. Qué y por qué

Pedido literal de la tarjeta:

> Qué falla, visto en `develop` `255373258` (2026-12-12) y en la rama de la tarjeta https://trello.com/c/yuwe8OiS:
> - `Modules.Identity.IntegrationTests.PasswordAuthApiTests.RegisterWithANonJsonContentTypeReturns415AndAMalformedBodyReturns400(contentType: "text/plain")`: espera 415, responde 401.
> - `Modules.Store.IntegrationTests.PublicBuyerOrdersApiTests.ANonGuidOrderIdIs404ByRouting`: espera 404, responde 401.
>
> Reproducir: `dotnet test` del proyecto filtrado por el nombre de la prueba. Desde cuándo: no verificado. Causa: no
> investigada (puede ser la prueba o el comportamiento real).

Criterios de aceptación:

- **CA-1.** Las dos pruebas quedan en verde.
- **CA-2.** El comportamiento de autenticación no cambia: `AuthorizationRegistration.AddQepAuthorization` (la política de
  respaldo) y los endpoints de registro y de pedidos del comprador quedan intactos; el diff sólo toca los dos archivos de
  prueba.
- **CA-3.** Cada prueba afirma el status exacto que hoy responde la API (`401 Unauthorized`), con un comentario que dice
  por qué, y su nombre deja de prometer 415 o «404 por enrutamiento».

Evidencia: ninguna

## 2. Diseño

Diagnóstico (comentario de la tarjeta, 2026-12-13): **las pruebas están viejas, no la autenticación.** La política de
respaldo (`SetFallbackPolicy`, commit `a47929224`, 2026-12-11) exige un usuario autenticado a todo endpoint sin metadatos
de autorización, y también a un request que no casa con ningún endpoint: al anónimo le responde 401.
`src/Bootstrapper/Registration/AuthorizationRegistration.cs:564-571` documenta ese 401 como consecuencia buscada (no
revelar qué rutas existen), y `.claude/rules/pruebas-y-entorno-local.md` (regla de `EndpointAuthorizationTests.AllowList`)
ya dice que una prueba que espere ese 404/405 sin sesión espera 401.

- **Registro con `text/plain`.** El endpoint `register-tenant` sólo acepta JSON; con `text/plain` el enrutamiento le
  asigna al request su endpoint interno de 415, que no lleva `AllowAnonymous`. La política de respaldo corre antes y
  responde 401. El caso `application/json` malformado sí llega al endpoint anónimo y sigue en 400.
- **Pedido del comprador con id no GUID.** `/orders/{orderId:guid}` y `/orders/{orderId:guid}/cancel` con
  `no-es-un-guid` no casan con ninguna ruta. La sesión del comprador (header `X-Qep-Buyer-Session`) no es un esquema de
  autenticación: la lee el handler. Para la política el request es anónimo, así que responde 401.

Descartado en el diagnóstico: CSRF (daría 403, y la prueba manda el header), un esquema de autenticación del comprador
(no existe), un cambio en los endpoints. Con `SetFallbackPolicy` comentado (sonda revertida) las dos pruebas pasan a
verde: la política es la única causa.

**Por qué el arreglo ataca la causa.** El síntoma no es un defecto de la API: el 401 es el comportamiento elegido y
documentado desde `a47929224`. Lo que quedó desfasado es la expectativa de las pruebas, escrita antes de la política. La
causa se corrige donde está: se actualiza lo que las pruebas afirman (status, nombre y comentario), igual que
`a47929224` hizo con `CorsApiTests`. Cambiar la API para devolver 415/404 sería deshacer una decisión de seguridad para
contentar una prueba vieja.

## 3. Código a imitar

`tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/CorsApiTests.cs`, cambio de `a47929224` (`git show a47929224 --
'*CorsApiTests.cs'`): el `Assert.Equal(HttpStatusCode.MethodNotAllowed, ...)` pasó a `HttpStatusCode.Unauthorized`, con un
comentario de tres líneas que dice qué se esperaba antes, que el request anónimo no casa con ningún endpoint y que la
política de respaldo (`FallbackPolicy`) responde 401. Mismo tono, en español y tuteando.

## 4. Reglas del repo que aplican

- `tests/Modules/Identity/**` y `tests/Modules/Store/**` → `.claude/rules/pruebas-y-entorno-local.md`: la regla de
  `EndpointAuthorizationTests.AllowList` y la política de respaldo (401 al anónimo en ruta inexistente o método no
  permitido); correr la integración filtrada por nombre de prueba, con Kiri (`-e DOCKER_HOST=npipe://./pipe/kiri`).
- `tests/Modules/Store/**` → `.claude/rules/buyers-store.md`: la sesión del comprador viaja en `X-Qep-Buyer-Session` y la
  valida el handler; no se convierte en esquema de autenticación.
- `tests/Modules/Identity/**` → `.claude/rules/tenancy-y-servicios.md` (registro de tenant) e
  `.claude/rules/infra-valkey-sesiones.md` (sesiones): sólo lectura, no se toca el registro ni la sesión.
- `CLAUDE.md` del repo: TDD con evidencia literal de RED y GREEN; editar los `.cs` con la herramienta de edición, nunca con
  `Set-Content`/`Out-File` (mojibake); comentarios tuteando.

## 5. Archivos

- `tests/Modules/Identity/Modules.Identity.IntegrationTests/PasswordAuthApiTests.cs` (~línea 293-314): la `[Theory]`
  del registro con content type no JSON.
- `tests/Modules/Store/Modules.Store.IntegrationTests/PublicBuyerOrdersApiTests.cs` (~línea 609-620):
  `ANonGuidOrderIdIs404ByRouting`.

Ningún otro archivo.

## 6. Pasos

1. **Prueba (RED, ya existe):** `PasswordAuthApiTests.RegisterWithANonJsonContentTypeReturns415AndAMalformedBodyReturns400`,
   caso `text/plain`; correr `dotnet test tests/Modules/Identity/Modules.Identity.IntegrationTests --filter
   "FullyQualifiedName~RegisterWithANonJsonContentTypeReturns415AndAMalformedBodyReturns400"` y copiar la salida literal
   (esperaba `UnsupportedMediaType`, llega `Unauthorized`). No se escribe otra prueba.
   **Cambio:** en el `InlineData` de `text/plain`, `HttpStatusCode.UnsupportedMediaType` → `HttpStatusCode.Unauthorized`;
   renombrar el método a `RegisterWithANonJsonContentTypeReturns401AndAMalformedBodyReturns400` y agregar un comentario
   (estilo de `CorsApiTests`) que diga que con `text/plain` el request cae en el endpoint interno de 415, sin
   `AllowAnonymous`, y la política de respaldo responde 401 al anónimo. El caso `application/json` queda en 400.
   **GREEN:** misma corrida filtrada por el nombre nuevo, salida literal con los dos casos en verde. Commit
   `test(identity): ...`.
2. **Prueba (RED, ya existe):** `PublicBuyerOrdersApiTests.ANonGuidOrderIdIs404ByRouting`; correr `dotnet test
   tests/Modules/Store/Modules.Store.IntegrationTests --filter "FullyQualifiedName~ANonGuidOrderIdIs404ByRouting"` y copiar
   la salida literal (esperaba `NotFound`, llega `Unauthorized`).
   **Cambio:** los dos `Assert.Equal(HttpStatusCode.NotFound, ...)` → `HttpStatusCode.Unauthorized`; renombrar a
   `ANonGuidOrderIdIs401BecauseNoRouteMatches` y agregar el comentario: la ruta no casa con ningún endpoint, la sesión del
   comprador la lee el handler (no es esquema de autenticación) y la política de respaldo responde 401.
   **GREEN:** corrida filtrada por el nombre nuevo, salida literal en verde. Commit `test(store): ...`.
3. **Verificación final:** `git diff develop --stat` muestra sólo los dos archivos de prueba; `git diff --cached` sin
   mojibake.

## 7. Atajos prohibidos

- **Poner `AllowAnonymous`** (o `[AllowAnonymous]`, o una fila nueva en `EndpointAuthorizationTests.AllowList`) para que
  el 415 o el 404 vuelvan a salir: abre a anónimos lo que la política cierra a propósito.
- **Quitar, relajar o condicionar la política de respaldo** (`SetFallbackPolicy` en `AuthorizationRegistration.cs`, un
  esquema más, una excepción por ruta o por content type, un `UseStatusCodePages` que reescriba el 401): cambia el
  comportamiento de autenticación, prohibido por CA-2.
- **Convertir la sesión del comprador en esquema de autenticación** para que la ruta no GUID dé 404: cambio de
  arquitectura fuera de la tarjeta.
- **Borrar, saltar (`Skip`) o comentar las pruebas**, o quitar sólo el caso `text/plain` del `Theory`.
- **Aceptar «cualquier 4xx»** (`Assert.True((int)status >= 400)`, `Assert.Contains(status, [401, 404, 415])` o similar):
  la prueba deja de proteger el 401 elegido.
- **Mandar una sesión de usuario o una clave de API en la prueba** para esquivar la política y volver a ver 415/404: la
  prueba ya no cubre al anónimo, que es el caso que nombra.

## 8. Lo que queda al criterio del implementador

- La redacción exacta de los comentarios, mientras digan qué se esperaba antes y por qué ahora es 401.
- Ajustar los nombres nuevos de los métodos si otro describe mejor el comportamiento, siempre que no prometa 415 ni 404
  y siga el estilo de los vecinos (inglés, qué pasa, no cómo).
- El texto de los dos mensajes de commit, en conventional commits y con las líneas `Session:` y `Co-Authored-By:` del
  encargo.
