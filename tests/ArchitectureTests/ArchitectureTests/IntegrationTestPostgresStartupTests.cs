using System.Text.RegularExpressions;

namespace ArchitectureTests;

/// <summary>
/// Every test Postgres container starts through <c>StartWithCleanPoolAsync</c> (card 727). Npgsql keeps one pool per connection
/// string and process, and the published port is all that tells two containers apart: a plain <c>StartAsync</c> on a recycled port
/// hands the new host a connection of the container that is gone. The only place allowed to start one by hand is the support itself.
///
/// A source scan, like <see cref="IntegrationTestSeedPinTests"/>: the harnesses live in test projects this one does not reference.
/// Comments and string literals are dropped first, so the samples below do not count.
/// </summary>
public sealed class IntegrationTestPostgresStartupTests
{
    private const string Support = "PostgresContainerStartup.cs";

    private static readonly Regex CommentsAndStrings = new(
        """"
        """[\s\S]*?"""|@"(?:""|[^"])*"|"(?:\\.|[^"\\\r\n])*"|'(?:\\.|[^'\\\r\n])'|//[^\r\n]*|/\*[\s\S]*?\*/
        """",
        RegexOptions.Compiled);

    private static readonly Regex Builder = new(@"new\s+(?:[\w.]+\.)?PostgreSqlBuilder\s*\(", RegexOptions.Compiled);

    private static readonly Regex CleanStart = new(@"\.StartWithCleanPoolAsync\s*\(", RegexOptions.Compiled);

    // Fields, parameters and locals of a Postgres container, by declared type or by what builds them.
    private static readonly Regex DeclaredContainer = new(
        @"\bPostgreSqlContainer\??\s+(\w+)|\b(\w+)\s*=\s*new\s+(?:[\w.]+\.)?PostgreSqlBuilder\b", RegexOptions.Compiled);

    // A lambda or a `var` carries no type: these variable names cover them. Lower case only, so MigratedPostgres.StartAsync is not one.
    private static readonly Regex PlainStart = new(@"\b(\w+)[!?]?\s*\.\s*StartAsync\s*\(", RegexOptions.Compiled);

    private static readonly Regex ContainerName = new(@"^(?=_?[a-z])\w*?(?i:container|postgres|database|server)$", RegexOptions.Compiled);

    [Fact]
    public void EveryTestPostgresStartsWithACleanPool()
    {
        var files = Directory
            .EnumerateFiles(Path.Combine(RepositoryRoot(), "tests"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && Path.GetFileName(file) != Support)
            .ToArray();

        var offenders = files
            .Where(file => StartsWithoutTheSupport(File.ReadAllText(file)))
            .Select(file => Path.GetRelativePath(RepositoryRoot(), file))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(files);
        Assert.True(
            offenders.Length == 0,
            "These test files start a Postgres container without StartWithCleanPoolAsync (tests/Shared/" + Support + "), so a "
                + "recycled port can hand the new host a dead pooled connection (card 727): " + string.Join(", ", offenders));
    }

    [Theory]
    [InlineData("PostgreSqlContainer box; await box.StartAsync(ct);")]
    [InlineData("var box = new PostgreSqlBuilder(image).Build(); await box.StartAsync(ct);")]
    [InlineData("await new PostgreSqlBuilder(image).Build().StartAsync(ct);")]
    [InlineData("using Testcontainers.PostgreSql; start: (database, ct) => database.StartAsync(ct)")]
    public void APlainStartIsCaught(string source) => Assert.True(StartsWithoutTheSupport(source));

    [Theory]
    [InlineData("var box = new PostgreSqlBuilder(image).Build(); await box.StartWithCleanPoolAsync(ct);")]
    [InlineData("PostgreSqlContainer box; await host.StartAsync(ct); // box.StartAsync(ct)")]
    [InlineData("var server = new ValkeyBuilder().Build(); await server.StartAsync(ct);")]
    [InlineData("using Testcontainers.PostgreSql; await MigratedPostgres.StartAsync(migrate, ct);")]
    public void ACleanStartAndOtherThingsThatStartPass(string source) => Assert.False(StartsWithoutTheSupport(source));

    private static bool StartsWithoutTheSupport(string source)
    {
        var code = CommentsAndStrings.Replace(source, " ");
        if (!code.Contains("PostgreSql", StringComparison.Ordinal))
        {
            return false;
        }

        // Catches what has no name to follow, such as Build().StartAsync() on a builder.
        if (Builder.Count(code) > CleanStart.Count(code))
        {
            return true;
        }

        var containers = DeclaredContainer.Matches(code)
            .Select(match => match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value)
            .ToHashSet(StringComparer.Ordinal);

        return PlainStart.Matches(code)
            .Select(match => match.Groups[1].Value)
            .Any(name => containers.Contains(name) || ContainerName.IsMatch(name));
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Backend.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException($"Backend.slnx was not found walking up from {AppContext.BaseDirectory}.");
    }
}
