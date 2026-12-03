# Reporte de mensajería: rendimiento de `/messaging/reports/summary`

- **Tarjeta:** <https://trello.com/c/DXMhoHyY> (`[backend]`).
- **Rama:** `fix/reporte-mensajeria-summary-lento`, desde `develop` `c8bb2a813`.
- **Estado:** D-1 a D-7 aprobadas por el owner; E-1 a E-3, F-1 y F-2 respondidas el 2026-12-03 (§ 9). **§ 9 manda** sobre lo que
  digan las secciones anteriores del candado, la migración y el tiempo de espera.
- **Fuente de las consultas:** `src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingReportSource.cs`
  (`LoadAsync`, `SessionStarts`, `OpenedByAutomation`). El handler llama `LoadAsync` dos veces (periodo actual y anterior)
  y después `ChannelsWithDataAsync` (`GetMessagingReportSummary.cs:174-181`).

## 1. Pedido (copia literal de la tarjeta)

> **Qué y por qué.** Al medir las esperas (https://trello.com/c/7ohHcTVW), el implementador midió también lo que el reporte hace hoy: las dos llamadas a `LoadAsync` de `MessagingReportSource` sumaron, con datos sintéticos:
>
> | Ventana | Tiempo |
> | --- | --- |
> | Empresa grande (2,16 M mensajes, 40 000 conversaciones), 92 días | 51 s |
> | Empresa mediana (0,81 M mensajes, 15 000 conversaciones), 92 días | 13 s |
> | Empresa grande, 24 meses | 254 a 265 s |
>
> **Límites de esa medida:** Postgres 18 de Testcontainers en el PC de desarrollo (`fsync=off`, `shared_buffers` 128 MB, `work_mem` 4 MB), 2,97 M mensajes sintéticos en 48 meses. **No es el tiempo de producción**, y no se conocen los volúmenes reales. Es lo que ya está en `develop` `d21a60aa0`; no lo causa la rama de las esperas. Yo no he repetido la medida.
>
> **Qué se pide:**
> 1. Confirmar el problema: los volúmenes reales por empresa y el tiempo real del endpoint (los datos de producción los saca el owner o los autoriza).
> 2. Buscar la causa con `EXPLAIN (ANALYZE, BUFFERS)` y proponer el arreglo: reescribir la consulta, un índice o ajustar el JIT. Un índice normal sobre `messages` bloquea la ingesta mientras se construye.
> 3. Los números del reporte no pueden cambiar: `TheScenarioProducesTheSpecNumbers` pasa sin editarse.
>
> **Sin cambio de contrato previsto.** Si el arreglo lo pide, o pide una migración con bloqueo, vuelve al owner.

Comentario de la tarjeta (2026-12-02), también literal:

> Dato leído en el código por quien escribió el spec de las esperas, sin probar: los reportes no fijan `CommandTimeout`, así que rige el de Npgsql (30 s por defecto, salvo que la cadena de conexión de producción diga otra cosa, y no la hemos visto). Con los tiempos sintéticos de esta tarjeta, un rango de 24 meses podría responder 500 `server.unexpected` hoy. Además, el frontend no aborta la petición anterior al cambiar de filtro, así que varias consultas largas pueden correr a la vez.

El punto 1 del pedido (volúmenes y tiempos de producción) **no se hizo**: no se tocó ninguna base real. Queda en D-6.

## 2. Qué se midió y cómo

**Son datos sintéticos en el PC de desarrollo, no el tiempo de producción.** Se repitió el arnés de la medición de las esperas
(plan `2026-12-02-messaging-reporte-esperas.md`, «Resultado de la medición»): la misma siembra con `setseed(0.42)`, 2 973 136
mensajes en 48 meses (tenant A: 2 162 165 mensajes y 40 000 conversaciones; tenant B: 810 971 y 15 000), Postgres 18.6 de
Testcontainers con `fsync=off`, `shared_buffers` 128 MB, `work_mem` 4 MB, `jit=on`, `jit_above_cost` 100 000. La tabla
(1 GB) no cabe en `shared_buffers`, así que las lecturas por hilo son aleatorias contra la caché del sistema.

El arnés es una prueba temporal (`ZzSummaryMeasurement`), **no commiteada**, corrida dos veces y filtrada por nombre, sin otro
`testhost` en la máquina. Ejecuta el texto literal de `LoadAsync` (los fragmentos privados se leen por reflexión) con los
parámetros posicionales, y una consulta candidata. «Actual» es el periodo actual de cada rango: 92 días = 2026-07-29 →
2026-10-29 (hora Bogotá); 24 meses = 2024-10-29 → 2026-10-29. El índice candidato existió sólo en ese contenedor.

Esta máquina estuvo más lenta que el 2026-12-02 (la siembra de A tardó 72,8 s contra 32,6 s): una sola llamada de A a 92 días
dio 59 s, cuando antes las dos sumaron 51 s. Las comparaciones valen **dentro** de la misma corrida, no contra la tabla de la
tarjeta.

| Consulta de sesiones, periodo actual | A, 92 días | B, 92 días | A, 24 meses |
| --- | --- | --- | --- |
| Hoy (`LoadAsync`, sesiones) | 58,7 s (`EXPLAIN`: 52,0 s) | 10,6 s | 179,6 s |
| Reescrita (§ 4.1), sin índice | 25,0 s (`jit=off`: 13,9 s) | 4,8 s | 81,4 s |
| Hoy + índice `(conversation_id, created_at)` | 4,5 s (`jit=off`: 1,7 s) | no medido | 35,0 s (`jit=off`: 33,9 s) |
| Reescrita + índice | 2,6 s (`jit=off`: 1,2 s) | no medido | 6,3 s (`jit=off`: 5,4 s) |

| Contactos nuevos (`LoadAsync`, segunda consulta), periodo actual | A, 92 días | A, 24 meses |
| --- | --- | --- |
| Hoy | 7,4 s (`jit=off`: 5,8 s) | 20,4 s |
| Hoy + índice | no medido | 10,9 s |

Cada celda es **una sola corrida**. Las que llevan índice se tomaron con la caché ya caliente; la primera pasada justo después
de crear el índice fue mucho más lenta (el `EXPLAIN` de «hoy + índice» a 92 días: 26,1 s; el de «reescrita + índice» a 24 meses:
23,9 s). No se midió en frío con `pg_buffercache_evict_all()`, como sí se hizo con las esperas.

**Equivalencia:** la reescrita devolvió exactamente las mismas filas que la de hoy (`EXCEPT ALL` en los dos sentidos, 0 y 0) en
A 92 días (22 709 sesiones), B 92 días (8 335) y A 24 meses (118 509). Los datos sintéticos no tienen conversaciones importadas
ni de eco: esas ramas no quedaron cubiertas por la comparación (§ 6).

## 3. Causa, con evidencia

Plan completo de la consulta de sesiones de hoy, A a 92 días, en el `EXPLAIN (ANALYZE, BUFFERS)` de la primera corrida.

### C-1. Un `LATERAL` por sesión que lee el hilo entero (lo principal)

Por cada una de las 22 709 sesiones corren cinco `LATERAL` sobre `messages`: el fin de la sesión (`e`), el entrante de arranque
(`si`), la primera respuesta (`fo`), la primera respuesta humana (`fm`) y el primer entrante de la conversación (`fe`). Todos filtran
por `created_at`, pero el único índice por conversación es `IX_messages_thread` `(conversation_id, occurred_at, id)`, que no tiene
`created_at`. Entonces cada `LATERAL` lee **el hilo completo** y descarta casi todo:

- `e`, `si` y `fe`: `Bitmap Heap Scan` con 151,89 filas por vuelta, `loops=22709`, `Heap Blocks: exact=1852979` **cada uno**.
- `fo` y `fm`: `Index Scan using IX_messages_thread`, `Rows Removed by Filter: 153` por vuelta, `loops=21761`, y en cada fila
  saliente se evalúan las subconsultas de `AutomaticOutbound` (`loops=78679` y `78028` sólo en `fo`).
- Total: `shared hit=9 945 352 read=946 714` (10,9 M de accesos a páginas de 8 KB, casi todos aciertos de caché, para 22 709 filas). El `Append` de los arranques termina a los 12,4 s; el
  resto, hasta 52 s, son los `LATERAL`.

El costo crece con **sesiones por conversación × largo del hilo**, no con los mensajes de la ventana: la conversación que se
reabre 900 veces lee su hilo de 11 914 mensajes 900 veces por cada `LATERAL`. Por eso 24 meses no cuesta 8 veces 92 días sino
más (180 s contra 59 s), y por eso empeora con los clientes de larga data, que son justo los de las empresas grandes.

### C-2. Los arranques ordenan el hilo de cada conversación

`OpenedByAutomation` busca el primer mensaje de la conversación con `ORDER BY op.created_at, op.id LIMIT 1`. Sin índice por
`created_at`, lee y ordena el hilo entero (`top-N heapsort` sobre ~53 filas) para cada conversación candidata:

- A, 92 días: 2 404 conversaciones creadas × 0,41 ms y 6 458 con entrante × 0,96 ms ≈ 7,2 s de los 12,4 s del `Append`.
- A, 24 meses: 20 005 × 0,59 ms y 24 237 × 0,87 ms ≈ 33 s.

Con el índice candidato el mismo nodo pasa a `Index Scan using zz_conv_created … rows=2.00`: lee dos filas en vez del hilo.

### C-3. JIT

Los costos estimados (10⁸) superan `jit_above_cost`, así que cada consulta compila: `JIT … Total 3727 ms` en la de sesiones y
633 ms en la de contactos nuevos, a 92 días. Con `jit=off` la reescrita bajó de 25,0 s a 13,9 s; con índice, de 2,6 s a 1,2 s.
Es lo mismo que ya se vio en las esperas (plan del 2026-12-02, punto 1).

### C-4. Contactos nuevos

La segunda consulta de `LoadAsync` lee el hilo de cada conversación con entrante en la ventana para su `min` (6 458 × 0,85 ms a
92 días). No es cuadrática, pero a 24 meses son 20,4 s. El índice la baja a 10,9 s sin tocar el texto; `CASE WHEN imported THEN
occurred_at …` impide que el índice responda el `min` solo.

### C-5. Lo que pasa cuando tarda

Lo que se lee en el código, sin probarlo: Messaging registra `UseNpgsql` sin `CommandTimeout`
(`MessagingInfrastructureExtensions.cs:25-26`), así que rige el de Npgsql (30 s) salvo que la cadena de conexión de producción
diga otra cosa; si vence, la excepción cae en el caso por defecto de `ApiExceptionHandler` y sale 500 `server.unexpected`.
**Hay una contradicción que no resolví:** en el arnés de las esperas cada `LoadAsync` de 24 meses tardó ~127 s y no falló, con la
cadena de las pruebas. O esa cadena trae otro `Command Timeout`, o el vencimiento no se aplica como se cree. Se verifica en la
implementación (§ 5, T-5) antes de decidir D-5.

## 4. Diseño

Tres piezas independientes. Ninguna cambia el contrato HTTP ni los números. La 4.1 y la 4.3 no tocan el esquema; la 4.2 sí.

### 4.1 Reescribir la consulta de sesiones: un barrido por conversación

Se conserva `SessionStarts` (los mismos arranques, el mismo texto que usa `ChannelsWithDataAsync`) y se cambia lo que viene
después: en vez de cinco `LATERAL` por sesión, se leen **una vez** los mensajes de las conversaciones con sesiones, desde su primer
arranque, y cada mensaje se asigna a su sesión contando los `Reopened`.

La idea que lo hace exacto: una sesión que arranca en `S` termina en el primer `Reopened` con `created_at > S`. Si `seg` es la
cantidad de `Reopened` con `created_at <= t` (ventana `RANGE … CURRENT ROW`, que incluye los empates), la sesión de `S` contiene
exactamente los mensajes con el mismo `seg` que `S` y `created_at >= S`. Los empates salen bien: el entrante y su `Reopened` con
el mismo `created_at` quedan en la sesión nueva, que es lo que hace hoy `i.created_at >= s.session_start` /
`i.created_at < s.session_end`; y dos arranques con el mismo instante comparten tramo, como hoy.

Forma (la versión medida está en el arnés; los fragmentos `Reply`, `HumanAuthor` y `AutomaticOutbound` no cambian y se evalúan
una vez por mensaje):

```sql
WITH starts AS (/* SessionStarts, sin cambios */),
s    AS MATERIALIZED (SELECT st.*, row_number() OVER () AS sess_no FROM starts st WHERE {3}::text IS NULL OR st.channel = {3}::text),
conv AS MATERIALIZED (SELECT conversation_id, min(session_start) AS first_start FROM s GROUP BY conversation_id),
m    AS MATERIALIZED (   -- una lectura por conversación
  SELECT x.conversation_id, x.id, x.created_at, x.sent_by_member_id,
         (x.direction = 3 AND x.kind = 13 AND x.details->>'type' = 'Reopened') AS is_reopen,
         (x.direction = 1 AND NOT x.imported AND x.kind <> /*Reaction*/) AS is_start_in,
         /*Reply("x")*/ AS is_reply, /*HumanAuthor("x")*/ AS by_human
  FROM conv JOIN messaging.messages x ON x.conversation_id = conv.conversation_id
  WHERE x.tenant_id = {0} AND x.created_at >= conv.first_start),
fe   AS (/* primer entrante de cada conversación, una vez por conversación */),
tl   AS MATERIALIZED (   -- mensajes y arranques en la misma línea de tiempo
  SELECT t.*, count(*) FILTER (WHERE t.is_reopen)
              OVER (PARTITION BY t.conversation_id ORDER BY t.at RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS seg
  FROM (SELECT …, NULL AS sess_no FROM m UNION ALL SELECT …, s.sess_no FROM s) t),
j    AS MATERIALIZED (   -- cada mensaje con la sesión a la que pertenece
  SELECT k.sess_no, r.* FROM tl k JOIN tl r
    ON r.conversation_id = k.conversation_id AND r.seg = k.seg AND r.sess_no IS NULL AND r.at >= k.at
  WHERE k.sess_no IS NOT NULL),
si AS (SELECT sess_no, min(at) FILTER (WHERE is_start_in) AS at FROM j GROUP BY sess_no),
rp AS (SELECT j.sess_no, min(j.at) FILTER (WHERE j.is_reply) AS fo,
              (array_agg(j.at ORDER BY j.at, j.id) FILTER (WHERE j.is_reply AND j.by_human))[1] AS fm_at,
              (array_agg(j.sent_by_member_id ORDER BY j.at, j.id) FILTER (WHERE j.is_reply AND j.by_human))[1] AS fm_member
       FROM j JOIN si USING (sess_no) WHERE j.at > si.at GROUP BY j.sess_no)
SELECT … FROM s LEFT JOIN si … LEFT JOIN rp … LEFT JOIN fe …
```

Medido: la parte nueva (ventana y uniones) cuesta menos de 1 s a 92 días y ~6 s a 24 meses. **Sola no alcanza**: lo que queda
son lecturas aleatorias del hilo por conversación, tres o cuatro veces (los dos `OpenedByAutomation` de C-2, `m` y `fe`), cada una
de 0,6 a 1 ms por conversación. A 24 meses son 38,6 s de arranques, 21 s de `m` y 19 s de `fe`.

Dos ajustes que no medí y que la implementación debería probar: calcular `fe` desde la misma lectura que `m` (hoy `m` filtra
`created_at >= first_start` y `fe` vuelve a leer el hilo), y leer los hilos de `OpenedByAutomation` en esa misma pasada. Mi
estimación, por los nodos medidos, es que sin índice dejarían 24 meses entre 25 y 40 s: siguen por encima de 30 s.

### 4.2 Índice `(conversation_id, created_at)` sobre `messaging.messages`

`IX_messages_conversation_created` `(conversation_id, created_at)`, creado con `CREATE INDEX CONCURRENTLY IF NOT EXISTS`. Es el
mismo candidato que ya aparecía en la medición de las esperas (bajaba `WaitsSql` de 4,1 a 2,7 s a 92 días con `jit=off`).

Por qué funciona: cada `LATERAL` de hoy pasa a leer sólo el tramo de su sesión, y `OpenedByAutomation` lee dos filas en vez de
ordenar el hilo (C-2). Con la consulta de hoy, A a 92 días baja de 58,7 s a 4,5 s; con la reescrita, a 2,6 s, y 24 meses a 6,3 s.

Cuánto cuesta, sin medir: una entrada más (uuid + timestamptz, ~40 B con sobrecarga) por cada mensaje insertado, en la tabla que
recibe todo el tráfico de los webhooks; en el contenedor sintético serían del orden de 100 MB para 3 M de filas (estimado, no
medido). Lo que sí está medido es que lo usan las consultas del reporte; ninguna otra consulta lo necesita.

Cómo se crea es la parte delicada (D-2):

- No hay precedente de `CONCURRENTLY` en las migraciones del repo. El índice anterior del reporte
  (`20261028213648_AddMessagingReportIndexes`, `IX_messages_tenant_created`) se creó con `CREATE INDEX` normal, que bloquea las
  escrituras de `messages` mientras se construye.
- `CREATE INDEX CONCURRENTLY` no corre dentro de una transacción: en EF va con `migrationBuilder.Sql(…, suppressTransaction: true)`.
- Las migraciones corren al arrancar, bajo `pg_advisory_xact_lock` en una transacción de **otra** conexión (`StartupLock.cs:92-116`).
  `CONCURRENTLY` espera a las transacciones con instantáneas más viejas; esa transacción está ociosa y en `READ COMMITTED` no
  debería retener `xmin`, pero **no lo verifiqué**. Si esperara, el arranque se colgaría. Se prueba en T-2.
- Si `CONCURRENTLY` falla a medias deja el índice `INVALID`, y `IF NOT EXISTS` lo daría por creado. La migración debe detectarlo
  (`pg_index.indisvalid`) y, si está inválido, `DROP INDEX CONCURRENTLY` y volver a crearlo. Ese `DROP` quita un índice, no datos:
  no choca con la regla «una migración nunca borra datos», pero se le informa al owner igual.
- El pod no queda listo hasta terminar la migración. Con la tabla de producción no sé cuánto tarda; por eso D-2 ofrece crearlo a
  mano antes del despliegue.

### 4.3 Las consultas del reporte sin JIT

Las consultas de `MessagingReportSource` corren en una transacción de solo lectura con `SET LOCAL jit = off`. Ahorra ~3,7 s por
consulta de sesiones en estos datos, y con el índice es la mitad del tiempo que queda (2,6 → 1,2 s). Alternativa:
`ALTER ROLE … SET jit = off` en producción, fuera del repo, que apaga el JIT para todo el backend (D-4). La de las esperas
(`WaitsAsync`) se beneficia igual: el plan del 2026-12-02 midió entre 1,7 y 2,6 s de JIT en cada corrida.

### 4.4 Lo que no se toca

- `SessionStarts`, `AutomaticOutbound`, `Reply`, `HumanReply`, `HumanAuthor`: mismo texto, misma única definición.
- `ChannelsWithDataAsync`, `ResolutionsAsync`, `AttendedContactsAsync`, `WaitsAsync`: sin cambios de texto (sí ganan con el índice
  y con 4.3 si se aplica a todo el source).
- La consulta de contactos nuevos: sin cambios de texto en esta rama (D-3).
- El contrato HTTP, los DTO y el handler.

## 5. Plan de pruebas

La medida de rendimiento no entra en la suite (son minutos de siembra). Lo que amarra el cambio es que los números no se muevan.

**Antes de tocar nada (línea base, GREEN sobre `develop`):**

- T-0. Correr, filtradas, `MessagingReportApiTests` (incluye `TheScenarioProducesTheSpecNumbers`), `CoexistenceReportTests`,
  `MessagingReportWaitsTests` y `MessagingReportIndexTests`, y guardar la salida como evidencia.
- T-1. Pruebas de caracterización nuevas en `MessagingReportApiTests` para los bordes que la reescrita trata distinto por dentro,
  que deben pasar **ya** sobre el código de hoy: dos `Reopened` con el mismo `created_at`; un `Reopened` en el mismo instante que la
  creación de la conversación; un entrante con el mismo `created_at` que su `Reopened` (H-3 de las esperas); una sesión sin
  entrante (S3); una sesión que arranca en el periodo y termina después de él; una conversación importada (rama 3) y una abierta por
  campaña (rama 4) con respuestas antes y después de su primer entrante; y un `Reopened` con `created_at` anterior a la creación
  (dato raro: el fin de la sesión de creación tiene que salir igual). Cada una se escribe, se ve en verde sobre el código de hoy y
  se commitea antes de la reescritura.

**RED → GREEN:**

- T-2 (índice). `MessagingReportIndexTests` suma `[InlineData("IX_messages_conversation_created")]` y comprueba además
  `pg_index.indisvalid`. RED: falla en la aserción (el índice no existe), evidencia la salida de la prueba. GREEN: la migración. La
  prueba corre las migraciones por el mismo camino del arranque, así que también demuestra que `CONCURRENTLY` no se cuelga con el
  candado (§ 4.2).
- T-3 (reescritura). No tiene RED natural: es la misma salida, más rápida. La evidencia es T-0 y T-1 en verde **antes** y **después**,
  sin editar ninguna prueba, más una corrida del arnés de medición (§ 2) con la comparación `EXCEPT ALL` en cero.
- T-4 (JIT). Una prueba que ejecuta `SHOW jit` por el mismo camino que usan las consultas del source (el helper que abre la
  transacción con `SET LOCAL`). RED: devuelve `on`. GREEN: `off`.
- T-5 (tiempo de espera). Antes de decidir D-5: una prueba que ejecuta `SELECT pg_sleep(…)` por el `MessagingDbContext` de la app
  con la cadena de las pruebas, para saber qué `CommandTimeout` rige de verdad y explicar la contradicción de C-5.

**Al cerrar la rama:** `.\scripts\test-feature.ps1`, según `CLAUDE.md`. La migración se revisa y se le informa al owner antes del
merge (regla de migraciones), aunque no borre datos.

## 6. Riesgos

- **Datos sintéticos.** No se sabe cuánto se parecen al reparto real: sesiones por conversación, largo de los hilos, si los clientes
  grandes tienen hilos de miles de mensajes. Si en producción hay pocas reaperturas por conversación, C-1 pesa menos y C-2 más.
- **Caché.** Las celdas con índice se midieron en caliente; en frío fueron cinco a diez veces más lentas. En producción, el tamaño de
  `shared_buffers` y de la caché del sistema decide cuál de los dos se parece más.
- **Ramas sin cubrir.** La comparación no tuvo conversaciones importadas ni nacidas de eco (los datos sintéticos no las traen). T-1
  las cubre con casos chicos; no hay medida de volumen para ellas. La rama 3 de `SessionStarts` recorre **todas** las conversaciones
  importadas del tenant en cada consulta, sin acotar por ventana: con mucho historial importado puede pesar, y no se midió.
- **Ingesta.** El índice suma escritura a cada mensaje. No se midió el efecto en la ingesta.
- **Arranque.** Una migración con `CONCURRENTLY` alarga el arranque del pod el tiempo que tarde el índice, y puede colgarlo si el
  candado retiene una instantánea (no verificado).
- **Memoria.** La reescrita materializa los mensajes de las conversaciones con sesiones (a 24 meses, 1,2 M filas, con ordenamientos a
  disco de 85 MB por `work_mem` 4 MB). Va a disco temporal, no a la RAM del pod; en Postgres sí ocupa espacio temporal.
- **Concurrencia.** El frontend no aborta la petición vieja al cambiar un filtro; con 24 meses en decenas de segundos, varias
  consultas largas pueden correr a la vez. Este spec no lo arregla.

## 7. Decisiones abiertas

- **D-1. ¿Se crea el índice `IX_messages_conversation_created` `(conversation_id, created_at)`?** Recomendación: **sí**. Es lo único
  medido que deja 24 meses por debajo de 30 s (6,3 s con la reescrita, 35 s con la consulta de hoy). Sin él, lo mejor medido son 81 s.
  Exige migración sobre `messages`: **decisión del owner**.
- **D-2. ¿Cómo se crea?** (a) Migración EF con `CREATE INDEX CONCURRENTLY IF NOT EXISTS` (`suppressTransaction: true`) y reparación
  del índice inválido; corre sola al arrancar. (b) Lo mismo, pero el owner lo crea a mano en producción antes del despliegue, y la
  migración lo encuentra hecho. (c) `CREATE INDEX` normal, como `AddMessagingReportIndexes`: bloquea la ingesta mientras se
  construye. Recomendación: **(a), con la opción (b) para producción** si el owner prefiere no alargar el arranque; nunca (c).
  **Decisión del owner.**
- **D-3. ¿Se reescribe también la consulta de contactos nuevos?** Con el índice queda en 10,9 s a 24 meses (sintético). Recomendación:
  **no en esta rama**; se mide de nuevo después del índice y, si hace falta, tarjeta aparte. No cambia contrato.
- **D-4. ¿JIT apagado dónde?** (a) `SET LOCAL jit = off` en las consultas de `MessagingReportSource` (código, se prueba con T-4).
  (b) `ALTER ROLE` en producción, para todo el backend. (c) Dejarlo. Recomendación: **(a)**: acotado al reporte, versionado y sin
  tocar infraestructura.
- **D-5. CAMBIADA por E-3 y F-2 (§ 9): el tope es de 45 s por sentencia y al vencer sale 422 en `from`, no 500.** Texto original:
  **¿Tiempo de espera explícito para el reporte?** Hoy no hay. Opciones: (a) fijar un `CommandTimeout` propio para las consultas
  del reporte (por ejemplo 120 s, por debajo de los 240 s del ingress), que sigue saliendo como 500 `server.unexpected`; (b) además un
  código propio para «tardó demasiado», que **sí** cambia el contrato (un código de error nuevo para el frontend). Recomendación:
  **(a)**, después de T-5, y (b) sólo si el owner lo pide. (b) es decisión del owner.
- **D-6. Datos de producción.** Para confirmar el problema (punto 1 del pedido) hacen falta, por tenant: mensajes, conversaciones,
  reaperturas por conversación (p50, p99, máximo) y el tiempo real del endpoint. Recomendación: que el owner saque esos conteos (son
  agregados, sin texto ni teléfonos) o autorice la consulta. No bloquea implementar D-1, D-3 y D-4.
- **D-7. ¿Se commitea el arnés de medición?** (a) Como prueba con `Skip` y su propio nombre, para repetir la medida en el Mac del owner.
  (b) No, como hasta ahora. Recomendación: **(a)**, filtrado por nombre y fuera del gate; sin eso, cada medida se reescribe desde cero.

## 8. Qué no se midió

- Producción: volúmenes, reparto, tiempo del endpoint, `shared_buffers` real.
- En frío con la caché vaciada (`pg_buffercache_evict_all()`); sólo la primera pasada tras crear el índice.
- B a 92 días con índice; la reescrita con `fe` y `OpenedByAutomation` en la misma lectura (§ 4.1); contactos nuevos con `jit=off` a 24 meses.
- El tiempo de crear el índice con `CONCURRENTLY`, su tamaño real y su efecto en la ingesta.
- El periodo anterior de cada rango por separado (el handler corre los dos; sumando, el tiempo del endpoint es aproximadamente el doble
  de cada celda del periodo actual, más `ChannelsWithDataAsync`).
- El `CommandTimeout` efectivo (C-5).

## 9. Respuestas del owner y lo que se implementó (2026-12-03)

Respuesta en la tarjeta a F-1 y F-2 (2026-12-03, 08:30), literal, como la transmitió la sesión que coordina:

> cambiar: f-1 como es para eliminar un indice apruebo la migración con drop / f-2 lo recomendado

### E-1. El candado de arranque sondea

Lo que decía § 4.2 era falso: la sesión del candado **sí** retenía `backend_xmin`, la que lo tenía (Npgsql deja abierto el portal
sin nombre del último `SELECT`) y la que lo esperaba. Un pod esperando en `pg_advisory_xact_lock` trababa el
`CREATE INDEX CONCURRENTLY` del otro, sin deadlock detectable, y al cortarse quedaba el índice `INVALID`.

`StartupLock` ahora prueba con `pg_try_advisory_xact_lock` cada 500 ms, y después de cada intento manda una sentencia de utilidad que
cierra el portal. Cada intento va en su propia transacción: `CONCURRENTLY` anota a quien tenga una instantánea en ese momento y espera
a que termine su **transacción**, no sólo la instantánea. La clave es la misma, así que pods viejos y nuevos siguen excluyéndose.

### E-2 y F-1. La migración del índice

F-1: el owner autoriza `DROP INDEX` **sólo** para `messaging."IX_messages_conversation_created"` y su copia `_invalid`. La migración
`20261203125545_AddMessagesConversationCreatedIndex` no toca datos, columnas ni otros índices:

1. si hay un inválido y otra sesión todavía construye un índice sobre la tabla, falla con `55006` sin tocar nada;
2. suelta un `_invalid` sobrante de una corrida que murió;
3. si el índice está `INVALID`, lo renombra a `_invalid`;
4. `CREATE INDEX CONCURRENTLY IF NOT EXISTS`: con uno válido no hace nada;
5. suelta el renombrado;
6. si el índice no existe o no es válido, falla con `55006` y no queda en el historial: otra construcción pudo aparecer después del
   paso 1 y fallar mientras el paso 4 esperaba. El siguiente arranque lo reconstruye.

`Down` suelta el índice. Es aditiva: el código viejo no nota el índice.

**Tiempo de espera:** 1800 s sólo para ella (`MessagingDatabaseInitializer`); las demás migraciones y la app conservan el suyo. Va por
encima de los 180 s del `startupProbe` a propósito: si cortara el cliente, cada arranque cancelaría la construcción y empezaría de cero.

**El `55006` sí reinicia el pod en bucle mientras dura la construcción, y se acaba solo:** ningún reinicio toca el índice, y cuando
termina, el siguiente arranque lo encuentra válido. Esperar dentro de la migración no lo evita (el probe mata al pod a los 180 s) y
apartar un índice a medio construir sería un bucle sin fin. Entre tanto atienden los pods viejos. Un autovacuum sobre `messages` da el
mismo `55006`, pero sólo si además hay un índice inválido. El rollout puede darse por vencido (`progressDeadlineSeconds`) antes de que
termine.

**Riesgo del despliegue:** un pod con el código **anterior** que espere el candado mientras la migración crea el índice la traba (probado:
el `CREATE` venció y quedó `indisvalid = false`). Puede pasar si un pod viejo se reinicia durante el rollout. Con el índice ya creado a
mano no pasa: la migración no espera a ninguna instantánea
(`TheMigrationKeepsAValidHandMadeIndexWithoutWaitingForOtherSnapshots`).

### SQL manual, antes del despliegue

**Recomendación firme: crea el índice a mano antes de desplegar.** Así la migración no construye nada, el arranque no se alarga y
desaparecen los dos riesgos de arriba (el pod viejo que traba el índice y el bucle del `55006`). La migración queda como red.

Lo corre el owner en producción, por conexión directa y no por PgBouncer, **fuera de una transacción** y una sentencia a la vez. No
bloquea la ingesta. Se despliega sólo después de que termine y la verificación dé `true`.

```sql
-- 1. Crear
SET statement_timeout = 0;
SET lock_timeout = 0;
CREATE INDEX CONCURRENTLY IF NOT EXISTS "IX_messages_conversation_created"
    ON messaging.messages (conversation_id, created_at);

-- 2. Verificar: indisvalid = true, y la definición es btree (conversation_id, created_at)
SELECT i.indisvalid, pg_get_indexdef(i.indexrelid)
FROM pg_index i
WHERE i.indexrelid = 'messaging."IX_messages_conversation_created"'::regclass;

-- Avance, desde otra sesión
SELECT pid, phase, blocks_done, blocks_total, lockers_done, lockers_total FROM pg_stat_progress_create_index;
```

**Si da `indisvalid = false`:** primero confirma con la consulta de avance que nadie lo sigue construyendo. Si está vacía, suéltalo y
repite el paso 1 (es un índice, no datos):

```sql
DROP INDEX CONCURRENTLY messaging."IX_messages_conversation_created";
```

Si prefieres no repetirlo a mano, la migración lo reemplaza al arrancar.

### E-3 y F-2. Tope de 45 s por sentencia

`SET LOCAL statement_timeout = '45s'` en la transacción de sólo lectura de `MessagingReportSource.ReadAsync`. Al vencer, el `57014` se
traduce en Infrastructure a `ValidationException`: **422 `validation.failed` con `errors.from`** = «El reporte tardó demasiado. Elige un
rango de fechas más corto e intenta de nuevo.», como `MessageSearch` con `q`. Aplica a todas las consultas del reporte, también a
`/reports/waits/summary`. No hay código nuevo, pero la ruta pasa de 500 a 422 en ese caso. Si cancela el cliente, sigue saliendo
`OperationCanceledException`. Un `pg_cancel_backend` a mano también da 422: trae el mismo `57014`.

El `CommandTimeout` de 120 s del cliente queda por si Postgres no contesta, y ahí sí sale 500.

Tres límites que tienes que conocer:

- **El tope es por sentencia, no por petición.** `/summary` corre 7 (sesiones y contactos nuevos de los dos periodos, canales con datos,
  resoluciones y contactos atendidos). El peor caso, 7 × 45 s = 315 s, pasa los 240 s del ingress: ahí el cliente ve el corte del
  ingress y no el 422.
- **Si vence `AttendedContactsAsync`, acortar el rango no ayuda.** Sus ventanas son fijas (hoy, 7 días, 30 días, este mes) y no dependen
  de `from` ni `to`, pero el mensaje pide igual un rango más corto.
- **El copiloto recibe el vencimiento como `InvalidArguments`.** `CopilotToolExecutor` traduce toda `ValidationException` así, y
  `get_messaging_summary` no distingue «tardó demasiado» de un argumento malo. Antes le llegaba como un error sin manejar.

### Lo implementado difiere de § 4.1

No es el barrido único por conversación. Sólo salieron del `LATERAL` por sesión dos cosas: el **fin de la sesión** (los `Reopened` del
tenant se leen una vez y se numeran) y el **primer entrante** de la conversación (una vez por conversación). El entrante de arranque
(`si`), la primera respuesta (`fo`) y la primera respuesta humana (`fm`) siguen siendo un `LATERAL` por sesión: con el índice leen sólo
su tramo.

Última medida (2026-12-03, arnés a escala 1, datos sintéticos en el PC de desarrollo, **con** el índice y sin JIT en las dos consultas;
A: 2 408 992 mensajes y 264 984 `Reopened`; B: 897 017 mensajes). Una corrida; en cada ronda la nueva va primero, así que la caché
favorece a la referencia. «Referencia» es la consulta de cinco `LATERAL` por sesión:

| Caso | Sesiones | Nueva | Referencia | `LoadAsync` (con contactos nuevos) |
| --- | --- | --- | --- | --- |
| A, 92 días | 32 893 | 2,6 s | 9,8 s | 4,7 s |
| B, 92 días | 12 516 | 1,0 s | 2,2 s | 1,1 s |
| A, 24 meses | 170 851 | 12,8 s | 139,4 s | 33,7 s |
| A, 1 día de hace 18 meses (tres rondas) | 218 | 321, 286 y 293 ms | 258, 262 y 224 ms | 0,8 s |

Las filas salieron iguales una a una en los cuatro casos.

**El rango corto y antiguo es el caso malo de la nueva:** lee los `Reopened` del tenant desde el inicio del rango hasta hoy, aunque el
rango sea de un día. Cuesta entre 24 y 69 ms más que la referencia, con 2,4 millones de mensajes. No es relevante para quien mira el
reporte, y la consulta se queda como está.

### D-6. Volumen real, medido

En `dev_qep`, la copia local de producción, `messaging.messages` tiene **119 832 filas y 100 MB**, en **10 248 conversaciones** (dato de
la sesión que coordina). Son unas 25 veces menos mensajes que la siembra sintética: los tiempos de arriba son un techo, no lo que hoy
ve un cliente. Falta el tiempo real del endpoint en producción.

### Sin verificar

El comportamiento por PgBouncer, el tiempo del índice en producción, y que Postgres siga construyendo cuando Kubernetes mata al pod.

Risk: medio — la reescrita cambia por dentro la consulta que da los números del reporte (lo cubren T-0, T-1 y la comparación fila a fila), y el índice es una migración sobre la tabla que recibe la ingesta, con `CONCURRENTLY` sin precedente en el repo y efecto en el arranque sin verificar.
