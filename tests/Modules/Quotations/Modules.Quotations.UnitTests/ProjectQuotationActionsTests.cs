using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// <c>allowedActions[]</c> (spec 2026-12-15 §2): lo calcula el backend para que la pantalla no repita reglas de estado y de
/// quién llama. Un valor de <c>ProjectQuotationAction</c> viaja por nombre.
/// </summary>
public sealed class ProjectQuotationActionsTests
{
    private static readonly MemberId Lead = new(Guid.CreateVersion7());
    private static readonly MemberId Estimator = new(Guid.CreateVersion7());
    private static readonly Guid Development = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    public static TheoryData<string, bool, bool, string[]> Cases => new()
    {
        { "estimating", true, false, ["Update", "EditScope", "SubmitScope", "Void", "Comment", "Duplicate"] },
        { "estimating", false, true, ["EditScope", "SubmitScope", "Comment"] },
        { "estimating", false, false, ["Comment"] },
        { "pricing", true, false, ["Update", "ReturnToEstimation", "Void", "Comment", "SavePricing", "MarkReady", "EditClientView", "Duplicate"] },
        { "pricing", false, true, ["Comment"] },
        { "ready", true, false, ["Update", "ReturnToEstimation", "Void", "Comment", "SavePricing", "EditClientView", "ExportPdf", "Approve", "Send", "Duplicate"] },
        { "ready", false, true, ["Comment"] },
        { "sent", true, false, ["Update", "Void", "Comment", "ExportPdf", "Approve", "Send", "Duplicate"] },
        { "approved", true, false, ["Comment", "ExportPdf", "Duplicate"] },
        { "voided", true, true, ["Comment", "Duplicate"] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void ActionsFollowStageStatusAndCaller(string state, bool canManage, bool isEstimator, string[] expected) =>
        Assert.Equal(expected, ProjectQuotationActions.For(InState(state), canManage, isEstimator));

    // Aprobar a mano (spec 2026-12-15 de aprobación): lo ofrece quien gestiona en «lista» y en enviada, y en ningún otro estado.
    [Theory]
    [InlineData("ready", true, true)]
    [InlineData("sent", true, true)]
    [InlineData("ready", false, false)]
    [InlineData("sent", false, false)]
    [InlineData("pricing", true, false)]
    [InlineData("estimating", true, false)]
    [InlineData("approved", true, false)]
    [InlineData("voided", true, false)]
    public void ApproveIsOfferedInReadyAndSentToWhoManages(string state, bool canManage, bool offered) =>
        Assert.Equal(offered, ProjectQuotationActions.For(InState(state), canManage, isEstimator: false).Contains("Approve"));

    // Enviar por correo (spec 2026-12-15 de envío): quien gestiona, en «lista», sin enviar o enviada (reenviar). Editar y anular una
    // enviada también se ofrecen: el dominio ya los admite y cierran el enlace.
    [Theory]
    [InlineData("ready", true, true)]
    [InlineData("sent", true, true)]
    [InlineData("ready", false, false)]
    [InlineData("sent", false, false)]
    [InlineData("pricing", true, false)]
    [InlineData("estimating", true, false)]
    [InlineData("approved", true, false)]
    [InlineData("voided", true, false)]
    public void SendIsOfferedInReadyAndSentToWhoManages(string state, bool canManage, bool offered) =>
        Assert.Equal(offered, ProjectQuotationActions.For(InState(state), canManage, isEstimator: false).Contains("Send"));

    [Fact]
    public void UpdateAndVoidAreOfferedInSentToWhoManages()
    {
        var actions = ProjectQuotationActions.For(InState("sent"), canManage: true, isEstimator: false);

        Assert.Contains("Update", actions);
        Assert.Contains("Void", actions);
        Assert.DoesNotContain("Update", ProjectQuotationActions.For(InState("sent"), canManage: false, isEstimator: false));
        Assert.DoesNotContain("Void", ProjectQuotationActions.For(InState("approved"), canManage: true, isEstimator: false));
    }

    // El dominio exige la etapa «lista» (stage_invalid): una enviada que volvió a otra etapa no ofrece aprobar.
    [Fact]
    public void ApproveIsNotOfferedForASentQuotationOutsideReady()
    {
        var quotation = InState("sent");
        typeof(Quotation).GetProperty(nameof(Quotation.ProjectStage))!.SetValue(quotation, ProjectQuotationStage.Pricing);

        Assert.DoesNotContain("Approve", ProjectQuotationActions.For(quotation, canManage: true, isEstimator: false));
    }

    private static Quotation InState(string state)
    {
        var quotation = Quotation.CreateProjectPlan(
            QuotationId.New(), Guid.CreateVersion7(), "QUO-2026-0001", Guid.CreateVersion7(), Lead,
            new ProjectPlanHeader("Portal", "Pedido", Estimator.Value, null), "COP", false, [], Lead, Now);
        if (state is "pricing" or "ready" or "sent" or "approved")
        {
            quotation.ReplaceProjectPlanScope(
                ProjectPlanScope.Create(
                    [], [new ProjectPlanItem(Guid.CreateVersion7(), "Ítem", null, [new ProjectPlanEstimate(Development, 2m)])],
                    string.Empty, string.Empty),
                Estimator,
                Now);
            quotation.SubmitProjectScope(Estimator, Now);
        }

        // Lo que ninguna ruta de esta rebanada alcanza (enviada y aprobada las escriben las rebanadas 5 y 6) se siembra como lo
        // materializa EF, por la propiedad.
        if (state is "ready" or "sent" or "approved")
        {
            typeof(Quotation).GetProperty(nameof(Quotation.ProjectPlan))!.SetValue(
                quotation, quotation.ProjectPlan! with { Stage = ProjectQuotationStage.Ready });
            typeof(Quotation).GetProperty(nameof(Quotation.ProjectStage))!.SetValue(quotation, ProjectQuotationStage.Ready);
        }

        if (state is "sent" or "approved")
        {
            typeof(Quotation).GetProperty(nameof(Quotation.Status))!.SetValue(
                quotation, state == "sent" ? QuotationStatus.Sent : QuotationStatus.Approved);
        }

        if (state == "voided")
        {
            quotation.Void(Lead, Now);
        }

        return quotation;
    }
}
