# Soporte usa el código común del token de enlace público (tarjeta 684) — diseño

Repo: `qep-backend` · Rama: `chore/survey-tokens-684` · Base: `develop` `d6daf5dd5` · Tarjeta: 684 `[backend]`.

Risk: bajo. Se borra una copia idéntica de un código sin estado. Lo delicado es que los enlaces de encuesta ya enviados sigan abriendo: el
formato del token y su hash no pueden cambiar.

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> Deuda. Viene de la 657 (mergeada, merge f5965acc4). Necesidad: https://trello.com/c/fU1UAO7s.
> Pendientes:
> - `SupportSurveyTokens` (Soporte) conserva una copia idéntica de `TokenLength`, `NewToken`, `HashOf` e `IsWellFormed` que ya vive en `BuildingBlocks.Application/PublicLinkTokens.cs`. Hacer que Soporte delegue en `PublicLinkTokens` (mismo formato y hash: los enlaces de encuesta ya enviados deben seguir abriendo, con una prueba de token/hash literal como la de la 657).
> - El par literal token/hash (`4OHi4-Tl5ufo…` / `d90bad97…`) está escrito en `tests/Bootstrapper/Bootstrapper.UnitTests/PublicLinkTokensTests.cs` y en `PublicProjectApprovalApiTests` (`IssuedBeforeToken`, `IssuedBeforeTokenSha256`). Como mínimo un comentario cruzado que diga que van juntos.
>
> Criterios de aceptación:
> - Soporte no repite el código del token; sus pruebas de encuesta siguen en verde y un enlace ya emitido sigue abriendo.
> - Las pruebas de arquitectura siguen en verde.
>
> Decisiones pendientes del owner: ninguna.

En los pasos se citan así:

- **CA-1:** Soporte no repite el código del token.
- **CA-2:** las pruebas de encuesta de Soporte siguen en verde.
- **CA-3:** un enlace de encuesta ya emitido sigue abriendo.
- **CA-4:** las pruebas de arquitectura siguen en verde.
- **P-2:** el segundo pendiente, el par literal repetido en las pruebas.

Prototipo: no aplica
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna (no cambia UI ni contrato API)

## 2. Diseño

### Lo que hay hoy

`SupportSurveyTokens` (`Modules.Support.Application`) tiene cinco miembros. Cuatro son iguales, cuerpo por cuerpo, a los de `PublicLinkTokens`
(`BuildingBlocks.Application`): 32 bytes aleatorios en base64url sin relleno (43 caracteres) y SHA-256 del texto en UTF-8, como `byte[]`.

| Miembro | ¿Está en `PublicLinkTokens`? | Quién lo usa en producción |
|---|---|---|
| `TokenLength` | sí, igual | la propia clase |
| `NewToken()` | sí, igual | `SupportSurveySender.EmailAsync` |
| `HashOf(token)` | sí, igual | `SupportSurveySender.EmailAsync`, `SupportPublicSurveys.FindAsync` |
| `IsWellFormed(token)` | sí, igual | `SupportPublicSurveys.FindAsync` |
| `RatingUrl(options, slug, token)` | no: es de Soporte | `SupportSurveySender.EmailAsync` |

La encuesta se busca por `support.ticket_surveys.token_hash` (`UX_ticket_surveys_token`), filtrada por la empresa del slug.

### Lo que cambia

- **`Modules.Support.Application`:** se borran los cuatro miembros repetidos. `SupportSurveySender` y `SupportPublicSurveys` llaman directo a
  `PublicLinkTokens`; los dos archivos ya importan `BuildingBlocks.Application`. `SupportSurveyTokens` queda sólo con `RatingUrl`, que arma la
  dirección de la página de calificación, y su comentario remite a `PublicLinkTokens` para el formato y el hash.
- **`BuildingBlocks.Application`:** sólo el comentario de `PublicLinkTokens`: deja de decir «mismo formato que `SupportSurveyTokens`» y nombra el
  enlace de calificación de la encuesta como segundo uso. Su código no se toca.
