using System.Reflection;
using System.Text.RegularExpressions;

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

    // (ensamblado, tipo) de cada ClaimedOutboxConsumer propio que queda. Ya migraron Storage, Pipeline, Messaging, Shopify,
    // Wholesale, Purchases, Quotations e Identity.
    private static readonly string[] ModulesKeepingTheirConsumer =
    [
        // Se conserva por diseño (spec 2026-12-12 §2): su lote por documento es regla del inventario, no del mecanismo.
        "Modules.Wms.Infrastructure/ClaimedOutboxConsumer",
    ];

    // Archivos de src/ fuera de BuildingBlocks con la sentencia de reclamo copiada. Ya migraron Storage, Pipeline, Messaging,
    // Shopify, Wholesale, Purchases, Quotations, Wms e Identity.
    private static readonly string[] FilesKeepingTheirInboxClaim =
    [
        "src/Modules/Buyers/Modules.Buyers.Infrastructure/Signup/BuyersInboxClaims.cs",
        "src/Modules/Notifications/Modules.Notifications.Infrastructure/Persistence/InboxClaims.cs",
    ];

    private const string ProcessedRowInsert = @"\.Add\(new \w*InboxMessage\b";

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

    // Spec 2026-12-13: el inbox simple (sin reclamo) vive en SimpleInbox. Ya no queda ninguna copia fuera de BuildingBlocks: nadie
    // arma su propia fila ya terminada.
    [Fact]
    public void OnlyFilesNotYetMigratedInsertTheirOwnProcessedInboxRow()
    {
        var root = RepositoryRoot();
        var buildingBlocks = Path.Combine(root, "src", "BuildingBlocks") + Path.DirectorySeparatorChar;
        var found = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.StartsWith(buildingBlocks, StringComparison.OrdinalIgnoreCase))
            .Where(path => !IsBuildOutput(path))
            .Where(path => Regex.IsMatch(File.ReadAllText(path), ProcessedRowInsert))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(found);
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

    // Spec 2026-12-13 (11/11): la base tiene una sola semántica de reclamo (la de duración fija, con marca condicional). Sin selector:
    // ni un enum en el espacio de nombres del mecanismo ni una propiedad de modo en sus opciones.
    [Fact]
    public void BuildingBlocksHasASingleClaimSemantics()
    {
        var assembly = Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "BuildingBlocks.Infrastructure.dll"));

        var selectors = assembly.GetTypes()
            .Where(type => type.IsEnum && type.Namespace == "BuildingBlocks.Infrastructure.Messaging")
            .Select(type => type.Name)
            .ToArray();
        var options = assembly.GetType("BuildingBlocks.Infrastructure.Messaging.ClaimedOutboxOptions", throwOnError: true)!;

        Assert.Empty(selectors);
        Assert.Null(options.GetProperty("Mode"));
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
