namespace Modules.Quotations.Domain;

/// <summary>El tipo de una cotización (spec 2026-11-26 §5): se fija al crearla y no cambia. <see cref="Project"/> es la
/// cotización de proyecto con plan; sólo la crea <see cref="Quotation.CreateProjectPlan"/>. Se guarda como texto.</summary>
public enum QuotationKind
{
    Standard,
    Project
}
