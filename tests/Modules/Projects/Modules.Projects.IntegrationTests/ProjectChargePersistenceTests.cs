using System.Security.Claims;
using Bootstrapper.Authentication;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>Lo que la base guarda de los cobros (spec 2026-12-22, tarjeta 633, pasos 2 y 3): los índices únicos que cierran las carreras y el
/// consecutivo por empresa. Las pruebas de los índices guardan por el repositorio, sin pasar por el handler: la comprobación previa del handler
/// no ejercita el índice. Cada escritura va en su propio scope, como las peticiones reales.</summary>
public sealed class ProjectChargePersistenceTests
{
    private static readonly Guid Tenant = Guid.Parse(TenantId);
    private static readonly Guid AdvanceMilestone = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid DeliveryMilestone = Guid.Parse("01900000-0000-7000-8000-000000000b02");

    private static ProjectCharge Charge(Guid projectId, long number, Guid? milestoneId, ProjectChargeKind kind = ProjectChargeKind.Milestone) =>
        ProjectCharge.Mark(
            Tenant, projectId, number, kind, kind == ProjectChargeKind.Support ? "Soporte" : "Anticipo", "USD",
            new ProjectChargeAmounts(4000000m, 3000000m, 1000000m, 570000m), milestoneId, null, DateTimeOffset.UtcNow);

    private static async Task SaveChargeAsync(QepApiFactory factory, ProjectCharge charge)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>().Add(charge);
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ASecondLiveChargeOfTheSameMilestoneIs409()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        await SaveChargeAsync(factory, Charge(project.Id, 1, AdvanceMilestone));

        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(
            () => SaveChargeAsync(factory, Charge(project.Id, 2, AdvanceMilestone)));

