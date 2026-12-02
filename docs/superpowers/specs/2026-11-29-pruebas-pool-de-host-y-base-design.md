# Pruebas de integración: pool de host y base reutilizables (piloto en Customers)

Fecha: 2026-11-29 · Estado: aprobado por el owner el 2026-11-29 · Tarjeta: https://trello.com/c/EnVoTFea

## Pedido (copia literal)

> «Llevo un montón de sesiones Pa ver cómo se va el tiempo de la corrida de las pruebas de Integracion que duran mucho y todavía tarda mucho»
>
> «Pero en vez de testear no puedes investigar como lo hacen los grandes ?»
>
> (Elegida la opción 2: «un pool de pares base + host detrás de la misma llamada».) «Ok»

## Intención

La suite completa tarda más de 11 h, y casi todo ese tiempo se va en las ~8 000 pruebas de integración. El costo no está en lo
que verifica cada prueba: está en que **cada prueba arranca una API completa y una base nueva**. El objetivo es adoptar el patrón
estándar (host y base reutilizados, datos limpiados entre pruebas, sin workers de fondo que la prueba no pide) sin reescribir las
pruebas. Se prueba primero en `Modules.Customers.IntegrationTests` y, si cumple la meta, se repite en los harness que copian el
mismo patrón (Quotations, Messaging, Catalog y Tenancy, que declaran `MaxParallelThreads = 16` con el mismo comentario).

## Lo medido (evidencia)

- Customers: 556 pruebas, 1 h 47 min en la corrida del 28-29 nov y 1 h 57 min el 29 nov. La mediana por prueba fue de **113 s**
  (antes) y **125 s** (ahora), y todas las clases tardan casi lo mismo. Hay ~10 pruebas en paralelo de promedio (18 h 26 min sumando
  pruebas contra 1 h 47 min de reloj).
- El 29 nov, **142 pruebas** fallaron con `499`: el `HttpClient` cortó a los 100 s y el servidor registró el pedido cancelado.
  En Catalog fallaron 3 por lo mismo (`TaskCanceledException`).
- Hoy, por prueba (`CustomersApiHarness.cs`):
  - `StartDatabaseAsync()` clona `qep_template_customers` **de a uno** (`CloneGate`, `SemaphoreSlim(1, 1)`). La plantilla tiene los
    esquemas de los 33 `DbContext`.
  - `new QepApiFactory(connectionString)` arranca el host entero. Hay 760 lugares con este par en 38 archivos.
- `src/` registra **64** `AddHostedService`. Cada host de prueba los arranca todos: con 16 hilos son hasta ~1000 bucles consultando el
  mismo Postgres. Es la explicación más probable de los pedidos de más de 100 s, pero **está inferida, no medida**.
- Loans ya usa la imagen de Postgres migrada (`tests/Shared/MigratedPostgres.cs`) y pasó de 10 a 5 min. Esa pieza ya existe y este
  diseño no la reemplaza.

## Cómo lo hacen otros proyectos (resumen de la investigación)

- Microsoft documenta compartir el `WebApplicationFactory` por clase (`IClassFixture`) o por colección (`ICollectionFixture`).
- Respawn (Jimmy Bogard) limpia las tablas entre pruebas en el orden de las FK, en vez de crear una base nueva.
- IntegreSQL mantiene un pool de bases clonadas listas. Según su propio README, clonar en el momento no alcanza para miles de pruebas.
- El patrón común para los workers de fondo es `services.RemoveAll<IHostedService>()` en `ConfigureTestServices`.
- Google y Anthropic seleccionan las pruebas que tocan el cambio. Aquí eso ya existe: es `test-feature.ps1`.

Fuentes en la conversación de la tarjeta.

## Objetivos

1. `Modules.Customers.IntegrationTests` completo en **menos de 15 min**, corriendo solo en la máquina del owner.
2. Las 556 pruebas (563 hoy) en verde, **tres corridas seguidas**, con cero `499` y cero `TaskCanceledException`.
3. Las pruebas cambian lo mínimo y de forma mecánica: quien escribe una prueba nueva la escribe igual que hoy.

## No objetivos

- Tocar código de producción (`src/`). Si algo de producción estorba, se anota como hallazgo y se decide aparte.
- Los demás proyectos de integración. Van en tarjetas aparte, después de cumplir la meta acá.
- Cambiar qué verifica cada prueba.

## Anti-objetivos (fallaría aunque «funcione»)

- **Que una prueba pase por el estado que dejó otra.** El pool no puede esconder dependencias de orden: tiene que hacerlas visibles.
  Precedente: `LegalParameterPersistenceTests` de Hr falló el 29 nov por compartir base dentro de la clase.
- **Apagar un worker que una prueba necesita** y que esa prueba siga en verde sin ejercitarlo. Por ejemplo, auditoría por outbox
  (`I<Modulo>AuditPublisher`), donde «verde» sólo mira el status HTTP.
