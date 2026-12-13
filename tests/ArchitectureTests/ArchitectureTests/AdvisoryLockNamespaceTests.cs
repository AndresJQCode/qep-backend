using System.Reflection;
using System.Text.RegularExpressions;
using BuildingBlocks.Application;

namespace ArchitectureTests;

/// <summary>
/// Los candados de Postgres de dos claves (<c>pg_advisory_xact_lock(int, int)</c>) comparten un solo espacio de primeras claves: dos
/// candados con el mismo namespace hacen fila por nada cuando coincide el hash de la segunda. Por eso los namespaces viven juntos en
/// <see cref="AdvisoryLockNamespaces"/> y esta prueba los amarra: ningún valor se repite y ninguno se declara fuera del catálogo.
/// </summary>
public sealed partial class AdvisoryLockNamespaceTests
{
    [Fact]
    public void EveryTwoKeyNamespaceIsUnique()
    {
        var catalog = typeof(AdvisoryLockNamespaces)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field is { IsLiteral: true } && field.FieldType == typeof(int))
            .Select(field => (field.Name, Value: (int)field.GetRawConstantValue()!))
            .ToArray();

        Assert.NotEmpty(catalog);
        var repeated = catalog
            .GroupBy(entry => entry.Value)
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Key}: {string.Join(", ", group.Select(entry => entry.Name))}")
            .ToArray();
        Assert.True(
            repeated.Length == 0,
            "Estos namespaces de advisory lock se repiten en AdvisoryLockNamespaces: " + string.Join("; ", repeated));
    }

    [Fact]
    public void NoTwoKeyNamespaceIsDeclaredOutsideTheCatalog()
    {
        var source = Path.Combine(RepositoryRoot(), "src");
        var catalogFile = Path.Combine(source, "BuildingBlocks", "BuildingBlocks.Application", "AdvisoryLockNamespaces.cs");
        Assert.True(File.Exists(catalogFile), "No existe el catálogo " + catalogFile);

        var declaredOutside = Directory
            .EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path) && !path.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => !string.Equals(path, catalogFile, StringComparison.OrdinalIgnoreCase))
            .Where(path => NumericNamespace().IsMatch(File.ReadAllText(path)))
            .Select(path => Path.GetRelativePath(source, path).Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            declaredOutside.Length == 0,
            "Estos archivos declaran un namespace de advisory lock numérico fuera de AdvisoryLockNamespaces (usa un alias del catálogo): "
                + string.Join(", ", declaredOutside));
    }

    private static bool IsBuildOutput(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    // «const int ...Namespace... = <dígitos>»: la forma con la que cada módulo declaraba su primera clave.
    [GeneratedRegex(@"\bconst\s+int\s+\w*Namespace\w*\s*=\s*\d+", RegexOptions.CultureInvariant)]
    private static partial Regex NumericNamespace();

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "BuildingBlocks")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException($"No se encontró la raíz del repositorio subiendo desde {AppContext.BaseDirectory}.");
    }
}
