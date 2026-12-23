using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Tenancy.Application;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Tenancy en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class TenancyRegistration
{
    /// <summary>Casos de uso y validadores de Tenancy, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddTenancyModule(this IServiceCollection services)
    {
        services.AddScoped<
            IQueryHandler<GetTenantSettingsQuery, TenantSettingsDto>,
            GetTenantSettingsHandler>();
        services.AddScoped<
            ICommandHandler<UpdateTenantSettingsCommand, TenantSettingsDto>,
            UpdateTenantSettingsHandler>();
        // Spec 2026-12-02: un miembro crea un workspace desde su sesión.
        services.AddScoped<
            ICommandHandler<CreateMemberWorkspaceCommand, MemberWorkspaceDto>,
            CreateMemberWorkspaceHandler>();
        // Spec 2026-11-30: una ruta y un etag por card de /settings.
        services.AddScoped<
            ICommandHandler<UpdateTenantIdentityCommand, TenantSettingsDto>,
            UpdateTenantIdentityHandler>();
        services.AddScoped<
            ICommandHandler<UpdateTenantRegionalSettingsCommand, TenantSettingsDto>,
            UpdateTenantRegionalSettingsHandler>();
        services.AddScoped<
            ICommandHandler<UpdateTenantCustomerRequirementsCommand, TenantSettingsDto>,
            UpdateTenantCustomerRequirementsHandler>();
        services.AddScoped<
            ICommandHandler<UpdateTenantAppearanceCommand, TenantSettingsDto>,
            UpdateTenantAppearanceHandler>();
        services.AddScoped<
            IQueryHandler<GetPriceRoundingQuery, PriceRoundingSettingsDto>,
            GetPriceRoundingHandler>();
        services.AddScoped<
            ICommandHandler<UpdatePriceRoundingCommand, PriceRoundingSettingsDto>,
            UpdatePriceRoundingHandler>();
        services.AddScoped<
            ICommandHandler<SetTenantLogoCommand, TenantSettingsDto>,
            SetTenantLogoHandler>();
        services.AddScoped<
            ICommandHandler<RemoveTenantLogoCommand, TenantSettingsDto>,
            RemoveTenantLogoHandler>();
        // Spec 2026-10-08 §5: la consola de operador.
        services.AddScoped<
            IQueryHandler<ListOperatorTenantsQuery, OperatorTenantPageDto>,
            ListOperatorTenantsHandler>();
        services.AddScoped<
            IQueryHandler<GetOperatorTenantQuery, OperatorTenantDetailDto>,
            GetOperatorTenantHandler>();
        services.AddScoped<
            IQueryHandler<GetPlatformUsageQuery, PlatformUsageDto>,
            GetPlatformUsageHandler>();
        services.AddScoped<IPlatformUsageSource, PlatformUsageSource>();
        services.AddScoped<
            IQueryHandler<GetOperatorQueuesQuery, OperatorQueuesDto>,
            GetOperatorQueuesHandler>();
        services.AddScoped<IOperatorQueueSource, OperatorQueueSource>();
        services.AddScoped<
            ICommandHandler<ChangeTenantModulesCommand, OperatorTenantDetailDto>,
            ChangeTenantModulesHandler>();
        // Spec 2026-12-07: copiar módulos entre tenants. Los validadores entran con AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            ICommandHandler<CopyTenantModulesCommand, OperatorTenantDetailDto>,
            CopyTenantModulesHandler>();
        services.AddScoped<
            IQueryHandler<GetModuleCopyPreviewQuery, OperatorModuleCopyPreviewDto>,
            GetModuleCopyPreviewHandler>();
        services.AddScoped<
            ICommandHandler<ChangeTenantProviderCommand, OperatorTenantDetailDto>,
            ChangeTenantProviderHandler>();
        services.AddScoped<
            ICommandHandler<ChangeWorkspaceCreationCommand, OperatorTenantDetailDto>,
            ChangeWorkspaceCreationHandler>();
        services.AddScoped<
            ICommandHandler<ChangeModuleMenuVisibilityCommand, OperatorTenantDetailDto>,
            ChangeModuleMenuVisibilityHandler>();
        services.AddScoped<
            ICommandHandler<ChangeTenantStatusCommand, OperatorTenantDetailDto>,
            ChangeTenantStatusHandler>();
        // Spec 2026-12-08: eliminar una empresa. ITenantDataPurger lo registra cada módulo.
        services.AddScoped<
            IQueryHandler<GetTenantDeletionPreviewQuery, OperatorTenantDeletionPreviewDto>,
            GetTenantDeletionPreviewHandler>();
        services.AddScoped<
            ICommandHandler<RequestTenantDeletionCommand, OperatorTenantDetailDto>,
            RequestTenantDeletionHandler>();
        services.AddScoped<
            ICommandHandler<RetryTenantDeletionCommand, OperatorTenantDetailDto>,
            RetryTenantDeletionHandler>();
        services.AddScoped<ITenantPendingData, TenantDeletionPendingData>();
        services.AddScoped<ITenantOutboxPurge, TenantOutboxPurge>();
        services.AddScoped<
            IQueryHandler<ListTenantHistoryQuery, OperatorHistoryPageDto>,
            ListTenantHistoryHandler>();
        services.AddScoped<
            ICommandHandler<InviteMemberCommand, MembershipDto>,
            InviteMemberHandler>();
        services.AddScoped<
            IQueryHandler<ListMembershipsQuery, MembershipListDto>,
            ListMembershipsHandler>();
        services.AddScoped<
            ICommandHandler<SuspendMemberCommand, MembershipListItemDto>,
            SuspendMemberHandler>();
        services.AddScoped<
            ICommandHandler<RemoveMemberCommand, MembershipListItemDto>,
            RemoveMemberHandler>();
        services.AddScoped<
            ICommandHandler<ReactivateMemberCommand, MembershipListItemDto>,
            ReactivateMemberHandler>();
        services.AddScoped<
            ICommandHandler<UpdateMemberRolesCommand, MembershipListItemDto>,
            UpdateMemberRolesHandler>();
        services.AddScoped<
            ICommandHandler<UpdateMemberProfileCommand, MembershipListItemDto>,
            UpdateMemberProfileHandler>();
        // Notice phone (spec 2026-11-22 section 5.5): the caller's own membership. The validator enters with
        // AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            IQueryHandler<GetMyMembershipQuery, MyMembershipDto>,
            GetMyMembershipHandler>();
        services.AddScoped<
            ICommandHandler<UpdateMyPhoneCommand, MyMembershipDto>,
            UpdateMyPhoneHandler>();
        services.AddScoped<Modules.Tenancy.Application.IMemberPhoneDirectory, MemberPhoneDirectory>();
        services.AddScoped<Modules.Tenancy.Application.MembershipPhoneReader>();
        // El alta los corre en el orden en que se registran. El de roles va primero (spec 2026-11-25): un fallo de Quotations sube,
        // y no puede dejar al tenant sin sus roles.
        services.AddScoped<Modules.Tenancy.Application.INewTenantProvisioning, TenantRolesProvisioning>();
        services.AddScoped<Modules.Tenancy.Application.INewTenantProvisioning, QuotationsNewTenantProvisioning>();
        // Spec 2026-11-28 (plantillas de rol de bodega): prender un módulo en un tenant ya creado siembra las plantillas de ese
        // módulo. Lo llaman la consola del operador y el vínculo de distribuidor, después del commit.
        services.AddScoped<Modules.Tenancy.Application.ITenantModulesActivated, TenantRolesModuleActivation>();
        services.AddValidatorsFromAssemblyContaining<UpdateTenantSettingsValidator>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Tenancy: conectan el módulo con otros módulos o con el host, que Tenancy no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddTenancyModuleAdapters(this IServiceCollection services)
    {
        // Decisión 4 del spec 2026-09-19: publica/despublica el logo del tenant sobre Storage sin
        // pasar por sus handlers ni sus permisos.
        services.AddScoped<ITenantLogoStorage, TenantLogoStorage>();
        return services;
    }

    /// <summary>Los permisos de Tenancy, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddTenancyModulePermissions(this IServiceCollection services)
    {
        services.AddSingleton(new PermissionDefinition(
            TenancyPermissions.SettingsRead,
            "Leer configuración",
            "Permite consultar la configuración del tenant.",
            "Tenancy",
            "low",
            RequiredModules: [])
        {
            Shape = new("tenancy.settings", "Configuración", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            TenancyPermissions.SettingsUpdate,
            "Actualizar configuración",
            "Permite modificar la configuración del tenant.",
            "Tenancy",
            "high",
            RequiredModules: [])
        {
            Shape = new("tenancy.settings", "Configuración", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            TenancyPermissions.AdvisorshipInvite,
            "Invitar miembros",
            "Permite invitar usuarios al tenant.",
            "Tenancy",
            "medium",
            RequiredModules: [])
        {
            Shape = new("tenancy.members", "Miembros", "invite"),
        });
        services.AddSingleton(new PermissionDefinition(
            TenancyPermissions.AdvisorshipRead,
            "Leer miembros",
            "Permite consultar membresías y catálogo de roles/permisos.",
            "Tenancy",
            "low",
            RequiredModules: [])
        {
            Shape = new("tenancy.members", "Miembros", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            TenancyPermissions.AdvisorshipManage,
            "Gestionar miembros",
            "Permite suspender, remover y cambiar los roles que tiene un miembro.",
            "Tenancy",
            "high",
            RequiredModules: [])
        {
            Shape = new("tenancy.members", "Miembros", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            TenancyPermissions.AdvisorshipRolesManage,
            "Definir roles",
            "Permite crear roles propios y elegir que permisos concede cada uno.",
            "Tenancy",
            "high",
            RequiredModules: [])
        {
            Shape = new("tenancy.roles", "Roles", "manage"),
        });
        return services;
    }

    /// <summary>Los permisos de la consola de operador que son de Tenancy. Van en su tramo del catálogo, entre los de los otros módulos: el orden es el de hoy.</summary>
    internal static IServiceCollection AddTenancyModuleOperatorPermissions(this IServiceCollection services)
    {
        // Spec 2026-10-08 §2: categoría "Operator" (no "Platform", que es la del log de fallas) y
        // núcleo, para que el enmascarado por módulos no las toque.
        services.AddSingleton(new PermissionDefinition(
            OperatorPermissions.TenantsRead,
            "Ver tenants de la plataforma",
            "Permite listar los tenants, ver sus módulos y su historial.",
            "Operator",
            "medium",
            RequiredModules: [])
        {
            Shape = new("operator.tenants", "Tenants", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            OperatorPermissions.ModulesManage,
            "Gestionar módulos de los tenants",
            "Permite activar o desactivar los módulos de cualquier tenant.",
            "Operator",
            "high",
            RequiredModules: [])
        {
            Shape = new("operator.modules", "Módulos de los tenants", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            OperatorPermissions.TenantsManage,
            "Activar o inactivar tenants",
            "Permite inactivar un tenant, lo que corta el acceso de toda la empresa, o reactivarlo.",
            "Operator",
            "high",
            RequiredModules: [])
        {
            Shape = new("operator.tenants", "Tenants", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            OperatorPermissions.TenantsDelete,
            "Eliminar empresas",
            "Permite borrar para siempre una empresa inactiva y sus datos.",
            "Operator",
            "high",
            RequiredModules: [])
        {
            Shape = new("operator.tenants", "Tenants", "delete"),
        });
        return services;
    }

    /// <summary>Los permisos de la consola de operador que son de Tenancy. Van en su tramo del catálogo, entre los de los otros módulos: el orden es el de hoy.</summary>
    internal static IServiceCollection AddTenancyModuleOperatorUsagePermissions(this IServiceCollection services)
    {
        // Reporte de uso: sólo lectura, por eso "medium". Núcleo, como los demás operator.*.
        services.AddSingleton(new PermissionDefinition(
            OperatorPermissions.UsageRead,
            "Ver el uso de la plataforma",
            "Permite ver cuántas conversaciones tiene cada tenant, los registros nuevos y quién está conectado.",
            "Operator",
            "medium",
            RequiredModules: [])
        {
            Shape = new("operator.usage", "Uso de la plataforma", "read"),
        });
        // Colas de la plataforma: sólo lectura, por eso "medium". Núcleo, como los demás operator.*.
        services.AddSingleton(new PermissionDefinition(
            OperatorPermissions.QueuesRead,
            "Ver las colas de la plataforma",
            "Permite ver cuántos trabajos hay encolados en cada cola de la plataforma.",
            "Operator",
            "medium",
            RequiredModules: [])
        {
            Shape = new("operator.queues", "Colas de la plataforma", "read"),
        });
        return services;
    }

    /// <summary>Las políticas de Tenancy: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddTenancyModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddTenancyModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            .AddPolicy(
                TenancyPermissions.SettingsRead,
                policy => AddPermissionRequirement(
                    policy,
                    TenancyPermissions.SettingsRead))
            .AddPolicy(
                TenancyPermissions.SettingsUpdate,
                policy => AddPermissionRequirement(
                    policy,
                    TenancyPermissions.SettingsUpdate))
            .AddPolicy(
                TenancyPermissions.AdvisorshipInvite,
                policy => AddPermissionRequirement(
                    policy,
                    TenancyPermissions.AdvisorshipInvite))
            .AddPolicy(
                TenancyPermissions.AdvisorshipRead,
                policy => AddPermissionRequirement(
                    policy,
                    TenancyPermissions.AdvisorshipRead))
            .AddPolicy(
                TenancyPermissions.AdvisorshipManage,
                policy => AddPermissionRequirement(
                    policy,
                    TenancyPermissions.AdvisorshipManage))
            .AddPolicy(
                TenancyPermissions.AdvisorshipRolesManage,
                policy => AddPermissionRequirement(
                    policy,
                    TenancyPermissions.AdvisorshipRolesManage))
            .AddPolicy(
                OperatorPermissions.TenantsRead,
                policy => AddPermissionRequirement(policy, OperatorPermissions.TenantsRead))
            .AddPolicy(
                OperatorPermissions.ModulesManage,
                policy => AddPermissionRequirement(policy, OperatorPermissions.ModulesManage))
            .AddPolicy(
                OperatorPermissions.TenantsManage,
                policy => AddPermissionRequirement(policy, OperatorPermissions.TenantsManage))
            .AddPolicy(
                OperatorPermissions.TenantsDelete,
                policy => AddPermissionRequirement(policy, OperatorPermissions.TenantsDelete))
            // Sin esta, RequireAuthorization del reporte de uso no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                OperatorPermissions.UsageRead,
                policy => AddPermissionRequirement(policy, OperatorPermissions.UsageRead))
            // Sin esta, RequireAuthorization de las colas de la plataforma no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                OperatorPermissions.QueuesRead,
                policy => AddPermissionRequirement(policy, OperatorPermissions.QueuesRead));
}
