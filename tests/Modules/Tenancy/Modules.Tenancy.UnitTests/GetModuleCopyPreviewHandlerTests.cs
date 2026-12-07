using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>Spec 2026-12-07, <c>GET …/modules/copy-preview</c>.</summary>
public sealed class GetModuleCopyPreviewHandlerTests
{
    private static readonly TenantId Operator = TenantId.New();
    private static readonly TenantId Source = TenantId.New();
    private static readonly TenantId Target = TenantId.New();

    private static FixedOperatorTenantReader Reader()
    {
        var reader = new FixedOperatorTenantReader();
        reader.Snapshots[Source] = OperatorSnapshots.Of(Source,
        [
            State(TenantModuleKeys.Wms),
            State(TenantModuleKeys.Catalog),
            State(TenantModuleKeys.Companies),
            // Contratado sin sus dependencias: no es efectivo y no aparece.
            State(TenantModuleKeys.Pipeline),
            State(TenantModuleKeys.Messaging, TenantModuleStatus.Inactive),
        ]) with { DisplayName = "Piloto" };
        reader.Snapshots[Target] = OperatorSnapshots.Of(Target,
        [
            State(TenantModuleKeys.Catalog),
            State(TenantModuleKeys.Companies, TenantModuleStatus.Inactive),
            State(TenantModuleKeys.Messaging),
            // Activo sin dependencias (par roto): el origen no lo tiene efectivo, así que se apaga.
            State(TenantModuleKeys.Quotations),
        ]);
        return reader;
    }

    private static TenantModuleState State(TenantModuleKey key, TenantModuleStatus status = TenantModuleStatus.Active) =>
        new(key, status, DateTimeOffset.UnixEpoch, TenantModuleSources.Signup);

    private static Task<OperatorModuleCopyPreviewDto> AskAsync(
        FixedOperatorTenantReader reader, TenantId target, Guid? source, IExecutionContext? context = null) =>
        new GetModuleCopyPreviewHandler(
                reader, context ?? new OperatorContext(Operator, OperatorPermissions.TenantsRead),
                new FixedOperatorTenant(Operator.Value), new GetModuleCopyPreviewValidator())
            .HandleAsync(new GetModuleCopyPreviewQuery(Operator, target, source), TestContext.Current.CancellationToken);

    [Fact]
    public async Task ANonOperatorIsForbiddenBeforeLookingUpAnything()
    {
        var reader = Reader();

        await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            AskAsync(reader, Target, Source.Value, new OperatorContext(Operator, OperatorPermissions.ModulesManage)));
        Assert.Empty(reader.Asked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMissingSourceParameterOrTheTargetItselfIsAValidationError(bool sameAsTarget)
    {
        var reader = Reader();

        var error = await Assert.ThrowsAsync<ValidationException>(() =>
            AskAsync(reader, Target, sameAsTarget ? Target.Value : null));

        Assert.Equal("sourceTenantId", Assert.Single(error.Errors).PropertyName);
        Assert.Empty(reader.Asked);
    }

    [Fact]
    public async Task AMissingTargetIsNotFound()
    {
        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            AskAsync(Reader(), TenantId.New(), Source.Value));

        Assert.Equal("tenancy.tenant.not_found", error.Code);
    }

    [Fact]
    public async Task AMissingSourceIsItsOwnDomainError()
    {
        var error = await Assert.ThrowsAsync<TenantDomainException>(() =>
            AskAsync(Reader(), Target, Guid.CreateVersion7()));

        Assert.Equal("tenancy.modules.copy_source_not_found", error.Code);
    }

    [Fact]
    public async Task ThePreviewListsWhatWouldBeTurnedOnTurnedOffAndKept()
    {
        var preview = await AskAsync(Reader(), Target, Source.Value);

        Assert.Equal((Source.Value, "Piloto"), (preview.SourceTenantId, preview.SourceDisplayName));
        Assert.Equal(["companies", "wms"], preview.ToActivate);
        Assert.Equal(["quotations", "messaging"], preview.ToDeactivate);
        Assert.Equal(["catalog"], preview.Unchanged);
    }

    [Fact]
    public async Task ASourceWithoutModulesShowsEverythingAsTurnedOff()
    {
        var reader = Reader();
        reader.Snapshots[Source] = OperatorSnapshots.Of(Source, []);

        var preview = await AskAsync(reader, Target, Source.Value);

        Assert.Empty(preview.ToActivate);
        Assert.Equal(["catalog", "quotations", "messaging"], preview.ToDeactivate);
        Assert.Empty(preview.Unchanged);
    }
}
