using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Buyers en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class BuyersRegistration
{
    /// <summary>Casos de uso y validadores de Buyers, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddBuyersModule(this IServiceCollection services)
    {
        services.AddScoped<
            ICommandHandler<Modules.Buyers.Application.RegisterBuyerCommand, bool>,
            Modules.Buyers.Application.RegisterBuyerHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Buyers.Application.VerifyBuyerEmailCommand, bool>,
            Modules.Buyers.Application.VerifyBuyerEmailHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Buyers.Application.ResendBuyerVerificationCommand, bool>,
            Modules.Buyers.Application.ResendBuyerVerificationHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Buyers.Application.LoginBuyerCommand, Modules.Buyers.Application.BuyerSessionDto>,
            Modules.Buyers.Application.LoginBuyerHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Buyers.Application.GetBuyerSessionQuery, Modules.Buyers.Application.BuyerDto>,
            Modules.Buyers.Application.GetBuyerSessionHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Buyers.Application.ListBuyerOrdersQuery, Modules.Buyers.Application.BuyerOrderPageDto>,
            Modules.Buyers.Application.ListBuyerOrdersHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Buyers.Application.GetBuyerOrderQuery, Modules.Buyers.Application.BuyerOrderDetailDto>,
            Modules.Buyers.Application.GetBuyerOrderHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Buyers.Application.CancelBuyerOrderCommand, Modules.Buyers.Application.BuyerOrderDetailDto>,
            Modules.Buyers.Application.CancelBuyerOrderHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Buyers.Application.LogoutBuyerCommand, bool>,
            Modules.Buyers.Application.LogoutBuyerHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Buyers.Application.UpdateBuyerProfileCommand, Modules.Buyers.Application.BuyerDto>,
            Modules.Buyers.Application.UpdateBuyerProfileHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Buyers.Application.ChangeBuyerPasswordCommand, bool>,
            Modules.Buyers.Application.ChangeBuyerPasswordHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Buyers.Application.DeleteBuyerAccountCommand, bool>,
            Modules.Buyers.Application.DeleteBuyerAccountHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Buyers.Application.ForgotBuyerPasswordCommand, bool>,
            Modules.Buyers.Application.ForgotBuyerPasswordHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Buyers.Application.ResetBuyerPasswordCommand, bool>,
            Modules.Buyers.Application.ResetBuyerPasswordHandler>();
        services.AddValidatorsFromAssemblyContaining<Modules.Buyers.Application.RegisterBuyerBodyValidator>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Buyers: conectan el módulo con otros módulos o con el host, que Buyers no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddBuyersModuleAdapters(this IServiceCollection services)
    {
        // `buyers` (spec 2026-11-07): cuenta de comprador de plataforma. Buyers no referencia Store: el host de la ruta y Turnstile
        // entran por puertos que el composition root cablea. Los manejadores, a mano y con ruta completa: uno olvidado compila,
        // mapea su endpoint y responde 500. El validador entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<Modules.Buyers.Application.IBuyerStorefronts, BuyerStorefronts>();
        services.AddScoped<Modules.Buyers.Application.IBuyerOrders, BuyerOrdersAdapter>();
        services.AddScoped<Modules.Buyers.Application.IBuyerOrderLinker, BuyerOrderLinker>();
        services.AddScoped<Modules.Buyers.Application.IBuyerCaptcha, BuyerCaptcha>();
        services.AddScoped<Modules.Buyers.Application.BuyerProfileWriter>();
        services.AddScoped<Modules.Buyers.Application.BuyerEmailTokenIssuer>();
        services.AddScoped<Modules.Buyers.Application.BuyerSignup>();
        services.AddScoped<Modules.Buyers.Application.BuyerSessions>();
        // Store → Buyers (D7): el pedido hashea la contraseña del alta y actualiza el perfil guardado sin ver Buyers.
        services.AddScoped<Modules.Buyers.Application.ReplaceBuyerProfileFromOrder>();
        return services;
    }
}
