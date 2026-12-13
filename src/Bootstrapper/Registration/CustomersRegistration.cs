using Bootstrapper.Authentication;
using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Customers.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Customers en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class CustomersRegistration
{
    /// <summary>Casos de uso y validadores de Customers, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddCustomersModule(this IServiceCollection services)
    {
        // CLI. Los siete van aca por la misma razon que los de empresas: el dispatcher resuelve
        // por registro explicito, y un caso de uso que se olvide compila, mapea su endpoint y
        // falla recien en runtime con 500 al no encontrar handler.
        services.AddScoped<
            IQueryHandler<ListCustomersQuery, CustomerPage>,
            ListCustomersHandler>();
        services.AddScoped<
            IQueryHandler<GetCustomerQuery, CustomerDto>,
            GetCustomerHandler>();
        services.AddScoped<
            IQueryHandler<GetCustomerMergePreviewQuery, CustomerMergePreviewResponse>,
            GetCustomerMergePreviewHandler>();
        // Spec 2026-10-26 D-8: el estado y el historial de la autorización de datos.
        services.AddScoped<
            IQueryHandler<GetCustomerDataConsentQuery, CustomerDataConsentDto>,
            GetCustomerDataConsentHandler>();
        // Spec 2026-10-26 D-5 (medium) y D-9: la revocación de un miembro. El validador entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            ICommandHandler<RevokeDataConsentCommand, CustomerDataConsentDto>,
            RevokeDataConsentHandler>();
        services.AddScoped<
            ICommandHandler<MergeCustomersCommand, CustomerMergeResult>,
            MergeCustomersHandler>();
        // Spec 2026-11-10 (borrar clientes) §4.1: el borrado en lote.
        services.AddScoped<
            ICommandHandler<BulkDeleteCustomersCommand, BulkDeleteCustomersResult>,
            BulkDeleteCustomersHandler>();
        services.AddScoped<
            IQueryHandler<FindCustomerIdentificationMatchesQuery, CustomerIdentificationMatchesResponse>,
            FindCustomerIdentificationMatchesHandler>();
        services.AddScoped<
            IQueryHandler<ListCustomerAnomaliesQuery, CustomerAnomaliesResponse>,
            ListCustomerAnomaliesHandler>();
        services.AddScoped<
            ICommandHandler<CreateCustomerCommand, CustomerDto>,
            CreateCustomerHandler>();
        services.AddScoped<
            ICommandHandler<UpdateCustomerCommand, CustomerDto>,
            UpdateCustomerHandler>();
        // La libreta de direcciones (CLI-DIR-01): cuatro comandos, uno por operacion.
        services.AddScoped<
            ICommandHandler<AddCustomerAddressCommand, CustomerDto>,
            AddCustomerAddressHandler>();
        services.AddScoped<
            ICommandHandler<UpdateCustomerAddressCommand, CustomerDto>,
            UpdateCustomerAddressHandler>();
        services.AddScoped<
            ICommandHandler<RemoveCustomerAddressCommand, CustomerDto>,
            RemoveCustomerAddressHandler>();
        services.AddScoped<
            ICommandHandler<MakeCustomerAddressPrincipalCommand, CustomerDto>,
            MakeCustomerAddressPrincipalHandler>();
        // La libreta de perfiles de facturación (spec 2026-11-24 §3), gemela de la de direcciones.
        services.AddScoped<
            ICommandHandler<AddCustomerBillingProfileCommand, CustomerDto>,
            AddCustomerBillingProfileHandler>();
        services.AddScoped<
            ICommandHandler<UpdateCustomerBillingProfileCommand, CustomerDto>,
            UpdateCustomerBillingProfileHandler>();
        services.AddScoped<
            ICommandHandler<RemoveCustomerBillingProfileCommand, CustomerDto>,
            RemoveCustomerBillingProfileHandler>();
        services.AddScoped<
            ICommandHandler<MakeCustomerBillingProfilePrincipalCommand, CustomerDto>,
            MakeCustomerBillingProfilePrincipalHandler>();
        services.AddScoped<
            ICommandHandler<DeactivateCustomerCommand, CustomerDto>,
            DeactivateCustomerHandler>();
        services.AddScoped<
            ICommandHandler<ActivateCustomerCommand, CustomerDto>,
            ActivateCustomerHandler>();
        services.AddScoped<
            ICommandHandler<SetCustomerCompanyCommand, CustomerDto>,
            SetCustomerCompanyHandler>();
        services.AddScoped<
            ICommandHandler<ImportCustomersCommand, ImportCustomersResponse>,
            ImportCustomersHandler>();
        // Fase 6: la plantilla es una lectura (IQuery), no un comando — no muta nada.
        services.AddScoped<
            IQueryHandler<GetCustomerImportTemplateQuery, CustomerImportTemplateFile>,
            GetCustomerImportTemplateHandler>();
        // El Excel de "filas a corregir" del modal de errores — misma naturaleza de lectura que
        // la plantilla de arriba, sólo que con datos ya cargados.
        services.AddScoped<
            IQueryHandler<ExportFailedCustomerRowsQuery, CustomerImportTemplateFile>,
            ExportFailedCustomerRowsHandler>();
        // La exportacion del padron sí es un comando aunque no mute clientes: sube un archivo al
        // almacenamiento de objetos, encola un correo y deja auditoría — tiene efecto commiteado en
        // una unidad de trabajo, igual que IssueDownloadUrlCommand en Storage.
        services.AddScoped<
            ICommandHandler<ExportCustomersCommand, ExportCustomersResult>,
            ExportCustomersHandler>();
        // El catalogo de clasificaciones de cliente vive en el mismo modulo que Customer pero es
        // un recurso distinto, con sus propios siete handlers — mismo criterio que los cinco de
        // TaxRate frente a Product en Catalog. Registrados a mano, uno por uno: un caso de uso
        // que se olvide compila, mapea su endpoint y falla recien en runtime con 500 al no
        // encontrar handler.
        // Spec 2026-10-11 §4: notas, etiquetas y consentimiento de marketing. Registro explícito, como todo el módulo.
        services.AddScoped<
            IQueryHandler<ListCustomerNotesQuery, IReadOnlyList<CustomerNoteDto>>,
            ListCustomerNotesHandler>();
        services.AddScoped<
            ICommandHandler<CreateCustomerNoteCommand, CustomerNoteDto>,
            CreateCustomerNoteHandler>();
        services.AddScoped<
            ICommandHandler<UpdateCustomerNoteCommand, CustomerNoteDto>,
            UpdateCustomerNoteHandler>();
        services.AddScoped<
            ICommandHandler<DeleteCustomerNoteCommand, CustomerNoteDeletedResult>,
            DeleteCustomerNoteHandler>();
        services.AddScoped<
            IQueryHandler<ListTagsQuery, IReadOnlyList<TagDto>>,
            ListTagsHandler>();
        services.AddScoped<
            ICommandHandler<CreateTagCommand, TagDto>,
            CreateTagHandler>();
        services.AddScoped<
            ICommandHandler<UpdateTagCommand, TagDto>,
            UpdateTagHandler>();
        services.AddScoped<
            ICommandHandler<DeleteTagCommand, TagDeletedResult>,
            DeleteTagHandler>();
        services.AddScoped<
            IQueryHandler<ListCustomerTagsQuery, IReadOnlyList<TagDto>>,
            ListCustomerTagsHandler>();
        services.AddScoped<
            ICommandHandler<SetCustomerTagsCommand, IReadOnlyList<TagDto>>,
            SetCustomerTagsHandler>();
        services.AddScoped<
            ICommandHandler<SetMarketingConsentCommand, MarketingConsentDto>,
            SetMarketingConsentHandler>();
        services.AddScoped<
            IQueryHandler<ListClientClassificationsQuery, IReadOnlyList<ClientClassificationDto>>,
            ListClientClassificationsHandler>();
        services.AddScoped<
            IQueryHandler<GetClientClassificationQuery, ClientClassificationDto>,
            GetClientClassificationHandler>();
        services.AddScoped<
            ICommandHandler<CreateClientClassificationCommand, ClientClassificationDto>,
            CreateClientClassificationHandler>();
        services.AddScoped<
            ICommandHandler<UpdateClientClassificationCommand, ClientClassificationDto>,
            UpdateClientClassificationHandler>();
        services.AddScoped<
            ICommandHandler<DeactivateClientClassificationCommand, ClientClassificationDto>,
            DeactivateClientClassificationHandler>();
        services.AddScoped<
            ICommandHandler<ActivateClientClassificationCommand, ClientClassificationDto>,
            ActivateClientClassificationHandler>();
        services.AddScoped<
            ICommandHandler<DeleteClientClassificationCommand, ClientClassificationDeletedResult>,
            DeleteClientClassificationHandler>();
        services.AddValidatorsFromAssemblyContaining<CreateCustomerValidator>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Customers: conectan el módulo con otros módulos o con el host, que Customers no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddCustomersModuleAdapters(this IServiceCollection services)
    {
        // Fusión de clientes (spec 2026-10-24 §4): mover las referencias de Quotations, Pos, Pipeline, Messaging y
        // Shopify, que Customers no referencia. Scoped como el CustomersDbContext sobre el que corre, para que los UPDATE
        // compartan la transacción de la fusión.
        services.AddScoped<ICustomerMergeReferences, CustomerMergeReferences>();
        // Borrado de clientes (spec 2026-11-10 §4.2 y §4.3): los bloqueos y la limpieza en los otros módulos. Scoped como el
        // CustomersDbContext sobre el que corre, para que todo quede en la transacción del lote.
        services.AddScoped<ICustomerDeletionReferences, CustomerDeletionReferences>();
        // Spec 2026-10-11 §4.2: el autor de una nota de cliente (usuario, no membresía) con su nombre visible.
        services.AddScoped<ICustomerAuthorNames, CustomersAuthorNames>();
        // Spec 2026-10-26 D-5 (medium): la conversación por la que se revoca la autorización de datos, por Mensajería.
        services.AddScoped<ICustomerConversations, CustomersConversations>();

        // Mismo patrón (CAT-05) entre `customers` y `geography`: ninguno de los dos referencia al
        // otro — CustomersLayerTests.ApplicationOnlyReferencesTenancyAmongTheBusinessModules lo
        // impide a propósito — y el composition root cablea el puerto que declara `customers`
        // contra los repositorios que ya registró AddGeographyInfrastructure.
        services.AddScoped<ICustomerGeographyLookup, CustomerGeographyLookup>();

        // El almacenamiento compartido de las cuatro exportaciones a Excel (clientes, productos, proveedores y saldos de WMS): sube el
        // archivo y registra su FileResource; cada adaptador de abajo delega en él.
        services.AddScoped<ServerExportFileStore>();
        services.AddScoped<ICustomerExportStorage, CustomerExportStorage>();
        // Impuestos por tipo (spec 2026-11-10 §7.4): Customers valida y pinta las retenciones de un cliente contra el
        // catálogo, y Catalog sabe si una tasa está asignada a algún cliente. Dos puertos, un adaptador por lado.
        services.AddScoped<ICustomerTaxRateLookup, CustomerTaxRateLookup>();
        return services;
    }

    /// <summary>Los permisos de Customers, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddCustomersModulePermissions(this IServiceCollection services)
    {
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.CustomerRead,
            "Leer clientes",
            "Permite consultar el listado y el detalle de los clientes del tenant.",
            "Customers",
            "low",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.customer", "Clientes", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.CustomerManage,
            "Gestionar clientes",
            "Permite crear, editar, inactivar y reactivar clientes.",
            "Customers",
            "medium",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.customer", "Clientes", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.CustomerImport,
            "Importar clientes",
            "Permite cargar clientes masivamente desde un archivo Excel.",
            "Customers",
            // Alto y no medio: una carga masiva escribe cientos de registros de datos personales
            // de una sola vez, y el gate CLI-00 todavia tiene abierta la politica de retencion de
            // PII. Separado de manage justamente para poder darlo a menos gente.
            "high",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.customer", "Clientes", "import"),
        });
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.CustomerMerge,
            "Fusionar clientes",
            "Permite fusionar clientes duplicados en uno. No se puede deshacer.",
            "Customers",
            "high",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.customer", "Clientes", "merge"),
        });
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.CustomerDelete,
            "Borrar clientes",
            "Permite borrar clientes de forma definitiva. No se puede deshacer.",
            "Customers",
            "high",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.customer", "Clientes", "delete"),
        });
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.DataConsentRevoke,
            "Revocar autorización de datos",
            "Permite registrar que un cliente revocó su autorización de tratamiento de datos personales.",
            "Customers",
            "high",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.data_consent", "Autorización de datos", "revoke"),
        });
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.ClassificationRead,
            "Leer clasificaciones de clientes",
            "Permite consultar el catalogo de clasificaciones de clientes del tenant.",
            "Customers",
            "low",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.classification", "Clasificaciones", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.ClassificationManage,
            "Gestionar clasificaciones de clientes",
            "Permite crear, editar, inactivar, reactivar y eliminar clasificaciones de clientes.",
            "Customers",
            "medium",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.classification", "Clasificaciones", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.TagManage,
            "Gestionar etiquetas de clientes",
            "Permite renombrar, cambiar de color y eliminar etiquetas de clientes. Crearlas y asignarlas es de quien gestiona clientes.",
            "Customers",
            "medium",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.tag", "Etiquetas", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            CustomersPermissions.NoteModerate,
            "Moderar notas de clientes",
            "Permite eliminar las notas internas que escribió otra persona.",
            "Customers",
            "medium",
            RequiredModules: [ModuleKeys.Customers])
        {
            Shape = new("customers.note", "Notas", "moderate"),
        });
        return services;
    }

    /// <summary>Las políticas de Customers: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddCustomersModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddCustomersModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            .AddPolicy(
                CustomersPermissions.CustomerRead,
                policy => AddPermissionRequirement(policy, CustomersPermissions.CustomerRead))
            .AddPolicy(
                CustomersPermissions.CustomerManage,
                policy => AddPermissionRequirement(policy, CustomersPermissions.CustomerManage))
            .AddPolicy(
                CustomersPermissions.CustomerImport,
                policy => AddPermissionRequirement(policy, CustomersPermissions.CustomerImport))
            // La otra mitad del permiso de fusión. Sin esta política RequireAuthorization no resuelve y el síntoma es 500.
            .AddPolicy(
                CustomersPermissions.CustomerMerge,
                policy => AddPermissionRequirement(policy, CustomersPermissions.CustomerMerge))
            // La otra mitad del permiso de borrar clientes (spec 2026-11-10 D-8). Sin esta política la ruta no resuelve y el síntoma es 500.
            .AddPolicy(
                CustomersPermissions.CustomerDelete,
                policy => AddPermissionRequirement(policy, CustomersPermissions.CustomerDelete))
            // La otra mitad del permiso de revocar la autorización de datos (spec 2026-10-26 D-9). Sin esta política la ruta
            // POST …/data-consent/revocations no resuelve y el síntoma es 500.
            .AddPolicy(
                CustomersPermissions.DataConsentRevoke,
                policy => AddPermissionRequirement(policy, CustomersPermissions.DataConsentRevoke))
            // La otra mitad del permiso de clasificaciones. Sin esta politica RequireAuthorization
            // no resuelve y el sintoma es 500, no 403 — mismo gotcha que TaxRateRead/TaxRateManage.
            .AddPolicy(
                CustomersPermissions.ClassificationRead,
                policy => AddPermissionRequirement(policy, CustomersPermissions.ClassificationRead))
            .AddPolicy(
                CustomersPermissions.ClassificationManage,
                policy => AddPermissionRequirement(
                    policy, CustomersPermissions.ClassificationManage))
            // Spec 2026-10-11 §4.3: las dos mitades de los permisos de etiquetas y notas. Sin la política el síntoma
            // es un 500, no un 403.
            .AddPolicy(
                CustomersPermissions.TagManage,
                policy => AddPermissionRequirement(policy, CustomersPermissions.TagManage))
            .AddPolicy(
                CustomersPermissions.NoteModerate,
                policy => AddPermissionRequirement(policy, CustomersPermissions.NoteModerate))
            // Borrar una nota lo puede hacer el autor (manage) o un moderador: RequireClaim con varios valores deja
            // pasar a quien tenga cualquiera, y el handler decide según de quién es la nota.
            .AddPolicy(
                CustomersPolicies.NoteDelete,
                policy =>
                {
                    policy.RequireAuthenticatedUser();
                    policy.RequireClaim(
                        QepClaimTypes.Permission, CustomersPermissions.CustomerManage, CustomersPermissions.NoteModerate);
                });
}
