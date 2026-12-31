namespace Modules.Wms.Domain;

/// <summary>
/// Spec WMS 2026-10-31 §24.2 y P-6 del plan WMS-B: los códigos de Bodegas, en un solo lugar. Los 422 salen por
/// <c>WmsDomainException</c>; los 404, por <c>ResourceNotFoundException</c> en Application. El valor es el código literal que ve
/// el frontend: no se renombra.
/// </summary>
public static class WmsErrorCodes
{
    public const string WarehouseNotFound = "wms.warehouse.not_found";

    /// <summary>422: la bodega existe pero está inactiva y no recibe (abrir un documento de entrada; decisión del owner, 2026-11-28).</summary>
    public const string WarehouseInactive = "wms.warehouse.inactive";

    public const string WarehouseCodeTaken = "wms.warehouse.code_taken";
    public const string WarehouseCodeInvalid = "wms.warehouse.code_invalid";
    public const string WarehouseCityUnknown = "wms.warehouse.city_unknown";

    /// <summary>422 (spec 2026-12-05, D-5): la región de una bodega fuera de Colombia no existe en Geography o es de otro país. Lo lanza
    /// Application, como <see cref="WarehouseCityUnknown"/>: el dominio no puede llamar a Geography.</summary>
    public const string WarehouseRegionUnknown = "wms.warehouse.region_unknown";
    public const string WarehousePrincipalCannotBeDeactivated = "wms.warehouse.principal_cannot_be_deactivated";
    public const string WarehouseInactiveCannotBePrincipal = "wms.warehouse.inactive_cannot_be_principal";

    public const string LocationNotFound = "wms.location.not_found";
    public const string LocationCodeTaken = "wms.location.code_taken";
    public const string LocationCodeInvalid = "wms.location.code_invalid";
    public const string LocationParentInvalid = "wms.location.parent_invalid";
    public const string LocationKindNotAllowed = "wms.location.kind_not_allowed";
    public const string LocationRoleNotAllowed = "wms.location.role_not_allowed";

    /// <summary>S22: las cuatro virtuales (SUPPLIER, CUSTOMER, ADJUSTMENT, TRANSIT) no se editan por <c>PUT</c>.</summary>
    public const string LocationVirtualImmutable = "wms.location.virtual_immutable";
    public const string LocationHasChildren = "wms.location.has_children";
    public const string LocationHasStock = "wms.location.has_stock";

    /// <summary>Tarjeta 974: el conteo por RFID es de una estantería; la ubicación pedida es de otra clase.</summary>
    public const string RfidCountLocationNotRack = "wms.rfid_count.location_not_rack";

    /// <summary>Tarjeta 976: la ubicación de un <c>placements</c> existe en la bodega y no es un slot de la estantería contada.</summary>
    public const string RfidCountSlotNotInRack = "wms.rfid_count.slot_not_in_rack";
    public const string LocationCapacityInvalid = "wms.location.capacity_invalid";

    public const string OwnerNotFound = "wms.owner.not_found";
    public const string OwnerSelfImmutable = "wms.owner.self_immutable";
    public const string OwnerSelfExists = "wms.owner.self_exists";
    public const string OwnerHasStock = "wms.owner.has_stock";

    public const string UomCodeTaken = "wms.uom.code_taken";
    public const string UomCodeInvalid = "wms.uom.code_invalid";
    public const string UomUnknown = "wms.uom.unknown";
    public const string UomPrecisionInvalid = "wms.uom.precision_invalid";
    public const string UomPrecisionExceeded = "wms.uom.precision_exceeded";

    public const string ProfileVariantUnknown = "wms.profile.variant_unknown";
    public const string ProfileTrackingChangeRequiresIdentification = "wms.profile.tracking_change_requires_identification";
    public const string ProfileBaseUomChangeRequiresIdentification = "wms.profile.base_uom_change_requires_identification";
    public const string ProfileConversionDuplicate = "wms.profile.conversion_duplicate";
    public const string ProfileConversionFactorInvalid = "wms.profile.conversion_factor_invalid";
    public const string ProfileMeasureInvalid = "wms.profile.measure_invalid";

    public const string IdentifierValueTaken = "wms.identifier.value_taken";
    public const string IdentifierValueInvalid = "wms.identifier.value_invalid";

    public const string LabelRenderFailed = "wms.label.render_failed";

