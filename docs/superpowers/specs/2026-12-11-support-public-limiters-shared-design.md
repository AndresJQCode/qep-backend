# Limitadores del formulario público de Soporte compartidos en Valkey

Tarjeta: Trello `r3tzJuI4`, «[backend] Limitadores del formulario público de Soporte cuentan por pod, no en Valkey».
Rama: `fix/support-public-limiters-shared`. Sin migraciones, sin contrato HTTP nuevo.

## 1. Qué y por qué

Las cuatro políticas `SupportPublic*` de `src/Api/Program.cs` (líneas 247-287) crean su partición con
`RateLimitPartition.GetFixedWindowLimiter`, que cuenta en memoria de cada pod. Las otras siete ventanas fijas pasan por
`Shared(httpContext).FixedWindow(...)` (`SharedRateLimitPartitions`), que con `Valkey:Areas:RateLimiting` cuenta en Valkey
para todos los pods. Producción tiene el área prendida (`k8s/prod-configMap.yaml:69`), así que con N réplicas el
formulario público admite N veces su cuota: radicar (spam de tickets) y consultar (fuerza bruta del PIN) quedan menos
protegidos de lo que dicen sus números. La regla `.claude/rules/infra-valkey-sesiones.md` ya lo prohíbe («Una política
nueva de ventana fija pasa por `SharedRateLimitPartitions.FixedWindow` … Si no, queda por pod y sin error»), y el
resumen de `MultiReplicaInventoryTests` afirma que «los limitadores los comparte el área `RateLimiting` de Valkey», lo
que hoy es falso para estas cuatro.

Las líneas 452-456 de `Program.cs` no definen nada: sólo le pasan a `MapPublicSupportEndpoints` los nombres de las cuatro
políticas para atarlas a sus rutas. No cambian.

Criterios de aceptación:

- **CA-1.** `SupportPublicRead` (60/min), `SupportPublicSubmit` (5/10 min), `SupportPublicLookup` (10/min) y
  `SupportPublicUpload` (20/10 min) se registran con `Shared(httpContext).FixedWindow(<su propio nombre>, <IP>, <opciones>)`,
  con las mismas cuotas, la misma ventana, `QueueLimit = 0` y la misma partición
  (`httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"`), sin `hashPartition`.
- **CA-2.** Una prueba sin contenedores falla si alguna política de ventana fija de `Program.cs` (toda constante de
  `RateLimiterPolicies` salvo `Webhook`) no pasa por `Shared(httpContext).FixedWindow` con su propio nombre como
  `policy`, o si `Program.cs` vuelve a llamar `RateLimitPartition.GetFixedWindowLimiter` (o `GetSlidingWindowLimiter`,
  `GetTokenBucketLimiter`). Hoy esa prueba falla nombrando las cuatro `SupportPublic*`.
- **CA-3.** Con el área apagada (los hosts de prueba de Support no configuran Valkey) el comportamiento es idéntico al de
  hoy: las pruebas de 429 existentes siguen en verde sin tocarlas.
- **CA-4.** Los comentarios y la documentación que cuentan «siete» ventanas fijas compartidas dicen once, y el README del
  formulario público dice que sus limitadores se cuentan en Valkey con el área prendida.

Cambio observable, sólo con `Valkey:Areas:RateLimiting` prendido (producción):

- El contador vive en `qep:rl:support-public-{read|submit|lookup|upload}:{ip}:{inicioDeVentana}` y lo comparten todos los
  pods. El nombre de la política entra en la clave, así que las cuatro siguen con cubetas separadas entre sí.
- La ventana queda alineada a la época Unix (V6 del spec 2026-11-13): las de 10 minutos cortan en múltiplos de 600 s, no
  10 minutos después del primer request de la IP. Igual que `StorefrontSubmit`; en un corte una IP puede gastar dos cupos
  seguidos, como hoy en cada pod.
- El `Retry-After` del 429 (que `ExternalRateLimitRejection` ya escribe para `SupportPublicPaths`) se calcula hasta el
  fin de esa ventana alineada.
- Si Valkey no responde, cada partición vuelve a la memoria de su pod (nunca deja pasar sin límite).

Prototipo: no aplica
Necesidad: no aplica (tarjeta de revisión)
Evidencia: ninguna

