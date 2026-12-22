# Compartir el código del enlace público de cotizaciones (tarjeta 657) — diseño

Repo: `qep-backend` · Rama: `refactor/shared-public-link-code-657` · Base: `develop` `71c114afa` · Tarjeta: 657 `[backend]`
(<https://trello.com/c/K7XDc8VE>).

Risk: bajo. Se mueve una clase sin estado y sin configuración. Lo delicado es que los enlaces ya enviados sigan abriendo: el formato del
token y su hash no pueden cambiar en nada.

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> **Qué y por qué.** La prefactura se acepta por un enlace público como el de las cotizaciones. En vez de copiar ese código, se saca a un
> lugar común que usan los dos. Es una tarjeta de preparación: no deja nada visible, y la prefactura no se puede enviar sin ella.
> Necesidad: https://trello.com/c/fU1UAO7s. Rebanada 12 de 21, primera de cuatro tarjetas de backend.
>
> **Contrato aprobado por el owner (2026-12-22, https://trello.com/c/fU1UAO7s):**
> - Sin rutas, campos ni errores nuevos.
> - Lo que no cambia: el enlace público de las cotizaciones. Los enlaces ya enviados siguen abriendo.
>
> **Arquitectura aprobada (P24):** el código que genera y verifica el token del enlace pasa a `BuildingBlocks`; Cotizaciones y Proyectos lo
> usan sin referenciarse entre sí.
>
> **Términos:** ninguno
>
> **Criterios de aceptación:**
> - Las pruebas actuales del enlace de cotizaciones siguen en verde sin cambiar lo que comprueban.
> - Un enlace generado antes del cambio sigue siendo válido (prueba con un token de formato actual).
> - El token no aparece en logs ni en la auditoría.
> - Las pruebas de arquitectura siguen en verde.
>
> **Fuera de esta rebanada:** generar la prefactura (tarjeta siguiente).

En los pasos, los criterios se citan en ese orden como CA-1, CA-2, CA-3 y CA-4.

Prototipo: ninguno.
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

## 2. Diseño

### Lo que hay hoy

El enlace público de cotizaciones es el **Enlace de aprobación** (`ProjectApprovalLink`) de una cotización de proyecto. Todo lo que genera y
comprueba su token está en una clase estática, `ProjectApprovalTokens` (`Modules.Quotations.Application`):

| Miembro | Qué hace | Quién lo usa |
|---|---|---|
| `TokenLength` | 43 | la propia clase |
| `NewToken()` | 32 bytes aleatorios en base64url sin relleno | `SendProjectQuotationHandler` |
| `HashOf(token)` | SHA-256 del texto en UTF-8, 32 bytes | `SendProjectQuotationHandler`, `PublicProjectApprovals.FindAsync` |
| `IsWellFormed(token)` | 43 caracteres base64url | `PublicProjectApprovals.FindAsync` |

No hay firma, llave ni configuración. «Verificar» es comprobar la forma y buscar el SHA-256 en
`quotations.project_approval_links.token_hash`, filtrado por la empresa del slug.

### Lo que cambia

- **`BuildingBlocks.Application`:** nace `PublicLinkTokens`, clase estática pública en el espacio de nombres `BuildingBlocks.Application`, con los
  mismos cuatro miembros y el mismo cuerpo. Su comentario deja de hablar de cotizaciones y conserva la regla: el token viaja una vez en el
  correo y vuelve en el cuerpo de la API pública; sólo se guarda su SHA-256; nunca va a una ruta, un log, un evento ni la auditoría.
- **`Modules.Quotations.Application`:** `ProjectApprovalTokens` se borra; `SendProjectQuotationHandler` y `PublicProjectApprovals` llaman a
  `PublicLinkTokens`. Los dos archivos ya importan `BuildingBlocks.Application`.
- **Proyectos:** ningún archivo cambia. `Modules.Projects.Application` ya referencia `BuildingBlocks.Application`, así que la clase le queda
  disponible. Su primer uso llega con la prefactura (tarjeta siguiente); ponerle hoy un consumidor sería código muerto.

**Por qué `BuildingBlocks.Application`:** los que llaman están en Application, y ahí viven los demás tokens del repo (`InvitationTokens`,
`SupportSurveyTokens`) y las piezas estáticas que comparten módulos (`UserLifecycleLockKey`, `IfMatchPrecondition`). La clase sólo usa la
biblioteca base de .NET: no agrega paquetes ni referencias de proyecto.

### Lo que no se comparte

`ProjectApprovalLink`, su repositorio, `PublicProjectApprovals`, `ProjectPublicResolver`, `IProjectApprovalUrls`, las rutas y los limitadores
se quedan en Cotizaciones. Son reglas de la cotización (versión, `Sent`, vigencia), no del token, y la arquitectura aprobada sólo mueve el
código del token.

### Cómo se garantiza que un enlace viejo abre

Con literales fijos, calculados fuera del código de QEP (base64url y SHA-256 de Python). El token son los bytes `0xE0` a `0xFF`; trae `-` y `_`,
los dos caracteres que distinguen base64url de base64:

```
token:   4OHi4-Tl5ufo6err7O3u7_Dx8vP09fb3-Pn6-_z9_v8
SHA-256: d90bad97384181273203dd0f8cc30e16a817bef7a51b026eb6bf0a7fcba3312a
```

`NewToken()` es aleatorio, así que ningún token suyo se puede repetir. Lo que ata estos literales al código actual es que las dos pruebas del
paso 1 pasan **antes** de mover nada: el código de hoy acepta ese token, le calcula ese hash y abre un enlace guardado con él. Después del
movimiento pasan sin tocar los literales.

Durante el despliegue conviven pods viejos y nuevos sin problema: los dos emiten y leen lo mismo. No hay migración.

### Alternativas descartadas

- **Copiar la clase en Proyectos** (el camino corto): deja dos copias de un código de seguridad, justo lo que la tarjeta quiere evitar.
- **Que Proyectos referencie Cotizaciones:** rompe P24 y `ProjectsLayerTests.ApplicationOnlyReferencesTenancyAmongTheBusinessModules`.
- **Dejar `ProjectApprovalTokens` como envoltura de `PublicLinkTokens`:** evita tocar las pruebas, pero deja dos nombres para lo mismo y una capa que
  no hace nada.
- **Mover la clase sin renombrarla:** Proyectos generaría el enlace de una prefactura con un nombre que habla de aprobar cotizaciones.
- **Un puerto con implementación en `BuildingBlocks.Infrastructure`:** no hay borde externo ni configuración que aislar, y los tokens del repo son
  clases estáticas.
- **Reusar también para los demás tokens** (`SupportSurveyTokens`, que es idéntica, y los de Identity, Tenancy y Buyers, que guardan el hash en
  hexadecimal): fuera de lo aprobado, que nombra sólo Cotizaciones y Proyectos. La copia de Soporte queda como posible tarjeta de deuda.

Decisión abierta: ninguna. Desviaciones del contrato o de la arquitectura aprobada: ninguna.

## 3. Código a imitar

- `PublicLinkTokens`: el cuerpo, de `src/Modules/Quotations/Modules.Quotations.Application/ProjectApprovalTokens.cs`; la ubicación y el comentario
  que explica por qué es común, de `src/BuildingBlocks/BuildingBlocks.Application/UserLifecycleLockKey.cs`.
- `PublicLinkTokensTests`: `tests/Bootstrapper/Bootstrapper.UnitTests/Preconditions/IfMatchPreconditionTests.cs`. `BuildingBlocks.Application` no
  tiene proyecto de pruebas propio y sus piezas se prueban en `Bootstrapper.UnitTests`.
- Prueba del enlace ya emitido: `ApprovingTwiceReturnsTheApproved`, en
  `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/PublicProjectApprovalApiTests.cs`, y el `ExecuteSqlAsync` que usa
  `EveryUnknownTokenIsTheSame404` en el mismo archivo.

## 4. Reglas del repo que aplican

- `.claude/rules/quotations-pos-catalog.md`, «El enlace de aprobación»: la base guarda sólo el SHA-256; el token no va a rutas, respuestas,
  eventos, auditoría, historial ni logs.
- `CLAUDE.md` § Convenciones del backend: capas verificadas por `tests/ArchitectureTests/`.
- `CLAUDE.md` § Reglas duras: TDD con evidencia literal de RED y GREEN; no inventar; línea `Session:` en cada commit; `docs/estado.md` no se toca en
  la rama.
- `CLAUDE.md` § Gotchas generales: los `.cs` se editan con la herramienta de edición, y el build se corre sin `| tail`.
- `CLAUDE.md` § Verificación: el implementador corre las unitarias y la integración filtrada por nombre; el gate lo corre quien cierra la rama.
- `.claude/rules/projects.md`: leída; nada que aplicar, porque no se toca Proyectos.
- `docs/glosario.md`: «Enlace de aprobación» sigue igual; ningún término nuevo.

## 5. Archivos

Producción:

| Archivo | Cambio |
|---|---|
| `src/BuildingBlocks/BuildingBlocks.Application/PublicLinkTokens.cs` | Crear: genera el token, calcula su hash y comprueba su forma |
| `src/Modules/Quotations/Modules.Quotations.Application/ProjectApprovalTokens.cs` | Borrar |
| `src/Modules/Quotations/Modules.Quotations.Application/SendProjectQuotation.cs` | Usar `PublicLinkTokens` al emitir el enlace |
| `src/Modules/Quotations/Modules.Quotations.Application/PublicProjectApproval.cs` | Usar `PublicLinkTokens` al resolver el token |
| `src/Modules/Quotations/Modules.Quotations.Domain/ProjectApprovalLink.cs` | Sólo el comentario de `TokenHash`, que nombra la clase vieja |

Pruebas:

| Archivo | Cambio |
|---|---|
| `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectApprovalTokensTests.cs` | Paso 1: agregar el caso del token fijo. Paso 2: se mueve al archivo siguiente |
| `tests/Bootstrapper/Bootstrapper.UnitTests/PublicLinkTokensTests.cs` | Destino del anterior: mismas aserciones y mismos casos, con el nombre nuevo de la clase |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/PublicProjectApprovalApiTests.cs` | Agregar la prueba del enlace ya emitido; cambiar el nombre de la clase en sus dos `NewToken()` |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/PublicProjectQuotationPreviewApiTests.cs` | Cambiar el nombre de la clase en sus dos `NewToken()` |

Documentación:

| Archivo | Cambio |
|---|---|
| `.claude/rules/quotations-pos-catalog.md` | `ProjectApprovalTokens` pasa a `PublicLinkTokens`, con su ubicación |

El spec `2026-12-15-proyectos-cotizacion-enviar-design.md` nombra la clase vieja y no se toca: es histórico.

## 6. Pasos

**Paso 1. Caracterizar el formato actual, antes de mover (CA-2).** No cambia producción. Las dos pruebas nacen en verde: ésa es la evidencia de que
los literales de la sección 2 son del formato actual. Si alguna falla, para: el error está en el literal o en la prueba, no en el código.

- `ProjectApprovalTokensTests.AnAlreadyIssuedTokenKeepsItsShapeAndHash` (unitaria): el token fijo es `IsWellFormed`, y `HashOf` da el SHA-256 fijo.
- `PublicProjectApprovalApiTests.ALinkIssuedBeforeTheSharedCodeStillOpensAndApproves` (integración): envía una cotización con
  `SentToTheClientAsync` y reemplaza por SQL el `token_hash` de su fila por el hash fijo (`decode('…', 'hex')`, filtrado por `quotation_id`; el
  `UPDATE` afecta una fila). Con el token fijo, `lookup` responde 200 con `state` `Open` y `approve` responde 200 con `state` `Approved`.

Para comprobar que protegen, cambia un carácter del hash esperado, mira las dos en rojo y deshazlo.

Commit: `test: pin the format of already issued quotation links (657)`.

**Paso 2. Mover la clase (CA-1, CA-2, CA-4).**

- **RED:** mueve `ProjectApprovalTokensTests.cs` con `git mv` a `Bootstrapper.UnitTests/PublicLinkTokensTests.cs` y cambia sólo el espacio de nombres,
  el `using`, el nombre de la clase de prueba, su comentario y `ProjectApprovalTokens` por `PublicLinkTokens`. Conserva
  `ATokenIs43Base64UrlCharactersAndItsHashIsSha256`, `AMalformedTokenIsNotWellFormed` con sus ocho casos y
  `AnAlreadyIssuedTokenKeepsItsShapeAndHash`. No compila, porque `PublicLinkTokens` no existe: la salida del build es la evidencia.
- **GREEN:** crea `PublicLinkTokens`, borra `ProjectApprovalTokens`, cambia las llamadas de `SendProjectQuotation.cs` y `PublicProjectApproval.cs`, y
  actualiza el nombre en las cuatro llamadas de las pruebas de integración, el comentario de `ProjectApprovalLink` y la regla de cotizaciones.
- **Comprobar CA-1 y CA-2:** corre `PublicLinkTokensTests` completa y, filtradas por nombre,
  `ALinkIssuedBeforeTheSharedCodeStillOpensAndApproves`, `EveryUnknownTokenIsTheSame404`, `AnUnknownTokenPreviewIsTheSame404AsTheLookup`,
  `TheLimiterAnswers429PerIp`, `ThePreviewLimiterAnswers429PerIp` y `TheClientApprovesWithAndWithoutTheOptionalPhase`. Los literales del
  paso 1 no cambian.
- **Comprobar CA-4:** corre `tests/ArchitectureTests` completo, sin modificarlo. Cubren esta tarjeta
  `ApplicationOnlyReferencesTenancyAmongTheBusinessModules` de `ProjectsLayerTests` y de `QuotationsLayerTests`.
- `git grep ProjectApprovalTokens -- src tests .claude` no devuelve nada.

Commit: `refactor: share the public link token code in BuildingBlocks (657)`.

**Paso 3. Comprobar que el token no se filtra (CA-3).** No se escribe prueba: ya existe y corre sin cambios sobre el código movido.

- `SendProjectQuotationApiTests.TheTokenIsNowhereButInTheEmail`: con el log en `Trace`, tras enviar, consultar y aprobar, el token no está en los
  logs, el outbox, la auditoría, el historial ni las filas, y la base guarda su SHA-256.
- `ProjectQuotationEmailSenderTests.AChannelFailureIsFailedAndLogsOnlyTheExceptionType`: una falla del correo no registra el enlace.

Sin commit propio. Al cerrar el bloque corren una vez las clases `PublicProjectApprovalApiTests`, `PublicProjectQuotationPreviewApiTests` y
`SendProjectQuotationApiTests`, en primer plano y sin otra corrida de integración a la vez.

## 7. Atajos prohibidos

Además de la lista base del plugin (`docs/atajos.md`):

- Copiar la clase en Proyectos, o dejar la vieja en Cotizaciones junto a la nueva.
- Referenciar `Modules.Quotations.*` desde `Modules.Projects.*`, o al revés.
- Cambiar el formato: largo, alfabeto, número de bytes, algoritmo, codificación del texto o tipo del hash (`byte[]`, no hexadecimal). Tampoco
  agregar una llave, una sal, un prefijo por módulo ni configuración.
- Cambiar, quitar o ablandar una aserción o un caso existente. En las pruebas actuales sólo cambia el nombre de la clase, y en la que se
  mueve, además, su archivo y espacio de nombres.
- Calcular el hash esperado del token fijo con `HashOf` o con `SHA256` dentro de la prueba: sería tautológica. Va el literal.
- Cambiar los literales del paso 1 después de mover el código.
- Tocar `tests/ArchitectureTests` para que pase.
- Registrar o auditar el token, aunque sea truncado o para depurar.
- Agregar a Proyectos un consumidor, una ruta o una tabla: es la tarjeta siguiente.

## 8. Lo que queda al criterio del implementador

- La redacción de los comentarios de `PublicLinkTokens` y de las pruebas, sin perder la regla de dónde no puede ir el token.
- Los nombres de las constantes con los literales, y si la prueba de integración repite el token fijo o arma un ayudante privado.
- El orden de las ediciones dentro del GREEN del paso 2.

No queda a su criterio: el nombre `PublicLinkTokens`, su proyecto, sus cuatro miembros ni los literales de la sección 2.
