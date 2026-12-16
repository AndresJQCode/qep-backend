using BuildingBlocks.Domain;
using Microsoft.EntityFrameworkCore;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// El repositorio del enlace de aprobación contra Postgres de verdad (spec 2026-12-15 de envío, D-1 y D-9): se busca sólo por el hash del
/// token y dentro de su empresa; lo único que se guarda del token es su hash.
/// </summary>
public sealed class ProjectApprovalLinkPersistenceTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-000000007a01");
    private static readonly MemberId Member = new(Guid.Parse("01900000-0000-7000-8000-000000007f01"));
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task TheLinkIsFoundOnlyByItsHashWithinItsTenant()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var quotation = Quotation.CreateProjectPlan(
            QuotationId.New(), TenantId, "COT-2026-0021", Guid.CreateVersion7(), Member,
            new ProjectPlanHeader("Portal de pacientes", "Un portal", Guid.CreateVersion7(), null),
            "COP", false, [], Member, Now);
        byte[] hash = [10, 20, 30, 40];
        var link = ProjectApprovalLink.Issue(TenantId, quotation.Id, hash, 3, Now);
        await using (var writing = NewContext(connectionString))
        {
            await writing.Database.MigrateAsync(TestContext.Current.CancellationToken);
            writing.Add(quotation);
            new ProjectApprovalLinkRepository(writing).Add(link);
            await writing.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var reading = NewContext(connectionString);
        var repository = new ProjectApprovalLinkRepository(reading);
        var cancellationToken = TestContext.Current.CancellationToken;

        var found = await repository.FindByTokenHashAsync(TenantId, hash, cancellationToken);
        Assert.NotNull(found);
        Assert.Equal((link.Id, quotation.Id, 3L), (found.Id, found.QuotationId, found.QuotationVersion));
        Assert.Equal(hash, found.TokenHash);
        Assert.Null(await repository.FindByTokenHashAsync(Guid.CreateVersion7(), hash, cancellationToken));
        Assert.Null(await repository.FindByTokenHashAsync(TenantId, [10, 20, 30, 41], cancellationToken));
    }

    [Fact]
    public async Task OnlyTheUnrevokedLinksOfTheQuotationAreListedAndRevokingApartClosesThem()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var quotation = Quotation.CreateProjectPlan(
            QuotationId.New(), TenantId, "COT-2026-0022", Guid.CreateVersion7(), Member,
            new ProjectPlanHeader("Portal de pacientes", "Un portal", Guid.CreateVersion7(), null),
            "COP", false, [], Member, Now);
        var open = ProjectApprovalLink.Issue(TenantId, quotation.Id, [1, 1], 3, Now);
        var revoked = ProjectApprovalLink.Issue(TenantId, quotation.Id, [2, 2], 2, Now);
        revoked.Revoke(Now);
        await using (var writing = NewContext(connectionString))
        {
            await writing.Database.MigrateAsync(TestContext.Current.CancellationToken);
            writing.Add(quotation);
            var repository = new ProjectApprovalLinkRepository(writing);
            repository.Add(open);
            repository.Add(revoked);
            await writing.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var reading = NewContext(connectionString);
        var links = new ProjectApprovalLinkRepository(reading);
        var cancellationToken = TestContext.Current.CancellationToken;

        Assert.Equal(
            [open.Id], (await links.ListUnrevokedAsync(TenantId, quotation.Id, cancellationToken)).Select(link => link.Id));
        Assert.Empty(await links.ListUnrevokedAsync(Guid.CreateVersion7(), quotation.Id, cancellationToken));

        // Revocar en su propia sentencia: no depende de la unidad de trabajo, y otra empresa no puede cerrar un enlace ajeno.
        await links.RevokeAsync(Guid.CreateVersion7(), open.Id, Now.AddMinutes(1), cancellationToken);
        Assert.Single(await links.ListUnrevokedAsync(TenantId, quotation.Id, cancellationToken));
        await links.RevokeAsync(TenantId, open.Id, Now.AddMinutes(1), cancellationToken);
        Assert.Empty(await links.ListUnrevokedAsync(TenantId, quotation.Id, cancellationToken));
    }

    private static QuotationsDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<QuotationsDbContext>()
            .UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", "quotations"))
            .Options);
}
