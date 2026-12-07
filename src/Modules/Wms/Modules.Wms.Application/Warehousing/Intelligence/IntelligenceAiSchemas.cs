namespace Modules.Wms.Application;

/// <summary>
/// Spec 2026-12-07 (reubicación asistida por IA) §6.4. Sólo las palabras clave que aceptan los dos proveedores en modo estricto (sin
/// <c>minimum</c>, <c>maxLength</c> ni <c>maxItems</c>): el proveedor garantiza la forma y <see cref="IntelligenceAiAnswers"/>, los
/// valores (DV-18). Los enums repiten los del dominio; <c>IntelligenceAiSchemasTests</c> los amarra.
/// </summary>
internal static class IntelligenceAiSchemas
{
    private const string Params =
        """
        "objective":{"type":"string","enum":["LessTravel","Ergonomics","Balance"],"description":"Qué busca la reubicación."},"scope":{"type":"string","enum":["ClassA","ClassAB","All"],"description":"Qué clases de rotación entran."},"maxMoves":{"type":"integer","description":"Cuántos movimientos como máximo, de 1 a 200."},"rules":{"type":"object","properties":{"comfortLevelsOnly":{"type":"boolean","description":"Sólo destinos en niveles cómodos."},"sameAisleOnly":{"type":"boolean","description":"Sólo destinos en el mismo pasillo."}},"required":["comfortLevelsOnly","sameAisleOnly"],"additionalProperties":false}
        """;

    private const string Evidence =
        """
        "evidence":{"type":"array","description":"Hasta 8 id de facts en los que te apoyas, por ejemplo f3.","items":{"type":"string"}}
        """;

    public const string Recommendation =
        "{\"type\":\"object\",\"properties\":{" + Params + ","
        + "\"explanation\":{\"type\":\"array\",\"description\":\"De 1 a 5 párrafos de texto plano, de máximo 800 caracteres.\","
        + "\"items\":{\"type\":\"string\"}}," + Evidence + "},"
        + "\"required\":[\"objective\",\"scope\",\"maxMoves\",\"rules\",\"explanation\",\"evidence\"],\"additionalProperties\":false}";

    public const string Explanation =
        """
        {"type":"object","properties":{"paragraphs":{"type":"array","description":"De 1 a 5 párrafos de texto plano, de máximo 800 caracteres.","items":{"type":"string"}}},"required":["paragraphs"],"additionalProperties":false}
        """;

    public const string Question =
        "{\"type\":\"object\",\"properties\":{"
        + "\"answer\":{\"type\":\"array\",\"description\":\"De 1 a 6 párrafos de texto plano, de máximo 800 caracteres.\","
        + "\"items\":{\"type\":\"string\"}}," + Evidence + ","
        + "\"suggestedAction\":{\"type\":[\"object\",\"null\"],"
        + "\"description\":\"Parámetros de una reubicación que valga la pena revisar, o null.\",\"properties\":{" + Params + "},"
        + "\"required\":[\"objective\",\"scope\",\"maxMoves\",\"rules\"],\"additionalProperties\":false}},"
        + "\"required\":[\"answer\",\"evidence\",\"suggestedAction\"],\"additionalProperties\":false}";
}