    // Ledger y saldos (plan WMS-D). UomPrecisionExceeded ya viene de WMS-B.
    public const string StockInsufficient = "wms.stock.insufficient";
    public const string StockReserved = "wms.stock.reserved";

    /// <summary>409: la asignación que una entrada llevaba cambió entre su lectura y el bloqueo de los saldos (otra confirmación la movió
    /// o la cerró); se reintenta.</summary>
    public const string ReservationChanged = "wms.reservation.changed";

    // Pedidos de salida (spec T5 2026-11-28 §7).
    public const string OutboundNotFound = "wms.outbound.not_found";
    public const string OutboundSourceOrderNotFound = "wms.outbound.source_order_not_found";
    public const string OutboundOrderNotReleasable = "wms.outbound.order_not_releasable";
    public const string OutboundStockStateInvalid = "wms.outbound.stock_state_invalid";
    public const string OutboundAlreadyReleased = "wms.outbound.already_released";
    public const string OutboundOrderEventPending = "wms.outbound.order_event_pending";
    public const string OutboundAllocationContended = "wms.outbound.allocation_contended";
    public const string OutboundInvalidTransition = "wms.outbound.invalid_transition";
    public const string OutboundWarehouseInvalid = "wms.outbound.warehouse_invalid";
    public const string OutboundRuleInvalid = "wms.outbound.rule_invalid";

    /// <summary>422: el pedido no trae ninguna línea física con variante (todo son servicios): no hay nada que sacar de la bodega.</summary>
    public const string OutboundNoPhysicalLines = "wms.outbound.no_physical_lines";
    public const string StockStatusInvalid = "wms.stock.status_invalid";
    public const string IdempotencyKeyRequired = "wms.idempotency_key_required";
    public const string IdempotencyKeyReused = "wms.idempotency_key_reused";
    public const string LedgerImmutable = "wms.ledger.immutable";

    public const string LotRequired = "wms.lot.required";
    public const string LotNotAllowed = "wms.lot.not_allowed";
    public const string LotExpiryRequired = "wms.lot.expiry_required";
    public const string LotCodeInvalid = "wms.lot.code_invalid";
    public const string LotNotFound = "wms.lot.not_found";
    public const string SerialRequired = "wms.serial.required";

    /// <summary>422 (spec serie §7): series en una variante que no se controla por serie.</summary>
    public const string SerialNotAllowed = "wms.serial.not_allowed";

    /// <summary>422: recepción o alta de una serie que ya está en una ubicación física del tenant (también el 23505 de
    /// <c>IX_serial_units_variant_serial</c>).</summary>
    public const string SerialAlreadyInStock = "wms.serial.already_in_stock";

    /// <summary>422: la serie no existe para esa variante en el tenant.</summary>
    public const string SerialUnknown = "wms.serial.unknown";

    /// <summary>422: la serie existe pero no está en el origen (ubicación, estado, placa o dueño).</summary>
    public const string SerialNotAtLocation = "wms.serial.not_at_location";

    /// <summary>422: el número de series no es la cantidad.</summary>
    public const string SerialCountMismatch = "wms.serial.count_mismatch";

    /// <summary>422: la misma serie dos veces en la petición o en el lote.</summary>
    public const string SerialDuplicate = "wms.serial.duplicate";

    /// <summary>422 (T3b §7): la serie ya está contada en esa recepción.</summary>
    public const string ReceiptSerialDuplicate = "wms.receipt.serial_duplicate";
    public const string UomFactorMismatch = "wms.uom.factor_mismatch";

    public const string LocationBlocked = "wms.location.blocked";

    /// <summary>S20: 422 por <c>WmsDomainException</c>, no 409.</summary>
    public const string LocationCounting = "wms.location.counting";

    public const string MovementAlreadyReversed = "wms.movement.already_reversed";
    public const string MovementNotFound = "wms.movement.not_found";
    public const string MovementQuantityInvalid = "wms.movement.quantity_invalid";
    public const string MovementSameKey = "wms.movement.same_key";

    /// <summary>Un movimiento de una orden de compra, un pedido o una venta del POS se deshace desde el documento, no a mano
    /// (inventario básico §5.6): una reversa manual seguida de un «deshacer preparado» devolvería dos veces.</summary>
    public const string MovementReverseFromDocument = "wms.movement.reverse_from_document";

