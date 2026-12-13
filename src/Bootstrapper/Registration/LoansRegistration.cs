using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using LoansPermissions = Modules.Loans.Application.LoansPermissions;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Loans en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class LoansRegistration
{
    /// <summary>Casos de uso y validadores de Loans, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddLoansModule(this IServiceCollection services)
    {
        // Loans, spec de préstamos 2026-10-31. A mano y con ruta completa, como ServiceContracts: un handler olvidado responde 500.
        services.AddScoped<
            IQueryHandler<Modules.Loans.Application.ListLoanAssigneesQuery, Modules.Loans.Application.LoanAssigneesDto>,
            Modules.Loans.Application.ListLoanAssigneesHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Loans.Application.ListLoansQuery, Modules.Loans.Application.LoanPageDto>,
            Modules.Loans.Application.ListLoansHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Loans.Application.GetLoanQuery, Modules.Loans.Application.LoanDetailDto>,
            Modules.Loans.Application.GetLoanHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Loans.Application.CreateLoanCommand, Modules.Loans.Application.LoanDetailDto>,
            Modules.Loans.Application.CreateLoanHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Loans.Application.UpdateLoanCommand, Modules.Loans.Application.LoanDetailDto>,
            Modules.Loans.Application.UpdateLoanHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Loans.Application.DeleteLoanCommand, bool>,
            Modules.Loans.Application.DeleteLoanHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Loans.Application.ListLoanInstallmentsQuery, Modules.Loans.Application.LoanInstallmentPageDto>,
            Modules.Loans.Application.ListLoanInstallmentsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Loans.Application.PayInstallmentCommand, Modules.Loans.Application.LoanDetailDto>,
            Modules.Loans.Application.PayInstallmentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Loans.Application.UpdateInstallmentPaymentCommand, Modules.Loans.Application.LoanDetailDto>,
            Modules.Loans.Application.UpdateInstallmentPaymentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Loans.Application.RemoveInstallmentPaymentCommand, Modules.Loans.Application.LoanDetailDto>,
            Modules.Loans.Application.RemoveInstallmentPaymentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Loans.Application.PreviewCapitalPaymentCommand, Modules.Loans.Application.LoanCapitalPaymentPreviewDto>,
            Modules.Loans.Application.PreviewCapitalPaymentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Loans.Application.AddCapitalPaymentCommand, Modules.Loans.Application.LoanDetailDto>,
            Modules.Loans.Application.AddCapitalPaymentHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Loans.Application.VoidCapitalPaymentCommand, Modules.Loans.Application.LoanDetailDto>,
            Modules.Loans.Application.VoidCapitalPaymentHandler>();
        // Lo reutilizan los mutadores de préstamos, cuotas y abonos.
        services.AddScoped<Modules.Loans.Application.LoanDtoComposer>();
        // La carga común de abonar, previsualizar y anular: genera los períodos cerrados antes de decidir.
        services.AddScoped<Modules.Loans.Application.CapitalPaymentSupport>();
        services.AddValidatorsFromAssemblyContaining<Modules.Loans.Application.CreateLoanValidator>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Loans: conectan el módulo con otros módulos o con el host, que Loans no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddLoansModuleAdapters(this IServiceCollection services)
    {
        // Mismo patrón para `loans` (spec de préstamos 2026-10-31): clientes y encargados son ids sueltos y el composition root cablea sus
        // puertos contra Customers, Tenancy y Authorization. Con ruta completa por el mismo choque de nombres.
        services.AddScoped<Modules.Loans.Application.ILoansCustomerLookup, LoansCustomerLookup>();
        services.AddScoped<Modules.Loans.Application.ILoansMemberDirectory, LoansMemberDirectory>();
        return services;
    }

    /// <summary>Los permisos de Loans, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddLoansModulePermissions(this IServiceCollection services)
    {
        // Spec de préstamos (2026-10-31): nunca se muestran permisos que el tenant no tiene. Con [loans], ModuleEntitlementMask quita el
        // permiso al apagar el módulo y el editor de roles no lo ofrece; la API responde un 403 pelado, sin tenancy.module_not_enabled.
        services.AddSingleton(new PermissionDefinition(
            LoansPermissions.Read,
            "Ver préstamos",
            "Permite ver los préstamos, las cuotas por cobrar y los abonos.",
            "Préstamos",
            "low",
            RequiredModules: [ModuleKeys.Loans])
        {
            Shape = new("loans.loan", "Préstamos", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            LoansPermissions.Manage,
            "Gestionar préstamos",
            "Permite crear y editar préstamos, marcar cuotas como pagadas y registrar abonos a capital.",
            "Préstamos",
            "medium",
            RequiredModules: [ModuleKeys.Loans])
        {
            Shape = new("loans.loan", "Préstamos", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Loans: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddLoansModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddLoansModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec de préstamos: sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                LoansPermissions.Read,
                policy => AddPermissionRequirement(policy, LoansPermissions.Read))
            .AddPolicy(
                LoansPermissions.Manage,
                policy => AddPermissionRequirement(policy, LoansPermissions.Manage));
}