- **Pruebas:** el par literal pasa a una sola copia, `tests/Shared/IssuedPublicLinkToken.cs` (clase `internal static`, espacio de nombres
  `Qep.Testing`, constantes `Token` y `TokenSha256`), enlazada por `Compile Include` como los demás archivos de `tests/Shared`. La usan las
  pruebas de `Bootstrapper.UnitTests`, Cotizaciones y Soporte. La tarjeta pide «como mínimo» un comentario cruzado; con Soporte serían tres
  copias, y el repo ya tiene este mecanismo para no repetir.

El patrón es el de la 657: clase estática común en `BuildingBlocks.Application`, sin puerto ni configuración, llamada desde Application.
La referencia de proyecto ya existe (`Modules.Support.Application.csproj` → `BuildingBlocks.Application.csproj`) y la permite
`SupportLayerTests.ApplicationOnlyReferencesTenancyAmongTheBusinessModules`: sólo prohíbe otros `Modules.*`, y su comentario dice que
BuildingBlocks no es un módulo de negocio.

No cambia ningún contrato HTTP, permiso, tabla, evento ni referencia entre módulos. No hay migración. En un despliegue, los pods viejos y los
nuevos emiten y leen lo mismo.

### Cómo se garantiza que un enlace viejo abre

Con los literales de la 657, recalculados para este spec fuera del código de QEP (Python: bytes `0xE0` a `0xFF` en base64url, y su SHA-256):

```
token:   4OHi4-Tl5ufo6err7O3u7_Dx8vP09fb3-Pn6-_z9_v8
SHA-256: d90bad97384181273203dd0f8cc30e16a817bef7a51b026eb6bf0a7fcba3312a
```

La prueba nueva de Soporte guarda ese hash en la encuesta y la abre y califica por la API pública con ese token. No nombra
`SupportSurveyTokens` ni `PublicLinkTokens`: por eso corre **sin cambiar una línea** antes y después de borrar la copia.

### Alternativas descartadas

- **Dejar los cuatro miembros como envoltura que llama a `PublicLinkTokens`** (el camino corto: sólo cambia un archivo): quedan dos nombres para lo
  mismo y una capa que no hace nada. La 657 descartó lo mismo para `ProjectApprovalTokens`. «Delegar» se cumple llamando a la clase común.
- **Sólo el comentario cruzado en las pruebas** (el mínimo de la tarjeta): deja tres copias del par que nada obliga a mantener iguales.
- **Mover `RatingUrl` a `PublicLinkTokens`:** usa `ISupportPublicOptions` y la ruta `calificar`, que son de Soporte.
- **Renombrar `SupportSurveyTokens` o meter `RatingUrl` en `SupportSurveySender`:** no quita ninguna repetición y agranda el cambio.
- **Una prueba de arquitectura que prohíba copiar el código del token:** compararía texto o IL para un caso que se cierra aquí.

Decisión abierta: ninguna.

## 3. Código a imitar

- Llamadas a la clase común: `src/Modules/Quotations/Modules.Quotations.Application/SendProjectQuotation.cs` y
  `src/Modules/Quotations/Modules.Quotations.Application/PublicProjectApproval.cs`.
- Prueba del enlace ya emitido: `ALinkIssuedBeforeTheSharedCodeStillOpensAndApproves`, en
  `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/PublicProjectApprovalApiTests.cs`.
- Armado de esa prueba en Soporte: `TheLinkShowsTheSurveyAndAnswersItOnce` y los ayudantes `RigAsync`, `FileNamedAsync`, `ResolveAsync`,
  `MarkSurveySentAsync` y `PostAsync`, en `tests/Modules/Support/Modules.Support.IntegrationTests/SupportPublicSurveyApiTests.cs`.
- Archivo de prueba compartido: `tests/Shared/StubPermissions.cs` y su línea con comentario en `tests/Directory.Build.props`. Para
  `Bootstrapper.UnitTests`, el `Compile Include` de `ValkeyStartup.cs` en `tests/Bootstrapper/Bootstrapper.UnitTests/Bootstrapper.UnitTests.csproj`.