    /// <summary>S12, nuevo en §24.2: la fecha física del movimiento fuera de la ventana permitida.</summary>
    public const string MovementOccurredAtOutOfRange = "wms.movement.occurred_at_out_of_range";
    public const string BatchTooLarge = "wms.batch.too_large";

    public const string DocumentInvalidTransition = "wms.document.invalid_transition";
    public const string DocumentBusy = "wms.document.busy";
    public const string AdjustmentNotFound = "wms.adjustment.not_found";
    public const string AdjustmentLineInvalid = "wms.adjustment.line_invalid";

    /// <summary>422: el saldo de la clave cambió desde que un conteo lo vio; el ajuste <c>CountVariance</c> se rechazó solo y se pidió
    /// un conteo nuevo (decisión del owner, 2026-11-27).</summary>
    public const string AdjustmentCountStale = "wms.adjustment.count_stale";

    public const string ImportAmbiguousCode = "wms.import.ambiguous_code";
    public const string ImportUnknownCode = "wms.import.unknown_code";
    public const string ImportUnknownLocation = "wms.import.unknown_location";
    public const string ImportDuplicateRow = "wms.import.duplicate_row";
    public const string ImportInvalidFile = "wms.import.invalid_file";

    /// <summary>Fila de la carga inicial: el mismo lote nuevo con dos fechas de vencimiento, o una distinta de la de un lote que ya existe.
    /// Sólo es un <c>issue</c> por fila dentro del 200 del preview.</summary>
    public const string ImportLotExpiryConflict = "wms.import.lot_expiry_conflict";

    /// <summary>Fila de la carga inicial sobre una clave (dueño, ubicación, variante, lote) que ya tiene saldo: cargarla otra vez lo
    /// duplicaría. Pendiente de confirmación del owner (P-12).</summary>
    public const string ImportStockExists = "wms.import.stock_exists";

    /// <summary>S21, nuevo en §24.2.</summary>
    public const string ImportTooManyRows = "wms.import.too_many_rows";
    public const string ImportPreviewNotFound = "wms.import.preview_not_found";
    public const string ImportPreviewExpired = "wms.import.preview_expired";
    public const string ExportEmpty = "wms.export.empty";
    public const string ExportTooManyRows = "wms.export.too_many_rows";

    // Tareas (spec 2026-11-26 §6.11).
    public const string TaskNotFound = "wms.task.not_found";
    public const string TaskInvalidTransition = "wms.task.invalid_transition";
    public const string TaskLeaseLost = "wms.task.lease_lost";
    public const string TaskMemberBusy = "wms.task.member_busy";
    public const string TaskAssignedToOther = "wms.task.assigned_to_other";
    public const string TaskNotOffered = "wms.task.not_offered";
    public const string TaskAssigneeNotEligible = "wms.task.assignee_not_eligible";
    public const string TaskLocationInvalid = "wms.task.location_invalid";
    public const string TaskLocationMismatch = "wms.task.location_mismatch";
    public const string TaskLotMismatch = "wms.task.lot_mismatch";
    public const string TaskQuantityExceedsRemaining = "wms.task.quantity_exceeds_remaining";
    public const string TaskLineInvalid = "wms.task.line_invalid";

    // Almacenamiento dirigido de placa (spec T4b §7).
    public const string TaskHandlingUnitNotReady = "wms.task.handling_unit_not_ready";
    public const string TaskHandlingUnitHasOpenTask = "wms.task.handling_unit_has_open_task";

    // Picking de dos pasos (spec T6 §6.4).
    public const string TaskStockInHand = "wms.task.stock_in_hand";
    public const string TaskNothingInHand = "wms.task.nothing_in_hand";

    // Empaque en placas (spec T7 §6.4).
    public const string HandlingUnitNotFound = "wms.handling_unit.not_found";
    public const string HandlingUnitInvalid = "wms.handling_unit.invalid";
    public const string HandlingUnitClosed = "wms.handling_unit.closed";
    public const string HandlingUnitNotBuilding = "wms.handling_unit.not_building";
    public const string HandlingUnitSplitLocation = "wms.handling_unit.split_location";
    public const string PackLooseStockLeft = "wms.pack.loose_stock_left";
    public const string PackBoxOpen = "wms.pack.box_open";
    public const string TaskBlockedByIncident = "wms.task.blocked_by_incident";
    public const string TaskNotAWrongItem = "wms.task.not_a_wrong_item";
    public const string OutboundOrderChanged = "wms.outbound.order_changed";
    public const string OutboundDispatchMismatch = "wms.outbound.dispatch_mismatch";
    public const string OutboundPartialDispatchDisabled = "wms.outbound.partial_dispatch_disabled";

