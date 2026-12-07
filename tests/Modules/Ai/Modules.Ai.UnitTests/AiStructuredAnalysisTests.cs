using Modules.Ai.Application;
using Modules.Ai.Domain;

namespace Modules.Ai.UnitTests;

/// <summary>
/// Spec 2026-12-07 (reubicación asistida por IA) §5: el análisis estructurado que Ai ofrece a otros módulos. Sin proveedor real: el
/// modelo, la cuenta, el catálogo y el módulo son dobles.
/// </summary>
public sealed class AiStructuredAnalysisTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();

    private readonly AnalysisModules _modules = new();
    private readonly AnalysisCredentials _credentials = new();
    private readonly AnalysisCatalog _catalog = new();

    [Fact]
    public async Task WithTheAiModuleOffItIsModuleOffAndCallsNothing()
    {
        _modules.Enabled = false;

        var availability = await Analysis().DescribeAsync(TenantId, CancellationToken.None);

        Assert.Equal(new AiAnalysisAvailability(false, "module_off"), availability);
        Assert.Equal(0, _credentials.Described);
        Assert.Equal(0, _credentials.Resolved);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Paused")]
    [InlineData("NeedsAttention")]
    public async Task WithoutAnActiveConnectionItIsNoProviderKey(string? status)
    {
        _credentials.Connect(AiProviders.Anthropic, status);
        _credentials.Connect(AiProviders.OpenAi, status);

        var availability = await Analysis().DescribeAsync(TenantId, CancellationToken.None);

        Assert.Equal(new AiAnalysisAvailability(false, "no_provider_key"), availability);
    }

    [Fact]
    public async Task ThePlatformDefaultProviderWinsWhenBothAreActive()
    {
        _catalog.DefaultProvider = AiProviders.OpenAi;
        _credentials.Connect(AiProviders.Anthropic, "Active");
        _credentials.Connect(AiProviders.OpenAi, "Active");

        var availability = await Analysis().DescribeAsync(TenantId, CancellationToken.None);

        Assert.Equal(new AiAnalysisAvailability(true, null), availability);
    }

    [Fact]
    public async Task WithOnlyTheOtherProviderActiveItUsesThatOneAndItsDefaultModel()
    {
        _credentials.Connect(AiProviders.Anthropic, null);
        _credentials.Connect(AiProviders.OpenAi, "Active");

        var availability = await Analysis().DescribeAsync(TenantId, CancellationToken.None);

        Assert.Equal(new AiAnalysisAvailability(true, null), availability);
    }

    [Fact]
    public async Task AProviderWithoutAvailableModelsIsSkipped()
    {
        _catalog.Unavailable(AiProviders.Anthropic);
        _credentials.Connect(AiProviders.Anthropic, "Active");

        var availability = await Analysis().DescribeAsync(TenantId, CancellationToken.None);

        Assert.Equal(new AiAnalysisAvailability(false, "no_provider_key"), availability);
    }

    private AiStructuredAnalysis Analysis() => new(_modules, _credentials, _catalog);

    private sealed class AnalysisModules : IAiModuleStatus
    {
        public bool Enabled { get; set; } = true;

        public Task<bool> IsEnabledAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(Enabled);
    }

    private sealed class AnalysisCredentials : IAiProviderCredentials
    {
        private readonly Dictionary<AiProvider, (Guid ConnectionId, string? Status)> _connections = [];

        public int Described { get; private set; }

        public int Resolved { get; private set; }

        public void Connect(AiProvider provider, string? status) => _connections[provider] = (Guid.CreateVersion7(), status);

        public Task<AiCredentialResolution> ResolveAsync(Guid tenantId, AiProvider provider, CancellationToken cancellationToken)
        {
            Resolved++;
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<AiProviderConnectionState>> DescribeAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            Described++;
            IReadOnlyList<AiProviderConnectionState> states =
            [
                .. AiProviders.All.Select(provider => _connections.TryGetValue(provider, out var connection) && connection.Status is not null
                    ? new AiProviderConnectionState(provider, true, connection.ConnectionId, connection.Status)
                    : new AiProviderConnectionState(provider, true, null, null)),
            ];
            return Task.FromResult(states);
        }

        public Task MarkNeedsAttentionAsync(Guid tenantId, Guid connectionId, string failureCode, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class AnalysisCatalog : IAiModelCatalog
    {
        private readonly Dictionary<AiProvider, IReadOnlyList<AiModelDefinition>> _models = new()
        {
            [AiProviders.Anthropic] =
            [
                Model("claude-first", isDefault: false, effort: "low"),
                Model("claude-default", isDefault: true, effort: "medium"),
            ],
            [AiProviders.OpenAi] = [Model("gpt-first", isDefault: false), Model("gpt-default", isDefault: true)],
        };

        public AiProvider DefaultProvider { get; set; } = AiProviders.Anthropic;

        public IReadOnlyList<AiProviderModels> Providers => [.. AiProviders.All.Select(provider => new AiProviderModels(provider, _models[provider]))];

        public void Unavailable(AiProvider provider) =>
            _models[provider] = [.. _models[provider].Select(model => model with { Available = false })];

        private static AiModelDefinition Model(string id, bool isDefault, string? effort = null) =>
            new(id, id, id, isDefault, true, effort);
    }
}