## 4. Reglas del repo que aplican

- `.claude/rules/soporte-hub-notas-encuestas.md`: el token del enlace de calificación viaja en el cuerpo, nunca en una ruta, y sólo se guarda su
  SHA-256 (`UX_ticket_surveys_token`); lo amarra `TheSurveyTokenNeverReachesLogsAuditOrEvents`.
- `.claude/rules/soporte-tickets.md` y `.claude/rules/soporte-formulario-publico.md`: se cargan con los mismos archivos; nada que aplicar, porque no
  cambian políticas, columnas ni el formulario.
- `.claude/rules/quotations-pos-catalog.md`, «El enlace de aprobación»: formato y hash de `PublicLinkTokens` fijos. Se carga al editar esa clase.
- `.claude/rules/pruebas-y-entorno-local.md`: pruebas de integración y `tests/Shared`.
- Referencias entre módulos: `CLAUDE.md` § Convenciones del backend y `tests/ArchitectureTests/ArchitectureTests/SupportLayerTests.cs`. Soporte sólo
  puede referenciar Tenancy entre los módulos de negocio; BuildingBlocks sí se permite.
- `CLAUDE.md` § Reglas duras: TDD con evidencia literal, no inventar, línea `Session:` en cada commit, y `docs/estado.md` no se toca en la rama.
- `CLAUDE.md` § Gotchas generales: los `.cs` se editan con la herramienta de edición; el build va sin `| tail`; rutas absolutas del worktree.
- `CLAUDE.md` § Verificación: el implementador corre unitarias e integración filtrada por nombre; el gate lo corre quien cierra. En Windows, una
  corrida de integración a mano lleva `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `docs/glosario.md`: tiene «Enlace de aprobación» (Cotizaciones) y ningún término para el enlace de la encuesta. No se agrega uno: no nace concepto.

## 5. Archivos

Producción:

| Archivo | Cambio |
|---|---|
| `src/Modules/Support/Modules.Support.Application/Surveys/SupportSurveyTokens.cs` | Borrar `TokenLength`, `NewToken`, `HashOf`, `IsWellFormed` y los `using` que sobran; queda `RatingUrl`; ajustar el comentario |
| `src/Modules/Support/Modules.Support.Application/Surveys/SupportSurveySender.cs` | Emitir el token y su hash con `PublicLinkTokens`; `RatingUrl` sigue igual |
| `src/Modules/Support/Modules.Support.Application/Public/PublicSurveys.cs` | Comprobar la forma y calcular el hash con `PublicLinkTokens` |
| `src/BuildingBlocks/BuildingBlocks.Application/PublicLinkTokens.cs` | Sólo el comentario: ya no compara con `SupportSurveyTokens`; nombra el segundo uso |

Pruebas:

| Archivo | Cambio |
|---|---|
| `tests/Shared/IssuedPublicLinkToken.cs` | Crear: la única copia del token fijo y su SHA-256, con el origen de los literales en el comentario |
| `tests/Directory.Build.props` | Enlazar ese archivo en los `*.IntegrationTests` |
| `tests/Bootstrapper/Bootstrapper.UnitTests/Bootstrapper.UnitTests.csproj` | Enlazar ese archivo |
| `tests/Bootstrapper/Bootstrapper.UnitTests/PublicLinkTokensTests.cs` | Tomar el par del archivo compartido; mismas aserciones |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/PublicProjectApprovalApiTests.cs` | Quitar `IssuedBeforeToken` e `IssuedBeforeTokenSha256` y usar el archivo compartido; mismas aserciones |
| `tests/Modules/Support/Modules.Support.IntegrationTests/SupportPublicSurveyApiTests.cs` | Agregar la prueba del enlace ya emitido; `NewToken` y `HashOf` pasan a `PublicLinkTokens` |
| `tests/Modules/Support/Modules.Support.IntegrationTests/SupportPublicSurfaceApiTests.cs` | Sus tres `NewToken()` pasan a `PublicLinkTokens` |
| `tests/Modules/Support/Modules.Support.UnitTests/SupportSurveySenderTests.cs` | `IsWellFormed` pasa a `PublicLinkTokens` |

