using System.Reflection;
using System.Text.RegularExpressions;

namespace ArchitectureTests;

/// <summary>
/// Spec 2026-12-11 (limitadores de Soporte compartidos): toda política de ventana fija de <c>Program.cs</c> cuenta por
/// <c>SharedRateLimitPartitions.FixedWindow</c> con su propio nombre. Una que use <c>RateLimitPartition.GetFixedWindowLimiter</c>
/// cuenta en la memoria de cada pod (con N réplicas admite N veces su cuota) y no da error; una que preste el nombre de otra
/// compartiría su contador en Valkey. Las políticas salen por reflexión de <c>Api.RateLimiterPolicies</c>: una nueva entra sola.
/// </summary>
public sealed class RateLimiterPolicyTests
{
    // El webhook de Meta es concurrencia (no ventana fija) y protege al pod: no se cuenta entre pods.
    private static readonly string[] NotFixedWindow = ["Webhook"];

    [Fact]
    public void EveryFixedWindowPolicyCountsThroughSharedRateLimitPartitions()
    {
        var program = File.ReadAllText(RepositoryFile("src/Api/Program.cs"));

        var offenders = PoliciesNotSharedFixedWindow(program, FixedWindowPolicyNames());

        Assert.True(offenders.Count == 0,
            "Estas políticas de Program.cs no pasan por Shared(httpContext).FixedWindow con su propio nombre, o Program.cs usa "
            + "RateLimitPartition.Get*Limiter: contarían en memoria de cada pod y no en Valkey (spec 2026-12-11). Regístralas "
            + "como StorefrontSubmit: " + string.Join(", ", offenders));
    }

    /// <summary>Positivo de control: la prueba de arriba no estaría mirando nada si la lista saliera vacía.</summary>
    [Fact]
    public void TheCheckSeesEveryFixedWindowPolicy()
    {
        var names = FixedWindowPolicyNames();

        Assert.NotEmpty(names);
        Assert.Contains("SupportPublicLookup", names);
        Assert.Contains("StorefrontSubmit", names);
        Assert.DoesNotContain("Webhook", names);
    }

    /// <summary>La detección, con un <c>Program.cs</c> de juguete: una política por pod y una con nombre prestado se ven.</summary>
    [Fact]
    public void APerPodOrBorrowedNamePolicyIsDetected()
    {
        const string program = """
            options.AddPolicy(
                RateLimiterPolicies.Good,
                httpContext => Shared(httpContext).FixedWindow(
                    RateLimiterPolicies.Good,
                    "ip",
                    new FixedWindowRateLimiterOptions { PermitLimit = 1 }));
            options.AddPolicy(
                RateLimiterPolicies.PerPod,
                httpContext => RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: "ip",
                    factory: _ => new FixedWindowRateLimiterOptions { PermitLimit = 1 }));
            options.AddPolicy(
                RateLimiterPolicies.Borrowed,
                httpContext => Shared(httpContext).FixedWindow(
                    RateLimiterPolicies.Good,
                    "ip",
                    new FixedWindowRateLimiterOptions { PermitLimit = 1 }));
            """;

        var offenders = PoliciesNotSharedFixedWindow(program, ["Good", "PerPod", "Borrowed"]);

        Assert.Equal(["PerPod", "Borrowed", "RateLimitPartition.GetFixedWindowLimiter"], offenders);
    }

    private static List<string> FixedWindowPolicyNames() =>
        typeof(global::Api.RateLimiterPolicies)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => field.Name)
            .Where(name => !NotFixedWindow.Contains(name, StringComparer.Ordinal))
            .ToList();

    private static List<string> PoliciesNotSharedFixedWindow(string program, IEnumerable<string> policyNames)
    {
        var offenders = policyNames
            .Where(name => !Regex.IsMatch(
                program,
                @"options\.AddPolicy\(\s*RateLimiterPolicies\." + name + @"\s*,\s*\w+\s*=>\s*Shared\(\w+\)\.FixedWindow\(\s*RateLimiterPolicies\." + name + @"\s*,"))
            .ToList();

        offenders.AddRange(Regex.Matches(program, @"RateLimitPartition\.(GetFixedWindowLimiter|GetSlidingWindowLimiter|GetTokenBucketLimiter)")
            .Select(match => match.Value)
            .Distinct(StringComparer.Ordinal));

        return offenders;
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
}