## 2. Diseño

Se reemplaza, en cada una de las cuatro políticas, la lambda `RateLimitPartition.GetFixedWindowLimiter(partitionKey: …,
factory: _ => new FixedWindowRateLimiterOptions { … })` por `Shared(httpContext).FixedWindow(RateLimiterPolicies.X, <IP>,
new FixedWindowRateLimiterOptions { … })`, exactamente como `StorefrontSubmit` (`Program.cs:217-227`). El helper local
`Shared(HttpContext)` ya existe en la misma lambda de `AddRateLimiter` (`Program.cs:123-124`). No hace falta
`hashPartition`: la partición es sólo la IP, como en `Public`, `Telemetry`, `External` y `StorefrontRead/Submit`; la regla
pide hash sólo cuando la partición lleva el patrón de ruta.

La protección contra la regresión es una prueba de arquitectura que lee `src/Api/Program.cs` como texto, con el mismo
mecanismo que `MultiReplicaInventoryTests.EveryStartupMigrationAndTheSeedRunUnderTheStartupLock` (lee el archivo con
`RepositoryFile`, detecta con regex, y una prueba con un `Program.cs` de juguete demuestra que la detección ve el caso
malo). Enumera las políticas por reflexión sobre `Api.RateLimiterPolicies` (el proyecto ya referencia `Api.csproj`), así
una política nueva entra sola a la verificación.

`MultiReplicaInventory` no cambia: inventaría singletons del contenedor, y `SharedRateLimitPartitions` ya está
registrado y clasificado (vía `ApiKeyRateLimiter`, `SharedWithLocalFallback`, interruptor `Valkey__Areas__RateLimiting`).
El estado interno de `AddRateLimiter` no lo ve, por diseño (resumen de `MultiReplicaInventoryTests`).

Alternativas descartadas:

- **Prueba de integración con dos hosts y un Valkey** (como `ExternalApiSurfaceTests.TheIpLimitIsSharedAcrossTwoHosts`):
  arranca Postgres y Valkey para probar un cableado; el mecanismo ya lo amarran `SharedRateLimitPartitionsTests` y los
  `*SharedAcrossTwoHosts`, y la decisión del owner del 2026-12-01 pide unitaria o de contrato antes que host.
- **Mover las cuatro políticas a un método de extensión en Bootstrapper para probarlas por DI**: cambia dónde viven
  todas las políticas (los números «siguen acá», D-3) y es más arquitectura de la que el arreglo pide.
- **Sólo cambiar el código, sin prueba**: la regla dice que el error es silencioso; sin prueba vuelve a pasar con la
  próxima política.
- **Prueba que busca sólo la ausencia de `GetFixedWindowLimiter`**: no ve una política que pase por `Shared` con el
  nombre de otra (compartiría contador en Valkey con ella). Por eso la prueba exige el propio nombre.

## 3. Código a imitar

- `src/Api/Program.cs:217-227` — `StorefrontSubmit`: `Shared(httpContext).FixedWindow(RateLimiterPolicies.StorefrontSubmit,
  <IP>, new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(10), QueueLimit = 0 })`. Es la
  forma exacta para `SupportPublicSubmit` y `SupportPublicUpload`.
