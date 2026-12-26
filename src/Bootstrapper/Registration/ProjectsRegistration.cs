using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using ProjectsPermissions = Modules.Projects.Application.ProjectsPermissions;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Projects en el composition root (spec 2026-12-15, rebanada 1). `AddQepPlatform` llama cada método en el orden
/// que fija su propio comentario.
/// </summary>
internal static class ProjectsRegistration
{
    /// <summary>Casos de uso y validadores de Projects, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddProjectsModule(this IServiceCollection services)
    {
        // Spec 2026-12-15 (proyectos, rebanada 1). A mano y con ruta completa, como Loans: un handler olvidado responde 500.
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.ListProjectRolesQuery, IReadOnlyList<Modules.Projects.Application.ProjectRoleDto>>,
            Modules.Projects.Application.ListProjectRolesHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.ReplaceProjectRolesCommand, IReadOnlyList<Modules.Projects.Application.ProjectRoleDto>>,
            Modules.Projects.Application.ReplaceProjectRolesHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.ListProjectRoleCostsQuery, IReadOnlyList<Modules.Projects.Application.ProjectRoleCostDto>>,
            Modules.Projects.Application.ListProjectRoleCostsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.SetProjectRoleCostCommand, Modules.Projects.Application.ProjectRoleCostDto>,
            Modules.Projects.Application.SetProjectRoleCostHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.GetProjectProfitabilityQuery, Modules.Projects.Application.ProjectProfitabilityDto>,
            Modules.Projects.Application.GetProjectProfitabilityHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.ListServiceTypesQuery, IReadOnlyList<Modules.Projects.Application.ServiceTypeDto>>,
            Modules.Projects.Application.ListServiceTypesHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.CreateServiceTypeCommand, Modules.Projects.Application.ServiceTypeDto>,
            Modules.Projects.Application.CreateServiceTypeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.UpdateServiceTypeCommand, Modules.Projects.Application.ServiceTypeDto>,
            Modules.Projects.Application.UpdateServiceTypeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.ArchiveServiceTypeCommand, Modules.Projects.Application.ServiceTypeDto>,
            Modules.Projects.Application.ArchiveServiceTypeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.RestoreServiceTypeCommand, Modules.Projects.Application.ServiceTypeDto>,
            Modules.Projects.Application.RestoreServiceTypeHandler>();
        // Lo comparten los handlers de tipos de servicio: la variante de servicio y el armado del DTO en lote.
        services.AddScoped<Modules.Projects.Application.ServiceVariantResolver>();
        services.AddScoped<Modules.Projects.Application.ServiceTypeComposer>();
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.ListScopeTemplatesQuery, IReadOnlyList<Modules.Projects.Application.ScopeTemplateSummaryDto>>,
            Modules.Projects.Application.ListScopeTemplatesHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.GetScopeTemplateQuery, Modules.Projects.Application.ScopeTemplateDto>,
            Modules.Projects.Application.GetScopeTemplateHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.CreateScopeTemplateCommand, Modules.Projects.Application.ScopeTemplateDto>,
            Modules.Projects.Application.CreateScopeTemplateHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.UpdateScopeTemplateCommand, Modules.Projects.Application.ScopeTemplateDto>,
            Modules.Projects.Application.UpdateScopeTemplateHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.DeleteScopeTemplateCommand, bool>,
            Modules.Projects.Application.DeleteScopeTemplateHandler>();
        // Lo comparte crear y editar plantillas: cada roleId de las estimaciones es un rol del tenant.
        services.AddScoped<Modules.Projects.Application.ScopeTemplateRoles>();
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.ListProjectsQuery, Modules.Projects.Application.ProjectListDto>,
            Modules.Projects.Application.ListProjectsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.GetProjectQuery, Modules.Projects.Application.ProjectBoardDto>,
            Modules.Projects.Application.GetProjectHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.GetProjectQuotedScopeQuery, Modules.Projects.Application.QuotedScopeDto>,
            Modules.Projects.Application.GetProjectQuotedScopeHandler>();
        // Spec 2026-12-25 (tarjeta 782): la lectura del cronograma.
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.GetProjectScheduleQuery, Modules.Projects.Application.ProjectScheduleDto>,
            Modules.Projects.Application.GetProjectScheduleHandler>();
        // El cronograma lo arma el mismo compositor al leerlo y al guardarlo (tarjeta 784).
        services.AddScoped<Modules.Projects.Application.ProjectScheduleComposer>();
        // Tarjeta 784: varias fechas del cronograma en un solo guardado.
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.SaveProjectScheduleCommand, Modules.Projects.Application.ProjectScheduleDto>,
            Modules.Projects.Application.SaveProjectScheduleHandler>();
        // Tarjeta 784: proponer las fechas de las historias sin fechas.
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.SuggestProjectScheduleQuery, Modules.Projects.Application.ProjectScheduleSuggestionDto>,
            Modules.Projects.Application.SuggestProjectScheduleHandler>();
        // Tarjeta 788: fijar la línea base del cronograma.
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.SetScheduleBaselineCommand, Modules.Projects.Application.ProjectScheduleDto>,
            Modules.Projects.Application.SetScheduleBaselineHandler>();
        // Tarjeta 786: la vista previa del corrimiento. Reutiliza el validador del PUT del cronograma.
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.PreviewProjectScheduleQuery, Modules.Projects.Application.ProjectSchedulePreviewDto>,
            Modules.Projects.Application.PreviewProjectScheduleHandler>();
        // Tarjeta 786: las dependencias de una historia. El validador lo recoge AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.SetStoryDependenciesCommand, Modules.Projects.Application.ProjectScheduleDto>,
            Modules.Projects.Application.SetStoryDependenciesHandler>();
        // Spec 2026-12-22 (tarjeta 631): el plan de cobro, con permiso propio.
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.GetProjectBillingQuery, Modules.Projects.Application.ProjectBillingDto>,
            Modules.Projects.Application.GetProjectBillingHandler>();
        // Spec 2026-12-23 (tarjeta 650): los ajustes de cobro. El compositor del plan lo comparten leer el plan y guardar los ajustes.
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.UpdateProjectBillingSettingsCommand, Modules.Projects.Application.ProjectBillingDto>,
            Modules.Projects.Application.UpdateProjectBillingSettingsHandler>();
        services.AddScoped<Modules.Projects.Application.ProjectBillingComposer>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.CreateProjectChargeDraftCommand, Modules.Projects.Application.ProjectChargeDetailDto>,
            Modules.Projects.Application.CreateProjectChargeDraftHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.GetProjectChargeQuery, Modules.Projects.Application.ProjectChargeDetailDto>,
            Modules.Projects.Application.GetProjectChargeHandler>();
        // El borrador no guarda montos: lo comparten el plan de cobro y el detalle.
        services.AddScoped<Modules.Projects.Application.ProjectChargeDraftReader>();
        services.AddScoped<Modules.Projects.Application.ProjectChargeDetailComposer>();
        // Spec 2026-12-23 (tarjeta 651): las escrituras del borrador.
        services.AddScoped<Modules.Projects.Application.ProjectChargeDraftWriter>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.SetProjectChargeLinesCommand, Modules.Projects.Application.ProjectChargeDetailDto>,
            Modules.Projects.Application.SetProjectChargeLinesHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.ConfirmProjectChargeCommand, Modules.Projects.Application.ProjectChargeDetailDto>,
            Modules.Projects.Application.ConfirmProjectChargeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.DeleteProjectChargeDraftCommand, Modules.Projects.Application.ProjectBillingDto>,
            Modules.Projects.Application.DeleteProjectChargeDraftHandler>();
        // Spec 2026-12-22 (tarjeta 645): el equipo del proyecto con el rol y la tarifa de cada persona. El compositor lo comparten leer y guardar.
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.GetProjectTeamQuery, Modules.Projects.Application.ProjectTeamDto>,
            Modules.Projects.Application.GetProjectTeamHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.ReplaceProjectTeamCommand, Modules.Projects.Application.ProjectTeamDto>,
            Modules.Projects.Application.ReplaceProjectTeamHandler>();
        services.AddScoped<Modules.Projects.Application.ProjectTeamComposer>();
        // Spec 2026-12-22 (tarjeta 633): marcar un hito o el soporte como cobrable. Lo comparten los casos de uso de cobros: el plan de un proyecto
        // (en blanco o congelado), el cobro armado para la pantalla y quien lo escribe bajo el candado del consecutivo.
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.ChargeProjectMilestoneCommand, Modules.Projects.Application.ProjectChargeDto>,
            Modules.Projects.Application.ChargeProjectMilestoneHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.ChargeProjectSupportCommand, Modules.Projects.Application.ProjectChargeDto>,
            Modules.Projects.Application.ChargeProjectSupportHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.VoidProjectMilestoneCommand, Modules.Projects.Application.ProjectChargeDto>,
            Modules.Projects.Application.VoidProjectMilestoneHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.VoidProjectChargeCommand, Modules.Projects.Application.ProjectChargeDto>,
            Modules.Projects.Application.VoidProjectChargeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.GenerateProjectPreInvoiceCommand, Modules.Projects.Application.ProjectChargeDto>,
            Modules.Projects.Application.GenerateProjectPreInvoiceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.RespondProjectPreInvoiceCommand, Modules.Projects.Application.ProjectChargeDto>,
            Modules.Projects.Application.RespondProjectPreInvoiceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.VoidProjectPreInvoiceCommand, Modules.Projects.Application.ProjectChargeDto>,
            Modules.Projects.Application.VoidProjectPreInvoiceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.SendProjectPreInvoiceCommand, Modules.Projects.Application.ProjectChargeDto>,
            Modules.Projects.Application.SendProjectPreInvoiceHandler>();
        // Spec 2026-12-22 (tarjeta 635): la factura hecha por fuera y el pago de un cobro, con el mismo escritor que anular.
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.SetProjectChargeInvoiceCommand, Modules.Projects.Application.ProjectChargeDto>,
            Modules.Projects.Application.SetProjectChargeInvoiceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.RemoveProjectChargeInvoiceCommand, Modules.Projects.Application.ProjectChargeDto>,
            Modules.Projects.Application.RemoveProjectChargeInvoiceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.SetProjectChargePaymentCommand, Modules.Projects.Application.ProjectChargeDto>,
            Modules.Projects.Application.SetProjectChargePaymentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.RemoveProjectChargePaymentCommand, Modules.Projects.Application.ProjectChargeDto>,
            Modules.Projects.Application.RemoveProjectChargePaymentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.WaiveProjectAdvanceCommand, bool>,
            Modules.Projects.Application.WaiveProjectAdvanceHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.ListClientPurchaseOrdersQuery, IReadOnlyList<Modules.Projects.Application.ClientPurchaseOrderDto>>,
            Modules.Projects.Application.ListClientPurchaseOrdersHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.GetClientPurchaseOrderDownloadQuery, Modules.Projects.Application.ClientPurchaseOrderDownloadDto>,
            Modules.Projects.Application.GetClientPurchaseOrderDownloadHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.OpenClientPurchaseOrderUploadCommand, Modules.Projects.Application.ClientPurchaseOrderUploadSessionDto>,
            Modules.Projects.Application.OpenClientPurchaseOrderUploadHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.CreateClientPurchaseOrderCommand, Modules.Projects.Application.ClientPurchaseOrderDto>,
            Modules.Projects.Application.CreateClientPurchaseOrderHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.VoidClientPurchaseOrderCommand, Modules.Projects.Application.ClientPurchaseOrderDto>,
            Modules.Projects.Application.VoidClientPurchaseOrderHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.SetProjectChargePurchaseOrderCommand, Modules.Projects.Application.ProjectChargeDto>,
            Modules.Projects.Application.SetProjectChargePurchaseOrderHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.CreateOutOfScopeChargeCommand, Modules.Projects.Application.ProjectChargeDetailDto>,
            Modules.Projects.Application.CreateOutOfScopeChargeHandler>();
        services.AddScoped<Modules.Projects.Application.ProjectBillingPlanReader>();
        services.AddScoped<Modules.Projects.Application.ProjectAdvanceReader>();
        // Spec 2026-12-22 (tarjeta 640): qué hitos por fecha ya vencieron y nadie ha tocado, para el proceso que los deja cobrables.
        services.AddScoped<Modules.Projects.Application.ProjectDueMilestoneReader>();
        services.AddScoped<Modules.Projects.Application.ProjectDueCutReader>();
        // Tarjeta 806: qué plazos de soporte están por vencer, para el proceso que los avisa.
        services.AddScoped<Modules.Projects.Application.ProjectSupportEndingReader>();
        services.AddScoped<Modules.Projects.Application.ProjectChargeComposer>();
        services.AddScoped<Modules.Projects.Application.ProjectChargeWriter>();
        services.AddScoped<Modules.Projects.Application.ProjectPreInvoiceGenerator>();
        services.AddScoped<Modules.Projects.Application.ProjectInvoiceGateReader>();
        services.AddScoped<Modules.Projects.Application.IProjectChargeElectronicInvoices, ProjectChargeElectronicInvoices>();
        // Tarjeta 676: el cobro visto por un facturador (lo lee el adaptador de Facturación electrónica).
        services.AddScoped<Modules.Projects.Application.IProjectChargeInvoicing, Modules.Projects.Application.ProjectChargeInvoicing>();
        services.AddScoped<Modules.Projects.Application.IProjectChargeElectronicInvoicing, Modules.Projects.Application.ProjectChargeElectronicInvoicing>();
        services.AddScoped<Modules.Projects.Application.ClientPurchaseOrderWriter>();
        services.AddScoped<Modules.Projects.Application.IClientPurchaseOrderFiles, ClientPurchaseOrderFiles>();
        // Spec 2026-12-23 (tarjeta 660): el PDF de la prefactura.
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.GetProjectPreInvoicePdfQuery, Modules.Projects.Application.ProjectPreInvoicePdfFile>,
            Modules.Projects.Application.GetProjectPreInvoicePdfHandler>();
        services.AddScoped<Modules.Projects.Application.ProjectPreInvoiceDocumentBuilder>();
        services.AddScoped<Modules.Projects.Application.ProjectPreInvoiceDocumentReader>();
        // La página pública de la prefactura (tarjeta 662): sin sesión, la llave es el token.
        services.AddScoped<Modules.Projects.Application.PublicProjectPreInvoices>();
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.LookupPublicProjectPreInvoiceQuery, Modules.Projects.Application.PublicProjectPreInvoiceDto>,
            Modules.Projects.Application.LookupPublicProjectPreInvoiceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.AcceptPublicProjectPreInvoiceCommand, Modules.Projects.Application.PublicProjectPreInvoiceDto>,
            Modules.Projects.Application.AcceptPublicProjectPreInvoiceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.RequestPublicProjectPreInvoiceChangesCommand, Modules.Projects.Application.PublicProjectPreInvoiceDto>,
            Modules.Projects.Application.RequestPublicProjectPreInvoiceChangesHandler>();
        services.AddScoped<Modules.Projects.Application.ProjectPreInvoiceSender>();
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.ListProjectMembersQuery, IReadOnlyList<Modules.Projects.Application.ProjectMemberDto>>,
            Modules.Projects.Application.ListProjectMembersHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.GetProjectQuotationPreviewQuery, Modules.Projects.Application.ProjectPreviewDto>,
            Modules.Projects.Application.GetProjectQuotationPreviewHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.CreateProjectFromQuotationCommand, Modules.Projects.Application.ProjectBoardDto>,
            Modules.Projects.Application.CreateProjectFromQuotationHandler>();
        // Spec 2026-12-19 (detalle, edición y movimiento de historias).
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.GetProjectStoryQuery, Modules.Projects.Application.ProjectStoryResult>,
            Modules.Projects.Application.GetProjectStoryHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.UpdateProjectStoryCommand, Modules.Projects.Application.ProjectStoryResult>,
            Modules.Projects.Application.UpdateProjectStoryHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.MoveProjectStoryCommand, Modules.Projects.Application.ProjectStoryResult>,
            Modules.Projects.Application.MoveProjectStoryHandler>();
        // Spec 2026-12-19 (historia nueva fuera del alcance, borrar y épicas).
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.CreateProjectStoryCommand, Modules.Projects.Application.ProjectStoryResult>,
            Modules.Projects.Application.CreateProjectStoryHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.DeleteProjectStoryCommand, Modules.Projects.Application.ProjectBoardDto>,
            Modules.Projects.Application.DeleteProjectStoryHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.CreateProjectEpicCommand, Modules.Projects.Application.ProjectBoardDto>,
            Modules.Projects.Application.CreateProjectEpicHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.AddProjectOptionalPhaseCommand, Modules.Projects.Application.ProjectBoardDto>,
            Modules.Projects.Application.AddProjectOptionalPhaseHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.RecordEpicDeliveryCommand, Modules.Projects.Application.ProjectBoardDto>,
            Modules.Projects.Application.RecordEpicDeliveryHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.RevertEpicDeliveryCommand, Modules.Projects.Application.ProjectBoardDto>,
            Modules.Projects.Application.RevertEpicDeliveryHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.UpdateProjectCommand, Modules.Projects.Application.ProjectBoardDto>,
            Modules.Projects.Application.UpdateProjectHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.PauseProjectCommand, Modules.Projects.Application.ProjectBoardDto>,
            Modules.Projects.Application.PauseProjectHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.ResumeProjectCommand, Modules.Projects.Application.ProjectBoardDto>,
            Modules.Projects.Application.ResumeProjectHandler>();
        // Tarjeta 804: cerrar, cancelar y reabrir. Los validadores los recoge AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.CloseProjectCommand, Modules.Projects.Application.ProjectBoardDto>,
            Modules.Projects.Application.CloseProjectHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.CancelProjectCommand, Modules.Projects.Application.ProjectBoardDto>,
            Modules.Projects.Application.CancelProjectHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.ReopenProjectCommand, Modules.Projects.Application.ProjectBoardDto>,
            Modules.Projects.Application.ReopenProjectHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.RenameProjectEpicCommand, Modules.Projects.Application.ProjectBoardDto>,
            Modules.Projects.Application.RenameProjectEpicHandler>();
        // Spec 2026-12-19 (proyecto en blanco): el alta sin cotización. El validador lo recoge AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.CreateBlankProjectCommand, Modules.Projects.Application.ProjectBoardDto>,
            Modules.Projects.Application.CreateBlankProjectHandler>();
        // Spec 2026-12-20 (cronómetro y registro de tiempo): los siete casos de uso, a mano y con la ruta completa (uno olvidado responde 500).
        // El validador del cuerpo lo recoge AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.GetMyTimerQuery, Modules.Projects.Application.RunningTimerDto?>,
            Modules.Projects.Application.GetMyTimerHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.StartStoryTimerCommand, Modules.Projects.Application.RunningTimerDto>,
            Modules.Projects.Application.StartStoryTimerHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.StopMyTimerCommand, Modules.Projects.Application.StoppedTimerDto?>,
            Modules.Projects.Application.StopMyTimerHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.ListStoryTimeEntriesQuery, Modules.Projects.Application.TimeEntryListDto>,
            Modules.Projects.Application.ListStoryTimeEntriesHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.LogTimeEntryCommand, Modules.Projects.Application.TimeEntryListDto>,
            Modules.Projects.Application.LogTimeEntryHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.UpdateTimeEntryCommand, Modules.Projects.Application.TimeEntryListDto>,
            Modules.Projects.Application.UpdateTimeEntryHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.DeleteTimeEntryCommand, Modules.Projects.Application.TimeEntryListDto>,
            Modules.Projects.Application.DeleteTimeEntryHandler>();
        // Tarjeta 647: las horas del proyecto con su estado de cobro y apartarlas del cobro. El cargador de tarifas lo comparte el valor de las horas.
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.ListProjectTimeEntriesQuery, Modules.Projects.Application.ProjectTimeEntryPageDto>,
            Modules.Projects.Application.ListProjectTimeEntriesHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Projects.Application.SetTimeEntriesBillableCommand, bool>,
            Modules.Projects.Application.SetTimeEntriesBillableHandler>();
        services.AddScoped<Modules.Projects.Application.ProjectMemberRatesLoader>();
        // Tarjeta 648: las horas sin cobrar de todos los proyectos por lo ejecutado.
        services.AddScoped<
            IQueryHandler<Modules.Projects.Application.ListUnbilledTimeQuery, Modules.Projects.Application.UnbilledTimeDto>,
            Modules.Projects.Application.ListUnbilledTimeHandler>();
        // Tarjeta 790: lo comparten los caminos que cambian los minutos o el estimado; guarda y avisa bajo el candado del proyecto.
        services.AddScoped<Modules.Projects.Application.ProjectHoursWriter>();
        // Tarjeta 806: el único que marca y publica el aviso del plazo de soporte; lo usan el cierre y el barrido.
        services.AddScoped<Modules.Projects.Application.ProjectSupportNoticeWriter>();
        // Lo comparten leer, registrar, editar y borrar: la lista de registros con los nombres resueltos y canEdit.
        services.AddScoped<Modules.Projects.Application.TimeEntryListComposer>();
        // Lo comparten leer, editar y mover una historia: el detalle con los nombres resueltos.
        services.AddScoped<Modules.Projects.Application.ProjectStoryDetailComposer>();
        // La membresía activa de quien llama, una vez por request: es el actor de la actividad.
        services.AddScoped<Modules.Projects.Application.ProjectsCaller>();
        // Lo comparten crear y leer el tablero: el DTO del proyecto con los nombres resueltos.
        services.AddScoped<Modules.Projects.Application.ProjectBoardComposer>();
        // Lo comparten la vista previa y la creación: la cotización existe, está aprobada y no tiene proyecto.
        services.AddScoped<Modules.Projects.Application.ProjectQuotationGate>();
        services.AddValidatorsFromAssemblyContaining<Modules.Projects.Application.ReplaceProjectRolesValidator>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Projects: conectan el módulo con el catálogo y con Siigo, que Projects no ve.</summary>
    internal static IServiceCollection AddProjectsModuleAdapters(this IServiceCollection services)
    {
        services.AddScoped<Modules.Projects.Application.IProjectsCatalogLookup, ProjectsCatalogLookup>();
        services.AddScoped<Modules.Projects.Application.IProjectsSiigoCodes, ProjectsSiigoCodes>();
        // Spec 2026-12-15 §2 (D-17): la columna «cotizaciones» de la tabla de roles la cuenta Quotations (Projects no lo referencia).
        services.AddScoped<Modules.Projects.Application.IProjectRoleQuotationCounts, ProjectRoleQuotationCounts>();
        // Spec 2026-12-19: quién puede ser responsable de un proyecto o trabajar su tablero sale de los roles (Tenancy y Authorization).
        services.AddScoped<Modules.Projects.Application.IProjectsMemberDirectory, ProjectsMemberDirectory>();
        // Spec 2026-12-19: Projects lee la cotización aprobada por un puerto propio; el adaptador no decide nada ni copia precios.
        services.AddScoped<Modules.Projects.Application.IProjectsQuotationSource, ProjectsQuotationSource>();
        // Spec 2026-12-19 (proyecto en blanco): el cliente del proyecto se lee por un puerto propio; el adaptador no decide nada.
        services.AddScoped<Modules.Projects.Application.IProjectsCustomerLookup, ProjectsCustomerLookup>();
        // Spec 2026-12-22 (tarjeta 631): el plan de cobro congelado se lee por un puerto propio; el adaptador no calcula ni decide nada.
        services.AddScoped<Modules.Projects.Application.IProjectsBillingPlanSource, ProjectsBillingPlanSource>();
        // Spec 2026-12-23 (tarjeta 650): la empresa que factura y sus cuentas; el adaptador no decide nada.
        services.AddScoped<Modules.Projects.Application.IProjectsCompanyLookup, ProjectsCompanyLookup>();
        // Spec 2026-12-23 (tarjeta 660): el PDF de la prefactura sale por `qcode-pdf` con el destino de Cotizaciones, y su logo.
        services.AddScoped<Modules.Projects.Application.IProjectsPdfGateway, ProjectsPdfGateway>();
        services.AddScoped<Modules.Projects.Application.IProjectsTenantLogo, ProjectsTenantLogo>();
        // Spec 2026-12-23 (tarjeta 659): el correo de la prefactura y la dirección de su página, sobre Notifications.
        services.AddScoped<Modules.Projects.Application.IProjectPreInvoiceEmail, ProjectPreInvoiceEmailSender>();
        services.AddScoped<Modules.Projects.Application.IProjectPreInvoiceUrls, ProjectPreInvoiceUrls>();
        services.AddScoped<Modules.Projects.Application.IProjectsPublicLogo, ProjectsPublicLogo>();
        // Spec 2026-12-25 (tarjeta 782): los días no laborables del cronograma salen del calendario de Soporte, por un puerto propio.
        services.AddScoped<Modules.Projects.Application.IProjectsWorkCalendar, ProjectsWorkCalendar>();
        return services;
    }

    /// <summary>Los permisos de Projects, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddProjectsModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-12-15 §2: de núcleo (RequiredModules vacío) y no [projects], como Ai y Pipeline: con [projects] el 403 con el módulo
        // apagado saldría authorization.denied y el contrato pide tenancy.module_not_enabled. OfferedWith lo declara el catálogo de roles
        // (EveryCorePermissionOutsideThePlatformDeclaresItsCapability); la capacidad la revisa cada handler.
        services.AddSingleton(new PermissionDefinition(
            ProjectsPermissions.Read,
            "Ver proyectos",
            "Permite ver los roles, los tipos de servicio y las plantillas de alcance de proyectos, sin las tarifas.",
            "Proyectos",
            "low",
            RequiredModules: [])
        {
            Shape = new("projects.project", "Proyectos", "read"),
            OfferedWith = [ModuleKeys.Projects],
        });
        services.AddSingleton(new PermissionDefinition(
            ProjectsPermissions.Manage,
            "Gestionar proyectos",
            "Permite configurar los roles con su tarifa, los tipos de servicio y las plantillas de alcance de proyectos.",
            "Proyectos",
            "medium",
            RequiredModules: [])
        {
            Shape = new("projects.project", "Proyectos", "manage"),
            OfferedWith = [ModuleKeys.Projects],
        });
        // Spec 2026-12-19 (entrega 2, rebanada 1): de núcleo como los otros dos. Conceder el permiso a otro rol pasa por el techo de
        // privilegios genérico; ninguna plantilla de rol lo lleva.
        services.AddSingleton(new PermissionDefinition(
            ProjectsPermissions.Work,
            "Trabajar el tablero",
            "Permite trabajar las historias del tablero de los proyectos y ser responsable de uno.",
            "Proyectos",
            "low",
            RequiredModules: [])
        {
            Shape = new("projects.project", "Proyectos", "work"),
            OfferedWith = [ModuleKeys.Projects],
        });
        // Spec 2026-12-22 (tarjeta 631, D-10 y D-11): de núcleo como los otros y de fábrica sólo en admin. Fila propia en la matriz:
        // projects.project/manage ya está ocupada y dos permisos no caben en una celda.
        services.AddSingleton(new PermissionDefinition(
            ProjectsPermissions.BillingManage,
            "Gestionar cobros de proyectos",
            "Permite ver y administrar los cobros, los costos y la rentabilidad de los proyectos.",
            "Proyectos",
            "medium",
            RequiredModules: [])
        {
            Shape = new("projects.billing", "Cobros de proyectos", "manage"),
            OfferedWith = [ModuleKeys.Projects],
        });
        return services;
    }

    /// <summary>Las políticas de Projects: una por permiso. La otra mitad de cada permiso de `AddProjectsModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddProjectsModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            .AddPolicy(
                ProjectsPermissions.Read,
                policy => AddPermissionRequirement(policy, ProjectsPermissions.Read))
            .AddPolicy(
                ProjectsPermissions.Manage,
                policy => AddPermissionRequirement(policy, ProjectsPermissions.Manage))
            .AddPolicy(
                ProjectsPermissions.Work,
                policy => AddPermissionRequirement(policy, ProjectsPermissions.Work))
            .AddPolicy(
                ProjectsPermissions.BillingManage,
                policy => AddPermissionRequirement(policy, ProjectsPermissions.BillingManage))
            // Spec 2026-12-20: editar o borrar un registro de tiempo acepta work o manage. No es un permiso: no se asigna a roles, se satisface
            // con uno de los dos. Sin esta política, RequireAuthorization no resuelve y la ruta responde 500.
            .AddPolicy(
                Modules.Projects.Application.ProjectsPolicies.TimeEntryWrite,
                policy => AddAnyPermissionRequirement(policy, ProjectsPermissions.Work, ProjectsPermissions.Manage));
}
