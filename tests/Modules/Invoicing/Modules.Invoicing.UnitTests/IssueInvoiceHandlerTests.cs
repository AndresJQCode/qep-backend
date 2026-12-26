using System.Globalization;
using System.Text.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.UnitTests;

/// <summary>
/// El camino de reanudación de la emisión y la resolución que le sigue (spec 2026-11-24 §3): lo que hace con un envío sin respuesta, con
/// un rechazo, con el flete y con el ajuste por redondeo. El proveedor es el borde; las filas ya existen, así que no se arma ninguna
/// factura (lo que es propio de armar una nueva, del cliente y del redondeo del proveedor se prueba en el adaptador del proveedor).
/// </summary>
public sealed class IssueInvoiceHandlerTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid OrderId = Guid.CreateVersion7();
    private static readonly Guid ConnectionId = Guid.CreateVersion7();
    private static readonly Guid SubjectId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 10, 0, 0, TimeSpan.Zero);

    // El caso de producción del 2026-11-24.
    [Fact]
    public async Task ATimeoutThenADocumentsServiceOnTheResendStaysPendingWithTheSameKey()
    {
        var row = PendingRow();
        var harness = new Harness([row], Transient("timeout"), Rejected("documents_service"));
        var second = Now.AddMinutes(1);

        await harness.Issue();
        harness.Clock.UtcNow = second;
        await harness.Issue();

        Assert.Equal(InvoiceStatus.Pending, row.Status);
        Assert.Equal(Now, row.UnansweredAt);
        Assert.Equal(second, row.LastUnansweredAt);
        Assert.Equal(("invoicing.invoice.provider_service", "documents_service"), (row.ErrorCode, row.ErrorDetail));
        Assert.Equal([row.IdempotencyKey, row.IdempotencyKey], harness.Provider.Keys);
        Assert.Equal(["invoicing.invoice.unanswered"], harness.Audit.Actions);
    }

    [Fact]
    public async Task ATimeoutThenADataRejectionIsNotRejected()
    {
        var row = PendingRow();
        var harness = new Harness([row], Transient("timeout"), Rejected("invalid_reference"));

        await harness.Issue();
        harness.Clock.UtcNow = Now.AddMinutes(1);
        var result = await harness.Issue();

        Assert.Equal(InvoiceStatus.Pending, row.Status);
        Assert.Equal("Pending", Assert.Single(result).Status);
        Assert.Equal(("invoicing.invoice.rejected", "invalid_reference"), (row.ErrorCode, row.ErrorDetail));
        Assert.Equal(Now, row.LastUnansweredAt);
        Assert.Null(row.SendingSince);
        Assert.Equal(["invoicing.invoice.unanswered", "invoicing.invoice.unanswered"], harness.Audit.Actions);
    }

    [Fact]
    public async Task ADataRejectionOnTheFirstAttemptIsRejected()
    {
        var row = PendingRow();
        var harness = new Harness([row], Rejected("invalid_reference"));

        await harness.Issue();

        Assert.Equal(InvoiceStatus.Rejected, row.Status);
        Assert.Null(row.UnansweredAt);
        Assert.Equal([InvoicingAuditActions.InvoiceRejected], harness.Audit.Actions);
    }

    [Fact]
    public async Task AServiceOutageOnTheFirstAttemptAwaitsConfirmation()
    {
        var row = PendingRow();
        var harness = new Harness([row], Rejected("documents_service"));

        await harness.Issue();

        Assert.Equal(InvoiceStatus.Pending, row.Status);
        Assert.Equal(Now, row.UnansweredAt);
        Assert.Equal(("invoicing.invoice.provider_service", "documents_service"), (row.ErrorCode, row.ErrorDetail));
        Assert.Equal([InvoicingAuditActions.InvoiceUnanswered], harness.Audit.Actions);
    }

    [Fact]
    public async Task ATooManyRequestsAwaitsConfirmation()
    {
        var row = PendingRow();
        var harness = new Harness([row], Transient("http_429"));

        await harness.Issue();

        Assert.Equal(InvoiceStatus.Pending, row.Status);
        Assert.Equal(Now, row.UnansweredAt);
        Assert.Equal("invoicing.invoice.rate_limited", row.ErrorCode);
        Assert.Equal([InvoicingAuditActions.InvoiceUnanswered], harness.Audit.Actions);
    }

    // D-2 (owner, 2026-11-24): en estos dos la factura nunca salió de QEP.
    [Theory]
    [InlineData("partner_id_missing")]
    [InlineData("auth_without_token")]
    public async Task AMissingPartnerIdIsNotAnUnansweredAttempt(string reason)
    {
        var row = PendingRow();
        var harness = new Harness([row], Transient(reason));

        await harness.Issue();

        Assert.Equal(InvoiceStatus.Pending, row.Status);
        Assert.Null(row.UnansweredAt);
        Assert.Null(row.SendingSince);
        Assert.Equal("invoicing.invoice.unavailable", row.ErrorCode);
        Assert.Empty(harness.Audit.Actions);
    }

    [Fact]
    public async Task AResumeOfASendThatDiedIsMarkedUnansweredBeforeSendingAgain()
    {
        var row = PendingRow();
        row.BeginSend(Now.AddMinutes(-9));
        var harness = new Harness([row], Created());

        await harness.Issue();

        Assert.Equal(InvoiceStatus.Created, row.Status);
        Assert.Equal(Now, row.UnansweredAt);
        Assert.Equal([InvoicingAuditActions.InvoiceUnanswered, InvoicingAuditActions.InvoiceCreated], harness.Audit.Actions);
    }

    // Una fila que la versión anterior dejó sin unanswered_at durante el despliegue: el rechazo del reenvío no la libera.
    [Fact]
    public async Task ADataRejectionOnARowThePreviousVersionLeftUnansweredStaysPending()
    {
        var row = PendingRow();
        row.BeginSend(Now.AddMinutes(-1));
        row.MarkTransient("invoicing.invoice.timeout", Now.AddMinutes(-1));
        var harness = new Harness([row], Rejected("invalid_reference"));

        await harness.Issue();

        Assert.Equal(InvoiceStatus.Pending, row.Status);
        Assert.Equal(Now.AddMinutes(-1), row.UnansweredAt);
        Assert.Equal([InvoicingAuditActions.InvoiceUnanswered, InvoicingAuditActions.InvoiceUnanswered], harness.Audit.Actions);
    }

    [Fact]
    public async Task TheFreightIsDiscardedOnlyWhenTheOrderInvoiceIsReallyRejected()
    {
        var unansweredOrder = PendingRow();
        unansweredOrder.BeginSend(Now.AddMinutes(-1));
        unansweredOrder.MarkUnanswered("invoicing.invoice.timeout", null, Now.AddMinutes(-1));
        var waitingFreight = PendingRow(InvoiceKind.Freight);

        await new Harness([unansweredOrder, waitingFreight], Rejected("invalid_reference")).Issue();

        Assert.Equal(InvoiceStatus.Pending, unansweredOrder.Status);
        Assert.Equal(InvoiceStatus.Pending, waitingFreight.Status);

        var rejectedOrder = PendingRow();
        var discardedFreight = PendingRow(InvoiceKind.Freight);

        await new Harness([rejectedOrder, discardedFreight], Rejected("invalid_reference")).Issue();

        Assert.Equal(InvoiceStatus.Rejected, rejectedOrder.Status);
        Assert.Equal(InvoiceStatus.Failed, discardedFreight.Status);
        Assert.Equal("invoicing.invoice.order_rejected", discardedFreight.ErrorCode);
    }

    // La de flete que esperaba nunca salió: si se queda con el reclamo, el reenvío la tomaría por un envío cortado.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFreightThatWaitedForTheOrderReleasesItsClaimAndIsNeverUnanswered(bool serviceError)
    {
        var order = PendingRow();
        var freight = PendingRow(InvoiceKind.Freight);
        Func<string, InvoiceSendResult> first = serviceError ? Rejected("documents_service") : Transient("timeout");
        var harness = new Harness([order, freight], first, Created(), Created());

        await harness.Issue();

        Assert.Null(freight.SendingSince);
        Assert.Null(freight.UnansweredAt);

        harness.Clock.UtcNow = Now.AddMinutes(9);
        await harness.Issue();

        Assert.Equal(InvoiceStatus.Created, freight.Status);
        Assert.Null(freight.UnansweredAt);
        Assert.Equal(
            [order.IdempotencyKey, order.IdempotencyKey, freight.IdempotencyKey], harness.Provider.Keys);
    }

    // Un redespliegue corta el envío de la del pedido con las dos filas reclamadas. La de flete sólo sale después de que la del pedido
    // existe, así que nunca salió: su reclamo vencido no es un envío sin respuesta.
    [Fact]
    public async Task AResumeAfterACutOrderSendLeavesTheFreightWithoutUnansweredAt()
    {
        var order = PendingRow();
        var freight = PendingRow(InvoiceKind.Freight);
        order.BeginSend(Now.AddMinutes(-9));
        freight.BeginSend(Now.AddMinutes(-9));
        var harness = new Harness([order, freight], Transient("timeout"));

        await harness.Issue();

        Assert.Equal(Now, order.UnansweredAt);
        Assert.Null(freight.UnansweredAt);
        Assert.Null(freight.SendingSince);
        Assert.Equal([InvoicingAuditActions.InvoiceUnanswered], harness.Audit.Actions);
    }

    [Fact]
    public async Task AFreightWhoseOrderSendWasCutGoesOutWithoutEverHavingBeenUnanswered()
    {
        var order = PendingRow();
        var freight = PendingRow(InvoiceKind.Freight);
        order.BeginSend(Now.AddMinutes(-9));
        freight.BeginSend(Now.AddMinutes(-9));

        await new Harness([order, freight], Created(), Created()).Issue();

        Assert.Equal(InvoiceStatus.Created, freight.Status);
        Assert.Null(freight.UnansweredAt);
    }

    // Con la del pedido ya creada, la de flete sí pudo salir: su reclamo vencido sigue siendo un envío sin respuesta.
    [Fact]
    public async Task ADeadFreightSendOfAnInvoicedOrderIsStillUnanswered()
    {
        var order = PendingRow();
        order.BeginSend(Now.AddMinutes(-9));
        order.MarkCreated("siigo-1", "FV-1-123", 100m, null, Now.AddMinutes(-9));
        var freight = PendingRow(InvoiceKind.Freight);
        freight.BeginSend(Now.AddMinutes(-9));
        var harness = new Harness([order, freight], Transient("timeout"));

        await harness.Issue();

        Assert.Equal(Now, freight.UnansweredAt);
        Assert.Equal([InvoicingAuditActions.InvoiceUnanswered], harness.Audit.Actions);
    }

    // El reintento de un ítem que salió fallido por la de flete (decidido el 2026-11-25): otra tanda del pedido manda sólo la de flete,
    // con su clave, nunca una segunda factura del pedido, y vuelve a marcar el pedido por si la marca se había perdido.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResendingAnInvoicedOrderSendsOnlyItsPendingFreightAndMarksTheOrderAgain(bool unanswered)
    {
        var order = PendingRow();
        order.BeginSend(Now.AddMinutes(-11));
        order.MarkCreated("siigo-1", "FV-1-123", 100m, null, Now.AddMinutes(-11));
        var freight = unanswered
            ? Unanswered(InvoiceKind.Freight, Now.AddMinutes(-11))
            : PendingRow(InvoiceKind.Freight);
        var orderKey = order.IdempotencyKey;
        var harness = new Harness([order, freight], Created());

        await harness.Issue();

        Assert.Equal([freight.IdempotencyKey], harness.Provider.Keys);
        Assert.Equal(InvoiceStatus.Created, freight.Status);
        Assert.Equal((1, orderKey), (order.Attempts, order.IdempotencyKey));
        Assert.Equal(["FV-1-123"], harness.Orders.Marks);
    }

    // Si se declara que la del pedido no existe, la de flete nunca salió, tenga lo que tenga anotado (por ejemplo, el relleno de la
    // migración sobre un reclamo viejo). Viva, dejaría el pedido bloqueado.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeclaringTheOrderMissingDiscardsItsFreightEvenIfItIsMarkedUnanswered(bool expired)
    {
        var sentAt = expired ? Now.AddHours(-25) : Now.AddMinutes(-11);
        var order = Unanswered(InvoiceKind.Order, sentAt);
        var freight = Unanswered(InvoiceKind.Freight, sentAt);
        Assert.Equal(expired, order.ExpireIfStale(Now));
        Assert.Equal(expired, freight.ExpireIfStale(Now));

        await new Harness([order, freight]).Resolve("missing");

        Assert.Equal(InvoiceStatus.Failed, order.Status);
        Assert.Equal(InvoiceStatus.Failed, freight.Status);
        Assert.Equal("invoicing.invoice.order_rejected", freight.ErrorCode);
    }

    [Fact]
    public async Task DeclaringThatTheOrderInvoiceExistsLeavesItsFreightAlone()
    {
        var order = Unanswered(InvoiceKind.Order, Now.AddMinutes(-11));
        var freight = Unanswered(InvoiceKind.Freight, Now.AddMinutes(-11));

        await new Harness([order, freight]).Resolve("exists", "FV-1-777");

        Assert.Equal(InvoiceStatus.Created, order.Status);
        Assert.Equal(InvoiceStatus.Pending, freight.Status);
    }

    [Fact]
    public async Task TheFreightOfAnInvoicedOrderIsNotDiscarded()
    {
        var order = PendingRow();
        order.BeginSend(Now.AddMinutes(-11));
        order.MarkCreated("siigo-1", "FV-1-123", 100m, null, Now.AddMinutes(-11));
        var freight = Unanswered(InvoiceKind.Freight, Now.AddMinutes(-11));
        var harness = new Harness([order, freight]);

        await Assert.ThrowsAsync<InvoicingDomainException>(() => harness.Resolve("missing"));

        Assert.Equal(InvoiceStatus.Pending, freight.Status);
    }

    // La respuesta de resolver trae el mismo aviso que la lectura del pedido: sin confirmar la marca, se avisa.
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task TheResolutionSaysWhetherTheOrderCarriesTheInvoice(bool marked, bool warns)
    {
        var harness = new Harness([Unanswered(InvoiceKind.Order, Now.AddMinutes(-11))]);
        harness.Orders.Marked = marked;

        var resolved = await harness.Resolve("exists", "FV-1-777");

        Assert.Equal(warns, resolved.OrderMarkFailed);
    }

    // La de flete nunca salió mientras la del pedido siga abierta: no hay nada que mirar en el proveedor, ni para decir que existe.
    [Theory]
    [InlineData("missing", false)]
    [InlineData("exists", false)]
    [InlineData("missing", true)]
    [InlineData("exists", true)]
    public async Task TheFreightCannotBeResolvedWhileTheOrderInvoiceIsOpen(string outcome, bool expired)
    {
        var sentAt = expired ? Now.AddHours(-25) : Now.AddMinutes(-11);
        var order = Unanswered(InvoiceKind.Order, sentAt);
        var freight = Unanswered(InvoiceKind.Freight, sentAt);
        var harness = new Harness([order, freight]);

        var exception = await Assert.ThrowsAsync<InvoicingDomainException>(
            () => harness.Resolve(outcome, "FV-1-777", "Freight"));

        Assert.Equal(InvoicingErrorCodes.InvoiceStateInvalid, exception.Code);
        Assert.True(freight.IsOpen);
        Assert.Empty(harness.Audit.Actions);
    }

    [Theory]
    [InlineData("Created")]
    [InlineData("Rejected")]
    [InlineData("Failed")]
    public async Task ALiveFreightCanBeResolvedOnceTheOrderInvoiceIsSettled(string orderStatus)
    {
        var order = PendingRow();
        switch (orderStatus)
        {
            case "Created":
                order.MarkCreated("siigo-1", "FV-1-123", 100m, null, Now.AddMinutes(-11));
                break;
            case "Rejected":
                order.MarkRejected("invoicing.invoice.rejected", "invalid_reference", null, Now.AddMinutes(-11));
                break;
            default:
                order.MarkFailed("invoicing.invoice.order_rejected", "Discarded.", Now.AddMinutes(-11));
                break;
        }

        var freight = Unanswered(InvoiceKind.Freight, Now.AddMinutes(-11));
        Assert.Equal(orderStatus, order.Status.ToString());

        await new Harness([order, freight]).Resolve("missing", kind: "Freight");

        Assert.Equal(InvoiceStatus.Failed, freight.Status);
    }

    // POB959 (2026-11-25): el proveedor calculó un centavo menos que QEP y ningún redondeo conocido lo predice.
    [Theory]
    [InlineData("38519158.60")]
    [InlineData("38519158.62")]
    [InlineData("38519157.61")]
    public async Task ARoundingDifferenceIsResentOnceWithTheProvidersTotalAndANewKey(string providerTotal)
    {
        var expected = Amount(providerTotal);
        var row = PendingRow(requestJson: Payments(38_519_158.61m));
        var firstKey = row.IdempotencyKey;
        var harness = new Harness([row], Mismatch(expected), Created());

        var result = await harness.Issue();

        Assert.Equal("Created", Assert.Single(result).Status);
        Assert.Equal([expected], PaymentValues(harness.Provider.Bodies[1]));
        Assert.Equal(harness.Provider.Bodies[1], row.RequestJson);
        Assert.Equal([firstKey, row.IdempotencyKey], harness.Provider.Keys);
        Assert.NotEqual(firstKey, row.IdempotencyKey);
        Assert.Equal(2, row.Attempts);
        Assert.Equal(["invoicing.invoice.payments_adjusted", InvoicingAuditActions.InvoiceCreated], harness.Audit.Actions);
    }

    // El reenvío sale con la petición ya guardada: si el proceso muere en medio, la reanudación manda estos bytes con esta clave.
    [Fact]
    public async Task TheAdjustedRequestIsSavedBeforeItIsSent()
    {
        var row = PendingRow(requestJson: Payments(100.01m));
        var harness = new Harness([row], Mismatch(100m), Created());
        var savedKeys = new List<string>();
        var keysSavedAtEachCall = new List<string[]>();
        harness.UnitOfWork.OnSave = () => savedKeys.Add(row.IdempotencyKey);
        harness.Provider.OnCall = () => keysSavedAtEachCall.Add([.. savedKeys]);

        await harness.Issue();

        Assert.Equal(2, harness.Provider.Keys.Count);
        Assert.Contains(harness.Provider.Keys[1], keysSavedAtEachCall[1]);
    }

    // Spec 2026-12-11 CA7: El proveedor ya contestó; que el llamador se detenga después no impide registrar lo que contestó.
    [Fact]
    public async Task AnInvoiceTheProviderCreatedIsSavedEvenIfTheCallerIsStopping()
    {
        var row = PendingRow();
        var harness = new Harness([row], Created());
        using var stopping = new CancellationTokenSource();
        harness.Provider.OnCall = stopping.Cancel;
        var saved = new List<InvoiceStatus>();
        harness.UnitOfWork.OnSave = () => saved.Add(row.Status);

        await harness.IssueStoppable(stopping.Token);

        Assert.Contains(InvoiceStatus.Created, saved);
        Assert.Equal(["FV-1-123"], harness.Orders.Marks);
    }

    [Theory]
    [InlineData("rejected")]
    [InlineData("transient")]
    public async Task ARejectionOrATimeoutIsSavedEvenIfTheCallerIsStopping(string kind)
    {
        var row = PendingRow();
        var harness = new Harness([row], kind == "rejected" ? Rejected("invalid_type") : Transient("timeout"));
        using var stopping = new CancellationTokenSource();
        harness.Provider.OnCall = stopping.Cancel;
        var saved = new List<(InvoiceStatus Status, DateTimeOffset? UnansweredAt)>();
        harness.UnitOfWork.OnSave = () => saved.Add((row.Status, row.UnansweredAt));

        await harness.IssueStoppable(stopping.Token);

        Assert.Contains(
            kind == "rejected" ? (InvoiceStatus.Rejected, null) : (InvoiceStatus.Pending, Now),
            saved);
    }

    [Fact]
    public async Task TheAdjustedRequestIsSavedEvenIfTheCallerIsStopping()
    {
        var row = PendingRow(requestJson: Payments(100.01m));
        var harness = new Harness([row], Mismatch(100m), Created());
        using var stopping = new CancellationTokenSource();
        harness.Provider.OnCall = stopping.Cancel;
        var saved = new List<string>();
        harness.UnitOfWork.OnSave = () => saved.Add(row.RequestJson);

        await harness.IssueStoppable(stopping.Token);

        Assert.Contains(saved, json => PaymentValues(json).SequenceEqual([100m]));
    }

    // CA8: la cancelación llega entre la factura del pedido y la de flete.
    [Fact]
    public async Task AStopAfterTheOrderInvoiceLeavesTheFreightUnsentAndUnclaimed()
    {
        var order = PendingRow();
        var freight = PendingRow(InvoiceKind.Freight);
        var harness = new Harness([order, freight], Created(), Created());
        using var stopping = new CancellationTokenSource();
        harness.Provider.OnCall = stopping.Cancel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => harness.IssueStoppable(stopping.Token));

        Assert.Single(harness.Provider.Keys);
        Assert.Equal(InvoiceStatus.Created, order.Status);
        Assert.Equal(InvoiceStatus.Pending, freight.Status);
        Assert.Null(freight.SendingSince);
        Assert.Null(freight.UnansweredAt);
    }

    [Fact]
    public async Task ASecondMismatchIsNotAdjustedAgain()
    {
        var row = PendingRow(requestJson: Payments(100.01m));
        var harness = new Harness([row], Mismatch(100m), Mismatch(99.99m));

        await harness.Issue();

        Assert.Equal(InvoiceStatus.Rejected, row.Status);
        Assert.Equal(99.99m, row.ExpectedPaymentsTotal);
        Assert.Equal(2, harness.Provider.Keys.Count);
        Assert.Equal(["invoicing.invoice.payments_adjusted", InvoicingAuditActions.InvoiceRejected], harness.Audit.Actions);
    }

    // Con un envío sin respuesta el proveedor pudo haber creado la primera: cambiar la clave la duplicaría.
    [Fact]
    public async Task AnUnansweredInvoiceIsNeverAdjusted()
    {
        var json = Payments(100.01m);
        var row = PendingRow(requestJson: json);
        row.BeginSend(Now.AddMinutes(-11));
        row.MarkUnanswered("invoicing.invoice.timeout", null, Now.AddMinutes(-11));
        var firstKey = row.IdempotencyKey;
        var harness = new Harness([row], Mismatch(100m));

        await harness.Issue();

        Assert.Equal(InvoiceStatus.Pending, row.Status);
        Assert.Equal((json, firstKey), (row.RequestJson, row.IdempotencyKey));
        Assert.Single(harness.Provider.Keys);
    }

    [Fact]
    public async Task ATimeoutOnTheAdjustedSendAwaitsConfirmationWithTheNewKey()
    {
        var row = PendingRow(requestJson: Payments(100.01m));
        var harness = new Harness([row], Mismatch(100m), Transient("timeout"));

        await harness.Issue();

        Assert.Equal(InvoiceStatus.Pending, row.Status);
        Assert.Equal(Now, row.UnansweredAt);
        Assert.Equal(2, harness.Provider.Keys.Count);
        Assert.Equal(harness.Provider.Keys[1], row.IdempotencyKey);
        Assert.Equal([100m], PaymentValues(row.RequestJson));
    }

    [Fact]
    public async Task TheFreightGoesOutAfterItsOrderInvoiceWasAdjusted()
    {
        var order = PendingRow(requestJson: Payments(100.01m));
        var freight = PendingRow(InvoiceKind.Freight);
        var harness = new Harness([order, freight], Mismatch(100m), Created(), Created());

        await harness.Issue();

        Assert.Equal(InvoiceStatus.Created, order.Status);
        Assert.Equal(InvoiceStatus.Created, freight.Status);
    }

    // El reenvío alarga la emisión: la de flete que espera su turno sigue reclamada contando desde ahí.
    [Fact]
    public async Task AResendRenewsTheClaimOfTheInvoiceStillWaiting()
    {
        var order = PendingRow(requestJson: Payments(100.01m));
        var freight = PendingRow(InvoiceKind.Freight);
        var harness = new Harness([order, freight], Mismatch(100m), Created(), Created());
        var freightClaims = new List<DateTimeOffset?>();
        harness.Provider.OnCall = () =>
        {
            freightClaims.Add(freight.SendingSince);
            harness.Clock.UtcNow = harness.Clock.UtcNow.AddMinutes(2);
        };

        await harness.Issue();

        Assert.Equal([Now, Now.AddMinutes(2)], freightClaims.Take(2));
        Assert.Equal(1, freight.Attempts);
    }

    private static Invoice Unanswered(InvoiceKind kind, DateTimeOffset sentAt)
    {
        var row = PendingRow(kind, sentAt);
        row.BeginSend(sentAt);
        row.MarkUnanswered("invoicing.invoice.timeout", null, sentAt);
        return row;
    }

    private static Invoice PendingRow(
        InvoiceKind kind = InvoiceKind.Order, DateTimeOffset? createdAt = null, string requestJson = """{"a":1}""") =>
        Invoice.PendingFor(
            Guid.CreateVersion7(), TenantId, InvoiceFixtures.Provider, ConnectionId, OrderId, kind, requestJson, 7, SubjectId,
            createdAt ?? Now.AddHours(-1), InvoiceFixtures.Timings);

    private static string Payments(params decimal[] values) =>
        JsonSerializer.Serialize(new
        {
            observations = "Pedido POB893",
            payments = values.Select(value => new { id = 11719, value }),
        });

    private static decimal Amount(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);

    private static decimal[] PaymentValues(string requestJson)
    {
        using var json = JsonDocument.Parse(requestJson);
        return [.. json.RootElement.GetProperty("payments").EnumerateArray().Select(payment => payment.GetProperty("value").GetDecimal())];
    }

    // Los resultados del proveedor. La petición ajustada la propone el proveedor (aquí, el doble); Invoicing decide si la usa.
    private static Func<string, InvoiceSendResult> Mismatch(decimal expected) => payload =>
        new InvoiceSendResult.Rejected(
            InvoiceRejection.PaymentsTotal, $"invalid_total_payments: {expected}", expected, Adjusted(payload, expected));

    private static string Adjusted(string payload, decimal total)
    {
        using var json = JsonDocument.Parse(payload);
        var observations = json.RootElement.GetProperty("observations").GetString();
        var payments = json.RootElement.GetProperty("payments").EnumerateArray().Select(payment => payment.GetProperty("value").GetDecimal()).ToList();
        payments[^1] += total - payments.Sum();
        return JsonSerializer.Serialize(new { observations, payments = payments.Select(value => new { id = 11719, value }) });
    }

    private static Func<string, InvoiceSendResult> Transient(string reason) => _ => new InvoiceSendResult.NoAnswer(
        reason switch
        {
            "timeout" => InvoiceNoAnswerReason.Timeout,
            "http_429" => InvoiceNoAnswerReason.RateLimited,
            _ => InvoiceNoAnswerReason.Unavailable,
        },
        reason is not ("partner_id_missing" or "auth_without_token"));

    private static Func<string, InvoiceSendResult> Rejected(string code) => _ => new InvoiceSendResult.Rejected(
        code == "documents_service" ? InvoiceRejection.ProviderOutage : InvoiceRejection.Data, code, null, null);

    private static Func<string, InvoiceSendResult> Created() => _ => new InvoiceSendResult.Created("p-1", "FV-1-123", 100m, null);

    private sealed class Harness
    {
        private readonly IssueInvoiceHandler _handler;
        private readonly ResolveInvoiceHandler _resolver;

        public Harness(Invoice[] rows, params Func<string, InvoiceSendResult>[] script)
        {
            Provider = new SendingProvider(script);
            UnitOfWork = new ScriptedUnitOfWork();
            var invoices = new FakeInvoiceRepository();
            foreach (var row in rows)
            {
                invoices.Add(row);
            }

            _resolver = new ResolveInvoiceHandler(
                new IssuerContext(TenantId),
                new NoModuleRegistry(),
                new FixedMembership(),
                Orders,
                invoices,
                new ScriptedUnitOfWork(),
                Audit,
                Clock,
                new ResolveInvoiceValidator(),
                new NoBatches(),
                new InvoiceDtoReader([Provider], new InvoicingStoredCodes([])),
                NullLogger<ResolveInvoiceHandler>.Instance);
            _handler = new IssueInvoiceHandler(
                new IssuerContext(TenantId),
                new NoModuleRegistry(),
                new FixedMembership(),
                Orders,
                // El camino de reanudación no lee la asignación de la empresa.
                null!,
                [Provider],
                invoices,
                UnitOfWork,
                Audit,
                Clock,
                new IssueInvoiceValidator(),
                new InvoiceDtoReader([Provider], new InvoicingStoredCodes([])),
                NullLogger<IssueInvoiceHandler>.Instance);
        }

        public SendingProvider Provider { get; }

        public ScriptedUnitOfWork UnitOfWork { get; }

        public RecordingAudit Audit { get; } = new();

        public OrderSource Orders { get; } = new();

        public MutableClock Clock { get; } = new() { UtcNow = Now };

        public Task<IReadOnlyList<InvoiceDto>> Issue() =>
            _handler.HandleAsync(new IssueInvoiceCommand(TenantId, OrderId, null), TestContext.Current.CancellationToken);

        public Task<IReadOnlyList<InvoiceDto>> IssueStoppable(CancellationToken cancellationToken) =>
            _handler.HandleAsync(new IssueInvoiceCommand(TenantId, OrderId, null), cancellationToken);

        /// <summary>Una persona resuelve una factura: la del pedido si no dice cuál.</summary>
        public Task<InvoiceDto> Resolve(string outcome, string? number = null, string? kind = null) =>
            _resolver.HandleAsync(
                new ResolveInvoiceCommand(TenantId, OrderId, kind, outcome, number), TestContext.Current.CancellationToken);
    }

    private sealed class FixedMembership : IMembershipDirectory
    {
        private readonly Guid _membershipId = Guid.CreateVersion7();

        public Task<Guid?> FindActiveMembershipIdAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<Guid?>(_membershipId);

        public Task<IReadOnlyCollection<string>?> FindActiveRolesAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> ListMembershipIdsByUserAsync(Guid userId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class OrderSource : IInvoicingOrders
    {
        /// <summary>Lo que contesta la lectura de la marca del pedido.</summary>
        public bool Marked { get; set; } = true;

        /// <summary>Los números con que se pidió marcar el pedido.</summary>
        public List<string> Marks { get; } = [];

        public Task<InvoicingOrderState?> FindStateAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<InvoicingOrderRef?> FindForInvoicingAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<long?> GetVersionAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) =>
            Task.FromResult<long?>(7);

        public Task MarkInvoicedAsync(
            Guid tenantId, Guid orderId, string provider, string number, string providerInvoiceId, Guid memberId, CancellationToken cancellationToken)
        {
            Marks.Add(number);
            return Task.CompletedTask;
        }

        public Task<bool> IsMarkedInvoicedAsync(
            Guid tenantId, Guid orderId, string provider, string number, CancellationToken cancellationToken) => Task.FromResult(Marked);

        public Task<bool> UnmarkInvoicedAsync(
            Guid tenantId, Guid orderId, string provider, string number, Guid memberId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, InvoicingOrderLabel>> ListLabelsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    /// <summary>Un proveedor que sólo sabe crear facturas: contesta el guion en orden y anota las claves y los cuerpos que recibe.</summary>
    private sealed class SendingProvider(Func<string, InvoiceSendResult>[] script) : IInvoicingProvider
    {
        private readonly Queue<Func<string, InvoiceSendResult>> _script = new(script);

        public List<string> Keys { get; } = [];

        public List<string> Bodies { get; } = [];

        public Action? OnCall { get; set; }

        public string Key => InvoiceFixtures.Provider;

        public InvoicingCallFailureProfile CallFailures { get; } = new(["Send"], [new("X-Test-Key", "<TEST_KEY>")]);

        public string Name => Key;

        public InvoiceTimings Timings => InvoiceFixtures.Timings;

        public Task EnsureConnectionUsableAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<InvoiceSendResult> SendAsync(InvoiceSendRequest request, CancellationToken cancellationToken)
        {
            Bodies.Add(request.Payload);
            Keys.Add(request.IdempotencyKey);
            OnCall?.Invoke();
            return Task.FromResult(_script.Dequeue()(request.Payload));
        }

        public Task<IReadOnlyList<InvoicingConnectionRef>> ListConnectionsAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> MissingStepsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ApplyAssignmentAsync(InvoicingAssignmentChange change, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<InvoicePreparationRefusal?> RefusalForAsync(
            Guid tenantId, Guid connectionId, string currency, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<InvoicePreparation> PrepareProjectChargeAsync(
            ProjectChargePreparationRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<InvoicePreparation> PrepareAsync(InvoicePreparationRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<InvoiceStampResult> SendToTaxAuthorityAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<InvoiceLookupResult> LookupAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<InvoicePdf> GetPdfAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class ScriptedUnitOfWork : IInvoicingUnitOfWork
    {
        public Action? OnSave { get; set; }

        public Task SaveChangesAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OnSave?.Invoke();
            return Task.CompletedTask;
        }

        public Task<IInvoicingTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IInvoicingTransaction>(new Transaction());

        public Task LockProjectChargeAsync(Guid tenantId, Guid chargeId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task LockOrderAsync(Guid orderId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task LockAssignmentsAsync(Guid tenantId, IReadOnlyCollection<Guid> companyIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task HoldCompanyAssignmentAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken) => Task.CompletedTask;

        private sealed class Transaction : IInvoicingTransaction
        {
            public Task CommitAsync(CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingAudit : IInvoicingAuditPublisher
    {
        public List<string> Actions { get; } = [];

        public void Publish(
            Guid tenantId, Guid actorId, string action, string resourceType, string resourceId, string outcome,
            IReadOnlyCollection<string> changedFields, DateTimeOffset occurredAt) => Actions.Add(action);

        public void PublishDetails(
            Guid tenantId, Guid actorId, string action, string resourceType, string resourceId, string detailsJson,
            DateTimeOffset occurredAt) => Actions.Add(action);
    }

    private sealed class MutableClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; }
    }
}
