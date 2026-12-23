using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>La tarifa de un rol en un proyecto (spec 2026-12-22, tarjeta 645): la congelada en la cotización si el rol se cotizó, y la de la
/// configuración si no. El nombre es siempre el actual de la configuración.</summary>
public sealed class ProjectRateCardTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly Guid Designer = Guid.Parse("01900000-0000-7000-8000-0000000000a2");
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    private static ProjectRole Role(Guid id, string name, decimal rate, bool archived = false) =>
        ProjectRole.Create(TenantId, id, name, RoleRates.Of(("COP", rate)), "COP", archived, 1, Now);

    [Fact]
    public void AQuotedRoleKeepsTheFrozenRate()
    {
        var card = new ProjectRateCard(
            [Role(Developer, "Desarrollo", 120_000m)],
            new Dictionary<Guid, decimal> { [Developer] = 95_000m });

        var view = card.Find(Developer);

        Assert.NotNull(view);
        Assert.Equal("Desarrollo", view.Name);
        Assert.Equal(95_000m, view.HourlyRate);
        Assert.Equal(ProjectRateSource.Quoted, view.Source);
        Assert.True(card.IsQuoted(Developer));
    }

    [Fact]
    public void ARoleThatWasNotQuotedUsesTheSettingsRate()
    {
        var card = new ProjectRateCard(
            [Role(Developer, "Desarrollo", 120_000m), Role(Designer, "Diseño", 80_000m)],
            new Dictionary<Guid, decimal> { [Developer] = 95_000m });

        var view = card.Find(Designer);

        Assert.NotNull(view);
        Assert.Equal(80_000m, view.HourlyRate);
        Assert.Equal(ProjectRateSource.Settings, view.Source);
        Assert.False(card.IsQuoted(Designer));
    }

    [Fact]
    public void WithoutQuotedRatesEveryRoleUsesTheSettings()
    {
        var card = new ProjectRateCard(
            [Role(Developer, "Desarrollo", 120_000m), Role(Designer, "Diseño", 80_000m)],
            new Dictionary<Guid, decimal>());

        Assert.Equal((120_000m, ProjectRateSource.Settings), Pair(card.Find(Developer)));
        Assert.Equal((80_000m, ProjectRateSource.Settings), Pair(card.Find(Designer)));
    }

    [Fact]
    public void AnArchivedOrRenamedRoleKeepsItsRateAndShowsItsCurrentName()
    {
        // Archivado y renombrado después de cotizar: el nombre es el actual y la tarifa la congelada.
        var quoted = new ProjectRateCard(
            [Role(Developer, "Ingeniería", 120_000m, archived: true)],
            new Dictionary<Guid, decimal> { [Developer] = 95_000m });
        var quotedView = quoted.Find(Developer);
        Assert.NotNull(quotedView);
        Assert.Equal("Ingeniería", quotedView.Name);
        Assert.Equal((95_000m, ProjectRateSource.Quoted), Pair(quotedView));

        // Sin tarifa cotizada: la de la configuración, también archivado.
        var unquoted = new ProjectRateCard(
            [Role(Designer, "Arte", 80_000m, archived: true)],
            new Dictionary<Guid, decimal>());
        var unquotedView = unquoted.Find(Designer);
        Assert.NotNull(unquotedView);
        Assert.Equal("Arte", unquotedView.Name);
        Assert.Equal((80_000m, ProjectRateSource.Settings), Pair(unquotedView));
    }

    [Fact]
    public void TheViewSaysWhetherTheRoleIsArchived()
    {
        var card = new ProjectRateCard(
            [Role(Developer, "Desarrollo", 120_000m), Role(Designer, "Diseño", 80_000m, archived: true)],
            new Dictionary<Guid, decimal>());

        Assert.False(card.Find(Developer)!.IsArchived);
        Assert.True(card.Find(Designer)!.IsArchived);
    }

    [Fact]
    public void AnUnknownRoleHasNoRate()
    {
        var card = new ProjectRateCard(
            [Role(Developer, "Desarrollo", 120_000m)],
            new Dictionary<Guid, decimal> { [Designer] = 70_000m });

        Assert.Null(card.Find(Designer));
        Assert.Null(card.Find(Guid.NewGuid()));
    }

    private static (decimal Rate, ProjectRateSource Source) Pair(ProjectRoleRateView? view)
    {
        Assert.NotNull(view);
        return (view.HourlyRate, view.Source);
    }
}
