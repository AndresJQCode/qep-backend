---
paths:
  - "tests/**"
  - "src/Api/**"
  - "**/launchSettings.json"
  - "src/Bootstrapper/Authentication/**"
  - "src/Bootstrapper/Seeding/**"
  - "src/Bootstrapper/Startup/**"
---

# Pruebas de integración y entorno local

Reglas de `qep-backend` que no se deducen leyendo el código. Se cargan solas al leer o editar un
archivo que coincide con `paths` (arriba). Las reglas generales están en [`CLAUDE.md`](../../CLAUDE.md).

- **La lógica nueva se prueba con pruebas unitarias o de contrato; un host con Postgres, sólo para lo que de verdad toca la
  base, el HTTP o el hub** (decisión del owner, 2026-12-01). Una regla de dominio, un cálculo, un mapeo o un handler con
  puertos dobles va en `*.UnitTests`: corre en milisegundos y el gate las lanza en paralelo. Cada prueba de integración
  que se migra a unitaria ahorra el costo fijo de arrancar el host (y su base). **Aplica de aquí en adelante;** migrar lo
  existente es trabajo aparte, no se mezcla con un cambio funcional.
- **En los once harness con plantilla compartida una prueba pide un par base + host prestado (`RentAsync()`), no crea
  uno** (spec 2026-11-29, pool de host y base; `tests/Shared/TestHostPool`, opt-in con `<UsesTestHostPool>` en el csproj):
  Customers, Quotations, Messaging, Catalog, Tenancy, Pipeline, Automations, Integrations, Shopify, Siigo y Wms. El costo no
  estaba en la prueba sino en la contención: ~16 clases arrancando a la vez un host con sus 64 `IHostedService` contra
  el mismo Postgres (142 `499` el 2026-11-29). Customers pasó de 1 h 47 min a 9 min; Automations, de 1 h 12 min a 3 min.
  - El par vuelve limpio al devolverlo: Respawn sobre todo salvo lo sembrado, secuencias a su valor de plantilla,
    cachés vaciadas, dobles de la fábrica reiniciados, `ITenantAccessVersion.BumpAsync` de los tenants fijos que el
    harness declara, y sus conexiones soltadas.
  - Al prestar se comprueba la línea base: filas, **hash de las filas sembradas** y **hash de las definiciones del
    esquema** (columnas, triggers y su estado, funciones, restricciones, índices). Una prueba que edita una fila sembrada
    (también por `DbContext`) o deja DDL hace fallar a la siguiente con el nombre de la tabla. Al terminar el ensamblado,
    `TestHostPoolSentinelTests` falla si hubo más de 3 descartes.
  - Los hosts del pool arrancan **sin workers**. Una prueba que espera el efecto de un worker, que deja DDL o que deriva
    el host se queda con host propio, con un comentario de una línea del motivo. Un préstamo da un solo host: si un
    ayudante ya lo tomó, la prueba lo reutiliza. Excepciones aceptadas: Automations cambia por préstamo cinco servicios
    scoped (`Replace<T>`/`Decorate<T>`), Siigo su doble (`CurrentSiigoHandler`) y Wms los lectores de Quotations y Purchases
    (`WmsReaderDoubles`), limpiados al devolver.
  - Un fixture de clase pide su par con `RentForClassAsync`, fuera del cupo.
  - Los hosts propios se limitan con `OwnHostSlots` (4) en Tenancy, Wms, Quotations y Messaging: con 16 arranques a la vez
    vencía el `HttpClient` de 100 s (suite del 2026-12-28). Un harness nuevo con pool lo trae desde el inicio.
  - El arranque del servidor compartido (`SharedServerStart`) reintenta los transitorios de Docker y **guarda** una
    falla determinista: una migración rota falla al instante en todas las pruebas, no reintenta en cada una.
  - Conexiones: cada harness declara su tope de hilos, el cupo del pool va atado a él y
    `TheSharedServerFitsTheWorstCaseOfTheAssembly` comprueba que cupo × pool del host + hosts propios cabe en el
    `max_connections` de su Postgres. Shopify dio 38 `53300` antes de esa cuenta (2026-11-30).
  - **Con el servidor compartido, una espera que consulta `pg_locks` o `pg_stat_activity` filtra por
    `current_database()`** (`datname = current_database()`, o `database = (SELECT oid FROM pg_database WHERE datname =
    current_database())` en `pg_locks`): sin el filtro ve los bloqueos de otras pruebas, suelta la espera antes de tiempo y la
    carrera pasa sin comprobarse.
  - **Una espera por un efecto que el arreglo previo ya cumple no espera nada.** `TaskClaimByHubApiTests` esperaba el sello de
    la conexión con un reclamo que ya traía 15 minutos, y con más carga el sello llegaba después del paso siguiente (2026-12-28):
    primero se acorta el valor y después se espera.
  - Medir una fase: `$env:QEP_TEST_PHASE_TIMING = "1"` y `-- xUnit.DiagnosticMessages=true`.
