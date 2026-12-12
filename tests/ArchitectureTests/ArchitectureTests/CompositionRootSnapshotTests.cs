using System.Collections;
using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Authorization.Application;

namespace ArchitectureTests;

/// <summary>
/// Prueba de caracterización **temporal** de la partición de <c>QepServiceCollectionExtensions</c> (spec 2026-12-12): compara el contenedor
/// real contra dos fotos de texto tomadas en <c>develop</c> antes de mover nada. La foto de servicios agrupa por tipo de servicio y
/// conserva el orden de registro dentro de cada tipo (lo que deciden <c>IEnumerable&lt;T&gt;</c>, «el último gana», <c>TryAdd</c>, el
/// arranque de los <c>IHostedService</c> y los decoradores); la de políticas lista cada política con sus esquemas y requisitos.
/// Se borra al final de la rama: si quedara, cada rama que registre algo tendría que regenerar las fotos.
/// </summary>
public sealed class CompositionRootSnapshotTests
{
    /// <summary>Con <c>1</c>, las pruebas escriben las fotos en vez de compararlas. Nunca se pone en el gate.</summary>
    private const string WriteVariable = "QEP_WRITE_COMPOSITION_SNAPSHOT";

    private const string SnapshotFolder = "tests/ArchitectureTests/ArchitectureTests/Snapshots";
    private const string ServicesFile = SnapshotFolder + "/composition-root.services.txt";
    private const string PoliciesFile = SnapshotFolder + "/composition-root.policies.txt";

    [Fact]
    public void TheRegisteredServicesMatchTheSnapshot()
    {
        var services = CompositionRootTests.BuildPlatformServices();

        // Agrupado por tipo (orden ordinal entre tipos) y en orden de registro dentro de cada tipo.
        var lines = services
            .Select((descriptor, index) => (Descriptor: descriptor, Index: index))
            .GroupBy(entry => entry.Descriptor.ServiceType.ToString(), StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .SelectMany(group => group.OrderBy(entry => entry.Index).Select(entry => DescribeDescriptor(entry.Descriptor)))
            .ToArray();

        MatchSnapshot(ServicesFile, lines);
    }

    [Fact]
    public void TheAuthorizationPoliciesMatchTheSnapshot()
    {
        using var provider = CompositionRootTests.BuildPlatformServices().BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<AuthorizationOptions>>().Value;

        var lines = new List<string>
        {
            "DEFAULT | " + DescribePolicy(options.DefaultPolicy),
            "FALLBACK | " + (options.FallbackPolicy is null ? "none" : DescribePolicy(options.FallbackPolicy)),
        };
        foreach (var name in PolicyNames(options).OrderBy(name => name, StringComparer.Ordinal))
        {
            lines.Add(name + " | " + DescribePolicy(options.GetPolicy(name)!));
        }

        MatchSnapshot(PoliciesFile, lines.ToArray());
    }

    private static string DescribeDescriptor(ServiceDescriptor descriptor)
    {
        var key = descriptor.IsKeyedService
            ? $"{descriptor.ServiceKey?.GetType().Name}:{descriptor.ServiceKey}"
            : "-";
        string implementation;
        if (descriptor.IsKeyedService)
        {
            implementation = descriptor.KeyedImplementationType is not null
                ? "type:" + descriptor.KeyedImplementationType
                : descriptor.KeyedImplementationInstance is not null
                    ? DescribeInstance(descriptor.KeyedImplementationInstance)
                    : "factory:" + descriptor.KeyedImplementationFactory!.Method.ReturnType;
        }
        else
        {
            implementation = descriptor.ImplementationType is not null
                ? "type:" + descriptor.ImplementationType
                : descriptor.ImplementationInstance is not null
                    ? DescribeInstance(descriptor.ImplementationInstance)
                    : "factory:" + descriptor.ImplementationFactory!.Method.ReturnType;
        }

        // Nunca Method.Name de una fábrica: el compilador lo genera y cambia al mover la lambda de método.
        return $"{descriptor.ServiceType} | {descriptor.Lifetime} | {key} | {implementation}";
    }

    // Una instancia se identifica por su tipo y, cuando es lo que decide el catálogo de permisos y roles, por todo su contenido.
    private static string DescribeInstance(object instance) =>
        instance switch
        {
            PermissionDefinition permission =>
                "instance:" + Escape(
                    $"{permission.Permission}|{permission.DisplayName}|{permission.Description}|{permission.Category}|{permission.RiskLevel}"
                    + $"|{(permission.RequiredModules is null ? "null" : string.Join(",", permission.RequiredModules.Select(module => module.Value)))}"
                    + $"|{permission.Shape}"),
            RoleDefinition role =>
                "instance:" + Escape(
                    $"{role.Role}|{role.DisplayName}|{role.Description}|{role.Category}|{role.RiskLevel}|{string.Join(",", role.Permissions)}"),
            RoleTemplate template =>
                "instance:" + Escape(
                    $"{template.Key}|{template.DisplayName}|{template.Description}|{string.Join(",", template.Permissions)}|{template.RequiredModule?.Value}"),
            _ => "instance:" + instance.GetType(),
        };

    private static string DescribePolicy(AuthorizationPolicy policy) =>
        $"schemes=[{string.Join(",", policy.AuthenticationSchemes)}] requirements=[{string.Join("; ", policy.Requirements.Select(DescribeRequirement))}]";

    private static string DescribeRequirement(IAuthorizationRequirement requirement)
    {
        var details = requirement.GetType()
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.GetIndexParameters().Length == 0)
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .Select(property => $"{property.Name}={DescribeValue(property.GetValue(requirement))}");
        return $"{requirement.GetType()}({string.Join(",", details)})";
    }

