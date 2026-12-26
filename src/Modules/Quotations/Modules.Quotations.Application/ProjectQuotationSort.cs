namespace Modules.Quotations.Application;

/// <summary>El orden de la lista de cotizaciones de proyecto (spec 777). No tiene parámetro de sentido: cada valor trae el suyo.</summary>
public enum ProjectQuotationSort
{
    /// <summary>De la más nueva a la más vieja; desempata el número, de mayor a menor. Es el que se usa sin <c>sort</c>.</summary>
    Created,

    /// <summary>Fecha prometida ascendente, lo más urgente primero; las que no tienen, al final. Desempata el id.</summary>
    Promised,

    /// <summary>Vigencia ascendente, la que vence antes primero; las que no tienen, al final. Desempata el id.</summary>
    ValidUntil
}
