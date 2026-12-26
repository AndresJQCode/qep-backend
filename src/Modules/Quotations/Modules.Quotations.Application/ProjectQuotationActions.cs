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
    Comment,
    SavePricing,
    MarkReady,
    EditClientView,
    ExportPdf,
    Approve,
    Send,
    Duplicate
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
        var sent = quotation.Status == QuotationStatus.Sent;
        var stage = quotation.ProjectStage;
        var actions = new List<ProjectQuotationAction>();
        // Editar y anular una enviada también se ofrecen (spec 2026-12-15 de envío): el dominio las admite y cierran el enlace.
        if (canManage && (draft || sent))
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

        if (canManage && (draft || sent))
        {
            actions.Add(ProjectQuotationAction.Void);
        }

        // Comentar es de cualquier lector y en cualquier estado (D-14).
        actions.Add(ProjectQuotationAction.Comment);

        // El precio es de quien gestiona (spec 2026-12-15 de precio): guardarlo y la vista del cliente en «precio» y «lista»; dejarla
        // lista sólo desde «precio»; el PDF cuando está disponible. Al final, para no mover el orden de las que ya existían.
        var pricing = stage is ProjectQuotationStage.Pricing or ProjectQuotationStage.Ready;
        if (canManage && draft && pricing)
        {
            actions.Add(ProjectQuotationAction.SavePricing);
        }

        if (canManage && draft && stage == ProjectQuotationStage.Pricing)
        {
            actions.Add(ProjectQuotationAction.MarkReady);
        }

        if (canManage && draft && pricing)
        {
            actions.Add(ProjectQuotationAction.EditClientView);
        }

        if (canManage && quotation.IsProjectPdfAvailable)
        {
            actions.Add(ProjectQuotationAction.ExportPdf);
        }

        // Aprobar a mano (spec 2026-12-15 de aprobación): quien gestiona, en «lista», sin enviar o enviada (el dominio exige la etapa). Al final del vocabulario.
        if (canManage && stage == ProjectQuotationStage.Ready && (draft || sent))
        {
            actions.Add(ProjectQuotationAction.Approve);
            // Enviar por correo, o reenviar (spec 2026-12-15 de envío): las mismas condiciones. Al final del vocabulario.
            actions.Add(ProjectQuotationAction.Send);
        }

        // Duplicar (spec 794): quien puede crear, en cualquier etapa y estado, también anulada. Al final del vocabulario.
        if (canManage)
        {
            actions.Add(ProjectQuotationAction.Duplicate);
        }

        return [.. actions.Select(action => action.ToString())];
    }
}
