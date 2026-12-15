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
        { "estimating", true, false, ["Update", "EditScope", "SubmitScope", "Void", "Comment"] },
        { "estimating", false, true, ["EditScope", "SubmitScope", "Comment"] },
        { "estimating", false, false, ["Comment"] },
        { "pricing", true, false, ["Update", "ReturnToEstimation", "Void", "Comment"] },
        { "pricing", false, true, ["Comment"] },
        { "voided", true, true, ["Comment"] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void ActionsFollowStageStatusAndCaller(string state, bool canManage, bool isEstimator, string[] expected)
    {
        var quotation = Quotation.CreateProjectPlan(
            QuotationId.New(), Guid.CreateVersion7(), "QUO-2026-0001", Guid.CreateVersion7(), Lead,
            new ProjectPlanHeader("Portal", "Pedido", Estimator.Value, null), "COP", false, [], Lead, Now);
        if (state == "pricing")
        {
            quotation.ReplaceProjectPlanScope(
                ProjectPlanScope.Create(
                    [], [new ProjectPlanItem(Guid.CreateVersion7(), "Ítem", null, [new ProjectPlanEstimate(Development, 2m)])],
                    string.Empty, string.Empty),
                Estimator,
                Now);
            quotation.SubmitProjectScope(Estimator, Now);
        }

        if (state == "voided")
        {
            quotation.Void(Lead, Now);
        }

        Assert.Equal(expected, ProjectQuotationActions.For(quotation, canManage, isEstimator));
    }
}
