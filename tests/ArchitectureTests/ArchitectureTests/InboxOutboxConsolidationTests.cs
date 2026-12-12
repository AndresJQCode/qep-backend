using System.Reflection;

namespace ArchitectureTests;

/// <summary>
/// Spec 2026-12-12 (inbox/outbox genéricos, tarjeta 381): el reclamo por consumidor y el consumidor del lote viven una sola vez en
/// <c>BuildingBlocks.Infrastructure.Messaging</c>. Es un trinquete: las listas de abajo son los módulos que **todavía** conservan su
/// copia, y cada rebanada de migración las achica. Una copia nueva (o una migrada que reaparece) rompe estas pruebas; migrar un módulo
/// obliga a sacarlo de la lista, que sólo puede encoger.
/// </summary>
public sealed class InboxOutboxConsolidationTests
{
    private const string ClaimStatement = "ON CONFLICT (consumer, message_id)";

    // (ensamblado, tipo) de cada ClaimedOutboxConsumer propio que queda. Storage migró en la primera rebanada.
    private static readonly string[] ModulesKeepingTheirConsumer =
    [
        "Modules.Identity.Infrastructure/ClaimedOutboxConsumer",
        "Modules.Messaging.Infrastructure/ClaimedOutboxConsumer",
        "Modules.Pipeline.Infrastructure/ClaimedOutboxConsumer",
        "Modules.Purchases.Infrastructure/ClaimedOutboxConsumer",
        "Modules.Quotations.Infrastructure/ClaimedOutboxConsumer",
        "Modules.Shopify.Infrastructure/ShopifyClaimedOutboxConsumer",
        "Modules.Wholesale.Infrastructure/ClaimedOutboxConsumer",
        "Modules.Wms.Infrastructure/ClaimedOutboxConsumer",
    ];

    // Archivos de src/ fuera de BuildingBlocks con la sentencia de reclamo copiada. Storage migró en la primera rebanada.
    private static readonly string[] FilesKeepingTheirInboxClaim =
    [
        "src/Modules/Buyers/Modules.Buyers.Infrastructure/Signup/BuyersInboxClaims.cs",
        "src/Modules/Identity/Modules.Identity.Infrastructure/Persistence/IdentityInboxClaims.cs",
        "src/Modules/Messaging/Modules.Messaging.Infrastructure/Persistence/MessagingInbox.cs",
        "src/Modules/Notifications/Modules.Notifications.Infrastructure/Persistence/InboxClaims.cs",
        "src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Persistence/PipelineInbox.cs",
        "src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchasesInbox.cs",
        "src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsInbox.cs",
        "src/Modules/Shopify/Modules.Shopify.Infrastructure/Persistence/ShopifyInbox.cs",
        "src/Modules/Wholesale/Modules.Wholesale.Infrastructure/Persistence/WholesaleInbox.cs",
        "src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsInbox.cs",
    ];

    [Fact]
    public void OnlyModulesNotYetMigratedKeepTheirOwnClaimedOutboxConsumer()
    {
        var found = Directory.GetFiles(AppContext.BaseDirectory, "Modules.*.Infrastructure.dll")
            .Select(Assembly.LoadFrom)
            .SelectMany(assembly => assembly.GetTypes()
                .Where(type => !type.IsGenericTypeDefinition && type.Name.EndsWith("ClaimedOutboxConsumer", StringComparison.Ordinal))
                .Select(type => $"{assembly.GetName().Name}/{type.Name}"))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(ModulesKeepingTheirConsumer.Order(StringComparer.Ordinal).ToArray(), found);
    }

    [Fact]
    public void OnlyFilesNotYetMigratedKeepTheirOwnInboxClaim()
    {
        var root = RepositoryRoot();
        var buildingBlocks = Path.Combine(root, "src", "BuildingBlocks") + Path.DirectorySeparatorChar;
        var found = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.StartsWith(buildingBlocks, StringComparison.OrdinalIgnoreCase))
            .Where(path => !IsBuildOutput(path))
            .Where(path => File.ReadAllText(path).Contains(ClaimStatement, StringComparison.Ordinal))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(FilesKeepingTheirInboxClaim.Order(StringComparer.Ordinal).ToArray(), found);
    }

    // BuildingBlocks es la base de todos los módulos: si referenciara uno, el ciclo aparecería al migrar el primero.
    [Fact]
    public void BuildingBlocksInfrastructureReferencesNoModule()
    {
        var assembly = Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "BuildingBlocks.Infrastructure.dll"));

        var modules = assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? string.Empty)
            .Where(name => name.StartsWith("Modules.", StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(modules);
    }

    private static bool IsBuildOutput(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    // La raíz del repositorio es donde está la solución, subiendo desde el binario de la prueba.
    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Backend.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException($"No se encontró Backend.slnx subiendo desde {AppContext.BaseDirectory}.");
    }
}
