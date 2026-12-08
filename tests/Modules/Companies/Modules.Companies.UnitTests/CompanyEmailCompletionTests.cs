using BuildingBlocks.Application;
using Modules.Companies.Application;
using Modules.Companies.Domain;

namespace Modules.Companies.UnitTests;

/// <summary>
/// El llenado del correo que hace el sistema cuando Mayorista invita o edita un distribuidor (spec 2026-12-08): sin
/// <c>IExecutionContext</c>, con el actor explícito, y sin escribir nada si la empresa ya tenía correo.
/// </summary>
public sealed class CompanyEmailCompletionTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid ActorId = Guid.Parse("01900000-0000-7000-8000-000000000002");
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryCompanyRepository _repository = new();
    private readonly NoOpUnitOfWork _unitOfWork = new();
    private readonly RecordingAudit _audit = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private CompanyEmailCompletion Sut => new(_repository, _unitOfWork, _audit, new FixedClock());

    [Fact]
    public async Task FillsTheEmailAuditsAndSaves()
    {
        var company = Seed(email: null);

        var filled = await Sut.FillMissingEmailAsync(TenantId, company.Id.Value, "pagos@mayorista.co", ActorId, Ct);

        Assert.True(filled);
        Assert.Equal("pagos@mayorista.co", company.Email);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(
            (TenantId, ActorId, "companies.company.updated", company.Id.ToString()),
            (entry.TenantId, entry.ActorId, entry.Action, entry.ResourceId));
        Assert.Equal(["save"], _unitOfWork.Log);
    }

    [Fact]
    public async Task AnExistingEmailIsLeftAloneWithoutAuditNorSave()
    {
        var company = Seed(email: "ventas@mayorista.co");

        var filled = await Sut.FillMissingEmailAsync(TenantId, company.Id.Value, "otro@mayorista.co", ActorId, Ct);

        Assert.False(filled);
        Assert.Equal("ventas@mayorista.co", company.Email);
        Assert.Empty(_audit.Entries);
        Assert.Empty(_unitOfWork.Log);
    }

    [Fact]
    public async Task AnUnknownCompanyIs404()
    {
        var foreign = Seed(email: null, tenantId: Guid.CreateVersion7());

        var failure = await Assert.ThrowsAsync<ResourceNotFoundException>(
            () => Sut.FillMissingEmailAsync(TenantId, foreign.Id.Value, "pagos@mayorista.co", ActorId, Ct));

        Assert.Equal("companies.company.not_found", failure.Code);
        Assert.Null(foreign.Email);
        Assert.Empty(_unitOfWork.Log);
    }

    private Company Seed(string? email, Guid? tenantId = null)
    {
        var company = Company.Create(
            CompanyId.New(),
            tenantId ?? TenantId,
            "Mayorista Central SAS",
            [],
            "900123456",
            "CO",
            CompanyDocumentType.Nit,
            Guid.CreateVersion7(),
            null,
            new CompanyContactInfo { Email = email },
            Now.AddDays(-1));
        _repository.Add(company);
        return company;
    }

    private sealed class RecordingAudit : ICompaniesAuditPublisher
    {
        public List<(Guid TenantId, Guid ActorId, string Action, string ResourceId)> Entries { get; } = [];

        public void Publish(
            Guid tenantId, Guid actorId, string action, string resourceId, string outcome, DateTimeOffset occurredAt) =>
            Entries.Add((tenantId, actorId, action, resourceId));
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow { get; } = Now;
    }
}
