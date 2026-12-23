---
paths:
  - "src/Modules/Pipeline/**"
  - "tests/Modules/Pipeline/**"
---

# Pipeline (embudo de ventas)

Reglas de `qep-backend` que no se deducen leyendo el código. Se cargan solas al leer o editar un
archivo que coincide con `paths` (arriba). Las reglas generales están en [`CLAUDE.md`](../../CLAUDE.md).

- **El embudo de un tenant nace en su primer acceso, no al prender el módulo.** Tenancy no publica nada al
  activar una capacidad; `PipelineProvisioner` crea el embudo con `INSERT … ON CONFLICT (tenant_id) DO NOTHING`.
  Una consulta directa a `pipeline.stages` de un tenant que nunca abrió el tablero devuelve cero filas: no es
  un error.
- **Dueño de un negocio: la API exige membresía activa, el evento no.** Crear un negocio por la API con un
  responsable que no es miembro activo da 422 `pipeline.deal.owner_not_member`; el negocio que crea un evento
  de cotización conserva al asesor de la cotización aunque ya esté inactivo: la cotización existe y su
  asesor es un hecho, no una elección del usuario. No unifiques las dos reglas.
- **El orden del historial lo da el ordinal del dominio, no `occurred_at`.** `DealStageHistoryEntry.Ordinal` lo asigna
  el agregado (único por `(tenant_id, deal_id)`); dos cambios en el mismo instante se ordenan por él. Y la carrera
  del triage se cierra con el índice único `IX_triage_decisions_conversation_inbound`, que
  `PipelineUnitOfWork` traduce a `pipeline.triage.already_decided` **por nombre de índice**: no la muevas a una
  comprobación previa en el handler, que dejaría dos negocios.
- **`Approved` es terminal para `sent`, como `Converted`, pero la foto no tiene pedido.** `DealQuotationStatus.Approved` lo escribe el evento
  `quotations.project-quotation.approved.v1` (misma forma que `sent.v1`; `QuotationEventApplier.ApplyApprovedAsync`, por el camino de
  `converted`): gana la principal del negocio abierto sin pedido, crea la foto y el negocio si no hubo `sent` (aprobada desde «lista») y un `sent`
  tardío o un `approved` repetido no cambian el negocio (`AnApprovedProjectWinsItsDealWithoutAnOrder`, `AnApprovalWithoutASnapshotCreatesAndWins`,
  `ALateSentDoesNotUndoAnApproval`, `ARepeatedApprovalChangesNothing`, `AnApprovedProjectQuotationWinsItsDealThroughTheWorker`). **Un `approved`
  repetido tampoco vuelve a ganar un negocio que alguien reabrió a mano** (`ARepeatedApprovalDoesNotWinADealReopenedByHand`): es el mismo hecho
  reentregado (reintento del outbox o del inbox), la cotización aprobada es terminal en Quotations y la reapertura es una decisión posterior que un
  reintento no puede pisar. `DealQuotation.MarkApproved` devuelve `true` sólo cuando la foto entra a `Approved` ahora (como `OrderCancelledAt` para
  `converted`) y el paso 5 gana con eso; el repetido igual refresca foto y monto. Consecuencia aceptada: si la primera aprobación dejó la foto suelta
  (varios negocios abiertos) y después alguien la enlaza, un `approved` repetido tampoco gana ese negocio; lo gana el asesor a mano. El
  `CK_deal_quotations_status` incluye `Approved` (migración `AllowApprovedDealQuotations`: quita y crea el CHECK, ninguna fila se toca). **Riesgo
  de lectores viejos:** `status` se guarda como texto y un pod sin esta versión que lea una fila `Approved` (`DealDetailBuilder`,
  `CustomerSummary`) falla al materializarla; un pod viejo no reclama `approved.v1` (no está en su lista), pero otro pod nuevo sí lo consume. El
  despliegue de esta versión es con corte (`Recreate` o backend a cero réplicas) o sin aprobar ninguna cotización mientras convivan pods viejos,
  y después de la primera aprobación no se vuelve a una versión anterior a ésta. No hay worker ni singleton nuevo: `MultiReplicaInventory` no
  cambia.
- **`quotations.order.deleted.v1` (tarjeta 606) suelta el pedido y no toca el negocio** (`QuotationEventApplier.ApplyOrderDeletedAsync`).
  Un pedido sin cotización pierde su foto de `deal_orders` (suelta seguiría ofreciéndose para enlazar); uno con cotización deja
  `order_id` y `order_cancelled_at` en `NULL` en `deal_quotations`, sólo si era el pedido vigente, y la cotización sigue
  `Converted` y principal. Con negocio enlazado audita `pipeline.deal.order_unlinked`; no cambia etapa ni monto ni reabre.
- **`created`, `converted` y `deleted` de un pedido entran por `IOrderDeletionGate`** (tarjeta 719): candado de transacción por pedido
  (`AdvisoryLockNamespaces.PipelineOrder`), justo después de `IsEnabledAsync` y antes de aprovisionar o leer fotos, uno solo por mensaje.
  La marca de «eliminado» es el `quotations.order.deleted.v1` del outbox de plataforma (`correlation_id` = id del pedido y `tenantId` del payload = el del mensaje): con él, el
  `created` no hace nada y el `converted` se aplica sin pedido. Si alguna purga de `platform.outbox_messages` llega a borrar eventos de
  Quotations, esa marca se pierde. Purgan Buyers (sólo sus eventos) y `TenantOutboxPurge` (tarjeta 720), que borra a la vez todos los
  eventos de una empresa eliminada, incluido el `created` que la marca frena, así que la puerta no pierde nada. Un evento nuevo que enlace un pedido entra por la misma puerta.