        Assert.Equal("projects.charge.milestone_already_charged", conflict.Code);
    }

    [Fact]
    public async Task ASecondLiveSupportChargeIs409()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        await SaveChargeAsync(factory, Charge(project.Id, 1, null, ProjectChargeKind.Support));

        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(
            () => SaveChargeAsync(factory, Charge(project.Id, 2, null, ProjectChargeKind.Support)));

        Assert.Equal("projects.charge.milestone_already_charged", conflict.Code);
    }

    [Fact]
    public async Task AVoidedChargeLeavesItsMilestoneFree()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var first = Charge(project.Id, 1, AdvanceMilestone);
        await SaveChargeAsync(factory, first);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>()
                .FindAsync(Tenant, project.Id, first.Id, TestContext.Current.CancellationToken);
            Assert.NotNull(stored);
            stored.Void("Se marcó por error", new ProjectInvoiceGate(false, false, new HashSet<Guid>(), new HashSet<Guid>()), DateTimeOffset.UtcNow);
            await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await SaveChargeAsync(factory, Charge(project.Id, 2, AdvanceMilestone));

        await using var read = factory.Services.CreateAsyncScope();
        var all = await read.ServiceProvider.GetRequiredService<IProjectChargeRepository>()
            .ListByProjectAsync(Tenant, project.Id, TestContext.Current.CancellationToken);
        Assert.Equal([2L, 1L], all.Select(charge => charge.Number));
        Assert.Equal([ProjectChargeStatus.Confirmed, ProjectChargeStatus.Voided], all.Select(charge => charge.Status));
    }

    // Tarjeta 802: lo que bloquea revertir una entrega y lo que el tablero usa para no ofrecerlo.
    [Fact]
    public async Task OnlyTheMilestonesWithALiveChargeAreListed()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var other = await ProjectPersistenceTests.SaveNewProjectAsync(factory, "Tienda en línea");
        ProjectChargeStatus[] statuses =
        [
            ProjectChargeStatus.Draft, ProjectChargeStatus.Confirmed, ProjectChargeStatus.Invoiced, ProjectChargeStatus.Paid,
            ProjectChargeStatus.Voided,
        ];
        var milestones = statuses.Select(status => Guid.CreateVersion7()).ToArray();
        for (var index = 0; index < statuses.Length; index++)
        {
            var charge = Charge(project.Id, index + 1, milestones[index]);
            await SaveChargeAsync(factory, charge);
            await ProjectsQuotationSeed.ExecuteSqlAsync(
                factory, $"UPDATE projects.project_charges SET status = '{statuses[index]}' WHERE id = '{charge.Id}'");
        }

        var elsewhere = Guid.CreateVersion7();
        await SaveChargeAsync(factory, Charge(other.Id, 6, elsewhere));
        Guid[] asked = [.. milestones, elsewhere, Guid.CreateVersion7()];
        var ct = TestContext.Current.CancellationToken;

        await using var scope = factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
        var live = await repository.ListLiveMilestonesAsync(Tenant, project.Id, asked, ct);

        Assert.Equal(milestones.Take(4).Order(), live.Order());
        Assert.Empty(await repository.ListLiveMilestonesAsync(Guid.Parse(OtherTenantId), project.Id, asked, ct));
        Assert.Equal([elsewhere], await repository.ListLiveMilestonesAsync(Tenant, other.Id, asked, ct));
    }

    private static async Task<ProjectCharge> ReadChargeAsync(QepApiFactory factory, Guid projectId, Guid chargeId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>()
            .FindAsync(Tenant, projectId, chargeId, TestContext.Current.CancellationToken);
        return Assert.IsType<ProjectCharge>(stored);
    }

    private static async Task ChangeChargeAsync(QepApiFactory factory, Guid projectId, Guid chargeId, Action<ProjectCharge> change)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>()
            .FindAsync(Tenant, projectId, chargeId, TestContext.Current.CancellationToken);
        change(Assert.IsType<ProjectCharge>(stored));
        await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AnUntrackedReadBringsOnlyThatChargeAndDoesNotStayInTheContext()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var first = Charge(project.Id, 1, AdvanceMilestone);
        first.GeneratePreInvoice(1, new ProjectBillingPayee(null, null), true, DateTimeOffset.UtcNow);
        await SaveChargeAsync(factory, first);
        await SaveChargeAsync(factory, Charge(project.Id, 2, DeliveryMilestone));
        var ct = TestContext.Current.CancellationToken;

        await using var scope = factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
        var read = await repository.FindUntrackedAsync(Tenant, project.Id, first.Id, ct);

        Assert.NotNull(read);
        Assert.Equal((first.Id, 1L), (read.Id, read.Number));
        Assert.Single(read.PreInvoices);
        Assert.Null(await repository.FindUntrackedAsync(Guid.Parse(OtherTenantId), project.Id, first.Id, ct));
        Assert.Null(await repository.FindUntrackedAsync(Tenant, Guid.CreateVersion7(), first.Id, ct));
        Assert.Null(await repository.FindUntrackedAsync(Tenant, project.Id, Guid.CreateVersion7(), ct));

        var readVersion = read.Version;
        await ChangeChargeAsync(
            factory, project.Id, first.Id,
            stored => stored.MarkInvoicedElectronically("FV-1024", new DateOnly(2026, 12, 22), Guid.CreateVersion7(), DateTimeOffset.UtcNow));
        var tracked = await repository.FindAsync(Tenant, project.Id, first.Id, ct);

        Assert.NotNull(tracked);
        Assert.Equal("FV-1024", tracked.InvoiceNumber);
        Assert.NotEqual(readVersion, tracked.Version);
        Assert.Equal(readVersion, read.Version);
    }

    // Tarjeta 804: con lo que el tablero dice qué hitos dejaría cobrables cerrar: el cobro de número mayor de cada hito, anulado o no.
    [Fact]
    public async Task TheLatestChargeOfEachMilestoneIsListed()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var other = await ProjectPersistenceTests.SaveNewProjectAsync(factory, "Tienda en línea");
        var voided = Charge(project.Id, 1, AdvanceMilestone);
        await SaveChargeAsync(factory, voided);
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory, $"UPDATE projects.project_charges SET status = 'Voided' WHERE id = '{voided.Id}'");
        await SaveChargeAsync(factory, Charge(project.Id, 2, AdvanceMilestone));
        await SaveChargeAsync(factory, Charge(project.Id, 3, DeliveryMilestone));
        var elsewhere = Guid.CreateVersion7();
        await SaveChargeAsync(factory, Charge(other.Id, 4, elsewhere));
        Guid[] asked = [AdvanceMilestone, DeliveryMilestone, elsewhere, Guid.CreateVersion7()];
        var ct = TestContext.Current.CancellationToken;

        await using var scope = factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>();
        var latest = await repository.ListLatestOfMilestonesAsync(Tenant, project.Id, asked, ct);

        Assert.Equal(2, latest.Count);
        Assert.Equal(2L, latest[AdvanceMilestone].Number);
        Assert.Equal(3L, latest[DeliveryMilestone].Number);
        Assert.Empty(await repository.ListLatestOfMilestonesAsync(Guid.Parse(OtherTenantId), project.Id, asked, ct));
    }

    // Tarjeta 739: la foto se lee antes de la llamada al proveedor; si dejara el cobro rastreado, marcar recibiría los valores viejos.
    [Fact]
    public async Task TheInvoicingSnapshotDoesNotLeaveTheChargeInTheContext()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var projectId = await InsertBlankProjectAsync(factory, Guid.CreateVersion7());
        var charge = Charge(projectId, 1, null, ProjectChargeKind.Support);
        await SaveChargeAsync(factory, charge);
        var at = new DateOnly(2026, 12, 22);
        // Ya facturado: la foto no arma líneas, que en un proyecto en blanco no tienen de dónde salir.
        await ChangeChargeAsync(
            factory, projectId, charge.Id, stored => stored.MarkInvoicedElectronically("FV-1024", at, Guid.CreateVersion7(), DateTimeOffset.UtcNow));
        var ct = TestContext.Current.CancellationToken;

        await using var scope = factory.Services.CreateAsyncScope();
        SignIn(scope.ServiceProvider);
        var snapshot = await scope.ServiceProvider.GetRequiredService<IProjectChargeInvoicing>()
            .GetAsync(new ProjectChargeKey(Tenant, projectId, charge.Id), ct);
        await ChangeChargeAsync(
            factory, projectId, charge.Id, stored => stored.SetPayment(at, "Transferencia", at, DateTimeOffset.UtcNow));
        var tracked = await scope.ServiceProvider.GetRequiredService<IProjectChargeRepository>()
            .FindAsync(Tenant, projectId, charge.Id, ct);

        Assert.NotNull(tracked);
        Assert.Equal(ProjectChargeStatus.Paid, tracked.Status);
        Assert.NotEqual(snapshot.Version, tracked.Version);
    }

    // Tarjeta 817: el responsable que se congela al facturar no puede salir del proyecto que la petición ya tenía cargado.
    [Fact]
    public async Task TheResponsibleIsReadFromTheDatabaseAndNotFromTheContext()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var before = Guid.CreateVersion7();
        var after = Guid.CreateVersion7();
        var projectId = await InsertBlankProjectAsync(factory, before);
        var ct = TestContext.Current.CancellationToken;
        await using var scope = factory.Services.CreateAsyncScope();
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        Assert.NotNull(await projects.FindAsync(Tenant, projectId, ct));

        await using (var other = factory.Services.CreateAsyncScope())
        {
            var loaded = await other.ServiceProvider.GetRequiredService<IProjectRepository>().FindAsync(Tenant, projectId, ct);
            Assert.NotNull(loaded);
            loaded.Update(loaded.Name, after, DateTimeOffset.UtcNow);
            await other.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>().SaveChangesAsync(ct);
        }

        var tracked = await projects.FindAsync(Tenant, projectId, ct);
        Assert.Equal(before, tracked!.ResponsibleMemberId);
        Assert.Equal(after, await projects.FindResponsibleAsync(Tenant, projectId, ct));
        Assert.Null(await projects.FindResponsibleAsync(Guid.CreateVersion7(), projectId, ct));
        Assert.Null(await projects.FindResponsibleAsync(Tenant, Guid.CreateVersion7(), ct));
    }

    private static void SignIn(IServiceProvider services) =>
        services.GetRequiredService<IHttpContextAccessor>().HttpContext = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(QepClaimTypes.SubjectId, SubjectId),
                    new Claim(QepClaimTypes.TenantId, TenantId),
                    new Claim(QepClaimTypes.Permission, ProjectsPermissions.BillingManage),
                ],
                "test")),
        };

    /// <summary>Spec 2026-12-22 (tarjeta 635), paso 2: la factura y el pago van y vuelven de Postgres con los mismos valores, y al quitarlos
    /// las columnas quedan en nulo salvo el motivo, que se conserva.</summary>
    [Fact]
    public async Task TheInvoiceAndThePaymentSurviveTheRoundTrip()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        var charge = Charge(project.Id, 1, AdvanceMilestone);
        await SaveChargeAsync(factory, charge);
        var invoicedAt = new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
        var responsible = Guid.CreateVersion7();
        await ChangeChargeAsync(factory, project.Id, charge.Id, stored =>
        {
            stored.SetInvoice("FV-1024", new DateOnly(2026, 12, 20), responsible, new ProjectInvoiceGate(false, false, new HashSet<Guid>(), new HashSet<Guid>()), invoicedAt);
            stored.SetPayment(new DateOnly(2026, 12, 21), "Transferencia", new DateOnly(2026, 12, 22), invoicedAt.AddMinutes(1));
        });

        var paid = await ReadChargeAsync(factory, project.Id, charge.Id);

        Assert.Equal(ProjectChargeStatus.Paid, paid.Status);
        Assert.Equal("FV-1024", paid.InvoiceNumber);
        Assert.Equal(new DateOnly(2026, 12, 20), paid.InvoiceIssuedOn);
        Assert.Equal(ProjectInvoiceSource.Manual, paid.InvoiceSource);
        Assert.Equal(new DateOnly(2026, 12, 21), paid.PaidOn);
        Assert.Equal("Transferencia", paid.PaymentNote);
        Assert.Equal(3, paid.Version);
        Assert.Null(paid.InvoiceRemovedReason);
        Assert.Equal(responsible, paid.InvoicedResponsibleMemberId);

        await ChangeChargeAsync(factory, project.Id, charge.Id, stored => stored.RemovePayment(advanceInUse: false, invoicedAt.AddMinutes(2)));
        var invoiced = await ReadChargeAsync(factory, project.Id, charge.Id);
        Assert.Equal(ProjectChargeStatus.Invoiced, invoiced.Status);
        Assert.Null(invoiced.PaidOn);
        Assert.Null(invoiced.PaymentNote);
        Assert.Equal("FV-1024", invoiced.InvoiceNumber);
        Assert.Equal(responsible, invoiced.InvoicedResponsibleMemberId);

        await ChangeChargeAsync(factory, project.Id, charge.Id, stored => stored.RemoveInvoice("Número mal digitado", invoicedAt.AddMinutes(3)));
        var confirmed = await ReadChargeAsync(factory, project.Id, charge.Id);
        Assert.Equal(ProjectChargeStatus.Confirmed, confirmed.Status);
        Assert.Null(confirmed.InvoiceNumber);
        Assert.Null(confirmed.InvoiceIssuedOn);
        Assert.Null(confirmed.InvoiceSource);
        Assert.Null(confirmed.InvoicedResponsibleMemberId);
        Assert.Null(confirmed.PaidOn);
        Assert.Equal("Número mal digitado", confirmed.InvoiceRemovedReason);
        Assert.Equal(invoicedAt.AddMinutes(3), confirmed.InvoiceRemovedAt);
        Assert.Equal(5, confirmed.Version);
    }

    /// <summary>Tarjeta 731: el desglose por tasa va y vuelve, y una fila que se insertó sin nombrar la columna (la de antes o la de un
    /// servidor viejo) lo lee nulo.</summary>
    [Fact]
    public async Task TheBreakdownSurvivesAndAnOldRowReadsNull()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        ProjectTaxedBase[] bases = [new(19, 2000000m), new(8, 700000.50m), new(5, 299999.50m)];
        var charge = ProjectCharge.Mark(
            Tenant, project.Id, 1, ProjectChargeKind.Milestone, "Anticipo", "USD",
            new ProjectChargeAmounts(4000000m, 3000000m, 1000000m, 570000m), AdvanceMilestone, null, DateTimeOffset.UtcNow, bases);
        await SaveChargeAsync(factory, charge);
        var old = Guid.CreateVersion7();
        await ProjectsQuotationSeed.ExecuteSqlAsync(
            factory,
            $"""
            INSERT INTO projects.project_charges (id, tenant_id, project_id, number, kind, status, concept, currency, base, taxable_base, exempt_base, tax_amount, version, created_at, updated_at)
            VALUES ('{old}', '{Tenant}', '{project.Id}', 2, 'Support', 'Confirmed', 'Soporte', 'USD', 100, 100, 0, 19, 1, now(), now())
            """);

        Assert.Equal(bases, (await ReadChargeAsync(factory, project.Id, charge.Id)).TaxedBases);
        Assert.Null((await ReadChargeAsync(factory, project.Id, old)).TaxedBases);
    }

    /// <summary>Pide un número en su propio scope y transacción; con <paramref name="commit"/> falso suelta la transacción sin confirmar.</summary>
    private static async Task<long> NextNumberAsync(QepApiFactory factory, Guid tenantId, bool commit = true)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await using var transaction = await scope.ServiceProvider.GetRequiredService<IProjectsUnitOfWork>()
            .BeginTransactionAsync(TestContext.Current.CancellationToken);
        var number = await scope.ServiceProvider.GetRequiredService<IProjectChargeNumberGenerator>()
            .NextAsync(tenantId, TestContext.Current.CancellationToken);
        if (commit)
        {
            await transaction.CommitAsync(TestContext.Current.CancellationToken);
        }

        return number;
    }

    [Fact]
    public async Task TheNumberIsConsecutiveInTheTenantAndReturnsIfNotCommitted()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var other = Guid.Parse(OtherTenantId);

        Assert.Equal(1L, await NextNumberAsync(factory, Tenant));
        Assert.Equal(2L, await NextNumberAsync(factory, Tenant));
        Assert.Equal(1L, await NextNumberAsync(factory, other));
        // Sin commit el número vuelve: el siguiente alta lo reutiliza.
        Assert.Equal(3L, await NextNumberAsync(factory, Tenant, commit: false));
        Assert.Equal(3L, await NextNumberAsync(factory, Tenant));
    }

    // Tarjeta 757: el 409 de las facturas abiertas nombra el proyecto de cada cobro; otra empresa no ve nada.
    [Fact]
    public async Task TheLabelsNameTheProjectOfEachChargeOfTheTenant()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var portal = await ProjectPersistenceTests.SaveNewProjectAsync(factory, "Portal de pacientes");
        var store = await ProjectPersistenceTests.SaveNewProjectAsync(factory, "Tienda en línea");
        var portalCharge = Charge(portal.Id, 1, AdvanceMilestone);
        var storeCharge = Charge(store.Id, 2, AdvanceMilestone);
        await SaveChargeAsync(factory, portalCharge);
        await SaveChargeAsync(factory, storeCharge);
        var ct = TestContext.Current.CancellationToken;

        await using var scope = factory.Services.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<IProjectChargeLabels>();
        Guid[] chargeIds = [portalCharge.Id, storeCharge.Id, Guid.CreateVersion7()];
        var labels = await reader.ListAsync(Tenant, chargeIds, ct);

        Assert.Equal(2, labels.Count);
        Assert.Equal(new ProjectChargeLabel(portal.Id, "Portal de pacientes"), labels[portalCharge.Id]);
        Assert.Equal(new ProjectChargeLabel(store.Id, "Tienda en línea"), labels[storeCharge.Id]);
        Assert.Empty(await reader.ListAsync(Guid.Parse(OtherTenantId), chargeIds, ct));
        Assert.Empty(await reader.ListAsync(Tenant, [], ct));
    }

    [Fact]
    public async Task TheNumberNeedsATransaction()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        await using var scope = factory.Services.CreateAsyncScope();

        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider
            .GetRequiredService<IProjectChargeNumberGenerator>()
            .NextAsync(Tenant, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TheSameChargeNumberTwiceIs412()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var project = await ProjectPersistenceTests.SaveNewProjectAsync(factory);
        await SaveChargeAsync(factory, Charge(project.Id, 1, AdvanceMilestone));

        // Otro hito con el mismo número: sólo salta el índice del número, y no se confunde con el del hito.
        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(
            () => SaveChargeAsync(factory, Charge(project.Id, 1, DeliveryMilestone)));

        Assert.Equal("concurrency.conflict", conflict.Code);
    }
}
