using System.Collections.Concurrent;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.ServiceContracts.Application;
using Modules.ServiceContracts.Domain;
using Modules.ServiceContracts.Infrastructure.Persistence;
using Modules.ServiceContracts.Infrastructure.Reminders;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using Testcontainers.PostgreSql;
using static Modules.ServiceContracts.IntegrationTests.ServiceContractsApiHarness;

namespace Modules.ServiceContracts.IntegrationTests;

/// <summary>
/// La corrida diaria de un tenant (spec cobros-recurrentes §3.3 y §3.4) contra Postgres real: la deduplicación vive en índices
/// únicos y sólo la base la prueba. El reloj del tenant es fijo (09:00 del 2026-03-10 en Bogotá) y los envíos van a grabadores:
/// nada depende del día en que corre la prueba.
/// </summary>
public sealed class ServiceContractsReminderProcessorTests : IAsyncLifetime
{
    private static readonly Guid Tenant = Guid.Parse(ServiceContractsApiHarness.TenantId);
    private static readonly DateOnly Today = new(2026, 3, 10);

    // 09:00 en America/Bogota (UTC-5, sin horario de verano), una hora después de SendHourLocal = 8.
    private static readonly DateTimeOffset NineLocal = new(2026, 3, 10, 14, 0, 0, TimeSpan.Zero);

