using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Modules.Store.Application;
using Modules.Store.Domain;
using static Modules.Store.UnitTests.StoreTestData;

namespace Modules.Store.UnitTests;

/// <summary>El checkout crea el pedido (spec 2026-11-09 §4.3): todo lo que rechaza va antes de escribir, y Store sólo escribe después.</summary>
public sealed class SubmitOrderRequestHandlerTests
{
    private static readonly Guid ExistingCustomerId = Guid.Parse("c3333333-3333-3333-3333-333333333333");

    private static CheckoutRig StoreWithAdvisor(Guid advisor) => new(ConfiguredStore(Input(advisorMembershipId: advisor)));

    [Fact]
    public async Task ARejectedCurrencyWritesNothingAndCallsNoCaptcha()
    {
        var rig = new CheckoutRig();

        var error = await Assert.ThrowsAsync<StoreDomainException>(() => rig.SubmitAsync(CheckoutRig.Body(currency: "USD")));

        Assert.Equal(StoreErrorCodes.PublicCurrencyInvalid, error.Code);
        Assert.Equal(0, rig.Captcha.Calls);
        Assert.Empty(rig.Orders.Drafts);
        Assert.Empty(rig.Log.Entries);
    }

    // Una fusión entre la resolución del cliente y el guardado: el motor ya no lo acepta, y el comprador no eligió cliente. Se vuelve a
    // resolver y el pedido sale con el que quede.
    [Fact]
    public async Task ACustomerThatVanishesBeforeTheOrderIsResolvedAgainAndTheOrderGoesOut()
    {
        var survivor = Guid.Parse("c4444444-4444-4444-4444-444444444444");
        var rig = new CheckoutRig();
        rig.Customers.ByDocument = new StoreCustomerRef(ExistingCustomerId, true, false);
        rig.Orders.CreateFailures.Enqueue(CustomerGone());
        rig.Orders.BeforeCreateFailure = () => rig.Customers.ByDocument = new StoreCustomerRef(survivor, true, true);

        var (_, created) = await rig.SubmitAsync(CheckoutRig.Body());

        Assert.True(created);
        var draft = Assert.Single(rig.Orders.Drafts);
        Assert.Equal(survivor, draft.ClientId);
        Assert.True(draft.BillingVatSurplus);
        Assert.Single(rig.Consents.Added);
    }

    // Sin documento no hay a quién buscar: cada envío crea un incompleto nuevo, así que el reintento crea otro (no se sabe su id de antes).
    [Fact]
    public async Task ACustomerWithoutDocumentThatVanishesIsCreatedAgainAndTheOrderGoesOut()
    {
        var second = Guid.Parse("c5555555-5555-5555-5555-555555555555");
        var rig = StoreWithOptionalDocument();
        rig.Orders.CreateFailures.Enqueue(CustomerGone());
        rig.Orders.BeforeCreateFailure = () => rig.Customers.CreatedIncomplete = new StoreCustomerRef(second, false, false);

        var (_, created) = await rig.SubmitAsync(BodyWithDocument(null, null));

        Assert.True(created);
        Assert.Equal(2, rig.Customers.IncompleteCalls.Count);
        Assert.Equal(second, Assert.Single(rig.Orders.Drafts).ClientId);
        Assert.Empty(rig.Customers.CreateCalls);
        Assert.DoesNotContain("customers.find", rig.Log.Entries);
    }

    // Al volver a resolver, el documento del cliente que se fusionó ya no es del que queda sino que Customers lo da por no disponible: el
    // pedido sale con un incompleto sin documento, no se pierde.
    [Fact]
    public async Task ACustomerThatVanishesAndLeavesItsDocumentTakenGoesOutOnAnIncompleteOne()
    {
        var incomplete = Guid.Parse("c6666666-6666-6666-6666-666666666666");
        var rig = new CheckoutRig();
        rig.Customers.ByDocument = new StoreCustomerRef(ExistingCustomerId, true, true);
        rig.Orders.CreateFailures.Enqueue(CustomerGone());
        rig.Orders.BeforeCreateFailure = () =>
        {
            rig.Customers.ByDocument = null;
            rig.Customers.CreateOutcome = StoreCustomerCreationOutcome.DocumentOwnerUnavailable;
            rig.Customers.CreatedIncomplete = new StoreCustomerRef(incomplete, false, false);
        };

        var (_, created) = await rig.SubmitAsync(CheckoutRig.Body());

        Assert.True(created);
        var draft = Assert.Single(rig.Orders.Drafts);
        Assert.Equal(incomplete, draft.ClientId);
        Assert.False(draft.BillingVatSurplus);
        Assert.Equal(("Ana Pérez", "300 123 4567", "ana@test.co", "CO"), Assert.Single(rig.Customers.IncompleteCalls));
    }

    [Fact]
    public async Task ACustomerThatVanishesTwiceAnswersAsAnyOtherRejection()
    {
        var rig = new CheckoutRig();
        rig.Orders.CreateFailures.Enqueue(CustomerGone());
        var second = CustomerGone();
        rig.Orders.CreateFailures.Enqueue(second);

        var error = await Assert.ThrowsAsync<StoreDomainException>(() => rig.SubmitAsync(CheckoutRig.Body()));

        Assert.Same(second, error);
        Assert.Empty(rig.Orders.CreateFailures);
        Assert.Empty(rig.Consents.Added);
    }

    private static StoreDomainException CustomerGone() =>
        new(StoreErrorCodes.LineUnavailable, "A line of the order cannot be sold.") { CustomerUnavailable = true };

