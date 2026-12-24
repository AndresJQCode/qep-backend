using System.Reflection;
using System.Text.RegularExpressions;

namespace ArchitectureTests;

/// <summary>
/// Tarjeta 585: el <c>If-Match</c> se lee una sola vez, en <c>BuildingBlocks.Application.IfMatchPrecondition</c>. Es un trinquete: el
/// diccionario de abajo son los archivos de <c>src/</c> (todo, salvo <c>IfMatchPrecondition.cs</c>) que leen un ETag por su cuenta y no son
/// un If-Match. La prueba garantiza tres cosas: cada archivo listado lleva su motivo (<see cref="EveryListedFileSaysWhyAndNoneIsPendingMigration"/>),
/// ninguno dice «Pendiente», y todo archivo nuevo que lea el tag por su cuenta (con alguna de las firmas de abajo) rompe
/// <see cref="OnlyListedFilesReadAnEntityTagOnTheirOwn"/> hasta que se migre o se liste con su motivo. No impone que la lista encoja.
/// </summary>
public sealed class IfMatchConsolidationTests
{
    // Una lectura propia es un archivo con cualquiera de estas firmas: quitar el prefijo débil (el literal "W/" o TrimStart('W'), quitar las
    // comillas de un ETag con Trim/TrimStart/TrimEnd y un solo carácter o con un arreglo de caracteres, o declarar un tipo con IfMatch en
    // el nombre.
    private static readonly Regex[] Signatures =
    [
        new(@"""W/""", RegexOptions.CultureInvariant),
        new(@"TrimStart\('W'", RegexOptions.CultureInvariant),
        new(@"TrimStart\(""W/""", RegexOptions.CultureInvariant),
        new(@"Trim(Start|End)?\('""'\)", RegexOptions.CultureInvariant),
        new(@"Trim(Start|End)?\(new\s*(char)?\s*\[\]", RegexOptions.CultureInvariant),
        new(@"\b(class|record|struct)\s+\w*IfMatch\w*\b", RegexOptions.CultureInvariant),
    ];

    // Una firma por forma de esquivar la lectura común: si una deja de atraparla, esta prueba lo dice sin depender de un archivo de src/.
    [Theory]
    [InlineData("""var tag = value.Trim('"');""")]
    [InlineData("""var tag = value.TrimStart('"');""")]
    [InlineData("""var tag = value.TrimEnd('"');""")]
    [InlineData("""var tag = value.Trim(new[] { '"' });""")]
    [InlineData("""var tag = value.Trim(new char[] { '"' });""")]
    [InlineData("""var tag = value.TrimStart('W').TrimStart('/');""")]
    [InlineData("""var tag = value.TrimStart("W/");""")]
    [InlineData("""var weak = value.StartsWith("W/");""")]
    [InlineData("""public sealed class RoleIfMatchReader { }""")]
    public void EverySignatureCatchesItsForm(string source) =>
        Assert.Contains(Signatures, signature => signature.IsMatch(source));

    // El único archivo que puede leer el If-Match: la lectura común, en BuildingBlocks.Application. Todo lo demás de src/ cuenta, BuildingBlocks incluido.
    private const string CommonReading = "IfMatchPrecondition.cs";

    private static readonly Dictionary<string, string> FilesReadingAnEntityTag = new(StringComparer.Ordinal)
    {
        ["src/Modules/Wms/Modules.Wms.Api/LocationEndpoints.cs"] =
            "If-None-Match del GET de ubicaciones escaneables (304), no If-Match: lista separada por comas, W/ sensible a mayúsculas y comparación ordinal con el ETag opaco y sus comillas.",
        ["src/Modules/Storage/Modules.Storage.Infrastructure/ObjectStorage/R2ObjectStorage.cs"] =
            "Quita las comillas del ETag que responde R2 (metadatos S3) para usarlo de checksum; no lee If-Match.",
    };

    [Fact]
    public void OnlyListedFilesReadAnEntityTagOnTheirOwn()
    {
        var root = RepositoryRoot();
        var found = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !string.Equals(Path.GetFileName(path), CommonReading, StringComparison.OrdinalIgnoreCase))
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

    // La lista sólo guarda lo que se queda por diseño: cada archivo dice por qué y ninguno espera migrar.
    [Fact]
    public void EveryListedFileSaysWhyAndNoneIsPendingMigration()
    {
        var withoutReason = FilesReadingAnEntityTag
            .Where(entry => string.IsNullOrWhiteSpace(entry.Value) || entry.Value.StartsWith("Pendiente", StringComparison.Ordinal))
            .Select(entry => entry.Key)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(withoutReason);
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
