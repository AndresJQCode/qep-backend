using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Los errores de las rutas públicas de la prefactura (spec 2026-12-23, tarjeta 662), en su orden: 404, 409 y 422. El resto se prueba
/// contra Postgres (<c>PublicProjectPreInvoiceApiTests</c>).</summary>
public sealed class PublicProjectPreInvoiceHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid MemberId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid ClientId = Guid.Parse("01900000-0000-7000-8000-000000000f02");
    private static readonly Guid Company = Guid.Parse("01900000-0000-7000-8000-0000000000d1");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);
    private static readonly string OpenToken = new('a', 43);
    private static readonly string AnsweredToken = new('b', 43);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectChargeRepository _charges = new();
    private readonly FakeProjectPreInvoiceLinkRepository _links = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();

    private RequestPublicProjectPreInvoiceChangesHandler Handler()
    {
        var members = new FakeProjectsMemberDirectory();
        var planReader = new ProjectBillingPlanReader(new FakeProjectsBillingPlanSource(), new FakeTenantDefaultCurrency("COP"), new FakeProjectAddedMilestoneRepository());
        var settings = new FakeProjectBillingSettingsRepository();
        var companies = new FakeProjectsCompanyLookup();
        var detail = new ProjectChargeDetailComposer(
            _charges, TestChargeComposer.Create(_charges, members), TestChargeComposer.DraftReader(charges: _charges), planReader, settings,
            companies, members, new FakeTenantClock(Now));
        var directory = new FakeProjectsTenantDirectory(TenantStatus.Active);
        var reader = new ProjectPreInvoiceDocumentReader(
            detail, new FakeProjectsCustomerLookup(), companies, directory, new FakeTenantClock(Now));
        var service = new PublicProjectPreInvoices(
            new PublicTenantResolver(new FakeTenantSlugDirectory(Tenant), directory, new FakeTenantModules(TenantModuleKeys.All)),
            _links, _charges, _projects, reader, new FakeProjectsPublicLogo(), _unitOfWork, new FakeProjectsAuditPublisher(),
            new FakeClock(Now));
        return new(service, new RequestPublicProjectPreInvoiceChangesValidator());
    }

    private void Sent(string token, bool answered)
    {
        var project = Project.CreateBlank(Tenant, "Mantenimiento", MemberId, ClientId, "Verde Esencial S.A.S.", Now);
        _projects.Add(project);
        var charge = ProjectCharge.Mark(
            Tenant, project.Id, 1, ProjectChargeKind.Milestone, "Anticipo", "COP", new ProjectChargeAmounts(100m, 100m, 0m, 19m),
            Guid.CreateVersion7(), null, Now);
        charge.GeneratePreInvoice(7, new ProjectBillingPayee(Company, new ProjectBillingAccount("Bancolombia", "100", "COP")), true, Now);
        var sendId = Guid.CreateVersion7();
        charge.SendPreInvoice(sendId, Now);
        if (answered)
        {
            charge.RespondPreInvoice(ProjectPreInvoiceAnswer.Accepted, null, ProjectPreInvoiceResponder.Client, Now);
        }

        _charges.Stored.Add(charge);
        _links.Add(ProjectPreInvoiceLink.Issue(sendId, Tenant, charge.LatestPreInvoice!.Id, PublicLinkTokens.HashOf(token), Now));
    }

    private Task<PublicProjectPreInvoiceDto> AskForChangesAsync(string token) =>
        Handler().HandleAsync(new RequestPublicProjectPreInvoiceChangesCommand("acme", token, "   "), CancellationToken.None);

    [Fact]
    public async Task TheErrorsComeInTheOrderOfTheContract()
    {
        Sent(OpenToken, answered: false);
        Sent(AnsweredToken, answered: true);

        var unknown = await Assert.ThrowsAsync<ResourceNotFoundException>(() => AskForChangesAsync(new string('z', 43)));
        var answered = await Assert.ThrowsAsync<ResourceConflictException>(() => AskForChangesAsync(AnsweredToken));
        var invalid = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => AskForChangesAsync(OpenToken));

        Assert.Equal("projects.pre_invoice.not_found", unknown.Code);
        Assert.Equal("projects.pre_invoice.closed", answered.Code);
        Assert.Equal("Comment", Assert.Single(invalid.Errors).PropertyName);
        Assert.Equal(0, _unitOfWork.Saves);
    }
}
