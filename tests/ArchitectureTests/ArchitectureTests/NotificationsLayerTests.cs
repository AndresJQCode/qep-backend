using System.Reflection;
using Modules.Notifications.Api;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using Modules.Notifications.Infrastructure;

namespace ArchitectureTests;

// Notifications tenía tres proyectos (Domain, Application, Infrastructure); la campana en la app (spec 2026-11-22) le suma
// Modules.Notifications.Api, así que valen también las reglas de Api de los otros módulos.
public sealed class NotificationsLayerTests
{
    [Fact]
    public void ApiDoesNotReferenceInfrastructure()
    {
        AssertDoesNotReference(
            typeof(NotificationEndpoints).Assembly,
            typeof(NotificationsInfrastructureExtensions).Assembly);
    }

    [Fact]
    public void ApplicationDoesNotReferenceApi()
    {
        AssertDoesNotReference(
            typeof(IEmailChannel).Assembly,
            typeof(NotificationEndpoints).Assembly);
    }

    [Fact]
    public void DomainDoesNotReferenceOuterLayers()
    {
        AssertDoesNotReference(
            typeof(Notification).Assembly,
            typeof(IEmailChannel).Assembly,
            typeof(NotificationsInfrastructureExtensions).Assembly);
    }

    [Fact]
    public void ApplicationDoesNotReferenceInfrastructure()
    {
        AssertDoesNotReference(
            typeof(IEmailChannel).Assembly,
            typeof(NotificationsInfrastructureExtensions).Assembly);
    }

    // Spec WMS 2026-11-28 §8 (opción A, aprobada): el SDK de Firebase (FirebaseAdmin y los Google.Api* que arrastra) sólo en Infrastructure,
    // tras IPushSender. Calco de AiLayerTests.OnlyInfrastructureMayReferenceAModelProviderSdk.
    [Theory]
    [InlineData("FirebaseAdmin")]
    [InlineData("Google.Apis")]
    [InlineData("Google.Api.Gax")]
    public void OnlyInfrastructureMayReferenceTheFcmSdk(string forbiddenPrefix)
    {
        foreach (var assembly in new[] { typeof(Notification).Assembly, typeof(IEmailChannel).Assembly, typeof(NotificationEndpoints).Assembly })
        {
            Assert.DoesNotContain(
                assembly.GetReferencedAssemblies().Select(name => name.Name),
                name => name is not null && name.StartsWith(forbiddenPrefix, StringComparison.Ordinal));
        }
    }

    private static void AssertDoesNotReference(
        Assembly source,
        params Assembly[] forbiddenAssemblies)
    {
        var references = source
            .GetReferencedAssemblies()
            .Select(name => name.Name)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var forbidden in forbiddenAssemblies)
        {
            Assert.DoesNotContain(forbidden.GetName().Name, references);
        }
    }
}
