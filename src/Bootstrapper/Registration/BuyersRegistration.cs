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
}
