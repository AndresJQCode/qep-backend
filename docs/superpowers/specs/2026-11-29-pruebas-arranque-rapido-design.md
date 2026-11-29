# Arranque rápido de las pruebas de integración

Tarjeta: <https://trello.com/c/PZ67naBf>. Rama `perf/postgres-migrada`.

## Pedido

Del owner, 2026-11-29:

> tengo un problema con la corrida de las pruebas unitarias y las de integración y es que tardan mucho al rededor de 11
> horas, esto es inviable para desarrollar, necesito que analices como está el proyecto y que indiques como puedo mejorar
> esta parte y no tardar tanto o como se deberían correr para que no tarden tanto […] lo que busco es poder hacer aunque
> sea con un ajuste peqeño no tener que esperar 11 horas para esperar el resultado de los test

Y, a «¿Sigo con la imagen de Postgres ya migrada, midiendo primero en Loans cuánto de esos 25 s es migración?»: «Sigue
con opus».

## Lo medido

En los `.trx` de la suite del 2026-11-28, 3896 pruebas de integración que levantan su propio Postgres y su propio host
suman 69 h de las 69,4 h de integración: unos 25 s cada una. Una sonda en `Modules.Loans.IntegrationTests` (una prueba
sola, la máquina libre) cronometró cada fase:

| Fase | Hoy | Con los dos cambios |
|---|---:|---:|
| Contenedor de Postgres | 4,4 s (`initdb` completo) | 3,3 s por Testcontainers (0,6 s con `docker run` solo) |
| Host con las migraciones de 33 `DbContext` | ~10 s en caliente (15 s el primero del proceso) | ~2,4 s (sólo revisa el historial) |
| Apagar el host | **8,2 s** | 0,03 s |

La clase completa de Loans, con 4 hilos, pasó de 25,0 a 13,1 s por prueba y de 10,5 a 6,6 min (88 y 92 pruebas, todas en
verde): menos que la suma de la tabla, porque con varios hilos manda la competencia por la máquina.

Los 8,2 s del apagado no son de ningún servicio: detenidos todos a la vez terminan en 81 ms. Son el `Dispose` del SDK de
OpenTelemetry, que intenta enviar trazas y métricas a `localhost:4317`, donde no escucha nadie. `QepObservability`
registra los exportadores OTLP siempre, y sin endpoint caen al de por defecto. Messaging lo había encontrado y lo apagó
sólo en su harness (`OTEL_SDK_DISABLED`, `f7315f074`); los otros 163 hosts de prueba siguen pagándolo. El owner ya había
decidido el arreglo (`docs/estado.md`, «Defectos conocidos»): «OTLP sólo con endpoint configurado».

## Cambio 1: OTLP sólo con endpoint configurado

`QepObservability.AddQepObservability` registra el exportador OTLP de trazas y el de métricas sólo si hay un endpoint:
`OpenTelemetry:Endpoint` (URI absoluta), `OTEL_EXPORTER_OTLP_ENDPOINT`, o la variable del tipo de señal
(`OTEL_EXPORTER_OTLP_TRACES_ENDPOINT`, `OTEL_EXPORTER_OTLP_METRICS_ENDPOINT`). La instrumentación sigue registrada.

- **Producción no cambia:** `k8s/prod-configMap.yaml` fija `OTEL_EXPORTER_OTLP_ENDPOINT`, y
  `ProductionConfigurationExportsToOtelExporterOtlpEndpoint` lo sigue amarrando.
- **Local sin colector:** deja de intentar exportar a la nada. Quien levante un colector pone
  `OpenTelemetry__Endpoint`, como ya dice el README.
- **Pruebas:** los harness fijan `OpenTelemetry:Endpoint` vacío, así que ninguno registra exportador. Las 164 factorías
  se arreglan sin tocarlas.

## Cambio 2: imagen de Postgres ya migrada

Cada prueba sigue teniendo su propio contenedor (decisión del owner, `CLAUDE.md` § Verificación: aislamiento sobre
velocidad). Lo que cambia es la imagen de la que arranca: una local, `qep-postgres-migrada:<hash>`, con la base como la
deja un primer arranque del host (migraciones y semillas de arranque de `Development`, con `Seed:Enabled=false`). El host
de la prueba vuelve a correr su arranque sobre ella, y como todo es idempotente sólo revisa el historial.

- **Dónde:** `tests/Shared/MigratedPostgres.cs`, compilado dentro de cada proyecto `*.IntegrationTests` por
  `tests/Directory.Build.props` (enlazado, sin proyecto ni referencia nueva). Cada `StartDatabaseAsync` de un harness
  le pasa cómo arrancar su propia factoría para migrar.
- **Hash:** SHA-256 de los assemblies de producción que vienen junto a las pruebas (`Api`, `Bootstrapper`,
  `BuildingBlocks.*`, `Modules.*` que no sean de pruebas), la imagen base y la versión de la receta. Cualquier cambio de
  código de producción da una imagen nueva; construirla cuesta lo que un arranque con migraciones, una vez.
- **Construcción:** por la CLI de `docker`, con `PGDATA` fuera del `VOLUME` de la imagen base (si no, `docker commit` no
  guarda los datos), `CHECKPOINT` y `pg_ctl stop -m fast` antes del commit (con `docker stop` la base queda sucia y cada
  contenedor hace recuperación: 22 s en vez de 0,6 s). Un candado de archivo evita que dos procesos la construyan a la
  vez.
- **Limpieza:** al construir una, borra las `qep-postgres-migrada` de más de 3 días que no estén en uso.
- **Lo que no cambia:** `StartEmptyDatabaseAsync` (pruebas de migración), las réplicas a mano de
  `Bootstrapper.UnitTests` y las pruebas de semillas siguen con `postgres:18-alpine` vacío.
- **Salida de emergencia:** `QEP_TEST_POSTGRES_MIGRATED=0` vuelve al camino de hoy.

## Fuera de alcance

- `RateLimiterRelease` en un helper compartido (la otra mitad de la decisión del owner): retiene cada host en memoria
  durante la corrida, que se hace más lenta a medida que avanza. Tarjeta aparte.
- Compartir contenedor entre clases: lo descarta la decisión del owner.

## Cómo se prueba

- Cambio 1: `ObservabilityConfigurationTests` (sin endpoint, ningún exportador; con cualquiera de las variables, los dos).
- Cambio 2: la sonda de Loans antes y después, la clase completa de Loans antes y después, y cada proyecto de integración
  que cambie su harness, corrido entero.

Risk: medio. El cambio 1 toca la configuración de producción de observabilidad (cubierta por su prueba). El cambio 2
cambia de qué base parte cada prueba de integración: una prueba que dependa de una base recién creada fallaría y se ve al
correr su proyecto.