- **Todo contenedor de Postgres de pruebas arranca con `StartWithCleanPoolAsync`** (`tests/Shared/PostgresContainerStartup.cs`,
  tarjeta 727), no con `StartAsync`: por prueba, por clase, compartido o la semilla de la imagen; lo exige
  `IntegrationTestPostgresStartupTests` (ArchitectureTests). Npgsql guarda un pool por cadena y el puerto publicado es lo único que la distingue, así que un
  puerto repetido entrega una conexión del contenedor borrado. Síntoma: `NpgsqlException` con `SocketException` 10053 en
  `GetAppliedMigrationsAsync` al arrancar el host, que repetida pasa. No se arregla con un reintento ni apagando el pool.
- **Una prueba que espera a un worker no fija su límite a mano:** corre el tick (`TickUntilAsync`) o deriva el límite de su
  `PollInterval` (por 3). Con el límite igual al ciclo pasa sola y falla con la suite completa (tarjeta 899, `OrphanUserCleanupTests`).
  Para detectar una ida a la base por fila, cuenta comandos con un `DbCommandInterceptor`: el reloj mide el equipo.
- **El Valkey de prueba arranca por `tests/Shared/ValkeyStartup.cs`**: 75 s de arranque por intento más 20 s para que el
  puerto publicado responda un `PING` **desde el host** (`WaitHostReadyAsync`: cualquier respuesta RESP, `+PONG` o un
  `-NOAUTH`; un connect TCP sin respuesta no cuenta: hipótesis, conducta conocida de Docker Desktop que no se midió en este
  repo, es que acepta el connect en el host antes de llegar al contenedor), un reintento con contenedor nuevo y, si falla,
  el log del contenedor y el último error de la sonda en el mensaje de la excepción. **El reporte de un intento fallido que
  luego se recupera no está en ningún mensaje:** sale por `Console.Error` apenas ocurre, así que se lee en la salida de la
  corrida (stderr del host de pruebas, o la salida de la clase en el `.trx`); si ahí aparece «El Valkey de prueba falló en un
  intento de arranque», un contenedor se tuvo que reemplazar aunque la prueba pasara. Una sola copia de `ValkeyTestServer` en `tests/Shared`; `Bootstrapper.UnitTests` tiene la suya con ACL sobre el
  mismo arranque.
  - **Si `WaitConnectedAsync` falla con «Valkey de prueba no conectó en 30 s», el mensaje trae el diagnóstico**; léelo así:
    `contenedor:` distinto de `Running` (con su código de salida, 137 = matado) es H1, el contenedor murió después de arrancar;
    `ping interno` con PONG/NOAUTH pero `desde el host: no respondió` es H2, el reenvío de puertos de Docker Desktop no llega;
    contenedor, ping interno y host bien, con `cliente:` desconectado o el thread pool lleno de pendientes, es H3, el
    cliente quedó trabado en el proceso de pruebas. El tope de 30 s no se sube (ver el episodio de abajo).
  - **Episodio del 2026-12-19 (Mac, Docker Desktop, tarjeta 581): causa NO confirmada.** En `test-feature.ps1` cayeron las 10
    pruebas de `ValkeyBuyerLoginThrottleTests` que usan el contenedor del fixture de clase con `Valkey de prueba no conectó
    en 30 s.`; por conteo (10 rojas en todo el gate, no por lectura del `.trx`) se deduce que las 2 con contenedor propio y
    las demás clases `Valkey*` pasaron, y en la segunda corrida pasó todo. Descartado
    con el código: el arranque del contenedor (el `valkey-cli ping` interno pasó), la ACL y las opciones del cliente (las 2
    pruebas con contenedor propio usan lo mismo) y un arranque lento (la clase corre en serie: el contenedor estuvo
    inalcanzable ~5 minutos mientras otros nuevos respondían). Nadie leyó el contenedor mientras fallaba, así que H1, H2 y H3
    siguen siendo hipótesis; la sonda desde el host ataca H2 en el arranque y el diagnóstico dice cuál fue la próxima vez.
    Cuando pase de nuevo y deje el diagnóstico, escribe aquí la causa confirmada y, si hace falta otro arreglo (H1 o H3), abre
    su tarjeta. Una corrida verde no demuestra que la intermitencia desapareció.

