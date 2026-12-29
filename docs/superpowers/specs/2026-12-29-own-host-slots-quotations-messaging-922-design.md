# Máximo de hosts propios en las pruebas de Quotations y Messaging

Fecha: 2026-12-29 · Tarjeta: https://trello.com/c/41AR4yTw · Precedente: `OwnHostSlots` en Tenancy (2026-11-30) y Wms (tarjeta 920)

## Pedido (copia literal)

> «Sigue con las 5 frágiles»

## Causa

Suite completa del 2026-12-28 (`a4a52310e`, Mac, 8 núcleos). Las cinco rojas son pruebas de host propio: arrancan su API con sus ~64
`IHostedService`. Los dos proyectos corren 16 pruebas a la vez y no limitan cuántas de esas son de host propio.

| Proyecto | Host propio (mediana) | Más de 100 s | Del pool (mediana) |
|---|---|---|---|
| Quotations | 150 casos, 103 s | 79 | 3,3 s |
| Messaging | 444 casos, 118 s | 277 | 0,9 s |

- Las cuatro de Quotations dieron `TaskCanceledException` por el límite de 100 s del `HttpClient`, tres de ellas en el primer pedido
  (`register-tenant`), entre las 16:43 y las 16:50, con 6 a 11 hosts propios a la vez.
- `ASaturatedWebhookRouteDoesNotThrottleTheOthers` venció su espera de 60 s con 16 hosts propios a la vez.
- No faltó RAM ni durmió el equipo. A las 16:49 la CPU estuvo en 100 % por algo ajeno a las pruebas: pudo empeorar tres de las cinco,
  pero la primera ya había fallado a las 16:45 y la de Messaging a las 14:07.

Es la causa que ya documenta `OwnHostSlots` para Tenancy: 13 pruebas con el mismo error el 2026-11-30.

## Diseño

Sólo `tests/`. En `QuotationsApiHarness` y `MessagingApiHarness`, igual que en `TenancyTestDatabase`:

- `OwnHostCapacity = 4` y un `OwnHostSlots` estático con espera de 15 minutos.
- `StartDatabaseAsync()` (y `StartEmptyDatabaseAsync()` en Quotations) toma un cupo; `TestDatabase.DisposeAsync` lo suelta en un
  `finally`, también si falla el borrado o el cierre de un host. Si falla la creación, se suelta ahí.
- `StartPooledDatabaseAsync()`, sin cupo, para los pares del pool (`QuotationsTestPool`, `MessagingTestPool`).
- Ninguna prueba guarda una base propia y pide otra (revisado en los dos proyectos); se anota en el comentario de la constante.

No cambia ningún límite de tiempo y no hay reintentos. De las cinco pruebas sólo se toca la de la purga, por su segunda causa (abajo).

## Pruebas

- Una por proyecto, en `<Módulo>TestPoolTests` (corre sola): con 4 bases propias vivas, la quinta espera, un préstamo del pool sí
  sale, y al soltar una la quinta sale. Falla sin el cupo.
- Los dos proyectos completos en verde y sus tiempos frente a 34 y 62 min. Criterio de la causa: con el cupo, ninguna prueba de host
  propio pasa de 100 s descontada la espera del cupo, que queda dentro de la duración que reporta el `.trx`. Por eso se mide también
  cuánto espera cada una.

## Fuera de alcance

Customers, Catalog, Pipeline, Automations, Integrations, Shopify y Siigo usan el pool y tampoco tienen el máximo. No han fallado.

## Resultados

Los dos proyectos completos, en el Mac, sobre `ac529a56e`:

| Proyecto | Resultado | Tiempo | Antes |
|---|---|---|---|
| Quotations | 1.451 en verde, 1 roja | 24 min | 34 min |
| Messaging | 1.500 en verde, 2 omitidas | 47 min | 62 min |

La espera del cupo no se registró: se estimó con las horas de inicio y fin del `.trx`, suponiendo que los cupos se entregan en orden.
Descontada, ninguna prueba de host propio pasa de 100 s (la más larga, unos 68 s; medianas de 17 y 22 s).

**Segunda causa, en la prueba de la purga.** Sin el corte por tiempo,
`ThePurgeLeavesNoQuotationsRowOfTheTenantAndKeepsTheOtherOne` falló con «draft_catalog_refreshes was not seeded»: `SeedAsync` insertaba
la fila ya vencida (`next_attempt_at = now()`) y `QuotationsCatalogEventsWorker`, vivo en el host, la tomaba mientras se sembraba la
segunda empresa. Con 25 s de espera a propósito falla siempre. Ahora la fila vence al día siguiente (`3427f86d5`) y pasa con esa misma
espera.

Los proyectos completos no se repitieron después de `3bc705dc2` y `3427f86d5`: se corrieron las clases que tocan, los `*TestPoolTests` y
las de las cinco pruebas (94 de Quotations y 14 de Messaging, todas en verde).