    // Novedades (spec 2026-11-26 §8).
    public const string IncidentTypeNotAllowed = "wms.incident.type_not_allowed";
    public const string IncidentInvalid = "wms.incident.invalid";
    public const string IncidentEvidenceInvalid = "wms.incident.evidence_invalid";
    public const string IncidentNotFound = "wms.incident.not_found";
    public const string IncidentSelfResolution = "wms.incident.self_resolution";
    public const string IncidentResolutionNotAllowed = "wms.incident.resolution_not_allowed";

    // Recepción contra la orden de compra (spec T3a 2026-11-28 §7 y §12).
    public const string InboundSourceNotReceivable = "wms.inbound.source_not_receivable";
    public const string InboundAlreadyReceived = "wms.inbound.already_received";
    public const string InboundLineWithoutVariant = "wms.inbound.line_without_variant";
    public const string InboundNotPhysical = "wms.inbound.not_physical";
    public const string InboundReceiptInProgress = "wms.inbound.receipt_in_progress";
    public const string InboundNothingReceived = "wms.inbound.nothing_received";
    public const string InboundShortfallNotAcknowledged = "wms.inbound.shortfall_not_acknowledged";
    public const string InboundNotFound = "wms.inbound.not_found";

    /// <summary>422: el tenant tiene la recepción con el WMS apagada (spec §12 B1); toda escritura de recepción lo responde.</summary>
    public const string InboundReceivingDisabled = "wms.inbound.receiving_disabled";

    /// <summary>422: la bodega no tiene muelle de recepción (<c>receiving_dock_id</c> nulo, spec §12 I1).</summary>
    public const string InboundWarehouseWithoutDock = "wms.inbound.warehouse_without_dock";

    /// <summary>422: cerrar con una <c>LotMissing</c> o una <c>LateCount</c> abiertas (spec §12 B3).</summary>
    public const string InboundPendingIncidents = "wms.inbound.pending_incidents";

    public const string ReceiptNotFound = "wms.receipt.not_found";
    public const string ReceiptEmpty = "wms.receipt.empty";
    public const string ReceiptCountNegative = "wms.receipt.count_negative";
    public const string ReceiptNotCounting = "wms.receipt.not_counting";

    /// <summary>422 (T3b §5.2): el conteo o la etiqueta nombran una placa que no es de esa recepción, no está armándose o no existe en el
    /// tenant.</summary>
    public const string ReceiptHandlingUnitInvalid = "wms.receipt.handling_unit_invalid";

    /// <summary>422 (T3b D-3): lo dañado se aparta, no entra en una placa.</summary>
    public const string ReceiptHandlingUnitDamaged = "wms.receipt.handling_unit_damaged";

    /// <summary>422: apagar la recepción con documentos de entrada abiertos (spec T4 §5.7); el problema trae <c>openDocumentCount</c>.</summary>
    public const string SettingsReceivingHasOpenDocuments = "wms.settings.receiving_has_open_documents";

    /// <summary>422: el lote ya existe con otro vencimiento (spec §12, menores).</summary>
    public const string LotExpiryMismatch = "wms.lot.expiry_mismatch";
    // Eventos de inventario detenidos (spec 2026-11-28 §4). El 404 sale por ResourceNotFoundException en Application.
    public const string InventoryEventStopNotFound = "wms.inventory_event_stop.not_found";
    public const string InventoryEventStopNotStopped = "wms.inventory_event_stop.not_stopped";
    public const string InventoryEventStopReasonInvalid = "wms.inventory_event_stop.reason_invalid";

    // En vivo (spec 2026-11-28 §4.3): el mensaje del HubException cuando Subscribe("wms:warehouse:{id}") se rechaza. Propio de WMS: la app
    // sólo sigue sin el tópico.
    public const string RealtimeTopicForbidden = "wms.realtime.topic_forbidden";

    /// <summary>422 (spec 2026-11-30 §7.7): <c>OffShift</c> → <c>Paused</c>. Para pausar primero se inicia el turno.</summary>
    public const string AvailabilityInvalidTransition = "wms.availability.invalid_transition";

