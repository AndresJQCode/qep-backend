namespace Modules.Wms.Application;

/// <summary>
/// Spec 2026-12-07 (reubicación asistida por IA) §6.4: las instrucciones fijas de cada propósito. Son contrato de prompt (cambiarlas
/// cambia lo que contesta el modelo) y texto del código: nada de una persona ni de la bodega entra aquí. El puerto de Ai les antepone su
/// preámbulo.
/// </summary>
internal static class IntelligenceAiPrompts
{
    public const string RecommendationPurpose = "wms.relocation.recommendation";
    public const string ExplanationPurpose = "wms.relocation.explanation";
    public const string QuestionPurpose = "wms.intelligence.question";

    private const string Common =
        " No ejecutas ni apruebas nada: el motor de reglas calcula la propuesta y una persona decide. "
        + "No inventes cifras, códigos ni hechos que no estén en los datos.";

    public const string Recommendation =
        "Los datos son el resumen de una bodega: indicadores en facts, cada uno con su id, y en catalog los valores permitidos. "
        + "Recomienda cómo reubicar el inventario: elige objective, scope, maxMoves y rules dentro de catalog, explica en párrafos "
        + "cortos por qué, y cita en evidence los id de los facts en que te apoyas." + Common;

    public const string Explanation =
        "Los datos son una propuesta de reubicación ya calculada por el motor de reglas: sus parámetros, los indicadores before y after "
        + "y sus movimientos, donde rejection dice por qué uno no es válido. Explícala en párrafos cortos a quien la va a aprobar: qué "
        + "mueve, qué mejora y qué conviene revisar." + Common;

    public const string Question =
        "Los datos son el resumen de una bodega: indicadores en facts, cada uno con su id. Contesta la pregunta sólo con esos datos y "
        + "cita en evidence los id de los facts que uses. Contestas únicamente sobre la bodega: si preguntan otra cosa, o los datos no "
        + "alcanzan, dilo en un párrafo y deja suggestedAction en null. Propón en suggestedAction parámetros de reubicación, dentro de "
        + "catalog, sólo cuando ayuden; si no, deja suggestedAction en null." + Common;
}
