using System.Reflection;
using System.Text.RegularExpressions;

namespace ArchitectureTests;

/// <summary>
/// Tarjeta 585: el <c>If-Match</c> se lee una sola vez, en <c>BuildingBlocks.Application.IfMatchPrecondition</c>. Es un trinquete: el
/// diccionario de abajo son los archivos de <c>src/</c> (fuera de BuildingBlocks) que todavía leen un ETag por su cuenta, cada uno con
/// su motivo, y sólo puede encoger. Una copia nueva rompe <see cref="OnlyListedFilesReadAnEntityTagOnTheirOwn"/>; migrar una obliga a
/// sacarla de la lista.
/// </summary>
public sealed class IfMatchConsolidationTests
{
    private const string Pending = "Pendiente de migrar (tarjeta 585)";

    // Una lectura propia es un archivo con cualquiera de estas tres firmas: quitar el prefijo débil, quitar las comillas de un ETag
    // o declarar un tipo con IfMatch en el nombre.
    private static readonly Regex[] Signatures =
    [
        new(@"""W/""", RegexOptions.CultureInvariant),
        new(@"Trim\('""'\)", RegexOptions.CultureInvariant),
        new(@"\b(class|record|struct)\s+\w*IfMatch\w*\b", RegexOptions.CultureInvariant),
    ];

    private static readonly Dictionary<string, string> FilesReadingAnEntityTag = new(StringComparer.Ordinal)
    {
        ["src/Modules/Wms/Modules.Wms.Api/LocationEndpoints.cs"] =
            "If-None-Match del GET de ubicaciones escaneables (304), no If-Match: lista separada por comas, W/ sensible a mayúsculas y comparación ordinal con el ETag opaco y sus comillas.",
        ["src/Modules/Storage/Modules.Storage.Infrastructure/ObjectStorage/R2ObjectStorage.cs"] =
            "Quita las comillas del ETag que responde R2 (metadatos S3) para usarlo de checksum; no lee If-Match.",
        ["src/Api/RoleEndpoints.cs"] = Pending,
        ["src/Modules/Ai/Modules.Ai.Api/AiEndpoints.cs"] = Pending,
        ["src/Modules/Automations/Modules.Automations.Api/AutomationsEndpoints.cs"] = Pending,
        ["src/Modules/Catalog/Modules.Catalog.Api/CatalogIfMatch.cs"] = Pending,
        ["src/Modules/Companies/Modules.Companies.Api/CompaniesIfMatch.cs"] = Pending,
        ["src/Modules/Coordinadora/Modules.Coordinadora.Api/CoordinadoraEndpoints.cs"] = Pending,
        ["src/Modules/Customers/Modules.Customers.Api/CustomerEndpoints.cs"] = Pending,
        ["src/Modules/Hr/Modules.Hr.Application/HrIfMatch.cs"] = Pending,
        ["src/Modules/Integrations/Modules.Integrations.Api/IntegrationsEndpoints.cs"] = Pending,
        ["src/Modules/Invoicing/Modules.Invoicing.Api/InvoicingIfMatch.cs"] = Pending,
        ["src/Modules/Loans/Modules.Loans.Api/LoansEndpoints.cs"] = Pending,
        ["src/Modules/Messaging/Modules.Messaging.Api/MessagingEndpoints.cs"] = Pending,
        ["src/Modules/Payroll/Modules.Payroll.Application/PayrollIfMatch.cs"] = Pending,
        ["src/Modules/Pos/Modules.Pos.Api/PosEndpoints.cs"] = Pending,
        ["src/Modules/Projects/Modules.Projects.Api/ProjectsIfMatch.cs"] = Pending,
        ["src/Modules/Purchases/Modules.Purchases.Api/PurchasesIfMatch.cs"] = Pending,
        ["src/Modules/Quotations/Modules.Quotations.Api/CarrierEndpoints.cs"] = Pending,
        ["src/Modules/Quotations/Modules.Quotations.Api/OrderEndpoints.cs"] = Pending,
        ["src/Modules/Quotations/Modules.Quotations.Api/OrdersExportLayoutEndpoints.cs"] = Pending,
        ["src/Modules/Quotations/Modules.Quotations.Api/QuotationsIfMatch.cs"] = Pending,
        ["src/Modules/Scheduling/Modules.Scheduling.Application/SchedulingSupport.cs"] = Pending,
        ["src/Modules/ServiceContracts/Modules.ServiceContracts.Api/ServiceContractsEndpoints.cs"] = Pending,
        ["src/Modules/Shopify/Modules.Shopify.Api/ShopifyEndpoints.cs"] = Pending,
        ["src/Modules/Siigo/Modules.Siigo.Api/SiigoEndpoints.cs"] = Pending,
        ["src/Modules/Store/Modules.Store.Api/StoreEndpoints.cs"] = Pending,
        ["src/Modules/Support/Modules.Support.Api/SupportEndpoints.cs"] = Pending,
        ["src/Modules/Tenancy/Modules.Tenancy.Api/IfMatchHeader.cs"] = Pending,
        ["src/Modules/Tenancy/Modules.Tenancy.Api/MembershipEndpoints.cs"] = Pending,
        ["src/Modules/Wholesale/Modules.Wholesale.Api/WholesaleIfMatch.cs"] = Pending,

    };

    [Fact]
    public void OnlyListedFilesReadAnEntityTagOnTheirOwn()
    {
        var root = RepositoryRoot();
        var buildingBlocks = Path.Combine(root, "src", "BuildingBlocks") + Path.DirectorySeparatorChar;
        var found = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.StartsWith(buildingBlocks, StringComparison.OrdinalIgnoreCase))
            .Where(path => !IsBuildOutput(path))
            .Where(path =>
            {
                var text = File.ReadAllText(path);
                return Signatures.Any(signature => signature.IsMatch(text));
            })
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(FilesReadingAnEntityTag.Keys.Order(StringComparer.Ordinal).ToArray(), found);
    }

    // La lectura común no conoce ASP.NET Core: Hr, Payroll y Scheduling la llaman desde Application con el texto del header.
    [Fact]
    public void TheCommonIfMatchReadingTakesTheHeaderTextWithoutAspNetCore()
    {
        var assembly = Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "BuildingBlocks.Application.dll"));

        var type = assembly.GetType("BuildingBlocks.Application.IfMatchPrecondition", throwOnError: true)!;
        var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
        var aspNetCore = assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? string.Empty)
            .Where(name => name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal))
            .ToArray();

        Assert.NotEmpty(methods);
        Assert.All(methods, method => Assert.Equal(typeof(string), method.GetParameters()[0].ParameterType));
        Assert.Empty(aspNetCore);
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