Documentación:

| Archivo | Cambio |
|---|---|
| `.claude/rules/soporte-hub-notas-encuestas.md` | La viñeta del token dice que formato y hash son de `PublicLinkTokens` y no cambian |

`docs/estado.md` (la fila del enlace público, que hoy dice que falta `SupportSurveyTokens`) y su registro los actualiza quien cierra la rama, en
`develop`. Los specs viejos que nombran la clase son históricos y no se tocan.

## 6. Pasos

**Paso 1. Fijar el formato de los enlaces de encuesta ya emitidos, antes de tocar producción (CA-3).**

- **Prueba primero:** `SupportPublicSurveyApiTests.ALinkIssuedBeforeTheSharedCodeStillOpensAndAnswers`. Radica un ticket con `FileNamedAsync`, lo
  resuelve con `ResolveAsync` y marca su encuesta como enviada por `Email` con `MarkSurveySentAsync` y el hash fijo
  (`Convert.FromHexString(IssuedPublicLinkToken.TokenSha256)`). Afirma que, con el token fijo, `/surveys/lookup` responde 200 con el radicado del
  ticket y `canRate` en `true`, y que `/surveys/answer` con `rating` `Good` responde 200 con `rating` `Good` y `canRate` en `false`.
- **RED:** no compila, porque `IssuedPublicLinkToken` no existe. La evidencia es la salida del build.
- **GREEN:** crea `tests/Shared/IssuedPublicLinkToken.cs` y enlázalo en `tests/Directory.Build.props`. La prueba pasa **con la copia vieja de Soporte
  todavía en su sitio**: eso prueba que los literales son del formato que Soporte emite hoy. Si falla, para y avisa.
- **Comprobar que protege:** cambia un carácter de `TokenSha256`, mira la prueba en rojo (404 `support.survey.not_found`) y deshazlo.
- El índice `UX_ticket_surveys_token` es único en toda la tabla: el token fijo se usa en una sola prueba de Soporte.

Commit: `test: pin the format of already issued survey links (684)`.

**Paso 2. Una sola copia del par literal (P-2).**

- **Pruebas que lo cubren, ya escritas:** `PublicLinkTokensTests.AnAlreadyIssuedTokenKeepsItsShapeAndHash` (el token fijo tiene la forma esperada y
  su hash es el fijo) y `PublicProjectApprovalApiTests.ALinkIssuedBeforeTheSharedCodeStillOpensAndApproves` (un enlace de aprobación guardado con
  ese hash abre y aprueba). No se escribe otra: sólo cambia de dónde sale el literal.
- **RED:** cambia primero las dos pruebas para que usen `IssuedPublicLinkToken`. `Bootstrapper.UnitTests` no compila, porque aún no enlaza el archivo.
- **GREEN:** agrega el `Compile Include` en `Bootstrapper.UnitTests.csproj`. Las dos pasan con las mismas aserciones.
- `git grep -n "4OHi4-Tl5ufo" -- tests` devuelve una sola línea, la del archivo compartido; lo mismo con `d90bad97`.

Commit: `test: keep the issued link token pair in one shared file (684)`.

**Paso 3. Soporte deja de repetir el código del token (CA-1, CA-2, CA-3).**

- **Pruebas primero:** en `SupportSurveySenderTests.AnEmailTicketGetsTheEmailWithATokenAndOnlyItsHashIsStored` (el correo lleva un token bien formado
  y la fila guarda su SHA-256, calculado aparte por la prueba), `SupportPublicSurveyApiTests` y `SupportPublicSurfaceApiTests`, cambia
  `SupportSurveyTokens` por `PublicLinkTokens`. Es un refactor: ninguna aserción cambia, y siguen en verde porque los dos códigos son iguales.
