using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>Las acciones que la pantalla puede ofrecer. Viajan por nombre (el diccionario lo tiene el frontend, D-8).</summary>
public enum ProjectQuotationAction
{
    Update,
    EditScope,
    SubmitScope,
    ReturnToEstimation,
    Void,
    Comment
}

/// <summary>
/// <c>allowedActions[]</c> (spec 2026-12-15 §2): lo calcula el backend para que la pantalla no repita las reglas de estado, etapa y
/// quién llama, y no ofrezca un botón que el servidor va a rechazar. Una acción se ofrece aunque falte algo para completarla:
/// <c>missing[]</c> dice qué, y el servidor revalida al ejecutarla.
/// </summary>
internal static class ProjectQuotationActions
{
    public static IReadOnlyList<string> For(Quotation quotation, bool canManage, bool isEstimator)
    {
        var draft = quotation.Status == QuotationStatus.Draft;
        var stage = quotation.ProjectStage;
        var actions = new List<ProjectQuotationAction>();
        if (canManage && draft)
        {
            actions.Add(ProjectQuotationAction.Update);
        }

        if ((canManage || isEstimator) && draft && stage == ProjectQuotationStage.Estimating)
        {
            actions.Add(ProjectQuotationAction.EditScope);
            actions.Add(ProjectQuotationAction.SubmitScope);
        }

        if (canManage && draft && stage is ProjectQuotationStage.Pricing or ProjectQuotationStage.Ready)
        {
            actions.Add(ProjectQuotationAction.ReturnToEstimation);
        }

        if (canManage && draft)
        {
            actions.Add(ProjectQuotationAction.Void);
        }

        // Comentar es de cualquier lector y en cualquier estado (D-14).
        actions.Add(ProjectQuotationAction.Comment);
        return [.. actions.Select(action => action.ToString())];
    }
}