- `src/Api/Program.cs:157-167` — `Telemetry`: partición `httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"`
  pasada a `Shared(...)`, la misma de las cuatro de Soporte.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventoryTests.cs:86-130` — prueba sobre el texto de `Program.cs`
  (`File.ReadAllText(RepositoryFile("src/Api/Program.cs"))`), su positivo de control («la prueba no estaría mirando
  nada») y su prueba de juguete `AMigrationOutsideTheStartupLockIsDetected`. `RepositoryFile` es el ayudante que ya usa ese
  proyecto.
- `src/Bootstrapper/Valkey/RateLimiting/SharedRateLimitPartitions.cs` — la API (`FixedWindow(policy, partitionKey, options,
  hashPartition = false)`); no se modifica salvo su comentario.

## 4. Reglas del repo que aplican

- `.claude/rules/infra-valkey-sesiones.md` — «Una política nueva de ventana fija pasa por
  `SharedRateLimitPartitions.FixedWindow` …»; «Una partición que lleve el patrón de ruta va con `hashPartition: true`» (no
  es el caso); «`ValkeyFixedWindowRateLimiter.AttemptAcquireCore` tiene que seguir negando» (no se toca); ACL de
  producción (no hay comando nuevo: `MULTI`/`INCR`/`EXPIRE`/`EXEC` sobre `qep:rl:*`, ya cubiertos por `ValkeyAclTests`).
- `.claude/rules/pruebas-y-entorno-local.md` — lógica nueva con prueba unitaria o de contrato; host con Postgres sólo para
  lo que de verdad toca HTTP (decisión del owner, 2026-12-01).
- `.claude/rules/soporte-formulario-publico.md` — el grupo público se prueba con `SupportPublicRealAuthHost` cuando toca
  CSRF, cookie o CORS; este cambio no toca nada de eso y no suma pruebas ahí.
- `CLAUDE.md` del repo — TDD con evidencia literal de RED y GREEN; mientras se itera, integración filtrada por nombre; el
  implementador no corre el gate; editar `.cs` con la herramienta de edición (nunca `Set-Content`), sin mojibake; un
  comentario que se toca y vosea se corrige a tuteo; commits con trailers `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` del workspace — nunca dos corridas de integración a la vez (`Get-Process testhost, dotnet` antes de correr).

## 5. Archivos

- `tests/ArchitectureTests/ArchitectureTests/RateLimiterPolicyTests.cs` (nuevo) — las pruebas de CA-2.
- `src/Api/Program.cs` — las cuatro políticas `SupportPublic*` (líneas 247-287) y el comentario de la línea 120 («las
  siete ventanas fijas» → once).
- `src/Bootstrapper/Valkey/RateLimiting/SharedRateLimitPartitions.cs` — sólo el `<summary>` («las siete políticas» → once).
- `README.md` — § Limitadores compartidos (línea ~3521, «Las siete políticas» → once) y § Rutas públicas del formulario de
  Soporte (línea ~6716): una frase que diga que los cuatro limitadores se cuentan en Valkey con `Valkey:Areas:RateLimiting`.
- Sin cambios, como regresión de CA-3: `tests/Modules/Support/Modules.Support.IntegrationTests/SupportPublicSurfaceApiTests.cs`
  (`TheLookupLimiterIs429OnTheEleventhAndBucketsArePerIp`, `TheSurveyRoutesUseTheLookupLimiter`,
  `EveryPublicResponseIsNoStoreEvenOn404And413And429`) y `SupportPublicAttachmentsApiTests.cs`
  (`TheUploadRoutesAreNoStoreAndRateLimited`).

## 6. Pasos

1. **RED — prueba de arquitectura (CA-2).** En `RateLimiterPolicyTests.cs`, una función estática que recibe el texto de
   un `Program.cs` y la lista de nombres de política, y devuelve las políticas que no cumplen (más los usos de
   `RateLimitPartition.GetFixedWindowLimiter|GetSlidingWindowLimiter|GetTokenBucketLimiter`). Tres pruebas:
   - `EveryFixedWindowPolicyCountsThroughSharedRateLimitPartitions` — lee `src/Api/Program.cs`, toma por reflexión las
     constantes `public const string` de `Api.RateLimiterPolicies` salvo `Webhook` (excepción escrita en la prueba con su
     motivo: es concurrencia y protege al pod), y afirma que cada una aparece como
     `options.AddPolicy(RateLimiterPolicies.<Nombre>, httpContext => Shared(httpContext).FixedWindow(RateLimiterPolicies.<Nombre>, …`
     (regex tolerante a espacios y saltos de línea) y que no hay ninguna llamada a los tres `RateLimitPartition.Get*`
     de ventana. El mensaje de falla nombra las políticas que no cumplen.
   - `TheCheckSeesEveryFixedWindowPolicy` — positivo de control: el conjunto de políticas que la prueba revisa no está
     vacío y contiene `SupportPublicLookup` y `StorefrontSubmit` (literales), para que la prueba no pase mirando nada.
   - `APerPodOrBorrowedNamePolicyIsDetected` — con un `Program.cs` de juguete (como `AMigrationOutsideTheStartupLockIsDetected`):
     una política con `RateLimitPartition.GetFixedWindowLimiter` y otra que pasa por `Shared` con el nombre de otra
     política salen ambas en la lista de incumplidas; una bien escrita no sale.

   Evidencia RED: `dotnet test tests/ArchitectureTests/ArchitectureTests --filter "FullyQualifiedName~RateLimiterPolicyTests"`
   con `EveryFixedWindowPolicyCountsThroughSharedRateLimitPartitions` en rojo nombrando `SupportPublicRead`,
   `SupportPublicSubmit`, `SupportPublicLookup` y `SupportPublicUpload`; las otras dos en verde. Commit
   `test: pin every fixed-window rate limit policy to the shared partitions`.

2. **GREEN — las cuatro políticas (CA-1).** En `Program.cs`, cada `SupportPublic*` pasa a
   `Shared(httpContext).FixedWindow(RateLimiterPolicies.SupportPublicX, httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown", new FixedWindowRateLimiterOptions { … })`
   con los mismos `PermitLimit`, `Window` y `QueueLimit` de hoy. Se conservan los comentarios de plan F6 y F33. Evidencia
   GREEN: la misma corrida filtrada, las tres en verde; además `dotnet build src/Api` sin errores. Commit
   `fix: count support public rate limits in valkey across pods`.

3. **Regresión con el área apagada (CA-3).** Sin cambiar pruebas, correr filtrado por nombre (una corrida, comprobando
   antes que no haya otra de integración en la máquina):
   `dotnet test tests/Modules/Support/Modules.Support.IntegrationTests -e DOCKER_HOST=npipe://./pipe/kiri --filter "FullyQualifiedName~TheLookupLimiterIs429OnTheEleventhAndBucketsArePerIp|FullyQualifiedName~TheSurveyRoutesUseTheLookupLimiter|FullyQualifiedName~EveryPublicResponseIsNoStoreEvenOn404And413And429|FullyQualifiedName~TheUploadRoutesAreNoStoreAndRateLimited"`.
   Todas en verde; la salida literal va al comentario de cierre. Sin commit propio.

4. **Documentación (CA-4).** Comentario de `Program.cs:120` y `<summary>` de `SharedRateLimitPartitions` (siete → once),
   README § Limitadores compartidos (siete → once) y README § Rutas públicas de Soporte (los limitadores se cuentan en
   Valkey con el área prendida; con el área apagada, por pod). Si al tocar esos comentarios hay voseo, se pasa a tuteo.
   Commit `docs: say the support public limiters are shared in valkey`.

## 7. Atajos prohibidos

- Cambiar sólo `Program.cs` sin la prueba de arquitectura, o con una prueba que sólo busque la ausencia de
  `GetFixedWindowLimiter` (no ve un nombre de política prestado).
- Escribir en la prueba la lista de las once políticas a mano en vez de enumerar `RateLimiterPolicies` por reflexión: una
  política nueva quedaría fuera sin que nada se ponga rojo.
- Pasar `hashPartition: true` «por si acaso», o cambiar la partición (agregar ruta, slug o tenant): cambia las cubetas y
  la clave de Valkey sin motivo.
- Usar otro `policy` que no sea la constante de la propia política (por ejemplo `RateLimiterPolicies.Public` para las
  cuatro): mezclaría sus contadores en Valkey.
- Tocar las cuotas, la ventana, `QueueLimit` o las líneas 452-456 (`MapPublicSupportEndpoints`).
- Modificar las pruebas de 429 existentes de Support para que pasen, o configurar Valkey en `SupportPublicHost`.
- Agregar una entrada a `MultiReplicaInventory` o tocar `SharedRateLimitPartitions` más allá de su comentario.
- Correr la clase completa de integración de Support, el gate o dos corridas de integración a la vez.
- Editar los `.cs` con `Get-Content`/`Set-Content`.

## 8. Lo que queda al criterio del implementador

- El nombre de la función estática de detección y si devuelve una lista de nombres o de pares (política, motivo).
- La forma exacta de la regex, mientras tolere espacios y saltos de línea entre `AddPolicy(`, el nombre, la lambda y
  `FixedWindow(`, y exija el mismo nombre en los dos lugares.
- Si la prueba de juguete se escribe como `[Fact]` con dos casos o como `[Theory]`.
- La redacción de los comentarios y de la frase del README, siempre en español con tuteo.