- **RED:** borra los cuatro miembros de `SupportSurveyTokens`. El build falla con `CS0117` en las llamadas de `SupportSurveySender.cs` y
  `PublicSurveys.cs`, y en ninguna otra parte: esa lista es la evidencia de que no queda otro consumidor.
- **GREEN:** cambia esas llamadas a `PublicLinkTokens`. Ajusta los comentarios de `SupportSurveyTokens` y `PublicLinkTokens` y la viñeta de la regla.
- **Comprobar CA-1:** `git grep -nE "SupportSurveyTokens\.(TokenLength|NewToken|HashOf|IsWellFormed)" -- src tests` no devuelve nada, y
  `SupportSurveyTokens.cs` sólo tiene `RatingUrl`.
- **Comprobar CA-2:** `SupportSurveySenderTests` completa y, filtradas por nombre, `TheLinkShowsTheSurveyAndAnswersItOnce`,
  `AnUnknownOrMalformedTokenIs404WithTheSameBody`, `ATokenOfAnotherTenantIs404` y `TheSurveyTokenNeverReachesLogsAuditOrEvents`.
- **Comprobar CA-3:** `ALinkIssuedBeforeTheSharedCodeStillOpensAndAnswers` pasa sin haberla tocado desde el paso 1.

Commit: `refactor: use the shared public link token code in support surveys (684)`.

**Paso 4. Arquitectura y cierre del bloque (CA-4, CA-2).** Sin código y sin commit.

- **Prueba que lo cubre, ya escrita:** `SupportLayerTests.ApplicationOnlyReferencesTenancyAmongTheBusinessModules` (Soporte sólo referencia Tenancy
  entre los módulos de negocio). Corre `tests/ArchitectureTests` completo, sin modificarlo.
- Corre una vez, en primer plano y sin otra corrida de integración a la vez, las clases `SupportPublicSurveyApiTests`,
  `SupportPublicSurfaceApiTests` y `SupportSurveyApiTests`.
- `git diff --name-only develop...HEAD` sólo muestra este spec y los archivos de la sección 5.

El gate avisará «Cambio transversal» porque se toca `src/BuildingBlocks/`; ahí sólo cambia un comentario. Quien cierra lo anota en la tarjeta.

## 7. Atajos prohibidos

Además de la lista base del plugin (`docs/atajos.md`):

- Dejar en `SupportSurveyTokens` cualquiera de los cuatro miembros, aunque sólo llame a `PublicLinkTokens`.
- Cambiar el código de `PublicLinkTokens`: largo, alfabeto, bytes, algoritmo, codificación o tipo del hash.
- Cambiar la dirección que arma `RatingUrl`: los enlaces ya enviados la usan.
- Tocar producción antes de ver en verde la prueba del paso 1, o cambiar esa prueba o los literales después.
- Calcular el hash esperado con `HashOf` o `SHA256` en la prueba del enlace ya emitido: sería tautológica. Va el literal.
- Escribir el par literal en un segundo archivo.
- Cambiar, quitar o ablandar una aserción existente, o tocar `tests/ArchitectureTests` para que pase.
- Registrar, auditar o publicar el token, aunque sea para depurar.
- Aprovechar para unificar los tokens de otros módulos (Identity, Tenancy, Buyers): fuera de la tarjeta.

## 8. Lo que queda al criterio del implementador

- La redacción de los comentarios y de la viñeta de la regla, sin perder dónde no puede ir el token ni por qué el formato no cambia.
- El lugar de la prueba nueva dentro de su clase y el de la línea nueva dentro de cada `ItemGroup`.
- Si un `using` sobra o falta en los archivos tocados, según lo que diga el build.

No queda a su criterio: los nombres `IssuedPublicLinkToken`, `Token` y `TokenSha256`, los literales, ni que los llamadores usen
`PublicLinkTokens` directamente.
