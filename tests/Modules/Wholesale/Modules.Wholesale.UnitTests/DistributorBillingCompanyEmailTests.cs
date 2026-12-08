using BuildingBlocks.Application;
using Modules.Wholesale.Application;
using Modules.Wholesale.Domain;

namespace Modules.Wholesale.UnitTests;

/// <summary>
/// Spec 2026-12-08: la empresa facturadora de un distribuidor tiene que tener correo; se copia al proveedor vinculado al
/// aceptar, y sin él el distribuidor no puede mandar órdenes por correo.
/// </summary>
public sealed class DistributorBillingCompanyEmailTests
{
    private readonly DistributorWorld _world = new();

    private static CancellationToken Ct => DistributorWorld.Ct;

    [Fact]
    public async Task OptionsCarryHasEmailPerCompany()
    {
        var without = _world.Companies.Add("Sin correo SAS", email: null);

        var options = await _world.OptionsHandler().HandleAsync(new GetDistributorOptionsQuery(_world.Tenant), Ct);

        Assert.True(options.Companies.Single(company => company.Id == _world.Company.Id).HasEmail);
        Assert.False(options.Companies.Single(company => company.Id == without.Id).HasEmail);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public async Task InviteWithACompanyWithoutEmailAndNoBillingCompanyEmailIs422CompanyEmailRequired(string? billingCompanyEmail)
    {
        var company = _world.Companies.Add("Sin correo SAS", email: null);
        var command = _world.InviteCommand() with { BillingCompanyId = company.Id, BillingCompanyEmail = billingCompanyEmail };

        var error = await Assert.ThrowsAsync<WholesaleDomainException>(() => _world.InviteHandler().HandleAsync(command, Ct));

        Assert.Equal("wholesale.distributor.company_email_required", error.Code);
        Assert.Empty(_world.CallLog);
        Assert.Empty(_world.Distributors.Distributors);
        Assert.Empty(_world.Audit.Entries);
    }

    [Fact]
    public async Task InviteWithBillingCompanyEmailFillsTheCompanyInsideTheInvitationTransaction()
    {
        var world = ManagerOfCompanies();
        var company = world.Companies.Add("Sin correo SAS", email: null);
        var command = world.InviteCommand() with { BillingCompanyId = company.Id, BillingCompanyEmail = " pagos@mayorista.co " };

        var detail = await world.InviteHandler().HandleAsync(command, Ct);

        Assert.Equal(["BeginTransaction", Filled(world, company), "Save", "Commit", "Dispose"], world.CallLog);
        Assert.Equal((company.Id, company.Name), (detail.BillingCompany.Id, detail.BillingCompany.Name));
    }

    // Si la invitación falla, la empresa no cambia: el llenado vive en una transacción que no se confirma.
    [Fact]
    public async Task InviteWhoseSaveFailsDoesNotCommitTheCompanyEmail()
    {
        var world = ManagerOfCompanies();
        var company = world.Companies.Add("Sin correo SAS", email: null);
        var command = world.InviteCommand() with { BillingCompanyId = company.Id, BillingCompanyEmail = "pagos@mayorista.co" };
        world.UnitOfWork.FailNextSaveWith = new ResourceConflictException(
            "wholesale.distributor.identification_taken", "Taken.");

        var error = await Assert.ThrowsAsync<ResourceConflictException>(() => world.InviteHandler().HandleAsync(command, Ct));

        Assert.Equal("wholesale.distributor.identification_taken", error.Code);
        Assert.Equal(["BeginTransaction", Filled(world, company), "Dispose"], world.CallLog);
    }

    // Una empresa con correo nunca se sobrescribe, y mandar uno no exige el permiso de Empresas.
    [Fact]
    public async Task InviteWithACompanyThatHasEmailIgnoresBillingCompanyEmail()
    {
        var command = _world.InviteCommand() with { BillingCompanyEmail = "otro@mayorista.co" };

        await _world.InviteHandler().HandleAsync(command, Ct);

        Assert.Equal(["BeginTransaction", "Save", "Commit", "Dispose"], _world.CallLog);
    }

    [Fact]
    public async Task InviteWithBillingCompanyEmailWithoutCompanyManageIs403CompanyEmailForbidden()
    {
        var company = _world.Companies.Add("Sin correo SAS", email: null);
        var command = _world.InviteCommand() with { BillingCompanyId = company.Id, BillingCompanyEmail = "pagos@mayorista.co" };

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => _world.InviteHandler().HandleAsync(command, Ct));

        Assert.Equal("wholesale.distributor.company_email_forbidden", error.Code);
        Assert.Empty(_world.CallLog);
        Assert.Empty(_world.Distributors.Distributors);
    }