    private readonly MutableTenantClock clock = new(NineLocal);
    private readonly RecordingCustomerEmail customerEmail = new();
    private readonly RecordingStaffEmail staffEmail = new();
    private readonly RecordingWhatsApp whatsApp = new();
    private readonly ChargeClash chargeClash = new();
    private PostgreSqlContainer database = null!;
    private QepApiFactory factory = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        database = await StartDatabaseAsync();
        factory = new QepApiFactory(database.GetConnectionString(), services =>
        {
            services.RemoveAll<ITenantClock>();
            services.AddSingleton<ITenantClock>(clock);
            services.RemoveAll<IServiceContractsCustomerEmail>();
            services.AddSingleton<IServiceContractsCustomerEmail>(customerEmail);
            services.RemoveAll<IServiceContractsStaffEmail>();
            services.AddSingleton<IServiceContractsStaffEmail>(staffEmail);
            services.RemoveAll<IServiceContractsWhatsAppOutbound>();
            services.AddSingleton<IServiceContractsWhatsAppOutbound>(whatsApp);

            // Transparente salvo que una prueba arme `chargeClash`: ahí mete la escritura de «otra réplica» entre la lectura del
            // servicio y el SaveChanges de la generación, el único hueco en que IX_charges_service_period puede chocar.
            var charges = services.Single(descriptor => descriptor.ServiceType == typeof(IChargeRepository));
            services.Remove(charges);
            services.AddScoped<IChargeRepository>(provider => new InterleavingChargeRepository(
                (IChargeRepository)ActivatorUtilities.CreateInstance(provider, charges.ImplementationType!), chargeClash));
        });
        await SeedTenantAsync(factory);
    }

    public async ValueTask DisposeAsync()
    {
        await factory.DisposeAsync();
        await database.DisposeAsync();
    }

    [Fact]
    public async Task ADueTodayChargeGetsOneEmailOneMessageRowAndOneStepRow()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        var charge = await SeedChargeAsync(customer, Today);

        await ProcessAsync();

        var sent = Assert.Single(customerEmail.Sent);
        Assert.Equal(ServiceContractsMessageKind.Reminder, sent.Kind);
        Assert.Equal("acme@example.com", sent.ToAddress);
        Assert.Equal("Acme", sent.CustomerName);
        Assert.Equal(Today, sent.NearestDueDate);
        var message = Assert.Single(await MessagesAsync());
        Assert.Equal(MessageDeliveryStatus.Sent, message.Status);
        Assert.Equal(CustomerMessageKind.Reminder, message.Kind);
        Assert.Equal(BillingChannel.Email, message.Channel);
        Assert.Equal(Today, message.RunDate);
        var step = Assert.Single(await StepsAsync());
        Assert.Equal((charge.Id, "due", message.Id), (step.ChargeId, step.Step, step.MessageId));
        var run = Assert.Single(await RunsAsync());
        Assert.NotNull(run.FinishedAt);
    }

    [Fact]
    public async Task RunningTwiceTheSameDaySendsNothingMore()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        await SeedChargeAsync(customer, Today);

        await ProcessAsync();
        clock.UtcNow = NineLocal.AddHours(3);
        await ProcessAsync();

        Assert.Single(customerEmail.Sent);
        Assert.Single(staffEmail.Sent);
        Assert.Single(await MessagesAsync());
    }

    [Fact]
    public async Task TwoConcurrentRunsGenerateOnceAndMessageOnce()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        // El período anterior está pagado; el de hoy entra en ventana y lo tiene que generar la corrida.
        var service = await SeedServiceAsync(customer, Today.AddMonths(-1), lastGenerated: Today.AddMonths(-1), paidDueDates: [Today.AddMonths(-1)]);

        await Task.WhenAll(ProcessAsync(), ProcessAsync());

        Assert.Equal([Today.AddMonths(-1), Today], (await ChargesOfAsync(service)).Select(c => c.DueDate));
        Assert.Single(customerEmail.Sent);
        Assert.Single(await MessagesAsync());
        Assert.Single(await StepsAsync());
    }

    [Fact]
    public async Task ACatchUpCoversOnlyTheLatestDueStep()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        var charge = await SeedChargeAsync(customer, Today.AddDays(-12));

        await ProcessAsync();

        var step = Assert.Single(await StepsAsync());
        Assert.Equal((charge.Id, "after_10"), (step.ChargeId, step.Step));
        Assert.Equal(ServiceContractsMessageKind.Overdue, Assert.Single(customerEmail.Sent).Kind);
    }

    [Fact]
    public async Task ACatchUpGeneratesEveryMissedPeriod()
    {
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        // Fecha fija (no relativa al día de la corrida): 10 dic → 10 ene, 10 feb, 10 mar caen en la ventana de hoy + 5.
        var anchor = new DateOnly(2025, 12, 10);
        var service = await SeedServiceAsync(customer, anchor, lastGenerated: anchor, paidDueDates: [anchor]);

        await ProcessAsync();

        Assert.Equal(
            [anchor, new DateOnly(2026, 1, 10), new DateOnly(2026, 2, 10), new DateOnly(2026, 3, 10)],
            (await ChargesOfAsync(service)).Select(c => c.DueDate));
        Assert.Equal(new DateOnly(2026, 3, 10), (await ServiceAsync(service)).LastGeneratedPeriodDate);
    }

    [Fact]
    public async Task TheRunGeneratesTheChargeFiveDaysBeforeItsDueDateAndNotEarlier()
    {
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        var inWindow = Today.AddDays(5);
        var outOfWindow = Today.AddDays(6);
        var reached = await SeedServiceAsync(customer, inWindow.AddMonths(-1), lastGenerated: inWindow.AddMonths(-1), paidDueDates: [inWindow.AddMonths(-1)]);
        var notYet = await SeedServiceAsync(customer, outOfWindow.AddMonths(-1), lastGenerated: outOfWindow.AddMonths(-1), paidDueDates: [outOfWindow.AddMonths(-1)]);

        await ProcessAsync();

        Assert.Contains(inWindow, (await ChargesOfAsync(reached)).Select(c => c.DueDate));
        Assert.DoesNotContain(outOfWindow, (await ChargesOfAsync(notYet)).Select(c => c.DueDate));
    }

    // Spec reajuste §6.4: la revisión de un contrato Ipc entra en la ventana sin precio decidido; el cobro espera y al cliente
    // no se le manda nada.
    [Fact]
    public async Task AnIpcContractWhoseReviewEntersTheWindowIsHeld()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        var previous = new DateOnly(2026, 2, 12);
        var review = new DateOnly(2026, 3, 12);
        var service = await SeedServiceAsync(
            customer, previous, lastGenerated: previous, paidDueDates: [previous], mode: AdjustmentMode.Ipc, reviewDate: review);
        var version = (await ServiceAsync(service)).Version;

        await ProcessAsync();

        Assert.Equal([previous], (await ChargesOfAsync(service)).Select(c => c.PeriodDate));
        var stored = await ServiceAsync(service);
        Assert.Equal(Today, stored.HeldSince);
        Assert.Equal(version + 1, stored.Version);
        Assert.Equal(review, stored.NextReviewDate);
        Assert.Equal(previous, stored.LastGeneratedPeriodDate);
        Assert.Empty(customerEmail.Sent);
        Assert.Empty(whatsApp.Sent);
        Assert.Empty(await MessagesAsync());
    }

    [Fact]
    public async Task AManualContractGeneratesUnreviewedAndMovesItsReview()
    {
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        var previous = new DateOnly(2026, 2, 12);
        var review = new DateOnly(2026, 3, 12);
        var service = await SeedServiceAsync(
            customer, previous, lastGenerated: previous, paidDueDates: [previous], reviewDate: review);

        await ProcessAsync();

        var charge = (await ChargesOfAsync(service))[^1];
        Assert.Equal((review, review, true, 100000m), (charge.PeriodDate, charge.DueDate, charge.PriceUnreviewed, charge.Amount));
        var stored = await ServiceAsync(service);
        Assert.Equal(review.AddMonths(12), stored.NextReviewDate);
        Assert.Null(stored.HeldSince);
    }

    [Theory]
    [InlineData(AdjustmentMode.Ipc, PriceChangeOrigin.Ipc)]
    [InlineData(AdjustmentMode.Manual, PriceChangeOrigin.Scheduled)]
    public async Task AScheduledChangeAppliesInTheRunAndLeavesItsHistory(AdjustmentMode mode, PriceChangeOrigin origin)
    {
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        var previous = new DateOnly(2026, 2, 12);
        var review = new DateOnly(2026, 3, 12);
        var service = await SeedServiceAsync(
            customer, previous, lastGenerated: previous, paidDueDates: [previous], mode: mode, reviewDate: review);
        var schedule = await SeedScheduleAsync(service, origin == PriceChangeOrigin.Ipc, 107000m);

        await ProcessAsync();

        var charge = (await ChargesOfAsync(service))[^1];
        Assert.Equal((review, review, false, 107000m), (charge.PeriodDate, charge.DueDate, charge.PriceUnreviewed, charge.Amount));
        var stored = await ServiceAsync(service);
        Assert.Equal((107000m, review.AddMonths(12)), (stored.Price, stored.NextReviewDate));
        Assert.Null(stored.HeldSince);
        var applied = await WithDbAsync(db => db.ServicePriceSchedules.AsNoTracking().SingleAsync(s => s.Id == schedule, Ct));
        Assert.Equal((PriceScheduleStatus.Applied, (DateOnly?)review), (applied.Status, applied.AppliedPeriodDate));
        var change = Assert.Single(await WithDbAsync(db => db.ServicePriceChanges.AsNoTracking().ToListAsync(Ct)));
        Assert.Equal((origin, (Guid?)schedule), (change.Origin, change.ScheduleId));
        Assert.Equal((100000m, 107000m), (change.PreviousPrice, change.NewPrice));
    }

    // Spec reajuste §6.5: los períodos liberados juntos vencen el mismo día, cada uno con su período.
    [Fact]
    public async Task HeldPeriodsReleasedLateShareTheirDueDate()
    {
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        var previous = new DateOnly(2026, 1, 5);
        var review = new DateOnly(2026, 2, 5);
        var service = await SeedServiceAsync(
            customer, previous, lastGenerated: previous, paidDueDates: [previous], mode: AdjustmentMode.Ipc, reviewDate: review,
            heldOn: new DateOnly(2026, 2, 1));
        await SeedScheduleAsync(service, ipc: true, 107000m);

        await ProcessAsync();

        var released = (await ChargesOfAsync(service))
            .Where(c => c.Status == ChargeStatus.Pending).OrderBy(c => c.PeriodDate).ToList();
        Assert.Equal([review, review.AddMonths(1)], released.Select(c => c.PeriodDate));
        Assert.All(released, charge => Assert.Equal((Today.AddDays(5), 107000m), (charge.DueDate, charge.Amount)));
        var stored = await ServiceAsync(service);
        Assert.Null(stored.HeldSince);
        Assert.Equal(review.AddMonths(1), stored.LastGeneratedPeriodDate);
    }

    [Fact]
    public async Task AnOverdueMessageGroupsEveryOverdueChargeWithOneTotalPerCurrency()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        await SeedChargeAsync(customer, Today.AddDays(-3), price: 450000m, currency: "COP", name: "Hosting");
        await SeedChargeAsync(customer, Today.AddDays(-10), price: 20m, currency: "USD", name: "Dominio");

        await ProcessAsync();

        var sent = Assert.Single(customerEmail.Sent);
        Assert.Equal(ServiceContractsMessageKind.Overdue, sent.Kind);
        Assert.Equal(2, sent.Lines.Count);
        Assert.Equal(
            new HashSet<CurrencyAmountDto> { new("COP", 450000m), new("USD", 20m) },
            sent.TotalByCurrency.ToHashSet());
        Assert.Equal(Today.AddDays(-10), sent.NearestDueDate);
        Assert.Equal(10, sent.Lines.Single(line => line.Currency == "USD").DaysOverdue);
        Assert.Single(await MessagesAsync());
        Assert.Equal(2, (await StepsAsync()).Count);
    }

    [Fact]
    public async Task TwoCustomersGetTwoMessagesAndOneCustomerNeverGetsTwo()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var acme = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        var globex = await SeedCustomerAsync(factory, Tenant, "Globex", email: "globex@example.com");
        await SeedProfileAsync(acme, BillingChannel.Email, assignee);
        await SeedProfileAsync(globex, BillingChannel.Email, assignee);
        await SeedChargeAsync(acme, Today, name: "Hosting");
        await SeedChargeAsync(acme, Today.AddDays(4), name: "Soporte");
        await SeedChargeAsync(globex, Today, name: "Hosting");

        await ProcessAsync();

        Assert.Equal(["acme@example.com", "globex@example.com"], customerEmail.Sent.Select(m => m.ToAddress).Order());
        Assert.Equal(2, customerEmail.Sent.Single(m => m.ToAddress == "acme@example.com").Lines.Count);
        Assert.Equal(2, (await MessagesAsync()).Count);
        Assert.Equal(3, (await StepsAsync()).Count);
    }

    [Fact]
    public async Task PaidAndCancelledChargesGetNoReminderButAPausedServicesPendingChargesDo()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var acme = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        var globex = await SeedCustomerAsync(factory, Tenant, "Globex", email: "globex@example.com");
        await SeedProfileAsync(acme, BillingChannel.Email, assignee);
        await SeedProfileAsync(globex, BillingChannel.Email, assignee);
        await SeedServiceAsync(acme, Today, lastGenerated: Today, paidDueDates: [Today]);
        await SeedServiceAsync(acme, Today, lastGenerated: Today, pendingDueDates: [Today], status: ServiceContractStatus.Cancelled);
        await SeedServiceAsync(globex, Today, lastGenerated: Today, pendingDueDates: [Today], status: ServiceContractStatus.Paused);

        await ProcessAsync();

        Assert.Equal("globex@example.com", Assert.Single(customerEmail.Sent).ToAddress);
    }

    [Fact]
    public async Task APausedServiceGeneratesNoNewCharge()
    {
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        var service = await SeedServiceAsync(
            customer, Today.AddMonths(-1), lastGenerated: Today.AddMonths(-1), paidDueDates: [Today.AddMonths(-1)], status: ServiceContractStatus.Paused);

        await ProcessAsync();

        Assert.Equal([Today.AddMonths(-1)], (await ChargesOfAsync(service)).Select(c => c.DueDate));
    }

    [Fact]
    public async Task BeforeTheSendHourNothingHappens()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        await SeedChargeAsync(customer, Today);
        var service = await SeedServiceAsync(customer, Today.AddMonths(-1), lastGenerated: Today.AddMonths(-1), paidDueDates: [Today.AddMonths(-1)]);
        clock.UtcNow = new DateTimeOffset(2026, 3, 10, 12, 59, 0, TimeSpan.Zero); // 07:59 en Bogotá

        await ProcessAsync();

        Assert.Empty(customerEmail.Sent);
        Assert.Empty(staffEmail.Sent);
        Assert.Empty(await MessagesAsync());
        Assert.Empty(await RunsAsync());
        Assert.Single(await ChargesOfAsync(service));
    }

    [Fact]
    public async Task AWhatsAppProfileWithoutConnectionFailsWithChannelNotConfiguredAndNeverFallsBackToEmail()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", phoneE164: "+573001112233", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.WhatsApp, assignee);
        await SeedChargeAsync(customer, Today);

        await ProcessAsync();

        Assert.Empty(customerEmail.Sent);
        Assert.Empty(whatsApp.Sent);
        var message = Assert.Single(await MessagesAsync());
        Assert.Equal((MessageDeliveryStatus.Failed, "channel_not_configured", BillingChannel.WhatsApp), (message.Status, message.FailureCode, message.Channel));
        Assert.Single(await StepsAsync());
    }

    [Fact]
    public async Task AWhatsAppProfileWithAConnectionSendsThroughItToThePhone()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", phoneE164: "+573001112233", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.WhatsApp, assignee);
        await SeedChargeAsync(customer, Today);
        var connectionId = Guid.NewGuid();
        await SeedWhatsAppConnectionAsync(connectionId);

        await ProcessAsync();

        var (sent, usedConnection) = Assert.Single(whatsApp.Sent);
        Assert.Equal(("+573001112233", connectionId), (sent.ToAddress, usedConnection));
        var context = Assert.Single(whatsApp.Contexts);
        Assert.Equal((Tenant, customer, assignee), (context.TenantId, context.CustomerId, context.SentByMemberId));
        Assert.Empty(customerEmail.Sent);
        Assert.Equal(MessageDeliveryStatus.Sent, Assert.Single(await MessagesAsync()).Status);
    }

    [Fact]
    public async Task AWhatsAppProfileWhoseConnectionLacksTheTemplateFailsTemplateNotApproved()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", phoneE164: "+573001112233", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.WhatsApp, assignee);
        await SeedChargeAsync(customer, Today);
        await SeedWhatsAppConnectionAsync(Guid.NewGuid());
        whatsApp.Result = new ServiceContractsSendResult.Failed("template_not_approved");

        await ProcessAsync();

        Assert.Empty(customerEmail.Sent);
        var message = Assert.Single(await MessagesAsync());
        Assert.Equal((MessageDeliveryStatus.Failed, "template_not_approved", BillingChannel.WhatsApp), (message.Status, message.FailureCode, message.Channel));
    }

    [Fact]
    public async Task AWhatsAppProfileWhoseCustomerLostThePhoneFailsWithNoPhone()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.WhatsApp, assignee);
        await SeedChargeAsync(customer, Today);
        await SeedWhatsAppConnectionAsync(Guid.NewGuid());

        await ProcessAsync();

        Assert.Empty(whatsApp.Sent);
        Assert.Empty(customerEmail.Sent);
        Assert.Equal("no_phone", Assert.Single(await MessagesAsync()).FailureCode);
    }

    [Fact]
    public async Task AnEmailProfileWhoseCustomerLostTheAddressFailsWithNoEmail()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", phoneE164: "+573001112233");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        await SeedChargeAsync(customer, Today);

        await ProcessAsync();

        Assert.Empty(customerEmail.Sent);
        Assert.Empty(whatsApp.Sent);
        var message = Assert.Single(await MessagesAsync());
        Assert.Equal((MessageDeliveryStatus.Failed, "no_email"), (message.Status, message.FailureCode));
    }

    [Fact]
    public async Task TheDigestGoesOncePerAssigneeWithDueSoonOverdueAndFailedRows()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var upcoming = await SeedCustomerAsync(factory, Tenant, "Upcoming", email: "upcoming@example.com");
        var late = await SeedCustomerAsync(factory, Tenant, "Late", email: "late@example.com");
        var unreachable = await SeedCustomerAsync(factory, Tenant, "Unreachable");
        foreach (var customer in new[] { upcoming, late, unreachable })
        {
            await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        }

        await SeedChargeAsync(upcoming, Today.AddDays(3), name: "Due soon");
        await SeedChargeAsync(upcoming, Today.AddDays(6), name: "Too far");
        await SeedChargeAsync(late, Today.AddDays(-4), name: "Overdue");
        await SeedChargeAsync(unreachable, Today.AddDays(1), name: "Failed");

        await ProcessAsync();
        clock.UtcNow = NineLocal.AddHours(2);
        await ProcessAsync();

        var digest = Assert.Single(staffEmail.Sent);
        Assert.Equal(("owner@example.com", "Owner"), (digest.ToAddress, digest.MemberName));
        Assert.Equal(["Due soon", "Failed"], digest.DueSoon.Select(row => row.ServiceName).Order());
        Assert.Equal(["Overdue"], digest.Overdue.Select(row => row.ServiceName));
        var failed = Assert.Single(digest.FailedReminders);
        Assert.Equal(("Failed", "Unreachable", "no_email"), (failed.ServiceName, failed.CustomerName, failed.FailureCode));
        Assert.Equal([new CurrencyAmountDto("COP", 100000m)], digest.OverdueTotalByCurrency);
        var row = Assert.Single(await DigestsAsync());
        Assert.Equal((assignee, MessageDeliveryStatus.Sent), (row.MemberId, row.Status));
    }

    [Fact]
    public async Task AnAssigneeNoLongerActiveOrWithoutManageSendsTheRowsToEveryManager()
    {
        var removed = await SeedMemberAsync(factory, "gone@example.com", "Gone", "billing", removed: true);
        var advisor = await SeedMemberAsync(factory, "advisor@example.com", "Advisor", "advisor");
        await SeedMemberAsync(factory, "admin@example.com", "Admin", "admin");
        await SeedMemberAsync(factory, "billing@example.com", "Billing", "billing");
        var acme = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        var globex = await SeedCustomerAsync(factory, Tenant, "Globex", email: "globex@example.com");
        await SeedProfileAsync(acme, BillingChannel.Email, removed);
        await SeedProfileAsync(globex, BillingChannel.Email, advisor);
        await SeedChargeAsync(acme, Today, name: "Acme hosting");
        await SeedChargeAsync(globex, Today, name: "Globex hosting");

        await ProcessAsync();

        Assert.Equal(["admin@example.com", "billing@example.com"], staffEmail.Sent.Select(d => d.ToAddress).Order());
        Assert.All(staffEmail.Sent, digest =>
            Assert.Equal(["Acme hosting", "Globex hosting"], digest.DueSoon.Select(row => row.ServiceName).Order()));
        Assert.Equal(2, (await DigestsAsync()).Count);
    }

    [Fact]
    public async Task NoRowsOfInterestSendsNoDigest()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        await SeedChargeAsync(customer, Today.AddDays(20));

        await ProcessAsync();

        Assert.Empty(staffEmail.Sent);
        Assert.Empty(await DigestsAsync());
        Assert.NotNull(Assert.Single(await RunsAsync()).FinishedAt);
    }

    // Spec reajuste §6.6: el digest sale aunque no haya un solo cobro de interés.
    [Fact]
    public async Task AMemberWithOnlyPriceReviewsGetsTheDigest()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        await SeedReviewAsync(customer, Today.AddDays(10));

        await ProcessAsync();

        var digest = Assert.Single(staffEmail.Sent);
        Assert.Equal("owner@example.com", digest.ToAddress);
        Assert.Equal(
            new ServiceContractsPriceReviewRow(
                "Acme", "Hosting", 100000m, "COP", Today.AddDays(10), Today.AddDays(5), "Due", 2025, true, null),
            Assert.Single(digest.PriceReviews));
        Assert.Empty(digest.HeldCharges);
        Assert.Empty(digest.DueSoon);
        Assert.Empty(digest.Overdue);
        Assert.Empty(digest.FailedReminders);
        Assert.Equal(MessageDeliveryStatus.Sent, Assert.Single(await DigestsAsync()).Status);
    }

    [Fact]
    public async Task HeldContractsGoToTheHeldSection()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        await WithDbAsync(async db =>
        {
            db.IpcRates.Add(IpcRate.Create(Tenant, 2025, 5.2m, null, NineLocal));
            return await db.SaveChangesAsync(Ct);
        });
        var review = new DateOnly(2026, 2, 5);
        var heldOn = new DateOnly(2026, 2, 1);
        await SeedReviewAsync(customer, review, heldOn);

        await ProcessAsync();

        var digest = Assert.Single(staffEmail.Sent);
        Assert.Equal(
            new ServiceContractsPriceReviewRow(
                "Acme", "Hosting", 100000m, "COP", review, review.AddDays(-5), "Held", 2025, false, heldOn),
            Assert.Single(digest.HeldCharges));
        Assert.Empty(digest.PriceReviews);
    }

    [Fact]
    public async Task AContractWithoutProfileGoesToEveryManager()
    {
        await SeedMemberAsync(factory, "admin@example.com", "Admin", "admin");
        await SeedMemberAsync(factory, "billing@example.com", "Billing", "billing");
        await SeedMemberAsync(factory, "advisor@example.com", "Advisor", "advisor");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedReviewAsync(customer, Today.AddDays(10), name: "Acme hosting");

        await ProcessAsync();

        Assert.Equal(["admin@example.com", "billing@example.com"], staffEmail.Sent.Select(digest => digest.ToAddress).Order());
        Assert.All(staffEmail.Sent, digest => Assert.Equal(["Acme hosting"], digest.PriceReviews.Select(row => row.ServiceName)));
    }

    // Un cambio que cubre la revisión ya la resolvió: no pide nada.
    [Fact]
    public async Task ScheduledContractsAreNotInTheDigest()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        var service = await SeedReviewAsync(customer, Today.AddDays(10));
        await SeedScheduleAsync(service, ipc: true, 107000m);

        await ProcessAsync();

        Assert.Empty(staffEmail.Sent);
        Assert.Empty(await DigestsAsync());
    }

    // Una réplica reclamó el digest y se cayó antes de guardar nada más: vencidos los leases, la corrida retomada vuelve a
    // reclamarlo y publica un solo evento de revisiones.
    [Fact]
    public async Task TheDigestIsSentOncePerDayWithReviews()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        await SeedReviewAsync(customer, Today.AddDays(10));
        await WithDbAsync(async db =>
        {
            db.TenantRuns.Add(new TenantRun { TenantId = Tenant, RunDate = Today, ClaimedUntil = NineLocal.AddMinutes(-1) });
            db.DailyDigests.Add(new DailyDigest
            {
                TenantId = Tenant,
                MemberId = assignee,
                RunDate = Today,
                Status = MessageDeliveryStatus.Sending,
                ClaimedUntil = NineLocal.AddMinutes(-6),
            });
            return await db.SaveChangesAsync(Ct);
        });

        await ProcessAsync();

        Assert.Single(staffEmail.Sent);
        Assert.Equal(MessageDeliveryStatus.Sent, Assert.Single(await DigestsAsync()).Status);
        Assert.Equal(1, await PriceReviewEventCountAsync());
    }

    // Que las revisiones no se puedan leer no deja sin digest de cobros ni deja el día abierto.
    [Fact]
    public async Task AFailureLoadingThePriceReviewsStillSendsTheChargeDigest()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        await SeedChargeAsync(customer, Today, name: "Dominio");
        await SeedReviewAsync(customer, Today.AddDays(10));
        // Sólo la carga de revisiones lee las tasas, y sólo si hay alguna revisión abierta.
        await ExecuteSqlAsync("ALTER TABLE billing.ipc_rates RENAME TO ipc_rates_unavailable;");

        await ProcessAsync();

        var digest = Assert.Single(staffEmail.Sent);
        Assert.Equal(["Dominio"], digest.DueSoon.Select(row => row.ServiceName));
        Assert.Empty(digest.PriceReviews);
        Assert.Empty(digest.HeldCharges);
        Assert.Equal(MessageDeliveryStatus.Sent, Assert.Single(await DigestsAsync()).Status);
        Assert.Equal(0, await PriceReviewEventCountAsync());
        Assert.NotNull(Assert.Single(await RunsAsync()).FinishedAt);
    }

    [Fact]
    public async Task AFailingCustomerSendDoesNotStopTheOthers()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var broken = await SeedCustomerAsync(factory, Tenant, "Broken", email: "broken@example.com");
        var fine = await SeedCustomerAsync(factory, Tenant, "Fine", email: "fine@example.com");
        await SeedProfileAsync(broken, BillingChannel.Email, assignee);
        await SeedProfileAsync(fine, BillingChannel.Email, assignee);
        var brokenCharge = await SeedChargeAsync(broken, Today);
        await SeedChargeAsync(fine, Today);
        customerEmail.ThrowFor = "broken@example.com";

        await ProcessAsync();

        Assert.Equal("fine@example.com", Assert.Single(customerEmail.Sent).ToAddress);
        var messages = await MessagesAsync();
        var failed = messages.Single(m => m.CustomerId == broken);
        Assert.Equal((MessageDeliveryStatus.Failed, "send_failed"), (failed.Status, failed.FailureCode));
        Assert.Equal(MessageDeliveryStatus.Sent, messages.Single(m => m.CustomerId == fine).Status);
        Assert.Contains(await StepsAsync(), step => step.ChargeId == brokenCharge.Id && step.MessageId == failed.Id);
    }

    [Fact]
    public async Task ASendingMessageWhoseLeaseExpiredIsRetriedOnce()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        var charge = await SeedChargeAsync(customer, Today);
        // Una réplica reclamó el mensaje y se cayó antes de enviarlo: la fila quedó Sending con el lease vencido y la corrida sin terminar.
        var messageId = await SeedStaleSendingMessageAsync(customer, charge.Id, "due", alreadyRetried: false);

        await ProcessAsync();

        Assert.Equal("acme@example.com", Assert.Single(customerEmail.Sent).ToAddress);
        var message = Assert.Single(await MessagesAsync());
        Assert.Equal((messageId, MessageDeliveryStatus.Sent, (string?)null), (message.Id, message.Status, message.FailureCode));
        Assert.Single(await StepsAsync());
    }

    [Fact]
    public async Task ASendingMessageThatAlreadyHadItsRetryIsMarkedFailed()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        var charge = await SeedChargeAsync(customer, Today);
        await SeedStaleSendingMessageAsync(customer, charge.Id, "due", alreadyRetried: true);

        await ProcessAsync();

        Assert.Empty(customerEmail.Sent);
        var message = Assert.Single(await MessagesAsync());
        Assert.Equal((MessageDeliveryStatus.Failed, "send_failed"), (message.Status, message.FailureCode));
    }

    /// <summary>
    /// Review 9+10, T10-I1 (a): el envío salió pero marcar <c>Sent</c> falló. La fila queda <c>Sending</c> con su lease, y si la
    /// corrida se diera por terminada nadie la volvería a mirar. Sin cerrar el día, el tick siguiente la retoma (spec §2, una vez).
    /// </summary>
    [Fact]
    public async Task AFailureAfterTheClaimKeepsTheDayOpenUntilTheMessageIsRetaken()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        await SeedChargeAsync(customer, Today);
        await ExecuteSqlAsync(
            """
            CREATE FUNCTION billing.test_refuse_sent() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RAISE EXCEPTION ''mark sent refused''; END';
            CREATE TRIGGER test_refuse_sent BEFORE UPDATE ON billing.customer_messages
                FOR EACH ROW WHEN (NEW.status = 'Sent') EXECUTE FUNCTION billing.test_refuse_sent();
            """);

        await ProcessAsync();

        Assert.Single(customerEmail.Sent);
        Assert.Equal(MessageDeliveryStatus.Sending, Assert.Single(await MessagesAsync()).Status);
        Assert.Null(Assert.Single(await RunsAsync()).FinishedAt);

        await ExecuteSqlAsync("DROP TRIGGER test_refuse_sent ON billing.customer_messages;");
        clock.UtcNow = NineLocal.AddMinutes(20);
        await ProcessAsync();

        // Al menos una vez: el proveedor ya lo había aceptado, así que el cliente lo recibe dos veces (spec §3.3).
        Assert.Equal(2, customerEmail.Sent.Length);
        Assert.Equal(MessageDeliveryStatus.Sent, Assert.Single(await MessagesAsync()).Status);
        Assert.NotNull(Assert.Single(await RunsAsync()).FinishedAt);
    }

    /// <summary>
    /// Review 9+10, T10-I1 (b): la réplica A sigue enviando cuando vence el lease de la corrida; B la retoma, ve el mensaje de A con
    /// su lease vivo y no lo toca. Si B cerrara el día y A muriera, el mensaje quedaría colgado para siempre.
    /// </summary>
    [Fact]
    public async Task AReplicaThatRetakesTheRunWhileAMessageLeaseIsLiveDoesNotCloseTheDay()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        var charge = await SeedChargeAsync(customer, Today);
        var messageId = await SeedSendingMessageAsync(
            customer, charge.Id, "due", claimedUntil: NineLocal.AddMinutes(3), runClaimedUntil: NineLocal.AddMinutes(-1));

        await ProcessAsync();

        Assert.Empty(customerEmail.Sent);
        Assert.Equal(MessageDeliveryStatus.Sending, Assert.Single(await MessagesAsync()).Status);
        Assert.Null(Assert.Single(await RunsAsync()).FinishedAt);

        // A murió sin marcar nada: vencidos los dos leases, el tick siguiente retoma el mensaje y cierra el día.
        clock.UtcNow = NineLocal.AddMinutes(10);
        await ProcessAsync();

        Assert.Equal("acme@example.com", Assert.Single(customerEmail.Sent).ToAddress);
        var message = Assert.Single(await MessagesAsync());
        Assert.Equal((messageId, MessageDeliveryStatus.Sent), (message.Id, message.Status));
        Assert.NotNull(Assert.Single(await RunsAsync()).FinishedAt);
    }

    /// <summary>
    /// Una fila <c>Sending</c> vencida que ningún paso del día retoma —el cobro se pagó entretanto, o es de un día que no terminó—
    /// no puede quedar colgada ni tener el día abierto para siempre: pasa a <c>Failed</c> y el día cierra.
    /// </summary>
    [Fact]
    public async Task StaleSendingRowsNobodyRetakesAreClosedAndTheDayFinishes()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        var service = await SeedServiceAsync(customer, Today, lastGenerated: Today, paidDueDates: [Today]);
        var paid = Assert.Single(await ChargesOfAsync(service));
        await SeedSendingMessageAsync(customer, paid.Id, "due", claimedUntil: NineLocal.AddMinutes(-15), runClaimedUntil: NineLocal.AddMinutes(-15));
        var yesterday = await SeedSendingMessageAsync(
            Guid.NewGuid(), paid.Id, "before_5", claimedUntil: NineLocal.AddDays(-1), runClaimedUntil: null, runDate: Today.AddDays(-1));
        await WithDbAsync(async db =>
        {
            db.DailyDigests.Add(new DailyDigest
            {
                TenantId = Tenant,
                MemberId = assignee,
                RunDate = Today,
                Status = MessageDeliveryStatus.Sending,
                ClaimedUntil = NineLocal.AddMinutes(-15),
            });
            return await db.SaveChangesAsync(Ct);
        });

        await ProcessAsync();

        Assert.Empty(customerEmail.Sent);
        Assert.Empty(staffEmail.Sent);
        Assert.All(await MessagesAsync(), message =>
            Assert.Equal((MessageDeliveryStatus.Failed, "send_failed"), (message.Status, message.FailureCode)));
        Assert.Contains(await MessagesAsync(), message => message.Id == yesterday);
        var digest = Assert.Single(await DigestsAsync());
        Assert.Equal((MessageDeliveryStatus.Failed, "send_failed"), (digest.Status, digest.FailureCode));
        Assert.NotNull(Assert.Single(await RunsAsync(), run => run.RunDate == Today).FinishedAt);
    }

    [Fact]
    public async Task FinishedAtIsWhenTheRunEndedNotWhenItStarted()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        await SeedChargeAsync(customer, Today);
        customerEmail.OnSend = () => clock.UtcNow = NineLocal.AddMinutes(2);

        await ProcessAsync();

        Assert.Equal(NineLocal.AddMinutes(2), Assert.Single(await RunsAsync()).FinishedAt);
    }

    /// <summary>
    /// Review 9+10, T10-I2: otra réplica generó el primer período entre la lectura del servicio y el SaveChanges de esta. El
    /// choque con IX_charges_service_period no es un error: se relee el servicio (ya avanzado) y se genera sólo lo que falta.
    /// El intento perdido no deja nada: ni el programado aplicado ni su fila de historial sin el cobro que los acompaña
    /// (spec reajuste §6.11).
    /// </summary>
    [Fact]
    public async Task AGenerationClashRereadsTheServiceAndGeneratesOnlyWhatIsLeft()
    {
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        var anchor = Today.AddMonths(-2);
        var service = await SeedServiceAsync(customer, anchor, lastGenerated: anchor, paidDueDates: [anchor]);
        var schedule = await SeedScheduleAsync(service, ipc: false, 107000m, effectiveFrom: Today);
        chargeClash.Arm(database.GetConnectionString());

        await ProcessAsync();

        Assert.Equal(2, chargeClash.AddRangeCalls);
        var charges = await ChargesOfAsync(service);
        Assert.Equal([anchor, Today.AddMonths(-1), Today], charges.Select(c => c.DueDate));
        Assert.Equal([100000m, 100000m, 107000m], charges.Select(c => c.Amount));
        var stored = await ServiceAsync(service);
        Assert.Equal((Today, 107000m), (stored.LastGeneratedPeriodDate, stored.Price));
        var applied = await WithDbAsync(db => db.ServicePriceSchedules.AsNoTracking().SingleAsync(s => s.Id == schedule, Ct));
        Assert.Equal((PriceScheduleStatus.Applied, (DateOnly?)Today), (applied.Status, applied.AppliedPeriodDate));
        var change = Assert.Single(await WithDbAsync(db => db.ServicePriceChanges.AsNoTracking().ToListAsync(Ct)));
        Assert.Equal(((Guid?)schedule, 107000m), (change.ScheduleId, change.NewPrice));
    }

    /// <summary>
    /// Final review: la cancelación cargó el servicio, la corrida generó y confirmó el cobro de hoy, y recién ahí la cancelación
    /// guarda. Si ganara, el servicio quedaría <c>Cancelled</c> con un <c>Pending</c> que nunca vio (F3 dice que eso no existe): tiene
    /// que perder con 412 por el token de versión y dejar todo como lo dejó la corrida.
    /// </summary>
    [Fact]
    public async Task ACancelThatLoadedBeforeTheRunGeneratedAnswers412AndLeavesNoPendingOnACancelledService()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        var anchor = Today.AddMonths(-1);
        var service = await SeedServiceAsync(customer, anchor, lastGenerated: anchor, pendingDueDates: [anchor]);
        var loadedVersion = (await ServiceAsync(service)).Version;
        chargeClash.ArmAfterListPendingByService(ProcessAsync);

        using var manager = CreateManager(factory);
        using var cancel = new HttpRequestMessage(HttpMethod.Post, $"{ServiceContractsUrl()}/services/{service.Value}/cancel");
        cancel.Headers.TryAddWithoutValidation("If-Match", $"\"{loadedVersion}\"");
        var response = await manager.SendAsync(cancel, Ct);

        var charges = await ChargesOfAsync(service);
        Assert.Equal([anchor, Today], charges.Select(c => c.DueDate));
        var stored = await ServiceAsync(service);
        Assert.False(
            stored.Status == ServiceContractStatus.Cancelled && charges.Any(c => c.Status == ChargeStatus.Pending),
            $"The service ended {stored.Status} with Pending charges on {string.Join(", ", charges.Where(c => c.Status == ChargeStatus.Pending).Select(c => c.DueDate))}.");
        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
        Assert.Equal(ServiceContractStatus.Active, stored.Status);
    }

    /// <summary>T10-I2: perder el único del día del cliente es «otra réplica ganó», no una excepción, y no deja filas a medias.</summary>
    [Fact]
    public async Task TheMessageClaimYieldsWhenAnotherReplicaHasTheCustomersDay()
    {
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        var first = await SeedChargeAsync(customer, Today);
        var second = await SeedChargeAsync(customer, Today.AddDays(5));

        var won = await ClaimAsync(customer, [(first.Id, "due")]);
        var lost = await ClaimAsync(customer, [(second.Id, "before_5")]);

        Assert.NotNull(won);
        Assert.Null(lost);
        Assert.Equal(won, Assert.Single(await MessagesAsync()).Id);
        Assert.Equal((first.Id, "due"), (Assert.Single(await StepsAsync()).ChargeId, Assert.Single(await StepsAsync()).Step));
    }

    /// <summary>T10-I2: el mismo paso de un cobro no se cubre dos veces aunque el mensaje sea otro (PK_reminder_steps).</summary>
    [Fact]
    public async Task TheMessageClaimYieldsWhenAnotherReplicaCoveredTheSameStep()
    {
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        var charge = await SeedChargeAsync(customer, Today);

        var won = await ClaimAsync(customer, [(charge.Id, "due")]);
        var lost = await ClaimAsync(customer, [(charge.Id, "due")], runDate: Today.AddDays(1));

        Assert.NotNull(won);
        Assert.Null(lost);
        Assert.Equal(won, Assert.Single(await MessagesAsync()).Id);
        Assert.Single(await StepsAsync());
    }

    /// <summary>T10-I2: el digest del día se reclama una vez; un lease vivo lo protege y uno vencido se retoma; uno enviado no vuelve.</summary>
    [Fact]
    public async Task TheDigestClaimYieldsToALiveLeaseAndRetakesAnExpiredOne()
    {
        var member = Guid.NewGuid();

        Assert.True(await ClaimDigestAsync(member, NineLocal));
        Assert.False(await ClaimDigestAsync(member, NineLocal.AddMinutes(1)));
        Assert.True(await ClaimDigestAsync(member, NineLocal.AddMinutes(6)));

        await WithServicesAsync(async services =>
        {
            await services.GetRequiredService<DailyDigestStore>().MarkSentAsync(Tenant, member, Today, NineLocal.AddMinutes(6), Ct);
            return true;
        });
        Assert.False(await ClaimDigestAsync(member, NineLocal.AddMinutes(30)));
        Assert.Equal(MessageDeliveryStatus.Sent, Assert.Single(await DigestsAsync()).Status);
    }

    /// <summary>T10-I2: una corrida retomada (lease vencido) no vuelve a mandar el digest que la otra réplica ya mandó.</summary>
    [Fact]
    public async Task ARetakenRunDoesNotResendTheDigestAnotherReplicaSent()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        await SeedChargeAsync(customer, Today.AddDays(3));
        await WithDbAsync(async db =>
        {
            db.TenantRuns.Add(new TenantRun { TenantId = Tenant, RunDate = Today, ClaimedUntil = NineLocal.AddMinutes(-1) });
            db.DailyDigests.Add(new DailyDigest
            {
                TenantId = Tenant,
                MemberId = assignee,
                RunDate = Today,
                Status = MessageDeliveryStatus.Sent,
                ClaimedUntil = NineLocal.AddMinutes(-6),
                SentAt = NineLocal.AddMinutes(-10),
            });
            return await db.SaveChangesAsync(Ct);
        });

        await ProcessAsync();

        Assert.Empty(staffEmail.Sent);
        Assert.Equal(MessageDeliveryStatus.Sent, Assert.Single(await DigestsAsync()).Status);
        Assert.NotNull(Assert.Single(await RunsAsync()).FinishedAt);
    }

    /// <summary>Review 9+10, T10-w: un tenant suspendido no genera, no avisa ni reclama el día aunque tenga el módulo prendido.</summary>
    [Fact]
    public async Task ASuspendedTenantIsSkipped()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        await SeedChargeAsync(customer, Today);
        var service = await SeedServiceAsync(customer, Today.AddMonths(-1), lastGenerated: Today.AddMonths(-1), paidDueDates: [Today.AddMonths(-1)]);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
            var tenant = await tenancy.Tenants.FindAsync([new Modules.Tenancy.Domain.TenantId(Tenant)], Ct);
            tenant!.Suspend(ChangeReason.Nonpayment, NineLocal);
            await tenancy.SaveChangesAsync(Ct);
        }

        await ProcessAsync();

        Assert.Empty(customerEmail.Sent);
        Assert.Empty(staffEmail.Sent);
        Assert.Empty(await RunsAsync());
        Assert.Single(await ChargesOfAsync(service));
    }

    /// <summary>
    /// Decisión del owner (spec §3.3, «cuyo cliente tiene perfil»): sin perfil no hay canal ni encargado, así que el cliente no recibe
    /// nada; el cobro no se pierde, va al digest de cada miembro que puede gestionar cobros.
    /// </summary>
    [Fact]
    public async Task ACustomerWithoutProfileGetsNoNoticeAndGoesToEveryManager()
    {
        await SeedMemberAsync(factory, "admin@example.com", "Admin", "admin");
        await SeedMemberAsync(factory, "billing@example.com", "Billing", "billing");
        await SeedMemberAsync(factory, "advisor@example.com", "Advisor", "advisor");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedChargeAsync(customer, Today, name: "Acme hosting");

        await ProcessAsync();

        Assert.Empty(customerEmail.Sent);
        Assert.Empty(whatsApp.Sent);
        Assert.Empty(await MessagesAsync());
        Assert.Empty(await StepsAsync());
        Assert.Equal(["admin@example.com", "billing@example.com"], staffEmail.Sent.Select(digest => digest.ToAddress).Order());
        Assert.All(staffEmail.Sent, digest => Assert.Equal(["Acme hosting"], digest.DueSoon.Select(row => row.ServiceName)));
    }

    /// <summary>Decisión del owner: el módulo apagado con servicios ya creados no genera, no avisa ni reclama el día.</summary>
    [Fact]
    public async Task ATenantWithServiceContractsOffIsSkipped()
    {
        var assignee = await SeedMemberAsync(factory, "owner@example.com", "Owner", "billing");
        var customer = await SeedCustomerAsync(factory, Tenant, "Acme", email: "acme@example.com");
        await SeedProfileAsync(customer, BillingChannel.Email, assignee);
        await SeedChargeAsync(customer, Today);
        var service = await SeedServiceAsync(customer, Today.AddMonths(-1), lastGenerated: Today.AddMonths(-1), paidDueDates: [Today.AddMonths(-1)]);
        await ExecuteSqlAsync("DELETE FROM tenancy.tenant_modules WHERE tenant_id = '" + ServiceContractsApiHarness.TenantId + "' AND module_key = 'billing';");

        await ProcessAsync();

        Assert.Empty(customerEmail.Sent);
        Assert.Empty(staffEmail.Sent);
        Assert.Empty(await MessagesAsync());
        Assert.Empty(await RunsAsync());
        Assert.Single(await ChargesOfAsync(service));
    }

    private Task<Guid?> ClaimAsync(Guid customerId, IReadOnlyList<(Guid ChargeId, string Step)> steps, DateOnly? runDate = null) =>
        WithServicesAsync(services => services.GetRequiredService<CustomerMessageStore>().TryClaimAsync(
            Tenant, customerId, runDate ?? Today, ServiceContractsMessageKind.Reminder, BillingChannel.Email, steps, NineLocal, Ct));

    private Task<bool> ClaimDigestAsync(Guid memberId, DateTimeOffset now) =>
        WithServicesAsync(services => services.GetRequiredService<DailyDigestStore>().TryClaimAsync(Tenant, memberId, Today, now, Ct));

    private Task<int> ExecuteSqlAsync(string sql) => WithDbAsync(db => db.Database.ExecuteSqlRawAsync(sql, Ct));

    private async Task<long> PriceReviewEventCountAsync()
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM platform.outbox_messages WHERE event_name = 'billing.price-reviews.digest.v1'", connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>
    /// Tarjeta 594: una cancelación que no viene del apagado (un timeout HTTP que llega como <see cref="TaskCanceledException"/>) corta la
    /// corrida de un tenant, no la pasada. Antes terminaba el worker en silencio hasta reiniciar el pod.
    /// </summary>
    [Fact]
    public async Task ACancelledTenantDoesNotStopTheOthers()
    {
        var other = Guid.Parse(ServiceContractsApiHarness.OtherTenantId);
        await SeedServiceAsync(Guid.NewGuid(), Today, Today);
        await SeedServiceAsync(Guid.NewGuid(), Today, Today, tenantId: other);
        var processor = new CancellingProcessor();
        var worker = new ServiceContractsReminderWorker(
            new OverridingScopeFactory(
                factory.Services.GetRequiredService<IServiceScopeFactory>(), typeof(IServiceContractsReminderProcessor), processor),
            Options.Create(new ServiceContractsOptions()),
            NullLogger<ServiceContractsReminderWorker>.Instance);

        await worker.RunOnceAsync(Ct);

        Assert.Equal(new[] { Tenant, other }.Order(), processor.Attempts.Order());
    }

    private sealed class CancellingProcessor : IServiceContractsReminderProcessor
    {
        private int calls;

        public ConcurrentQueue<Guid> Attempts { get; } = new();

        public Task ProcessTenantAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            Attempts.Enqueue(tenantId);
            return Interlocked.Increment(ref calls) == 1
                ? throw new TaskCanceledException("Simulated HTTP timeout, not a shutdown.")
                : Task.CompletedTask;
        }
    }

    /// <summary>Un scope de verdad con un servicio reemplazado: el recorrido y las guardas usan el resto tal cual.</summary>
    private sealed class OverridingScopeFactory(IServiceScopeFactory inner, Type serviceType, object instance) : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new Scope(inner.CreateScope(), serviceType, instance);

        private sealed class Scope(IServiceScope inner, Type serviceType, object instance) : IServiceScope, IAsyncDisposable
        {
            public IServiceProvider ServiceProvider { get; } = new Provider(inner.ServiceProvider, serviceType, instance);

            public void Dispose() => inner.Dispose();

            public ValueTask DisposeAsync() => inner is IAsyncDisposable disposable ? disposable.DisposeAsync() : ValueTask.CompletedTask;
        }

        private sealed class Provider(IServiceProvider inner, Type serviceType, object instance) : IServiceProvider
        {
            public object? GetService(Type type) => type == serviceType ? instance : inner.GetService(type);
        }
    }

    private async Task ProcessAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IServiceContractsReminderProcessor>().ProcessTenantAsync(Tenant, Ct);
    }

    private async Task<T> WithServicesAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private async Task<T> WithDbAsync<T>(Func<ServiceContractsDbContext, Task<T>> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ServiceContractsDbContext>());
    }

    private Task<List<CustomerMessage>> MessagesAsync() => WithDbAsync(db => db.CustomerMessages.AsNoTracking().ToListAsync(Ct));

    private Task<List<ReminderStep>> StepsAsync() => WithDbAsync(db => db.ReminderSteps.AsNoTracking().ToListAsync(Ct));

    private Task<List<DailyDigest>> DigestsAsync() => WithDbAsync(db => db.DailyDigests.AsNoTracking().ToListAsync(Ct));

    private Task<List<TenantRun>> RunsAsync() => WithDbAsync(db => db.TenantRuns.AsNoTracking().ToListAsync(Ct));

    private Task<List<Charge>> ChargesOfAsync(ServiceContractId serviceId) =>
        WithDbAsync(db => db.Charges.AsNoTracking().Where(c => c.ServiceId == serviceId).OrderBy(c => c.DueDate).ToListAsync(Ct));

    private Task<ServiceContract> ServiceAsync(ServiceContractId serviceId) =>
        WithDbAsync(db => db.Services.AsNoTracking().SingleAsync(s => s.Id == serviceId, Ct));

    private Task<bool> SeedProfileAsync(Guid customerId, BillingChannel channel, Guid assignee) =>
        WithDbAsync(async db =>
        {
            db.Profiles.Add(CustomerBillingProfile.Create(Tenant, customerId, channel, assignee, NineLocal));
            await db.SaveChangesAsync(Ct);
            return true;
        });

    private Task<bool> SeedWhatsAppConnectionAsync(Guid connectionId) =>
        WithDbAsync(async db =>
        {
            var settings = ServiceContractsSettings.Create(Tenant, NineLocal);
            settings.ChangeWhatsAppConnection(connectionId, NineLocal);
            db.Settings.Add(settings);
            await db.SaveChangesAsync(Ct);
            return true;
        });

    /// <summary>
    /// Un servicio mensual anclado en <paramref name="firstDueDate"/> que ya generó hasta <paramref name="lastGenerated"/>, con sus
    /// cobros sembrados a mano (pagados o pendientes): así la corrida sólo genera lo que de verdad falta.
    /// </summary>
    private Task<ServiceContractId> SeedServiceAsync(
        Guid customerId,
        DateOnly firstDueDate,
        DateOnly lastGenerated,
        DateOnly[]? paidDueDates = null,
        DateOnly[]? pendingDueDates = null,
        ServiceContractStatus status = ServiceContractStatus.Active,
        decimal price = 100000m,
        string currency = "COP",
        string name = "Hosting",
        AdjustmentMode mode = AdjustmentMode.Manual,
        DateOnly? reviewDate = null,
        DateOnly? heldOn = null,
        Guid? tenantId = null) =>
        WithDbAsync(async db =>
        {
            var service = ServiceContract.Create(
                ServiceContractId.New(), tenantId ?? Tenant, customerId, name, price, currency, BillingCycle.Monthly, firstDueDate, NineLocal);
            service.MarkGenerated(lastGenerated);
            if (reviewDate is { } review)
            {
                service.InitializePriceReview(mode, 0m, review);
            }

            // La retención como la deja la corrida de ese día: no genera nada, porque la revisión es el siguiente período.
            if (heldOn is { } held)
            {
                Assert.Empty(ChargeGenerator.Generate(service, null, GenerationMode.Run, held, NineLocal).Charges);
                Assert.Equal(held, service.HeldSince);
            }

            var charges = new List<Charge>();
            foreach (var due in paidDueDates ?? [])
            {
                var paid = Charge.Generate(service, due, NineLocal);
                paid.MarkPaid(due, null, Guid.NewGuid(), Today, NineLocal);
                charges.Add(paid);
            }

            charges.AddRange((pendingDueDates ?? []).Select(due => Charge.Generate(service, due, NineLocal)));
            if (status == ServiceContractStatus.Paused)
            {
                service.Pause(Today, NineLocal);
            }

            if (status == ServiceContractStatus.Cancelled)
            {
                service.Cancel(NineLocal);
                charges.ForEach(charge =>
                {
                    if (charge.Status == ChargeStatus.Pending)
                    {
                        charge.Cancel(NineLocal);
                    }
                });
            }

            db.Services.Add(service);
            db.Charges.AddRange(charges);
            await db.SaveChangesAsync(Ct);
            return service.Id;
        });

    /// <summary>
    /// Un contrato <c>Ipc</c> cuyo siguiente período es el de revisión, con el anterior pagado. Con
    /// <paramref name="heldOn"/> queda retenido desde ese día.
    /// </summary>
    private Task<ServiceContractId> SeedReviewAsync(
        Guid customerId, DateOnly reviewDate, DateOnly? heldOn = null, string name = "Hosting")
    {
        var previous = reviewDate.AddMonths(-1);
        return SeedServiceAsync(
            customerId, previous, lastGenerated: previous, paidDueDates: [previous], name: name, mode: AdjustmentMode.Ipc,
            reviewDate: reviewDate, heldOn: heldOn);
    }

    /// <summary>
    /// Un cambio pendiente: confirmado con el IPC (sobre el período de revisión) o programado a mano desde
    /// <paramref name="effectiveFrom"/>, que nulo es el período de revisión.
    /// </summary>
    private Task<Guid> SeedScheduleAsync(ServiceContractId serviceId, bool ipc, decimal newPrice, DateOnly? effectiveFrom = null) =>
        WithDbAsync(async db =>
        {
            var service = await db.Services.SingleAsync(s => s.Id == serviceId, Ct);
            var schedule = ipc
                ? ServicePriceSchedule.ConfirmIpc(service, 2025, 7m, newPrice, "IPC 2025 (7,00 %)", null, NineLocal)
                : ServicePriceSchedule.Schedule(service, null, newPrice, effectiveFrom, "Más usuarios", null, NineLocal);
            db.ServicePriceSchedules.Add(schedule);
            await db.SaveChangesAsync(Ct);
            return schedule.Id;
        });

    /// <summary>Un cobro <c>Pending</c> con ese vencimiento en un servicio propio que ya generó hasta ahí: la corrida no le agrega nada.</summary>
    private async Task<Charge> SeedChargeAsync(
        Guid customerId, DateOnly dueDate, decimal price = 100000m, string currency = "COP", string name = "Hosting")
    {
        var service = await SeedServiceAsync(
            customerId, dueDate, dueDate, pendingDueDates: [dueDate], price: price, currency: currency, name: name);
        return Assert.Single(await ChargesOfAsync(service));
    }

    private Task<Guid> SeedStaleSendingMessageAsync(Guid customerId, Guid chargeId, string step, bool alreadyRetried) =>
        WithDbAsync(async db =>
        {
            var message = new CustomerMessage
            {
                Id = Guid.CreateVersion7(),
                TenantId = Tenant,
                CustomerId = customerId,
                RunDate = Today,
                Kind = CustomerMessageKind.Reminder,
                Channel = BillingChannel.Email,
                Status = MessageDeliveryStatus.Sending,
                FailureCode = alreadyRetried ? "send_failed" : null,
                AttemptedAt = NineLocal.AddMinutes(-20),
                ClaimedUntil = NineLocal.AddMinutes(-15),
            };
            db.CustomerMessages.Add(message);
            db.ReminderSteps.Add(new ReminderStep { ChargeId = chargeId, Step = step, MessageId = message.Id, TenantId = Tenant });
            db.TenantRuns.Add(new TenantRun { TenantId = Tenant, RunDate = Today, ClaimedUntil = NineLocal.AddMinutes(-15) });
            await db.SaveChangesAsync(Ct);
            return message.Id;
        });

    /// <summary>
    /// Un mensaje <c>Sending</c> con su paso, como lo deja una réplica a mitad de envío. <paramref name="runClaimedUntil"/> siembra
    /// también la fila de <c>tenant_runs</c> de ese día, sin terminar; null no la siembra.
    /// </summary>
    private Task<Guid> SeedSendingMessageAsync(
        Guid customerId,
        Guid chargeId,
        string step,
        DateTimeOffset claimedUntil,
        DateTimeOffset? runClaimedUntil,
        DateOnly? runDate = null) =>
        WithDbAsync(async db =>
        {
            var message = new CustomerMessage
            {
                Id = Guid.CreateVersion7(),
                TenantId = Tenant,
                CustomerId = customerId,
                RunDate = runDate ?? Today,
                Kind = CustomerMessageKind.Reminder,
                Channel = BillingChannel.Email,
                Status = MessageDeliveryStatus.Sending,
                AttemptedAt = claimedUntil - CustomerMessageStore.Lease,
                ClaimedUntil = claimedUntil,
            };
            db.CustomerMessages.Add(message);
            db.ReminderSteps.Add(new ReminderStep { ChargeId = chargeId, Step = step, MessageId = message.Id, TenantId = Tenant });
            if (runClaimedUntil is { } runLease)
            {
                db.TenantRuns.Add(new TenantRun { TenantId = Tenant, RunDate = runDate ?? Today, ClaimedUntil = runLease });
            }

            await db.SaveChangesAsync(Ct);
            return message.Id;
        });

    /// <summary>
    /// Decorador de <see cref="IChargeRepository"/>: la primera vez que la generación agrega cobros con <see cref="ChargeClash"/>
    /// armado, escribe antes —en otra conexión, como otra réplica— el primero de esos períodos y avanza el servicio hasta él, sin
    /// tocar su versión. El SaveChanges de esta réplica choca entonces con IX_charges_service_period, no con el token.
    /// </summary>
    private sealed class InterleavingChargeRepository(IChargeRepository inner, ChargeClash clash) : IChargeRepository
    {
        public void AddRange(IEnumerable<Charge> charges)
        {
            var list = charges.ToList();
            clash.BeforeAdd(list);
            inner.AddRange(list);
        }

        public Task RemoveByServiceAsync(ServiceContractId serviceId, CancellationToken cancellationToken) =>
            inner.RemoveByServiceAsync(serviceId, cancellationToken);

        public Task<Charge?> FindAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken) =>
            inner.FindAsync(tenantId, chargeId, cancellationToken);

        public async Task<IReadOnlyList<Charge>> ListPendingByServiceAsync(ServiceContractId serviceId, CancellationToken cancellationToken)
        {
            var pending = await inner.ListPendingByServiceAsync(serviceId, cancellationToken);
            await clash.AfterListPendingByServiceAsync();
            return pending;
        }

        public Task<IReadOnlyList<Charge>> ListPendingByServicesAsync(
            IReadOnlyCollection<ServiceContractId> serviceIds, CancellationToken cancellationToken) =>
            inner.ListPendingByServicesAsync(serviceIds, cancellationToken);

        public Task<IReadOnlyList<Charge>> ListPendingByTenantAsync(Guid tenantId, CancellationToken cancellationToken) =>
            inner.ListPendingByTenantAsync(tenantId, cancellationToken);

        public Task<(IReadOnlyList<Charge> Items, int Total)> ListAsync(ChargeQuery query, CancellationToken cancellationToken) =>
            inner.ListAsync(query, cancellationToken);

        public Task<IReadOnlyList<Charge>> ListByServiceAsync(ServiceContractId serviceId, CancellationToken cancellationToken) =>
            inner.ListByServiceAsync(serviceId, cancellationToken);

        public Task<ChargeSummaryDto> SummaryAsync(Guid tenantId, DateOnly today, CancellationToken cancellationToken) =>
            inner.SummaryAsync(tenantId, today, cancellationToken);

        public Task<IReadOnlyDictionary<Guid, ReminderDto>> ListLastRemindersAsync(
            IReadOnlyCollection<Guid> chargeIds, CancellationToken cancellationToken) =>
            inner.ListLastRemindersAsync(chargeIds, cancellationToken);
    }

    /// <summary>La escritura de «la otra réplica». Sincrónica porque <c>AddRange</c> lo es; corre una sola vez por <see cref="Arm"/>.</summary>
    private sealed class ChargeClash
    {
        private string? connectionString;
        private int addRangeCalls;
        private Func<Task>? afterListPendingByService;

        public int AddRangeCalls => addRangeCalls;

        public void Arm(string connection) => connectionString = connection;

        /// <summary>
        /// Corre <paramref name="action"/> una vez, cuando la cancelación ya cargó el servicio y leyó sus <c>Pending</c>: el hueco
        /// entre esa lectura y su SaveChanges en que la corrida puede confirmar un cobro que la cancelación no vio.
        /// </summary>
        public void ArmAfterListPendingByService(Func<Task> action) => afterListPendingByService = action;

        public Task AfterListPendingByServiceAsync() =>
            Interlocked.Exchange(ref afterListPendingByService, null) is { } action ? action() : Task.CompletedTask;

        public void BeforeAdd(List<Charge> charges)
        {
            Interlocked.Increment(ref addRangeCalls);
            if (Interlocked.Exchange(ref connectionString, null) is not { } connection || charges.Count == 0)
            {
                return;
            }

            var first = charges.MinBy(charge => charge.PeriodDate)!;
            using var npgsql = new NpgsqlConnection(connection);
            npgsql.Open();
            using var insert = new NpgsqlCommand(
                """
                INSERT INTO billing.charges
                    (id, tenant_id, service_id, customer_id, amount, currency, period_date, due_date, status, version, created_at)
                VALUES (@id, @tenant, @service, @customer, @amount, @currency, @period, @due, 'Pending', 1, now());
                UPDATE billing.services SET last_generated_due_date = @period WHERE id = @service;
                """,
                npgsql);
            insert.Parameters.AddWithValue("id", Guid.CreateVersion7());
            insert.Parameters.AddWithValue("tenant", first.TenantId);
            insert.Parameters.AddWithValue("service", first.ServiceId.Value);
            insert.Parameters.AddWithValue("customer", first.CustomerId);
            insert.Parameters.AddWithValue("amount", first.Amount);
            insert.Parameters.AddWithValue("currency", first.Currency);
            insert.Parameters.AddWithValue("period", first.PeriodDate);
            insert.Parameters.AddWithValue("due", first.DueDate);
            insert.ExecuteNonQuery();
        }
    }

    private sealed class MutableTenantClock(DateTimeOffset utcNow) : ITenantClock
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;

        public Task<TenantCalendar> GetAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(new TenantCalendar(UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Bogota")));
    }

    private sealed class RecordingCustomerEmail : IServiceContractsCustomerEmail
    {
        private readonly ConcurrentQueue<ServiceContractsCustomerMessage> sent = new();

        public string? ThrowFor { get; set; }

        /// <summary>Corre en cada envío aceptado: las pruebas lo usan para mover el reloj mientras la corrida está en curso.</summary>
        public Action? OnSend { get; set; }

        public ServiceContractsCustomerMessage[] Sent => sent.ToArray();

        public Task<ServiceContractsSendResult> SendAsync(ServiceContractsCustomerMessage message, CancellationToken cancellationToken)
        {
            if (message.ToAddress == ThrowFor)
            {
                throw new InvalidOperationException("The provider is down.");
            }

            OnSend?.Invoke();
            sent.Enqueue(message);
            return Task.FromResult<ServiceContractsSendResult>(new ServiceContractsSendResult.Sent());
        }
    }

    private sealed class RecordingStaffEmail : IServiceContractsStaffEmail
    {
        private readonly ConcurrentQueue<ServiceContractsDigestEmail> sent = new();

        public IReadOnlyList<ServiceContractsDigestEmail> Sent => sent.ToArray();

        public Task<ServiceContractsSendResult> SendDigestAsync(ServiceContractsDigestEmail digest, CancellationToken cancellationToken)
        {
            sent.Enqueue(digest);
            return Task.FromResult<ServiceContractsSendResult>(new ServiceContractsSendResult.Sent());
        }
    }

    private sealed class RecordingWhatsApp : IServiceContractsWhatsAppOutbound
    {
        private readonly ConcurrentQueue<(ServiceContractsCustomerMessage, Guid)> sent = new();
        private readonly ConcurrentQueue<ServiceContractsWhatsAppContext> contexts = new();

        public IReadOnlyList<(ServiceContractsCustomerMessage Message, Guid ConnectionId)> Sent => sent.ToArray();

        public IReadOnlyList<ServiceContractsWhatsAppContext> Contexts => contexts.ToArray();

        /// <summary>El resultado que devuelve el puerto; por defecto, enviado.</summary>
        public ServiceContractsSendResult Result { get; set; } = new ServiceContractsSendResult.Sent();

        public Task<ServiceContractsSendResult> SendAsync(
            ServiceContractsWhatsAppContext context, ServiceContractsCustomerMessage message, Guid connectionId, CancellationToken cancellationToken)
        {
            contexts.Enqueue(context);
            sent.Enqueue((message, connectionId));
            return Task.FromResult(Result);
        }

        public Task<IReadOnlyList<ServiceContractsConnectionDto>> ListConnectionsAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ServiceContractsConnectionDto>>([]);
    }
}
