# WMS recepción: permiso aparte para el supervisor (`wms.receipt.manage`)

Tarjeta Trello v9mJTewy. Decisión del owner, aprobada 2026-12-03 (APROBADO literal).

## Pedido literal del owner

«Eso queda para el supervisor» (abrir, iniciar, confirmar y descartar una recepción son del supervisor; el operario sólo cuenta).

## Problema

Hoy `wms.receipt.perform` abre el documento de entrada, inicia la recepción, cuenta, confirma y descarta. El operario de bodega lo lleva
(plantilla `warehouse_operator`), así que puede confirmar o descartar una recepción que debería decidir el supervisor.

## Contrato

Permiso nuevo `wms.receipt.manage` («Gestionar recepciones»). Rutas bajo `/api/v1/tenants/{tenantId:guid}/wms`:

| Ruta | Permiso |
| --- | --- |
| `POST /inbound-documents` (abrir) | `wms.receipt.manage` |
| `POST /inbound-documents/{id}/receipts` (iniciar) | `wms.receipt.manage` |
| `POST /receipts/{id}/confirm` | `wms.receipt.manage` |
| `POST /receipts/{id}/discard` | `wms.receipt.manage` |
| `GET /inbound/receivable-orders` | `wms.receipt.perform` (sin cambio) |
| `POST /receipts/{id}/counts` (contar) | `wms.receipt.perform` (sin cambio) |
| `POST /inbound-documents/{id}/close` | `wms.discrepancy.resolve` (sin cambio) |
| `GET` de documentos y recepciones | `wms.document.read` (sin cambio) |

- Sin el permiso la respuesta es 403, nunca 404. La política (`AddAuthorization`) y el handler (`WmsAuthorization.EnsureAsync`, antes y
  después de cargar el agregado) piden el mismo permiso.
- Ni el cuerpo, ni los códigos de error, ni las respuestas cambian.

## Roles

- `admin` (lista explícita de permisos de fábrica): suma `wms.receipt.manage`.
- Plantilla «Supervisor de bodega»: suma `wms.receipt.manage`.
- Plantilla «Operario de bodega»: conserva sólo `wms.receipt.perform` (contar).
- Definición del permiso: categoría Bodegas, riesgo `medium`, módulo `wms`, entidad `wms.receipt` / acción `manage`.

## Sin migración y despliegue

No hay migración. Las plantillas no pisan roles existentes: al desplegar se agrega `wms.receipt.manage` a mano, desde la consola de
roles, a los roles de supervisor de los tenants que ya tienen `wms`. Hasta entonces sólo `admin` abre, inicia, confirma y descarta.

## Pruebas

- Unitaria de rutas (`InboundRoutesTests`): el permiso de cada ruta.
- Arquitectura (`CompositionRootTests`): constante, definición, política, `admin` y plantillas.
- Integración: con sólo `wms.receipt.perform` abrir, iniciar, confirmar y descartar dan 403 y contar da 200; con `wms.receipt.manage`
  pasan.
