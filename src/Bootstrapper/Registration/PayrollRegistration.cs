using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Payroll.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Payroll en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class PayrollRegistration
{
    /// <summary>Casos de uso y validadores de Payroll, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddPayrollModule(this IServiceCollection services)
    {
        // Payroll, spec 2026-11-21. A mano y con ruta completa, como Hr: un handler olvidado responde 500.
        services.AddScoped<Modules.Payroll.Application.PayrollCompanies>();
        services.AddScoped<Modules.Payroll.Application.ConceptCatalog>();
        services.AddScoped<Modules.Payroll.Application.PayrollSettingsComposer>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.ListPayrollCompaniesQuery, IReadOnlyList<Modules.Payroll.Application.PayrollCompanyDto>>,
            Modules.Payroll.Application.ListPayrollCompaniesHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.GetPayrollSettingsQuery, Modules.Payroll.Application.PayrollSettingsDto>,
            Modules.Payroll.Application.GetPayrollSettingsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.UpdatePayrollSettingsCommand, Modules.Payroll.Application.PayrollSettingsDto>,
            Modules.Payroll.Application.UpdatePayrollSettingsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.CreateConceptCommand, Modules.Payroll.Application.PayrollConceptDto>,
            Modules.Payroll.Application.CreateConceptHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.UpdateConceptCommand, Modules.Payroll.Application.PayrollConceptDto>,
            Modules.Payroll.Application.UpdateConceptHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.ArchiveConceptCommand, Modules.Payroll.Application.PayrollConceptDto>,
            Modules.Payroll.Application.ArchiveConceptHandler>();
        // Períodos: el compositor y los actores los comparten todos los casos de uso del período.
        services.AddScoped<Modules.Payroll.Application.PeriodActors>();
        services.AddScoped<Modules.Payroll.Application.PeriodComposer>();
        services.AddScoped<Modules.Payroll.Application.PeriodOpener>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.EnsureCurrentPeriodsCommand, Modules.Payroll.Application.PayrollPeriodListDto>,
            Modules.Payroll.Application.EnsureCurrentPeriodsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.OpenNextPeriodCommand, Modules.Payroll.Application.PayrollPeriodListDto>,
            Modules.Payroll.Application.OpenNextPeriodHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.ListPeriodsQuery, Modules.Payroll.Application.PayrollPeriodListDto>,
            Modules.Payroll.Application.ListPeriodsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.GetPeriodQuery, Modules.Payroll.Application.PayrollPeriodDetailDto>,
            Modules.Payroll.Application.GetPeriodHandler>();
        services.AddScoped<Modules.Payroll.Application.PayrollEmployees>();
        services.AddScoped<Modules.Payroll.Application.RecurringAccumulation>();
        services.AddScoped<Modules.Payroll.Application.RecurringConceptComposer>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.GetPeriodEmployeeQuery, Modules.Payroll.Application.PayrollEmployeeDetailDto>,
            Modules.Payroll.Application.GetPeriodEmployeeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.UpdateEmployeeInputsCommand, Modules.Payroll.Application.PayrollEmployeeDetailDto>,
            Modules.Payroll.Application.UpdateEmployeeInputsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.ListRecurringConceptsQuery, IReadOnlyList<Modules.Payroll.Application.RecurringConceptDto>>,
            Modules.Payroll.Application.ListRecurringConceptsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.CreateRecurringConceptCommand, IReadOnlyList<Modules.Payroll.Application.RecurringConceptDto>>,
            Modules.Payroll.Application.CreateRecurringConceptHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.UpdateRecurringConceptCommand, IReadOnlyList<Modules.Payroll.Application.RecurringConceptDto>>,
            Modules.Payroll.Application.UpdateRecurringConceptHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.ToggleRecurringConceptCommand, IReadOnlyList<Modules.Payroll.Application.RecurringConceptDto>>,
            Modules.Payroll.Application.ToggleRecurringConceptHandler>();
        services.AddScoped<Modules.Payroll.Application.VacationInputBuilder>();
        services.AddScoped<Modules.Payroll.Application.VacationRules>();
        services.AddScoped<Modules.Payroll.Application.VacationComposer>();
        services.AddScoped<Modules.Payroll.Application.VacationLocks>();
        services.AddScoped<Modules.Payroll.Application.VacationRegistrar>();
        services.AddScoped<Modules.Payroll.Application.VacationPayments>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.CreateVacationCommand, IReadOnlyList<Modules.Payroll.Application.VacationDto>>,
            Modules.Payroll.Application.CreateVacationHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.UpdateVacationCommand, IReadOnlyList<Modules.Payroll.Application.VacationDto>>,
            Modules.Payroll.Application.UpdateVacationHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.DeleteVacationCommand, IReadOnlyList<Modules.Payroll.Application.VacationDto>>,
            Modules.Payroll.Application.DeleteVacationHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.ListVacationsQuery, IReadOnlyList<Modules.Payroll.Application.VacationDto>>,
            Modules.Payroll.Application.ListVacationsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.PreviewVacationQuery, Modules.Payroll.Application.VacationPreviewDto>,
            Modules.Payroll.Application.PreviewVacationHandler>();
        services.AddScoped<Modules.Payroll.Application.VacationBalanceComposer>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.GetEmployeeVacationBalanceQuery, Modules.Payroll.Application.EmployeeVacationBalanceDto>,
            Modules.Payroll.Application.GetEmployeeVacationBalanceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.UpdateVacationBalanceCommand, Modules.Payroll.Application.EmployeeVacationBalanceDto>,
            Modules.Payroll.Application.UpdateVacationBalanceHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.GetMyRequestsQuery, Modules.Payroll.Application.MyRequestsDto>,
            Modules.Payroll.Application.GetMyRequestsHandler>();
        // Solicitudes del empleado (spec 2026-12-14): la ficha de quien llama, las reglas y el compositor las comparten sus casos de uso.
        services.AddScoped<Modules.Payroll.Application.PayrollLinkedEmployees>();
        // Los avisos de las solicitudes al outbox (spec 2026-12-14): destinatarios por los puertos de Payroll, mensaje en la misma unidad de trabajo.
        services.AddScoped<Modules.Payroll.Application.LeaveRequestNotices>();
        // El Soporte de la incapacidad sobre Storage (spec 2026-12-14): Payroll no referencia Storage.
        services.AddScoped<Modules.Payroll.Application.ILeaveAttachmentStore, LeaveAttachmentStore>();
        services.AddScoped<Modules.Payroll.Application.LeaveRequestRules>();
        services.AddScoped<Modules.Payroll.Application.MyRequestsComposer>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.CreateLeaveRequestCommand, Modules.Payroll.Application.MyRequestsDto>,
            Modules.Payroll.Application.CreateLeaveRequestHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.OpenLeaveAttachmentUploadCommand, Modules.Payroll.Application.LeaveAttachmentUploadSessionDto>,
            Modules.Payroll.Application.OpenLeaveAttachmentUploadHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.GetMyLeaveAttachmentQuery, Modules.Payroll.Application.LeaveAttachmentDownloadDto>,
            Modules.Payroll.Application.GetMyLeaveAttachmentHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.GetLeaveAttachmentQuery, Modules.Payroll.Application.LeaveAttachmentDownloadDto>,
            Modules.Payroll.Application.GetLeaveAttachmentHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.PreviewLeaveRequestQuery, Modules.Payroll.Application.LeaveRequestPreviewDto>,
            Modules.Payroll.Application.PreviewLeaveRequestHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.CancelLeaveRequestCommand, Modules.Payroll.Application.MyRequestsDto>,
            Modules.Payroll.Application.CancelLeaveRequestHandler>();
        // Revisión de solicitudes (spec 2026-12-14).
        services.AddScoped<Modules.Payroll.Application.LeaveRequestReviewComposer>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.GetLeaveRequestInboxQuery, Modules.Payroll.Application.LeaveRequestInboxDto>,
            Modules.Payroll.Application.GetLeaveRequestInboxHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.GetLeaveRequestQuery, Modules.Payroll.Application.LeaveRequestDetailDto>,
            Modules.Payroll.Application.GetLeaveRequestHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.ApproveLeaveRequestCommand, Modules.Payroll.Application.LeaveRequestDetailDto>,
            Modules.Payroll.Application.ApproveLeaveRequestHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.RejectLeaveRequestCommand, Modules.Payroll.Application.LeaveRequestDetailDto>,
            Modules.Payroll.Application.RejectLeaveRequestHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.AnnulLeaveRequestCommand, Modules.Payroll.Application.LeaveRequestDetailDto>,
            Modules.Payroll.Application.AnnulLeaveRequestHandler>();
        services.AddScoped<Modules.Payroll.Application.AbsenceInputBuilder>();
        services.AddScoped<Modules.Payroll.Application.AbsenceRules>();
        services.AddScoped<Modules.Payroll.Application.AbsenceLocks>();
        services.AddScoped<Modules.Payroll.Application.AbsenceComposer>();
        services.AddScoped<Modules.Payroll.Application.AbsenceRegistrar>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.CreateAbsenceCommand, IReadOnlyList<Modules.Payroll.Application.AbsenceDto>>,
            Modules.Payroll.Application.CreateAbsenceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.UpdateAbsenceCommand, IReadOnlyList<Modules.Payroll.Application.AbsenceDto>>,
            Modules.Payroll.Application.UpdateAbsenceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.DeleteAbsenceCommand, IReadOnlyList<Modules.Payroll.Application.AbsenceDto>>,
            Modules.Payroll.Application.DeleteAbsenceHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.ListAbsencesQuery, IReadOnlyList<Modules.Payroll.Application.AbsenceDto>>,
            Modules.Payroll.Application.ListAbsencesHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.PreviewAbsenceQuery, Modules.Payroll.Application.AbsencePreviewDto>,
            Modules.Payroll.Application.PreviewAbsenceHandler>();
        services.AddScoped<Modules.Payroll.Application.LiquidationPlanner>();
        services.AddScoped<Modules.Payroll.Application.PeriodApprovals>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.LiquidatePeriodCommand, Modules.Payroll.Application.PayrollPeriodDetailDto>,
            Modules.Payroll.Application.LiquidatePeriodHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.ApprovePeriodCommand, Modules.Payroll.Application.PayrollPeriodDetailDto>,
            Modules.Payroll.Application.ApprovePeriodHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.ClosePeriodCommand, Modules.Payroll.Application.PayrollPeriodDetailDto>,
            Modules.Payroll.Application.ClosePeriodHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.ReopenPeriodCommand, Modules.Payroll.Application.PayrollPeriodDetailDto>,
            Modules.Payroll.Application.ReopenPeriodHandler>();
        services.AddScoped<Modules.Payroll.Application.InputsImportAnalyzer>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.GetInputsImportTemplateQuery, Modules.Payroll.Application.InputsImportTemplateFile>,
            Modules.Payroll.Application.GetInputsImportTemplateHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.PreviewInputsImportCommand, Modules.Payroll.Application.InputsImportPreviewDto>,
            Modules.Payroll.Application.PreviewInputsImportHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.ImportInputsCommand, Modules.Payroll.Application.PayrollPeriodDetailDto>,
            Modules.Payroll.Application.ImportInputsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.ExportPeriodQuery, Modules.Payroll.Application.PayrollExportFile>,
            Modules.Payroll.Application.ExportPeriodHandler>();
        services.AddScoped<Modules.Payroll.Application.BankFileSources>();
        services.AddScoped<
            IQueryHandler<Modules.Payroll.Application.PreviewBankFileQuery, Modules.Payroll.Application.PayrollBankFilePreviewDto>,
            Modules.Payroll.Application.PreviewBankFileHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Payroll.Application.GenerateBankFileCommand, Modules.Payroll.Application.PayrollBankFileDownload>,
            Modules.Payroll.Application.GenerateBankFileHandler>();
        // Payroll: igual que Hr, PayrollPermissions es estática y no sirve de argumento de tipo.
        services.AddValidatorsFromAssembly(typeof(PayrollPermissions).Assembly);
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Payroll: conectan el módulo con otros módulos o con el host, que Payroll no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddPayrollModuleAdapters(this IServiceCollection services)
    {
        // Payroll lee los valores legales de Hr por su propio puerto (PayrollLayerTests.NoPayrollLayerReferencesHr).
        services.AddScoped<Modules.Payroll.Application.IPayrollLegalValues, PayrollLegalValues>();
        // Empresas, empleados y contratos de Hr, y el nombre de quien actúa, también por puertos propios de Payroll.
        services.AddScoped<Modules.Payroll.Application.IPayrollHrDirectory, PayrollHrDirectory>();
        services.AddScoped<Modules.Payroll.Application.IPayrollHolidayCalendar, PayrollHolidayCalendar>();
        services.AddScoped<Modules.Payroll.Application.IPayrollMemberDirectory, PayrollMemberDirectory>();
        // La compañía que paga y sus cuentas, contra Companies: para el archivo plano del banco.
        services.AddScoped<Modules.Payroll.Application.IPayrollCompanyBanking, PayrollCompanyBanking>();
        return services;
    }

    /// <summary>Los permisos de Payroll, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddPayrollModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-11-21 (nómina): con [payroll], ModuleEntitlementMask quita el permiso al apagar el módulo y el editor de roles no lo
        // ofrece; la API responde un 403 pelado, sin tenancy.module_not_enabled. Todos ven plata: riesgo alto.
        services.AddSingleton(new PermissionDefinition(
            PayrollPermissions.PeriodRead,
            "Ver nómina",
            "Permite ver los períodos de nómina, la liquidación de cada empleado con su rastro de cálculo y exportar el resumen a Excel.",
            "Nómina",
            "high",
            RequiredModules: [ModuleKeys.Payroll])
        {
            Shape = new("payroll.period", "Períodos de nómina", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            PayrollPermissions.PeriodManage,
            "Liquidar nómina",
            "Permite abrir quincenas, registrar horas extras, ingresos y deducciones, liquidar, cerrar y reabrir.",
            "Nómina",
            "high",
            RequiredModules: [ModuleKeys.Payroll])
        {
            Shape = new("payroll.period", "Períodos de nómina", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            PayrollPermissions.PeriodApprove,
            "Aprobar nómina",
            "Permite aprobar una quincena liquidada y descargar su archivo plano para el banco.",
            "Nómina",
            "high",
            RequiredModules: [ModuleKeys.Payroll])
        {
            Shape = new("payroll.period", "Períodos de nómina", "approve"),
        });
        services.AddSingleton(new PermissionDefinition(
            PayrollPermissions.SettingsManage,
            "Configurar nómina",
            "Permite cambiar la configuración de nómina de cada empresa, sus conceptos y los conceptos recurrentes de cada empleado.",
            "Nómina",
            "high",
            RequiredModules: [ModuleKeys.Payroll])
        {
            Shape = new("payroll.settings", "Configuración de nómina", "manage"),
        });
        // Spec 2026-12-13: lo del propio empleado; no ve plata de nadie más.
        services.AddSingleton(new PermissionDefinition(
            PayrollPermissions.RequestOwn,
            "Pedir vacaciones e incapacidades",
            "Permite al empleado vinculado pedir sus vacaciones e incapacidades y ver las suyas.",
            "Nómina",
            "low",
            RequiredModules: [ModuleKeys.Payroll])
        {
            Shape = new("payroll.request", "Solicitudes del empleado", "use"),
        });
        // Spec 2026-12-13: RRHH carga saldos de cualquier empleado; de fábrica sólo admin.
        services.AddSingleton(new PermissionDefinition(
            PayrollPermissions.RequestManage,
            "Gestionar saldos y solicitudes",
            "Permite cargar el saldo inicial de vacaciones de un empleado y ver el de todos.",
            "Nómina",
            "medium",
            RequiredModules: [ModuleKeys.Payroll])
        {
            Shape = new("payroll.request", "Solicitudes del empleado", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Payroll: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddPayrollModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddPayrollModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec 2026-11-21 (nómina): sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                PayrollPermissions.PeriodRead,
                policy => AddPermissionRequirement(policy, PayrollPermissions.PeriodRead))
            .AddPolicy(
                PayrollPermissions.PeriodManage,
                policy => AddPermissionRequirement(policy, PayrollPermissions.PeriodManage))
            .AddPolicy(
                PayrollPermissions.PeriodApprove,
                policy => AddPermissionRequirement(policy, PayrollPermissions.PeriodApprove))
            .AddPolicy(
                PayrollPermissions.SettingsManage,
                policy => AddPermissionRequirement(policy, PayrollPermissions.SettingsManage))
            .AddPolicy(
                PayrollPermissions.RequestOwn,
                policy => AddPermissionRequirement(policy, PayrollPermissions.RequestOwn))
            .AddPolicy(
                PayrollPermissions.RequestManage,
                policy => AddPermissionRequirement(policy, PayrollPermissions.RequestManage))
            // Spec 2026-11-21 (nómina): leer empresas y configuración basta con ver períodos o con configurar; no es un permiso.
            .AddPolicy(
                PayrollPolicies.SettingsView,
                policy => AddAnyPermissionRequirement(policy, PayrollPermissions.PeriodRead, PayrollPermissions.SettingsManage));
}
