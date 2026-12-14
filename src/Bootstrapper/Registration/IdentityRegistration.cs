using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Modules.Identity.Application;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Identity en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class IdentityRegistration
{
    /// <summary>Casos de uso y validadores de Identity, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddIdentityModule(this IServiceCollection services)
    {
        services.AddValidatorsFromAssemblyContaining<NewPasswordValidator>();
        return services;
    }
}
