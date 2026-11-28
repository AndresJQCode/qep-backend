# Plan — WMS: tiempo real, avisos de tareas y push (FCM)

Spec aprobado: [`2026-11-28-wms-tiempo-real-y-push-design.md`](../specs/2026-11-28-wms-tiempo-real-y-push-design.md). Tarjeta
<https://trello.com/c/B2w1bi9b>. Rama `feature/wms-realtime-fcm`.

Según la regla de presupuesto de pruebas, el plan va en **tres bloques**, cada uno con un solo implementador y una revisión al
final del bloque. Cada corte conserva su commit. El implementador hace TDD con el build, las unitarias y la integración
filtrada por el nombre de sus pruebas, y nunca corre el gate.

## Bloque A — S1 (en vivo, tópico, G-10) y S2 (campana)

Van juntos porque los dos nacen en el mismo punto: `WmsUnitOfWork` (spec §4.1 y §4.2).

1. **S1, `WmsUnitOfWork`:** instantánea por tarea la primera vez que el UoW la ve. Al commit compara la instantánea con el
   estado final y arma los avisos según la tabla de §4.2. Lo en vivo sale **después** de `CommitAsync`; si hay rollback o
   dispose sin guardar, se descarta.
2. **S1, publicación:** `wmsTaskChanged` con `IRealtimeMemberPublisher`, y `wmsWarehouseTasksChanged` con `IRealtimePublisher`,
   pasando por el `WmsWarehouseNoticeCoalescer` (singleton por pod, ventana configurable de 1 s por defecto).
3. **S1, tópico:** `WmsRealtimeAccess` en `Wms.Application`, con `IWarehouseRepository.ExistsAsync`. Además
   `WmsRealtimeAuthorizer` (prefijo `wms`, código `wms.realtime.topic_forbidden`) y `AddWmsRealtimeAuthorizer`.
4. **S1, arquitectura:** `MultiReplicaInventory` (coalescedor `PerPodByDesign`) y la prueba de `CompositionRootTests` de que
   el prefijo `wms` está registrado.
5. **S2, productor:** `IWmsEventPublisher.PublishTaskNotice`, que escribe `wms.task.notice.v1` por miembro en la misma
   transacción. El `kind` es `Assigned`, `Unassigned` o `Urgent`.
6. **S2, consumidor:** `WmsInAppConsumer` con `wms.task.notice.v1`; el enum `InAppNotificationKind` suma los tres
   `WmsTask*`, y `InAppNotificationMapper.KeysOf` suma `taskId`, `taskNumber` y `warehouseId`. La clave de deduplicación es
   `wms-task-notice:{eventId}`.
7. **Reglas:** `.claude/rules/wms.md` con lo que no se deduce del código.

Pruebas: las de S1 y S2 en §6 del spec.

## Bloque B — S3 (registro de dispositivos)

Es independiente de A: sólo Notifications.

1. La entidad `PushDevice` y la migración `AddPushDevices`, con `UNIQUE(installation_id)`, `UNIQUE(token)` y el índice
   `(tenant_id, member_id)`.
2. `PUT` y `DELETE /api/v1/tenants/{tenantId}/me/devices/{installationId:guid}`, con `InAppAuthorization.EnsureMemberAsync`
   y un validador FluentValidation. El `PUT` mueve la instalación entre membresías y reemplaza un token repetido.
3. Tope de 10 dispositivos por membresía: se descarta el más viejo.
4. Purga de los dispositivos inactivos en el worker de retención. Los días se verifican contra la documentación de FCM.

Pruebas: las de S3 en §6 del spec.

## Bloque C — S4 (envío por FCM, entrega y ajuste por tenant)

Depende de A (los avisos) y de B (los dispositivos).

1. `FirebaseAdmin` 3.7.1 en `Directory.Packages.props`. Regenerar los lock files con `dotnet restore --force-evaluate` y
   revisar su diff.
2. `IPushSender` y `FcmPushSender`; opciones `Notifications:Push`, con `Provider` en `off` por defecto, y el validador.
   Agregar las claves a `appsettings.example.json` y al README § Secretos de usuario.
3. La tabla `push_deliveries` (migración `AddPushDeliveries`); `OnInsertedAsync` del consumidor inserta la entrega, y
   `PushDeliveryProcessor` se drena dentro de `NotificationsDeliveryWorker`.
4. `IPushRecipientGate`, con su adaptador en Bootstrapper.
5. El ajuste `wms.tenant_settings` (migración `AddWmsTenantSettings`) y `GET`/`PUT /wms/settings` con `If-Match`, permiso
   `wms.task.manage` y auditoría `wms.settings.updated`.
6. El push de la urgente libre: `wms.task.urgent-free.v1` por operario, sólo si el ajuste es `WarehouseOperators`.
7. Arquitectura: `MultiReplicaInventory` (`FcmPushSender`), `OnlyInfrastructureMayReferenceTheFcmSdk` y la resolución de los
   puertos nuevos en `CompositionRootTests`.

Pruebas: las de S4 en §6 del spec. La prueba con FCM real es manual, con el proyecto de Firebase de desarrollo.

## Cierre

Gate (`test-feature.ps1`, lo corre la sesión) y `/code-review` medium más `/security-review`, porque la rama toca
permisos, tenant, contratos y migraciones. Merge a `develop` con `cerrar-rama`. Al final, tarjetas `[frontend]` (G-10 y
la pantalla del ajuste) y el contrato para `qep-android`.
