using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Wms.Application;
using Modules.Wms.Domain.Outbound;
using Modules.Wms.Infrastructure.Excel;
using Modules.Wms.Infrastructure.Messaging;
using Modules.Wms.Infrastructure.Pdf;
using Modules.Wms.Infrastructure.Persistence;
using Modules.Wms.Infrastructure.Realtime;
using Modules.Wms.Infrastructure.Workers;

namespace Modules.Wms.Infrastructure;

public static class WmsInfrastructureExtensions
{
    public static IServiceCollection AddWmsInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("QepDatabase")
            ?? throw new InvalidOperationException("Connection string 'QepDatabase' is required.");

        services.AddDbContext<WmsDbContext>(options =>
            options.UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", WmsDbContext.Schema)));

        services.AddScoped<WmsAuthorization>();
        services.AddScoped<WmsCaller>();
        services.AddScoped<IWmsUnitOfWork, WmsUnitOfWork>();
        // Spec 2026-12-10 §2.3 y §2.5: lo de la empresa que se elimina, con la excepción del ledger.
        services.AddScoped<ITenantDataPurger, WmsTenantDataPurger>();
        // En vivo (spec 2026-11-28 §4.3): la ventana de ráfaga de cada bodega es estado por pod por diseño (MultiReplicaInventory).
        services.AddSingleton<WmsWarehouseNoticeCoalescer>();
        // Lo que el ledger anotó hasta el commit (spec 2026-12-07 §2.1): vive en el scope de la unidad de trabajo, no es estado por pod.
        services.AddScoped<WmsStockMovedBuffer>();
        // Quién puede escuchar el tópico de una bodega; el autorizador del hub (Wms.Api) sólo la llama.
        services.AddScoped<WmsRealtimeAccess>();
        services.AddScoped<IWmsAuditRecorder, WmsAuditRecorder>();
        services.AddScoped<IUserReferenceProbe, WmsUserReferenceProbe>();
        services.AddScoped<IWmsProvisioner, WmsProvisioner>();
        services.AddScoped<IWarehouseRepository, WarehouseRepository>();
        services.AddScoped<IOwnerRepository, OwnerRepository>();
        // Spec 2026-12-07 (equipos de picking): los tipos y equipos, y la siembra única de los seis tipos de nacimiento.
        services.AddScoped<IEquipmentTypeRepository, EquipmentTypeRepository>();
        services.AddScoped<IEquipmentRepository, EquipmentRepository>();
        services.AddScoped<IEquipmentTypeSeeds, EquipmentTypeSeeds>();
        // Spec 2026-12-07 (perfil operativo): las versiones y el lector del historial que alimenta `facts`.
        services.AddScoped<IOperatingProfileRepository, OperatingProfileRepository>();
        services.AddScoped<IOperatingProfileFactsReader, OperatingProfileFactsReader>();
        services.AddScoped<OperatingProfileComposer>();
        services.AddScoped<OperatingProfileReferences>();
        // Spec 2026-12-07 (reubicación de placas): las propuestas y sus lecturas.
        services.AddScoped<IRelocationProposalRepository, RelocationProposalRepository>();
        services.AddScoped<IRelocationReadStore, RelocationReadStore>();
        services.AddScoped<RelocationSnapshotLoader>();
        services.AddScoped<RelocationComposer>();
        // Spec 2026-12-07 (reubicación asistida por IA): el registro de las llamadas y el tope por miembro (Wms:IntelligenceAi).
        // Application recibe el objeto, no IOptions.
        services.AddScoped<IIntelligenceAiRequestRepository, IntelligenceAiRequestRepository>();
        services.AddOptions<WmsIntelligenceAiOptions>()
            .Bind(configuration.GetSection(WmsIntelligenceAiOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<WmsIntelligenceAiOptions>, WmsIntelligenceAiOptionsValidator>();
        services.AddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptions<WmsIntelligenceAiOptions>>().Value;
            return new IntelligenceAiLimits(options.RequestsPerHour, options.RequestsPerDay);
        });
        services.AddScoped<IntelligenceAiRunner>();
        services.AddScoped<OperatingProfileDraftValidator>();
        services.AddScoped<OperatingProfileDiagnostician>();
        // Spec 2026-12-07 (diagnóstico y simulación): el historial que se reproduce.
        services.AddScoped<IWarehouseIntelligenceReader, WarehouseIntelligenceReader>();
        services.AddScoped<IUnitOfMeasureRepository, UnitOfMeasureRepository>();
        services.AddScoped<IVariantProfileRepository, VariantProfileRepository>();
        services.AddScoped<IIdentifierRepository, IdentifierRepository>();
        services.AddScoped<IRfidTagRepository, RfidTagRepository>();
        services.AddScoped<IRfidCountRepository, RfidCountRepository>();
        services.AddScoped<ILotRepository, LotRepository>();
        services.AddScoped<ISerialUnitRepository, SerialUnitRepository>();
        services.AddScoped<IBalanceChangeQueue, BalanceChangeQueue>();
        services.AddScoped<IDemandReservations, DemandReservations>();
        services.AddScoped<IDocumentStockStates, DocumentStockStates>();
        services.AddScoped<PrincipalWarehouseProvisioner>();
        // Spec 2026-12-04 (semilla inicial): prender wms en un tenant le siembra la bodega principal.
        services.AddScoped<Modules.Tenancy.Application.ITenantModulesActivated, WmsModuleActivation>();
        services.AddScoped<IInventoryEventApplier, InventoryEventApplier>();
        services.AddSingleton<IInventoryEventTelemetry, InventoryEventTelemetry>();
        services.AddScoped<IBalanceReconciliation, BalanceReconciliation>();
        services.AddScoped<IPartitionMaintenance, PartitionMaintenance>();
        services.AddScoped<IDefaultVariantProfiles, DefaultVariantProfiles>();
        services.AddScoped<IInventoryLedger, InventoryLedger>();
        services.AddScoped<IWarehouseLayoutReadStore, WarehouseLayoutReadStore>();
        // Escritura del plano de la bodega (spec 2026-12-06 §2.3).
        services.AddScoped<IWarehouseLayoutRepository, WarehouseLayoutRepository>();
        services.AddScoped<ILayoutElementUsageProbe, LayoutElementUsageProbe>();
        services.AddScoped<StockReadQueries>();
        services.AddScoped<IStockReadQueries>(provider => provider.GetRequiredService<StockReadQueries>());
        services.AddScoped<IMovementReader>(provider => provider.GetRequiredService<StockReadQueries>());
        services.AddSingleton<WmsMetrics>();
        // Fábrica tipada con el concreto: el inventario multi-réplica (spec 2026-10-29 D-6) así ve el tipo.
        services.AddSingleton<IWmsConfirmMetrics, WmsMetrics>(provider => provider.GetRequiredService<WmsMetrics>());
        services.AddScoped<IAdjustmentRepository, AdjustmentRepository>();
        services.AddScoped<IWarehouseTaskRepository, WarehouseTaskRepository>();
        services.AddScoped<IIncidentRepository, IncidentRepository>();
        services.AddScoped<IWmsSettingsRepository, WmsSettingsRepository>();
        // Disponibilidad del operario (spec 2026-11-30 §4.3).
        services.AddScoped<IOperatorAvailabilityRepository, OperatorAvailabilityRepository>();
        // Modos de asignación por tipo de tarea (spec 2026-11-30 §4.4, R2).
        services.AddScoped<ITaskAssignmentModeRepository, TaskAssignmentModeRepository>();
        // Horario de turnos por bodega (spec 2026-12-01 §4.3).
        services.AddScoped<IWarehouseShiftScheduleRepository, WarehouseShiftScheduleRepository>();
        // El turno del operario (spec 2026-12-01 §4.6, S2).
        services.AddScoped<IOperatorShiftRepository, OperatorShiftRepository>();
        services.AddScoped<OperatorShiftLifecycle>();
        // «Mi día» (spec 2026-12-02 §5.3): las lecturas de la productividad propia.
        services.AddScoped<IProductivityReadQueries, ProductivityReadQueries>();
        // Productividad del supervisor (spec 2026-12-02 §7): lo común del resumen y del detalle, y su tope de tareas (objeto inmutable).
        services.AddScoped<TeamProductivityReader>();
        services.AddSingleton(new TeamProductivityLimits());
        services.AddScoped<IWmsProductivityAuditQueries, WmsProductivityAuditQueries>();
        services.AddScoped<TeamProductivityAudit>();
        services.AddScoped<MyAvailabilityComposer>();
        // Lo que pasa al dejar de estar disponible (soltar la oferta, correr el plazo del reclamo): lo comparten el PUT /me/availability y
        // el cierre automático del turno.
        services.AddScoped<OperatorStopsWorking>();
        // La señal del operario (spec 2026-11-30 §6.1, R3): el hub global avisa al conectar y al cerrar la última conexión del pod.
        services.AddScoped<BuildingBlocks.Application.Realtime.IAppMemberConnectionObserver, WmsConnectionObserver>();
        // El reclamo de la tarea en curso (spec 2026-12-01 §4.2): su plazo cuenta desde que el hub ve conectar o irse al miembro.
        services.AddScoped<BuildingBlocks.Application.Realtime.IAppMemberConnectionObserver, WmsClaimConnectionObserver>();
        services.AddScoped<IInboundDocumentRepository, InboundDocumentRepository>();
        services.AddScoped<IReceiptRepository, ReceiptRepository>();
        // Pedidos de salida (spec T5): repositorios, el lector de candidatos de la estrategia y lo que arma la asignación y la ficha.
        services.AddScoped<IOutboundOrderRepository, OutboundOrderRepository>();
        services.AddScoped<IOutboundRuleRepository, OutboundRuleRepository>();
        services.AddScoped<IOutboundReservations, OutboundReservations>();
        services.AddScoped<IPickCandidateReader, PickCandidateReader>();
        services.AddSingleton<IPickAllocationStrategy, PickAllocationStrategy>();
        services.AddScoped<OutboundAllocator>();
        // T6 §5.6: la única autoridad que sincroniza el Pick de un pedido de salida con sus asignaciones.
        services.AddScoped<OutboundPickPlanner>();
        services.AddScoped<OutboundPackPlanner>();
        services.AddScoped<IHandlingUnitRepository, HandlingUnitRepository>();
        services.AddScoped<HandlingUnitDtoComposer>();
        services.AddScoped<PackFinishReader>();
        // T6 §5.7 y §5.9: soltar lo que un Pick no tomó (faltante, cancelación del supervisor).
        services.AddScoped<PickReleases>();
        services.AddScoped<PickCancellationReleaser>();
        services.AddScoped<IOutboundAutoRelease, OutboundAutoRelease>();
        // T7 §5.11: los Putaway de devolución de lo que un pedido tenía en empaque o en el carril.
        services.AddScoped<OutboundReturns>();
        services.AddScoped<CrossDockShortReturns>();
        // T7 §5.5 (D-5): Adjust de OrderChanged.
        services.AddScoped<OutboundOrderAdjuster>();
        services.AddScoped<OutboundCancellation>();
        services.AddScoped<IOutboundCancellation>(provider => provider.GetRequiredService<OutboundCancellation>());
        services.AddScoped<OutboundOrderComposer>();
        services.AddScoped<IInventoryEventStops, InventoryEventStops>();
        services.AddScoped<InventoryEventStopComposer>();
        services.AddScoped<IWmsEventPublisher, WmsEventPublisher>();
        services.AddScoped<AdjustmentDtoComposer>();
        services.AddScoped<MovementActorNamer>();
        services.AddScoped<WarehouseTaskDtoComposer>();
        services.AddScoped<SupervisorTaskRunner>();
        services.AddScoped<OperatorTaskGuard>();
        services.AddScoped<WmsNumberingDay>();
        services.AddScoped<TaskClosedNotifier>();
        // Los ganchos de cierre de tarea, en orden de registro: primero el pedido de salida recalcula sus líneas si cierra uno de sus
        // reabastecimientos (spec T5 §5.5); el conteo de verificación evalúa lo contado (spec 2026-11-26 §8.4).
        services.AddScoped<ITaskClosedHook, OutboundReplenishClosedHook>();
        // T8 §5.5: lo cruzado que llegó a la estación cuenta como entregado; lo que no, se suelta, se devuelve y se vuelve a pedir.
        services.AddScoped<ITaskClosedHook, OutboundCrossDockClosedHook>();
        // T6 §5.6 (D-3): un Pick del pedido que cierra deja creado el siguiente si quedó algo descubierto.
        services.AddScoped<ITaskClosedHook, OutboundPickClosedHook>();
        // T7 §5.7 (D-24): un Stage que cierra con todas las placas en carril deja el pedido Staged.
        services.AddScoped<ITaskClosedHook, OutboundStageClosedHook>();
        // T7 §5.10: la Exchange que cierra resuelve su producto equivocado y el Pack vuelve a mirar la estación.
        services.AddScoped<ITaskClosedHook, ExchangeClosedHook>();
        // Revisión T7a #4: cancelar un Pack o su línea vuelve a cubrir lo suelto de la estación.
        services.AddScoped<PackCancellationResync>();
        // Revisión final T7 G2: cancelar una Exchange o su línea suelta y re-asigna lo que no trajo y devuelve lo que no devolvió.
        services.AddScoped<ExchangeCancellationReleaser>();
        services.AddScoped<CountVarianceProposer>();
        services.AddScoped<RfidCountReader>();
        services.AddScoped<ITaskClosedHook, CountVerificationHook>();
        // Libera a los dependientes de lo que cierra: el último gancho, después de los de proceso (spec T5 §5.7).
        services.AddScoped<ITaskClosedHook, UnblockDependentsHook>();
        services.AddScoped<TaskDocumentLock>();
        // Los ganchos de reclamo: el almacenamiento dirigido sugiere destino al reclamar (spec T4 §5.3).
        services.AddScoped<IPutawayCandidateReader, PutawayCandidateReader>();
        services.AddScoped<PutawaySuggester>();
        // T4b §5.4: la placa entera del muelle al bin (confirmar y aceptar un SyncConflict).
        services.AddScoped<HandlingUnitPutawayMover>();
        services.AddScoped<HandlingUnitPutawayPlanner>();
        services.AddScoped<TaskClaimedNotifier>();
        services.AddScoped<ITaskClaimedHook, PutawaySuggestionHook>();
        services.AddScoped<OperatorLineRunner>();
        // T6 V-20: la ubicación HANDLING por identidad, asegurada si un pod viejo creó la bodega sin ella.
        services.AddScoped<HandlingLocations>();
        services.AddScoped<TaskIncidentRecorder>();
        services.AddScoped<CountVarianceFreshness>();
        services.AddScoped<CountVarianceInvolvement>();
        services.AddScoped<IncidentReferenceReader>();
        services.AddScoped<IncidentDtoComposer>();
        services.AddScoped<InboundDocumentComposer>();
        services.AddScoped<ReceiptComposer>();
        services.AddScoped<ReceivingIncidents>();
        services.AddScoped<PutawayTaskGenerator>();
        // T8 §5.2: el cruce de lo recibido contra los pedidos de salida cortos.
        services.AddScoped<CrossDockReceiving>();
        services.AddScoped<ReceivingStockPoster>();
        services.AddScoped<ReceivingCountRules>();
        services.AddScoped<SerialResolver>();
        // Spec serie §6.7: las series del ajuste manual, al proponer (aviso) y al contabilizar (alta de las desconocidas).
        services.AddScoped<AdjustmentSerials>();
        services.AddScoped<ReceivingIncidentResolver>();
        services.AddScoped<IImportPreviewStore, ImportPreviewStore>();
        services.AddSingleton<IInitialBalanceSheetReader, ClosedXmlInitialBalanceSheetReader>();
        services.AddSingleton<IInitialBalanceTemplateBuilder, ClosedXmlInitialBalanceTemplateBuilder>();
        services.AddSingleton<IStockExportBuilder, ClosedXmlStockExportBuilder>();

        // Idempotencia (S2): el scope lo fija el filtro del API y lo consume Record en la transacción del handler.
        services.AddScoped<IdempotencyScope>();
        services.AddScoped<IOperationReceipts, OperationReceipts>();
        services.AddScoped<WmsEmptyBalancePruner>();

        // Workers de WMS: opciones validadas al arrancar. Las pruebas de integración fijan intervalos enormes para que ninguno corra solo.
        services.AddOptions<WmsWorkerOptions>().Bind(configuration.GetSection(WmsWorkerOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<WmsWorkerOptions>, WmsWorkerOptionsValidator>();
        // La marca de arranque del consumidor de inventario básico es obligatoria: sin ella leería todo el outbox.
        services.AddOptions<WmsInventoryEventsOptions>().Bind(configuration.GetSection(WmsInventoryEventsOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<WmsInventoryEventsOptions>, WmsInventoryEventsOptionsValidator>();
        services.AddSingleton<WmsInventoryEventsProcessor>();
        services.AddSingleton<WmsInventoryEventsWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<WmsInventoryEventsWorker>());
        services.AddSingleton<WmsHousekeepingWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<WmsHousekeepingWorker>());
        services.AddSingleton<BalanceChangePublisher>();
        services.AddHostedService(provider => provider.GetRequiredService<BalanceChangePublisher>());
        services.AddSingleton<BalanceReconciliationWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<BalanceReconciliationWorker>());
        services.AddSingleton<PartitionMaintenanceWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<PartitionMaintenanceWorker>());
        // Reclamos (spec 2026-12-01 §4.2): la pasada es scoped, como la de «Sin señal»; el hosted, singleton.
        services.AddScoped<TaskLeaseSweep>();
        services.AddSingleton<TaskLeaseSweeper>();
        services.AddHostedService(provider => provider.GetRequiredService<TaskLeaseSweeper>());
        // «Sin señal» (spec 2026-11-30 §6.3, R3): la pasada es scoped (repositorio, unidad de trabajo, alcanzabilidad); el hosted, singleton.
        services.AddScoped<OperatorSignalSweep>();
        // El cierre automático del turno (spec 2026-12-01 §5, S2) es el segundo paso del mismo barrido: lista y cierre, scoped.
        services.AddScoped<ShiftCloseSweep>();
        services.AddScoped<ShiftCloser>();
        // Wms:Shifts:AutoCloseEnabled (D-7), apagado hasta desplegar Android 5/5. Como WmsAvailabilityOptions, se registra el objeto.
        services.AddOptions<WmsShiftOptions>().Bind(configuration.GetSection(WmsShiftOptions.SectionName));
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<WmsShiftOptions>>().Value);
        services.AddSingleton<OperatorSignalSweeper>();
        services.AddHostedService(provider => provider.GetRequiredService<OperatorSignalSweeper>());
        // D-8 (R5): «Siguiente tarea» exige Available sólo con Wms:Availability:NextRequiresAvailable (apagado hasta desplegar Android 1/5). El
        // handler recibe el objeto, no IOptions: Application no depende de Microsoft.Extensions.Options.
        services.AddOptions<WmsAvailabilityOptions>().Bind(configuration.GetSection(WmsAvailabilityOptions.SectionName));
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<WmsAvailabilityOptions>>().Value);
        // Motor de asignación automática (spec 2026-11-30 §5.4, R4): los pasos son scoped (cada uno con su DbContext); el hosted, singleton.
        services.AddScoped<AutoAssignmentStore>();
        services.AddScoped<AutoAssignmentEngine>();
        services.AddSingleton<WmsAssignmentWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<WmsAssignmentWorker>());

        // Las sondas de «con existencias» leen el libro de saldos. Las pruebas las sustituyen con configureServices para ejercer las reglas.
        services.AddScoped<IVariantStockProbe, VariantStockProbe>();
        services.AddScoped<ILocationStockProbe, LocationStockProbe>();
        services.AddScoped<IOwnerStockProbe, OwnerStockProbe>();

        // El gateway hacia qcode-pdf lo registra el composition root: la clave es de Quotations y este módulo no la ve.
        services.AddScoped<IWmsLabelRenderer, LocationLabelRenderer>();
        services.AddScoped<IHandlingUnitLabelRenderer, HandlingUnitLabelRenderer>();

        return services;
    }
}
