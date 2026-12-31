using BuildingBlocks.Application;
using Modules.Hr.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Hr.UnitTests;

public sealed class GetHrFileDownloadUrlHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid OtherTenant = Guid.Parse("01900000-0000-7000-8000-000000000009");
    private static readonly Guid File = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
    private static readonly Uri Signed = new("https://files.test/signed");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class World(HashSet<HrDocumentKind> kinds, params string[] permissions)
    {
        public readonly FakeContext Context = new(Tenant, permissions);
        public readonly FakeUsage Usage = new(kinds);
        public readonly FakeStore Store = new();

        public Task<HrDownloadUrlDto> AskAsync(Guid? tenantId = null) =>
            new GetHrFileDownloadUrlHandler(Context, new FakeModules(), Usage, Store)
                .HandleAsync(new GetHrFileDownloadUrlQuery(tenantId ?? Tenant, File), Ct);
    }

    private sealed class FakeContext(Guid tenantId, string[] permissions) : IExecutionContext
    {
        public Guid SubjectId => Guid.NewGuid();

        public TenantId TenantId => new(tenantId);

        public bool HasPermission(string permission) => permissions.Contains(permission);
    }

    private sealed class FakeModules : ITenantModules
    {
        public Task<TenantModuleSet?> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<TenantModuleSet?>(null);
    }

    private sealed class FakeUsage(HashSet<HrDocumentKind> kinds) : IHrDocumentUsage
    {
        public bool Asked;

        public Task<IReadOnlySet<Guid>> FindUsedAsync(
            Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlySet<HrDocumentKind>> FindKindsAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken)
        {
            Asked = true;
            return Task.FromResult<IReadOnlySet<HrDocumentKind>>(kinds);
        }
    }

    private sealed class FakeStore : IHrDocumentStore
    {
        public bool Signed_;

        public Task<HrUploadSession> OpenUploadAsync(
            Guid tenantId, string fileName, string mimeType, long sizeBytes, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<HrDocumentFile> CompleteAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Uri?> CreateDownloadUrlAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken)
        {
            Signed_ = true;
            return Task.FromResult<Uri?>(Signed);
        }
    }

    [Fact]
    public async Task AMedicalExamFileWithOnlyContractReadIsDenied()
    {
        var world = new World([HrDocumentKind.MedicalExam], HrPermissions.ContractRead);

        var thrown = await Assert.ThrowsAsync<RequestForbiddenException>(() => world.AskAsync());

        Assert.Equal("authorization.denied", thrown.Code);
        Assert.False(world.Store.Signed_);
    }

    [Fact]
    public async Task AMedicalExamFileWithMedicalPermissionsIsSigned()
    {
        var world = new World(
            [HrDocumentKind.MedicalExam], HrPermissions.ContractRead, HrPermissions.EmployeeRead, HrPermissions.MedicalRead);

        var result = await world.AskAsync();

        Assert.Equal("https://files.test/signed", result.Url);
    }

    [Fact]
    public async Task AContractFileWithContractReadIsSigned()
    {
        var world = new World([HrDocumentKind.Contract], HrPermissions.ContractRead);

        var result = await world.AskAsync();

        Assert.Equal("https://files.test/signed", result.Url);
    }

    [Fact]
    public async Task AFileOfBothKindsNeedsTheMedicalPermissions()
    {
        var world = new World([HrDocumentKind.Contract, HrDocumentKind.MedicalExam], HrPermissions.ContractRead);

        var thrown = await Assert.ThrowsAsync<RequestForbiddenException>(() => world.AskAsync());

        Assert.Equal("authorization.denied", thrown.Code);
        Assert.False(world.Store.Signed_);
    }

    [Fact]
    public async Task AFileNamedByNoRecordIsFileNotFound()
    {
        var world = new World([], HrPermissions.ContractRead);

        var thrown = await Assert.ThrowsAsync<ResourceNotFoundException>(() => world.AskAsync());

        Assert.Equal("hr.file.not_found", thrown.Code);
        Assert.False(world.Store.Signed_);
    }

    [Fact]
    public async Task AnotherTenantIsDeniedBeforeLookingAtTheFile()
    {
        var world = new World([HrDocumentKind.Contract], HrPermissions.ContractRead);

        var thrown = await Assert.ThrowsAsync<RequestForbiddenException>(() => world.AskAsync(OtherTenant));

        Assert.Equal("authorization.denied", thrown.Code);
        Assert.False(world.Usage.Asked);
    }

    [Fact]
    public async Task AResumeFileAlsoNeedsEmployeeRead()
    {
        var onlyContract = new World([HrDocumentKind.Resume], HrPermissions.ContractRead);
        var both = new World([HrDocumentKind.Resume], HrPermissions.ContractRead, HrPermissions.EmployeeRead);

        var thrown = await Assert.ThrowsAsync<RequestForbiddenException>(() => onlyContract.AskAsync());
        var result = await both.AskAsync();

        Assert.Equal("authorization.denied", thrown.Code);
        Assert.False(onlyContract.Store.Signed_);
        Assert.Equal("https://files.test/signed", result.Url);
    }
}
