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

No cambia ningún límite de tiempo, no hay reintentos y ninguna de las cinco pruebas se toca.

## Pruebas

- Una por proyecto, en `<Módulo>TestPoolTests` (corre sola): con 4 bases propias vivas, la quinta espera, un préstamo del pool sí
  sale, y al soltar una la quinta sale. Falla sin el cupo.
- Los dos proyectos completos en verde y sus tiempos frente a 34 y 62 min. Criterio de la causa: con el cupo, ninguna prueba de host
  propio pasa de 100 s descontada la espera del cupo, que queda dentro de la duración que reporta el `.trx`. Por eso se mide también
  cuánto espera cada una.

## Fuera de alcance

Customers, Catalog, Pipeline, Automations, Integrations, Shopify y Siigo usan el pool y tampoco tienen el máximo. No han fallado.
