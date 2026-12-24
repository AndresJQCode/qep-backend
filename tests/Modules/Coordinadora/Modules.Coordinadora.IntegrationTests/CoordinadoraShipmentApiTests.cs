using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Coordinadora.Application;
using Modules.Coordinadora.Domain;
using Qep.Testing;
using static Modules.Coordinadora.IntegrationTests.CoordinadoraApiHarness;

namespace Modules.Coordinadora.IntegrationTests;

/// <summary>Spec 2026-11-21 §5.3 a §5.5: generar la guía de un pedido contra el doble de Coordinadora. Una guía nunca se reenvía.</summary>
public sealed class CoordinadoraShipmentApiTests
{
    [Fact]
    public async Task TheGuideIsSentAfterThePendingRowIsCommittedAndASecondPostDoesNotCallAgain()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        string? statusSeenByCoordinadora = null;
        world.Coordinadora.On(FakeCoordinadoraApi.CreateGuide, async _ =>
        {
            // Lo que otra conexión ve mientras Coordinadora contesta: la fila tiene que estar commiteada antes de la llamada.
            statusSeenByCoordinadora = (await world.ShipmentRowsAsync()).Single().Status;
            return FakeCoordinadoraApi.GuideCreated(FakeCoordinadoraApi.GuideNumber);
        });