    /// <summary>422 (spec 2026-11-30 §7.7 y D-8, R5): «Siguiente tarea» sin estar <c>Available</c>, con
    /// <c>Wms:Availability:NextRequiresAvailable</c> prendido.</summary>
    public const string AvailabilityNotAvailable = "wms.availability.not_available";

    /// <summary>422 (spec 2026-12-01 §7.7): extender el turno sin un turno abierto (fuera de turno, o el turno ya llegó a su cierre).</summary>
    public const string ShiftNotOpen = "wms.shift.not_open";

    /// <summary>422 (spec 2026-12-01 §7.7): extender el turno antes de <c>warnAt</c> (el aviso «Tu turno termina en 15 min»).</summary>
    public const string ShiftExtensionNotDue = "wms.shift.extension_not_due";

    /// <summary>422 (spec 2026-12-02 de productividad del supervisor §6.3): más tareas cerradas en la ventana que el tope; se acota el período.</summary>
    public const string ProductivityTooManyTasks = "wms.productivity.too_many_tasks";

    // Plano de la bodega (spec 2026-12-06, Warehouse Studio rebanada 2).

    /// <summary>422: una esquina del elemento queda fuera del edificio, o es más alto que él, o la bodega no tiene plano.</summary>
    public const string LayoutOutOfBuilding = "wms.layout.out_of_building";

    /// <summary>422: el elemento se cruza con otro del plano (<c>otherElementId</c> y <c>otherElementName</c> dicen con cuál).</summary>
    public const string LayoutOverlap = "wms.layout.overlap";

    /// <summary>422: el elemento no se borra porque sus ubicaciones tienen existencias, placas, tareas o historia, o cuelgan de otro elemento.</summary>
    public const string LayoutElementInUse = "wms.layout.element_in_use";

    /// <summary>422: una generación de estanterías crearía más ubicaciones que <c>RackBlockPlan.MaxLocations</c>.</summary>
    public const string LayoutTooManyLocations = "wms.layout.too_many_locations";
    // Equipos de picking (spec 2026-12-07 §3.1). Los dos 409 salen por ResourceConflictException desde Infrastructure (por nombre de
    // índice) y el 422 de un tipo con equipos, por consulta previa o por la FK.
    public const string EquipmentTypeNameTaken = "wms.equipment_type.name_taken"; // 409
    public const string EquipmentTypeInUse = "wms.equipment_type.in_use";         // 422
    public const string EquipmentCodeTaken = "wms.equipment.code_taken";          // 409

    // DP-1 (fuera del contrato aprobado): 404 de un tipo o equipo que no está en el tenant, por ResourceNotFoundException en Application.
    public const string EquipmentTypeNotFound = "wms.equipment_type.not_found";
    public const string EquipmentNotFound = "wms.equipment.not_found";

    // Perfil operativo de la bodega (spec 2026-12-07 §3.3). Los tres primeros salen 422 con el mapa errors (WmsDomainException con campos).
    public const string OperatingProfileInvalid = "wms.operating_profile.invalid";
    public const string OperatingProfileCutoffDuplicated = "wms.operating_profile.cutoff_duplicated";
    public const string OperatingProfileGoalsIncomplete = "wms.operating_profile.goals_incomplete";

    /// <summary>404 (DV-7): un número que no es una versión de esta bodega, por <c>ResourceNotFoundException</c> en Application.</summary>
    public const string OperatingProfileVersionNotFound = "wms.operating_profile.version_not_found";

    // Diagnóstico y simulación (spec 2026-12-07 §3.4). Los cuatro son 422; has_blocking_findings y too_large llevan extensiones.
    public const string OperatingProfileHasBlockingFindings = "wms.operating_profile.has_blocking_findings";

    // Compuerta de la estrategia (spec 2026-12-07 de la simulación §2.4): 422 sin mapa errors, después de la del diagnóstico.
    public const string OperatingProfileStrategyRequired = "wms.operating_profile.strategy_required";
    public const string OperatingProfileStrategyStale = "wms.operating_profile.strategy_stale";
    public const string SimulationNoHistory = "wms.simulation.no_history";
    public const string SimulationNoLayout = "wms.simulation.no_layout";
    public const string SimulationTooLarge = "wms.simulation.too_large";
}