    [Fact]
    public async Task ARetryReturnsTheExistingOrderWithoutCaptchaCustomerOrWrites()
    {
        var rig = new CheckoutRig();
        var existingId = Guid.Parse("88888888-8888-8888-8888-888888888888");
        rig.Orders.Existing = new StoreOrderCreated(
            existingId, "PED-0042", 15_000m, "EUR", ExistingCustomerId, Member, true,
            new StoreOrderPayment(false, null, null, null, null));

        var (receipt, created) = await rig.SubmitAsync(
            CheckoutRig.Body(createAccount: new PublicBuyerSignupInput("una-clave-segura", true)));

        Assert.Equal(
            new PublicOrderRequestReceiptDto(existingId, "PED-0042", 15_000m, "EUR", "CashOnDelivery", null), receipt);
        Assert.False(created);
        Assert.Equal(0, rig.Captcha.Calls);
        Assert.Empty(rig.Customers.CreateCalls);
        Assert.Empty(rig.Consents.Added);
        Assert.Empty(rig.Outbox.Messages);
        Assert.Equal(["orders.find"], rig.Log.Entries);
    }

    [Fact]
    public async Task TheDailyCapIsCheckedOnStoreOrders()
    {
        var rig = new CheckoutRig();
        rig.Orders.Count = 500;

        var error = await Assert.ThrowsAsync<RequestRateLimitedException>(() => rig.SubmitAsync(CheckoutRig.Body()));

        Assert.Equal(StoreErrorCodes.DailyCap, error.Code);
        Assert.Empty(rig.Customers.CreateCalls);
        Assert.Equal(["orders.find", "captcha", "orders.count"], rig.Log.Entries);
    }

    [Fact]
    public async Task AnUnavailableLineIs422BeforeTouchingTheCustomer()
    {
        var rig = new CheckoutRig();
        rig.Catalog.Sellable.Clear();

        var error = await Assert.ThrowsAsync<StoreDomainException>(() => rig.SubmitAsync(CheckoutRig.Body()));

        Assert.Equal(StoreErrorCodes.LineUnavailable, error.Code);
        Assert.Empty(rig.Customers.CreateCalls);
        Assert.Empty(rig.Customers.IncompleteCalls);
        Assert.Equal(1, rig.Captcha.Calls);
        Assert.DoesNotContain("customers.find", rig.Log.Entries);
    }

    [Fact]
    public async Task AConfiguredActiveAdvisorIsUsed()
    {
        var rig = StoreWithAdvisor(Member);
        rig.Members.Active.Add(Member);

        await rig.SubmitAsync(CheckoutRig.Body());

        Assert.Equal(Member, Assert.Single(rig.Orders.Drafts).AdvisorMembershipId);
        Assert.Empty(rig.Logger.At(LogLevel.Warning));
    }