    private static string DescribeValue(object? value) =>
        value switch
        {
            null => "null",
            string text => text,
            IEnumerable items => "[" + string.Join(",", items.Cast<object?>().Select(DescribeValue)) + "]",
            _ => value.ToString() ?? string.Empty,
        };

    // Los nombres de las políticas no se exponen: salen del mapa interno de AuthorizationOptions, como ConnectionSlotsLockTests lee constantes internas.
    private static string[] PolicyNames(AuthorizationOptions options)
    {
        const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
        foreach (var member in typeof(AuthorizationOptions).GetMembers(Flags))
        {
            var value = member switch
            {
                PropertyInfo { Name: "PolicyMap" } property => property.GetValue(options),
                FieldInfo { Name: "PolicyMap" or "_policyMap" } field => field.GetValue(options),
                _ => null,
            };
            if (value is IDictionary dictionary)
            {
                return dictionary.Keys.Cast<string>().ToArray();
            }
        }

        throw new InvalidOperationException(
            "AuthorizationOptions ya no guarda sus políticas en PolicyMap: " + string.Join(", ", typeof(AuthorizationOptions).GetMembers(Flags).Select(member => member.Name)));
    }

    private static string Escape(string text) => text.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);

    private static void MatchSnapshot(string relativePath, string[] actual)
    {
        if (Environment.GetEnvironmentVariable(WriteVariable) == "1")
        {
            var target = Path.Combine(RepositoryRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, string.Join("\n", actual) + "\n", new UTF8Encoding(false));
            return;
        }

        var expected = File.ReadAllText(RepositoryFile(relativePath))
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .TrimEnd('\n')
            .Split('\n');

        var differences = new List<string>();
        for (var index = 0; index < Math.Max(expected.Length, actual.Length) && differences.Count < 20; index++)
        {
            var before = index < expected.Length ? expected[index] : "<sin línea>";
            var after = index < actual.Length ? actual[index] : "<sin línea>";
            if (!string.Equals(before, after, StringComparison.Ordinal))
            {
                differences.Add($"línea {index + 1}:{Environment.NewLine}  foto:   {before}{Environment.NewLine}  actual: {after}");
            }
        }

        Assert.True(
            differences.Count == 0 && expected.Length == actual.Length,
            $"{relativePath}: la foto tiene {expected.Length} líneas y el contenedor {actual.Length}. Primeras diferencias:{Environment.NewLine}"
                + string.Join(Environment.NewLine, differences));
    }

    private static string RepositoryFile(string relativePath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"No se encontró {relativePath} subiendo desde {AppContext.BaseDirectory}.");
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "tests", "ArchitectureTests", "ArchitectureTests")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException($"No se encontró la raíz del repositorio subiendo desde {AppContext.BaseDirectory}.");
    }
}