- **El stub de desarrollo concede sólo los permisos de tenancy por defecto.** Una prueba que
  necesita un permiso de otro módulo tiene que pedirlo por `X-Permissions`, o su 403 va a
  venir del permiso faltante y no de lo que cree estar probando.
- **Un tenant insertado directo después del arranque no tiene los cinco roles de fábrica** (spec 2026-11-25, roles por
  tenant): sólo `admin` sale del código; los demás los siembran el alta y el arranque. Si la prueba invita o resuelve uno de
  ellos, el helper que inserta el tenant llama `ITenantRoleSeeder.SeedAsync` (ejemplo: `SupportApiHarness.SeedTenantAsync`).
  Sin eso, invitar responde `422 tenancy.membership.role_unknown` y quien ya nombra el rol no recibe ningún permiso, así que una
  prueba negativa sigue verde por el motivo equivocado.
- **Probar auth en local tiene dos trampas.** El interruptor y los dos modos están en
  [README § Activar y desactivar el modo de desarrollo](../../README.md#activar-y-desactivar-el-modo-de-desarrollo-auth).
  Lo que ahí no se dice: (1) `UseDevelopmentStub` es `true` por defecto en `Development`
  (`QepAuthenticationMode.UseDevelopmentStub`), pero **los dos perfiles de `launchSettings.json` lo fijan en
  `false`**, así que un `dotnet run` normal corre con auth real; para usar los headers `X-*` hay
  que pedir el stub con `$env:Authentication__UseDevelopmentStub = "true"`. (2) En modo stub
  **no se registra el middleware de CSRF** (`Program.cs`), así que un `POST` sin
  `X-Qep-Client: web` pasa; ese header sólo se puede probar con el stub apagado.
- **Los user-secrets se cargan solos en `Development`.** Los agrega
  `WebApplication.CreateBuilder`; el repo no necesita código propio para eso.
- **La cadena de conexión no está en `appsettings.json`, y es requerida.** Se quitó el
  2026-08-11: apuntaba a una base inexistente —ni siquiera la del `compose.yaml` de este repo,
  que crea `qep` en `5432`— y llevaba contraseña, que es justo lo que un `appsettings*.json`
  versionado no debe llevar. Ausente, los seis `AddXInfrastructure` fallan al arrancar con
  `InvalidOperationException: Connection string 'QepDatabase' is required.` **El guard es
  `?? throw`, o sea sólo contra `null`:** dejar la clave con `""` lo atraviesa y el error lo
  termina tirando Npgsql, que no explica nada. En local se pone por user-secrets (ver
  [README § Ejecución local](../../README.md#ejecución-local)); en k8s la fija `prod-secret.yaml`
  como `ConnectionStrings__QepDatabase` — **no** el ConfigMap, que es texto plano para
  cualquiera con `get` sobre ConfigMaps en el namespace.
- **Endurecer una regla de dominio rompe las pruebas de integración que arman el cuerpo a
  mano, y el síntoma no se parece a la causa.** El handler devuelve `422 validation.failed`
  donde la prueba esperaba `Created`, o —peor— un 422 que la prueba sí esperaba pero por
  otro motivo. Pasó dos veces en una semana y costó 23 de 24 fallas el 2026-09-05: `CityId`
  pasó a obligatorio en `CreateCompanyRequest` (`613912a`, 2026-08-31) y once pruebas de
  Companies seguían posteando sin él; `ValidUntil` pasó a obligatorio para enviar (`86efda1`,
  2026-09-04) y `ReportingApiHarness.CreateSentQuotationAsync` —de un día antes— tumbó las
  doce de Reporting desde una sola línea. **Al agregar un campo requerido o una precondición,
  hay que barrer las pruebas de integración por cuerpos crudos**, no sólo los harness: las que
  usan el harness se arreglan solas y esconden el problema.
- **En esta máquina las pruebas de integración necesitan `$env:Seed__Enabled = "false"`.** Los user-secrets traen
  `Seed:*` y el host de pruebas falla en el arranque con `Seed:OwnerEmail is required when Seed:Enabled is true`. No es
  del código: es la configuración local del developer (2026-10-21).
- **No pongas `ConnectionStrings:QepDatabaseListener` en tus user-secrets sin fijarla en el harness** (spec 2026-10-29,
  D-2). Sólo `SeedStartupTests` la fija vacía; las demás factorías de integración corren en `Development` y cargan los
  user-secrets, y el candado de arranque (`StartupLockConnectionString`) y el listener de Messaging la usan en **cada** host
  de prueba. Con un valor inalcanzable, todo host falla al arrancar; con uno alcanzable, todos los hosts de prueba se
  serializan en un solo advisory lock global (`(20261113, 1)`) de esa base, aunque cada uno tenga su
  propio contenedor. Si la necesitas en local, fíjala en el harness (vacía o al contenedor de la prueba).
- **Las pruebas de integración comparten host por clase (`Shared<Modulo>Host`), y no todas pueden** (2026-11-14; Quotations
  bajó de 63 a 16 min). Una prueba nueva usa `sharedHost.StartTestAsync()` sólo si corre con la configuración por defecto y no
  toca nada global: dobles que anotan llamadas, colas o workers que reclaman filas de toda la base, `IClock` o
  `WithWebHostBuilder`, conteos o SQL sin tenant, semillas o migraciones. Si toca algo de eso, levanta su propio host
  (`StartDatabaseAsync` + `new QepApiFactory`); las de migración usan `StartEmptyDatabaseAsync`. Una prueba compartida que rompe
  la regla falla según el orden de las demás de su clase, y el síntoma no se parece a la causa. `OutboxMessagesAsync` ya
  descarta los eventos de las pruebas anteriores (`OutboxBaseline`).
- **El `StartDatabaseAsync` de un harness que adoptó `MigratedPostgres` no da una base vacía** (spec 2026-11-29, arranque
  rápido): da la que deja un primer arranque del host (migraciones y semillas de arranque de `Development`), desde la imagen
  local `qep-postgres-migrada:<hash>`. Una prueba que necesita la base recién creada (migración, semilla, réplica a mano) usa
  `StartEmptyDatabaseAsync` o `postgres:18-alpine` directo. `QEP_TEST_POSTGRES_MIGRATED=0` vuelve al camino viejo para
  descartar la imagen ante una falla rara. Tres trampas de la receta (`tests/Shared/MigratedPostgres.cs`), medidas: `PGDATA`
  va fuera del `VOLUME` de la imagen base o `docker commit` no guarda los datos; Postgres se apaga con `pg_ctl stop -m fast`
  (con `docker stop` cada contenedor hace recuperación: 22 s en vez de 0,6 s), y ese `exec` sale con 137 porque se lleva el
  contenedor; y `docker commit` copia las etiquetas de Testcontainers, así que sin pisarlas Ryuk borra la imagen al terminar la
  corrida que la construyó.
  - **Los datos de la imagen van además en un `VOLUME` declarado en el commit** (tarjeta 729). En la capa de sólo lectura de
    overlayfs, la primera apertura de cada archivo lo copia, y el `SIGALRM` de Postgres en esa espera da `EINTR`: un 500 raro,
    casi siempre en pruebas de «dos a la vez», con `XX000: could not open file "base/…": Interrupted system call`.
- **Un named pipe en `DOCKER_HOST` se escribe distinto para Testcontainers y para el CLI de docker** (2026-12-04, con Kiri).
  Testcontainers sólo acepta `npipe://./pipe/kiri`; el CLI, sólo `npipe:////./pipe/kiri`. Con `DOCKER_CONTEXT=kiri`, o con la
  forma de cuatro barras, Testcontainers **cae a Docker Desktop sin avisar** y la prueba pasa en el motor equivocado: confirma
  dónde corrió con `docker --context kiri images`. Un `-e DOCKER_HOST=...` que llegue después del «--» de `dotnet test` también
  se ignora (queda como argumento del ejecutor de pruebas), así que va antes. Una prueba que llame al CLI `docker` le pasa la forma de cuatro barras con
  `MigratedPostgres.CliDockerHost`, como `DockerAsync`; si no, sale `failed to connect to the docker API at npipe://./pipe/kiri`.
  En el Mac no hay pipe: Kiri expone `~/.kiri/run/docker.sock` y `unix://` sirve igual a los dos clientes. Sin `DOCKER_HOST`, el
  Mac también cae a Docker Desktop (el contexto activo y `/var/run/docker.sock` apuntan allá).
- **Un límite que aplica Kestrel (`RequestSizeLimitAttribute`) se prueba con `factory.UseKestrel(0)`**, antes de usar la
  fábrica: `TestServer` lo ignora y la prueba sólo vería el metadato. `CreateUntrackedClient` ya sale por un socket en ese caso
  (`factory.Server` lanza `NotSupportedException`). Ejemplo: `RfidTagKestrelTests` (971), en host propio. El 413 de un cuerpo que
  lee el binder de minimal APIs llega vacío, sin `code`.
- **Un exportador OTLP sin endpoint cuesta 8 s por host de prueba.** Al apagarse, el SDK intenta enviar a `localhost:4317` y
  espera; eran 8,2 de los ~25 s de cada prueba de integración (2026-11-29). Desde `bad5c3a05`, `QepObservability` sólo registra
  los exportadores con `OpenTelemetry:Endpoint` u `OTEL_EXPORTER_OTLP_*`, y los harness lo fijan vacío. Si un host de prueba
  vuelve a tardar segundos en el `Dispose`, mira primero si algo registró un exportador.
- **Una prueba de migración que baja a una versión vieja tiene que volver a la última antes de llamar a la
  API.** El modelo de hoy pide las columnas de las migraciones posteriores (`AddFreight`); sin
  `MigrateAsync(null)` al final, el `POST` de la prueba da 500 (`QuotationSettingsMigrationTests`).
- **Levantar la API local con el stub exige `--no-launch-profile`.** Los dos perfiles de `launchSettings.json` fijan
  `Authentication__UseDevelopmentStub=false` y `applicationUrl` en `http://localhost:5000`, y `dotnet run` los aplica **por
  encima** del entorno que exportaste: sin el flag la API arranca con auth real y todo header `X-Subject-Id`, `X-Tenant-Id` o
  `X-Permissions` se ignora. El 401 en endpoints que deberían dar 200 parece un problema de permisos que no existe (verificado
  2026-08-15). Confirma en el log de arranque que dice `Now listening on:` con el puerto que pediste.

  ```powershell
  docker start postgres18
  $env:ASPNETCORE_ENVIRONMENT = "Development"
  $env:ASPNETCORE_URLS = "http://localhost:5199"
  $env:Authentication__UseDevelopmentStub = "true"
  $env:Storage__R2__PublicBucket = "qep-public"
  $env:Storage__R2__PublicBaseUrl = "https://cdn.qep.test"
  dotnet run --project src/Api --no-launch-profile
  ```

  `Storage:R2:PublicBucket` y `PublicBaseUrl` van **de a dos**: con una sola el validador de opciones no arranca, y sin
  ninguna `IsConfigured` es `false` y `imageUrl` viene `null` sin ningún error. El outbox de auditoría de `catalog` no vive en
  el esquema `catalog`: está en `platform.outbox_messages` (`ExcludeFromMigrations`).
- **Inspecciona la base local por `docker exec`, sin leer el connection string.** La base vive en el contenedor `postgres18`
  (`5433->5432`), que no define `POSTGRES_USER`: el rol es `postgres` y desde dentro no pide clave
  (`docker exec postgres18 psql -U postgres -d <base> -c "<sql>"`). La cadena de user-secrets lleva la contraseña, y leerla la
  deja en el historial de la sesión. Para mandar SQL por heredoc hace falta `docker exec -i`: sin `-i`, psql no recibe stdin, no
  ejecuta nada y no da error. Si necesitas saber a qué base apunta la app, extrae sólo las partes no sensibles:

  ```powershell
  $cs = (dotnet user-secrets list --project src/Api | Select-String '^ConnectionStrings:QepDatabase = ').ToString()
  (($cs -replace '^ConnectionStrings:QepDatabase = ','') -split ';') | Where-Object { $_ -match '^\s*(Host|Port|Database|Username)\s*=' }
  ```

  Un `FATAL: role "x" does not exist` repetido a intervalo exacto en el log del contenedor suele ser su `healthcheck`, no una
  app: mira `docker inspect <contenedor> --format '{{json .Config.Healthcheck}}'` antes que las cadenas del repo
  (`pg_isready` da «healthy» aunque la autenticación falle; 2026-08-19).
- **La semilla no deja rastro en la configuración local.** `Seed:Enabled` no está en ningún archivo (sólo en
  `k8s/prod-configMap.yaml`); en local corre con `$env:Seed__Enabled = "true"`, que muere con la terminal. Para saber si
  corrió, mira los datos: `qcode-demo` (`…0001`) lo crea cualquier arranque en `Development` sobre una base vacía, y
  `origen-botanico` (`…0003`) **sólo** lo crea `RunQepSeedAsync`; si existe, la semilla corrió (tenant, usuario, membresía y
  primer producto caen en el mismo segundo). Los productos sembrados quedan en `origen-botanico`, no en el tenant del stub
  (`qcode-demo`): pide el sembrado en el header para verlos. Apagar el interruptor no borra nada, porque los seeders sólo crean.
- **Una imagen de prueba tiene que decodificar.** `CompleteUpload` decodifica todo `image/*` con ImageSharp y pone en
  cuarentena (`storage.image.invalid`) lo que no sale, así que subir `new byte[n]` como «imagen» nunca llega a `Available` y la
  prueba falla en la subida, como si fuera un error del endpoint que pruebas (2026-09-19). Genera la imagen con ImageSharp
  (`Image<Rgba32>` + `SaveAsPngAsync`) y declara `sizeBytes` con el largo real (`TenantLogoApiTests.cs`). Un endpoint que
  publica al bucket público necesita además el doble configurado (`publicPaymentProofLinks: true` en la factoría de
  Quotations) o responde 422 `storage.public.not_configured`.
- **Lo que active una integración externa se fija en el harness; nunca se hereda de los user-secrets.** Las pruebas corren en
  `Development` y `WebApplicationFactory` carga los secretos del developer. Precedente (2026-09-06): configurar las claves de
  WhatsApp para depurar a mano hizo que las pruebas mandaran WhatsApps de verdad, con 12 de 59 fallas que mostraban un código
  de otro módulo (`quotation.whatsapp.recipient_missing`); con las claves vaciadas en el harness quedaron 6. Sólo le pasa a
  quien tiene el secreto: en CI y en un clon nuevo pasan, y el defecto no se reproduce donde se busca. Al sumar una
  integración, fíjala en el harness antes de que alguien la configure para probar. Y mide la regresión de verdad: `git stash` y
  la suite en HEAD, no contra lo que dice un documento (el «defecto conocido» de 5 fallas en `RealAuthenticationApiTests` no
  existía el 2026-08-20, y una regresión real habría pasado por él).
- **`ReportingApiHarness` siembra por los endpoints reales de Quotations y no se actualiza solo.** Si cambias la factoría o
  los helpers de `QuotationsApiHarness` (stubs, `UseSetting`, permisos, siembra), replica el cambio en el de Reporting. El
  2026-09-13 había 9 fallas «preexistentes» con una sola causa en capas que se tapaban entre sí: faltaban los stubs de
  `IQuotationPdfRenderer` e `IQuotationPdfStorage` (sin el del renderer, las pruebas le pegaban al `qcode-pdf` real) y el
  harness no creaba una empresa con cuenta de cobro (`quotation.billing.account_required`). «N fallas preexistentes» puede ser
  una causa con capas: arreglar la primera deja ver la segunda. Para leer el código de un 422 dentro de un helper, pon
  temporalmente `Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync())`: `EnsureSuccessStatusCode` no muestra
  el cuerpo.
- **Restaurar una base de otro equipo exige traer también su `Integrations:SecretProtection:Keys:k1`.** Con otra `k1`, los
  secretos de las conexiones no descifran y `IIntegrationConnections.ResolveAsync` devuelve `null`: la falla es silenciosa (la
  conexión sigue «Activa»; sólo el formulario dice «La clave guardada ya no se puede leer») y se ve como «el bot pasa todo a
  asesor» o `messaging.connection_unavailable` (2026-10-24). Ante ese síntoma en local, prueba primero si los secretos
  descifran (un script que imprima sólo OK o FAIL por llave) antes de mirar el flujo.
- **Una corrida completa que se ve rota puede ser la máquina, no el código** (2026-10-31 y 2026-11-24). Centenares de
  `Failed to connect to 127.0.0.1:<puerto>` (880 de 942 rojas, 711 en Messaging) son Windows sin puertos efímeros
  (`Solo se permite un uso de cada dirección de socket`) o el contenedor compartido sin conexiones (`53300 too many clients`), y
  miles de «errores» en segundos son el motor de contenedores apagado (Kiri en Windows, Docker Desktop en el Mac). Corre por proyecto, uno a la vez, y repite por nombre lo que
  quede (`--no-build --filter "FullyQualifiedName~X|FullyQualifiedName~Y"`). Tampoco una corrida lenta es un cuelgue:
  `Modules.Automations.IntegrationTests` tarda ~72 min y `Modules.Customers.IntegrationTests` ~91 min, con el `.exe` de pruebas
  (xunit v3) en ~17 GB de RAM mientras `testhost` se ve ocioso; el 2026-11-26 se detuvo Automations a los 67 min creyéndolo
  colgado, se perdieron las últimas pruebas y se reportó mal la causa. Antes de declarar un cuelgue, compara con los segundos
  por proyecto del `TestResults\report.md` anterior (o los `.trx`) y mira si la CPU avanza.
- **Un `dotnet test` a mano de un proyecto de integración que no declara `MaxParallelThreads` lleva
  `-- xUnit.MaxParallelThreads=4`,** como lo pasan `run-all-tests.ps1` y `test-feature.ps1`.
  Sin eso xUnit usa un hilo por procesador: el 2026-12-27 Projects
  corrió con 32 hosts a la vez y 110 de 632 pruebas salieron rojas con `499` o `TaskCanceledException`, que es el tope de
  100 s de `HttpClient` en la semilla y no una falla del código.
- **Un endpoint anónimo nuevo va con su fila y su motivo en `EndpointAuthorizationTests.AllowList`** (Tenancy.IntegrationTests,
  spec 2026-12-11), y la política de respaldo (`FallbackPolicy` = usuario autenticado) responde `401`, no `404` ni `405`, al
  anónimo que llama a una ruta inexistente o con método no permitido: una prueba que espere ese `404`/`405` sin sesión espera `401`. Lo mismo con el `415` por `Content-Type` y con una
  ruta que no casa (`{id:guid}` con texto) aunque mande `X-Qep-Buyer-Session`: esa sesión no es un esquema de autenticación.
  La política acepta el esquema por defecto y el de clave de API: con una clave válida, una ruta `/api/v1/external` inexistente o con
  método no permitido sigue dando `404`/`405` (sin cambio de contrato).
  `Authentication:TestSigningKey` sólo se fija en `Development` o `IntegrationTests`; en otro entorno el host no arranca.
