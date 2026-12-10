using System.Text.RegularExpressions;
using BuildingBlocks.Application;
using Modules.Wms.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.UnitTests.IntelligenceAiWorld;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación asistida por IA) §6.8: explicar una propuesta sin cambiarla.</summary>
public sealed class ExplainRelocationProposalHandlerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<RelocationExplanationDto> HandleAsync(IntelligenceAiWorld world, Guid proposalId)
    {
        var stores = Stores();
        return new ExplainRelocationProposalHandler(
                world,
                world.Authorization(),
                world.Caller(),
                world.Warehouses(),
                world,
                stores,
                stores,
                world.Composer(stores),
                world.Runner(),
                world)
            .HandleAsync(new ExplainRelocationProposalCommand(Tenant, WarehouseKey, proposalId), Ct);
    }

    private static IntelligenceAiWorld World() =>
        new() { Result = Ok("""{"paragraphs":["Acerca lo que más rota al muelle."]}""") };

    [Fact]
    public async Task TheOrderIsPermissionWarehouseMemberProposalAvailability()
    {
        var denied = World();
        denied.Denied = true;
        await Assert.ThrowsAsync<RequestForbiddenException>(() => HandleAsync(denied, Guid.CreateVersion7()));
        Assert.Equal(["authorize wms.intelligence.read"], denied.Log);

        var foreign = World();
        foreign.WarehouseExists = false;
        await Assert.ThrowsAsync<RequestForbiddenException>(() => HandleAsync(foreign, Guid.CreateVersion7()));
        Assert.Equal(["authorize wms.intelligence.read", "warehouse"], foreign.Log);

        // La propuesta que no es de la bodega es 404 aunque la IA esté apagada.
        var unknown = World();
        unknown.Availability = new(false, "module_off");
        var missing = await Assert.ThrowsAsync<ResourceNotFoundException>(() => HandleAsync(unknown, Guid.CreateVersion7()));
        Assert.Equal("wms.relocation.proposal_not_found", missing.Code);
        Assert.Equal(["authorize wms.intelligence.read", "warehouse", "member", "proposal"], unknown.Log);

        var off = World();
        off.Availability = new(false, "module_off");
        var proposal = off.Draft();
        var error = await Assert.ThrowsAsync<WmsDomainException>(() => HandleAsync(off, proposal.Id));
        Assert.Equal("wms.intelligence.ai_unavailable", error.Code);
        Assert.Empty(off.Rows);
    }

    [Fact]
    public async Task TheAskCarriesTheProposalAndTheRowNamesItWithoutChangingIt()
    {
        var world = World();
        var proposal = world.Draft();

        var dto = await HandleAsync(world, proposal.Id);

        var ask = Assert.Single(world.Asks);
        Assert.Equal(
            ("wms.relocation.explanation", IntelligenceAiPrompts.Explanation, (string?)null, IntelligenceAiSchemas.Explanation),
            (ask.Purpose, ask.Instructions, ask.Question, ask.OutputSchemaJson));
        Assert.Contains("\"proposal\"", ask.InputJson, StringComparison.Ordinal);
        Assert.Contains("\"layoutVersion\":4", ask.InputJson, StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex("[0-9a-f]{8}-[0-9a-f]{4}", RegexOptions.IgnoreCase), ask.InputJson);
        var row = Assert.Single(world.Rows);
        Assert.Equal((IntelligenceAiKind.Explanation, (Guid?)proposal.Id), (row.Kind, row.ProposalId));
        Assert.Equal(row.Id, dto.AiRequestId);
        Assert.Equal(["Acerca lo que más rota al muelle."], dto.Paragraphs);
        Assert.Equal(["RelocationProposal", "Layout", "OperatingProfile"], dto.Sources.Select(source => source.Kind));
        Assert.Null(proposal.AiExplanation);
        Assert.Equal(RelocationProposalStatus.Draft, proposal.Status);
    }
}