- Más rapidez a cambio de pruebas intermitentes.

## Enfoques considerados

| Enfoque | Cómo | Costo | Por qué no / por qué sí |
|---|---|---|---|
| 1. `IClassFixture` + Respawn | Un host y una base por clase, reescritas a mano | Alto: 38 clases | El más estándar, pero obliga a reescribir cada clase y no aporta más ganancia que el 2 |
| **2. Pool de pares base + host (elegido)** | Las mismas llamadas devuelven un par prestado de un pool; al devolverlo se limpia | Medio: cambio mecánico en las 760 llamadas | Da la ganancia del 1 sin reescribir pruebas, y se repite en los otros harness |
| 3. Sólo quitar workers y clonar en paralelo | Varias plantillas, sin workers | Bajo | Sigue con un host por prueba: la ganancia es parcial |

## Diseño

### El pool

- `CustomersApiHarness` mantiene un pool de **pares**: una base propia del servidor compartido (clonada una vez de la plantilla) más un
  `QepApiFactory` ya arrancado contra esa base.
- El pool crece a demanda hasta el número de hilos (`MaxParallelThreads = 16`). Cada par se crea una sola vez por ensamblado.
- Una prueba pide un par, lo usa y lo devuelve. Al devolverlo se limpia (ver «Limpieza») y queda disponible para la siguiente.
- La forma de la llamada en las pruebas es decisión del implementador. Tiene que ser mecánica. Por ejemplo, el par
  `await using var database = await StartDatabaseAsync(); using var factory = new QepApiFactory(database.GetConnectionString());`
  pasa a ser `await using var lease = await RentAsync(); var factory = lease.Factory;`, o a algo equivalente que no obligue a tocar el
  cuerpo de la prueba.

### Lo que no entra al pool (sigue como hoy)

- Las pruebas que pasan `configureServices` a `QepApiFactory`: llevan su propio host sobre una base prestada, porque sus servicios
  sustitutos no se pueden compartir. Si alguna resulta frecuente, el implementador puede agrupar por una clave de configuración.
  Eso queda a su criterio y se anota.
- `StartEmptyDatabaseAsync` (pruebas de migración) y `StartOwnServerAsync` (la prueba que usa `ALTER SYSTEM`).

### Limpieza al devolver un par

1. **Datos:** se borran todas las tablas de todos los esquemas, con Respawn u otro método equivalente que se explique. Se respetan
   las filas que la migración siembra y de las que dependen las pruebas: catálogos, geografía y `__ef_migrations_history`.
   - Qué tablas se conservan se decide por evidencia: un inventario de lo que la plantilla trae sembrado, no una lista inventada.
   - Si limpiar y volver a sembrar es más simple, también vale.
2. **Estado en memoria del host:** las cachés por proceso sobreviven a la limpieza de tablas. Al menos `MemoryPermissionCache` y
   `MemorySessionCache` de Bootstrapper, y todas las pruebas usan el mismo `TenantId`.
   - La limpieza tiene que invalidarlas. Por ejemplo, llamando `ITenantAccessVersion.BumpAsync` para los tenants de la prueba (es
     público) o resolviendo y vaciando las cachés.
   - El implementador inventaría las cachés singleton que cambian la respuesta de un request (ver «A investigar»). Para cada una
     decide cómo invalidarla, o saca del pool a la prueba que dependa de ella.
3. Si la limpieza falla, el par se descarta (se dispone el host y se borra la base) y no vuelve al pool.

### Workers de fondo

- Los hosts del pool arrancan **sin** `IHostedService`.
- Una prueba que necesita un worker lo declara y recibe un host propio con ese worker. Hoy se sabe de una:
  `CustomerPhoneDirectoryTests` resuelve `CustomerPhoneBackfillWorker` de `GetServices<IHostedService>()`.
- El implementador busca las demás por evidencia: pruebas que esperan un efecto de un worker (outbox, proyección de auditoría,
  backfill, envío) o que resuelven un `IHostedService`.

### Par roto

- **Se devuelve al pool** cuando la prueba termina, haya pasado o fallado: la limpieza deja el par igual que recién creado. Si un
  fallo lo descartara, los fallos en cadena se comerían la ganancia.
- **Se descarta** sólo si la limpieza lanza, si la verificación al prestarlo falla (ver «Dependencias de orden») o si el host ya no
  responde.

### Dependencias de orden: cómo se hacen visibles

Al prestar un par, el pool comprueba que la base está en su línea base: las tablas que la limpieza vacía tienen 0 filas. Si no,
falla la prueba que pide el par, con el nombre de la tabla. Así una limpieza incompleta se ve como error y no como una prueba que
pasa por suerte. Además, las pruebas del propio pool cubren:

- que una prueba no ve los datos de la anterior;
- que una caché no filtra permisos de una prueba a la siguiente.

No se agrega orden aleatorio de ejecución.

### Medición: es un punto de decisión

Lo primero del plan, antes de tocar las 760 llamadas, es medir cuánto tarda cada fase de una prueba en una clase representativa,
con `Stopwatch` y salida a la consola de pruebas: clon, arranque del host, cuerpo de la prueba y cierre.

- Se mide con la máquina en las mismas condiciones antes y después: con turno, sin otra corrida de integración y sin la suite
  completa corriendo.
- **Si clon más host más cierre no suman al menos la mitad del tiempo por prueba**, el pool no puede cumplir la meta. Se para ahí
  y se vuelve a la tarjeta con los números, sin hacer el cambio grande.
- Si suman la mitad o más, se sigue. La misma medición se repite al final y la meta se compara contra esa base.

## Restricciones

- **TDD**, con RED antes que GREEN y evidencia literal. Las pruebas del propio pool son prioridad: que una prueba no ve los datos de
  la anterior, que una caché no filtra permisos entre pruebas y que un par roto no vuelve al pool.
- Sólo `tests/`. Un paquete nuevo como Respawn va sólo en el proyecto de pruebas. `tests/ArchitectureTests/` no cambia.
- Las corridas largas van con turno (`scripts/turno.ps1`) y nunca a la vez que la suite completa.
- La rama cierra con `.\scripts\test-feature.ps1`. Además se corre `Modules.Customers.IntegrationTests` completo tres veces y se
  anotan los tiempos.

## A investigar (lo decide el implementador con evidencia)

- **Qué singletons con estado cambian una respuesta** entre pruebas. Están `MemoryPermissionCache` y `MemorySessionCache`, y hay que
  revisar las de Messaging, Automations y Siigo que usan `IMemoryCache`, y el registro de presencia en tiempo real.
- **Qué filas sembradas por la migración hay que conservar** al limpiar.
- **Qué pruebas dependen de un worker.**
- **Qué peso tiene el clon en fila frente al host.** Si el clon es la mayor parte, el pool ya lo resuelve, porque se clona una vez
  por par.

## Decisiones tomadas por la sesión (no por el owner)

Las tomó la sesión al revisar el spec; el owner puede corregirlas al aprobar:

- la medición es un punto de decisión, con el umbral de la mitad del tiempo por prueba;
- la verificación al prestar el par es el mecanismo contra las dependencias de orden;
- el par vuelve al pool aunque la prueba falle;
- la medición de antes y la de después se hacen en las mismas condiciones, con turno.

Verificado por el revisor: el sembrado de Geography y las migraciones corren al arrancar (`GeographyDatabaseInitializer`), no como
`IHostedService`, así que quitar los workers no los afecta.

## Resultado medido (2026-11-30)

- Medición por fase antes del cambio (`CustomerWriteApiTests` sola, 59 pruebas): la prueba tarda 5,5 s, de los cuales
  2,9 s son el arranque del host, 0,05 s el clon (sin espera en la fila) y 0,13 s el borrado. El montaje es el 56 %,
  así que se siguió.
- La causa de los 113-125 s por prueba en la corrida completa era la contención: ~16 clases a la vez, cada prueba
  con un host y sus 64 `IHostedService` contra el mismo Postgres. El clon en fila no era el problema.
- Proyecto completo con el pool, sobre el código final (`fbd315c6d`), tres corridas seguidas: 580/580 en 7,6, 7,5 y
  7,3 min. Ninguna con un `499` ni un `TaskCanceledException`. Antes tardaba 1 h 47 min (28-29 nov) y 1 h 57 min
  (29 nov), con 142 `499`. Sobre `a6b2253bb` ya había dado 580/580 en 7,8 y 7,7 min.
- La misma medición por fase después del cambio (`CustomerWriteApiTests`, 59 pruebas): la mediana por prueba bajó de
  5,5 s a 0,26 s y la clase, de 350 s a 51 s. El host arranca 5 veces en vez de 59 (2,1 s cada vez). Prestar el par
  cuesta 0 ms y la limpieza al devolverlo, 90 ms.
- Desviación del spec: un host que ya no responde no se descarta al prestarlo, porque ninguna prueba convertida
  dispone su fábrica. Queda para la generalización.
- Una corrida intermedia cayó entera en 1 min: Docker borró el contenedor del servidor compartido mientras arrancaba,
  y el `Lazy` guardó la falla. Se corrigió con reintento ante esos errores transitorios.

## Siguiente paso tras el piloto

Si se cumplen los tres objetivos, se crea una tarjeta por harness (Quotations, Messaging, Catalog y Tenancy) con el mismo patrón y
la medición de cada uno. Si no se cumplen, la tarjeta de Customers vuelve con los números de cada fase y la causa que quedó.
