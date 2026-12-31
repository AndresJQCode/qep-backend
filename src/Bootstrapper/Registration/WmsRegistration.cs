using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Authorization.Application;
using Modules.Messaging.Application;
using Modules.Quotations.Infrastructure;
using Modules.Scheduling.Application;
using WmsPermissions = Modules.Wms.Application.WmsPermissions;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Wms en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class WmsRegistration
{
    /// <summary>Casos de uso y validadores de Wms, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddWmsModule(this IServiceCollection services)
    {
        // Wms, spec WMS 2026-10-31. A mano y con ruta completa, como Loans: un handler olvidado responde 500.
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListWarehousesQuery, Modules.Wms.Application.WarehousesDto>,
            Modules.Wms.Application.ListWarehousesHandler>();
        services.AddValidatorsFromAssemblyContaining<Modules.Wms.Application.CreateWarehouseValidator>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.RenderLocationLabelsCommand, Modules.Wms.Application.LocationLabelsPdf>,
            Modules.Wms.Application.RenderLocationLabelsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.CreateWarehouseCommand, Modules.Wms.Application.WarehouseDto>,
            Modules.Wms.Application.CreateWarehouseHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.UpdateWarehouseCommand, Modules.Wms.Application.WarehouseDto>,
            Modules.Wms.Application.UpdateWarehouseHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.SetPrincipalWarehouseCommand, Modules.Wms.Application.WarehouseDto>,
            Modules.Wms.Application.SetPrincipalWarehouseHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.SetWarehouseCrossDockCommand, Modules.Wms.Application.WarehouseDto>,
            Modules.Wms.Application.SetWarehouseCrossDockHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListLocationsQuery, Modules.Wms.Application.LocationsDto>,
            Modules.Wms.Application.ListLocationsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.CreateLocationCommand, Modules.Wms.Application.LocationDto>,
            Modules.Wms.Application.CreateLocationHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.UpdateLocationCommand, Modules.Wms.Application.LocationDto>,
            Modules.Wms.Application.UpdateLocationHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.DeleteLocationCommand, bool>,
            Modules.Wms.Application.DeleteLocationHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetScannableLocationsQuery, Modules.Wms.Application.ScannableLocationsDto>,
            Modules.Wms.Application.GetScannableLocationsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListOwnersQuery, Modules.Wms.Application.OwnersDto>,
            Modules.Wms.Application.ListOwnersHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.CreateOwnerCommand, Modules.Wms.Application.OwnerDto>,
            Modules.Wms.Application.CreateOwnerHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.UpdateOwnerCommand, Modules.Wms.Application.OwnerDto>,
            Modules.Wms.Application.UpdateOwnerHandler>();
        // Spec WMS 2026-11-28 §4.7: los ajustes del tenant (lectura y el interruptor del push de la tarea urgente libre).
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetWmsSettingsQuery, Modules.Wms.Application.WmsSettingsDto>,
            Modules.Wms.Application.GetWmsSettingsHandler>();
        // Spec T4 §5.7: encender o apagar la recepción con el WMS.
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.UpdateReceivingSettingCommand, Modules.Wms.Application.WmsSettingsDto>,
            Modules.Wms.Application.UpdateReceivingSettingHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.UpdateTaskPushSettingCommand, Modules.Wms.Application.WmsSettingsDto>,
            Modules.Wms.Application.UpdateTaskPushSettingHandler>();
        // Spec 2026-11-30 §7.2 (R2): modos de asignación y umbrales.
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.UpdateAssignmentSettingsCommand, Modules.Wms.Application.WmsSettingsDto>,
            Modules.Wms.Application.UpdateAssignmentSettingsHandler>();
        // Spec 2026-12-01 §7.2: tolerancia y duración máxima del turno.
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.UpdateShiftSettingsCommand, Modules.Wms.Application.WmsSettingsDto>,
            Modules.Wms.Application.UpdateShiftSettingsHandler>();
        // Spec 2026-12-01 §7.1 y §7.3: el horario de turnos de una bodega y el turno que abriría ahora.
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetWarehouseShiftsQuery, Modules.Wms.Application.WarehouseShiftScheduleDto>,
            Modules.Wms.Application.GetWarehouseShiftsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ReplaceWarehouseShiftsCommand, Modules.Wms.Application.WarehouseShiftScheduleDto>,
            Modules.Wms.Application.ReplaceWarehouseShiftsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetCurrentShiftQuery, Modules.Wms.Application.CurrentShiftDto>,
            Modules.Wms.Application.GetCurrentShiftHandler>();
        // Spec 2026-12-01 §7.4 (S3): «Seguir trabajando».
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ExtendMyShiftCommand, Modules.Wms.Application.MyAvailabilityDto>,
            Modules.Wms.Application.ExtendMyShiftHandler>();
        // Spec 2026-12-01 §7.5 (S3): los turnos del día de una bodega, para el supervisor.
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListOperatorShiftsQuery, Modules.Wms.Application.OperatorShiftsOfDayDto>,
            Modules.Wms.Application.ListOperatorShiftsHandler>();
        // Spec 2026-12-02 §6 («Mi día»): la productividad propia del operario. El validador entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetMyProductivityQuery, Modules.Wms.Application.MyProductivityDto>,
            Modules.Wms.Application.GetMyProductivityHandler>();
        // Spec 2026-12-02 de productividad del supervisor §6: el resumen de la bodega y el detalle de una persona.
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetWarehouseProductivityQuery, Modules.Wms.Application.WarehouseProductivityDto>,
            Modules.Wms.Application.GetWarehouseProductivityHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetOperatorProductivityQuery, Modules.Wms.Application.OperatorProductivityDto>,
            Modules.Wms.Application.GetOperatorProductivityHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListUomsQuery, Modules.Wms.Application.UomsDto>,
            Modules.Wms.Application.ListUomsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.CreateUomCommand, Modules.Wms.Application.UomDto>,
            Modules.Wms.Application.CreateUomHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetVariantProfilesQuery, Modules.Wms.Application.VariantProfilesDto>,
            Modules.Wms.Application.GetVariantProfilesHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListVariantProfilesQuery, Modules.Wms.Application.VariantProfilePageDto>,
            Modules.Wms.Application.ListVariantProfilesHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.SearchWmsVariantsQuery, Modules.Wms.Application.WmsVariantPageDto>,
            Modules.Wms.Application.SearchWmsVariantsHandler>();

        // Spec 967 (etiquetas RFID). Los validadores entran con AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.LookupRfidTagsQuery, Modules.Wms.Application.RfidTagLookupDto>,
            Modules.Wms.Application.LookupRfidTagsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.AssignRfidTagsCommand, Modules.Wms.Application.RfidTagAssignmentDto>,
            Modules.Wms.Application.AssignRfidTagsHandler>();

        // Tarjeta 974 (conteo por RFID). Sin permiso ni política nuevos: wms.count.perform ya existe.
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.PreviewRfidCountQuery, Modules.Wms.Application.RfidCountPreviewDto>,
            Modules.Wms.Application.PreviewRfidCountHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.SubmitRfidCountCommand, Modules.Wms.Application.RfidCountDto>,
            Modules.Wms.Application.SubmitRfidCountHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.UpdateVariantProfileCommand, Modules.Wms.Application.VariantProfileDto>,
            Modules.Wms.Application.UpdateVariantProfileHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetStockQuery, Modules.Wms.Application.StockPageDto>,
            Modules.Wms.Application.GetStockHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetStockSummaryQuery, Modules.Wms.Application.StockSummaryDto>,
            Modules.Wms.Application.GetStockSummaryHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListStockMovementsQuery, Modules.Wms.Application.MovementPageDto>,
            Modules.Wms.Application.ListStockMovementsHandler>();
        // Spec serie §7: GET /serials. El validador entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListSerialsQuery, Modules.Wms.Application.SerialUnitPageDto>,
            Modules.Wms.Application.ListSerialsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListAdjustmentsQuery, Modules.Wms.Application.AdjustmentPageDto>,
            Modules.Wms.Application.ListAdjustmentsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetAdjustmentQuery, Modules.Wms.Application.AdjustmentDto>,
            Modules.Wms.Application.GetAdjustmentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ProposeAdjustmentCommand, Modules.Wms.Application.AdjustmentDto>,
            Modules.Wms.Application.ProposeAdjustmentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ApproveAdjustmentCommand, Modules.Wms.Application.AdjustmentDto>,
            Modules.Wms.Application.ApproveAdjustmentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.PostAdjustmentCommand, Modules.Wms.Application.AdjustmentDto>,
            Modules.Wms.Application.PostAdjustmentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.RejectAdjustmentCommand, Modules.Wms.Application.AdjustmentDto>,
            Modules.Wms.Application.RejectAdjustmentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ReverseMovementCommand, Modules.Wms.Application.MovementDto>,
            Modules.Wms.Application.ReverseMovementHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.PreviewInitialBalancesCommand, Modules.Wms.Application.InitialBalancePreviewDto>,
            Modules.Wms.Application.PreviewInitialBalancesHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.CommitInitialBalancesCommand, Modules.Wms.Application.InitialBalanceCommitDto>,
            Modules.Wms.Application.CommitInitialBalancesHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetInitialBalanceTemplateQuery, Modules.Wms.Application.InitialBalanceTemplateFile>,
            Modules.Wms.Application.GetInitialBalanceTemplateHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ExportStockCommand, Modules.Wms.Application.StockExportAcceptedDto>,
            Modules.Wms.Application.ExportStockHandler>();
        // Tareas de bodega (spec 2026-11-26 §6.11).
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.CreateMoveTaskCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.CreateMoveTaskHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetTaskQuery, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.GetTaskHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListTasksQuery, Modules.Wms.Application.TaskPageDto>,
            Modules.Wms.Application.ListTasksHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.PublishTaskCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.PublishTaskHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.HoldTaskCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.HoldTaskHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.AssignTaskCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.AssignTaskHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.UnassignTaskCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.UnassignTaskHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ChangeTaskPriorityCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.ChangeTaskPriorityHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.CancelTaskCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.CancelTaskHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.CancelTaskLineCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.CancelTaskLineHandler>();
        // Spec 2026-12-06 (plano de la bodega para el visor). El validador entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetWarehouseLayoutQuery, Modules.Wms.Application.LayoutDto>,
            Modules.Wms.Application.GetWarehouseLayoutHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListLayoutBinsQuery, Modules.Wms.Application.LayoutBinsDto>,
            Modules.Wms.Application.ListLayoutBinsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListStationLocationsQuery, Modules.Wms.Application.StationLocationsDto>,
            Modules.Wms.Application.ListStationLocationsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListLayoutProductsQuery, Modules.Wms.Application.LayoutProductPageDto>,
            Modules.Wms.Application.ListLayoutProductsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetLayoutBinQuery, Modules.Wms.Application.LayoutBinDetailDto>,
            Modules.Wms.Application.GetLayoutBinHandler>();
        // Spec 2026-12-06 (plano de la bodega, rebanada 2). Los validadores entran con AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ReplaceWarehouseLayoutCommand, Modules.Wms.Application.LayoutDto>,
            Modules.Wms.Application.ReplaceWarehouseLayoutHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.PreviewRackBlockQuery, Modules.Wms.Application.RackBlockPreviewDto>,
            Modules.Wms.Application.PreviewRackBlockHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.GenerateRackBlockCommand, Modules.Wms.Application.LayoutDto>,
            Modules.Wms.Application.GenerateRackBlockHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.DeleteLayoutElementCommand, Modules.Wms.Application.LayoutDto>,
            Modules.Wms.Application.DeleteLayoutElementHandler>();
        // Spec 2026-12-07 (reubicación de placas): el resumen del modo Inteligencia y las propuestas.
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetIntelligenceSummaryQuery, Modules.Wms.Application.IntelligenceSummaryDto>,
            Modules.Wms.Application.GetIntelligenceSummaryHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetIntelligenceBinsQuery, Modules.Wms.Application.IntelligenceBinsDto>,
            Modules.Wms.Application.GetIntelligenceBinsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.CreateRelocationProposalCommand, Modules.Wms.Application.RelocationProposalDto>,
            Modules.Wms.Application.CreateRelocationProposalHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetRelocationProposalQuery, Modules.Wms.Application.RelocationProposalDto>,
            Modules.Wms.Application.GetRelocationProposalHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ApproveRelocationProposalCommand, Modules.Wms.Application.RelocationProposalDto>,
            Modules.Wms.Application.ApproveRelocationProposalHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.DiscardRelocationProposalCommand, Modules.Wms.Application.RelocationProposalDto>,
            Modules.Wms.Application.DiscardRelocationProposalHandler>();
        // Spec 2026-12-07 (reubicación asistida por IA): ninguno escribe en tareas, ledger ni propuestas.
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetIntelligenceAiStatusQuery, Modules.Wms.Application.IntelligenceAiStatusDto>,
            Modules.Wms.Application.GetIntelligenceAiStatusHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.RecommendRelocationCommand, Modules.Wms.Application.RelocationRecommendationDto>,
            Modules.Wms.Application.RecommendRelocationHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ExplainRelocationProposalCommand, Modules.Wms.Application.RelocationExplanationDto>,
            Modules.Wms.Application.ExplainRelocationProposalHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.AskIntelligenceQuestionCommand, Modules.Wms.Application.IntelligenceAnswerDto>,
            Modules.Wms.Application.AskIntelligenceQuestionHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListIntelligenceAiLogQuery, Modules.Wms.Application.IntelligenceAiLogPage>,
            Modules.Wms.Application.ListIntelligenceAiLogHandler>();
        // Spec 2026-12-07 (equipos de picking): los ocho handlers, uno por uno (no hay auto-registro). Los validadores entran solos.
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListEquipmentTypesQuery, Modules.Wms.Application.EquipmentTypesDto>,
            Modules.Wms.Application.ListEquipmentTypesHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.CreateEquipmentTypeCommand, Modules.Wms.Application.EquipmentTypeDto>,
            Modules.Wms.Application.CreateEquipmentTypeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.UpdateEquipmentTypeCommand, Modules.Wms.Application.EquipmentTypeDto>,
            Modules.Wms.Application.UpdateEquipmentTypeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.DeleteEquipmentTypeCommand, bool>,
            Modules.Wms.Application.DeleteEquipmentTypeHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListWarehouseEquipmentQuery, Modules.Wms.Application.WarehouseEquipmentDto>,
            Modules.Wms.Application.ListWarehouseEquipmentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.CreateEquipmentCommand, Modules.Wms.Application.EquipmentDto>,
            Modules.Wms.Application.CreateEquipmentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.UpdateEquipmentCommand, Modules.Wms.Application.EquipmentDto>,
            Modules.Wms.Application.UpdateEquipmentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.DeleteEquipmentCommand, bool>,
            Modules.Wms.Application.DeleteEquipmentHandler>();
        // Spec 2026-12-07 (perfil operativo): la lectura entera del asistente y lo que QEP calcula del historial.
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetOperatingProfileQuery, Modules.Wms.Application.OperatingProfileDto>,
            Modules.Wms.Application.GetOperatingProfileHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetOperatingProfileFactsQuery, Modules.Wms.Application.OperatingProfileFactsDto>,
            Modules.Wms.Application.GetOperatingProfileFactsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetSimulationDatasetsQuery, Modules.Wms.Application.SimulationDatasetsDto>,
            Modules.Wms.Application.GetSimulationDatasetsHandler>();
        // Spec 2026-12-07 (diagnóstico y simulación): son consultas aunque la ruta sea POST.
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.DiagnoseOperatingProfileQuery, Modules.Wms.Application.OperatingProfileDiagnosisDto>,
            Modules.Wms.Application.DiagnoseOperatingProfileHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.SimulateOperatingProfileQuery, Modules.Wms.Application.OperatingProfileSimulationDto>,
            Modules.Wms.Application.SimulateOperatingProfileHandler>();
        // Spec 2026-12-07 (perfil operativo): guardar una versión. El validador entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.SaveOperatingProfileVersionCommand, Modules.Wms.Application.OperatingProfileDto>,
            Modules.Wms.Application.SaveOperatingProfileVersionHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ActivateOperatingProfileVersionCommand, Modules.Wms.Application.OperatingProfileDto>,
            Modules.Wms.Application.ActivateOperatingProfileVersionHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetTaskBoardQuery, Modules.Wms.Application.TaskBoardDto>,
            Modules.Wms.Application.GetTaskBoardHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListTaskAssigneesQuery, Modules.Wms.Application.TaskAssigneesDto>,
            Modules.Wms.Application.ListTaskAssigneesHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetMyTasksQuery, Modules.Wms.Application.MyTasksDto>,
            Modules.Wms.Application.GetMyTasksHandler>();
        // Spec 2026-11-30 §7.1: el estado del operario (R1).
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetMyAvailabilityQuery, Modules.Wms.Application.MyAvailabilityDto>,
            Modules.Wms.Application.GetMyAvailabilityHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ChangeMyAvailabilityCommand, Modules.Wms.Application.MyAvailabilityDto>,
            Modules.Wms.Application.ChangeMyAvailabilityHandler>();
        // Spec 2026-11-30 §7.3: el tablero de operarios de una bodega (R1).
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListWarehouseOperatorsQuery, Modules.Wms.Application.WarehouseOperatorsDto>,
            Modules.Wms.Application.ListWarehouseOperatorsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.NextTaskCommand, Modules.Wms.Application.NextTaskResultDto>,
            Modules.Wms.Application.NextTaskHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ClaimTaskCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.ClaimTaskHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.UnclaimTaskCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.UnclaimTaskHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ConfirmTaskLineCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.ConfirmTaskLineHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ShortTaskLineCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.ShortTaskLineHandler>();
        // Spec T6 §6.1: tomar y entregar un Pick.
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.TakeTaskLineCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.TakeTaskLineHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.DeliverTaskCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.DeliverTaskHandler>();
        // Spec T7 §6.1: abrir, llenar, vaciar y cerrar placas en el empaque.
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.OpenHandlingUnitCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.OpenHandlingUnitHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.PackTaskLineCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.PackTaskLineHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.UnpackTaskLineCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.UnpackTaskLineHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.CloseHandlingUnitCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.CloseHandlingUnitHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.FinishPackCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.FinishPackHandler>();
        // Spec T7 §5.10: producto equivocado enviado desde picking.
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.WrongItemTaskLineCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.WrongItemTaskLineHandler>();
        // Spec T7 §5.8: despachar un pedido de salida (SK).
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.DispatchOutboundOrderCommand, Modules.Wms.Application.OutboundOrderDto>,
            Modules.Wms.Application.DispatchOutboundOrderHandler>();
        // Spec T7 §5.9: aceptar el faltante y el interruptor del despacho parcial.
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.AcceptShortOutboundOrderCommand, Modules.Wms.Application.OutboundOrderDto>,
            Modules.Wms.Application.AcceptShortOutboundOrderHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.UpdateDispatchSettingCommand, Modules.Wms.Application.WmsSettingsDto>,
            Modules.Wms.Application.UpdateDispatchSettingHandler>();
        // Spec T7 §6.1: leer una placa y su etiqueta.
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetHandlingUnitQuery, Modules.Wms.Application.HandlingUnitDto>,
            Modules.Wms.Application.HandlingUnitReads>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.FindHandlingUnitByCodeQuery, Modules.Wms.Application.HandlingUnitDto>,
            Modules.Wms.Application.HandlingUnitReads>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.RenderHandlingUnitLabelsCommand, Modules.Wms.Application.HandlingUnitLabelsPdf>,
            Modules.Wms.Application.RenderHandlingUnitLabelsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.LocationFullTaskLineCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.LocationFullTaskLineHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.CreatePutawayTaskCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.CreatePutawayTaskHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.CountTaskLineCommand, Modules.Wms.Application.TaskDto>,
            Modules.Wms.Application.CountTaskLineHandler>();
        // Eventos de inventario detenidos (spec 2026-11-28 §4).
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListInventoryEventStopsQuery, Modules.Wms.Application.InventoryEventStopPageDto>,
            Modules.Wms.Application.ListInventoryEventStopsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetInventoryEventStopQuery, Modules.Wms.Application.InventoryEventStopDto>,
            Modules.Wms.Application.GetInventoryEventStopHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.RetryInventoryEventStopCommand, Modules.Wms.Application.InventoryEventStopDto>,
            Modules.Wms.Application.RetryInventoryEventStopHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.DiscardInventoryEventStopCommand, Modules.Wms.Application.InventoryEventStopDiscardedDto>,
            Modules.Wms.Application.DiscardInventoryEventStopHandler>();
        // Novedades (spec 2026-11-26 §8.5).
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListIncidentsQuery, Modules.Wms.Application.IncidentPageDto>,
            Modules.Wms.Application.ListIncidentsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetIncidentQuery, Modules.Wms.Application.IncidentDto>,
            Modules.Wms.Application.GetIncidentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ReportIncidentCommand, Modules.Wms.Application.IncidentDto>,
            Modules.Wms.Application.ReportIncidentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ReviewIncidentCommand, Modules.Wms.Application.IncidentDto>,
            Modules.Wms.Application.ReviewIncidentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ResolveIncidentCommand, Modules.Wms.Application.IncidentResolutionDto>,
            Modules.Wms.Application.ResolveIncidentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.RejectIncidentCommand, Modules.Wms.Application.IncidentDto>,
            Modules.Wms.Application.RejectIncidentHandler>();
        // Recepción contra la orden de compra (spec T3a §7).
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListReceivableOrdersQuery, Modules.Wms.Application.ReceivableOrderPageDto>,
            Modules.Wms.Application.ListReceivableOrdersHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.OpenInboundDocumentCommand, Modules.Wms.Application.OpenedInboundDocument>,
            Modules.Wms.Application.OpenInboundDocumentHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListInboundDocumentsQuery, Modules.Wms.Application.InboundDocumentPageDto>,
            Modules.Wms.Application.ListInboundDocumentsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetInboundDocumentQuery, Modules.Wms.Application.InboundDocumentDto>,
            Modules.Wms.Application.GetInboundDocumentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.StartReceiptCommand, Modules.Wms.Application.StartedReceipt>,
            Modules.Wms.Application.StartReceiptHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetReceiptQuery, Modules.Wms.Application.ReceiptDto>,
            Modules.Wms.Application.GetReceiptHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.RecordReceiptCountCommand, Modules.Wms.Application.ReceiptCountResultDto>,
            Modules.Wms.Application.RecordReceiptCountHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ConfirmReceiptCommand, Modules.Wms.Application.ReceiptConfirmationDto>,
            Modules.Wms.Application.ConfirmReceiptHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.DiscardReceiptCommand, Modules.Wms.Application.ReceiptDto>,
            Modules.Wms.Application.DiscardReceiptHandler>();
        // Spec T3b §6.1: abrir una caja o un palet en la recepción. El validador entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.OpenReceiptHandlingUnitCommand, Modules.Wms.Application.HandlingUnitDto>,
            Modules.Wms.Application.OpenReceiptHandlingUnitHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.RenderReceiptHandlingUnitLabelsCommand, Modules.Wms.Application.HandlingUnitLabelsPdf>,
            Modules.Wms.Application.RenderReceiptHandlingUnitLabelsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.CloseInboundDocumentCommand, Modules.Wms.Application.InboundDocumentDto>,
            Modules.Wms.Application.CloseInboundDocumentHandler>();
        // Pedidos de salida (spec T5 §7) y sus reglas por fuente (/outbound-rules, T5c).
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListOutboundRulesQuery, Modules.Wms.Application.OutboundRuleListDto>,
            Modules.Wms.Application.ListOutboundRulesHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.UpdateOutboundRuleCommand, Modules.Wms.Application.OutboundRuleDto>,
            Modules.Wms.Application.UpdateOutboundRuleHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListReleasableOrdersQuery, Modules.Wms.Application.ReleasableOrderPageDto>,
            Modules.Wms.Application.ListReleasableOrdersHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.ReleaseOutboundOrderCommand, Modules.Wms.Application.OutboundOrderDto>,
            Modules.Wms.Application.ReleaseOutboundOrderHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.ListOutboundOrdersQuery, Modules.Wms.Application.OutboundOrderPageDto>,
            Modules.Wms.Application.ListOutboundOrdersHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Wms.Application.GetOutboundOrderQuery, Modules.Wms.Application.OutboundOrderDto>,
            Modules.Wms.Application.GetOutboundOrderHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.AllocateOutboundOrderCommand, Modules.Wms.Application.OutboundOrderDto>,
            Modules.Wms.Application.AllocateOutboundOrderHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Wms.Application.CancelOutboundOrderCommand, Modules.Wms.Application.OutboundOrderDto>,
            Modules.Wms.Application.CancelOutboundOrderHandler>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Wms: conectan el módulo con otros módulos o con el host, que Wms no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddWmsModuleAdapters(this IServiceCollection services)
    {
        services.AddScoped<Modules.Wms.Application.IWmsExportStorage, WmsExportStorage>();

        // Wms (spec WMS 2026-10-31 §1.3): variantes y ciudades entran por puertos propios; Wms no referencia Catalog ni Geography.
        services.AddScoped<Modules.Wms.Application.IWmsCatalogReader, WmsCatalogReader>();
        services.AddScoped<Modules.Wms.Application.IWmsPurchaseOrderReader, WmsPurchaseOrderReader>();
        // Pedidos de salida (spec T5 §5): Quotations visto desde el WMS, sólo lectura.
        services.AddScoped<Modules.Wms.Application.IWmsOrderReader, WmsOrderReader>();
        // Spec 2026-12-07 (reubicación asistida por IA): la IA del módulo Ai vista desde el WMS, sin referencia entre los dos módulos.
        services.AddScoped<Modules.Wms.Application.IWarehouseAiAnalyst, WmsAiAnalyst>();
        services.AddScoped<Modules.Wms.Application.ReceivingGate>();
        services.AddScoped<Modules.Wms.Application.IWmsGeographyReader, WmsGeographyReader>();
        // Tareas de bodega (spec 2026-11-26): nombres y permisos de las membresías.
        services.AddScoped<Modules.Wms.Application.IWmsMemberDirectory, WmsMemberDirectory>();
        // Spec WMS 2026-11-30 §5.2.4 (R3, D-11): si al operario se le llega ahora (hub o dispositivo push con fcm).
        services.AddScoped<Modules.Wms.Application.IWmsOperatorReachability, WmsOperatorReachability>();
        // Evidencia de novedades (spec 2026-11-26 §8.4, DA-49): archivos WmsEvidence del tenant, en cualquier estado.
        services.AddScoped<Modules.Wms.Application.IWmsEvidenceLookup, WmsEvidenceLookup>();

        // Etiquetas de ubicación (RF-004, P-9): el servicio y la clave son los de Quotations:Pdf, que Wms no ve. Sin estado: delega en
        // IQCodePdfClient, que trae el transporte y el tope de cada llamada (30 s para Wms).
        services.AddSingleton<Modules.Wms.Application.IWmsPdfGateway, WmsPdfGateway>();
        return services;
    }

    /// <summary>Los permisos de Wms, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddWmsModulePermissions(this IServiceCollection services)
    {
        // Spec WMS 2026-10-31 §11.5: nunca se muestran permisos que el tenant no tiene. Con [wms], ModuleEntitlementMask quita el
        // permiso al apagar el módulo y el editor de roles no lo ofrece; la API responde un 403 pelado, sin tenancy.module_not_enabled.
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.WarehouseManage,
            "Gestionar bodegas",
            "Permite crear y editar bodegas y sus ubicaciones.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.warehouse", "Bodegas y ubicaciones", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.OwnerManage,
            "Gestionar dueños del inventario",
            "Permite crear y editar los dueños a los que pertenece el inventario.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.owner", "Dueños del inventario", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.ProfileManage,
            "Gestionar perfiles de variante",
            "Permite definir cómo se maneja cada variante en bodega: unidad de medida, seguimiento, conversiones e identificadores.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.profile", "Perfiles de variante", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.DocumentRead,
            "Ver bodegas y documentos de inventario",
            "Permite consultar bodegas, ubicaciones, documentos y tareas del inventario.",
            "Bodegas",
            "low",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.document", "Documentos de inventario", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.StockRead,
            "Ver existencias",
            "Permite consultar las existencias por variante, ubicación y dueño.",
            "Bodegas",
            "low",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.stock", "Existencias", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.StockExport,
            "Exportar existencias",
            "Permite descargar las existencias del inventario a un archivo.",
            "Bodegas",
            "high",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.stock", "Existencias", "export"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.AdjustmentPropose,
            "Proponer ajustes de inventario",
            "Permite proponer un ajuste para corregir las existencias de una ubicación.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.adjustment", "Ajustes de inventario", "propose"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.AdjustmentApprove,
            "Aprobar ajustes de inventario",
            "Permite aprobar los ajustes propuestos, que modifican las existencias.",
            "Bodegas",
            "high",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.adjustment", "Ajustes de inventario", "approve"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.PurchaseOrderManage,
            "Gestionar órdenes de compra",
            "Permite crear y gestionar las órdenes de compra a proveedores.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.purchase_order", "Órdenes de compra", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.TransferManage,
            "Gestionar traslados",
            "Permite crear y gestionar traslados entre bodegas y ubicaciones.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.transfer", "Traslados", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.TransferDispatch,
            "Despachar traslados",
            "Permite despachar un traslado y sacar la mercancía de su ubicación de origen.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.transfer", "Traslados", "dispatch"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.ReceiptPerform,
            "Recibir mercancía",
            "Permite registrar la recepción de mercancía en la bodega.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.receipt", "Recepción de mercancía", "perform"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.ReceiptManage,
            "Gestionar recepciones",
            "Permite abrir, iniciar, confirmar y descartar una recepción de mercancía. Contar es del permiso de recibir mercancía.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.receipt", "Recepción de mercancía", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.PutawayPerform,
            "Ubicar mercancía recibida",
            "Permite llevar la mercancía recibida a su ubicación de almacenamiento.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.putaway", "Ubicación de mercancía", "perform"),
        });
        // T6 §6.5 (V-8): los atributos de `wms.putaway.perform`, riesgo incluido.
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.PickPerform,
            "Recoger pedidos (picking)",
            "Permite tomar del bin y entregar en empaque los pedidos de salida.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.pick", "Picking de pedidos", "perform"),
        });
        // T7 §6.5: copia de `wms.pick.perform`, riesgo incluido.
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.PackPerform,
            "Empacar y alistar pedidos",
            "Permite verificar y empacar en placas los pedidos de salida y llevarlas al carril de despacho.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.pack", "Empaque de pedidos", "perform"),
        });
        // T7 §6.5: despachar, mismo riesgo que empacar.
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.ShipmentDispatch,
            "Despachar pedidos",
            "Permite despachar las placas de un pedido de salida empacado y registrar su salida de la bodega.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.shipment", "Despacho de pedidos", "dispatch"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.DiscrepancyResolve,
            "Resolver discrepancias de recepción",
            "Permite resolver las diferencias entre lo pedido y lo recibido.",
            "Bodegas",
            "high",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.discrepancy", "Discrepancias de recepción", "resolve"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.CountPerform,
            "Contar inventario",
            "Permite registrar los conteos físicos de una ubicación.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.count", "Conteos", "perform"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.CountApprove,
            "Aprobar conteos",
            "Permite aprobar los conteos, que ajustan las existencias a lo contado.",
            "Bodegas",
            "high",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.count", "Conteos", "approve"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.TaskManage,
            "Supervisar tareas de bodega",
            "Permite crear, asignar, priorizar y cancelar las tareas de los operarios de bodega.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.task", "Tareas de bodega", "manage"),
        });
        // Riesgo alto: son datos del rendimiento de personas con nombre (spec 2026-12-02 de productividad del supervisor §8.1).
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.ProductivityRead,
            "Ver la productividad de los operarios",
            "Permite ver las cifras de trabajo de cada operario de bodega: tareas, líneas por hora, tiempo trabajado y pausas.",
            "Bodegas",
            "high",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.productivity", "Productividad de operarios", "read"),
        });
        // Spec 2026-12-07 (perfil operativo, D3 aprobado por el owner): ver y configurar el perfil operativo de la bodega.
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.IntelligenceRead,
            "Ver el perfil operativo de las bodegas",
            "Permite ver cómo está configurada la operación de cada bodega y las cifras que QEP calcula de su historial.",
            "Bodegas",
            "low",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.intelligence", "Inteligencia de bodega", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.IntelligenceManage,
            "Configurar el perfil operativo de las bodegas",
            "Permite guardar y activar versiones del perfil operativo de cada bodega.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.intelligence", "Inteligencia de bodega", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.InventoryEventsManage,
            "Gestionar eventos de inventario detenidos",
            "Permite ver los eventos de inventario que dejaron de aplicarse, reintentarlos o descartarlos (descartar deja su inventario sin aplicar).",
            "Bodegas",
            "high",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.inventory_event", "Eventos de inventario detenidos", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            WmsPermissions.OutboundManage,
            "Gestionar pedidos de salida",
            "Permite liberar, asignar y cancelar los pedidos de salida de la bodega y decidir por fuente si se liberan y asignan solos.",
            "Bodegas",
            "medium",
            RequiredModules: [ModuleKeys.Wms])
        {
            Shape = new("wms.outbound", "Pedidos de salida", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Wms: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddWmsModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddWmsModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec WMS 2026-10-31 §11.5: la otra mitad de los dieciséis permisos wms.*; sin ellas el síntoma es 500, no 403.
            .AddPolicy(
                WmsPermissions.WarehouseManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.WarehouseManage))
            .AddPolicy(
                WmsPermissions.OwnerManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.OwnerManage))
            .AddPolicy(
                WmsPermissions.ProfileManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.ProfileManage))
            .AddPolicy(
                WmsPermissions.DocumentRead,
                policy => AddPermissionRequirement(policy, WmsPermissions.DocumentRead))
            .AddPolicy(
                WmsPermissions.StockRead,
                policy => AddPermissionRequirement(policy, WmsPermissions.StockRead))
            .AddPolicy(
                WmsPermissions.StockExport,
                policy => AddPermissionRequirement(policy, WmsPermissions.StockExport))
            .AddPolicy(
                WmsPermissions.AdjustmentPropose,
                policy => AddPermissionRequirement(policy, WmsPermissions.AdjustmentPropose))
            .AddPolicy(
                WmsPermissions.AdjustmentApprove,
                policy => AddPermissionRequirement(policy, WmsPermissions.AdjustmentApprove))
            .AddPolicy(
                WmsPermissions.PurchaseOrderManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.PurchaseOrderManage))
            .AddPolicy(
                WmsPermissions.TransferManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.TransferManage))
            .AddPolicy(
                WmsPermissions.TransferDispatch,
                policy => AddPermissionRequirement(policy, WmsPermissions.TransferDispatch))
            .AddPolicy(
                WmsPermissions.ReceiptPerform,
                policy => AddPermissionRequirement(policy, WmsPermissions.ReceiptPerform))
            .AddPolicy(
                WmsPermissions.ReceiptManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.ReceiptManage))
            .AddPolicy(
                WmsPermissions.PutawayPerform,
                policy => AddPermissionRequirement(policy, WmsPermissions.PutawayPerform))
            .AddPolicy(
                WmsPermissions.PickPerform,
                policy => AddPermissionRequirement(policy, WmsPermissions.PickPerform))
            .AddPolicy(
                WmsPermissions.PackPerform,
                policy => AddPermissionRequirement(policy, WmsPermissions.PackPerform))
            .AddPolicy(
                WmsPermissions.ShipmentDispatch,
                policy => AddPermissionRequirement(policy, WmsPermissions.ShipmentDispatch))
            .AddPolicy(
                WmsPermissions.DiscrepancyResolve,
                policy => AddPermissionRequirement(policy, WmsPermissions.DiscrepancyResolve))
            .AddPolicy(
                WmsPermissions.CountPerform,
                policy => AddPermissionRequirement(policy, WmsPermissions.CountPerform))
            .AddPolicy(
                WmsPermissions.CountApprove,
                policy => AddPermissionRequirement(policy, WmsPermissions.CountApprove))
            .AddPolicy(
                WmsPermissions.TaskManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.TaskManage))
            .AddPolicy(
                WmsPermissions.ProductivityRead,
                policy => AddPermissionRequirement(policy, WmsPermissions.ProductivityRead))
            // Spec 2026-12-07 (perfil operativo). Sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                WmsPermissions.IntelligenceRead,
                policy => AddPermissionRequirement(policy, WmsPermissions.IntelligenceRead))
            .AddPolicy(
                WmsPermissions.IntelligenceManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.IntelligenceManage))
            .AddPolicy(
                WmsPermissions.InventoryEventsManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.InventoryEventsManage))
            // Sin esta política, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                WmsPermissions.OutboundManage,
                policy => AddPermissionRequirement(policy, WmsPermissions.OutboundManage));
}
