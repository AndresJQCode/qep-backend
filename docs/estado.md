# Estado del proyecto `qep-backend`

Archivo vivo: dice cómo están las cosas **hoy**. Lo cumplido sale de aquí; la historia queda en el [Registro](#registro).
Ante cualquier duda gana el código ([CLAUDE.md](../CLAUDE.md)). La línea `Estado:` de cada spec dice si el diseño se
aprobó, no si se construyó.

## Cómo se lee

Estados: **Construido** (en `main`) · **En curso** · **Aprobado, sin empezar** · **Por verificar**. **Por confirmar:**
marca algo que no se pudo comprobar contra git; se conserva hasta que alguien lo confirme.

**Git al 2026-11-27.** En los dos repos `origin/main` tiene todo `origin/develop`: backend `cd7e97bcd` (con
`origin/develop` en `f05851c85`), frontend `09cafc80` (con `origin/develop` en `549adf7d`). Todo commit del backend que
cita este archivo está en `origin/main`. Ramas del backend sin mergear: `feature/replicas-dos` (sin push), con su worktree; `feature/integracion-coordinadora` se
mergeó a `develop` el 2026-12-03. Para comprobarlo de nuevo, en cada repo:
`git log --oneline origin/main..origin/develop` y `git branch -a --no-merged origin/main`.

**Despliegues (no se ven en git).** Producción corre el backend `17b100f12` (build `20261127.4`, igual a `origin/main`),
leído el 2026-12-02 en `GET https://qep-api.qcode.co/api/v1/version`, que es la fuente para comprobarlo. Este archivo no
registró ese despliegue, así que donde dice «sin despliegue registrado» sobre algo de `main`, ya está desplegado; falta
confirmar sus pasos: «[Al desplegar](#al-desplegar-lo-que-está-en-main-sin-despliegue-registrado)».

## Trabajo en curso

Sólo lo que tiene algo pendiente distinto de una prueba manual (esas están en su sección) o de pruebas automáticas sin
correr (también en su sección).

| Trabajo | Pendiente | Dónde |
| --- | --- | --- |
| Borrar un producto con uso en WMS | En `develop` sin push (rama `feature/product-delete-wms-guard`, tarjeta Trello `7BHQIfpl`; decisión del owner 2026-12-11 «aprobado: 1»). `DELETE /catalog/products/{productId}` responde **409 `catalog.product.in_use`** si alguna variante (activa o inactiva) tiene uso en WMS (puerto `IVariantWmsUsageChecker`, mismo SQL de WMS que `IVariantUsageChecker`); el uso en Cotizaciones, pedidos y POS sigue sin bloquear (D-5). Sin migraciones. Carrera aceptada: un movimiento de WMS confirmado entre el chequeo y el commit queda huérfano (mismo riesgo que el PUT, §11.4). **Falta:** frontend (mostrar el 409 y ofrecer desactivar), suite completa | [spec](superpowers/specs/2026-12-11-product-delete-wms-guard-design.md) |
| HOTFIX: CORS con `Idempotency-Key` | En `develop` sin push (merge `14cd2328f`, rama `fix/cors-idempotency-key`, tarjeta Trello `1uFEXk6i`). La política de la SPA (`CorsServiceCollectionExtensions`) no permitía `Idempotency-Key`: el navegador tumbaba el preflight de toda ruta IK desde `qep.qcode.co` (generar estanterías, ajustes, cargue inicial, recepción). **Falta:** suite completa, llevar a `main` y desplegar; tras desplegar, el preflight de `OPTIONS …/layout/racks` debe listar `Idempotency-Key` | `CorsApiTests.PreflightFromTheSpaOriginAllowsTheIdempotencyKey` |
| Retención de `platform.request_failures` y `shopify.webhook_deliveries` | En `develop` sin push (rama `feature/log-retention`, tarjeta Trello `fuV7Sk3V`; decisión del owner 2026-12-11: «aprobado: plazo 15 días, borra fila»). `RequestFailurePurgeWorker` (Platform) y `ShopifyWebhookDeliveryPurgeWorker` (Shopify, sólo procesadas) borran cada 24 h lo de más de 15 días, en lotes de 1000; sin rutas ni permisos nuevos. **Al desplegar:** la primera pasada borra todo el histórico de más de 15 días de las dos tablas; las migraciones `AddRequestFailuresOccurredAtIndex` y `AddWebhookDeliveriesProcessedAtIndex` crean índice **sin `CONCURRENTLY`** (bloquea escrituras mientras se construye): medir el tamaño de las tablas en producción antes, o pasarlas a `CONCURRENTLY`. **Falta:** suite completa | [spec](superpowers/specs/2026-12-11-log-retention-design.md) |
| Compras: foto de las líneas en el detalle de la orden | En `develop` sin push (rama `fix/foto-lineas-orden-compra`, tarjeta Trello `oYyY9O2s`). Cada `lines[]` del detalle (y de crear, editar y las transiciones) suma `imageUrl` y `thumbnailUrl` (`string \| null`), leídos en vivo del catálogo propio o, sin variante propia, del catálogo visible del mayorista. Sin ruta, permiso, error ni migración nuevos. **Falta:** frontend (tarjeta `ElIGetRZ`), suite completa | [spec](superpowers/specs/2026-12-08-foto-lineas-orden-compra-design.md) |
| Consola de la plataforma: copiar módulos entre tenants | En `develop` sin push (merge `f4154a928`, tarjeta Trello `fnch1xCo`). `GET …/operator/tenants/{targetTenantId}/modules/copy-preview?sourceTenantId=` y `POST …/modules/copy` dejan el destino con los mismos módulos del origen (prende y apaga); 422 `tenancy.modules.copy_source_not_found`; auditoría `tenancy.tenant_modules.copied`; sin migración ni permisos nuevos. **Falta:** frontend, correr `CopyTenantModulesApiTests` (nunca ha corrido) y `.\scripts\test-feature.ps1` | [spec](superpowers/specs/2026-12-07-copiar-modulos-entre-tenants-design.md) |
| Mensajería: tamaño del adjunto (`media.sizeBytes`) | En `develop` sin push (rama `feature/media-size-bytes`, tarjeta Trello `daRAkvAw`). Cada `media` de un mensaje (hilo, búsqueda, respuesta de `.../messages/media` y `.../messages/audio`, reenvío idempotente) suma `sizeBytes` (`long \| null`, columna `message_media.size_bytes`); `null` mientras el entrante no se copia a R2 o si la copia se rindió. Sin ruta, permiso, error ni migración nuevos; el tiempo real sigue sin `MediaDto` (la burbuja nueva obtiene el tamaño al releer el hilo, opción D-1(a) aprobada). **Falta:** app Android (`t8mQmp4f`), suite completa | [spec](superpowers/specs/2026-12-06-media-size-bytes-design.md) |
| Mensajería: documento del cliente en la conversación | En `develop` sin push (rama `feature/customer-document-in-conversation`, tarjeta Trello `gLyQTQjo`). `customer` de `GET messaging/conversations`, `.../conversations/{cid}`, búsqueda y acciones suma `identificationType` e `identificationNumber` (`string \| null`, mismo valor de cable que `CustomerDto`); sin permiso, error ni migración nuevos. Quien sólo tiene `messaging.conversation.read` ve el documento (aprobado por el owner; precedente `PosCustomerResponse`). Los eventos de tiempo real siguen sin `customer`. **Falta:** app Android (`fVVoetdQ`), suite completa | [spec](superpowers/specs/2026-12-06-customer-document-in-conversation-design.md) |
| Equipos de la bandeja y conversaciones abiertas en `GET messaging/assignees` | En `develop` sin push (rama `feature/messaging-teams`, tarjeta Trello `16VCWOo0`). Equipos en Messaging: `GET/POST /messaging/teams`, `PUT/DELETE /messaging/teams/{id}` con `If-Match`; leer con `messaging.conversation.read`, escribir con el permiso nuevo `messaging.team.manage` (sólo `admin`); códigos `messaging.team.not_found`, `messaging.team.name_taken`, `messaging.team.name_invalid`; auditoría `messaging.team.*`. Cada ítem de `GET /messaging/assignees` suma `teams[]` y `openConversations`. Migración aditiva `AddTeams`. Un `PUT` que agrega personas a un equipo borrado en paralelo responde 412 (`FK_team_members_team` traducida por nombre; rama `fix/messaging-team-fk-conflict`). **Falta:** frontend (pantalla «Equipos», tarjeta `98O92Qvx`) y app Android (`DV9JQOol`), suite completa | [spec](superpowers/specs/2026-12-06-messaging-teams-design.md) |
| Esconder un módulo del menú del tenant (sólo `catalog`) | En `develop` sin push (rama `feature/catalog-menu-visibility`, tarjeta Trello `lWULWlin`): columna `tenancy.tenant_modules.hidden_in_menu` (migración aditiva `AddTenantModuleHiddenInMenu`, default `false`), `hiddenInMenu` al final de cada módulo en `GET /modules` y en el detalle del operador, y `POST …/operator/tenants/{targetTenantId}/modules/{moduleKey}/menu-visibility` (`operator.modules.manage`, cuerpo `{ "hidden": bool }`; códigos `tenancy.modules.menu_hiding_not_supported` y `tenancy.modules.menu_hiding_requires_active`; auditoría `tenancy.module.menu_hidden` / `menu_shown`). Sólo presentación: no cambia permisos ni el estado efectivo. Desde 2026-12-06 el tenant que nace al aceptar una invitación de mayorista (`NewTenant`) ya nace con `catalog` escondido (rama `feature/distribuidor-oculta-productos`, tarjeta `OQjk4nVF`); los distribuidores anteriores no se tocan (se esconde con la consola) y vincular un tenant existente no cambia su menú. Desde 2026-12-08 `accept` recibe `ownerName` opcional con `NewTenant` y lo guarda como nombre del miembro owner (`422 tenancy.membership.display_name_invalid` con más de 150; rama `feature/wholesale-owner-name`, tarjeta `EgsbSiuQ`). **Falta:** frontend (tarjeta `phA02nVB`), suite completa | [spec](superpowers/specs/2026-12-05-esconder-modulo-del-menu-design.md) |
| Contraentrega como medio de pago (`paymentMode`), fases 1 y 2 | Fase 1 en `develop` y en origin (merge `a56fbf163`, juntado con la fila de pedidos en `da0e9cb98`; tarjeta Trello `J9aRScRK`). Fase 2 en `develop`, sin push (rama `feature/payment-mode-fase-2`, tarjeta `WgV0XqIX`): `shipping` ya no trae `cashOnDelivery` en requests ni respuestas, y uno que llegue se ignora. Crear, guardar y previsualizar cotizaciones y pedidos reciben el medio sólo por `paymentMode` (`Prepaid` \| `CashOnDelivery`) a nivel del documento: ausente, al crear nace `Prepaid` y al editar se conserva; con recogida, `Prepaid`. Detalle, fila de la lista y vistas previas responden `paymentMode`, nunca null. Los `cash_on_delivery_*` de crear, guardar y previsualizar llevan siempre `errors.PaymentMode` (reconocer transportadora y convertir, no). En el dominio, la contraentrega vive fuera de `ShippingDetails` (`PaymentMode`, `SetPaymentMode`); sin migración, la columna `cash_on_delivery` se conserva. La conversión copia el medio de la cotización. **⚠ No desplegar la fase 2 antes que el frontend `LQVSACtj`** (owner, 2026-12-05): con el frontend de hoy un pedido nuevo nacería `Prepaid`. **Falta:** frontend (`LQVSACtj`) y la suite completa | [fase 1](superpowers/specs/2026-12-05-payment-mode-fase-1.md), [fase 2](superpowers/specs/2026-12-05-payment-mode-fase-2.md) |
| WMS: bodegas, ledger y motor de tareas | En `main` (T1 `c7e03f03f`, correcciones `809b028ed`, T2 `7d3a503e2`, decisiones M3/B4/B5 y dos celulares `a5f7ce066`, tarjeta `snLjp0i1`), sin despliegue registrado. Brecha G-11 (zona y muelle de recepción protegidos por id, migración `AddWarehouseReceivingLocationIds`) en `develop` sin push (`49ab0290b`, tarjeta `ck9h9QAI`). Ficha de novedad con URL de evidencia, número y estado del ajuste y del conteo, y `GET /wms/adjustments/{id}` en `develop` sin push (`d2176c71d`, tarjeta `TUn0ncxt`). Eventos de inventario detenidos tras 10 intentos, con aviso en la campana y reintentar o descartar (`/wms/inventory/stopped-events`, permiso `wms.inventory_event.manage`, migración `AddInventoryEventStops`) en `develop` sin push (`879ddfdcf`, tarjeta `BU0KIZxc`); sus líneas traen nombre de producto, código y unidad, y `resolvedByName` (merge `1133aabe3`, tarjeta `YFPq4Qo6`). Brechas G-3, G-4, G-5, G-6 y G-8 (bloque 1) en `develop` sin push (`1ad0190c6`, tarjeta `ck9h9QAI`), con 403 para una bodega ajena o inexistente en los filtros de stock, movimientos, resumen, export, ajustes, tareas e incidencias. Brechas G-1, G-2, G-5 en ajustes, G-7 y G-9 (bloques 2-3) en `develop` sin push (`f46201271`, tarjeta `ck9h9QAI`): `counts`, `allowedActions`, `GET /wms/variants`, `GET /wms/variant-profiles/list`, ajustes por membresía con nombres, y 403 en el tablero, la vista previa de la carga inicial y `POST /tasks/next`. Plantillas de rol «Supervisor de bodega» y «Operario de bodega», sembradas al prender `wms` y al arrancar (migración `AddRoleTemplateSeeds`), en `develop` sin push (`902c77e11`, tarjeta `YuAPcnkC`). G-10 (tablero en vivo) en `develop` con la tarjeta de FCM (`54bc9a8cc`). **Falta:** frontend del tablero (tarjeta Trello `jhyqfSSe`) y de novedades (W2), app (`resumable`, `short`, `count`, `not_offered`, traspaso de celular), cortes T3–T8. **Por confirmar:** qué cubre el frontend `feature/wms-web`, ya en `main` del frontend (`208bc8cf`) | `docs/superpowers/specs/2026-11-26-wms-tareas-y-operaciones-design.md` (§13.1), [plan de correcciones](superpowers/plans/2026-11-26-wms-t1-correcciones-revision.md) |
| WMS: inventario básico (compras suman, ventas descuentan) | Completo en `develop` sin push (merge `8f80fc42d`, tarjeta Trello `CW22v9pI`). El owner ya había llevado a `develop` y `main` hasta `0ad0205a3` (`ba76daad2`), **sin** la corrección del doble conteo con varias réplicas (`ea3d1f43e`): esa versión ya está en producción (`17b100f12`, una réplica); la corrección llega con el próximo despliegue. **Al desplegar:** `Wms__InventoryEvents__StartAt` ya está en `k8s/prod-configMap.yaml` con `2026-11-28T00:00:00+00:00`, la fecha que traía la imagen desplegada `17b100f12` (no el momento del despliegue: saltaría eventos pendientes; la API no arranca sin él); la migración `AddOutboxCorrelationIndex` de Tenancy bloquea las escrituras al outbox mientras se construye (aceptado por el owner). **Falta:** `test-feature.ps1` sobre `8f80fc42d` (sin resultado registrado; el owner pidió el merge), suite completa, prueba manual, frontend (tarjeta `Z3l9JnqX`, contrato comentado) y eventos atascados (tarjeta `BU0KIZxc`). Desbloquea T3 (`3Ft6shos`) | [spec](superpowers/specs/2026-11-27-inventario-basico-design.md), [plan](superpowers/plans/2026-11-27-inventario-basico.md) |
| WMS: recepción contra la orden de compra (T3a) | En `develop` sin push (merge `a7ac296b9`, tarjeta Trello `3Ft6shos`). Se enciende por tenant con `PUT /wms/settings/receiving` (`wms.warehouse.manage`), que llegó con T4. Documento de entrada, conteo por deltas, confirmar al muelle, novedades de recepción, cierre con faltantes y `wms.inbound.closed.v1`, que Compras consume para marcar `Received`. El owner autorizó en bloque los cambios entre módulos y de contrato. BFF de la consola en `develop` sin push (merge `12355dde9`, tarjeta `7lYWvASv`): `GET /wms/incidents?inboundDocumentId=`, `pendingIncidentCount`, `startedByName`/`confirmedByName` y `receivingEnabled` en `GET /inbound/receivable-orders`. Permiso `wms.receipt.manage` (rama `feature/wms-recepcion-permiso-supervisor`, tarjeta `v9mJTewy`): abrir, iniciar, confirmar y descartar son del supervisor; `wms.receipt.perform` sólo lista lo recibible y cuenta. **Al desplegar:** agregar `wms.receipt.manage` a mano a los supervisores de los tenants que ya tienen `wms`; hasta entonces sólo `admin` recibe. **Falta:** frontend y app A2, suite completa y prueba manual | [spec](superpowers/specs/2026-11-28-wms-t3a-recepcion-design.md), [plan](superpowers/plans/2026-11-28-wms-t3a-recepcion.md) |
| WMS: recepción por cajas y palets (T3b, placas) | En `develop` sin push (rama `feature/wms-t3b-recepcion-unidades`, tarjeta Trello `JzxQJud5`). `HandlingUnitKind.Pallet`; `POST /receipts/{id}/handling-units` (IK) y `POST /receipts/{id}/handling-units/labels` (PDF), con `wms.receipt.perform`; `handlingUnitId?` en el conteo; placas en `ReceiptDto`, `ReceiptKeyDto`, `ReceiptConfirmationDto` y `ReceiptSummaryDto.handlingUnitCount`; códigos `wms.receipt.handling_unit_invalid` y `wms.receipt.handling_unit_damaged`. Lo de una placa lista en el muelle sale con el `Putaway` de placa de T4b; el cruce sigue sólo para lo suelto. Migración aditiva `AddReceivingHandlingUnits` (el CHECK de `kind` se amplía a `Pallet`). **Al desplegar:** con la recepción encendida en algún tenant, va con corte (spec §8). **Falta:** frontend y app, render real de la etiqueta en el gateway de PDF, suite completa | [spec](superpowers/specs/2026-12-04-wms-t3b-recepcion-unidades-design.md) |
| WMS: pedidos de salida, reglas de liberación y asignación (T5) | En `develop` sin push (merge `4fe02b6b4`, tarjeta Trello `hHxFmVuE`). `OutboundOrder` y reglas por fuente (`/wms/outbound-rules`), liberación manual y automática, asignación FEFO/FIFO con reservas que viajan con la mercancía, `Replenish` por demanda, dependencias y estado `Blocked`, permiso `wms.outbound.manage` (D-8, autorizado). Gate por lote verde (la roja de `ImageSharpMessagingImageCompressorTests` es ajena). **Falta:** FEFO excluye lotes vencidos (tarjeta `20VaiNKf`, aprobada), frontend W3, T6–T8, suite completa | [spec](superpowers/specs/2026-11-28-wms-t5-pedidos-de-salida-design.md) |
| WMS: almacenamiento dirigido (T4) | En `develop` sin push (merge `f35d4647d`, tarjeta Trello `ceXljePH`). Tarea `Putaway` desde la recepción, del muelle `Received` al bin `Available`; sugerencias al reclamar; `location-full`; `QtyMismatch`; rescate `POST /wms/tasks/putaway`; `GET /wms/settings` y `PUT /wms/settings/receiving`; `wms.receipt.perform` para `warehouse_operator` (D-7, aprobado). Los 4 menores de la revisión final ya están (tarjeta `y60Pa2Mj`; un bin `Blocked` o `Counting` reportado lleno se ignora en silencio). **Falta:** frontend y app, suite completa | [spec](superpowers/specs/2026-11-28-wms-t4-almacenamiento-dirigido-design.md), [plan](superpowers/plans/2026-11-28-wms-t4-almacenamiento-dirigido.md) |
| WMS T4b: almacenamiento dirigido de la placa entera | En `develop` sin push (rama `feature/wms-t4b-putaway-placa`, tarjeta Trello `WIx94cLf`). Una tarea `Putaway` por placa lista (en el muelle, todo `Received`, sin novedades de recepción abiertas), generada al confirmar la recepción, `CompleteLot`, aceptar un `LateCount` y resolver o rechazar la última novedad; sugerencia para la placa entera (también mixta); al confirmar la placa se desarma en el bin (D-1, opción C: contenido suelto `Available`, placa `Closed`); `QtyMismatch` la desarma en el muelle con un `Putaway` suelto por clave; `location-full` sin `Count`; rescate `POST /tasks/putaway` con `handlingUnitId?`. `HandlingUnitDto` gana `putawayTaskId?`, `putawayTaskNumber?` y `openIncidentCount`; códigos `wms.task.handling_unit_not_ready` y `wms.task.handling_unit_has_open_task`. Sin migración. **Al desplegar:** contar placas de recepción vivas (D-7/D-8); si hay, con corte (un pod viejo responde 500 en la línea sin variante). **Riesgo abierto:** un `LotMissing` o `LateCount` abierto después de crear la tarea no frena el `confirm`. **Falta:** frontend y app (Android), suite completa | [spec](superpowers/specs/2026-12-04-wms-t4b-putaway-placa-design.md) |
| WMS: serie de punta a punta | En `develop` sin push (rama `feature/wms-serie-punta-a-punta`, tarjeta Trello `0tXQT3jO`). Cada entrada del ledger lleva sus series, bloqueadas y verificadas en el origen (una por movimiento); recepción con `serial?` en el conteo y `ReceiptKeyDto.serials`; `serials?` en `confirm`, `short`, `take`, `pack` y `unpack` de la tarea; asignación y picking por serie; la serie viaja con su placa en empaque, `Stage` y despacho; ajuste por serie (`AdjustmentLineRequest.serials`); `GET /serials` (`wms.stock.read`, al menos un filtro; si no, 422 con la clave `filter`). `TaskLineDto` gana `tracking` y `serialsInHand`, `HandlingUnitContentDto` `serials`, `OutboundOrderLineDto` `shippedSerials`. Códigos `wms.serial.not_allowed`, `already_in_stock`, `unknown`, `not_at_location`, `count_mismatch` y `duplicate`. Sin permisos nuevos. Migraciones aditivas `AddSerialTracking` y `AddAdjustmentLineSerials` (D-9). **Al desplegar:** con la recepción encendida en algún tenant, con corte (spec §10). **No probado:** el reverso de `Ship` no descuenta `shippedSerials`. **Falta:** conteo y `wrong-item` por serie (tarjeta B), frontend y app, suite completa | [spec](superpowers/specs/2026-12-04-wms-serie-punta-a-punta-design.md) |
| WMS: país, ciudad por nombre y región en la bodega | En `develop` sin push (merge `dc4692ab2`, tarjeta Trello `7sz2S2bq`): `country` (ISO-2, `CO` por defecto), `cityName` de texto libre fuera de DIVIPOLA y `region` resuelta de Geography en alta y edición (`WarehouseDto.Country`/`Region`, `WarehouseRegionDto`); migración aditiva `AddWarehouseCountry` (`city_name`, `country`, `region_id`, sin borrar nada); código `wms.warehouse.region_unknown`; la bodega principal se siembra con el país del tenant (`CO` si no tiene ajustes regionales). Un `PUT` sin `country` deja la bodega en `CO` y le borra `cityName`/`region` (riesgo aceptado del spec §9, documentado en `.claude/rules/wms.md`). **Falta:** frontend (ya en rama `feature/wms-warehouse-country` de `qep-frontend`, sin push, tarjeta `TzpH9Bjj`), suite completa | [spec](superpowers/specs/2026-12-05-wms-bodega-pais-design.md) |
| WMS: plano de la bodega para el visor (Warehouse Studio, rebanada 1) | En `develop` sin push (rama `feature/wms-warehouse-layout`, tarjeta Trello `5TlXk8TD`; contrato aprobado por el owner el 2026-12-06, necesidad `hBOTq8Oo`): `GET /warehouses/{id}/layout` (edificio y elementos `Rack`/`Zone`/`Dock` con su geometría; sin plano `building: null`), `GET …/layout/bins` (hojas dibujables con `displayState` de siete estados, `occupancyPct`, nivel, posición y `totals` de toda la bodega; filtros `zoneId`, `aisleId`, `rackId`, `role`, `displayState`, `variantId`, `onlyWithStock`, `onlyEmpty`) y `GET …/layout/bins/{locationId}` (ficha con existencias y placas), todos con `wms.document.read`. Migración aditiva `AddWarehouseLayout` (`wms.warehouse_layouts` y `wms.layout_elements`, FK a `locations` con `SET NULL`). Sólo lectura: la geometría se escribe en la rebanada 2. Tres consultas por conjunto, sin una por ubicación. **Agregados del visor** (rama `feature/wms-visor-agregados`, tarjeta `tMGZi9oU`, contrato aprobado el 2026-12-07; aditivo, sin migración): `totals.byDisplayState` y `totals.withStock`; `byZone`, `byAisle`, `byRack` y `attention` en la raíz de `/layout/bins`; filtros multivalor con la clave repetida más `level` y `occupancyBand` (`Low`/`Mid`/`High`); `recentMovements` (10 últimos) en la ficha; el pivote de `rotationDeg` (esquina mínima de la huella girada) queda documentado, no escrito ([spec](superpowers/specs/2026-12-07-wms-visor-agregados-design.md)). **Falta:** escribir el plano y generar estanterías (rebanada 2), frontend (`Y5TYTaSA`), suite completa | [spec](superpowers/specs/2026-12-06-wms-warehouse-layout-viewer-design.md) |
| WMS: escribir el plano y generar estanterías (Warehouse Studio, rebanada 2) | En `develop` sin push (rama `feature/wms-plano-bodega`, tarjeta Trello `Lblpbjie`; sin migración): `PUT …/warehouses/{id}/layout`, `POST …/layout/racks/preview`, `POST …/layout/racks` (con `Idempotency-Key`) y `DELETE …/layout/elements/{elementId}`, todas con `wms.warehouse.manage`; errores `wms.layout.out_of_building`, `overlap`, `element_in_use` (incluye ubicaciones con historia en el ledger) y `too_many_locations` (5 000 por generación). **Zona del bloque** (rama `feature/wms-zona-del-bloque`, tarjeta `4J63FNB5`): las dos rutas de `racks` aceptan `newZone: { code }` en vez de `zoneId` y crean la zona con su geometría en la misma transacción ([spec](superpowers/specs/2026-12-07-wms-zona-del-bloque-design.md)). **`binCount`** (rama `feature/wms-preview-bincount`, tarjeta `lIMpgNYl`): la vista previa dice cuántas posiciones crea el bloque ([spec](superpowers/specs/2026-12-07-wms-preview-bincount-design.md)). **Mesa de trabajo** (rama `feature/wms-plano-mesa-trabajo`, tarjeta `j1dovKOd`): `kind: "Station"` en el plano, atada a un `Bin` `Packing`; el `PUT` la crea con `newLocation: { code, zoneId }`. Migración aditiva `AddLayoutStationKind`; durante el rollout, un pod viejo que lea un plano con `Station` responde 500 ([spec](superpowers/specs/2026-12-07-wms-plano-mesa-trabajo-design.md)). **Falta:** tope de elementos en el `PUT` y de `storageClasses` en la generación (revisión, menores), pantalla del frontend (tarjeta `hbVoHWE7`), suite completa | [spec](superpowers/specs/2026-12-06-wms-plano-bodega-design.md) |
| WMS: plano de la bodega para el visor (Warehouse Studio, rebanada 1) | En `develop` sin push (rama `feature/wms-warehouse-layout`, tarjeta Trello `5TlXk8TD`; contrato aprobado por el owner el 2026-12-06, necesidad `hBOTq8Oo`): `GET /warehouses/{id}/layout` (edificio y elementos `Rack`/`Zone`/`Dock` con su geometría; sin plano `building: null`), `GET …/layout/bins` (hojas dibujables con `displayState` de siete estados, `occupancyPct`, nivel, posición y `totals` de toda la bodega; filtros `zoneId`, `aisleId`, `rackId`, `role`, `displayState`, `variantId`, `onlyWithStock`, `onlyEmpty`) y `GET …/layout/bins/{locationId}` (ficha con existencias y placas), todos con `wms.document.read`. Migración aditiva `AddWarehouseLayout` (`wms.warehouse_layouts` y `wms.layout_elements`, FK a `locations` con `SET NULL`). Sólo lectura: la geometría se escribe en la rebanada 2. Tres consultas por conjunto, sin una por ubicación. **Falta:** escribir el plano y generar estanterías (rebanada 2), frontend (`Y5TYTaSA`), suite completa | [spec](superpowers/specs/2026-12-06-wms-warehouse-layout-viewer-design.md) |
| WMS: equipos de picking (Warehouse Studio, rebanada 3) | En `develop` sin push (rama `feature/wms-equipos-picking`, tarjeta Trello `ofmacSOE`; contrato aprobado por el owner el 2026-12-06, necesidad `hBOTq8Oo`): tipos de equipo como catálogo por tenant (`GET/POST/PUT/DELETE /wms/equipment-types`) y equipos por bodega (`GET/POST/PUT/DELETE /wms/warehouses/{id}/equipment`), con `wms.document.read` para leer y `wms.warehouse.manage` para escribir (sin permisos nuevos); semillas de seis tipos (Carro de picking, Estibador manual, Transpaleta eléctrica, Canastilla, Contenedor, Montacargas) sembradas una vez por tenant al prender `wms` (marca en `wms.equipment_type_seeds`; las rutas de tipos la repiten como reparación). Códigos `wms.equipment_type.name_taken` y `wms.equipment.code_taken` (409), `wms.equipment_type.in_use` (422) y, **fuera del contrato aprobado**, `wms.equipment_type.not_found` y `wms.equipment.not_found` (404, DP-1). Migración aditiva `AddPickingEquipment` (tres tablas; su `Up` no borra nada). **Falta:** frontend (`5B1HrS6m`), suite completa | [spec](superpowers/specs/2026-12-07-wms-equipos-picking-design.md) |
| WMS: perfil operativo de la bodega (Warehouse Intelligence, rebanada 5) | En `develop` sin push (merge `062f2a97c`, tarjeta Trello `B3MxGphC`; contrato aprobado por el owner el 2026-12-06, necesidad `hBOTq8Oo`): `GET /wms/warehouses/{id}/operating-profile` y `…/facts` (90 días) con `wms.intelligence.read`; `POST …/versions` (`Idempotency-Key`) y `…/versions/{n}/activate` con `wms.intelligence.manage` (permisos nuevos, sólo en `admin`); versiones inmutables en `wms.operating_profile_versions` (perfil en `jsonb`) y `isFragile`/`isBulky`/`specialHandling` en el perfil de variante. Migración aditiva `AddOperatingProfile` (su `Up` no borra nada). **Desviaciones** DV-1 a DV-11 en el spec. **Falta:** frontend (`nnkDCVPo`), reubicación (`U1uPkBT2`), suite completa | [spec](superpowers/specs/2026-12-07-wms-perfil-operativo-design.md) |
| WMS: resumen del plano en el perfil operativo (paso 1 del asistente) | En `develop` sin push (rama `feature/wms-resumen-plano-perfil`, tarjeta Trello `O3mBBexo`): `GET`, guardar y activar `operating-profile` traen `layout` (estado, edificio, conteos, ubicaciones por rol, `pending[]`, `changedSinceActive`). Sin ruta, permiso ni migración. No viajan conexiones ni sentido de circulación: el plano no los guarda. **Falta:** frontend, suite completa | [spec](superpowers/specs/2026-12-07-wms-perfil-operativo-resumen-plano-design.md) |
| WMS: catálogos del perfil operativo según la maqueta | En `develop` sin push (rama `feature/wms-catalogos-perfil-operativo`, tarjeta Trello `Y1tbITwQ`): claves, textos y orden de `catalogs` salen de la maqueta (`ruleGroups[].note`, `rules[].summary`); las versiones guardadas se leen llevadas al catálogo vigente, sin migración. Capacidad y restricciones del equipo y zonas y equipos del operario se aplican siempre: activar sin quien recoja en una zona de picking da 422. **Falta:** frontend, suite completa | [spec](superpowers/specs/2026-12-07-wms-catalogos-perfil-operativo-design.md) |
| WMS: diagnóstico y simulación de picking (Warehouse Intelligence, rebanada 6) | En `develop` sin push (rama `feature/wms-diagnostico-simulacion`, tarjeta Trello `X0SDZwDW`): `POST /wms/warehouses/{id}/operating-profile/diagnosis` y `…/simulations` con `wms.intelligence.read`, sin escribir nada; guardar con `activate` y activar responden 422 `wms.operating_profile.has_blocking_findings` (con `findings`) si hay un hallazgo `Blocking`. Sin migración ni permiso nuevo. Las distancias y minutos son un modelo para comparar estrategias, no medidas reales. **Desviaciones** DV-1 a DV-10 en el spec (`aisle_direction_undefined` no se emite: nada define el sentido del pasillo). **Falta:** frontend (`PvJOvNzc`), suite completa | [spec](superpowers/specs/2026-12-07-wms-diagnostico-simulacion-design.md) |
| WMS: estrategia elegida, conjuntos y cifras del paso 9 | En `develop` sin push (rama `feature/wms-profile-simulation-contract`, tarjeta Trello `a7jqcrJW`): `GET …/operating-profile/simulation-datasets`; diagnóstico y simulación traen grupos, resumen, hora pico y causas de tope; el perfil guarda `strategy`, y activar sin ella o con huella vieja responde 422 `strategy_required` / `strategy_stale` (el frontend actual no puede activar hasta enviarla). Migración aditiva `AddOperatingProfileFingerprint`. **Desviaciones** DV-11 a DV-16 en el spec. **Falta:** frontend (`PvJOvNzc`), suite completa; el `CHECK` de la migración admite una sola de las dos columnas (hoy lo impide el dominio) | [spec](superpowers/specs/2026-12-07-wms-profile-simulation-contract-design.md) |
| WMS: reubicación con motor de reglas (Warehouse Studio, rebanada 7) | En `develop` sin push (rama `feature/wms-reubicacion-reglas`, tarjeta Trello `U1uPkBT2`): `GET /wms/warehouses/{id}/intelligence/summary`, `POST` y `GET …/relocation-proposals`, `…/{id}/approve` (además `wms.task.manage`) y `…/{id}/discard`; `RelocationPlanner` sin IA y tareas `Move` al aprobar. Migración aditiva `AddRelocationProposals`. **Lo que se reubica es el saldo suelto de una variante, no una placa** (`handlingUnitId` sale `null`; DV-1). **Desviaciones** DV-1 a DV-23 en el spec. **Falta:** frontend (`ixG5V2JW`), suite completa y prueba manual | [spec](superpowers/specs/2026-12-07-wms-reubicacion-reglas-design.md) |
| WMS: rotación, recorrido y clase ABC por ubicación (Warehouse Studio, modo «Inteligencia») | En `develop` sin push (rama `feature/wms-inteligencia-bins`, tarjeta Trello `b83D2yPk`): `GET /wms/warehouses/{id}/intelligence/bins` con `wms.intelligence.read` → `{ windowDays, items: [{ locationId, abcClass, pickLinesPerDay, metersPerDay }] }` (`GetIntelligenceBins`, `RelocationMetricsCalculator.Bins`), mismos cortes y recorrido del motor de reglas; sin migración. Falta la pantalla. |
| WMS: productos con existencias en el plano (filtro «Producto» de Warehouse Studio) | En `develop` sin push (rama `feature/wms-studio-filtro-productos`, tarjeta Trello `UCJnsFz9`): `GET /wms/warehouses/{id}/layout/products?search&page&pageSize` con `wms.stock.read` (`ListLayoutProducts`) y `variantId` repetido en `layout/bins` (máximo 100); sin migración. Falta la pantalla. |
| WMS: mesas en el plano (`elementKinds`, ubicaciones atables y código automático) | En `develop` sin push (rama `feature/wms-station-locations`, tarjeta Trello `bLecYY5T`): `elementKinds` en todo `LayoutDto`, `GET /wms/warehouses/{id}/layout/station-locations` con `wms.document.read`, `newLocation.code` opcional (`MESA-NN`) y `elementIndex`/`elementId`/`elementName`/`locationCode` en `wms.location.code_taken` y `code_invalid` del `PUT`; sin migración. **Falta:** frontend (`aqG8toPO`) y suite completa | [spec](superpowers/specs/2026-12-07-wms-station-locations-design.md) |
| WMS: reubicación asistida por IA y analista de la bodega (Warehouse Intelligence, rebanada 8) | En `develop` sin push (merge `6b2ff02a5`, tarjeta Trello `Db6dkaWs`): `GET …/intelligence/ai-status`, `POST …/relocation-proposals/recommendation`, `POST …/relocation-proposals/{id}/explanation`, `POST …/intelligence/questions`, `GET …/intelligence/ai-log`; `origin: AiAssisted` en la propuesta; migración aditiva `AddIntelligenceAiRequests`. Entró sin el gate en verde por decisión del owner. Sin probar contra un proveedor de IA real (el esquema de `suggestedAction` usa la unión `object|null`) | `docs/superpowers/specs/2026-12-07-wms-reubicacion-ia-design.md` |
| Push de mensaje entrante: sólo cuenta la presencia activa | En `develop` sin push (rama `feature/push-presencia-activa`, tarjeta Trello `CV4CxYM4`; aprobado por el owner el 2026-12-06): método nuevo del hub `ReportVisibility(bool visible)` (la web lo llama en cada `visibilitychange` y tras conectar; Android no lo llama), presencia activa por conexión en Valkey (`qep:rt:active:{tenantId}:{memberId}`, umbral `AppPresence:InactivityThresholdSeconds` = 60 s, validado entre 31 y 120) y `IAppMemberPresence.IsActiveAsync`, que usa sólo la compuerta del push (`skip_reason` sigue `connected`). `IsConnectedAsync` no cambia: lo leen el barrido de señal, el de reclamos y la autoasignación de WMS, y el escalamiento de avisos de tarea. Sin migración. **Falta:** frontend (llamar `ReportVisibility`; la tarjeta `[frontend]` aún no existe), suite completa; menores de la revisión sin arreglar (carrera latido/`ZREM`, `ZREM` fallido sin reintento, umbral mínimo sin margen). **Decisión pendiente (producto):** si el escalamiento de avisos de tarea a WhatsApp o correo también ignora las pestañas ocultas | [spec](superpowers/specs/2026-12-07-push-presencia-activa-design.md) |
| WMS: semilla inicial al activar el módulo bodega | En `develop` sin push (merge `ded24a34e`, tarjeta Trello `j1RN7r4S`): prender `wms` siembra la bodega `PRINCIPAL` con nombre «Principal» (`WmsModuleActivation`, gancho `ITenantModulesActivated`; el perezoso del inventario básico sigue como reparación), y toda bodega nueva nace con códigos en español (`PROVEEDOR`, `CLIENTE`, `AJUSTE`, `TRANSITO`, `RECEPCION`, `EN-MANO`; `REC-01` y `GENERAL` igual). Migración `DeleteExistingWarehouses`: su `Up` **borra las bodegas de todas las empresas** y todo lo que cuelga de ellas, kárdex incluido (`DELETE` con el trigger del ledger apagado en la transacción; autorizado por el owner el 2026-12-04, sin clientes productivos). **Al desplegar:** `pg_dump -n wms` antes; con corte (backend a cero réplicas), o un pod viejo recrea «Bodega principal» en inglés; después apagar y prender `wms` por consola en cada tenant para sembrar al instante. Corre también en toda base local que se migre. **Falta:** frontend `isReceivingFixture` reconoce `RECEPCION` (tarjeta `[frontend]`), suite completa | [spec](superpowers/specs/2026-12-04-wms-semilla-inicial-design.md) |
| Clientes: región en texto libre (`regionName`) | En `develop` sin push (merge `98ce83f07`, tarjeta Trello `dLTMJz9m`). Cliente, direcciones y perfiles de facturación guardan `regionName` cuando el país no tiene catálogo de regiones (migración `AddCustomerRegionName`, aditiva); 422 `customers.region.ambiguous` y `…region_name_not_allowed`. **Falta:** frontend (`cOmFI0FA`), decisión del owner sobre copiarla a cotizaciones y proveedores, suite completa | [spec](superpowers/specs/2026-11-29-clientes-region-texto-libre-design.md) |
| Cotizaciones de proyecto (módulo `projects`) | En `main` (`8603d6e9a`), sin despliegue registrado; frontend en `main` del frontend (`c7a37778`, `e047c413`). **Falta:** pruebas y despliegue (ver sus secciones) | `docs/superpowers/specs/2026-11-26-cotizaciones-de-proyecto-design.md` |
| España en tasas de impuesto | En `develop` sin push (rama `feature/spain-tax-rates`, tarjeta Trello `DKqZvgfL`): país `ES` en `TaxCountries` (`IVA`, `Retencion`), IVA precargado por país de la empresa y `taxUnitValue` en `tax-rate-options`. La tasa del envío y «Exento» 0 son una sola por tenant. El IVA se separa cuando la moneda del documento es la del país de la empresa facturadora (`TaxCountries.ItemizesTaxIn`; sin país conocido, COP; rama `feature/itemize-tax-by-billing-country`, tarjeta `8Ufz08p0`). Shopify sigue con la regla «sólo COP». Las respuestas de cotización y pedido traen `itemizesTax` (rama `feature/itemizes-tax-response`, tarjeta `C8XAin1z`). **Falta:** frontend (`Yx69p2uS`, `qrWZyVkE`), suite completa | [spec](superpowers/specs/2026-12-07-spain-tax-rates-design.md), [spec IVA](superpowers/specs/2026-12-07-itemize-tax-by-billing-country-design.md) |
| POS: anular ventas de una caja cerrada | En `develop` sin push (rama `feature/pos-anular-caja-cerrada`, tarjeta Trello `zQ6QVkEU`): la anulación acepta cajas cerradas sin cambiar el arqueo; las cajas traen `voidedAfterCloseCount`, `voidedAfterCloseTotal` y `voidedAfterClosePaymentTotals`, y `SessionClosed` / `pos.sale.void_session_closed` dejan de existir. Migración aditiva `AddCashSessionVoidedAfterClose`. **Falta:** frontend (`9EzWd7pB`), suite completa | [spec](superpowers/specs/2026-12-08-pos-anular-caja-cerrada-design.md) |
| Mínimo de compra compartido con Pedidos | En `develop` sin push (rama `feature/shared-minimum-purchase`, tarjeta Trello `NEY2SzWd`): `GET/PUT /quotations/settings` aceptan `quotations` u `orders`; la fila que crea cualquier otro guardado nace con COP 500000 y USD 200. Sin migración: las filas que ya quedaron en `(6, {})` no se reparan. **Falta:** frontend (`ilfXdG1P`), suite completa | [spec](superpowers/specs/2026-12-07-shared-minimum-purchase-design.md) |
| Anular un pedido anula su cotización de origen | En `develop` sin push (rama `feature/cancel-order-voids-quotation`, tarjeta Trello `iKzOnmia`): la cotización `Converted` o `Sent` pasa a `Voided` con historial y auditoría en el mismo guardado (`Quotation.VoidForCancelledOrder`, `OriginQuotationVoiding`). `Expired` y `Draft` no se tocan; sin backfill ni migración. **Falta:** frontend (`aObedNO7`), suite completa | [spec](superpowers/specs/2026-12-07-cancel-order-voids-quotation-design.md) |
| Aviso sin versión de términos | En `develop` sin push (rama `feature/terms-version-warning`, tarjeta Trello `KEtRC6ic`): sin `Terms:CurrentVersion`, o con el token `#{…}#` sin resolver, el alta de distribuidores falla cerrado y el arranque lo advierte; en `Development` vale `2026-11`. Sin migración ni cambio de contrato. **Falta:** crear `TERMS_CURRENT_VERSION` en `Backend-<env>` **antes** de desplegar (owner), suite completa | [spec](superpowers/specs/2026-12-08-terms-version-warning-design.md) |
| Eliminar un distribuidor aceptado sin pedidos | En `develop` sin push (rama `feature/delete-accepted-distributor`, tarjeta Trello `CS10eMHs`): `DELETE …/wholesale/distributors/{id}` acepta `Active` y `Blocked` sin pedidos mayoristas (409 `wholesale.distributor.has_orders`), deja sin vínculo al proveedor del distribuidor y `allowedActions` trae `delete`. Sin migración. **Falta:** frontend (`6B8gJHAT`), suite completa | [spec](superpowers/specs/2026-12-07-delete-accepted-distributor-design.md) |
| Correo de la empresa facturadora de un distribuidor | En `develop` sin push (rama `feature/correo-empresa-facturadora`, tarjeta Trello `j5QileVL`): invitar y cambiar de empresa exigen correo (`billingCompanyEmail` llena uno vacío; 422 `wholesale.distributor.company_email_required`, 403 `…company_email_forbidden`) y `options` trae `hasEmail`. Sin migración. **Falta:** frontend (`P3xZ7hsI`), suite completa | [spec](superpowers/specs/2026-12-08-correo-empresa-facturadora-design.md) |
| Eliminar un proveedor sin órdenes de compra | En `develop` sin push (rama `feature/delete-supplier`, tarjeta Trello `Gj33BBsP`): `DELETE …/suppliers/{id}` (204; 409 `suppliers.supplier.in_use` o `suppliers.supplier.linked`) y `canDelete` en el detalle; `ReferenceLock` común con clientes cierra la carrera con una orden nueva. Sin migración. **Falta:** frontend (`re9jccjk`), suite completa | [spec](superpowers/specs/2026-12-08-delete-supplier-design.md) |
| Eliminar una empresa sin datos de negocio (rebanada 1 de 5) | En `develop` sin push (rama `feature/tenant-deletion-core`, tarjeta Trello `BW5aSZsu`; contrato aprobado por el owner el 2026-12-08, necesidad `eGkNd96U`): `GET …/operator/tenants/{id}/deletion-preview`, `POST …/deletion` (202, `If-Match`, `confirmationSlug`) y `POST …/deletion/retry`, permiso nuevo `operator.tenants.delete`; `deletion` en `GET /tenants` y `GET /tenants/{id}`. Cada módulo purga lo suyo por `ITenantDataPurger` (Tenancy, Authorization, Identity, ApiAccess, Notifications, Platform, Quotations y Storage con R2 privado y público); una prueba de cobertura falla si una tabla con `tenant_id` no está purgada ni declarada pendiente, y una tabla pendiente con filas responde 422 `tenancy.tenant.deletion_unsupported_data`. Migración aditiva `AddTenantDeletions` (su `Up` no borra nada). Los cambios de empresa (módulos, proveedor, creación de espacio, menú) toman el candado y revisan el guard dentro. **Falta:** rebanadas 2 a 5 (ventas y catálogo `GaMzg0WW`, mensajería `DzasN0fE`, nómina y WMS `uOI4ebIB`, Meta y Shopify `lsZ6CYqK`), frontend (`XqqIs3uv`), suite completa. **No graves abiertos de la revisión:** lease del worker sin renovar, `accountsDeleted` puede contar membresías `Removed`/`Expired`, `FindTablesWithDataAsync` hace ~190 consultas en serie, `Retry` responde 404 `tenancy.tenant.not_found` sin eliminación abierta | [spec](superpowers/specs/2026-12-08-tenant-deletion-core-design.md) |
| Eliminar una empresa con ventas y catálogo (rebanada 2 de 5) | En `develop` sin push (rama `feature/tenant-deletion-sales`, tarjeta Trello `GaMzg0WW`; contrato de la rebanada 1, sin rutas, campos ni permisos nuevos, sin migraciones): purgadores de Catalog, Customers, Companies, Pos, Pipeline, Quotations (con R2: `payment-proofs/` y PDF de cotización), Siigo, Coordinadora, Integrations (sólo conexiones `siigo` y `coordinadora`), Store, Purchases, Suppliers y Wholesale; `ITenantDataPurger.Stage` (`Companies` corre `AfterReferrers` por la FK de `pos.cash_sessions`); la otra empresa vinculada conserva pedidos y órdenes sin el vínculo (`ReleaseWholesaleBuyer`, `ReleaseSupplierTenant`, `ReleaseDistributorTenant`, auditados) y aprobar o cancelar un pedido mayorista sin vínculo ya no da 500. La vista previa trae `invoices`, `orders`, `payments`, `customers`, `products` y `quotations` reales; sólo `payrollPeriods` y `conversations` siguen pendientes. **Falta:** rebanadas 3 a 5, frontend, suite completa. **Abiertos:** `DisabledPaymentProofPublisher.DeleteAsync` es no-op, con `PublicLinks=false` (default) no se borran del bucket público copias ya publicadas (decisión del owner); Shopify queda pendiente hasta la rebanada 5 | [spec](superpowers/specs/2026-12-09-tenant-deletion-sales-design.md) |
| Eliminar una empresa con mensajería y automatización (rebanada 3 de 5) | En `develop` sin push (rama `feature/tenant-deletion-messaging`, tarjeta Trello `DzasN0fE`; contrato de la rebanada 1, sin rutas, campos ni permisos nuevos, sin migraciones): purgadores de Messaging (con R2 `messaging/` y adjuntos programados), Automations, Ai, Shopify (incluye `webhook_deliveries` por dominio), Integrations (ahora todas las conexiones y `shopify_installs`), Scheduling, Support (documentos en R2 por `ISupportDocumentStorage.PurgeAsync`, corre antes de Companies) y Geography. Puerto `ITenantDeletionState` (`TenantDeletionStateReader`, sin caché): los webhooks de Meta, Instagram y Shopify se descartan con `tenant_deleted` (fuera de la alerta) y las colas y workers (campañas, programados, bot, IA, historial, medios, Support, recordatorios, notificaciones in-app y por correo, ciudades) sueltan sin efecto el trabajo de una empresa con eliminación pedida. La vista previa cuenta `conversations` real; sólo quedan pendientes `billing`, `hr`, `loans`, `payroll` y `wms`. **Falta:** rebanadas 4 y 5, frontend, suite completa. **Abiertos (no graves de la revisión):** la guarda no es atómica (una escritura en vuelo durante la purga puede dejar filas huérfanas; verificar cero filas antes de `CompleteAsync`), `shopify.webhook_deliveries` guarda el payload de las entregas ignoradas sin retención, los purgadores no validan el prefijo de las claves de R2, la activación de campañas no tiene guarda | [spec](superpowers/specs/2026-12-09-tenant-deletion-messaging-design.md) |
| Eliminar una empresa con nómina, RRHH y WMS (rebanada 4 de 5) | En `develop` sin push (rama `feature/tenant-deletion-payroll-wms`, tarjeta Trello `uOI4ebIB`; contrato de la rebanada 1, sin rutas, campos ni permisos nuevos): purgadores de Payroll, Hr, Loans, ServiceContracts (`billing`) y Wms (ledger por lotes de 5 000, sin TRUNCATE ni particiones); los PDF de RRHH y la evidencia de bodega los borra Storage. Migración `AllowLedgerPurgeOnTenantDeletion`: su `Up` sólo reemplaza `wms.reject_ledger_mutation()` para admitir un DELETE de la empresa del ajuste local `wms.tenant_deletion_purge` (UPDATE nunca; fuera de una eliminación el ledger sigue inmutable). Guarda en `WmsInventoryEventsProcessor`. La vista previa cuenta `payrollPeriods` real y `TenantDeletionPendingData` queda vacía: ningún módulo responde ya `deletion_unsupported_data`. **Falta:** frontend, suite completa. **Abiertos (no graves de la revisión):** 18 tablas de Wms sin sembrar en la prueba del purgador (su orden no lo cubre ninguna prueba), el chequeo de eliminación vive en C# y no dentro de la función, workers de RRHH y Préstamos sin guarda revisada | [spec](superpowers/specs/2026-12-10-tenant-deletion-payroll-wms-design.md) |
| Eliminar una empresa: baja en Meta y Shopify (rebanada 5 de 5) | En `develop` sin push (rama `feature/tenant-deletion-provider-offboarding`, tarjeta Trello `lsZ6CYqK`; contrato de la rebanada 1, sin rutas, campos ni permisos nuevos): antes de purgar, `TenantDeletionProcessor` llama al puerto `ITenantProviderOffboarding` (`IntegrationsTenantProviderOffboarding`): `DELETE /{wabaId}/subscribed_apps`, `DELETE /{igUserId}/subscribed_apps` (supuesto S1: Meta no lo documenta para Instagram Login) y `appUninstall` de Shopify, 10 s por llamada y 3 min en total. Un fallo no detiene la eliminación y queda `Failed` con código fijo; una WABA o tienda que otra empresa usa queda `KeptShared` sin llamada; el resultado va en la columna nueva `tenancy.tenant_deletions.provider_offboarding` (migración aditiva `AddTenantDeletionProviderOffboarding`) y un reintento no repite las llamadas. **Falta:** frontend, suite completa, probar contra Meta y Shopify reales. **Abiertos (no graves de la revisión):** las eliminaciones anteriores a esta rebanada ya no tienen tokens; carrera entre la comprobación de «compartida» y la llamada; si lulo chat comparte la app de Meta sobre la WABA, también pierde los webhooks; el lease no se renueva y la peor purga no está medida | [spec](superpowers/specs/2026-12-10-tenant-deletion-provider-offboarding-design.md) |
| Impuesto guardado al editar cotizaciones y pedidos | En `develop` sin push (rama `fix/keep-document-tax-on-edit`, tarjeta Trello `yesjYXZx`): editar no cambia la tasa guardada en las líneas ni en el envío, tampoco al cambiar la cantidad; una línea nueva toma la tasa vigente. Reemplaza el refresco de `bIwnUllU`. Sin migración. El cambio de moneda sigue repreciando todo. **Falta:** textos del frontend, suite completa | [spec](superpowers/specs/2026-12-08-keep-document-tax-on-edit-design.md) |
| Shopify: parte de envío de pedidos de otros países | En `main` (`bef48e2b2`, `98b1d85ad`), sin despliegue registrado. **Falta el frontend** (spec en `qep-frontend`, `25b283f3`) | [plan](superpowers/plans/2026-11-26-shopify-parte-de-envio-otros-paises-backend.md), [handoff](superpowers/specs/2026-11-24-shopify-parte-de-envio-otros-paises-backend-handoff.md) |
| Teléfono con indicativo del país | En `main` (backend `da98b8e20`, frontend `494cbeed4`), sin despliegue registrado. **Falta:** el selector todavía no ofrece todos los países; verificar contra Siigo real el cliente con `indicative` y `number` | [spec Siigo](superpowers/specs/2026-11-25-siigo-telefono-indicativo-design.md), [spec Excel](superpowers/specs/2026-11-25-excel-pedidos-indicativo-design.md), [plan](superpowers/plans/2026-11-25-siigo-telefono-indicativo.md) |
| RRHH: editar y eliminar registros de «Cargo y lugar de trabajo» | En `main` (`4a4d5eec6`, tarjeta Trello `W4Ijr9DW`), sin despliegue registrado; frontend en `main` del frontend (`22f8e9fd`, `15ec1a21`). **Por confirmar:** el texto de la confirmación al borrar un registro con PDF | [spec](superpowers/specs/2026-11-26-hr-editar-eliminar-cargo-lugar-design.md), [plan](superpowers/plans/2026-11-26-hr-editar-eliminar-cargo-lugar.md) |
| RRHH: todo PDF que se suelta se purga de R2 | En `develop` sin push (merge `375641d17`, tarjeta Trello `HguYDih9`): los cuatro caminos que quitan o reemplazan un PDF publican `hr.employee.documents-released.v1`, y un barrido diario recoge los huérfanos de más de 24 h (decisión del owner: diario, no una sola vez). **Falta:** suite completa y prueba manual | [spec](superpowers/specs/2026-11-28-hr-pdf-soltados-se-purgan-design.md) |
| RRHH: recordatorio de cumpleaños de empleados | En `main` (`bc2502615`, tarjeta Trello `KNdEXvgF`), sin despliegue registrado. El GET y el PUT del ajuste traen `candidates` y `connections` con estado de plantilla (`18df9611f`, tarjeta `pjzEGHMV`), en `develop` sin push. **Falta:** frontend (tarjeta `4kvFw8GV`, que ya puede dejar `GET /memberships` y las dos llamadas de Messaging); `test-feature.ps1` sobre `18df9611f`; las pruebas del feature original están escritas y sin correr. **Orden de salida:** backend primero | [spec](superpowers/specs/2026-11-26-hr-birthday-notices-design.md), [plan](superpowers/plans/2026-11-26-hr-birthday-notices.md), [spec BFF](superpowers/specs/2026-11-27-hr-birthday-settings-bff-design.md) |
| RR. HH.: salario y altas contra la nómina congelada | En `develop` sin push (merge `b413c38ef`, tarjeta Trello `N8gsCU6N`). Reescribir un salario que rigió en una nómina aprobada o cerrada da 422 `hr.salary.used_by_payroll`; las altas de salario y de cargo cuyo rango alcanza una nómina congelada también se rechazan; `SalaryRecordDto.canEdit`. **Falta:** frontend (tarjeta por crear, con el contrato) y la suite completa | [spec](superpowers/specs/2026-11-28-hr-salario-usado-por-nomina-design.md) |
| PDF de cotización y pedido: símbolo de moneda en la tabla | En `develop` sin push (rama `feature/pdf-currency-symbol-in-table`, tarjeta Trello `LKAzJ7nH`). Las celdas de dinero de la tabla de ítems (valor unitario, con descuento y subtotal) llevan el símbolo, como los totales. Sólo la plantilla `quotation.typ`: sin migración ni contrato. Los PDF ya guardados no se regeneran (la huella no mira la plantilla); salen con símbolo al cambiar la cotización. **Falta:** la suite completa | sin spec (presentación) |
| Nómina: ingresos ocasionales y marca «Ya pagado» | En `develop` sin push (rama `feature/payroll-ocasionales`, tarjeta Trello `aMuVTujS`). `occasional` y `alreadyPaid` en `incomes[]`, `defaultOccasional` en los conceptos, columnas opcionales `OCASIONAL` y `YA PAGADO` en el Excel; motor `2026.12.1`. **El «Neto» incluye lo ya pagado:** hasta que exista el archivo de banco, transferir con ese número paga dos veces. **Al desplegar:** este backend completo, después la pantalla y después el catálogo; no aprobar nómina si se vuelve a la versión anterior con marcas guardadas. **Falta:** frontend (`4r5R9XTj`), suite completa, y que el contador confirme D-1 | [spec](superpowers/specs/2026-12-02-payroll-ocasionales-design.md), [plan](superpowers/plans/2026-12-02-payroll-ocasionales.md) |
| Agente de IA: la conversación que no pudo retomar | En `develop` sin push (rama `fix/ai-falla-sin-codigo`, tarjeta Trello `Bx8aetg7`). El traspaso y el historial dicen la causa (`agent_deleted`, `agent_paused`, `agent_not_published`) y queda una sesión `Failed`; el historial ya no esconde las de agentes borrados (`agentDeleted`). Sin migración. **Falta:** frontend (frases de los códigos, sin ellas el hilo dice sólo «falló») y la suite completa | [spec](superpowers/specs/2026-12-03-ai-falla-sin-codigo-design.md) |
| Catálogo: miniatura de producto en listados y líneas | En `develop` sin push (rama `feature/miniaturas-producto`, tarjeta Trello `5522Naqx`). `thumbnailUrl` en el producto del listado y en la variante vendible, y `productThumbnailUrl` en la línea de cotización y pedido: la miniatura de 320 px del mismo archivo que `imageUrl`, o `null`. Sin migración ni consultas nuevas. También `thumbnailUrl` en `/pos/products`, `/pos/products/by-code` y el catálogo del proveedor (rama `feature/miniaturas-pos-mayorista`, tarjeta `MnTgetXo`). **Falta:** frontend (`ZGEVCLKc`, `ecHBdH7H`) y la suite completa | [spec](superpowers/specs/2026-12-03-miniaturas-producto-design.md) |
| Tienda: icono de la app (PWA) | En `develop` sin push (merge `8f033ff96`, tarjeta Trello `xHgsufTA`). Nuevo dueño de archivo `FileOwnerType.StoreIcon` con perfil propio (PNG, cuadrado ≥512 px) y variantes `icon-192`/`icon-512`/`icon-180`; `OnlineStore.IconFileId` (como el banner); `PUT /store/settings` suma `iconFileId`, el GET de settings suma `icon.{imageFileId,imageUrl}` y la API pública `icon.{url192,url512,url180}`; 422 `store.settings.icon_invalid` y `storage.image.icon_dimensions`. Migración aditiva `AddStoreIconFileId` (`store.stores.icon_file_id uuid NULL`, no borra nada). **Falta:** frontend del backoffice (tarjeta `IHKS4EJh`), manifest del storefront (tarjeta `er7d3QoX`) y la suite completa | [spec](superpowers/specs/2026-12-05-store-icon-file-owner-design.md) |
| Tienda: banner de escritorio y de celular (rebanada 1) | En `develop` sin push (rama `feature/banner-escritorio-celular`, tarjeta Trello `A8Ksyx1u`, necesidad `JGRH7luf`). Nuevo dueño `FileOwnerType.StoreMobileBanner` (por ahora perfil `banner`; la rebanada 2, `zuW0wSXE`, le da `banner-mobile`); `OnlineStore.DesktopBannerFileId` y `MobileBannerFileId`; `PUT /store/settings` cambia `bannerFileId` por `desktopBannerFileId`/`mobileBannerFileId`, el GET devuelve `banner.{text,desktop,mobile}` y la API pública `banner.{text,desktopImageUrl,mobileImageUrl}`; 422 `store.settings.desktop_banner_invalid`/`mobile_banner_invalid` (sale `banner_invalid`). Migración `DesktopAndMobileStoreBanner`: renombra `banner_file_id` → `desktop_banner_file_id` y agrega `mobile_banner_file_id uuid NULL` (no borra nada). **Al desplegar:** el rename rompe a los pods viejos (500 al cargar cualquier tienda, de todos los tenants, durante el rollout). El owner acepta esos 500 y se despliega sin corte (2026-12-05: «excepto el 500», leído como «acepto»). **Falta:** backoffice (`xzeam74J`), storefront (`CgOaEbHv`) y la suite completa | [spec](superpowers/specs/2026-12-05-banner-escritorio-celular-design.md) |
| Tienda: banner de celular más liviano (rebanada 2) | En `develop` sin push (rama `feature/banner-mobile-profile`, tarjeta Trello `zuW0wSXE`). `ImageProfile.MaxWidth` opcional (con `null`, los perfiles de antes salen idénticos, decodificación incluida); perfil `banner-mobile` = 1200 px de ancho, alto hasta 16383 (lado máximo de WebP), WebP 80, medido ya orientado por EXIF; `StoreMobileBanner` lo usa. Sin migración ni contrato nuevo. **Falta:** la suite completa | [spec](superpowers/specs/2026-12-05-banner-mobile-profile-design.md) |
| Imágenes: motor de optimización compartido | En `develop` sin push (rama `feature/fotos-producto-optimizadas`, tarjeta Trello `6OsBRGpn`). `IImageOptimizer` con perfiles en `BuildingBlocks.Infrastructure/Imaging` (único que referencia ImageSharp, con Mensajería); Storage optimiza al completar la subida: lo guardado sale en WebP (producto 1600 px q85, banner 2400 px, logo sin pérdida), lo que va a Meta en JPEG, y la miniatura de 320 px en WebP con pérdida. Sin migración ni contrato nuevo: tras `complete`, `mimeType`, nombre, URL y `sizeBytes` cambian. **Antes de desplegar:** probar con R2 real que el ETag de una subida de una parte es el MD5 (si no, toda subida queda en cuarentena `storage.file.content_mismatch`). **Falta:** reemplazar las 64 fotos de Origen Botánico con `cargar-imagenes.ps1 -Reemplazar` tras el despliegue y la suite completa | [spec](superpowers/specs/2026-12-03-fotos-producto-optimizadas-design.md) |
| Cronología de cotización y pedido agrupada | En `develop` sin push (rama `feature/cronologia-agrupada`, tarjeta Trello `xhmOloIx`). Los movimientos de un mismo guardado llegan como uno solo, con `details` en varias líneas que puede pasar de 500; el conteo de movimientos baja. Es de lectura: sin migración, también agrupa lo ya guardado. **Falta:** frontend (`whitespace-pre-line`) y la suite completa | [spec](superpowers/specs/2026-12-03-cronologia-agrupada-design.md) |
| Nómina: ausencias, R1 a R3 | En `develop` sin push (ramas `feature/payroll-ausencias`, `feature/payroll-ausencias-r2` y `feature/payroll-ausencias-r3`, tarjetas Trello `zhlQpwV5` y `M64rX2hG`). Rutas `…/employees/{e}/absences` con días por quincena, solapes y prórrogas. El motor `2026.12.3` paga `GeneralIllness` (días 1 a 180), `WorkAccident` y `PaidLeave`; los demás tipos, el día 181 en adelante y el complemento al 100 % siguen bloqueados (`AbsenceNotSupported`). Migraciones aditivas `AddAbsences`, `AddAbsenceDaysToResults` y `AddGeneralIllnessRates` (sólo amplía un `CHECK`). R3: la base por día se topa en 25 SMMLV ÷ 30 en las tres fuentes; un empleado con ausencias no se borra (422 `hr.employee.not_deletable`); una clave legal sin filas se carga con cualquier vigencia (sin 409 `hr.legal_parameter.in_use`); el preview recibe `absenceId` al editar (tarjeta `U2sV6AKF`). **Al desplegar:** R1 y R2 juntas; no liquidar ni aprobar durante el rollout; después, sin pods viejos, cargar por la consola los dos porcentajes de incapacidad (sin ellos, una incapacidad común deja en 422 la quincena de esa empresa), y una vez cargados no se vuelve a una versión anterior. **Falta:** validación del contador, frontend y la suite completa | [spec](superpowers/specs/2026-12-03-payroll-ausencias-design.md) |
| Nómina: vacaciones compensadas y pago de cesantías e intereses | En `develop` sin push (rama `feature/payroll-vacaciones-cesantias`, tarjeta Trello `2xFukRWp`). Vacaciones `kind` (`Enjoyed`, `Compensated`) con `compensatedDays`: la compensada no ocupa días ni se solapa, y sólo suma a la base de parafiscales. Conceptos del sistema «Pago de cesantías» y «Pago de intereses a las cesantías» (…0026 y …0027, el catálogo pasa a 45), fuera de toda base; marcarlos salariales, ocasionales o recurrentes da 422. Motor `2026.12.4`; `PayrollTotalsDto` +3 campos; «Resumen» en Excel a 36 columnas. Migración aditiva `AddVacationKind` (recrea `EX_vacations_no_overlap` sólo para `Enjoyed`). **Al volver atrás** con compensadas guardadas no se corre el `Down`. **Riesgo:** una compensada que queda fuera del contrato al acortarlo se omite sin bloquear. **Falta:** frontend, validación del contador y la suite completa | [spec](superpowers/specs/2026-12-03-payroll-vacaciones-cesantias-design.md) |
| Nómina: días de vacaciones con contrato parcial | En `develop` sin push (rama `fix/payroll-dias-vacaciones-contrato`, tarjeta Trello `b7aafozN`). Los días de vacaciones se cuentan sobre lo que cubre el contrato (`ContractCoverage`); motor `2026.12.2`, sin migración ni cambio de contrato HTTP. **Antes de desplegar:** un Liquidado con el motor viejo no se desactualiza solo y se puede aprobar con el valor malo; reliquidar los que tengan `worked_days < 0` en `payroll.employee_results` y los de contratos que empiezan dentro de una segunda quincena con vacaciones hasta el final. **Falta:** la suite completa | [spec](superpowers/specs/2026-11-23-nomina-vacaciones-disfrutadas-design.md) |
| Nómina: frecuencia de los recurrentes y nota por quincena | En `develop` sin push (rama `feature/payroll-frecuencia-nota`, tarjeta Trello `YwKCLis0`). `frequency` (`EveryHalf`, `FirstHalf`, `SecondHalf`) en los recurrentes y `notes` (hasta 500) en las capturas; guardar sin cambiar las líneas ya no desactualiza un Liquidado. Migración aditiva `AddRecurringFrequencyAndPeriodNotes`; el motor no cambia. **Al desplegar:** este backend completo y después la pantalla. **Al volver atrás** con frecuencias guardadas no se liquida ni se aprueba nómina, porque el código viejo paga en las dos quincenas; no se corre el `Down`. **Falta:** frontend y la suite completa | [spec](superpowers/specs/2026-12-03-payroll-frecuencia-nota-design.md) |
| Nómina: catálogo de conceptos de fábrica | En `develop` sin push (rama `feature/payroll-catalogo-conceptos`, tarjeta Trello `912zFsvs`). 43 conceptos del sistema (12 de antes y 31 nuevos; «Día Familia Aux Transporte» salió por decisión del owner) en `SystemConcepts`; un propio activo del mismo tipo y nombre oculta el del sistema, y en el Excel gana el propio frente a los 31. Sin migración. **Antes de producción:** que el contador revise los conceptos de D-5, porque uno ya usado no se puede quitar, y desplegarlo después de la pantalla de novedades. **Al volver atrás** con conceptos nuevos en uso, liquidar o ver un período Liquidado que los use da 500. **Riesgo:** si una empresa crea un ingreso propio con el nombre de una deducción nueva del sistema, el mismo Excel pasa a entrar como ingreso, sin aviso. **Falta:** frontend (`4r5R9XTj`), suite completa | [spec](superpowers/specs/2026-12-02-payroll-catalogo-conceptos-design.md), [plan](superpowers/plans/2026-12-02-payroll-catalogo-conceptos.md) |
| Alta de cliente con sus perfiles de facturación | En `develop` sin push (merge `0b43bf5a6`, tarjeta Trello `gPRWKkXq`). `POST /customers` acepta `billingProfiles[]` y los crea en el mismo guardado; errores con clave por índice. **Falta:** la suite completa y el merge del frontend (tarjeta `boyBajOt`, con el contrato comentado). **Orden de salida:** backend primero | [spec](superpowers/specs/2026-11-27-alta-cliente-con-perfiles-facturacion-design.md) |
| Plataforma: consola de colas | En `develop` sin push (merge `345fb9525`, tarjeta Trello `CN1QTtcc`). `GET …/operator/queues` con el permiso `operator.queues.read`: las ocho colas, `null` si no se mide o no se pudo leer, tope total de 10 s. **Decisión del owner:** autorizó la prueba nueva de `CompositionRootTests`. **Falta:** frontend (tarjeta `tCGWdb4x`, con el contrato comentado) y la suite completa. Dos unitarias de Messaging ajenas a esta rama quedan rojas en `develop` (`TheKindIsStoredByNameAtTheEnd` de `AppointmentReminder` y `WholesaleInvitationNotice`) | [spec](superpowers/specs/2026-11-27-plataforma-colas-design.md) |
| Tenancy: crear un workspace desde la sesión | En `develop` sin push (rama `feature/tenancy-crear-workspace`, tarjeta Trello `ilM5iNZr`). `POST /tenants/{tenantId}/workspaces` para cualquier miembro activo si el tenant tiene el interruptor encendido (nace apagado), 5 cada 24 h por persona; quien lo crea queda como dueño y único miembro. El interruptor por tenant está en la consola de operador. **Al desplegar:** no mover el interruptor hasta terminar el rollout; con una réplica vieja o un rollback, el historial de ese tenant responde 500. **Falta:** el frontend (tarjeta `v1QmJXwA`) | [spec](superpowers/specs/2026-12-02-tenancy-crear-workspace-design.md) |
| País de «Facturar a» obligatorio en cotizaciones y pedidos | En `develop` sin push (merge `0f9b7573f`, tarjeta Trello `PGAmC4DJ`). La facturación guarda `CO` literal; guardar desde la consola una facturación con nombre sin país da 422; Siigo reporta `customer_country_missing`. **Falta:** frontend (tarjeta `QolgF4Ma`, con el contrato comentado) y la suite completa. **Orden de salida:** con el frontend, o la consola recibe el 422 | [spec](superpowers/specs/2026-11-27-pais-facturar-a-obligatorio-design.md) |
| Número de documento numérico en NIT, CC y CE (en RRHH: CC, CE, PEP y PPT) | En `main` (`cd5cbcabc` y correcciones `931c795d0`), sin despliegue registrado. Se bloquea siempre, también un número viejo con letras que vuelve sin cambios (decisión del owner). **Falta:** frontend (prompt entregado al owner) y la suite completa | [spec](superpowers/specs/2026-11-27-numero-documento-solo-digitos-design.md), [plan](superpowers/plans/2026-11-27-numero-documento-solo-digitos.md) |
| Tipos de documento de Costa Rica (`CED_FIS`, `DIMEX`, `CED_JUR`) | En `develop` sin push (merge `795a8771b`, tarjeta Trello `I2t3vqCz`): en el catálogo común, los enums de Customers, Quotations y Suppliers, la restricción de Companies (migración `AddCostaRicaCompanyDocumentTypes`), el PDF, el formulario público de soporte y Siigo (`id_type` 50). Una jurídica de CR exige `CED_JUR`. **Falta:** frontend, que contabilidad confirme el `id_type` 50 (tarjeta `mx0ytqLk`), suite completa (el gate avisa cambio transversal) y revisar si hay clientes o empresas de CR guardados con `TAX_ID` | [spec](superpowers/specs/2026-11-28-documentos-costa-rica-design.md) |
| Integración con Coordinadora (guías de transporte) | En `develop` sin push (rama `feature/integracion-coordinadora`, tarjetas Trello `PvgVP208` y `0gC5oQdw`). Módulo apagado en todos los tenants (P-1); P-1 a P-5 aprobadas por el owner. **Falta:** validar contra el sandbox (V-1 a V-5, tarjeta `PKyLfM2O`, espera credenciales) y el frontend (`TzxhLUTP`) | [spec](superpowers/specs/2026-11-21-integracion-coordinadora-design.md) |
| WMS: reclamo de tarea mantenido por SignalR (R1) | En `develop` sin push (merge `590b62e90`, tarjeta Trello `mzyMC4M6`): el barrido `TaskLeaseSweep` renueva el lease de quien sigue conectado al hub, `WmsClaimConnectionObserver` hace correr el plazo al cerrar la conexión, pausar o salir de turno también lo hace correr, y avisos en vivo `LeaseExpired`/`Claimed`. **R2:** `POST /tasks/{id}/heartbeat` retirado (responde 404; rama `fix/wms-r2-retirar-heartbeat`, tarjeta `bcnFhR1t`; el owner lo autorizó sin los 7 días de log porque la app nueva ya está instalada y no hay producción). Menores 2 a 4 de la revisión: riesgo aceptado por el owner, documentados en `.claude/rules/wms.md` (tarjeta `mY3zIw5J`). **Falta:** suite completa | [spec](superpowers/specs/2026-12-01-wms-reclamo-por-signalr-design.md), [plan](superpowers/plans/2026-12-01-wms-reclamo-por-signalr.md) |
| Mensajería: reporte, tiempo de respuesta exacto y usuarios atendidos | En `develop` sin push (rama `feature/reporteria-mensajeria`, tarjeta Trello `9TlxaHPo`): `averageSeconds` y medianas por bucket, «respuesta de asesor» sólo humana (sin plantillas automáticas —incluida la encuesta de Soporte, decisión del owner 2026-12-02—, programados, campañas ni ecos), reacciones sin reloj, campañas cuentan desde el primer entrante, y `attendedContacts` (hoy, 7, 30 días y el mes) en `/messaging/reports/summary`. **Falta:** frontend (DP-1 ficha principal con la respuesta del asesor, DP-13 etiqueta), textos automáticos de Soporte que cuentan como respuesta humana (tarjeta `as2US1vM`), lentitud con volumen alto, medida sólo con datos sintéticos (tarjeta `DXMhoHyY`), suite completa | [spec](superpowers/specs/2026-12-02-reporteria-mensajeria-design.md), [plan](superpowers/plans/2026-12-02-reporteria-mensajeria.md) |
| Mensajería: reporte `summary` más rápido | En `develop` sin push (rama `fix/reporte-mensajeria-summary-lento`, tarjeta Trello `DXMhoHyY`): consulta de sesiones reescrita sin cambiar los números, sin JIT, índice `IX_messages_conversation_created` con `CONCURRENTLY` y tope de 45 s por consulta (422 `validation.failed`, `errors.from`). El candado de arranque ahora sondea. **Al desplegar:** crea el índice a mano **antes** (SQL en el spec § 9); con el índice en construcción, el pod nuevo falla con `55006` y reintenta. **Falta:** suite completa y el tiempo real en producción | [spec](superpowers/specs/2026-12-03-reporte-mensajeria-summary-rendimiento-design.md) |
| Mensajería: reporte de esperas (DP-6) | En `develop` sin push (rama `feature/messaging-reporte-esperas`, tarjeta Trello `7ohHcTVW`): `GET /messaging/reports/waits/summary` mide cada espera, también dentro de una conversación abierta, con dos relojes (`anyReply` y `advisorReply`), serie y asesores. Mismo permiso y filtros que `summary`, que no cambia; tope de 92 días, 53 semanas o 12 meses; el copiloto no la ve. Sin migración ni índice. **Falta:** frontend, suite completa. **Riesgos:** 5,7 s para 92 días con 2,16 M de mensajes sintéticos; memoria de un rango de 12 meses estimada, no medida, y sin límite de concurrencia (D-12); un fallido reenviado o un cambio de número pueden dejar una pendiente falsa | [spec](superpowers/specs/2026-12-02-messaging-reporte-esperas-design.md), [plan](superpowers/plans/2026-12-02-messaging-reporte-esperas.md) |
| WMS: Mi día (productividad propia del operario) | En `develop` sin push (rama `feature/wms-mi-dia`, tarjeta Trello `ub6gvlJB`): `GET /warehouses/{id}/me/productivity?period=today|week` con `mine`, `warehouseAverage` (nulo con menos de 3 personas además de quien consulta; cifras redondeadas a 5), `completed[]` (hasta 100); duración por tramos de reclamo unidos menos pausa y fuera de turno; «Hoy» por día del turno. Índice `IX_tasks_completed`. **Falta:** Android Mi día (`JznrJK9Q`), suite completa | [spec](superpowers/specs/2026-12-02-wms-mi-dia-design.md), [plan](superpowers/plans/2026-12-02-wms-mi-dia.md) |
| WMS: productividad de los operarios para el supervisor | En `develop` sin push (rama `feature/wms-productividad-supervisor`, tarjeta Trello `RMW035rv`): `GET /warehouses/{id}/productivity` y `…/productivity/{memberId}` con `period=today/week/month/range` (hasta 31 días y 10 000 tareas), permiso nuevo `wms.productivity.read` en `admin` y «Supervisor de bodega», y auditoría de quién consulta a quién. Sin migración. **Al desplegar:** agregar el permiso a mano a los roles de los tenants que ya tienen `wms`, con todos los pods nuevos y después de publicar Android `rQNBXtqE`. Una tarea cerrada antes de un turno que empieza a medianoche cuenta en el día del turno, igual en «Mi día» (rama `fix/wms-productividad-dia-turno`, tarjeta `YH7rd6K2`); la ventana se mide contra la apertura real porque el turno no guarda su hora programada. **Falta:** frontend, medir el costo con volumen real, suite completa | [spec](superpowers/specs/2026-12-02-wms-productividad-supervisor-design.md), [plan](superpowers/plans/2026-12-02-wms-productividad-supervisor.md) |
| WMS T6: picking de dos pasos | En `develop` sin push (rama `feature/wms-t6-picking`, tarjeta Trello `ywZpqnWn`): ubicación `HANDLING` por bodega y rol `Packing`, tarea `Pick` de dos pasos (`take` por línea, `deliver` a la estación), stock en mano y `NeedsRecovery`, permiso `wms.pick.perform`, pedido de salida `Picking`/`Picked` con un `Pick` abierto por pedido, faltante con reasignación y cancelaciones. **Desplegar con `RollingUpdate`** (decisión del owner, 2026-12-02: no hay WMS en uso en producción; reemplaza el corte del 2026-12-01) y sin prender `wms` en ningún tenant hasta terminar el rollout. Con WMS en uso haría falta corte: `AddPickingLocations` inserta ubicaciones con rol `Handling` que los pods viejos no saben leer. **Falta:** agregar `wms.pick.perform` a mano a los roles de los tenants que ya tienen `wms`, clientes (frontend W3 `riSExIhn`, Android A4), suite completa. `Hold`/`Unassign` sobre `NeedsRecovery` ya responden 422 `wms.task.stock_in_hand` con `quantityInHand` (§6.2; rama `fix/wms-t6-needsrecovery-stock-in-hand`, tarjeta `42X2q2Dx`) | [spec](superpowers/specs/2026-11-29-wms-t6-picking-design.md), [plan](superpowers/plans/2026-12-01-wms-t6-picking.md) |
| WMS T7: empaque, alistamiento y despacho | En `develop` sin push (rama `feature/wms-t7-empaque`, tarjeta Trello `UxXTIbwK`): placas `HandlingUnit` con reservas en la placa y etiquetas PDF, tarea `Pack` (cajas, empacar, desempacar, cerrar, `finish` con `ORDER_CHANGED` por líneas, `PackShort`/`PackOver`), pedido `Packed`/`Staged`/`Shipped`, `Stage` al carril, despacho SK (`wms.shipment.dispatch`, única salida del ledger, documento `OutboundOrder`), despacho parcial por empresa con `accept-short` (apagado: el pedido corto espera stock), producto equivocado (`WrongItemPicked` + `Exchange`), `Adjust` y devoluciones por `Putaway`. Quotations consume `wms.outbound.packed.v1` con inbox propio (`Prepared` con origen `WmsPacking`, sin doble descuento). La anulación de un pedido ya `Shipped` se ignora con log (G3). **Desplegar con `RollingUpdate`**, como T6 (owner, 2026-12-02). **Falta:** agregar `wms.pack.perform` y `wms.shipment.dispatch` a mano a los roles de los tenants que ya tienen `wms`, clientes (frontend W3 `riSExIhn`, Android A4 `KLmnWEHz`), suite completa; `toControl` exige una ubicación `Quarantine` activa (V-23) | [spec](superpowers/specs/2026-12-02-wms-t7-empaque-despacho-design.md), [plan](superpowers/plans/2026-12-02-wms-t7-empaque-despacho.md) |
| WMS T8: cross-docking contra faltantes | En `develop` sin push (rama `feature/wms-t8-crossdock`, tarjeta Trello `D1YPHeFW`): al asentar una recepción, lo que espera un pedido corto entra al muelle `Available` con su reserva y nace un `CrossDock` hacia la estación de empaque; el `Putaway` descuenta lo cruzado. Interruptor por bodega `PUT /warehouses/{id}/cross-dock` (`wms.warehouse.manage`), apagado por defecto, 24 h de espera. Alerta `crossDockWaiting` en el tablero. **Desplegar sin corte** (`AddCrossDock`, aditiva) y encender el interruptor sólo después del rollout. **Antes de desplegar:** contar los saldos `Available` en muelles y moverlos a un bin, porque el muelle deja de ser candidato de asignación y destino de `Replenish` aunque el interruptor esté apagado (D-3, V-12). **Falta:** clientes, suite completa. Riesgos 1, 2, 5 y 7 arreglados (rama `fix/wms-t8-riesgos`, tarjeta `8XyGb4Hj`): el cruce respeta el tope de 500 del ledger, `PackShort` no suelta lo cruzado a medias, el muelle nunca es estación de empaque y la asignación trunca a la precisión. Riesgos 4 y 6 arreglados (rama `fix/wms-t8-riesgos-3-4-6`): `Adjust` y la cancelación no crean `Putaway` de lo que un faltante de cruce no encontró, la alerta de espera ya no lista un pedido sin nada cruzado en la estación (suelto o en caja) y `Adjust` que cierra el `CrossDock` postea una sola vez. Riesgo 3 arreglado (rama `fix/wms-t8-riesgo-3-conteo-muelle`): el conteo ciego del muelle cuenta `Available` y `Received` juntos con un solo `Count` por bin, fuera del muelle sigue por clave, y lo encontrado vuelve con un solo `Putaway`; encender con todos los pods al día. R-a y R-b arreglados (rama `fix/wms-t8-ra-rb`): al contabilizar el ajuste del conteo con diferencia del muelle se devuelve lo cruzado que queda `Available` y sin reserva, y `Adjust` y la cancelación toman el candado del `Count` pendiente (la cancelación, todos a la vez y en orden). R-c (deadlock reintentable en el faltante) aceptado por el owner. **Riesgos abiertos** (detalle en la tarjeta `8XyGb4Hj`): ajuste contabilizado con el `CrossDock` aún abierto, o rechazado (`count_stale` o supervisor), deja lo cruzado sin `Putaway`; posible 500 en `OutboundOrderAdjuster` con el muelle con rol `Packing` (anterior a la rama) | [spec](superpowers/specs/2026-12-02-wms-t8-crossdock-design.md), [plan](superpowers/plans/2026-12-02-wms-t8-crossdock.md) |
| WMS: horarios de turno por bodega y cierre automático del turno | En `develop` sin push (rama `feature/wms-turnos`, tarjeta Trello `lnJPO3e6`): horario por bodega (`GET`/`PUT /warehouses/{id}/shifts`, `/shifts/current`), tolerancia y duración máxima (`PUT /settings/shifts`), `OperatorShift` abierto y cerrado con la disponibilidad, cierre automático `ShiftCloseSweep` dentro de `OperatorSignalSweeper` que hace correr el reclamo como el cierre manual, extensiones (`POST /me/shift/extensions`) y lista del día (`GET /warehouses/{id}/operator-shifts`). **Interruptor `Wms:Shifts:AutoCloseEnabled` apagado** hasta que Android 5/5 esté en todos los celulares. **Falta:** clientes (Android `J43wnuqz`, frontend `SdxObgwA`), suite completa | [spec](superpowers/specs/2026-12-01-wms-turnos-por-bodega-design.md), [plan](superpowers/plans/2026-12-01-wms-turnos-por-bodega.md) |
| WMS: la asignación de salida no usa lotes vencidos | En `develop` sin push (merge `3331c949d`, tarjeta Trello `20VaiNKf`): `PickAllocationStrategy` descarta lotes con `ExpirationDate` anterior al día de la empresa (el que vence hoy sí sirve); si sólo queda stock vencido la línea queda `Short`. Sin margen de vida útil, por decisión del owner. **Falta:** suite completa | Decisión en la tarjeta |
| WMS: tiempo real, avisos de tareas y push (FCM) | En `develop` sin push (merge `54bc9a8cc`, tarjeta Trello `B2w1bi9b`): `wmsTaskChanged` y el tópico `wms:warehouse:{id}` con `wmsWarehouseTasksChanged` (G-10 backend), campana `WmsTaskAssigned/Unassigned/Urgent`, registro de dispositivos (`PUT/DELETE /me/devices/{installationId}`), envío FCM sólo datos (`push_deliveries`, `Notifications:Push:Provider=off` por defecto), `GET /wms/settings` y `PUT /wms/settings/task-push` (urgente libre a operarios). Evento `wmsStockMoved` en el mismo tópico, un aviso por ruta (origen, destino, motivo, placa; tope 100 por bodega y commit) tras el commit de `WmsUnitOfWork`, sin outbox ni saldos iniciales (rama `feature/wms-en-vivo-stock-moved`, tarjeta `b6TNlJdA`; spec `2026-12-07-wms-en-vivo-stock-moved-design.md`). Un miembro conectado en la primera revisión se vuelve a mirar a los 45 s antes de saltar el push (merge `60332ff1c`, tarjeta `6WesunL9`). **Falta:** verificar con FCM real (`Message.Token` obsoleto en FirebaseAdmin 3.7.1), secreto de FCM en el despliegue, no prender `fcm` con más de una réplica sin `Valkey:Areas:Presence`, frontend (tablero en vivo y pantalla de ajustes), contrato a `qep-android`, suite completa | [spec](superpowers/specs/2026-11-28-wms-tiempo-real-y-push-design.md), [plan](superpowers/plans/2026-11-28-wms-tiempo-real-y-push.md) |
| Mensajería: push FCM de mensaje entrante | En `develop` sin push (merge `97e5994db`, tarjeta Trello `M7vlb20g`). La ingesta en vivo (WhatsApp e Instagram) escribe `messaging.message.received.v1` en su transacción; `ConversationsPushConsumer` encola un push `ConversationMessageReceived` al asignado o, sin asignado, a los lectores activos con `messaging.conversation.read` (tope 200); sin push si el bot lo atiende (P-1). FCM sólo datos: `kind`, `tenantId`, `conversationId`, `contactName?` (≤ 100, una línea), ttl 1 h, `collapse_key = conversationId`; nunca el texto. Compuerta por kind (`messaging`, `forbidden`), presencia con segunda mirada a los 45 s. Migración aditiva `AddConversationPushDeliveries` (`task_id`/`warehouse_id` nullable, `conversation_id`, `CHECK`). **Al desplegar:** sin corte, pero un pod viejo puede agotar los intentos de una fila de conversación (push perdido durante el rollout). **Falta:** app Android (tarjeta `rt0odq4M`), suite completa | [spec](superpowers/specs/2026-12-04-push-mensaje-entrante-design.md) |
| WMS: disponibilidad del operario y modo de asignación (R1 a R5) | En `develop` sin push ni despliegue (merges `779aa0d50`, `93f434377` y `f682ef3ea`, tarjeta Trello `Sef5oi3J`; spec aprobado por el owner el 2026-12-01). **R1:** `GET`/`PUT /me/availability` (`Available`/`Paused` con motivo fijo/`OffShift`, resumen del turno), historial, `wmsAvailabilityChanged`, tópico `wms:operators:{id}` + `wmsOperatorsChanged`, `GET /warehouses/{id}/operators`, `availability` en `assignees`. **R2:** modos `Automatic`/`Manual`/`Free` por tipo de tarea (default `Free`), umbrales por tenant (10 y 30 min), `PUT /settings/assignment`, `next` según el modo. **R3:** `NoSignal` derivado (observador del hub y barrido). **R4:** motor de asignación automática con ofertas de 3 min, enfriamiento de 15 min y reconciliación; la urgente sin asignar avisa a operarios si el tipo es `Free`, a supervisores si es `Manual` y a nadie si es `Automatic` (D-12, el owner pidió «la mejor práctica»). **R5:** `next` exige `Available` detrás de `Wms__Availability__NextRequiresAvailable`, **apagado por defecto**. **Falta:** prender ese interruptor cuando Android 1/5 esté desplegada, desplegar el backend antes que Android y frontend, con más de una réplica `Valkey:Areas:Presence`, la consulta de purga de `wms.operator_availability_events`, y decidir M-3 (observadores del hub construidos en cada invocación, toca `AppHub`) y M-8 | [spec](superpowers/specs/2026-11-30-wms-disponibilidad-del-operario-design.md), [plan](superpowers/plans/2026-12-01-wms-disponibilidad-del-operario.md) |
| Configuración: una ruta y un etag por sección de `/settings` | En `develop` sin push ni despliegue (merge `95716a2c1`, tarjeta Trello `WYyytEeP`; el frontend ya está en su `develop`, tarjeta `RhFNOi02`). `PUT /identity`, `PUT`/`DELETE /identity/logo`, `PUT /regional` y `PUT /customers` bajo `/api/v1/tenants/{tenantId}/settings`, cada uno con `If-Match` de su sección (428 sin header, 412 `concurrency.conflict` con uno viejo) y `sectionETags` en `TenantSettingsResponse` (hash del contenido, sin migración). Dos secciones guardadas a la vez salen en 200 (reintento acotado de 3). Las rutas viejas (`PUT /settings`, `/settings/logo`) no cambian. **Falta:** desplegar el backend **antes** que el frontend; `PUT`/`DELETE /identity/logo` no reintentan y pueden dar un 412 pasajero; antes de desplegar, una consulta de solo lectura de `defaultCulture` por tenant (las rutas de sección validan también lo guardado de las otras); tarjeta para retirar `PUT /settings` y `/settings/logo` cuando el frontend nuevo esté en producción | [spec](superpowers/specs/2026-11-30-settings-por-seccion-design.md), [plan](superpowers/plans/2026-11-30-settings-por-seccion.md) |
| Catálogo: disponibilidad de código y código de barras | En `develop` sin push (merge `430a9b236`, tarjeta Trello `JOCs7vNS`). `GET …/catalog/products/identifier-availability?code=&barcode=&excludeProductId=`, permiso `catalog.product.manage`, 422 `catalog.availability.value_required`; exacto y ordinal como los índices únicos. **Falta:** frontend (tarjeta `g7mj2bcH`) y la suite completa (el gate avisa cambio transversal) | Contrato en la tarjeta (sin spec) |
| Integración con Siigo | En `main` y desplegada (`6f56c7265`); cliente con indicativo (`da98b8e20`), clientes de otros países (`840c5e719`, frontend `8e0fb497`) y token por credenciales (`f8673c363`) sin despliegue registrado. **Falta:** verificar contra Siigo real el cliente con indicativo y el extranjero. **Enviar la factura por WhatsApp** (`POST …/siigo-invoice/{invoiceId}/send-whatsapp`): **por confirmar** el botón del detalle del pedido en el frontend; antes de usarlo en producción, la plantilla `Invoice` aprobada en Meta o en Zenvia (más `invoiceTemplateId` en cada conexión de Zenvia) y la regla de lifecycle de `invoices/` en R2 | Specs y planes `2026-11-18-integracion-siigo`, `2026-11-21-siigo-invoice-whatsapp`, `2026-11-26-siigo-ciudades-exterior`; README § Integración con Siigo |
| Servicios en cotizaciones y pedidos | En `main` (`bd7458c8`) con frontend (`31dd3ec1`). **Sin empezar:** fase 2 del spec, ReteICA separada por actividad (hoy una por municipio) | `docs/superpowers/specs/2026-11-18-servicios-en-cotizaciones-design.md` |
| Menos consultas por request | En `main` (`52ab991f`, `f562db4f`). **Pendientes:** `FindActiveMembershipIdAsync` (1 consulta por request); membresía por usuario en `CustomersAuthorNames`/`CopilotMemberNames` (sin puerto por lote); caché de sesión del comprador. Mientras `Valkey__Areas__Permissions` siga apagada, un cambio de permisos tarda ≤ 60 s en los otros pods | [plan fase 2](superpowers/plans/2026-11-17-consultas-por-request-fase-2.md), [README § Verificación › Consultas por request](../README.md) |
| Soporte/PQRSF (fases 1–4b, tiempo real, PIN, documentos legales, variables, prioridad, tareas internas) | En `main` y desplegado (`5904b975` … `fc063d20`, tareas `6d7f0bd66`). **Por confirmar:** qué fases cubre el frontend de Soporte (hay pantallas en `qep-frontend`, p. ej. `5919454a`, `0a666e28`), incluida la página `/calificar` con `Referrer-Policy: no-referrer` y el portal (`qep-frontend-support`). **Falta:** DNS `soporte` en `lulocrm.com` hacia Vercel; PDF de respuesta formal real contra `qcode-pdf` (decisión larga, con y sin logo, anónimo, 10 anexos, `#`, `[`, `$`); V-1..V-3 contra Meta; dashboard y alertas de la cola `support_survey` en `migracion-k8s`; regla de borrado en `support/` de R2; texto del abogado y categoría de Meta de `qep_soporte_formal` y `qep_soporte_encuesta`; revisar avisos de `HtmlSanitizer`/`AngleSharp`. Sin definir: avisos internos de vencimiento (P-6) | [spec](superpowers/specs/2026-11-14-support-tickets-pqrs-design.md), planes `superpowers/plans/2026-11-1[4-6]-support-*`, [README § Soporte](../README.md) |
| Réplicas múltiples y Valkey | En producción las áreas `Presence`, `RateLimiting` y `Sessions` (desde 2026-11-25); `Permissions` en `main` sin despliegue registrado. Rama sin mergear `feature/replicas-dos`. Histograma `qep.valkey.operation.gc_pause` (pausa de GC del proceso durante cada operación, para explicar las `late`) en `develop` sin push (rama `feature/valkey-gc-pause`, tarjeta `DiEiuy6b`); **falta** desplegarlo y leerlo en Prometheus con las consultas del README. **Antes de prender `Doorbells`:** decisiones del owner en README «Antes de prender `Doorbells`». **Tarea 8** (`replicas: 2`, PDB, `preStop`, `terminationGracePeriodSeconds: 45`) sólo cuando el frontend del hub sólo WebSocket + `skipNegotiation` (`e2d6155b`) esté desplegado y Valkey prendido con `Presence` y `RateLimiting`. `SendBudget` sin construir | [spec réplicas](superpowers/specs/2026-10-29-replicas-multiples-design.md), [spec Valkey](superpowers/specs/2026-11-13-valkey-estado-compartido-design.md), planes `superpowers/plans/2026-11-13-*` |
| Observabilidad y fluidez | En producción (`eeea44bd`). **Falta:** aplicar y publicar la tabla con todos los endpoints (`migracion-k8s`, rama `feature/qep-endpoints-table`, `a4c9539`) y medir en Grafana el efecto del arreglo de las vistas previas; la parte de errores de `QepHigh5xx` no se probó con 5xx reales | [spec](superpowers/specs/2026-10-30-observabilidad-fluidez-design.md), [plan](superpowers/plans/2026-10-30-observabilidad-fluidez.md) |
| Chatbots: reproducción de corridas | RC-B1 «Registro» en `main` (`906bd3af`). **Siguen** RC-B1b (antes, la regla de ciclo de vida de R2 sólo para `automations/http-responses/` a 3 días), RC-B2, RC-B3 y el frontend | [spec](superpowers/specs/2026-10-25-chatbot-reproduccion-de-corridas-design.md), [plan backend](superpowers/plans/2026-10-26-reproduccion-de-corridas-backend.md) |
| Automatizaciones: constructor de chatbots y flujo de Clasic | En `main` (backends `ff7f6956`, `a194e6ab`, plan 4 `94de87c0`; Clasic `159e864`). **Falta:** el runbook de Clasic del README (variable `CLASIC_BOT_API_KEY`, deploy de Clasic, conexión «API externa», importar `Fixtures/clasic.json` en el tenant Clasic, simular con `liveHttp` contra un cliente de prueba) y el corte del número. Después: lo que quede de los specs 2 y 3 (las claves de API ya existen, módulo `ApiAccess`) y la migración de lulo-chat (`docs/superpowers/specs/2026-10-21-migracion-lulo-chat-design.md`, 10 preguntas abiertas en §4), con el «arranca» del developer | [spec](superpowers/specs/2026-10-21-constructor-de-chatbots-design.md), [plan 4 Clasic](superpowers/plans/2026-10-22-constructor-de-chatbots-clasic-4.md) |
| Proveedores (módulo `Suppliers`) | En `main` (`95e0fbc9`). En `develop`, sin `main`: el tipo de documento se valida por país (422 `suppliers.supplier.document_type_not_allowed`, merge `646cdbba7`); falta el mapeo del front (tarjeta `6TLVucyl`). **Falta:** la fila «terceros como capability» en `qep-docs/docs/07-governance/open-decisions.md`, estado Diferida (spec §2, plan backend Task 9) | [spec](../../qep-frontend/docs/superpowers/specs/2026-10-23-proveedores-design.md) |
| Shopify: reemplazar la app «lulo crm» | Decisión del owner (2026-10-21): QEP reemplaza como backend a la app publicada «lulo crm» en el mismo dominio (`app.lulocrm.com`, `api.lulocrm.com`) cuando tenga la paridad con la v1, guías incluidas; QEP atiende como alias las rutas de webhooks de la v1. **Urgente aparte de QEP:** Lulo CRM v1 usa tokens que no expiran; si no se parchea antes del 2027-01-01, su integración con Shopify se cae ese día | Spec de onboarding §9.10 y §9.11 |
| Onboarding: «Primeros pasos» y bienvenida a invitados | **En pausa** (owner, 2026-10-21): spec incompleto, a retomar; ver su sección «Para retomar». Sin código. Módulo nuevo `Onboarding` y `/setup` en el frontend. Cierra OD-0106 si se aprueba | [spec](superpowers/specs/2026-10-21-onboarding-design.md) |
| Alertas de salud de la conexión Shopify | En cola; sin diseño. La campana de la que dependía ya está en `main` (`b7aaf8a73`) | memoria del proyecto |
| Fila de pedidos: IP del navegador, tienda, envío y modo de pago | En `develop` y en origin (merge `02a6e3197`, tarjeta Trello `2rzvUhDq`). `GET …/orders` suma `browserIp`, `browserIpOrderCount` (ventana de 30 días, calculado al leer en la misma página), `storeName` (prefijo de `ExternalKey` de Shopify), `externalShippingTitle` y `paymentMode` (`CashOnDelivery`/`Prepaid`, de `Order.PaymentMode` desde el merge `da0e9cb98`); migración aditiva `AddOrderBrowserIp` (columna + índice parcial). Privacidad (D-10): la IP no entra al Excel ni al espejo `shopify.orders`, se purga a los 180 días (`OrderBrowserIpPurgeWorker`, por `converted_at`) y el webhook `customers/redact` la borra de los pedidos que nombra, sólo en el tenant de la conexión (owner avisado: si la conexión se borró o la tienda se reenlazó a otro tenant, esos pedidos no se alcanzan; la purga de 180 días acota el riesgo). **Falta:** frontend (`qep-frontend`, rama `feature/orders-columnas-r9`), suite completa | [spec](superpowers/specs/2026-12-05-orders-list-browser-ip-store-shipping-payment-design.md) |

Orden acordado con el owner: variantes → productos desde Shopify → campanita → alertas. Los tres primeros ya están en
`main`; queda el de alertas.

## Specs

| Spec | Estado | Notas |
| --- | --- | --- |
| 2026-11-22 idioma español de España y Latinoamérica (i18n) | Construido en los dos repos (backend `c99b11af7`; frontend con `es-ES`, `1bd3b489`) | `es-419`/`es-ES` por tenant y por persona. **Por confirmar:** que el diccionario `es-ES` del frontend coincida con el glosario del backend |
| 2026-11-17 etiquetas en la importación de clientes | Backend construido (`b814abcf`) | Falta el frontend (traducciones) |
| 2026-11-17 marcar cotización como enviada por fuera de QEP | Construido en los dos repos (backend `a004b612`, frontend `1724db70`) | Pruebas sin correr |
| 2026-11-16 alerta de UVT al convertir cotización en pedido | Construido en los dos repos (backend `e6829716`) | Integración por clase sin correr; falta navegador |
| 2026-11-16 tarifa de retención en el Excel de pedidos | Construido (`6235110b`; ReteICA en porcentaje desde `e919b10e`) | Sólo backend; pruebas sin correr |
| 2026-11-16 catálogo de permisos con entidad y acción (matriz de `/roles`) | Construido en los dos repos (backend `185d447b`, frontend `06ead2f5`) | Falta la prueba manual |
| 2026-11-16 roles personalizados en la pantalla de miembros | Construido en los dos repos (backend `4a24eb6d`, frontend `98e9a441`) | Pruebas sin confirmar; falta la prueba manual |
| 2026-11-15 roles asignables según los módulos del tenant | Construido en los dos repos (backend `0e95a591`, frontend `e2deee0e`) | Falta la prueba manual |
| 2026-12-08 el catálogo de roles sólo ofrece permisos de las capacidades prendidas (`PermissionDefinition.OfferedWith`) | Construido en el backend (rama `feature/catalogo-roles-modulos`) | Falta la prueba manual; el frontend no cambia |
| 2026-11-15 foto en las líneas del pedido del comprador | Backend construido (`e3131d5d`) | `lines[].imageUrl` en `GET /buyer/orders/{id}` y al cancelar. Falta el storefront (spec propio) |
| 2026-11-15 enlace de pedidos de la tienda con la cuenta del comprador | Construido en los dos repos (backend `a4aa88c1`, frontend `c1fd7530`) | Pruebas de los dos repos sin correr; falta la prueba manual |
| 2026-11-14 Shopify: sincronizar ediciones del pedido | Construido en los dos repos (backend `11e3f26c`, frontend `e2e835be`) | Falta integración completa de Shopify y Quotations y V-11/V-12/V-13 |
| 2026-11-12 ReteICA por empresa | Construido en los dos repos (backend `d4e4c39e`) | Falta integración de seis proyectos (diferida por el owner) |
| 2026-10-29 agentes IA | Construido en los dos repos (backend `b73f6b4c`, `e51b5d06`, `6b94884b`) | Falta la integración de la rama y la prueba manual; copiloto apagado |
| 2026-11-17 reglas de empresa (cuenta opcional, IVA por empresa) | Construido en los dos repos (dentro de `ead8cc25`; frontend `98b8fb9c`) | Pruebas sin correr |
| 2026-11-17 productos desde Shopify | Construido (dentro de `ead8cc25`) | Pruebas sin correr; falta la prueba contra Shopify real |
| 2026-11-17 onboarding de la tienda de Shopify | Construido en los dos repos (`ead8cc25`; frontend `98b8fb9c`) | Pruebas sin correr |
| 2026-11-13 Shopify: líneas personalizadas | Construido en los dos repos (backend `d293a2b1`, frontend `8da175b8`) | Falta la prueba manual |
| 2026-11-12 Shopify: tokens que expiran | Construido (backend `b3b559b5`; texto §8 en el frontend, `41db11a2`) | Falta la prueba manual (§9), bloqueante antes del 2027-01-01 |
| 2026-11-10 impuestos por tipo y país | Construido en los dos repos (backend `8052ee2f`) | Enmienda del 2026-11-12: «pedido `Pending`» se lee «pedido editable» |
| 2026-11-10 estados del pedido | Construido en los tres repos (backend `0e85094d`) | Falta la prueba manual |
| 2026-11-09 pedidos del comprador | Construido en backend y storefront (backend `67bd435b`) | Seguimientos en «Defectos conocidos» |
| 2026-11-09 pedidos de la tienda directos | Construido en los tres repos (backend `1375946c`) | Seguimientos en «Defectos conocidos» |
| 2026-11-07 tienda pública: nombre de las líneas no disponibles en la cotización del carrito | Construido (`e24ecfb1`) | Campo aditivo `unavailable[].name` |
| 2026-11-05 tienda pública: `variantId` en el listado | Construido (`d9611601`) | Lo consume la grilla de `qep-storefront` |
| 2026-10-26 cuándo toma el bot la conversación | Aprobado 2026-11-03 (`27c8ae99`). Parte en horario construida (`0c50700a`); **cobertura fuera de horario pendiente**, sin plan ni código | Pausado por el owner. Siguiente paso: plan de implementación. Falta D-15 (slice aparte), D-5..D-11, D-14, D-16..D-16c, el CHECK y el frontend; el mapa de qué cambia está en §9 del spec. Cambiar `BotAttendance.HumanTookOver` arrastra «Iniciar» y «Continuar asistente» |
| 2026-10-29 cobros recurrentes (contratos de servicio) | Construido (backend `0165a99`, `cbaf506`; frontend `517bf22`, `893a795`) | El renombre compila y sus unitarias corrieron después (`c743770e5`: 202 en verde) |
| 2026-10-31 iniciar el bot desde el hilo | Construido (backend `5df69090`, frontend `1e0e0033`) | Falta la prueba manual. Decisión pendiente del owner: el aviso de 24 horas en conversaciones sin entrantes |
| 2026-10-29 WhatsApp: historial por coexistencia | Construido (backend `ab353bdb`, frontend `18627637`) | Decisiones del owner del 2026-10-30: aviso propio en el compositor, eco a número desconocido nace resuelto, el reporte de Mensajería excluye lo importado |
| 2026-10-07 módulo POS | Construido (módulo Pos) | El spec aún dice «borrador» |
| 2026-10-07 módulos por tenant | Construido (`TenantModuleKey`, `TenantModulesEndpoints`) | El spec aún dice «borrador» |
| 2026-10-07 WhatsApp por tenant | Construido (`CompleteWhatsAppSignup`, `MessagingConnectionDirectory`) | El spec aún dice «borrador» |
| 2026-10-08 consola de operador | Construido (`OperatorPermissions`, módulo Platform) | El spec no tiene línea de estado |
| 2026-10-08 integraciones | Construido (módulo Integrations) | |
| 2026-10-09 mensajería WhatsApp | Construido (módulo Messaging) | |
| 2026-10-10 mensajería: asignación y BSUID | Construido (merge `11e0ae57`) | La clave de conversación es el BSUID |
| 2026-10-11 contactos, plantillas y campañas | Construido (`CampaignEndpoints`, ficha de contacto) | |
| 2026-10-11 notas de voz del asesor | Construido (`OggOpusSniffer`, `ConcentusOpusTranscoder`) | |
| 2026-10-12 respuestas rápidas | Construido (`QuickReplyEndpoints`) | |
| 2026-10-13 embudo de ventas | Construido en los dos repos (módulo Pipeline; frontend `bdbb5963`) | La UI no usa todavía `DealDetailDto.orders`/`unlinkedCustomerOrders` ni `POST /deals/{id}/orders/{orderId}/link` |
| 2026-10-14 gestor de plantillas de WhatsApp | Construido (backend `fb1734ea`, frontend `30e7f3d`) | Pendientes del backend en [su plan](superpowers/plans/2026-10-15-gestor-de-plantillas-pendientes.md). Falta la prueba manual contra Meta real |
| 2026-10-14 mensajería Instagram | Construido en el backend | Sin verificar contra Meta real: V-4 y V-8 |
| 2026-10-14 mensajería: marcar no leída | Construido (`de85c573`) | |
| 2026-10-14 versión desplegada | Construido (`8d15b8d4`; `DeploymentInfo`, `VersionEndpoints`) | El spec aún dice «borrador» |
| 2026-10-15 integración Shopify (pedidos) | Construido en los dos repos | Falta prueba contra Shopify real |
| 2026-10-15 mensajería: motivo de resolución | Construido (`ResolutionReason`) | |
| 2026-10-15 pedidos sin cotización | Construido (backend `1dc604d1`, frontend `93c5336`) | 10 menores diferidos, entre ellos `UpdateParties` |
| 2026-10-16 mensajería: leída al responder | Construido (`79a58230`) | |
| 2026-10-17 flete | Construido (backend `07487ded`, frontend `5feba65`) | Pendientes del owner P1/P2 con valor por defecto en el spec |
| 2026-10-18 layout de documentos | Construido en los dos repos | El spec aún dice «borrador» |
| 2026-10-20 variantes de producto | Construido en los dos repos (frontend `22cde669`) | Decisiones del §11 del traspaso en «Decisiones del owner pendientes» |
| 2026-10-21 envío de cotizaciones por canal | Construido: planes 1 y 2 (Zenvia), plan 3 (`b2e8f509`, frontend `a2d28c17`) y pedido por canal (`3325745d`, frontend `c87fc63d`) | Spec en borrador para el owner. Falta la prueba manual con Meta real |
| 2026-10-21 Shopify: días de historial | Construido (2026-11-14) | Tope 30 días, desde `LinkedAt`; extiende D-S4. Falta la prueba manual |
| 2026-10-21 onboarding | Incompleto, en pausa; sin empezar | Metas por módulo; estado calculado en vivo, sin escribir en el GET; backfill cierra la guía de los tenants existentes |
| 2026-10-21 mensajería: asistente y horarios de atención (Automatizaciones, spec 1) | Construido (backend `62cb0aaf`, frontend `551c05d3`) | Falta la prueba manual contra el backend real |
| 2026-10-21 Automatizaciones: constructor de chatbots (spec 4) | Construido (backends `ff7f6956`, `a194e6ab`, plan 4 Clasic `94de87c0`; Clasic `159e864`; frontend `208e13f2`) | Pendiente en «Trabajo en curso» |
| 2026-10-21 migración de lulo-chat | Escrito, sin empezar | 10 preguntas abiertas en §4 |
| 2026-10-23 ventas POS en el reporte de pedidos | Construido en los dos repos (backend `206ed67f`, frontend `5b07d246`) | Falta la prueba manual |
| 2026-10-23 formato regional en PDF, correos y WhatsApp | Construido (`a7c559be`) | DP-1 lo cerró el envío del pedido por canal (`3325745d`). Si se revierte el despliegue y se vuelve a desplegar: `UPDATE quotations.quotation_pdfs SET number_format = NULL` antes |
| 2026-10-21 Automatizaciones: investigación y roadmap | Concepto; specs 2–3 y migración de lulo-chat sin escribir (el 4 está construido) | Orden: interactivos → claves de API y envío proactivo → constructor → migración. IA diferida |
| 2026-10-24 clientes duplicados | Construido en los dos repos (backend `f0b8dbe3`, frontend `68d3e6c1`) | Decisiones D-D1..D-D11 a ratificar |
| 2026-10-24 fusión de clientes | Construido en los dos repos (backend `ff8baabf`, frontend `bc0b4713`) | Decisiones D-F1..D-F15 a ratificar |
| 2026-10-23 proveedores (directorio) | Construido en los dos repos (backend `95e0fbc9`, frontend `f1cff1c3`) | Falta la prueba manual; «terceros» diferido (fila pendiente en `open-decisions.md` de `qep-docs`) |

Construido sin spec propio: enviar el pedido por WhatsApp (`POST /orders/{id}/send`; frontend `3e7e4c00`),
clasificación opcional del cliente, país del tenant, mensajería en tiempo real, filtros de la bandeja y filtro de ventas
del POS por número parcial y documento del cliente.

Los specs `2026-09-*` que el README cita se borraron en `8662d50c` («limpieza»); el historial de `git` los conserva.

## Pruebas manuales pendientes del owner

Todo lo de abajo ya está en `main`. Cada punto es una casilla: cuando el owner lo prueba, sale de la lista y queda en el
Registro.

**RRHH y nómina**

- [ ] **Cargo y lugar de trabajo** (`4a4d5eec6`, frontend `22f8e9fd`): editar y borrar registros de un contrato, también
  uno con PDF.
- [ ] **Recordatorio de cumpleaños** (`bc2502615`): cuando exista el frontend (tarjeta `4kvFw8GV`).
- [ ] **Vacaciones disfrutadas** (rama `feature/nomina-vacaciones`, frontend `57d183c7`): de punta a punta, y contrastar
  contra la exportación real de Siigo.
- [ ] **Exámenes médicos ocupacionales** (`cd927bc6c`, frontend `781be4ef`): en navegador.
- [ ] **Reajuste de precio de contratos** (`9e57559cc`): en navegador.
- [ ] **Eliminar un contrato de servicio** (`c743770e5`, frontend `abdcd566`): en navegador.

**Mayorista y compras**

- [ ] **Confirmar al enviar (proveedor externo)** (rama `feature/compras-confirmar-al-enviar`, frontend pendiente): `PUT /purchases/settings` con `autoConfirmOnSend`
  encendido, enviar una orden externa y comprobar que queda `Confirmed`; una vinculada sigue `Sent`. Roles personalizados necesitan `purchases.settings.manage` a mano.
- [ ] **Crear la cuenta sin código** (`34fbb20c5`, frontend `25e78cde`): invitar a un distribuidor con un correo propio,
  abrir el link del correo y crear la cuenta; no pide el código. Abrir el link de «Copiar» y comprobar que sí lo pide.
- [ ] **Datos del distribuidor y su empresa** (`eddcfadc8`, frontend `e93f966b`): invitar con ciudad y dirección,
  aceptar con tenant nuevo y revisar que la empresa exista en el tenant del distribuidor y el cliente, con teléfono, en
  el del mayorista.
- [ ] **Ocultar precios del mayorista** (`d8e2e7748`): en navegador.
- [ ] **Aviso por WhatsApp de la invitación** (`fcc939e1`, frontend `067a9fc4`): contra Meta real, con la plantilla
  `WholesaleInvitationNotice` aprobada en la conexión.
- [ ] **PDF de la orden de compra** (`e352beac`): generar uno real contra `qcode-pdf` (`purchase-order.typ` nunca se
  renderizó).

**Pedidos, cotizaciones, tienda e impuestos**

- [ ] **Regalo al crear y editar un pedido** (`230d8f6af`, frontend `6012dd74`): crear un pedido con un producto pagado y
  el mismo como regalo, editarlo cambiando la cantidad del regalo y quitándolo, y abrir el detalle (sólo insignia, sin
  «Agregar regalo»); un pedido mayorista no ofrece regalos.
- [ ] **Cotizaciones ocultables** (`376430dcf`, frontend `0b4a65c1`): apagar `quotations` y ver que Pedidos,
  transportadoras, contenido del PDF y canal de WhatsApp siguen abriendo.
- [ ] **Enlace de pedidos de la tienda con la cuenta del comprador** (backend `a4aa88c1`, frontend `c1fd7530`): con
  `PED-2026-0005` de la base local, iniciar sesión en la tienda con la cuenta del correo del pedido y verlo en «Mis
  pedidos»; comprar sin sesión con ese correo y ver que el pedido nuevo queda en la cuenta; en la consola, «Cambiar
  cuenta», «Quitar cuenta» y la entrada «Cuenta de la tienda» del historial.
- [ ] **Estados del pedido en cuatro ejes** (`0e85094d`, con frontend y storefront): marcar y desmarcar pagado,
  preparar y desmarcar, archivar y desarchivar, facturado; un comprobante deja el pago en «Pendiente de verificar»;
  filtros del listado; ajustes en `/orders-settings`; el comprador ve los ejes en la tienda.
- [ ] **Costo de producto y reporte de margen** (`e5212c5b`): cargar costo por variante con `admin`; sin
  `catalog.product_cost.read` no se ve; vender en el POS y marcar un pedido pagado; `/reports/margin` por moneda, con las
  líneas sin costo aparte.
- [ ] **Impuestos por tipo y país** (`8052ee2f`): crear tasas IVA, Retefuente y ReteICA con país; cargar la UVT del año
  en la consola de operador; cliente con retenciones; enviar una cotización sin empresa facturadora responde 422
  `quotation.billing.account_required`; un pedido editable cambia retenciones y empresa.
- [ ] **ReteICA por empresa y municipio** (`d4e4c39e`, `4ca73b63`): resolución por municipio de la operación, re-resolver
  al cambiar empresa, municipio o cliente, editar el porcentaje, «Sin retención», porcentaje en el PDF.
- [ ] **Retenciones por UVT** (`5447ba56`, con frontend): motivo y umbral de una tasa bajo la base mínima; aviso
  «desactualizada»; refresco al guardar un documento editable; un pedido facturado conserva la suya.
- [ ] **Fecha del pedido editable** (`e2e68e0f`, frontend `215fc37a`): en navegador.
- [ ] **Cuenta para el pago en el PDF** (`0a3a0218`, frontend `78d12926`): en navegador.
- [ ] **Tienda en modo catálogo** (`7d47fe06`, con storefront): apagar «Mostrar precios» en `/settings/store`; la tienda
  deja de mostrarlos (hasta ~6 min por la caché) y el pedido se valoriza igual.
- [ ] **Detalle y cancelación del pedido del comprador** (`ae8913cd`, `dd6ca631`, storefront): ver totales, facturación,
  envío y nota; cancelar uno sin comprobante.
- [ ] **Pedidos de la tienda directos** (`1375946c`): en navegador; el e2e del storefront no se corrió (necesita
  internet).
- [ ] **404 cacheable de la tienda** (`d363d026`): `curl.exe -i` a un host de tienda inexistente responde 404 con
  `Cache-Control: public, max-age=60`.
- [ ] **Borrar productos** (`a3e81ec1`): en navegador.
- [ ] **Empresas: país y tipo de documento** (`5534c81d`): empresa ES con NIF y Madrid, volver a CO, «Madrid, España» en
  la lista, «NIF …» en una cotización.
- [ ] **Categorías de producto y acceso rápido del POS** (`aaf63ca5`, `bd2637b13`): crear, renombrar, mover y borrar
  categorías; chips de acceso rápido en la caja.
- [ ] **Ventas POS en el reporte de pedidos** (`206ed67f`, frontend `5b07d246`): filtro «Origen», tarjeta «Pedidos por
  origen», «Consumidor final».
- [ ] **Escáner del POS con códigos de barras reales** (variantes).
- [ ] **Envío de cotización y pedido por canal** (`b2e8f509`, `3325745d`), con Meta real: sin canales, uno, varios,
  conectar en Integraciones y volver; crear `qep_pedido`, aprobarla y enviar un pedido con dos canales.

**Mensajería, clientes y chatbots**

- [ ] **Tarjetas de contacto compartidas** (`453bb3f9`): recibir por WhatsApp un contacto con varios teléfonos y correo;
  la burbuja muestra nombre, organización, teléfonos y correos.
- [ ] **Escribirle o agregar como cliente a un contacto compartido** (`bb408f7b`): un teléfono que ya es de un cliente
  muestra ese cliente; uno desconocido ofrece «Agregar como cliente»; «Escribirle» abre la conversación.
- [ ] **Búsqueda y filtro por teléfono en `/customers`** (`04764f39`, `381dcde1`): buscar por parte del teléfono, usar
  el filtro y exportar el Excel con el filtro puesto.
- [ ] **Contactos de empresa** (`014c2872`): vincular una persona a un cliente empresa; filtro de contactos; contactos en
  la ficha; Excel con la columna «Empresa»; cotización a un contacto; triage sobre una empresa con negocio abierto
  (422 `pipeline.triage.not_pending`).
- [ ] **Borrar clientes en lote** (`f34664ac`): uno con cotización queda en `blocked` y otro sólo con conversación se
  borra; el contacto borrado que vuelve a escribir se crea de nuevo. También el `curl.exe` del endpoint.
- [ ] **Clientes duplicados y fusión** (`f0b8dbe3`, `ff8baabf`): dueño del documento, «Anomalías», «Cambiar cliente…»
  en el hilo, fusionar desde la ficha y desde «Anomalías».
- [ ] **El bot suelta la conversación** (`d42e30e3`, sin frontend): tomar una conversación con una corrida del bot
  esperando y comprobar que la corrida termina `Interrupted`; borrar el chatbot responde 409
  `automations.chatbot.has_live_runs` sólo mientras atiende.
- [ ] **API externa: encabezado multimedia** (`a8681589`, contra Meta real): plantillas con encabezado de imagen, video y
  documento; uno que no coincide responde 422 `messaging.template.header_mismatch`; el hilo muestra el encabezado.
- [ ] **Indicador de escritura del asesor** (`2b5d66ac`, contra Meta real): incluida la duración de `typing_on` en
  Instagram.
- [ ] **Historial por coexistencia** (`ab353bdb`): V-1..V-6 contra Meta real.
- [ ] **Instagram:** V-4 y V-8 contra Meta real.
- [ ] **Gestor de plantillas** (`fb1734ea`) y **plantillas editables**: contra Meta real, incluida la ventana de edición.
- [ ] **Asistente y horarios de atención** (`62cb0aaf`), **«Continuar donde iba»** y **«Resueltas por chatbot»**:
  pausar el bot con una corrida esperando y usar «Continuar donde iba»; ver la tarjeta de resueltas en navegador.
- [ ] **Constructor de chatbots** (`a194e6ab`, frontend `208e13f2`): autoguardado, 412 con dos pestañas, publicar,
  simular, y la bandeja con un chatbot corriendo contra el backend real.
- [ ] **Mover una conexión entre chatbots** (`353e09bb`, frontend `0b27b1c6`): mover un número entre dos chatbots
  publicados, publicar un borrador sobre un número ocupado, las conversaciones en curso terminan con el chatbot anterior
  y el que pierde su último número muestra «Sin conexión».
- [ ] **Historial de versiones del chatbot** (`b850d1b7`, frontend `1bb2177d`): restaurar una versión como borrador.
- [ ] **Mensaje con multimedia en chatbots** (`05e2ee3fb`): verificar el frontend.
- [ ] **El bot responde a stickers y reacciones** (`35513faf1`, `e119f5acf`, contra Meta real): un sticker arranca el flujo en una
  conexión con chatbot «conversación nueva»; una reacción con el bot esperando respuesta le llega (respuesta inválida, reenvía el
  bloque); una reacción a la despedida de una resuelta, quitar la reacción o un ❤️ en Instagram no despiertan al bot.
- [ ] **Bloque «Política de datos»** (`bdd8cbb4`, frontend `3dcf0269`).
- [ ] **Importar y exportar agentes IA**: exportar un agente con traspaso a un miembro y borrador de cotización,
  importarlo en otro tenant y ver que el editor pide elegirlos.
- [ ] **Reporte de uso de la plataforma** (`775de70c`): con sesión de QCode, y medir la consulta con datos reales.
- [ ] **Textos automáticos de Soporte fuera de los reportes de mensajería** (`b4c082b37`, `53485d785`): medir el `UPDATE` de la
  migración `MarkAutomaticSupportTexts` contra una copia de producción antes de desplegar (recorre `messaging.messages`); los
  textos que mande un pod viejo tras la migración quedan sin marca (R-2). Avisar a quien mira el reporte: los números bajan.

**Soporte, campana y avisos**

- [ ] **Tareas internas** (`6d7f0bd66`): Andrés crea una tarea para Manuel; Manuel (sólo `support.task.use`) la ve en
  «Tareas», la resuelve y no ve ni un ticket de cliente.
- [ ] **Avisos de asignación** (`1f91890ad`): asignar una tarea y un ticket a un compañero con QEP abierto ⇒ campana, sin
  WhatsApp; que cierre QEP sin leer ⇒ WhatsApp o correo a los 30 min.
- [ ] **Campana y alertas en vivo** (`b7aaf8a73`): en Chrome con dos pestañas, una en segundo plano y otra enfocada;
  un mensaje entrante suena una sola vez y la notificación del navegador lleva al hilo.
- [ ] **Soporte/PQRSF fases 1 y 2** (`5904b975`, `5db3fd16`, `4e5d4606`): radicado `SOP-…`; vencimiento lunes a
  viernes sin festivos de Colombia; editar un ticket Resuelto responde 422 `support.ticket.not_editable`; ticket desde
  una conversación, fijar mensajes y «Seguir el hilo»; responder por WhatsApp con la ventana abierta, con
  `qep_soporte_respuesta` con la ventana cerrada y por correo.

**Shopify** (tienda de desarrollo real)

- [ ] **Tokens offline que expiran** (`b3b559b5`, bloqueante antes del 2027-01-01): §9 del spec
  `2026-11-12-shopify-tokens-que-expiran`; instalar, ver el refresco del worker y forzar `token_expired` con su texto en
  el frontend.
- [ ] **Fuente del documento del comprador** (`1f0c7a4b`, frontend `7d976a1c`): los selects listan las opciones; un
  pedido nuevo toma el documento de la elegida.
- [ ] **Líneas personalizadas** (`d293a2b1`): un pedido con una línea sin producto queda en espera con su título;
  «Asociar a un producto» lo reintenta; la sección de la tienda lista y borra la asociación.
- [ ] **Días de historial en «Sincronizar ahora»** (`f87c8d12`): poner N días, sincronizar y ver pedidos anteriores al
  enlace.
- [ ] **Sincronizar ediciones en dos sentidos** (`11e3f26c`, `6948130b`, frontend `e2e835be`): `Automatic` y `Manual`
  («Cambios por revisar»), conflicto con una corrección del asesor, corrección que llega a Shopify, envío retenido con la
  conexión inactiva, ciudad de otro departamento (422). V-11, V-12 (teléfono E.164 como eco, `note: null` borra la nota)
  y V-13.
- [ ] **Reglas de empresa, productos y onboarding** (`ead8cc25`): tienda con variantes sin SKU y `taxesIncluded=false`.
- [ ] **Entrega editable en pedidos de Shopify** (`d65658756`): que el eco de una dirección de España vuelva como se
  envió, si `orderUpdate` borra el código postal cuando no se envía, y los códigos de provincia de España contra la API.

**Sin pantallas todavía** (por API, con Scalar o `curl.exe`)

- [ ] **Agentes IA** (`2ff69228`, `b73f6b4c`): conexión `anthropic` y `openai` con su probador, `GET …/ai/models` y
  `…/ai/settings`, crear, publicar, pausar y reanudar un agente; que conteste en un canal; un chatbot con el bloque
  «Agente IA» le delega la conversación y la recupera; borrar una conexión que atiende un chatbot o un agente responde
  409 `integrations.connection.in_use_by_bot` (**por confirmar** que el frontend lo maneja).

## Pruebas automáticas sin correr

Trabajos que llegaron a `main` sin que corrieran sus pruebas (casi siempre por orden del owner). No hay reporte completo
posterior al del 2026-11-25 (`TestResults\report.md` del checkout principal, fuera de git). Corren uno a la vez.

- **Cotizaciones de proyecto** (`8603d6e9a`): integración completa de Quotations y Tenancy (`test-feature.ps1` quedó en
  verde sobre `67946f756`, antes del addendum).
- **Anulación de facturas de Siigo** (`70363e0d5`): `SiigoInvoiceBatchApiTests`, `SiigoInvoiceApiTests`,
  `SiigoInvoiceAnnulmentApiTests` completa y las de la última corrección de tandas.
- **Roles por tenant** (`5fdf11863`): `TenantRoleSeedingTests`, `TenantRoleSeedStoreTests`, `MembershipRoleUsageTests`,
  `RoleApiTests`, `MembershipApiTests`, `ArchitectureTests` y las integraciones de ServiceContracts, Support, Loans,
  Audit, Notifications, Wholesale, Ai y Hr.
- **Teléfono con indicativo** (`da98b8e20`): ninguna prueba ni `test-feature.ps1`.
- **Perfiles de facturación y entrega editable** (`d65658756`): unitarias de la rama y `.\scripts\test-feature.ps1 -Base 96463c08e`.
- **Reajuste de precio de contratos** (`9e57559cc`) y su seguimiento (`fe01048d7`): `.\scripts\test-feature.ps1 -Base 3906398e6`
  e integraciones de ServiceContracts, `InAppBillingTests`, `BillingEmailTemplatesTests` y `ArchitectureTests`.
- **RRHH: cargo y lugar** (`4a4d5eec6`): suite completa (aviso «Cambio transversal»). **Cumpleaños** (`bc2502615`): todas.
- **Número de documento numérico** (`cd5cbcabc`, `931c795d0`): suite completa (aviso «Cambio transversal»; 9 módulos
  sin integración en el nivel rápido). `test-feature.ps1` quedó en verde sobre `11a128f34`; las correcciones sólo
  corrieron unitarias de Customers y Quotations.
- **Código postal en la entrega** (`1dfaaf3c4`): integración, `test-feature.ps1` y revisión de código.
- **Regalo en el pedido** (`230d8f6af`): integración completa de Quotations (se colgó en
  `WhatsAppChannelApiTests.ChannelsForOrdersAreFilteredByDocumentAndReadableWithOrderManage`) y `ArchitectureTests`.
- **Avisos de asignación de Soporte** (`1f91890ad`): `SupportAssigneeEventsApiTests` (nunca corrió),
  `SupportTaskNoticeSettingsApiTests`, `SupportTaskNoticeReaderTests`, `TaskNoticeEscalationTests`,
  `InAppSupportTaskTests`, `InAppNotificationEndpointsTests`, `MembershipPhoneApiTests`, `HrMemberPhonesTests`,
  `TaskNoticeTemplateProvisioningApiTests`, `ValkeyAppMemberPresenceTests` y `ArchitectureTests`.
- **Tareas internas** (`6d7f0bd66`): `SupportLayerTests`, `SupportEndpointPoliciesTests`, `SupportTaskAccessApiTests`,
  `SupportInternalTasksBackfillTests`, integración completa de Soporte (sobre todo `AnInternalTaskIsNeverHealedNorAlerted`),
  Notifications y Tenancy.
- **Campana** (`b7aaf8a73`): el resto de `Messaging.IntegrationTests`; primeros candidatos a fallar: `InAppExportsTests`,
  `InAppNotificationEndpointsTests`, `InAppWholesaleTests`, `ConversationAssignedOutboxTests`,
  `SupportUnassignedAlertSettingsApiTests`, `UnassignedAlertWorkerTests`, `InAppRetentionTests`, `OverdueDigestEventTests`.
- **Agenda de citas** (2026-11-22): todas las de Scheduling, `ArchitectureTests`, Mensajería, Clientes (fusión y
  borrado), Pipeline (fusión), `Bootstrapper.UnitTests`, Tenancy y Authorization.
- **Agentes IA** (`b73f6b4c`): `CopilotThreadsHandlersTests`, `CopilotRetentionSweeperTests`, `CopilotAnswerTextTests`,
  `CopilotSettingsHandlersTests`, `ConnectionSlotsLockTests`, `BotDelegationAdaptersTests`; integración de Ai,
  Automations y Messaging, y filtrada `CustomerMergeAcrossModulesApiTests`, `CustomerDeletionAcrossModulesTests`,
  `StoreSettingsApiTests`, `SeedStartupTests`, `TenantModulesApiTests`, `OperatorConsoleApiTests`.
- **Shopify: reglas de empresa, productos y onboarding** (`ead8cc25`): Companies, Quotations, Store, Shopify, Pos,
  Catalog, Storage, Integrations, Bootstrapper y `ArchitectureTests`.
- **Shopify: sincronizar ediciones** (`11e3f26c`): integración completa de Shopify y Quotations.
- **ReteICA por empresa** (`d4e4c39e`): integración de Companies, Store, Shopify, Reporting, Pos y Quotations.
- **Marcar cotización como enviada** (`a004b612`): `MarkQuotationSentHandlerTests` y `QuotationMarkSentApiTests` (con
  `$env:Seed__Enabled = "false"`).
- **Monitoreo de webhooks** (2026-11-16): las pruebas nuevas (lista en el Registro).
- **Mayorista** fase 2 (`f61772db`, `76c473e0`), fase 3 (`50e8ca9a`; la ruta del savepoint por producto nunca corrió
  contra Postgres, está en `~Linked`), categorías (`485587383`), listas que ocultan (`9df675975`) y compras fase 1
  (`e352beac`): integración completa de Wholesale, Purchases, Suppliers, Tenancy, Identity, Notifications y Catalog.
- **Plantilla con imagen en el encabezado** (`785a42fc`, `3a0df4d2`): `TemplateHeaderImageApiTests`,
  `TemplateManagement*ApiTests`, `SendTemplateApiTests`, `CampaignDispatchTests`, `ExternalSendApiTests`,
  `MessageTemplatePersistenceTests`, `TemplateHeaderImageReleaseTests`, `SystemOwnedFilesApiTests`,
  `TemplateHeaderImageSweepTests`.
- **Abrir la conversación de un cliente** (`40b5d800`): las 7 de `OpenCustomerConversationApiTests` (sin RED),
  `ArchitectureTests`, integración de Messaging y la revisión fuerte de la rama.
- **Soporte** fases 2 a 4b, PIN, documentos legales y variables: ninguna corrida (filtros en cada plan; primero
  `CompositionRootTests` y el trío de CORS de `SupportPublicSurfaceApiTests`).
- **Réplicas y Valkey** (`a81b5747`): desde el Bloque B de optimizaciones, ninguna (lista priorizada en el README).
- **Chatbots: multimedia** (`05e2ee3fb`): integración completa de Storage, Automations y Messaging.
- **Sinónimos de ciudades** (`32ec08b5`, `e2a8f9a7`): las escritas desde SC-10.
- **Categorías: administración y acceso rápido del POS** (`bd2637b13`): unitarias, arquitectura e integración de Catalog,
  POS y Bootstrapper.
- **RRHH fase 1** (`bef130da7`): integración de Storage, Tenancy y Geography.
- **Retenciones por UVT** (`5447ba56`): integración completa de Quotations.
- **Catálogo** (`76fecea8`, `6fb4baf4`): integración completa de Catalog.
- **Clases de integración de contactos de empresa** (`014c2872`): Customers, POS, Reporting, Quotations, Messaging
  (campañas) y Automations.
- **Fallas sin comparar contra `develop`:** `ForwardedHeadersApiTests` (4, Tenancy; también en el reporte del
  2026-11-25) y las dos de `ArchitectureTests` (`ConfigurationExampleTests`, `MultiReplicaInventoryTests`).

## Al desplegar lo que está en `main` sin despliegue registrado

Pasos y orden para lo que entró a `main` después de `6f56c7265`. Ese código ya está en producción (`17b100f12`); **por
confirmar** si cada paso se hizo.

- **Cotizaciones de proyecto (`8603d6e9a`):** backend primero; prender `projects` en la consola del operador sólo cuando
  no quede un pod viejo (`TenantModuleKey.Parse` lanza con una clave que no conoce); el frontend después.
- **Anulación de facturas de Siigo (`70363e0d5`):** migración aditiva `AddSiigoInvoiceAnnulled`; el botón del frontend
  sale **después** de terminar el rollout (un pod viejo que lea una fila `Annulled` responde 500), y devolver el backend
  con filas `Annulled` deja esas pantallas en 500. **Sin verificar contra Siigo real:** qué responde la consulta de una
  factura anulada o borrada (`InvoiceNotFoundCodes` vacía: borrar en Siigo todavía no libera el pedido).
- **Roles por tenant (`5fdf11863`):** migración aditiva `AddRoleSeeds` (Authorization); **si la siembra falla al
  arrancar, el arranque falla**; un tenant registrado en un pod viejo después de la siembra queda sin los cinco roles
  hasta el siguiente arranque (aceptado en el spec).
- **Teléfono con indicativo (`da98b8e20`, frontend `494cbeed4`):** backend primero, con la migración aditiva
  `20261125232432_AddOrdersExportLayoutPhoneDialCode`. **Antes de publicar el frontend**, revisar en `qep-storefront`
  cómo pinta el WhatsApp de la tienda, que ahora se guarda con indicativo.
- **Entrega editable con Shopify (`d65658756`, frontend `b6d3b55f`):** el backend con `d65658756` sale antes o junto con
  el editor de entrega del frontend: sin él, un cambio de entrega en un pedido de Shopify no se valida ni se manda a
  Shopify, y una dirección de fuera de Colombia rompe la sincronización. Migración aditiva
  `20261125183720_AddCityCorrectionPostalCode`; durante el rollout un pod anterior no puede leer una proyección con
  dirección extranjera.
- **Siigo, flete en las tandas (`6d0e93c63`, `555832473`):** el frontend (`e666c6cb`) sale antes o junto con el
  backend; sin los mensajes de `siigo.invoice.freight_pending`, `freight_not_created` y `freight_unconfirmed` la fila
  muestra un error genérico y alguien podría crear la factura otra vez en Siigo. Sin migraciones.
- **Pedidos sin factura de Siigo (seguimiento en producción):** el arreglo del `due_date` de los pagos (`f2734f280`) está
  sin desplegar; los rechazados por redondeo están por reintentar; la causa de `documents_service` sigue sin conocerse.
- **WMS** (`c7e03f03f` … `a5f7ce066`): migraciones aditivas `AddTaskBoardIndexes` y `AddTaskEventRecordedAt` (relleno de
  `recorded_at`).
- **RRHH: cumpleaños** (`bc2502615`): backend primero.
- **Número de documento numérico** (`cd5cbcabc`, `931c795d0`): sin migraciones. Desde el despliegue, un NIT/CC/CE guardado
  con letras impide volver a guardar ese registro (pedido, cotización, cliente, invitación de distribuidor) hasta corregirlo.
  Conviene contar antes en producción cuántos hay (sólo el conteo).
- **Valkey `Permissions`:** en `main` sin desplegar; se prende un área por despliegue (Registro 2026-11-22 a 2026-11-26).

## Después de desplegar

### Pasos en producción sin confirmar

Pasos que vienen después de un despliegue ya registrado; git no dice si se hicieron.

- **Por confirmar:** cargar la UVT de Colombia del año en curso (operador), tras impuestos por tipo (Registro
  2026-11-16).
- **Por confirmar:** invalidar los PDF guardados tras el contenido configurable del PDF
  (`UPDATE quotations.quotation_pdfs SET content_fingerprint = NULL WHERE generated_at < '<fin del rollout>'`) y
  comprobar que `origen-botanico` conserva sus textos (Registro 2026-11-16).
- **Por confirmar:** pasar las tiendas de Shopify que tenían `company` a `shipping_address.company` y reintentar los
  pedidos que quedaron incompletos (ver [su sección](#shopify-fuente-del-documento-del-comprador)).
- **Por confirmar:** correr una vez `POST …/operator/cities/backfill` (sinónimos de ciudades).
- **Por confirmar:** el `PUT` manual del README que elige el canal de WhatsApp del tenant de Zenvia (envío por canal,
  plan 3), y la conexión de Zenvia de Origen Botánico (README § Plantilla de WhatsApp › En producción); después, borrar
  `QUOTATIONS_WHATSAPP_*` de `Backend-prod` y comprobar que el Secret vivo ya no las tenga.
- **Por confirmar:** `DATABASE_LISTENER_CONNECTION_STRING` en `Backend-prod` (canal en vivo de Mensajería; la misma
  cadena de `DATABASE_CONNECTION_STRING` con destino `pg-platform-rw.database.svc.cluster.local:5432`;
  `k8s/prod-secret.yaml` ya la mapea a `ConnectionStrings__QepDatabaseListener`). Después: el log de arranque debe decir
  `using connection string key QepDatabaseListener` y los WebSocket del ingress deben dejar de ser sólo saludo y pings.
- **Por confirmar:** `SHOPIFY_APP_CLIENT_ID` / `SHOPIFY_APP_CLIENT_SECRET` en el grupo `Backend-prod`.
- **Antes de llevar a `main` el push FCM** (tarjeta `1CNrhUgf`): cargar en `Backend-prod` `NOTIFICATIONS_PUSH_FCM_PROJECT_ID` y
  `NOTIFICATIONS_PUSH_FCM_SERVICE_ACCOUNT_JSON` (secreta, JSON minificado en una línea). Con `Push:Provider` fijo en `fcm`,
  si falta una el pod no arranca. Ver README.
- **Por confirmar:** monitoreo de webhooks: aplicar `feat/qep-webhook-alerts` de `migracion-k8s`, crear un silencio de
  7 días para `QepWebhookDiscarding` y confirmar en Explore `qep_webhook_last_received_seconds` y
  `qep_webhook_discarded_total`.
- **Por confirmar:** crear y aprobar en Meta la plantilla `qep_tarea_asignada` en la conexión elegida en
  `/settings/support` (avisos de asignación; sin conexión sólo hay campana y correo).
- **Por confirmar:** si un pod viejo radicó tickets durante el rollout de tareas internas, reejecutar una vez el
  `UPDATE` de relleno de `created_by_member_id`.
- **Por confirmar:** mirar en producción si hay eventos `Resolved` del bot sin `chatbotId` (contarían como de asesor en
  «Resueltas por chatbot»).
- **Por confirmar:** historial por coexistencia: conexiones de Clasic y Transportes CI creadas, URL del webhook de la app
  de Meta a QEP, los tres campos suscritos, y sólo entonces conectar el número de QCode.

### Migraciones de contrato pendientes

Columnas que el código ya no usa y que se dejaron en la base a propósito (expand/contract) para que el binario viejo
siguiera funcionando durante el despliegue. Se quitan en una **release posterior**, en rama aparte, cuando ya no quede
ningún pod ni frontend viejo en producción. Nunca en la misma release que las dejó sin uso.

- [ ] **`wholesale.price_lists` → `DROP TABLE IF EXISTS`** (spec `2026-11-22-listas-de-precios-por-canal-design.md` D-8;
  registrada 2026-11-24). La migración `MovePriceListsToCatalog` sólo quitó la FK y el índice de
  `distributors.price_list_id`; la tabla quedó sin uso porque los pods viejos del rollout aún la leen. Sus filas no se
  copiaron a `catalog.price_lists`, por decisión del owner: se pierden con el drop.
- [ ] **Retención fija → retenciones por tipo** (spec `2026-11-10-impuestos-por-tipo-design.md` §11.5; registrada
  2026-11-16). `MigrateRetentionToWithholdings` sólo copió, no borró. Siguen como propiedades sombra con `DEFAULT`:
  - `customers.customers.with_retention` (`CustomersDbContext.cs:214`)
  - `quotations.quotations.customer_with_retention` y `.party_with_retention` (`QuotationsDbContext.cs:189-195`)
  - `quotations.orders.customer_with_retention` y `.party_with_retention` (`QuotationsDbContext.cs:686-690`)

  **Antes:** que el backend y el frontend de impuestos por tipo estén en producción (backend desplegado el 2026-11-16).
  **Al hacerla:** quitar las propiedades sombra, generar la migración con `DropColumn`, quitar las columnas de los
  `INSERT` crudos de `ExportLoadSeeder.cs` y retirar los campos derivados de la API (`withRetention`,
  `billingWithRetention`, `client.withRetention`) **junto con el frontend que los deje de leer**. `retention_amount`
  **no** entra: sigue en el modelo como la suma de las retenciones.
- [ ] **Estados del pedido: históricos de `OrderStatusAxes`** (decisión del owner pendiente). Quedaron en
  `quotations.orders`, sin uso: `approved_at`, `approved_by`, `legacy_status`, `legacy_payment_status`. El owner pidió
  conservarlos (2026-11-11, «sin pérdida»), y el `Down` de `OrderStatusAxes` los usa para revertir. Quitarlos va sólo si
  el owner lo decide, con respaldo de la base antes.

## Decisiones del owner pendientes

- Descuento sin IVA por línea (2026-11-23): (1) las cotizaciones y pedidos ya guardados conservan el descuento con IVA;
  editar una línea de uno viejo deja el encabezado sumando valores con y sin IVA: decidir si se migra el dato; (2) la
  columna de descuento del Excel del ERP (`OrdersExportProcessor`) ahora sale sin IVA: confirmar que la importación lo
  admite; (3) el «Total utilidad» del PDF (`quotation.typ`) baja ~19 % junto a columnas con IVA: rotularlo «(sin IVA)» o
  no; (4) el carrito del storefront muestra un «Descuento» sin IVA junto a precios con IVA: decidir si sigue al POS.
- Parámetros legales (consola del operador): borrar una `(clave, fecha)` que no existe responde 404 `key_unknown`;
  con el área de Valkey apagada y más de una réplica, los otros pods pueden servir el valor viejo hasta 60 s
  (`MemoryLegalParameterCache` es `PerPodByDesign`); una liquidación simultánea a la edición no queda bloqueada por la
  guarda de uso, y dos altas simultáneas de la misma fila dan 500 en vez de 409.
- Campana de notificaciones (abiertas del spec): retención (90 días propuesta), estados que cuentan como «sin asignar»
  (`New`, `Open`, `WaitingInternal`), preferencias por tipo de aviso y cuándo quitar `notify` del `MessagingHub`.
- Avisos de asignación de Soporte: quien tiene `advisorship.manage` ve el teléfono de RR. HH. del miembro sin permiso
  `hr.*`.
- Agentes IA: presupuesto del eval con modelos reales, quién ve la actividad del agente (P-10/F-1), texto «Iniciar
  asistente» (F-7), bloque en Instagram (OB-2) y avisar o no que contesta una IA.
- Mayorista, catálogo por categoría: una categoría ajena, borrada o no permitida responde 422
  `wholesale.category.not_visible`; la alternativa era una página vacía.
- Estados del pedido: si el listado conserva «Todos menos archivados» o pasa a botones.
- Contactos de empresa: las decisiones marcadas `PENDING OWNER` en el spec `2026-11-10-contactos-de-empresa-backend-design.md`.
- Clientes duplicados y fusión: ratificar D-D1..D-D11 y D-F1..D-F15.
- Iniciar el bot desde el hilo: el aviso de 24 horas en conversaciones sin entrantes.
- Envío por canal: la revisión del spec, que sigue en borrador; DP-3 (ejemplo `total` de la plantilla de pedido).
- Soporte/PQRSF: que el abogado confirme lo decidido el 2026-11-15 sobre petición incompleta (Ley 1755, art. 17),
  reclamación directa (15 días hábiles, Ley 1480) y retención (10 años desde el cierre y luego anonimizar); siguen
  abiertos los puntos 5–9 y 11 del §13 del spec.
- Detalle del pedido del comprador: confirmar las interpretaciones tomadas: las líneas sin IVA bajo el excedente de IVA,
  sin fila de descuento, y `billing` oculto cuando `billedTo=Customer`.
- Gestor de plantillas: qué errores de Meta pausan la conexión.
- Flete: P1 (retención sin el envío) y P2 (giro del recaudo), con valor por defecto en el spec.
- Variantes: las del §11 del [traspaso](superpowers/plans/2026-10-20-variantes-handoff.md) (columna «Variante» en la
  variante por defecto, código de barras de una variante inactiva, borrado con `CASCADE` del historial, carrera de
  borrado, búsqueda por código de barras, `deletedVariantIds`).
- Onboarding (§6 del [spec](superpowers/specs/2026-10-21-onboarding-design.md)): D-1 sembrar IVA 19 %, 5 % y Exento al
  registrar un tenant de CO; D-2 landing en `/setup` mientras falte la meta principal; D-4 número de WhatsApp de
  soporte; D-5 en qué lugar de la cola entra.
- Onboarding de Shopify (§9.8 del mismo spec): **S-8**, app embebida o no.
- Shopify, documento del comprador: migrar el dato de las tiendas con `company` o avisarles; si el select de «Otro…»
  aplica también al tipo de documento; si se importa `billing_address`.
- Tipo de documento por país: qué hacer con una parte de facturación en ES con persona jurídica (la regla de NIT choca
  con la tabla de ES).
- Cuentas de comprador: los datos legales de la política de datos, el plazo de conservación del consentimiento
  (`buyers.consents` hoy no se purga nunca), y la dirección y el nombre del remitente de los correos del comprador (hoy
  sale sólo `Notifications:Infobip:SenderEmail`, sin nombre visible). `BuyerDataPolicy.Version` ya es `1.0.0`.

## Hotfixes y decisiones que no se ven en el código

- Reapertura por un entrante (hotfix 2026-12-02, `f6a5b73af`, decisión del owner): suelta al asesor. Sin backfill: las que ya
  estaban abiertas con asesor se liberan a mano. Un sticker, una reacción o una ubicación sueltan sin despertar al bot; en
  Instagram el bot sólo entra si es un agente de IA. **Falta** llevarlo a `main`.
- Cancelar un pedido del comprador (2026-11-11, merge `dd6ca631`, decisión del owner): `CancelAsync` resuelve los nombres
  de ciudad y departamento **antes** de cancelar, en el primer intento y en el reintento por concurrencia. Si Geography
  falla, el pedido no se cancela y el error se propaga; un pedido que ya no se puede cancelar responde 409 sin consultar
  Geography.
- Foto de la línea del pedido del comprador (2026-11-15, merge `e3131d5d`, decisión del owner): es la foto **actual** del
  catálogo (variante o, sin ella, la principal del producto), no una copia del momento de la compra. Si Catalog falla, el
  detalle falla (no se disfraza de foto nula).
- País del tenant de distribuidores ya aceptados (owner, 2026-11-22): sin backfill. Los que aceptaron antes de
  `ce4c0ed0c` con tenant nuevo siguen en `CO` aunque `wholesale.distributors.country` diga otro; el tenant puede
  cambiarlo en Ajustes.
- Contratos de servicio (owner, 2026-11-19): eliminar un contrato es borrado duro siempre, también con cobros pagados; el
  historial contable se pierde.
- Avisos de asignación (aceptado «por ahora» por el owner): el WhatsApp de aviso abre una conversación en la bandeja; el
  número del miembro lo ve quien lee Mensajería y un bot puede contestarle.
- Migraciones que nunca se revierten: el `Down` de `AddCustomerDataConsents` borra evidencia legal (Ley 1581); el de
  `AddCustomerMerge` falla si ya hubo fusiones con el mismo documento; el de `AllowPricelessPurchaseOrderLines` falla si
  hay líneas sin costo.
- USD sin IVA (hotfix 2026-10-14): sin backfill; fila de IVA oculta en el frontend; solo COP discrimina IVA. La
  generalización a otras monedas no se le consultó al owner.
- ImageSharp exige licencia en Release: `main` ya tiene la supresión (hotfix 2026-10-14).
- Pago parcial con redondeo (hotfix 2026-10-19, `fe3d1fe1`): `Order.RecalculatePaymentStatus` compara contra el neto
  redondeado a lo que la moneda muestra; `OrderTests` cubre 116.529 (completo) y 116.528 (parcial).

## Defectos conocidos

- Docker borra a veces un contenedor mientras arranca (`DockerContainerNotFoundException`, o el `InvalidOperationException`
  «Could not find resource 'DockerContainer'» de Testcontainers; Audit, Automations, Companies, Geography y Quotations,
  2026-11-29 y 30). Los diez harness del pool reintentan ese arranque (`SharedServerStart`) y guardan una falla que no es
  pasajera; los de contenedor por prueba, todavía no. **Buyers arranca su Postgres sin ese reintento** (`BuyersApiHarness`
  levanta su propio contenedor) y mostró el transitorio el 2026-12-01.
- Messaging `*SharedAcrossTwoHosts` (límite compartido entre dos hosts) dan 200 en vez de 429 a ratos, previas al pool.
  `RegistrationApiTests` es-ES (pedido de más de 100 s) fallaba con la máquina cargada; el tope de hosts propios de Tenancy
  (`OwnHostSlots`) y `ForwardedHeadersApiTests` sobre `/api/v1/version` lo atacan: **por confirmar** con el proyecto completo.
- Los proyectos de integración sin pool con hosts por prueba (Wms, 908 pruebas) llegaron a 21,8 GB de RAM. Causa (2026-12-01,
  volcado con `gcroot`): cada `QepApiFactory` dejaba dos `FileSystemWatcher` de configuración (`reloadOnChange`) que nadie
  dispone y que retienen el host entero. Corregido para todos los `*.IntegrationTests` con `tests/Shared/NoConfigReload.cs`
  (`4a5d04238`): en Wms la memoria quedó en ~1,4 GB y la corrida va unas 2,4 veces más rápido. `RateLimiterRelease`
  compartido (`6f1fb9945`) era una causa distinta y también real. **Por confirmar:** Wms entero y la suite completa con ambos.
  Quedan ~9 400 `TimerQueueTimer` vivos de `NpgsqlConnector`, sin crecer en memoria (hipótesis: los data sources de Npgsql
  que EF cachea por cadena de conexión; sin confirmar con `gcroot`).
- **Por confirmar:** las 17 pruebas que fallaban en `origin/develop` `a64a74d4` (2026-10-31: Catalog, Customers.UnitTests,
  Geography, Identity, Quotations) ya no aparecen en el reporte del 2026-11-25, salvo quizá
  `EditingTheBillingPartySavesItWithPersonTypeAndRecalculates` (Quotations.IntegrationTests tuvo 7 fallas sin nombrar aquí).
- La imagen de Postgres ya migrada (`tests/Shared/MigratedPostgres.cs`) la usan Loans y 20 proyectos más. Las pruebas de
  migración que suben un módulo desde cero y las de semillas van por `StartEmptyDatabaseAsync()`. Siguen sin adoptarla
  `BuyersApiHarness` y `ReadinessApiTests` de Tenancy. La etiqueta de la imagen no incluye la factoría que la construye
  (tarjeta `mWTnie2K`).
- Un registro de tenant que falla después de aprovisionar deja el usuario en `identity.users` sin membresía
  (`RegistrationEndpoints.cs:89-104`).
- Un owner de Google ya vinculado que vuelve a llamar `register-tenant` (doble envío o segundo tenant) recibe `500`:
  `OwnerProvisioningService` reinserta el vínculo y choca con `IX_provider_links_provider_subject`. Sin tarjeta todavía.
- Datos del distribuidor al aceptar: la marca `acceptance_started_at` no se borra (un fallo posterior bloquea el documento
  hasta borrar y reinvitar), borrar y reinvitar con otro documento puede duplicar, y los vínculos a medias anteriores a
  `AddDistributorAcceptanceStartedAt` no se detectan hasta reintentarse.
- Mayorista, fase 2: dos aceptaciones simultáneas pueden chocar en el paso del proveedor (`TwoConcurrentAccepts`).
- Listas de precios que ocultan: el conteo del resumen no descuenta destinos borrados; `Total` cuenta productos sin precio
  en la moneda.
- Ocultar precios del mayorista: un borrador guardado con la lista visible conserva su costo hasta que se vuelva a guardar.
- Plantilla con imagen en el encabezado: posible doble auditoría `storage.file.deleted` si el outbox y el barrido liberan
  el mismo archivo; falta un índice para la consulta diaria del barrido.
- Retenciones por UVT: con el documento cerrado, `applies`/`reason` puede contradecir el `amount` guardado si la regla
  cambió después (gana la fila guardada); falta la prueba del refresco en la vista previa del pedido; una cotización de
  diciembre convertida en pedido en enero nace con la UVT desactualizada y su primer guardado la pasa al año nuevo
  (cambian los montos); «Nuevo pedido» con «Se factura a otros datos» no deja elegir retenciones (spec propio, cruza los
  dos repos).
- Costo de producto: un costo ≥ 1e17 responde 500 (igual que el precio).
- Acceso rápido del POS (riesgo aceptado): dos reemplazos simultáneos de la lista pueden dejar posiciones repetidas.
- Borrar productos: carreras de milisegundos (línea agregada a un borrador durante el DELETE; galería que re-agrega la
  foto entre la sonda y la purga), deadlock en el propio `SaveChanges` de Catalog sigue en 500, `CorrelationId` del
  evento no se liga al request.
- Contratos de servicio: el worker de recordatorios podría insertar un cobro entre la lectura y el commit de un borrado y
  dejarlo sin contrato; los archivos nuevos de esa rama quedaron en LF y el repo usa CRLF.
- Reporte de uso: la presencia es por proceso; con dos réplicas el listado de conectados deja de ser correcto.
- Foto en las líneas del pedido del comprador, menores de la revisión final:
  - La prueba de «una sola consulta con variantes distintas» usa dos variantes diferentes: no prueba la deduplicación.
  - Ninguna prueba afirma las fotos de la respuesta de cancelar tras un reintento por concurrencia.
  - Ninguna prueba de integración con un producto que tenga foto (sólo `imageUrl` null).
- Pedidos del comprador, seguimientos sin cerrar:
  - Dos clases se llaman `BuyerOrderErrors` (`Modules.Buyers.Application` y `Modules.Quotations.Domain`).
  - Las pruebas unitarias de los handlers Get/Cancel no afirman que tenant y cuenta llegan al puerto.
  - No hay prueba con base que `LinkAsync` con otro `tenantId` no enlace; lo garantiza el predicado del repositorio.
  - Cancelar el worker en medio de `LinkOrderAsync` deja el pedido sin enlazar y sin `Warning`.
- Pedidos de la tienda directos, seguimientos sin cerrar:
  - Reintento del checkout por las rutas de respaldo (`SubmitOrderRequest.cs`): si el pedido falla después de crear el
    cliente incompleto y el visitante reintenta con el mismo `clientRequestId`, se crea otro cliente incompleto huérfano
    por intento. Contradice R1 del spec.
  - Dos checkouts simultáneos sobre el mismo cliente (`StoreCustomerDirectory.cs`) pueden dar `412 concurrency.conflict`
    al visitante anónimo; el reintento pasa.
  - Todo rechazo del motor de pedidos sale como `line_unavailable` (`StoreOrdersAdapter.cs`).
  - `advisorName` en `GET /settings/store` también resuelve a un asesor suspendido o retirado
    (`StoreSettingsComposer.cs`).
  - D3: un visitante anónimo que conozca el documento de otra persona puede agregarle direcciones a ese cliente (nunca
    sobreescribe). Decisión del owner.
- Cuentas de comprador, seguimientos sin cerrar:
  - El correo de «cuenta eliminada» que agota `MaxAttempts` no anonimiza: las filas `buyers.*` de esa cuenta en
    `notifications.notifications` quedan con `recipient_id` y `recipient_address`.
  - El `failure_reason` del proveedor puede repetir la dirección del destinatario, y se guarda tal cual aunque la fila se
    anonimice.
  - `412 concurrency.conflict` no está en la tabla del contrato del comprador (README), y en `register` y
    `password/forgot` rompe la respuesta `202` anti-enumeración: un 412 revela que la cuenta existe.
  - Queda una ventana de milisegundos entre un login y un restablecer contraseña concurrentes.
  - `DeleteBuyerAccount` no reintenta ante un conflicto de concurrencia.

## Shopify: fuente del documento del comprador

La clave de «Atributo del documento» es una **ruta exacta** (decisión del owner): `shipping_address.company` lee el campo
«Empresa» de la dirección de envío; cualquier otra es un atributo del checkout. Si no existe en el pedido, no hace nada.
Backend `b7447106` y `1f0c7a4b`, frontend `7d976a1c`.

**Falta.** La prueba manual contra una tienda real.

**Por confirmar (después de desplegar).** Las tiendas que tenían `company` hay que pasarlas a `shipping_address.company`
(el `company` a secas ya no lee la dirección) y reintentar los pedidos que quedaron incompletos. Pendiente de decidir si
se migra el dato o se avisa.

**Fuera de este trabajo, sin decidir.** `billing_address` no se importa y el pedido siempre manda `Billing: null` (D-S7 y
D-S15). Propuesta sin respuesta: llenar la parte `Billing` cuando la dirección de facturación esté completa; cambiaría
D-S7 y D-S15.

## Registro

- 2026-11-27 — **Decisiones del owner** sobre las tarjetas de Siigo y del país de «Facturar a». (1) Tarjeta `OtqRAr9D`: aprueba
  el 409 `siigo.connection.account_changed` con `mismatches: [{kind, id}]` en vez de `label`, y que una forma de pago
  desactivada en la misma cuenta siga contando como diferencia. (2) Tarjeta `Mp4DWqN6`: el país de «Facturar a» deja de
  asumirse como Colombia y pasa a ser obligatorio, en la pantalla y en el backend (422). La tienda, Shopify y la API externa no
  fallan: el pedido entra sin país y queda por asignar. Lo ya guardado sin país no se migra: al editarlo hay que elegirlo, y la
  conversión copia el vacío. Mientras falte el país, sólo se bloquea la factura en Siigo (faltante en la tanda). **Sin construir:**
  tarjetas `PGAmC4DJ` (backend, «Por hacer») y `QolgF4Ma` (frontend). Hasta entonces rige lo mergeado (vacío = Colombia).
El registro de merges, decisiones y despliegues vive aparte, un archivo por mes: [`estado/registro-<AAAA-MM>.md`](estado/).
La entrada nueva va arriba del archivo del mes en curso; si el archivo no existe, se crea con el mismo encabezado que los demás.
Este archivo sólo dice cómo están las cosas hoy.