    [Fact]
    public async Task TheCompanyEmailCheckRunsAfterTheCompanyAndBeforeTheCity()
    {
        var inactive = _world.Companies.Add("Inactiva SAS", isActive: false, email: null);
        var without = _world.Companies.Add("Sin correo SAS", email: null);

        var invalid = await Assert.ThrowsAsync<WholesaleDomainException>(() => _world.InviteHandler().HandleAsync(
            _world.InviteCommand() with { BillingCompanyId = inactive.Id }, Ct));
        var required = await Assert.ThrowsAsync<WholesaleDomainException>(() => _world.InviteHandler().HandleAsync(
            _world.InviteCommand() with { BillingCompanyId = without.Id, CityId = Guid.CreateVersion7() }, Ct));

        Assert.Equal("wholesale.distributor.company_invalid", invalid.Code);
        Assert.Equal("wholesale.distributor.company_email_required", required.Code);
    }

    [Fact]
    public async Task UpdateChangingToACompanyWithoutEmailIs422CompanyEmailRequired()
    {
        var distributor = _world.SeedInvited();
        var company = _world.Companies.Add("Sin correo SAS", email: null);

        var error = await Assert.ThrowsAsync<WholesaleDomainException>(
            () => _world.UpdateHandler().HandleAsync(Update(_world, distributor, company.Id), Ct));

        Assert.Equal("wholesale.distributor.company_email_required", error.Code);
        Assert.Empty(_world.CallLog);
        Assert.Equal(_world.Company.Id, distributor.BillingCompanyId);
    }

    [Fact]
    public async Task UpdateChangingToACompanyWithoutEmailFillsItInTheTransaction()
    {
        var world = ManagerOfCompanies();
        var distributor = world.SeedInvited();
        var company = world.Companies.Add("Sin correo SAS", email: null);

        var detail = await world.UpdateHandler().HandleAsync(
            Update(world, distributor, company.Id) with { BillingCompanyEmail = "pagos@mayorista.co" }, Ct);

        Assert.Equal(["BeginTransaction", Filled(world, company), "Save", "Commit", "Dispose"], world.CallLog);
        Assert.Equal(company.Id, detail.BillingCompany.Id);
        Assert.Equal(company.Id, distributor.BillingCompanyId);
    }

    [Fact]
    public async Task UpdateChangingToACompanyWithoutEmailWithoutCompanyManageIs403CompanyEmailForbidden()
    {
        var distributor = _world.SeedInvited();
        var company = _world.Companies.Add("Sin correo SAS", email: null);

        var error = await Assert.ThrowsAsync<RequestForbiddenException>(() => _world.UpdateHandler().HandleAsync(
            Update(_world, distributor, company.Id) with { BillingCompanyEmail = "pagos@mayorista.co" }, Ct));

        Assert.Equal("wholesale.distributor.company_email_forbidden", error.Code);
        Assert.Empty(_world.CallLog);
        Assert.Equal(_world.Company.Id, distributor.BillingCompanyId);
    }

    // Sin cambiar de empresa no se pide el correo, aunque la que ya tiene no lo tenga.
    [Theory]
    [InlineData(null)]
    [InlineData("pagos@mayorista.co")]
    public async Task UpdateKeepingACompanyWithoutEmailNeitherAsksForItNorFillsIt(string? billingCompanyEmail)
    {
        var distributor = _world.SeedInvited();
        _world.Companies.Companies[0] = _world.Company with { Email = null };

        await _world.UpdateHandler().HandleAsync(
            Update(_world, distributor, _world.Company.Id) with { BillingCompanyEmail = billingCompanyEmail }, Ct);

        Assert.Equal(["BeginTransaction", "Save", "Commit", "Dispose"], _world.CallLog);
    }

    private static UpdateDistributorCommand Update(DistributorWorld world, Distributor distributor, Guid companyId) =>
        new(world.Tenant, distributor.Id.Value, distributor.Version, world.PriceList.Id.Value, world.Advisor, companyId);

    private static DistributorWorld ManagerOfCompanies() => new(
        WholesalePermissions.DistributorRead, WholesalePermissions.DistributorManage, WholesalePermissions.CompanyManage);

    private static string Filled(DistributorWorld world, WholesaleCompanyRef company) =>
        $"FillCompanyEmail({world.Tenant},{company.Id},pagos@mayorista.co,{world.Context.SubjectId})";
}
