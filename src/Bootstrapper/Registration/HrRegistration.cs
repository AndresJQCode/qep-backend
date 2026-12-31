using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Hr.Application;
using Modules.Messaging.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Hr en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class HrRegistration
{
    /// <summary>Casos de uso y validadores de Hr, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddHrModule(this IServiceCollection services)
    {
        // Hr, spec 2026-11-20. A mano y con ruta completa, como Loans: un handler olvidado responde 500.
        services.AddScoped<SalaryRules>();
        services.AddScoped<
            IQueryHandler<GetSalaryRulesQuery, SalaryRulesDto>,
            GetSalaryRulesHandler>();
        // Lo que comparten los casos de uso de la configuración: empresas, «¿está lista?» y el armado de los DTO.
        services.AddScoped<Modules.Hr.Application.HrCompanyRefs>();
        services.AddScoped<Modules.Hr.Application.HrSetup>();
        services.AddScoped<Modules.Hr.Application.HrSettingsComposer>();
        services.AddScoped<
            IQueryHandler<Modules.Hr.Application.GetHrSettingsQuery, Modules.Hr.Application.HrSettingsDto>,
            Modules.Hr.Application.GetHrSettingsHandler>();
        // Hr, organigrama (tarjeta 963): los cargos, a cuál reporta cada uno y quién los ocupa, en una sola lectura.
        services.AddScoped<
            IQueryHandler<Modules.Hr.Application.GetOrgChartQuery, Modules.Hr.Application.OrgChartDto>,
            Modules.Hr.Application.GetOrgChartHandler>();
        // Hr, birthday notices (spec 2026-11-26): the setting of who receives the daily digest.
        services.AddScoped<Modules.Hr.Application.BirthdayNotices.BirthdayNoticesComposer>();
        services.AddScoped<
            IQueryHandler<Modules.Hr.Application.BirthdayNotices.GetBirthdayNoticesQuery, Modules.Hr.Application.BirthdayNotices.BirthdayNoticesDto>,
            Modules.Hr.Application.BirthdayNotices.GetBirthdayNoticesHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.BirthdayNotices.SaveBirthdayNoticesCommand, Modules.Hr.Application.BirthdayNotices.BirthdayNoticesDto>,
            Modules.Hr.Application.BirthdayNotices.SaveBirthdayNoticesHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.CreateSiteCommand, Modules.Hr.Application.SiteDto>,
            Modules.Hr.Application.CreateSiteHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.UpdateSiteCommand, Modules.Hr.Application.SiteDto>,
            Modules.Hr.Application.UpdateSiteHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.CreateWorkplaceCommand, Modules.Hr.Application.WorkplaceDto>,
            Modules.Hr.Application.CreateWorkplaceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.UpdateWorkplaceCommand, Modules.Hr.Application.WorkplaceDto>,
            Modules.Hr.Application.UpdateWorkplaceHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.CreateAreaCommand, Modules.Hr.Application.AreaDto>,
            Modules.Hr.Application.CreateAreaHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.UpdateAreaCommand, Modules.Hr.Application.AreaDto>,
            Modules.Hr.Application.UpdateAreaHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.CreatePositionCommand, Modules.Hr.Application.PositionDto>,
            Modules.Hr.Application.CreatePositionHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.UpdatePositionCommand, Modules.Hr.Application.PositionDto>,
            Modules.Hr.Application.UpdatePositionHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.MedicalExams.SetPositionExamFrequencyCommand, Modules.Hr.Application.PositionDto>,
            Modules.Hr.Application.MedicalExams.SetPositionExamFrequencyHandler>();
        // Exámenes médicos (spec 2026-11-23): lo que comparten las lecturas y escrituras, y un handler por ruta.
        services.AddScoped<Modules.Hr.Application.MedicalExams.EmployeeMedicalExamsComposer>();
        services.AddScoped<Modules.Hr.Application.MedicalExams.MedicalExamWrites>();
        services.AddScoped<
            IQueryHandler<Modules.Hr.Application.MedicalExams.GetEmployeeMedicalExamsQuery, Modules.Hr.Application.MedicalExams.EmployeeMedicalExamsDto>,
            Modules.Hr.Application.MedicalExams.GetEmployeeMedicalExamsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Hr.Application.MedicalExams.GetMedicalExamOverviewQuery, Modules.Hr.Application.MedicalExams.MedicalExamOverviewDto>,
            Modules.Hr.Application.MedicalExams.GetMedicalExamOverviewHandler>();
        services.AddScoped<Modules.Hr.Application.MedicalExams.MedicalExamImportAnalyzer>();
        services.AddScoped<
            IQueryHandler<Modules.Hr.Application.MedicalExams.GetMedicalExamImportTemplateQuery, Modules.Hr.Application.MedicalExams.MedicalExamImportTemplateFile>,
            Modules.Hr.Application.MedicalExams.GetMedicalExamImportTemplateHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.MedicalExams.PreviewMedicalExamImportCommand, Modules.Hr.Application.MedicalExams.MedicalExamImportPreviewDto>,
            Modules.Hr.Application.MedicalExams.PreviewMedicalExamImportHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.MedicalExams.ImportMedicalExamsCommand, Modules.Hr.Application.MedicalExams.MedicalExamImportResultDto>,
            Modules.Hr.Application.MedicalExams.ImportMedicalExamsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.MedicalExams.OpenMedicalExamUploadSessionCommand, Modules.Hr.Application.HrUploadSessionDto>,
            Modules.Hr.Application.MedicalExams.OpenMedicalExamUploadSessionHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.MedicalExams.SetMedicalExamDocumentCommand, Modules.Hr.Application.MedicalExams.EmployeeMedicalExamsDto>,
            Modules.Hr.Application.MedicalExams.SetMedicalExamDocumentHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Hr.Application.MedicalExams.GetMedicalExamDocumentQuery, Modules.Hr.Application.HrDownloadUrlDto>,
            Modules.Hr.Application.MedicalExams.GetMedicalExamDocumentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.MedicalExams.RecordMedicalExamCommand, Modules.Hr.Application.MedicalExams.EmployeeMedicalExamsDto>,
            Modules.Hr.Application.MedicalExams.RecordMedicalExamHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.MedicalExams.UpdateMedicalExamCommand, Modules.Hr.Application.MedicalExams.EmployeeMedicalExamsDto>,
            Modules.Hr.Application.MedicalExams.UpdateMedicalExamHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.MedicalExams.DeleteMedicalExamCommand, Modules.Hr.Application.MedicalExams.EmployeeMedicalExamsDto>,
            Modules.Hr.Application.MedicalExams.DeleteMedicalExamHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.MedicalExams.MarkExitNotAttendedCommand, Modules.Hr.Application.MedicalExams.EmployeeMedicalExamsDto>,
            Modules.Hr.Application.MedicalExams.MarkExitNotAttendedHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.ArchiveSettingCommand, object>,
            Modules.Hr.Application.ArchiveSettingHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.DeleteSettingCommand, bool>,
            Modules.Hr.Application.DeleteSettingHandler>();
        // Empleados (spec 2026-11-20): lo que comparten los casos de uso (armado de la respuesta, historial de acciones, contrato
        // nuevo) y un handler por ruta.
        services.AddScoped<Modules.Hr.Application.EmployeeDetailComposer>();
        services.AddScoped<Modules.Hr.Application.ActivityWriter>();
        services.AddScoped<Modules.Hr.Application.NewContractFactory>();
        services.AddScoped<
            IQueryHandler<Modules.Hr.Application.ListEmployeesQuery, EmployeePageDto>,
            Modules.Hr.Application.ListEmployeesHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Hr.Application.GetEmployeeQuery, EmployeeDetailDto>,
            Modules.Hr.Application.GetEmployeeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.CreateEmployeeCommand, EmployeeDetailDto>,
            Modules.Hr.Application.CreateEmployeeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.UpdateEmployeeCommand, EmployeeDetailDto>,
            Modules.Hr.Application.UpdateEmployeeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.UpdateEmployeePaymentCommand, EmployeeDetailDto>,
            Modules.Hr.Application.UpdateEmployeePaymentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.DeactivateEmployeeCommand, EmployeeDetailDto>,
            Modules.Hr.Application.DeactivateEmployeeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.GrantEmployeeAccessCommand, EmployeeDetailDto>,
            Modules.Hr.Application.GrantEmployeeAccessHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.DeleteEmployeeCommand, bool>,
            Modules.Hr.Application.DeleteEmployeeHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Hr.Application.ListAvailableMembersQuery, IReadOnlyList<Modules.Hr.Application.MemberRefDto>>,
            Modules.Hr.Application.ListAvailableMembersHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Hr.Application.ListEmployeeActivityQuery, ActivityPageDto>,
            Modules.Hr.Application.ListEmployeeActivityHandler>();
        // El contrato del empleado (spec 2026-11-20): lo que comparten las escrituras y un handler por ruta.
        services.AddScoped<Modules.Hr.Application.ContractWrites>();
        services.AddScoped<Modules.Hr.Application.ContractPayrollGuard>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.AddSalaryCommand, Modules.Hr.Application.EmployeeDetailDto>,
            Modules.Hr.Application.AddSalaryHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.RewriteSalaryCommand, Modules.Hr.Application.EmployeeDetailDto>,
            Modules.Hr.Application.RewriteSalaryHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.AddAssignmentCommand, Modules.Hr.Application.EmployeeDetailDto>,
            Modules.Hr.Application.AddAssignmentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.RewriteAssignmentCommand, Modules.Hr.Application.EmployeeDetailDto>,
            Modules.Hr.Application.RewriteAssignmentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.RemoveAssignmentCommand, Modules.Hr.Application.EmployeeDetailDto>,
            Modules.Hr.Application.RemoveAssignmentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.RenewContractCommand, Modules.Hr.Application.EmployeeDetailDto>,
            Modules.Hr.Application.RenewContractHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.ConvertContractToIndefiniteCommand, Modules.Hr.Application.EmployeeDetailDto>,
            Modules.Hr.Application.ConvertContractToIndefiniteHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.ChangeContractTypeCommand, Modules.Hr.Application.EmployeeDetailDto>,
            Modules.Hr.Application.ChangeContractTypeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.TerminateContractCommand, Modules.Hr.Application.EmployeeDetailDto>,
            Modules.Hr.Application.TerminateContractHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.ReincorporateEmployeeCommand, Modules.Hr.Application.EmployeeDetailDto>,
            Modules.Hr.Application.ReincorporateEmployeeHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.SetHrDocumentCommand, Modules.Hr.Application.EmployeeDetailDto>,
            Modules.Hr.Application.SetHrDocumentHandler>();
        // Los PDF de contratos y registros (spec 2026-11-20): la sesión de subida y la URL firmada de descarga.
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.OpenHrUploadSessionCommand, Modules.Hr.Application.HrUploadSessionDto>,
            Modules.Hr.Application.OpenHrUploadSessionHandler>();
        // La hoja de vida (spec 950): sus propias rutas, con permisos de empleado y no de contrato.
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.OpenEmployeeResumeUploadSessionCommand, Modules.Hr.Application.HrUploadSessionDto>,
            Modules.Hr.Application.OpenEmployeeResumeUploadSessionHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.SetEmployeeResumeCommand, Modules.Hr.Application.EmployeeDetailDto>,
            Modules.Hr.Application.SetEmployeeResumeHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Hr.Application.GetEmployeeResumeQuery, Modules.Hr.Application.HrDownloadUrlDto>,
            Modules.Hr.Application.GetEmployeeResumeHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Hr.Application.GetHrFileDownloadUrlQuery, Modules.Hr.Application.HrDownloadUrlDto>,
            Modules.Hr.Application.GetHrFileDownloadUrlHandler>();
        // La consola de valores legales del operador (spec 2026-11-22). Sus handlers no revisan el módulo `hr`: el tenant operador
        // puede no tenerlo. La escritura (y la carga por Excel, después) pasa por LegalParameterWriter; la pantalla la arma el composer.
        services.AddScoped<Modules.Hr.Application.LegalParameterWriter>();
        services.AddScoped<Modules.Hr.Application.LegalParametersComposer>();
        services.AddScoped<
            IQueryHandler<Modules.Hr.Application.ListLegalParametersQuery, Modules.Hr.Application.LegalParametersDto>,
            Modules.Hr.Application.ListLegalParametersHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Hr.Application.ListLegalParameterHistoryQuery, Modules.Hr.Application.LegalParameterHistoryPageDto>,
            Modules.Hr.Application.ListLegalParameterHistoryHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.SetLegalParameterCommand, Modules.Hr.Application.LegalParametersDto>,
            Modules.Hr.Application.SetLegalParameterHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.DeleteLegalParameterCommand, Modules.Hr.Application.LegalParametersDto>,
            Modules.Hr.Application.DeleteLegalParameterHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.SetLegalBracketsCommand, Modules.Hr.Application.LegalParametersDto>,
            Modules.Hr.Application.SetLegalBracketsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.DeleteLegalBracketsCommand, Modules.Hr.Application.LegalParametersDto>,
            Modules.Hr.Application.DeleteLegalBracketsHandler>();
        // La carga anual por Excel (spec 2026-11-22): plantilla, vista previa y confirmación comparten análisis y escriben por el mismo escritor.
        services.AddScoped<Modules.Hr.Application.LegalParameterImportAnalyzer>();
        services.AddScoped<
            IQueryHandler<Modules.Hr.Application.GetLegalParameterImportTemplateQuery, Modules.Hr.Application.LegalParameterImportTemplateFile>,
            Modules.Hr.Application.GetLegalParameterImportTemplateHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.PreviewLegalParameterImportCommand, Modules.Hr.Application.LegalParameterImportPreviewDto>,
            Modules.Hr.Application.PreviewLegalParameterImportHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.ImportLegalParametersCommand, Modules.Hr.Application.LegalParameterImportResultDto>,
            Modules.Hr.Application.ImportLegalParametersHandler>();

        // La importación de empleados por Excel (spec 2026-11-20): plantilla, vista previa y confirmación comparten análisis.
        services.AddScoped<Modules.Hr.Application.EmployeeImportCatalogs>();
        services.AddScoped<Modules.Hr.Application.EmployeeImportAnalyzer>();
        services.AddScoped<Modules.Hr.Application.IHrPhoneNormalizer, HrPhoneNormalizer>();
        services.AddScoped<
            IQueryHandler<Modules.Hr.Application.GetEmployeeImportTemplateQuery, Modules.Hr.Application.EmployeeImportTemplateFile>,
            Modules.Hr.Application.GetEmployeeImportTemplateHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.PreviewEmployeeImportCommand, Modules.Hr.Application.EmployeeImportPreviewDto>,
            Modules.Hr.Application.PreviewEmployeeImportHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Hr.Application.ImportEmployeesCommand, Modules.Hr.Application.EmployeeImportResultDto>,
            Modules.Hr.Application.ImportEmployeesHandler>();
        // Hr: se escanea el ensamblado (sólo registra validadores públicos, y todos los de Hr lo son), porque HrPermissions es
        // estática y no sirve de argumento de tipo.
        services.AddValidatorsFromAssembly(typeof(HrPermissions).Assembly);
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Hr: conectan el módulo con otros módulos o con el host, que Hr no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddHrModuleAdapters(this IServiceCollection services)
    {
        // Hr: la empresa empleadora y la sede entran por su propio puerto (HrLayerTests.NoHrLayerReferencesCompanies).
        services.AddScoped<Modules.Hr.Application.IHrCompanyLookup, HrCompanyLookup>();
        // La consola de valores legales de Hr sabe qué nóminas ya se calcularon por este puerto (PayrollLayerTests.NoPayrollLayerReferencesHr):
        // Payroll expone sus períodos calculados y este adaptador los traduce al puerto de Hr.
        services.AddScoped<Modules.Hr.Application.ILegalParameterUsage, LegalParameterUsage>();
        // Editar y eliminar registros de cargo y lugar mira las nóminas congeladas del empleado por este puerto (spec 2026-11-26).
        services.AddScoped<Modules.Hr.Application.IFrozenPayrollPeriods, FrozenPayrollPeriods>();
        // Borrar un empleado mira si Payroll guarda algo de él por este puerto (ausencias, vacaciones, conceptos recurrentes,
        // novedades, notas y resultados; A-5, spec 2026-12-03 de ausencias, y spec 2026-12-11).
        services.AddScoped<Modules.Hr.Application.IEmployeePayrollRecords, EmployeePayrollRecords>();
        // Spec 2026-11-20: el PDF de un contrato o de un registro de RRHH sobre Storage (dueño HrDocument, sin pasar por sus handlers ni
        // sus permisos: lo autoriza hr.contract.manage). Hr no referencia Storage (HrLayerTests).
        services.AddScoped<Modules.Hr.Application.IHrDocumentStore, HrDocumentStore>();

        // Hr: ciudades y países de Geography por su puerto (HrLayerTests.NoHrLayerReferencesGeography).
        services.AddScoped<Modules.Hr.Application.IHrGeographyLookup, HrGeographyLookup>();
        // Hr: las membresías (la persona de un empleado y el actor del historial) por su propio puerto.
        services.AddScoped<Modules.Hr.Application.IHrMemberDirectory, HrMemberDirectory>();
        // Hr, spec 2026-12-13: «Dar acceso» invita por el caso de uso de Tenancy.
        services.AddScoped<Modules.Hr.Application.IHrMemberInvitations, HrMemberInvitations>();
        // Hr, birthday notices: the WhatsApp connections of the tenant and whether a manager has phone and email, by their own ports.
        services.AddScoped<Modules.Hr.Application.BirthdayNotices.IHrWhatsAppConnections, HrWhatsAppConnections>();
        services.AddScoped<Modules.Hr.Application.BirthdayNotices.IHrMemberContacts, HrMemberContacts>();
        services.AddScoped<Modules.Hr.Application.MedicalExams.IHrBusinessCalendar, HrBusinessCalendarSource>();
        return services;
    }

    /// <summary>Los permisos de Hr, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddHrModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-11-20 (RRHH fase 1): con [hr], ModuleEntitlementMask quita el permiso al apagar el módulo y el editor de roles no lo
        // ofrece; la API responde un 403 pelado, sin tenancy.module_not_enabled. Ver el empleado no incluye su contrato ni su dinero.
        services.AddSingleton(new PermissionDefinition(
            HrPermissions.EmployeeRead,
            "Ver empleados",
            "Permite ver la lista, la ficha, el historial de acciones y la configuración de RRHH, sin salario, cargo ni datos bancarios.",
            "Recursos humanos",
            "low",
            RequiredModules: [ModuleKeys.Hr])
        {
            Shape = new("hr.employee", "Empleados", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            HrPermissions.EmployeeManage,
            "Gestionar empleados",
            "Permite editar los datos personales y de seguridad social, desactivar y eliminar empleados.",
            "Recursos humanos",
            "medium",
            RequiredModules: [ModuleKeys.Hr])
        {
            Shape = new("hr.employee", "Empleados", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            HrPermissions.ContractRead,
            "Ver contratos y salarios",
            "Permite ver contratos, salarios, cargos y sedes con su historial, prórrogas y datos bancarios.",
            "Recursos humanos",
            "high",
            RequiredModules: [ModuleKeys.Hr])
        {
            Shape = new("hr.contract", "Contratos laborales", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            HrPermissions.ContractManage,
            "Gestionar contratos",
            "Permite crear empleados, registrar salarios y cambios de cargo, prorrogar, convertir, terminar, reincorporar, editar los datos bancarios e importar.",
            "Recursos humanos",
            "high",
            RequiredModules: [ModuleKeys.Hr])
        {
            Shape = new("hr.contract", "Contratos laborales", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            HrPermissions.SettingsManage,
            "Configurar RRHH",
            "Permite crear, editar, archivar y eliminar sedes, centros de trabajo, áreas y cargos.",
            "Recursos humanos",
            "medium",
            RequiredModules: [ModuleKeys.Hr])
        {
            Shape = new("hr.settings", "Configuración de RRHH", "manage"),
        });
        // Spec 2026-11-23 (exámenes médicos): restricciones y recomendaciones son datos de salud (Ley 1581), así que ver la ficha no basta.
        services.AddSingleton(new PermissionDefinition(
            HrPermissions.MedicalRead,
            "Ver exámenes médicos",
            "Permite ver los exámenes médicos ocupacionales de los empleados, con sus restricciones, recomendaciones y certificados.",
            "Recursos humanos",
            "high",
            RequiredModules: [ModuleKeys.Hr])
        {
            Shape = new("hr.medical", "Exámenes médicos", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            HrPermissions.MedicalManage,
            "Gestionar exámenes médicos",
            "Permite registrar, editar y eliminar exámenes médicos, adjuntar certificados, marcar egresos sin asistir e importar el historial.",
            "Recursos humanos",
            "high",
            RequiredModules: [ModuleKeys.Hr])
        {
            Shape = new("hr.medical", "Exámenes médicos", "manage"),
        });
        return services;
    }

    /// <summary>Los permisos de la consola de operador que son de Hr. Van en su tramo del catálogo, entre los de los otros módulos: el orden es el de hoy.</summary>
    internal static IServiceCollection AddHrModuleOperatorPermissions(this IServiceCollection services)
    {
        // Spec 2026-11-22: los parámetros legales de nómina. Cambiar un valor mueve los cálculos de todos los tenants: "high".
        services.AddSingleton(new PermissionDefinition(
            HrOperatorPermissions.LegalParametersRead,
            "Ver los parámetros legales",
            "Permite ver los valores legales de nómina (salario mínimo, aportes, provisiones, fondo de solidaridad) y su historial.",
            "Operator",
            "medium",
            RequiredModules: [])
        {
            Shape = new("operator.legal_parameters", "Parámetros legales", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            HrOperatorPermissions.LegalParametersManage,
            "Gestionar los parámetros legales",
            "Permite cargar, corregir y borrar los valores legales de nómina, a mano o por Excel: los usan los cálculos de todos los tenants.",
            "Operator",
            "high",
            RequiredModules: [])
        {
            Shape = new("operator.legal_parameters", "Parámetros legales", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Hr: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddHrModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddHrModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Sin estas dos, RequireAuthorization de la consola de parámetros legales no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                HrOperatorPermissions.LegalParametersRead,
                policy => AddPermissionRequirement(policy, HrOperatorPermissions.LegalParametersRead))
            .AddPolicy(
                HrOperatorPermissions.LegalParametersManage,
                policy => AddPermissionRequirement(policy, HrOperatorPermissions.LegalParametersManage))
            // Spec 2026-11-20 (RRHH): sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                HrPermissions.EmployeeRead,
                policy => AddPermissionRequirement(policy, HrPermissions.EmployeeRead))
            .AddPolicy(
                HrPermissions.EmployeeManage,
                policy => AddPermissionRequirement(policy, HrPermissions.EmployeeManage))
            .AddPolicy(
                HrPermissions.ContractRead,
                policy => AddPermissionRequirement(policy, HrPermissions.ContractRead))
            .AddPolicy(
                HrPermissions.ContractManage,
                policy => AddPermissionRequirement(policy, HrPermissions.ContractManage))
            .AddPolicy(
                HrPermissions.SettingsManage,
                policy => AddPermissionRequirement(policy, HrPermissions.SettingsManage))
            // Spec 2026-11-23 (exámenes médicos): sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                HrPermissions.MedicalRead,
                policy => AddPermissionRequirement(policy, HrPermissions.MedicalRead))
            .AddPolicy(
                HrPermissions.MedicalManage,
                policy => AddPermissionRequirement(policy, HrPermissions.MedicalManage));
}
