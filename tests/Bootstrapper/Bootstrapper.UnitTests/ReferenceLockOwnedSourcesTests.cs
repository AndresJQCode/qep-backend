using BuildingBlocks.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace Bootstrapper.UnitTests;

/// <summary>
/// <see cref="ReferenceLock"/> con referencias dentro de una entidad dependiente (<c>OwnsOne</c>, y <c>OwnsMany</c> con un
/// <c>OwnsOne</c> anidado), y el guardado que sostiene los candados de dos protocolos (spec 2026-12-12). <c>Collect</c> sólo mira el
/// ChangeTracker y no abre conexión; el guardado va contra PostgreSQL real porque lo que importa es la transacción.
/// </summary>
public sealed class ReferenceLockOwnedSourcesTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly OwnedReferenceSource OneSource =
        new(typeof(OwnerOne), [nameof(OwnerOne.Billing)], nameof(Billing.CompanyId), "one");

    private static readonly OwnedReferenceSource ManySource =
        new(typeof(OwnerMany), [nameof(OwnerMany.Currencies), nameof(Currency.Billing)], nameof(Billing.CompanyId), "many");

    private static IReadOnlyList<ReferenceToHold> Collect(TrackingContext context) =>
        ReferenceLock.Collect(context.ChangeTracker, Array.Empty<ReferenceSource>(), [OneSource, ManySource]);

    [Fact]
    public void AnAddedOwnedReferenceIsCollectedWithTheOwnersTenant()
    {
        using var context = TrackingContext.For("Host=unused");
        var company = Guid.CreateVersion7();
        context.Add(new OwnerOne { Id = Guid.CreateVersion7(), TenantId = TenantId, Billing = new Billing { CompanyId = company } });
        context.Add(new OwnerOne { Id = Guid.CreateVersion7(), TenantId = TenantId, Billing = null });
        context.Add(new OwnerOne { Id = Guid.CreateVersion7(), TenantId = TenantId, Billing = new Billing { CompanyId = null } });

        var references = Collect(context);

        Assert.Equal([new ReferenceToHold(TenantId, company, "one")], references);
    }

    [Fact]
    public void AChangedOwnedReferenceIsCollected()
    {
        using var context = TrackingContext.For("Host=unused");
        var owner = new OwnerOne { Id = Guid.CreateVersion7(), TenantId = TenantId, Billing = new Billing { CompanyId = Guid.CreateVersion7() } };
        context.Attach(owner);
        var target = Guid.CreateVersion7();
        owner.Billing!.CompanyId = target;
        context.ChangeTracker.DetectChanges();

        Assert.Equal([new ReferenceToHold(TenantId, target, "one")], Collect(context));
    }

    [Fact]
    public void AnUnchangedOwnedReferenceIsNotCollected()
    {
        using var context = TrackingContext.For("Host=unused");
        var owner = new OwnerOne
        {
            Id = Guid.CreateVersion7(), TenantId = TenantId, Note = "a", Billing = new Billing { CompanyId = Guid.CreateVersion7() },
        };
        context.Attach(owner);
        owner.Note = "b";
        context.ChangeTracker.DetectChanges();

        Assert.Empty(Collect(context));
    }

    [Fact]
    public void ANestedOwnedReferenceIsCollected()
    {
        using var context = TrackingContext.For("Host=unused");
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        var owner = new OwnerMany { Id = Guid.CreateVersion7(), TenantId = TenantId };
        owner.Currencies.Add(new Currency { Id = Guid.CreateVersion7(), Billing = new Billing { CompanyId = first } });
        owner.Currencies.Add(new Currency { Id = Guid.CreateVersion7(), Billing = new Billing { CompanyId = second } });
        owner.Currencies.Add(new Currency { Id = Guid.CreateVersion7(), Billing = null });
        context.Add(owner);

        var references = Collect(context);

        Assert.Equal(
            new[] { new ReferenceToHold(TenantId, first, "many"), new ReferenceToHold(TenantId, second, "many") }.OrderBy(reference => reference.Id),
            references);
    }

    [Fact]
    public async Task SavingWithTwoProtocolsHoldsBothAndFailsWithTheMissingOnesCode()
    {
        await using var database = await StartDatabaseAsync();
        var customer = Guid.CreateVersion7();
        var company = Guid.CreateVersion7();
        await using var context = TrackingContext.For(database.GetConnectionString());
        await context.Database.EnsureCreatedAsync(Ct);
        var seed = $"""
            CREATE SCHEMA customers;
            CREATE TABLE customers.customers (id uuid PRIMARY KEY, tenant_id uuid NOT NULL, is_active boolean NOT NULL DEFAULT true);
            INSERT INTO customers.customers (id, tenant_id) VALUES ('{customer}', '{TenantId}');
            CREATE SCHEMA companies;
            CREATE TABLE companies.companies (id uuid PRIMARY KEY, tenant_id uuid NOT NULL);
            INSERT INTO companies.companies (id, tenant_id) VALUES ('{company}', '{TenantId}');
            """;
        await context.Database.ExecuteSqlRawAsync(seed, Ct);

        // Both exist: one transaction holds the shared lock of each protocol, and the row is written.
        await using (var transaction = await context.Database.BeginTransactionAsync(Ct))
        {
            context.Add(new Both { Id = Guid.CreateVersion7(), TenantId = TenantId, CustomerId = customer, Billing = new Billing { CompanyId = company } });
            await ReferenceLock.SaveHoldingAsync(context, GroupsOf(context), Ct);

            var shared = await context.Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM pg_locks WHERE locktype = 'advisory' AND mode = 'ShareLock' AND pid = pg_backend_pid()")
                .SingleAsync(Ct);
            Assert.Equal(2, shared);
            await transaction.CommitAsync(Ct);
        }

        Assert.Equal(1, await context.Set<Both>().CountAsync(Ct));

        // The company is gone: the company code comes out and nothing else is saved.
        context.ChangeTracker.Clear();
        var removal = $"DELETE FROM companies.companies WHERE id = '{company}'";
        await context.Database.ExecuteSqlRawAsync(removal, Ct);
        context.Add(new Both { Id = Guid.CreateVersion7(), TenantId = TenantId, CustomerId = customer, Billing = new Billing { CompanyId = company } });

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ReferenceLock.SaveHoldingAsync(context, GroupsOf(context), Ct));

        Assert.Equal("company-gone", failure.Message);
        context.ChangeTracker.Clear();
        Assert.Equal(1, await context.Set<Both>().CountAsync(Ct));
    }

    private static IReadOnlyList<ReferenceGroup> GroupsOf(TrackingContext context) =>
    [
        new ReferenceGroup(
            CustomerReferenceLock.Protocol,
            ReferenceLock.Collect(context.ChangeTracker, new ReferenceSource(typeof(Both), nameof(Both.CustomerId), "customer-gone")),
            reference => new InvalidOperationException(reference.NotFoundCode)),
        new ReferenceGroup(
            CompanyReferenceLock.Protocol,
            ReferenceLock.Collect(
                context.ChangeTracker,
                Array.Empty<ReferenceSource>(),
                [new OwnedReferenceSource(typeof(Both), [nameof(Both.Billing)], nameof(Billing.CompanyId), "company-gone")]),
            reference => new InvalidOperationException(reference.NotFoundCode)),
    ];

    private sealed class Billing
    {
        public Guid? CompanyId { get; set; }
    }

    private sealed class OwnerOne
    {
        public Guid Id { get; set; }

        public Guid TenantId { get; set; }

        public string Note { get; set; } = string.Empty;

        public Billing? Billing { get; set; }
    }

    private sealed class Currency
    {
        public Guid Id { get; set; }

        public Billing? Billing { get; set; }
    }

    private sealed class OwnerMany
    {
        public Guid Id { get; set; }

        public Guid TenantId { get; set; }

        public List<Currency> Currencies { get; } = [];
    }

    private sealed class Both
    {
        public Guid Id { get; set; }

        public Guid TenantId { get; set; }

        public Guid CustomerId { get; set; }

        public Billing? Billing { get; set; }
    }

    private sealed class TrackingContext(DbContextOptions<TrackingContext> options) : DbContext(options)
    {
        public static TrackingContext For(string connectionString) =>
            new(new DbContextOptionsBuilder<TrackingContext>().UseNpgsql(connectionString).Options);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<OwnerOne>(builder =>
            {
                builder.HasKey(owner => owner.Id);
                builder.OwnsOne(owner => owner.Billing);
            });
            modelBuilder.Entity<OwnerMany>(builder =>
            {
                builder.HasKey(owner => owner.Id);
                builder.OwnsMany(owner => owner.Currencies, currency =>
                {
                    currency.HasKey(item => item.Id);
                    currency.OwnsOne(item => item.Billing);
                });
            });
            modelBuilder.Entity<Both>(builder =>
            {
                builder.HasKey(row => row.Id);
                builder.OwnsOne(row => row.Billing);
            });
        }
    }

    private static async Task<PostgreSqlContainer> StartDatabaseAsync()
    {
        var database = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("qep")
            .WithUsername("qep")
            .WithPassword("qep-integration")
            .Build();
        await database.StartAsync(Ct);
        return database;
    }
}
