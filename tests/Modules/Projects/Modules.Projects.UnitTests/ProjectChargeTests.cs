using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Spec 2026-12-22 (tarjeta 633), paso 1: el cobro (<c>ProjectCharge</c>). Los esperados son los literales de la siembra de la 631
/// (Anticipo: base 4000000, gravada 3000000, exenta 1000000, IVA 570000), no lo que calcula el código.</summary>
public sealed class ProjectChargeTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000b1");
    private static readonly Guid ProjectId = Guid.Parse("01900000-0000-7000-8000-0000000000b2");
    private static readonly Guid AdvanceMilestone = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid Lina = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = new(2026, 12, 23, 9, 30, 0, TimeSpan.Zero);

    private static readonly ProjectChargeAmounts AdvanceAmounts = new(4000000m, 3000000m, 1000000m, 570000m);

    private static ProjectCharge Marked() =>
        ProjectCharge.Mark(
            TenantId, ProjectId, 1, ProjectChargeKind.Milestone, "Anticipo", "USD", AdvanceAmounts, AdvanceMilestone, Lina, Now);

    [Fact]
    public void AMarkedChargeIsConfirmedWithTheFrozenAmounts()
    {
        var charge = Marked();

        Assert.NotEqual(Guid.Empty, charge.Id);
        Assert.Equal(TenantId, charge.TenantId);
        Assert.Equal(ProjectId, charge.ProjectId);
        Assert.Equal(1, charge.Number);
        Assert.Equal(ProjectChargeKind.Milestone, charge.Kind);
        Assert.Equal(ProjectChargeStatus.Confirmed, charge.Status);
        Assert.Equal(1, charge.Version);
        Assert.Equal("Anticipo", charge.Concept);
        Assert.Equal("USD", charge.Currency);
        Assert.Equal(4000000m, charge.Base);
        Assert.Equal(3000000m, charge.TaxableBase);
        Assert.Equal(1000000m, charge.ExemptBase);
        Assert.Equal(570000m, charge.TaxAmount);
        Assert.Equal(4570000m, charge.Total);
        Assert.Equal(AdvanceMilestone, charge.MilestoneId);
        Assert.Equal(Lina, charge.CreatedByMemberId);
        Assert.Null(charge.VoidReason);
        Assert.Null(charge.VoidedAt);
        Assert.Equal(Now, charge.CreatedAt);
        Assert.Equal(Now, charge.UpdatedAt);
    }

    [Fact]
    public void AVoidedMilestoneIsBornVoidedWithItsReason()
    {
        var charge = ProjectCharge.BornVoided(
            TenantId, ProjectId, 2, "Entrega de Descubrimiento", "USD", new ProjectChargeAmounts(5000000m, 5000000m, 0m, 950000m),
            AdvanceMilestone, Lina, "  Se marcó por error  ", Now);

        Assert.Equal(ProjectChargeStatus.Voided, charge.Status);
        Assert.Equal(ProjectChargeKind.Milestone, charge.Kind);
        Assert.Equal("Se marcó por error", charge.VoidReason);
        Assert.Equal(charge.CreatedAt, charge.VoidedAt);
        Assert.Equal(Now, charge.VoidedAt);
        Assert.Equal(2, charge.Number);
        Assert.Equal(5950000m, charge.Total);
        Assert.Equal(AdvanceMilestone, charge.MilestoneId);
    }

    [Fact]
    public void VoidingKeepsTheReasonAndRaisesTheVersion()
    {
        var charge = Marked();

        charge.Void("  Cobro duplicado  ", Later);

        Assert.Equal(ProjectChargeStatus.Voided, charge.Status);
        Assert.Equal("Cobro duplicado", charge.VoidReason);
        Assert.Equal(Later, charge.VoidedAt);
        Assert.Equal(Later, charge.UpdatedAt);
        Assert.Equal(2, charge.Version);
        Assert.Equal(Now, charge.CreatedAt);
    }

    [Fact]
    public void VoidingTwiceIsAlreadyVoided()
    {
        var charge = Marked();
        charge.Void("Cobro duplicado", Later);

        var error = Assert.Throws<ProjectsDomainException>(() => charge.Void("Otro motivo", Later.AddHours(1)));

        Assert.Equal("projects.charge.already_voided", error.Code);
        Assert.Equal("Cobro duplicado", charge.VoidReason);
        Assert.Equal(Later, charge.VoidedAt);
        Assert.Equal(2, charge.Version);
    }
}