    [Fact]
    public async Task AConfiguredAdvisorThatIsNoLongerActiveFallsBackToTheOwnerWithAWarning()
    {
        var rig = StoreWithAdvisor(Member);
        rig.Members.Owner = OtherMember;

        await rig.SubmitAsync(CheckoutRig.Body());

        Assert.Equal(OtherMember, Assert.Single(rig.Orders.Drafts).AdvisorMembershipId);
        var warning = Assert.Single(rig.Logger.At(LogLevel.Warning));
        Assert.Contains(Member.ToString(), warning, StringComparison.Ordinal);
        Assert.DoesNotContain("ana@test.co", warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutAConfiguredAdvisorTheOwnerIsUsed()
    {
        var rig = new CheckoutRig();
        rig.Members.Owner = OtherMember;

        await rig.SubmitAsync(CheckoutRig.Body());

        Assert.Equal(OtherMember, Assert.Single(rig.Orders.Drafts).AdvisorMembershipId);
        Assert.Empty(rig.Logger.At(LogLevel.Warning));
    }

    [Fact]
    public async Task AnExistingCompleteCustomerIsUsedUntouched()
    {
        var rig = new CheckoutRig();
        rig.Customers.ByDocument = new StoreCustomerRef(ExistingCustomerId, true, VatSurplus: true);

        await rig.SubmitAsync(CheckoutRig.Body());

        var draft = Assert.Single(rig.Orders.Drafts);
        Assert.Equal(ExistingCustomerId, draft.ClientId);
        Assert.True(draft.BillingVatSurplus);
        Assert.Empty(rig.Customers.CreateCalls);
        Assert.Empty(rig.Customers.CompleteCalls);
        Assert.Empty(rig.Customers.IncompleteCalls);
    }

    [Fact]
    public async Task AnExistingIncompleteCustomerIsCompleted()
    {
        var rig = new CheckoutRig();
        rig.Customers.ByDocument = new StoreCustomerRef(ExistingCustomerId, false, false);

        await rig.SubmitAsync(CheckoutRig.Body());

        var call = Assert.Single(rig.Customers.CompleteCalls);
        Assert.Null(call.ActorUserId);
        Assert.Equal(ExistingCustomerId, call.CustomerId);
        Assert.Equal("CC", call.Billing.IdentificationType);
        Assert.Equal("123456", call.Billing.IdentificationNumber);
        Assert.Equal("Ana Pérez", call.Billing.Name);
        Assert.Equal(CheckoutRig.CityId, call.Billing.CityId);
        Assert.Null(call.Billing.CityName);
        Assert.Empty(rig.Customers.CreateCalls);
        Assert.Equal(ExistingCustomerId, Assert.Single(rig.Orders.Drafts).ClientId);
    }

    [Fact]
    public async Task AMissingCustomerIsCreatedComplete()
    {
        var rig = new CheckoutRig();

        await rig.SubmitAsync(CheckoutRig.Body());

        var call = Assert.Single(rig.Customers.CreateCalls);
        Assert.Null(call.ActorUserId);
        Assert.Null(call.Data.ClassificationId);
        Assert.Equal("123456", call.Data.IdentificationNumber);
        Assert.Empty(rig.Customers.CompleteCalls);
        Assert.Equal(FakeCustomers.CreatedId, Assert.Single(rig.Orders.Drafts).ClientId);
    }

    [Fact]
    public async Task WhenCustomersRejectsTheCompleteProfileAnIncompleteIsCreatedAndTheOrderFollows()
    {
        var rig = new CheckoutRig();
        rig.Customers.CreateOutcome = StoreCustomerCreationOutcome.NotCompletable;

        await rig.SubmitAsync(CheckoutRig.Body());

        Assert.Equal(("Ana Pérez", "300 123 4567", "ana@test.co", "CO"), Assert.Single(rig.Customers.IncompleteCalls));
        Assert.Equal(FakeCustomers.IncompleteId, Assert.Single(rig.Orders.Drafts).ClientId);
        Assert.Contains(rig.Logger.At(LogLevel.Information), message => message.Contains("NotCompletable", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ADocumentOfAnInactiveCustomerCreatesANewIncompleteWithoutDocument()
    {
        var rig = new CheckoutRig();
        rig.Customers.CreateOutcome = StoreCustomerCreationOutcome.DocumentOwnerUnavailable;

        await rig.SubmitAsync(CheckoutRig.Body());

        Assert.Equal(("Ana Pérez", "300 123 4567", "ana@test.co", "CO"), Assert.Single(rig.Customers.IncompleteCalls));
        Assert.Single(rig.Orders.Drafts);
        Assert.Empty(rig.Customers.CompleteCalls);
        var logged = Assert.Single(rig.Logger.At(LogLevel.Information), message => message.Contains("DocumentOwnerUnavailable", StringComparison.Ordinal));
        Assert.DoesNotContain("123456", logged, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARaceOnTheDocumentUsesTheWinnerAndCompletesIt()
    {
        var rig = new CheckoutRig();
        rig.Customers.CreateOutcome = StoreCustomerCreationOutcome.ExistingByDocument;
        rig.Customers.CreatedCustomer = new StoreCustomerRef(ExistingCustomerId, false, false);

        await rig.SubmitAsync(CheckoutRig.Body());

        Assert.Equal(ExistingCustomerId, Assert.Single(rig.Customers.CompleteCalls).CustomerId);
        Assert.Empty(rig.Customers.IncompleteCalls);
        Assert.Equal(ExistingCustomerId, Assert.Single(rig.Orders.Drafts).ClientId);
    }

    [Fact]
    public async Task BillingAndADifferentShippingMakeTwoAddresses()
    {
        var rig = new CheckoutRig();

        await rig.SubmitAsync(CheckoutRig.Body(shipping: CheckoutRig.Shipping()));

        var addresses = Assert.Single(rig.Customers.AddressCalls);
        Assert.Equal(2, addresses.Count);
        Assert.Equal("+573001234567", addresses[0].Phone);
        Assert.Equal("Luis Gómez", addresses[1].Name);
        Assert.Equal("+573007654321", addresses[1].Phone);
    }

    [Fact]
    public async Task WithoutShippingThereIsOneAddress()
    {
        var rig = new CheckoutRig();

        await rig.SubmitAsync(CheckoutRig.Body());

        Assert.Single(Assert.Single(rig.Customers.AddressCalls));
    }

    [Fact]
    public async Task SkippedAddressesDoNotStopTheOrder()
    {
        var rig = new CheckoutRig();
        rig.Customers.AddressOutcomes.Add(StoreAddressOutcome.Skipped);

        await rig.SubmitAsync(CheckoutRig.Body());

        Assert.Single(rig.Orders.Drafts);
        var logged = Assert.Single(rig.Logger.At(LogLevel.Information));
        Assert.DoesNotContain("Calle 1", logged, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheOrderDraftCarriesTheKeyAndTheParties()
    {
        var rig = new CheckoutRig();
        var body = CheckoutRig.Body();

        await rig.SubmitAsync(body);

        var draft = Assert.Single(rig.Orders.Drafts);
        Assert.Equal(TenantId, draft.TenantId);
        Assert.Equal(body.ClientRequestId, draft.ClientRequestId);
        Assert.True(draft.IsRetail);
        Assert.Equal("COP", draft.BillingAccount.Currency);
        Assert.Equal("123456", draft.Billing.IdentificationNumber);
        Assert.Equal("CC", draft.Billing.IdentificationType);
        Assert.Equal("300 123 4567", draft.Billing.Phone);
        Assert.Equal(CheckoutRig.DepartmentId, draft.Billing.DepartmentId);
        Assert.Null(draft.Billing.CityName);
        Assert.Null(draft.Shipping.IdentificationNumber);
        Assert.Null(draft.Shipping.IdentificationType);
        Assert.Equal("ana@test.co", draft.Shipping.Email);
        Assert.Equal(body.Note, draft.Notes);
        Assert.Equal(new StoreOrderLineInput(CheckoutRig.VariantId, 2m), Assert.Single(draft.Lines));
    }

    [Fact]
    public async Task AfterTheOrderStoreRecordsConsentAuditAndSignupInOneSave()
    {
        var rig = new CheckoutRig();

        await rig.SubmitAsync(CheckoutRig.Body(createAccount: new PublicBuyerSignupInput("una-clave-segura", true)));

        var consent = Assert.Single(rig.Consents.Added);
        Assert.Equal(FakeOrders.OrderId, consent.OrderId);
        Assert.Equal(TenantId, consent.TenantId);
        Assert.Equal(CheckoutRig.VisitorIp, consent.Consent.Ip);
        Assert.Equal(Now, consent.Consent.At);
        Assert.Equal(rig.Store.DataPolicyUrl, consent.Consent.PolicyUrl);
        Assert.Equal(rig.Store.DataPolicySetAt, consent.Consent.PolicySetAt);
        Assert.Equal(("store.order.created", "order", FakeOrders.OrderId.ToString()), Assert.Single(rig.Audit.Anonymous));
        var (eventName, payload) = Assert.Single(rig.Outbox.Messages);
        Assert.Equal(StoreIntegrationEvents.BuyerSignupRequested, eventName);
        var signup = Assert.IsType<StoreBuyerSignupRequestedPayload>(payload);
        Assert.Equal(FakeOrders.OrderId, signup.OrderId);
        Assert.Equal("hash", signup.PasswordHash);
        Assert.Equal(1, rig.UnitOfWork.Saves);
        Assert.Equal(
            [
                "orders.find", "captcha", "orders.count", "orders.quote", "customers.find", "customers.create", "customers.addresses",
                "buyers.find-verified", "orders.create", "consents.add", "audit.anonymous", "outbox.add", "uow.save",
            ],
            rig.Log.Entries);
    }

    [Fact]
    public async Task ALostKeyRaceReturnsTheWinnerAndWritesNothingInStore()
    {
        var rig = new CheckoutRig();
        rig.Orders.AlreadyExisted = true;

        var (receipt, created) = await rig.SubmitAsync(
            CheckoutRig.Body(createAccount: new PublicBuyerSignupInput("una-clave-segura", true)));

        Assert.Equal(new PublicOrderRequestReceiptDto(FakeOrders.OrderId, "PED-0001", 21_000m, "COP", "CashOnDelivery", null), receipt);
        Assert.False(created);
        Assert.Empty(rig.Consents.Added);
        Assert.Empty(rig.Audit.Anonymous);
        Assert.Empty(rig.Outbox.Messages);
        Assert.Equal(0, rig.UnitOfWork.Saves);
    }

    [Fact]
    public async Task TheReceiptIsTheOrder()
    {
        var rig = new CheckoutRig();

        var (receipt, created) = await rig.SubmitAsync(CheckoutRig.Body());

        Assert.Equal(new PublicOrderRequestReceiptDto(FakeOrders.OrderId, "PED-0001", 21_000m, "COP", "CashOnDelivery", null), receipt);
        Assert.True(created);
    }

    // ---- La cuenta del comprador en el pedido (pedidos del comprador §4.2(1)) -------------------------------------------------

    [Fact]
    public async Task AValidSessionStampsTheBuyerAccountEvenWithoutUpdateProfile()
    {
        var rig = new CheckoutRig();
        var account = Guid.Parse("a0000000-0000-0000-0000-00000000000a");
        rig.Buyers.ResolvedAccountId = account;

        var (receipt, created) = await rig.SubmitAsync(CheckoutRig.Body(), session: "token-de-sesion");

        Assert.True(created);
        Assert.Equal(account, Assert.Single(rig.Orders.Drafts).BuyerAccountId);
        Assert.Equal((CheckoutRig.Host, "token-de-sesion"), Assert.Single(rig.Buyers.ResolveCalls));
        Assert.True(
            rig.Log.Entries.IndexOf("buyers.resolve") < rig.Log.Entries.IndexOf("orders.create"),
            "The session is resolved before the order is created.");
        Assert.False(receipt.BuyerSessionRejected);
    }

    [Fact]
    public async Task ASessionThatDoesNotResolveLeavesAGuestOrder()
    {
        var rig = new CheckoutRig();

        var (_, created) = await rig.SubmitAsync(CheckoutRig.Body(), session: "token-vencido");

        Assert.True(created);
        Assert.Null(Assert.Single(rig.Orders.Drafts).BuyerAccountId);
        Assert.Single(rig.Buyers.ResolveCalls);
    }

    [Fact]
    public async Task WithoutASessionTheBuyerAccountsAreNotAsked()
    {
        var rig = new CheckoutRig();
        rig.Buyers.ResolvedAccountId = Guid.CreateVersion7();

        await rig.SubmitAsync(CheckoutRig.Body());

        Assert.Null(Assert.Single(rig.Orders.Drafts).BuyerAccountId);
        Assert.Empty(rig.Buyers.ResolveCalls);
    }

    [Fact]
    public async Task AFailingAccountLookupLogsAWarningAndTheOrderIsStillCreated()
    {
        var rig = new CheckoutRig();
        rig.Buyers.ResolveThrows = new InvalidOperationException("buyers down: token-de-sesion");

        var (_, created) = await rig.SubmitAsync(CheckoutRig.Body(), session: "token-de-sesion");

        Assert.True(created);
        Assert.Null(Assert.Single(rig.Orders.Drafts).BuyerAccountId);
        var warning = Assert.Single(rig.Logger.At(LogLevel.Warning));
        Assert.Contains(nameof(InvalidOperationException), warning, StringComparison.Ordinal);
        Assert.DoesNotContain("token-de-sesion", warning, StringComparison.Ordinal);
    }

    // ---- La cuenta verificada del correo de facturación (spec 2026-11-15 §3.1) ----------------------------------------------

    [Fact]
    public async Task WithoutASessionTheVerifiedAccountOfTheBillingEmailIsStamped()
    {
        var rig = new CheckoutRig();
        var account = Guid.Parse("b0000000-0000-0000-0000-00000000000b");
        rig.Buyers.VerifiedAccountId = account;

        await rig.SubmitAsync(CheckoutRig.Body());

        Assert.Equal(account, Assert.Single(rig.Orders.Drafts).BuyerAccountId);
        Assert.Equal("ana@test.co", Assert.Single(rig.Buyers.FindVerifiedCalls));
        Assert.True(
            rig.Log.Entries.IndexOf("buyers.find-verified") < rig.Log.Entries.IndexOf("orders.create"),
            "The billing email is looked up before the order is created.");
    }

    [Fact]
    public async Task ASessionAccountWinsOverTheBillingEmail()
    {
        var rig = new CheckoutRig();
        var sessionAccount = Guid.Parse("a0000000-0000-0000-0000-00000000000a");
        rig.Buyers.ResolvedAccountId = sessionAccount;
        rig.Buyers.VerifiedAccountId = Guid.CreateVersion7();

        await rig.SubmitAsync(CheckoutRig.Body(), session: "token-de-sesion");

        Assert.Equal(sessionAccount, Assert.Single(rig.Orders.Drafts).BuyerAccountId);
        Assert.Empty(rig.Buyers.FindVerifiedCalls);
    }

    [Fact]
    public async Task ASessionThatDoesNotResolveFallsBackToTheBillingEmail()
    {
        var rig = new CheckoutRig();
        var account = Guid.CreateVersion7();
        rig.Buyers.VerifiedAccountId = account;

        await rig.SubmitAsync(CheckoutRig.Body(), session: "token-vencido");

        Assert.Equal(account, Assert.Single(rig.Orders.Drafts).BuyerAccountId);
    }

    [Fact]
    public async Task AFailingEmailLookupLogsAWarningWithoutTheEmailAndTheOrderIsStillCreated()
    {
        var rig = new CheckoutRig();
        rig.Buyers.FindVerifiedThrows = new InvalidOperationException("buyers down: ana@test.co");

        var (_, created) = await rig.SubmitAsync(CheckoutRig.Body());

        Assert.True(created);
        Assert.Null(Assert.Single(rig.Orders.Drafts).BuyerAccountId);
        var warning = Assert.Single(rig.Logger.At(LogLevel.Warning));
        Assert.Contains(nameof(InvalidOperationException), warning, StringComparison.Ordinal);
        Assert.DoesNotContain("ana@test.co", warning, StringComparison.Ordinal);
    }

    // ---- El correo opcional (spec 2026-12-14) -------------------------------------------------------------------------------

    private static CheckoutRig StoreWithOptionalEmail() =>
        new(ConfiguredStore(Input() with { CheckoutFields = new StoreCheckoutFields(EmailRequired: false) }));

    private static PublicOrderRequestBody BodyWithEmail(string? email) =>
        CheckoutRig.Body() with { Billing = CheckoutRig.Billing() with { Email = email } };

    [Fact]
    public async Task WithTheEmailOptionalAnOrderWithoutEmailIsCreatedWithoutEmail()
    {
        var rig = StoreWithOptionalEmail();

        var (_, created) = await rig.SubmitAsync(BodyWithEmail(null));

        Assert.True(created);
        var draft = Assert.Single(rig.Orders.Drafts);
        Assert.Null(draft.Billing.Email);
        Assert.Null(draft.Shipping.Email);
        Assert.Null(Assert.Single(rig.Customers.CreateCalls).Data.Email);
    }

    [Fact]
    public async Task WithTheEmailRequiredAnOrderWithoutEmailIs422AndCallsNoCaptcha()
    {
        var rig = new CheckoutRig();

        var error = await Assert.ThrowsAsync<ValidationException>(() => rig.SubmitAsync(BodyWithEmail(null)));

        Assert.Equal("Billing.Email", Assert.Single(error.Errors).PropertyName);
        Assert.Equal(0, rig.Captcha.Calls);
        Assert.Empty(rig.Log.Entries);
    }

    [Fact]
    public async Task WithoutAnEmailTheVerifiedAccountIsNotAsked()
    {
        var rig = StoreWithOptionalEmail();
        rig.Buyers.VerifiedAccountId = Guid.CreateVersion7();

        await rig.SubmitAsync(BodyWithEmail(null));

        Assert.Null(Assert.Single(rig.Orders.Drafts).BuyerAccountId);
        Assert.Empty(rig.Buyers.FindVerifiedCalls);
    }

    [Fact]
    public async Task WithTheEmailOptionalAMalformedEmailIs422()
    {
        var rig = StoreWithOptionalEmail();

        var error = await Assert.ThrowsAsync<ValidationException>(() => rig.SubmitAsync(BodyWithEmail("x@")));

        Assert.Equal("Billing.Email", Assert.Single(error.Errors).PropertyName);
        Assert.Empty(rig.Orders.Drafts);
    }

    // ---- El documento opcional (spec 2026-12-14) ----------------------------------------------------------------------------

    private static CheckoutRig StoreWithOptionalDocument() =>
        new(ConfiguredStore(Input() with { CheckoutFields = new StoreCheckoutFields(true, DocumentRequired: false) }));

    private static PublicOrderRequestBody BodyWithDocument(string? type, string? number, string? email = "ana@test.co") =>
        CheckoutRig.Body() with
        {
            Billing = CheckoutRig.Billing() with { IdentificationType = type, IdentificationNumber = number, Email = email },
        };

    [Fact]
    public async Task WithTheDocumentOptionalAnOrderWithoutDocumentCreatesAnIncompleteCustomerWithoutLookingItUp()
    {
        var rig = StoreWithOptionalDocument();

        var (_, created) = await rig.SubmitAsync(BodyWithDocument(null, null));

        Assert.True(created);
        Assert.Equal(("Ana Pérez", "300 123 4567", "ana@test.co", "CO"), Assert.Single(rig.Customers.IncompleteCalls));
        Assert.Empty(rig.Customers.CreateCalls);
        Assert.Empty(rig.Customers.CompleteCalls);
        Assert.DoesNotContain("customers.find", rig.Log.Entries);
        var draft = Assert.Single(rig.Orders.Drafts);
        Assert.Equal(FakeCustomers.IncompleteId, draft.ClientId);
        Assert.Null(draft.Billing.IdentificationType);
        Assert.Null(draft.Billing.IdentificationNumber);
        var logged = Assert.Single(
            rig.Logger.At(LogLevel.Information), message => message.Contains("no document", StringComparison.Ordinal));
        Assert.DoesNotContain("Ana", logged, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithEmailAndDocumentOptionalAnOrderWithNeitherCreatesAnIncompleteCustomerWithoutEmail()
    {
        var rig = new CheckoutRig(
            ConfiguredStore(Input() with { CheckoutFields = new StoreCheckoutFields(false, DocumentRequired: false) }));

        await rig.SubmitAsync(BodyWithDocument(null, null, email: null));

        Assert.Null(Assert.Single(rig.Customers.IncompleteCalls).Email);
    }

    [Fact]
    public async Task WithTheDocumentRequiredAnOrderWithoutDocumentIs422AndCallsNoCaptcha()
    {
        var rig = new CheckoutRig();

        var error = await Assert.ThrowsAsync<ValidationException>(() => rig.SubmitAsync(BodyWithDocument(null, null)));

        Assert.Equal(
            ["Billing.IdentificationNumber", "Billing.IdentificationType"],
            error.Errors.Select(failure => failure.PropertyName).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(0, rig.Captcha.Calls);
        Assert.Empty(rig.Orders.Drafts);
    }

    [Fact]
    public async Task WithTheDocumentOptionalATypeWithoutNumberIs422OnTheNumber()
    {
        var rig = StoreWithOptionalDocument();

        var error = await Assert.ThrowsAsync<ValidationException>(() => rig.SubmitAsync(BodyWithDocument("CC", null)));

        Assert.Equal("Billing.IdentificationNumber", Assert.Single(error.Errors).PropertyName);
        Assert.Empty(rig.Orders.Drafts);
    }

    private static CheckoutRig StoreWithBothPaymentMethods() =>
        new(ConfiguredStore(Input() with { PaymentMethods = new StorePaymentMethods(true, true) }));

    // La tienda por omisión sólo prende la contra entrega; "0" y "1" son los valores numéricos del enum, que no son nombres.
    [Theory]
    [InlineData(null)]
    [InlineData("Cash")]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("Transfer")]
    public async Task AnAbsentOrUnknownOrDisabledPaymentMethodIs422AndWritesNothing(string? paymentMethod)
    {
        var rig = new CheckoutRig();

        var error = await Assert.ThrowsAsync<StoreDomainException>(
            () => rig.SubmitAsync(CheckoutRig.Body(paymentMethod: paymentMethod)));

        Assert.Equal(StoreErrorCodes.PaymentMethodUnavailable, error.Code);
        Assert.Equal(["paymentMethod"], error.FieldErrors.Keys);
        Assert.Empty(rig.Orders.Drafts);
        Assert.Empty(rig.Log.Entries);
    }

    // Con los dos prendidos: Enum.TryParse leería estos valores como Transfer, y ninguno es un nombre de método.
    [Theory]
    [InlineData("+1")]
    [InlineData("CashOnDelivery,Transfer")]
    public async Task AValueThatIsNotAMethodNameIs422EvenWithBothMethodsOn(string paymentMethod)
    {
        var rig = StoreWithBothPaymentMethods();

        var error = await Assert.ThrowsAsync<StoreDomainException>(
            () => rig.SubmitAsync(CheckoutRig.Body(paymentMethod: paymentMethod)));

        Assert.Equal(StoreErrorCodes.PaymentMethodUnavailable, error.Code);
        Assert.Empty(rig.Orders.Drafts);
    }

    [Fact]
    public async Task TransferGoesToTheOrderAsPrepaidTransferencia()
    {
        var rig = StoreWithBothPaymentMethods();

        await rig.SubmitAsync(CheckoutRig.Body(paymentMethod: "Transfer"));
        await rig.SubmitAsync(CheckoutRig.Body(paymentMethod: "CashOnDelivery"));

        Assert.Equal(
            [(false, "Transferencia"), (true, null)],
            rig.Orders.Drafts.Select(draft => (draft.CashOnDelivery, draft.PaymentMethod)));
    }

    [Fact]
    public async Task ATransferReceiptCarriesTheOrderAccountHolderAndTotal()
    {
        var rig = StoreWithBothPaymentMethods();

        var (receipt, _) = await rig.SubmitAsync(CheckoutRig.Body(paymentMethod: "Transfer"));

        Assert.Equal("Transfer", receipt.PaymentMethod);
        Assert.Equal(
            new PublicTransferDto("Bancolombia", "123-456", "Origen Botánico SAS", 21_000m, "COP"), receipt.Transfer);
    }

    [Fact]
    public async Task ACashOnDeliveryReceiptHasNoTransfer()
    {
        var rig = StoreWithBothPaymentMethods();

        var (receipt, _) = await rig.SubmitAsync(CheckoutRig.Body(paymentMethod: "CashOnDelivery"));

        Assert.Equal("CashOnDelivery", receipt.PaymentMethod);
        Assert.Null(receipt.Transfer);
    }

    // La tienda ya cobra en otra cuenta (la de ConfiguredStore): el reenvío responde con la del pedido, y con su método aunque el
    // cuerpo repetido nombre otro.
    [Fact]
    public async Task ARetryReturnsTheSameReceiptFromTheOrderEvenIfTheStoreAccountChanged()
    {
        var rig = StoreWithBothPaymentMethods();
        var existingId = Guid.Parse("88888888-8888-8888-8888-888888888888");
        rig.Orders.Existing = new StoreOrderCreated(
            existingId, "PED-0042", 15_000m, "COP", ExistingCustomerId, Member, true,
            new StoreOrderPayment(false, "Transferencia", Guid.CreateVersion7(), "Banco de Bogotá", "999-000"));

        var (receipt, _) = await rig.SubmitAsync(CheckoutRig.Body(paymentMethod: "CashOnDelivery"));

        Assert.Equal("Transfer", receipt.PaymentMethod);
        Assert.Equal(
            new PublicTransferDto("Banco de Bogotá", "999-000", "Origen Botánico SAS", 15_000m, "COP"), receipt.Transfer);
    }

    private static CheckoutRig StoreWithShippingPrice(decimal price) =>
        new(ConfiguredStore(Input(currencies: [Cop with { ShippingPrice = price }])));

    // Precio fijo del envío (spec 2026-12-13): el pedido lleva el precio de su moneda con la tasa de IVA del flete del tenant.
    [Fact]
    public async Task AHomeDeliveryOrderCarriesTheShippingPriceAndTheTenantRate()
    {
        var rig = StoreWithShippingPrice(12_000m);

        await rig.SubmitAsync(CheckoutRig.Body());

        Assert.Equal(new StoreOrderFreight(12_000m, 19), Assert.Single(rig.Orders.Drafts).Freight);
    }

    [Fact]
    public async Task AZeroShippingPriceGoesFreeWithoutAskingTheRate()
    {
        var rig = StoreWithShippingPrice(0m);
        rig.FreightTaxRate.Percentage = null;

        await rig.SubmitAsync(CheckoutRig.Body());

        Assert.Equal(new StoreOrderFreight(0m, 0), Assert.Single(rig.Orders.Drafts).Freight);
    }

    [Fact]
    public async Task WithoutAnActiveRateAPricedShippingIs422AndWritesNothing()
    {
        var rig = StoreWithShippingPrice(12_000m);
        rig.FreightTaxRate.Percentage = null;

        var error = await Assert.ThrowsAsync<StoreDomainException>(() => rig.SubmitAsync(CheckoutRig.Body()));

        Assert.Equal(StoreErrorCodes.ShippingUnavailable, error.Code);
        Assert.Empty(error.FieldErrors);
        Assert.Empty(rig.Orders.Drafts);
        Assert.Empty(rig.Customers.CreateCalls);
        Assert.Empty(rig.Customers.IncompleteCalls);
        Assert.Empty(rig.Consents.Added);
    }

    [Fact]
    public async Task ARetryReturnsTheExistingOrderEvenIfTheRateIsGone()
    {
        var rig = StoreWithShippingPrice(12_000m);
        rig.FreightTaxRate.Percentage = null;
        var existingId = Guid.Parse("88888888-8888-8888-8888-888888888888");
        rig.Orders.Existing = new StoreOrderCreated(
            existingId, "PED-0042", 62_000m, "COP", ExistingCustomerId, Member, true,
            new StoreOrderPayment(true, null, null, null, null));

        var (receipt, created) = await rig.SubmitAsync(CheckoutRig.Body());

        Assert.Equal((existingId, 62_000m, false), (receipt.Id, receipt.Total, created));
    }

    // ---- Recoger en tienda (spec 2026-12-13) ----------------------------------------------------------------------------------

    private static readonly Guid ActivePointId = Guid.Parse("a1000000-0000-0000-0000-000000000001");

    private static readonly Guid InactivePointId = Guid.Parse("a2000000-0000-0000-0000-000000000002");

    private static readonly StoreOrderPickupPoint PickupCopy =
        new("Bodega Centro", "Calle 10 # 5-20", "Medellín", "Lunes a viernes 8:00 a 17:00");

    private static StorePickupPoint Point(Guid id, bool isActive) =>
        StorePickupPoint.Create(id, PickupCopy.Name, PickupCopy.Address, Colombia(), PickupCopy.Schedule, isActive);

    /// <summary>La tienda con los dos métodos de envío, los tres de pago y un punto activo y otro inactivo.</summary>
    private static CheckoutRig PickupStore(
        bool homeDelivery = true, bool storePickup = true, decimal shippingPrice = 0m) =>
        new(ConfiguredStore(Input(currencies: [Cop with { ShippingPrice = shippingPrice }]) with
        {
            DeliveryMethods = new StoreDeliveryMethods(homeDelivery, storePickup),
            PaymentMethods = new StorePaymentMethods(true, true, true),
            PickupPoints = [Point(ActivePointId, isActive: true), Point(InactivePointId, isActive: false)],
        }));

    private static PublicOrderRequestBody PickupBody(Guid? pickupPointId = null, string paymentMethod = "PayInStore") =>
        CheckoutRig.Body(
            paymentMethod: paymentMethod, deliveryMethod: "StorePickup", pickupPointId: pickupPointId ?? ActivePointId);

    [Theory]
    [InlineData("Teleport", true, true)]
    [InlineData("StorePickup", true, false)]
    [InlineData("HomeDelivery", false, true)]
    public async Task AnUnknownOrDisabledDeliveryMethodIs422AndWritesNothing(
        string deliveryMethod, bool homeDelivery, bool storePickup)
    {
        var rig = PickupStore(homeDelivery, storePickup);

        var error = await Assert.ThrowsAsync<StoreDomainException>(() => rig.SubmitAsync(CheckoutRig.Body(
            paymentMethod: "Transfer", deliveryMethod: deliveryMethod, pickupPointId: ActivePointId)));

        Assert.Equal(StoreErrorCodes.DeliveryMethodUnavailable, error.Code);
        Assert.Equal(["deliveryMethod"], error.FieldErrors.Keys);
        Assert.Empty(rig.Orders.Drafts);
        Assert.Empty(rig.Log.Entries);
    }

    [Theory]
    [InlineData("StorePickup", "CashOnDelivery")]
    [InlineData("HomeDelivery", "PayInStore")]
    public async Task APaymentThatDoesNotFitTheDeliveryIs422PaymentMethodNotAllowed(string deliveryMethod, string paymentMethod)
    {
        var rig = PickupStore();

        var error = await Assert.ThrowsAsync<StoreDomainException>(() => rig.SubmitAsync(CheckoutRig.Body(
            paymentMethod: paymentMethod, deliveryMethod: deliveryMethod, pickupPointId: ActivePointId)));

        Assert.Equal(StoreErrorCodes.PaymentMethodNotAllowed, error.Code);
        Assert.Equal(["paymentMethod"], error.FieldErrors.Keys);
        Assert.Empty(rig.Orders.Drafts);
        Assert.Empty(rig.Log.Entries);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("a3000000-0000-0000-0000-000000000003")]
    [InlineData("a2000000-0000-0000-0000-000000000002")]
    public async Task AMissingUnknownOrInactivePickupPointIs422PickupPointUnavailable(string? pointId)
    {
        var rig = PickupStore();

        var error = await Assert.ThrowsAsync<StoreDomainException>(() => rig.SubmitAsync(CheckoutRig.Body(
            paymentMethod: "PayInStore",
            deliveryMethod: "StorePickup",
            pickupPointId: pointId is null ? null : Guid.Parse(pointId))));

        Assert.Equal(StoreErrorCodes.PickupPointUnavailable, error.Code);
        Assert.Equal(["pickupPointId"], error.FieldErrors.Keys);
        Assert.Empty(rig.Orders.Drafts);
        Assert.Empty(rig.Customers.CreateCalls);
        Assert.Empty(rig.Customers.IncompleteCalls);
    }

    // La recogida no lleva flete, así que no necesita la tasa de IVA del flete.
    [Fact]
    public async Task AStorePickupOrderGoesWithoutFreightWithTheCopyAndPagoEnTienda()
    {
        var rig = PickupStore(shippingPrice: 12_000m);
        rig.FreightTaxRate.Percentage = null;

        await rig.SubmitAsync(PickupBody());

        var draft = Assert.Single(rig.Orders.Drafts);
        Assert.True(draft.IsStorePickup);
        Assert.Null(draft.Freight);
        Assert.Equal(PickupCopy, draft.PickupPoint);
        Assert.Equal((false, "Pago en tienda"), (draft.CashOnDelivery, draft.PaymentMethod));
    }

    [Fact]
    public async Task APayInStoreReceiptHasNoTransferAndCarriesThePickupPoint()
    {
        var rig = PickupStore();

        var (receipt, _) = await rig.SubmitAsync(PickupBody());

        Assert.Equal("PayInStore", receipt.PaymentMethod);
        Assert.Null(receipt.Transfer);
        Assert.Equal(
            new PublicReceiptPickupPointDto(PickupCopy.Name, PickupCopy.Address, PickupCopy.CityName, PickupCopy.Schedule),
            receipt.PickupPoint);
    }

    [Fact]
    public async Task ARetryReturnsThePickupOrderEvenIfThePointWasDeactivated()
    {
        var rig = PickupStore();
        var existingId = Guid.Parse("88888888-8888-8888-8888-888888888888");
        rig.Orders.Existing = new StoreOrderCreated(
            existingId, "PED-0042", 50_000m, "COP", ExistingCustomerId, Member, true,
            new StoreOrderPayment(false, "Pago en tienda", null, null, null),
            PickupCopy);

        var (receipt, created) = await rig.SubmitAsync(PickupBody(pickupPointId: InactivePointId));

        Assert.False(created);
        Assert.Equal((existingId, "PayInStore"), (receipt.Id, receipt.PaymentMethod));
        Assert.Equal(PickupCopy.Name, receipt.PickupPoint?.Name);
    }

    [Fact]
    public async Task AnAbsentDeliveryMethodIsHomeDelivery()
    {
        var rig = PickupStore(shippingPrice: 12_000m);

        await rig.SubmitAsync(CheckoutRig.Body());

        var draft = Assert.Single(rig.Orders.Drafts);
        Assert.False(draft.IsStorePickup);
        Assert.Null(draft.PickupPoint);
        Assert.Equal(new StoreOrderFreight(12_000m, 19), draft.Freight);
    }
}