        var first = await ReadAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));
        var second = await ReadAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));

        Assert.Equal("Pending", statusSeenByCoordinadora);
        Assert.Equal("Created", first.GetProperty("status").GetString());
        Assert.Equal(FakeCoordinadoraApi.GuideNumber, first.GetProperty("guideNumber").GetString());
        Assert.True(first.GetProperty("hasLabel").GetBoolean());
        Assert.Equal(first.GetProperty("id").GetGuid(), second.GetProperty("id").GetGuid());
        Assert.Equal(1, world.Coordinadora.CallsTo(FakeCoordinadoraApi.CreateGuide));
        Assert.Equal([("Created", (string?)FakeCoordinadoraApi.GuideNumber)], await world.ShipmentRowsAsync());

        // El rótulo guardado al crear se entrega sin volver a llamar.
        var label = await world.Client.GetAsync($"{world.ShipmentRoute}/label", ct);
        Assert.Equal(HttpStatusCode.OK, label.StatusCode);
        Assert.Equal(FakeCoordinadoraApi.LabelPdf, await label.Content.ReadAsByteArrayAsync(ct));
        Assert.Single(world.Coordinadora.Calls);
    }

    [Fact]
    public async Task ARejectedGuideShowsCoordinadorasMessageAndFreesTheOrder()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        world.Coordinadora.On(
            FakeCoordinadoraApi.CreateGuide, _ => Task.FromResult(FakeCoordinadoraApi.JsonRpcError(0, "Ciudad de destino no valida")));

        var rejected = await ReadAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));
        var read = await ReadAsync(await world.Client.GetAsync(world.ShipmentRoute, ct));

        Assert.Equal("Rejected", rejected.GetProperty("status").GetString());
        Assert.Equal("Rejected", read.GetProperty("status").GetString());
        Assert.Equal("0", read.GetProperty("errorCode").GetString());
        Assert.Equal("Ciudad de destino no valida", read.GetProperty("errorDetail").GetString());

        // El pedido quedó libre: el siguiente POST arma una fila nueva y vuelve a llamar.
        world.Coordinadora.On(FakeCoordinadoraApi.CreateGuide, _ => Task.FromResult(FakeCoordinadoraApi.GuideCreated(FakeCoordinadoraApi.GuideNumber)));
        var created = await ReadAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));
        Assert.Equal("Created", created.GetProperty("status").GetString());
        Assert.Equal(2, world.Coordinadora.CallsTo(FakeCoordinadoraApi.CreateGuide));
    }

    [Fact]
    public async Task TheLiveLabelSendsTheConfiguredLabelId()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        await world.SaveLabelFormatAsync("58");
        world.Coordinadora.On(FakeCoordinadoraApi.CreateGuide, _ => Task.FromResult(FakeCoordinadoraApi.GuideCreated(FakeCoordinadoraApi.GuideNumber, withLabel: false)));
        world.Coordinadora.On(FakeCoordinadoraApi.PrintLabels, _ => Task.FromResult(FakeCoordinadoraApi.LabelPrinted(FakeCoordinadoraApi.LabelPdf)));
        await EnsureSuccessAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));

        var label = await world.Client.GetAsync($"{world.ShipmentRoute}/label", ct);

        Assert.Equal(HttpStatusCode.OK, label.StatusCode);
        Assert.Equal(FakeCoordinadoraApi.LabelPdf, await label.Content.ReadAsByteArrayAsync(ct));
        Assert.Equal(1, world.Coordinadora.CallsTo(FakeCoordinadoraApi.PrintLabels));
        var call = world.Coordinadora.Calls.Single(entry => entry.Operation == FakeCoordinadoraApi.PrintLabels);
        using var body = System.Text.Json.JsonDocument.Parse(call.Body);
        Assert.Equal("58", body.RootElement.GetProperty("params").GetProperty("id_rotulo").GetString());
        Assert.Equal(FakeCoordinadoraApi.GuideNumber, body.RootElement.GetProperty("params").GetProperty("codigos_remisiones")[0].GetString());
        Assert.Equal(12345, body.RootElement.GetProperty("id").GetInt64());
    }

    [Fact]
    public async Task TheLiveLabelWithoutLabelFormatIs422AndNothingIsSent()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        world.Coordinadora.On(FakeCoordinadoraApi.CreateGuide, _ => Task.FromResult(FakeCoordinadoraApi.GuideCreated(FakeCoordinadoraApi.GuideNumber, withLabel: false)));
        await EnsureSuccessAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));

        var label = await world.Client.GetAsync($"{world.ShipmentRoute}/label", ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, label.StatusCode);
        Assert.Equal(CoordinadoraErrorCodes.SettingsValueInvalid, await CodeOfAsync(label));
        Assert.Equal(0, world.Coordinadora.CallsTo(FakeCoordinadoraApi.PrintLabels));
    }

    // CA-10: un valor viejo («PDF», del tiempo en que el campo era formato_impresion) sigue guardado, pero no es un id_rotulo: no se manda.
    [Fact]
    public async Task TheLiveLabelWithALegacyLabelFormatIs422AndNothingIsSent()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        await world.SaveLabelFormatAsync("PDF");
        world.Coordinadora.On(FakeCoordinadoraApi.CreateGuide, _ => Task.FromResult(FakeCoordinadoraApi.GuideCreated(FakeCoordinadoraApi.GuideNumber, withLabel: false)));
        await EnsureSuccessAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));

        var label = await world.Client.GetAsync($"{world.ShipmentRoute}/label", ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, label.StatusCode);
        Assert.Equal(CoordinadoraErrorCodes.SettingsValueInvalid, await CodeOfAsync(label));
        Assert.Equal(0, world.Coordinadora.CallsTo(FakeCoordinadoraApi.PrintLabels));
    }

    [Fact]
    public async Task TrackingAnswers503WithoutAContractAndTheGuideStaysCreated()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        await EnsureSuccessAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));

        var response = await world.Client.PostAsync($"{world.ShipmentRoute}/track", null, ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var problem = await response.Content.ReadAsStringAsync(ct);
        Assert.Contains(CoordinadoraErrorCodes.Unavailable, problem, StringComparison.Ordinal);
        Assert.Contains("V-5", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("did not answer", problem, StringComparison.Ordinal);
        Assert.Equal(0, world.Coordinadora.CallsTo("Guias.rastreoSimple"));
        Assert.Equal([("Created", (string?)FakeCoordinadoraApi.GuideNumber)], await world.ShipmentRowsAsync());
        var read = await ReadAsync(await world.Client.GetAsync(world.ShipmentRoute, ct));
        Assert.Equal("Created", read.GetProperty("status").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, read.GetProperty("trackingStatus").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, read.GetProperty("trackingDetail").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, read.GetProperty("trackedAt").ValueKind);
    }

    [Fact]
    public async Task ACancelledGuideFreesTheOrderAndIsAudited()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        var created = await ReadAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));
        world.Coordinadora.On(FakeCoordinadoraApi.CancelGuide, _ => Task.FromResult(FakeCoordinadoraApi.GuideCancelled()));

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{world.ShipmentRoute}/cancel");
        var response = await world.Client.SendAsync(request, ct);
        await ApiEvidence.WriteAsync("Coordinadora_anular_guia_200.json", request, null, response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cancelled = await ReadAsync(response);
        Assert.Equal("Cancelled", cancelled.GetProperty("status").GetString());
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, cancelled.GetProperty("cancelledAt").ValueKind);
        Assert.False(cancelled.GetProperty("hasLabel").GetBoolean());
        Assert.Equal(FakeCoordinadoraApi.GuideNumber, cancelled.GetProperty("guideNumber").GetString());
        var call = world.Coordinadora.Calls.Single(entry => entry.Operation == FakeCoordinadoraApi.CancelGuide);
        using var sent = System.Text.Json.JsonDocument.Parse(call.Body);
        Assert.Equal(FakeCoordinadoraApi.GuideNumber, sent.RootElement.GetProperty("params").GetProperty("codigo_remision").GetString());
        Assert.Equal(12345, sent.RootElement.GetProperty("id").GetInt64());
        Assert.Equal(1, await CancellationAuditsAsync(world, created.GetProperty("id").GetGuid()));

        var read = await ReadAsync(await world.Client.GetAsync(world.ShipmentRoute, ct));
        Assert.Equal("Cancelled", read.GetProperty("status").GetString());

        // Sin guía viva no hay qué anular, y no se vuelve a llamar.
        var again = await world.Client.PostAsync($"{world.ShipmentRoute}/cancel", null, ct);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(CoordinadoraErrorCodes.ShipmentNotFound, await CodeOfAsync(again));
        Assert.Equal(1, world.Coordinadora.CallsTo(FakeCoordinadoraApi.CancelGuide));

        // El pedido quedó libre para otra guía.
        var replacement = await ReadAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));
        Assert.Equal("Created", replacement.GetProperty("status").GetString());
        Assert.Equal(
            [("Cancelled", (string?)FakeCoordinadoraApi.GuideNumber), ("Created", FakeCoordinadoraApi.GuideNumber)],
            await world.ShipmentRowsAsync());
    }

    // Tarjeta 606: con una guía viva el pedido no se elimina; anulada la guía, sí.
    [Fact]
    public async Task AnOrderWithALiveGuideIsNotDeletableUntilTheGuideIsCancelled()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        var orderRoute = $"/api/v1/tenants/{world.TenantId}/orders/{world.OrderId}";
        await EnsureSuccessAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));
        var version = (await ReadAsync(await world.Client.GetAsync(orderRoute, ct))).GetProperty("order").GetProperty("version").GetInt64();

        using var blockedRequest = new HttpRequestMessage(HttpMethod.Delete, orderRoute);
        blockedRequest.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        using var blocked = await world.Client.SendAsync(blockedRequest, ct);
        await ApiEvidence.WriteAsync("Orders_delete_con_guia_409.json", blockedRequest, null, blocked);

        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("quotations.order.not_deletable", await CodeOfAsync(blocked));

        world.Coordinadora.On(FakeCoordinadoraApi.CancelGuide, _ => Task.FromResult(FakeCoordinadoraApi.GuideCancelled()));
        await EnsureSuccessAsync(await world.Client.PostAsync($"{world.ShipmentRoute}/cancel", null, ct));
        using var request = new HttpRequestMessage(HttpMethod.Delete, orderRoute);
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        using var deleted = await world.Client.SendAsync(request, ct);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [Fact]
    public async Task ARejectedQuoteKeepsCoordinadorasTextAndTheCredentialsOutOfTheFailureLog()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        world.Coordinadora.On(
            FakeCoordinadoraApi.Quote,
            _ => Task.FromResult(FakeCoordinadoraApi.JsonRpcError(13, $"{RecipientText}: coordinadora-apikey-sentinel")));

        var response = await world.Client.PostAsync($"{world.ShipmentRoute}/quote", null, ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(CoordinadoraErrorCodes.CarrierRejected, await CodeOfAsync(response));
        var logged = await ScalarAsync<string>(
            world.ConnectionString,
            "SELECT coalesce(string_agg(message || ' ' || detail, ' '), '') FROM platform.request_failures WHERE error_code = @code",
            ("code", CoordinadoraErrorCodes.CarrierRejected));
        Assert.Contains("rejected the quote (13)", logged, StringComparison.Ordinal);
        Assert.DoesNotContain(RecipientText, logged, StringComparison.Ordinal);
        Assert.DoesNotContain("coordinadora-apikey-sentinel", logged, StringComparison.Ordinal);
    }

    private const string RecipientText = "Ana Gomez 3001234567 no coincide";

    // El mensaje «Guia no anulable» es inventado: Coordinadora no ha entregado sus respuestas de rechazo para anular.
    [Fact]
    public async Task ARejectedCancellationIs422AndTheGuideStaysCreated()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        var created = await ReadAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));
        world.Coordinadora.On(
            FakeCoordinadoraApi.CancelGuide, _ => Task.FromResult(FakeCoordinadoraApi.JsonRpcError(7, $"Guia no anulable: {RecipientText}")));

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{world.ShipmentRoute}/cancel");
        var response = await world.Client.SendAsync(request, ct);
        await ApiEvidence.WriteAsync("Coordinadora_anular_guia_rechazada_422.json", request, null, response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(CoordinadoraErrorCodes.ShipmentCancelRejected, await CodeOfAsync(response));
        Assert.Equal([("Created", (string?)FakeCoordinadoraApi.GuideNumber)], await world.ShipmentRowsAsync());
        Assert.Equal(0, await CancellationAuditsAsync(world, created.GetProperty("id").GetGuid()));

        // El texto de un rechazo puede repetir datos del destinatario: no puede quedar en platform.request_failures, que guarda el mensaje
        // y el ToString() de la excepción (lo mismo que imprime el log).
        var logged = await ScalarAsync<string>(
            world.ConnectionString,
            "SELECT coalesce(string_agg(message || ' ' || detail, ' '), '') FROM platform.request_failures WHERE error_code = @code",
            ("code", CoordinadoraErrorCodes.ShipmentCancelRejected));
        Assert.Contains("Coordinadora", logged, StringComparison.Ordinal);
        Assert.DoesNotContain(RecipientText, logged, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACancellationWithoutAnswerIs503AndCanBeRetried()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        var created = await ReadAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));
        world.Coordinadora.On(
            FakeCoordinadoraApi.CancelGuide, _ => Task.FromResult(FakeCoordinadoraApi.Text(HttpStatusCode.ServiceUnavailable, "upstream down")));

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{world.ShipmentRoute}/cancel");
        var response = await world.Client.SendAsync(request, ct);
        await ApiEvidence.WriteAsync("Coordinadora_anular_guia_sin_respuesta_503.json", request, null, response);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(CoordinadoraErrorCodes.Unavailable, await CodeOfAsync(response));
        Assert.Equal(1, world.Coordinadora.CallsTo(FakeCoordinadoraApi.CancelGuide));
        Assert.Equal([("Created", (string?)FakeCoordinadoraApi.GuideNumber)], await world.ShipmentRowsAsync());
        Assert.Equal(0, await CancellationAuditsAsync(world, created.GetProperty("id").GetGuid()));

        // La persona vuelve a intentar: nada se reintentó solo.
        world.Coordinadora.On(FakeCoordinadoraApi.CancelGuide, _ => Task.FromResult(FakeCoordinadoraApi.GuideCancelled()));
        var retried = await ReadAsync(await world.Client.PostAsync($"{world.ShipmentRoute}/cancel", null, ct));
        Assert.Equal("Cancelled", retried.GetProperty("status").GetString());
        Assert.Equal(2, world.Coordinadora.CallsTo(FakeCoordinadoraApi.CancelGuide));
    }

    [Fact]
    public async Task ACancellationIsSavedEvenIfTheRequestIsAborted()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        await EnsureSuccessAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.Coordinadora.On(FakeCoordinadoraApi.CancelGuide, async _ =>
        {
            received.SetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
            return FakeCoordinadoraApi.GuideCancelled();
        });
        using var screen = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var request = world.Client.PostAsync($"{world.ShipmentRoute}/cancel", null, screen.Token);
        await received.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        // Cancelar el token del cliente aborta el request en el servidor antes de volver; el cliente de TestServer, en cambio, no falla hasta
        // que el servidor termina, así que la respuesta de Coordinadora se suelta antes de esperar la excepción.
        await screen.CancelAsync();
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

        var rows = await world.ShipmentRowsAsync();
        for (var attempt = 0; attempt < 100 && rows.Single().Status != "Cancelled"; attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
            rows = await world.ShipmentRowsAsync();
        }

        Assert.Equal([("Cancelled", (string?)FakeCoordinadoraApi.GuideNumber)], rows);
    }

    [Fact]
    public async Task TwoSimultaneousCancellationsCallCoordinadoraOnce()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        var created = await ReadAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.Coordinadora.On(FakeCoordinadoraApi.CancelGuide, async _ =>
        {
            await release.Task.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
            return FakeCoordinadoraApi.GuideCancelled();
        });

        var first = world.Client.PostAsync($"{world.ShipmentRoute}/cancel", null, ct);
        var second = world.Client.PostAsync($"{world.ShipmentRoute}/cancel", null, ct);
        // Se suelta la respuesta cuando la segunda petición ya está donde va a quedar: esperando el candado del pedido, o llamando también.
        for (var attempt = 0;
            attempt < 200 && world.Coordinadora.CallsTo(FakeCoordinadoraApi.CancelGuide) < 2 && await WaitingLocksAsync(world) == 0;
            attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), ct);
        }

        release.SetResult();
        HttpResponseMessage[] responses = [await first, await second];

        // La segunda responde como cualquier /cancel posterior: ya no hay guía viva.
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.NotFound], responses.Select(response => response.StatusCode).Order());
        Assert.Equal(
            CoordinadoraErrorCodes.ShipmentNotFound,
            await CodeOfAsync(responses.Single(response => response.StatusCode == HttpStatusCode.NotFound)));
        Assert.Equal(1, world.Coordinadora.CallsTo(FakeCoordinadoraApi.CancelGuide));
        Assert.Equal(1, await CancellationAuditsAsync(world, created.GetProperty("id").GetGuid()));
        Assert.Equal([("Cancelled", (string?)FakeCoordinadoraApi.GuideNumber)], await world.ShipmentRowsAsync());
    }

    private static Task<long> WaitingLocksAsync(CoordinadoraShipmentWorld world) =>
        ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted");

    private static Task<long> CancellationAuditsAsync(CoordinadoraShipmentWorld world, Guid shipmentId) =>
        ScalarAsync<long>(
            world.ConnectionString,
            "SELECT count(*) FROM audit.entries WHERE action = 'coordinadora.shipment.cancelled' AND resource_id = @id",
            ("id", shipmentId.ToString()));

    [Fact]
    public async Task A5xxLeavesTheGuideUnknownWithoutResendingAndResolveExistsCreatesIt()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        world.Coordinadora.On(
            FakeCoordinadoraApi.CreateGuide, _ => Task.FromResult(FakeCoordinadoraApi.Text(HttpStatusCode.ServiceUnavailable, "upstream down")));

        var unknown = await ReadAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));
        var again = await ReadAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));

        Assert.Equal("Unknown", unknown.GetProperty("status").GetString());
        Assert.Equal("Unknown", again.GetProperty("status").GetString());
        Assert.Equal(1, world.Coordinadora.CallsTo(FakeCoordinadoraApi.CreateGuide));

        var resolved = await ReadAsync(await world.Client.PostAsJsonAsync(
            $"{world.ShipmentRoute}/resolve", new { outcome = "exists", guideNumber = "98765432109" }, ct));
        Assert.Equal("Created", resolved.GetProperty("status").GetString());
        Assert.Equal("98765432109", resolved.GetProperty("guideNumber").GetString());
        Assert.Equal([("Created", (string?)"98765432109")], await world.ShipmentRowsAsync());
        Assert.Equal(1, world.Coordinadora.CallsTo(FakeCoordinadoraApi.CreateGuide));
    }

    // Un 5xx con un error JSON-RPC no es un rechazo: el servidor pudo fallar después de crear (y cobrar) la guía. Unknown, pedido retenido, una llamada.
    [Fact]
    public async Task AServerErrorWithAJsonRpcErrorLeavesTheGuideUnknownAndDoesNotResend()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        world.Coordinadora.On(
            FakeCoordinadoraApi.CreateGuide, _ => Task.FromResult(FakeCoordinadoraApi.JsonRpcError(-32603, "Internal error", HttpStatusCode.InternalServerError)));

        var first = await ReadAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));
        var second = await ReadAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));

        Assert.Equal("Unknown", first.GetProperty("status").GetString());
        Assert.Equal("Unknown", second.GetProperty("status").GetString());
        Assert.Equal(first.GetProperty("id").GetGuid(), second.GetProperty("id").GetGuid());
        Assert.Equal(1, world.Coordinadora.CallsTo(FakeCoordinadoraApi.CreateGuide));
        Assert.Equal([("Unknown", (string?)null)], await world.ShipmentRowsAsync());
    }

    [Fact]
    public async Task ATimeoutLeavesTheGuideUnknownAndResolveMissingFreesTheOrder()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        // Lo que lanza HttpClient cuando vence su Timeout: TaskCanceledException sin que el token de quien llama esté cancelado.
        world.Coordinadora.On(FakeCoordinadoraApi.CreateGuide, _ => throw new TaskCanceledException("timeout"));

        var unknown = await ReadAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));
        Assert.Equal("Unknown", unknown.GetProperty("status").GetString());

        var missing = await ReadAsync(await world.Client.PostAsJsonAsync($"{world.ShipmentRoute}/resolve", new { outcome = "missing" }, ct));
        Assert.Equal("Failed", missing.GetProperty("status").GetString());

        // Liberado: el siguiente POST arma una fila nueva y sí llama.
        world.Coordinadora.On(FakeCoordinadoraApi.CreateGuide, _ => Task.FromResult(FakeCoordinadoraApi.GuideCreated(FakeCoordinadoraApi.GuideNumber)));
        var created = await ReadAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));
        Assert.Equal("Created", created.GetProperty("status").GetString());
        Assert.Equal(2, world.Coordinadora.CallsTo(FakeCoordinadoraApi.CreateGuide));
        Assert.Equal([("Failed", (string?)null), ("Created", FakeCoordinadoraApi.GuideNumber)], await world.ShipmentRowsAsync());
    }

    [Fact]
    public async Task TwoSimultaneousPostsLeaveASingleGuide()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.Coordinadora.On(FakeCoordinadoraApi.CreateGuide, async _ =>
        {
            // Coordinadora tarda: la segunda petición llega mientras la primera espera la respuesta.
            await release.Task.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
            return FakeCoordinadoraApi.GuideCreated(FakeCoordinadoraApi.GuideNumber);
        });

        var first = world.Client.PostAsync(world.ShipmentRoute, null, ct);
        var second = world.Client.PostAsync(world.ShipmentRoute, null, ct);
        var settled = await Task.WhenAny(first, second);
        var early = await ReadAsync(await settled);
        release.SetResult();
        var late = await ReadAsync(await (settled == first ? second : first));

        // La que esperó el candado vio la fila Pending en camino y la devolvió tal cual, sin llamar.
        Assert.Equal("Pending", early.GetProperty("status").GetString());
        Assert.Equal("Created", late.GetProperty("status").GetString());
        Assert.Equal(early.GetProperty("id").GetGuid(), late.GetProperty("id").GetGuid());
        Assert.Equal(1, world.Coordinadora.CallsTo(FakeCoordinadoraApi.CreateGuide));
        Assert.Single(await world.ShipmentRowsAsync());
    }

    [Fact]
    public async Task TheLiveIndexRejectsASecondLiveGuideAsAlreadyExists()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        await EnsureSuccessAsync(await world.Client.PostAsync(world.ShipmentRoute, null, ct));

        // Saltando el candado del handler: otra fila viva del mismo pedido la frena IX_shipments_tenant_order_live, traducido por nombre.
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var row = CoordinadoraShipment.PendingFor(
            Guid.CreateVersion7(), world.TenantId, world.ConnectionId, world.OrderId, "{}", 1m, 1, world.Tenant.OwnerUserId, DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<ICoordinadoraShipmentRepository>().Add(row);
        var conflict = await Assert.ThrowsAsync<BuildingBlocks.Application.ResourceConflictException>(
            () => scope.ServiceProvider.GetRequiredService<ICoordinadoraUnitOfWork>().SaveChangesAsync(ct));

        Assert.Equal(CoordinadoraErrorCodes.ShipmentAlreadyExists, conflict.Code);
        Assert.Single(await world.ShipmentRowsAsync());
    }

    [Fact]
    public async Task AnOrderThatIsNotReadyAnswers422WithEveryMissingCodeAndNoCall()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync(configure: false);
        var ct = TestContext.Current.CancellationToken;

        var response = await world.Client.PostAsync(world.ShipmentRoute, null, ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(CoordinadoraErrorCodes.ShipmentNotReady, await CodeOfAsync(response));
        var body = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct);
        var codes = body.GetProperty("details").GetProperty("missing").EnumerateArray().Select(item => item.GetProperty("code").GetString()).ToList();
        // La conexión existe; lo que falta es configurarla (nadie abrió la pantalla, así que no hay fila de settings): connection_missing
        // mandaría a conectar una cuenta que ya está conectada.
        Assert.Equal(["sender_incomplete", "package_defaults_missing"], codes);
        Assert.Empty(world.Coordinadora.Calls);
        Assert.Empty(await world.ShipmentRowsAsync());
    }

    // El recaudo nace apagado y ninguna prueba lo prende salvo ésta: sólo en la base del contenedor y sin llamar a Coordinadora. Con el recaudo
    // prendido y un pedido contraentrega no hay forma conocida de `recaudos[]`: no se arma la guía (collect_on_delivery_unsupported).
    [Fact]
    public async Task ACashOnDeliveryOrderWithCollectOnIs422NotReadyAndNothingIsSent()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync(collectOnDelivery: true, cashOnDelivery: true);
        var ct = TestContext.Current.CancellationToken;

        var response = await world.Client.PostAsync(world.ShipmentRoute, null, ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(CoordinadoraErrorCodes.ShipmentNotReady, await CodeOfAsync(response));
        var body = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct);
        var codes = body.GetProperty("details").GetProperty("missing").EnumerateArray().Select(item => item.GetProperty("code").GetString()).ToList();
        Assert.Equal(["collect_on_delivery_unsupported"], codes);
        Assert.Empty(world.Coordinadora.Calls);
        Assert.Empty(await world.ShipmentRowsAsync());
    }

    [Fact]
    public async Task ThePreviewOfACashOnDeliveryOrderWithCollectOnIsNotReady()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync(collectOnDelivery: true, cashOnDelivery: true);
        var ct = TestContext.Current.CancellationToken;

        var preview = await ReadAsync(await world.Client.GetAsync($"{world.ShipmentRoute}/preview", ct));

        Assert.False(preview.GetProperty("ready").GetBoolean(), preview.ToString());
        var codes = preview.GetProperty("missing").EnumerateArray().Select(item => item.GetProperty("code").GetString()).ToList();
        Assert.Equal(["collect_on_delivery_unsupported"], codes);
        Assert.Empty(world.Coordinadora.Calls);
    }

    [Fact]
    public async Task AnotherTenantsRouteIs403AndAForeignOrderInTheOwnRouteIs404()
    {
        await using var world = await CoordinadoraShipmentWorld.ArrangeAsync();
        var ct = TestContext.Current.CancellationToken;
        var other = await RegisterTenantAsync(world.Factory);
        await EnableCoordinadoraAsync(world.ConnectionString, other.TenantId);
        await LinkCoordinadoraConnectionAsync(world.Factory, other.TenantId);
        using var outsider = CreateClient(world.Factory, other.OwnerUserId, other.TenantId, ManagerPermissions);

        // Ruta del tenant del pedido con el contexto del otro: el handler frena por tenant (403, nunca 404).
        var foreignRoute = await outsider.PostAsync(world.ShipmentRoute, null, ct);
        Assert.Equal(HttpStatusCode.Forbidden, foreignRoute.StatusCode);
        Assert.Equal(CoordinadoraTestCodes.Denied, await CodeOfAsync(foreignRoute));

        // Ruta propia con el pedido del otro tenant: el mismo 404 que un pedido que no existe (no confirma que exista en otro tenant).
        var foreignOrder = await outsider.PostAsync($"/api/v1/tenants/{other.TenantId}/orders/{world.OrderId}/coordinadora-shipment", null, ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignOrder.StatusCode);
        Assert.Equal("order.order.not_found", await CodeOfAsync(foreignOrder));

        Assert.Empty(world.Coordinadora.Calls);
        Assert.Empty(await world.ShipmentRowsAsync());
    }
}
