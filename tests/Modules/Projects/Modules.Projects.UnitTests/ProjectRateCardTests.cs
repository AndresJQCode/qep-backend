using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>La tarifa de un rol en un proyecto (spec 2026-12-22, tarjetas 645 y 713): la congelada en la cotización si el rol se cotizó, y la de la
/// configuración <b>en la moneda del proyecto</b> si no. El nombre es siempre el actual de la configuración. Un COP y un USD distintos (120000 y 35):
/// si se confunde la moneda, la cifra no coincide.</summary>
public sealed class ProjectRateCardTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
    private static readonly Guid Developer = Guid.Parse("01900000-0000-7000-8000-0000000000a1");
    private static readonly Guid Designer = Guid.Parse("01900000-0000-7000-8000-0000000000a2");
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    private static ProjectRole Role(Guid id, string name, decimal rate, bool archived = false) =>
        ProjectRole.Create(TenantId, id, name, RoleRates.Of(("COP", rate)), "COP", archived, 1, Now);

    private static ProjectRole RoleWithUsd(Guid id, string name, decimal cop, decimal usd) =>
        ProjectRole.Create(TenantId, id, name, RoleRates.Of(("COP", cop), ("USD", usd)), "COP", false, 1, Now);

    [Fact]
    public void AQuotedRoleKeepsTheFrozenRate()
    {
        var card = new ProjectRateCard(
            [Role(Developer, "Desarrollo", 120_000m)],
            new Dictionary<Guid, decimal> { [Developer] = 95_000m },
            "COP",
            "COP");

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
            new Dictionary<Guid, decimal> { [Developer] = 95_000m },
            "COP",
            "COP");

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
            new Dictionary<Guid, decimal>(),
            "COP",
            "COP");

        Assert.Equal((120_000m, ProjectRateSource.Settings), Pair(card.Find(Developer)));
        Assert.Equal((80_000m, ProjectRateSource.Settings), Pair(card.Find(Designer)));
    }

    [Fact]
    public void AnArchivedOrRenamedRoleKeepsItsRateAndShowsItsCurrentName()
    {
        // Archivado y renombrado después de cotizar: el nombre es el actual y la tarifa la congelada.
        var quoted = new ProjectRateCard(
            [Role(Developer, "Ingeniería", 120_000m, archived: true)],
            new Dictionary<Guid, decimal> { [Developer] = 95_000m },
            "COP",
            "COP");
        var quotedView = quoted.Find(Developer);
        Assert.NotNull(quotedView);
        Assert.Equal("Ingeniería", quotedView.Name);
        Assert.Equal((95_000m, ProjectRateSource.Quoted), Pair(quotedView));

        // Sin tarifa cotizada: la de la configuración, también archivado.
        var unquoted = new ProjectRateCard(
            [Role(Designer, "Arte", 80_000m, archived: true)],
            new Dictionary<Guid, decimal>(),
            "COP",
            "COP");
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
            new Dictionary<Guid, decimal>(),
            "COP",
            "COP");

        Assert.False(card.Find(Developer)!.IsArchived);
        Assert.True(card.Find(Designer)!.IsArchived);
    }

    [Fact]
    public void AnUnknownRoleHasNoRate()
    {
        var card = new ProjectRateCard(
            [Role(Developer, "Desarrollo", 120_000m)],
            new Dictionary<Guid, decimal> { [Designer] = 70_000m },
            "COP",
            "COP");

        Assert.Null(card.Find(Designer));
        Assert.Null(card.Find(Guid.NewGuid()));
    }

    // A-1: un proyecto en dólares valora el rol que no se cotizó con su tarifa en dólares, no con la de pesos.
    [Fact]
    public void ARoleThatWasNotQuotedInADollarProjectUsesItsDollarRate()
    {
        var card = new ProjectRateCard(
            [RoleWithUsd(Developer, "Desarrollo", cop: 120_000m, usd: 35m)], new Dictionary<Guid, decimal>(), "USD", "COP");

        Assert.Equal((35m, ProjectRateSource.Settings), Pair(card.Find(Developer)));
    }

    [Fact]
    public void ARoleThatWasNotQuotedInAPesoProjectUsesItsPesoRateEvenWithADollarRate()
    {
        var card = new ProjectRateCard(
            [RoleWithUsd(Developer, "Desarrollo", cop: 120_000m, usd: 35m)], new Dictionary<Guid, decimal>(), "COP", "COP");

        Assert.Equal((120_000m, ProjectRateSource.Settings), Pair(card.Find(Developer)));
    }

    // A-2: sin tarifa en la moneda del proyecto no se valora, y nunca sale la de otra moneda.
    [Fact]
    public void WithoutARateInTheProjectCurrencyThereIsNoRateAndNeverTheOneOfAnotherCurrency()
    {
        var card = new ProjectRateCard(
            [Role(Developer, "Desarrollo", 120_000m)], new Dictionary<Guid, decimal>(), "USD", "COP");

        var view = card.Find(Developer);

        Assert.NotNull(view);
        Assert.Null(view.HourlyRate);
        Assert.Equal(ProjectRateSource.Settings, view.Source);
        Assert.Equal("Desarrollo", view.Name);
    }

    // A-5: lo ya cotizado conserva su tarifa congelada, aunque la configuración tenga otra en la moneda del proyecto.
    [Fact]
    public void AQuotedRateIsNotReplacedByTheSettingsRateInTheProjectCurrency()
    {
        var card = new ProjectRateCard(
            [RoleWithUsd(Developer, "Desarrollo", cop: 120_000m, usd: 35m)],
            new Dictionary<Guid, decimal> { [Developer] = 28m },
            "USD",
            "COP");

        Assert.Equal((28m, ProjectRateSource.Quoted), Pair(card.Find(Developer)));
    }

    [Fact]
    public void AQuotedRateIsKeptEvenWhenTheRoleHasNoRateInTheProjectCurrency()
    {
        var card = new ProjectRateCard(
            [Role(Developer, "Desarrollo", 120_000m)], new Dictionary<Guid, decimal> { [Developer] = 28m }, "USD", "COP");

        Assert.Equal((28m, ProjectRateSource.Quoted), Pair(card.Find(Developer)));
    }

    [Fact]
    public void TheProjectCurrencyIsComparedIgnoringCase()
    {
        var card = new ProjectRateCard(
            [RoleWithUsd(Developer, "Desarrollo", cop: 120_000m, usd: 35m)], new Dictionary<Guid, decimal>(), "usd", "cop");

        Assert.Equal(35m, card.Find(Developer)!.HourlyRate);
    }

    private static (decimal? Rate, ProjectRateSource Source) Pair(ProjectRoleRateView? view)
    {
        Assert.NotNull(view);
        return (view.HourlyRate, view.Source);
    }
}
