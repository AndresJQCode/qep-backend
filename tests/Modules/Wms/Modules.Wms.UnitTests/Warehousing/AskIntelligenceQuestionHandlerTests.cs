using BuildingBlocks.Application;
using FluentValidation;
using Modules.Wms.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.UnitTests.IntelligenceAiWorld;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación asistida por IA) §6.8: preguntarle al analista de la bodega.</summary>
public sealed class AskIntelligenceQuestionHandlerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<IntelligenceAnswerDto> HandleAsync(
        IntelligenceAiWorld world, RelocationSnapshotLoaderTests.FakeStores stores, string? question) =>
        new AskIntelligenceQuestionHandler(
                world,
                world.Authorization(),
                world.Caller(),
                world.Warehouses(),
                new RelocationSnapshotLoader(stores, stores, stores),
                world.Runner(),
                world,
                new AskIntelligenceQuestionValidator())
            .HandleAsync(new AskIntelligenceQuestionCommand(Tenant, WarehouseKey, question), Ct);

    private static IntelligenceAiWorld World() =>
        new() { Result = Ok("""{"answer":["El pasillo A1 concentra el recorrido."],"evidence":[],"suggestedAction":null}""") };

    [Fact]
    public async Task TheOrderIsPermissionValidatorWarehouseMemberAvailabilityLayout()
    {
        var noLayout = Stores();
        noLayout.Layout = new LayoutDto(0, null, []);

        var denied = World();
        denied.Denied = true;
        await Assert.ThrowsAsync<RequestForbiddenException>(() => HandleAsync(denied, noLayout, " "));
        Assert.Equal(["authorize wms.intelligence.read"], denied.Log);

        var blank = World();
        blank.WarehouseExists = false;
        await Assert.ThrowsAsync<ValidationException>(() => HandleAsync(blank, noLayout, " "));
        Assert.Equal(["authorize wms.intelligence.read"], blank.Log);

        var off = World();
        off.Availability = new(false, "no_provider_key");
        var unavailable = await Assert.ThrowsAsync<WmsDomainException>(() => HandleAsync(off, noLayout, "¿Qué pasa?"));
        Assert.Equal("wms.intelligence.ai_unavailable", unavailable.Code);
        Assert.Equal(["authorize wms.intelligence.read", "warehouse", "member", "describe"], off.Log);

        var available = World();
        var error = await Assert.ThrowsAsync<WmsDomainException>(() => HandleAsync(available, noLayout, "¿Qué pasa?"));
        Assert.Equal("wms.relocation.no_layout", error.Code);
        Assert.DoesNotContain("analyze", available.Log);
    }

    [Fact]
    public async Task TheQuestionTravelsAndIsStoredRedactedAndNoProfileIsNeeded()
    {
        var world = World();

        var dto = await HandleAsync(
            world, Stores(withProfile: false), "Escríbele a ana.perez@example.com o al 310 456 7890 sobre A1");

        const string Redacted = "Escríbele a [correo omitido] o al [número omitido] sobre A1";
        var ask = Assert.Single(world.Asks);
        Assert.Equal(
            ("wms.intelligence.question", IntelligenceAiPrompts.Question, Redacted, IntelligenceAiSchemas.Question),
            (ask.Purpose, ask.Instructions, ask.Question, ask.OutputSchemaJson));
        Assert.DoesNotContain("ana.perez", ask.InputJson, StringComparison.Ordinal);
        var row = Assert.Single(world.Rows);
        Assert.Equal((IntelligenceAiKind.Question, Redacted), (row.Kind, row.Question));
        Assert.Equal(row.Id, dto.AiRequestId);
        Assert.Null(dto.SuggestedAction);
    }
}
