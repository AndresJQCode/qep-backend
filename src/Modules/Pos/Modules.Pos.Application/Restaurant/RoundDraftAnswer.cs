using System.Text.Json;
using BuildingBlocks.Domain;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Application.Restaurant;

/// <summary>Lo que contestó el modelo, ya con la forma y los valores comprobados y las refs convertidas en variantes.</summary>
internal sealed record RoundDraftProposal(
    IReadOnlyList<ProposedItem> Items,
    IReadOnlyList<ProposedQuestion> Questions,
    IReadOnlyList<RoundDraftUnmatchedDto> Unmatched)
{
    /// <summary>Las variantes que hay que comprobar contra el catálogo.</summary>
    public IReadOnlyCollection<Guid> VariantIds { get; } =
    [
        .. Items.Select(item => item.VariantId).OfType<Guid>()
            .Concat(Questions.SelectMany(question => question.VariantIds))
            .Distinct(),
    ];
}

/// <param name="VariantId">Nulo si la referencia no estaba en el menú que se mandó.</param>
internal sealed record ProposedItem(Guid? VariantId, string Text, decimal Quantity, string? Note);

internal sealed record ProposedQuestion(IReadOnlyList<Guid> VariantIds, string Text, decimal Quantity, string? Note);

/// <summary>
/// Spec 980: la respuesta del modelo se vuelve borrador en dos pasos, y <c>null</c> en cualquiera es una respuesta que no se puede usar.
/// Nada que el cliente haya pedido se descarta en silencio: lo que no se resuelve queda en <c>unmatched</c>.
/// </summary>
internal static class RoundDraftAnswer
{
    /// <summary>Cuántas opciones ofrece como máximo una pregunta; el prompt lo pide y aquí se cumple.</summary>
    private const int MaxQuestionOptions = 8;

    /// <summary>La forma y los valores; las refs pasan a VariantId con el mapa de esta llamada. No toca el catálogo.</summary>
    public static RoundDraftProposal? TryRead(string json, IReadOnlyDictionary<string, Guid> refs)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(refs);
        try
        {
            using var document = JsonDocument.Parse(json);
            return Read(document.RootElement, refs);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // InvalidOperationException: un string con un escape UTF-16 que no forma un carácter.
            return null;
        }
    }

    /// <summary>Lo que se le muestra al mesero.</summary>
    /// <param name="sellable">Nombre por variante, sólo de las que hoy se venden.</param>
    public static RoundDraftDto? TryResolve(RoundDraftProposal proposal, IReadOnlyDictionary<Guid, string> sellable)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        ArgumentNullException.ThrowIfNull(sellable);
        var items = new List<RoundDraftItemDto>();
        var questions = new List<RoundDraftQuestionDto>();
        var unmatched = new List<RoundDraftUnmatchedDto>(proposal.Unmatched);

        foreach (var item in proposal.Items)
        {
            if (item.VariantId is { } variantId && sellable.TryGetValue(variantId, out var name))
            {
                if (!Add(items, new RoundDraftItemDto(variantId, name, item.Quantity, item.Note)))
                {
                    return null;
                }
            }
            else if (item.Text.Length == 0)
            {
                // Sin el texto, el mesero no sabría qué resolver.
                return null;
            }
            else
            {
                unmatched.Add(new RoundDraftUnmatchedDto(item.Text, item.Quantity));
            }
        }

        foreach (var question in proposal.Questions)
        {
            var options = question.VariantIds
                .Where(sellable.ContainsKey)
                .Take(MaxQuestionOptions)
                .Select(variantId => new RoundDraftOptionDto(variantId, sellable[variantId]))
                .ToList();
            if (options.Count > 1)
            {
                questions.Add(new RoundDraftQuestionDto(question.Text, question.Quantity, question.Note, options));
            }
            else if (options is [var only])
            {
                if (!Add(items, new RoundDraftItemDto(only.VariantId, only.ProductName, question.Quantity, question.Note)))
                {
                    return null;
                }
            }
            else
            {
                unmatched.Add(new RoundDraftUnmatchedDto(question.Text, question.Quantity));
            }
        }

        return new RoundDraftDto(items, questions, unmatched);
    }

    // El mismo plato con la misma nota se suma en el primero; false si la suma ya no cabe en una comanda.
    private static bool Add(List<RoundDraftItemDto> items, RoundDraftItemDto item)
    {
        var index = items.FindIndex(existing =>
            existing.VariantId == item.VariantId && string.Equals(existing.Note, item.Note, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            items.Add(item);
            return true;
        }

        var quantity = items[index].Quantity + item.Quantity;
        items[index] = items[index] with { Quantity = quantity };
        return quantity <= PosLimits.MaxQuantity;
    }

    private static RoundDraftProposal? Read(JsonElement root, IReadOnlyDictionary<string, Guid> refs)
    {
        if (root.ValueKind != JsonValueKind.Object
            || ArrayOf(root, "items") is not { } rawItems
            || ArrayOf(root, "questions") is not { } rawQuestions
            || ArrayOf(root, "unmatched") is not { } rawUnmatched
            || rawItems.GetArrayLength() + rawQuestions.GetArrayLength() + rawUnmatched.GetArrayLength() > PosLimits.MaxLines)
        {
            return null;
        }

        var items = new List<ProposedItem>();
        foreach (var element in rawItems.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object
                || Text(element, "text") is not { } text
                || StringOf(element, "ref") is not { } reference
                || Quantity(element) is not { } quantity
                || !TryNote(element, out var note))
            {
                return null;
            }

            // Cantidad 0: el cliente lo quitó.
            if (quantity > 0)
            {
                items.Add(new ProposedItem(
                    refs.TryGetValue(reference, out var variantId) ? variantId : null, text, quantity, note));
            }
        }

        var questions = new List<ProposedQuestion>();
        foreach (var element in rawQuestions.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object
                || Text(element, "text") is not { Length: > 0 } text
                || Variants(element, refs) is not { } variants
                || Quantity(element) is not { } quantity
                || !TryNote(element, out var note))
            {
                return null;
            }

            if (quantity > 0)
            {
                questions.Add(new ProposedQuestion(variants, text, quantity, note));
            }
        }

        var unmatched = new List<RoundDraftUnmatchedDto>();
        foreach (var element in rawUnmatched.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object
                || Text(element, "text") is not { Length: > 0 } text
                || Quantity(element) is not { } quantity)
            {
                return null;
            }

            if (quantity > 0)
            {
                unmatched.Add(new RoundDraftUnmatchedDto(text, quantity));
            }
        }

        return new RoundDraftProposal(items, questions, unmatched);
    }

    private static JsonElement? ArrayOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value : null;

    private static string? StringOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // Lo dicho, en una línea y recortado a la vista.
    private static string? Text(JsonElement element, string name) =>
        StringOf(element, name) is { } value
            ? SnapshotText.Fit(OneLine(value), RestaurantLimits.DraftTextMaxLength)
            : null;

    // La nota es obligatoria en la forma, pero puede ser null; en blanco es lo mismo.
    private static bool TryNote(JsonElement element, out string? note)
    {
        note = null;
        if (!element.TryGetProperty("note", out var value) || value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
        {
            return false;
        }

        if (value.ValueKind == JsonValueKind.String && OneLine(value.GetString()!) is { Length: > 0 } text)
        {
            note = SnapshotText.Fit(text, RestaurantLimits.ItemNoteMaxLength);
        }

        return true;
    }

    private static string OneLine(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // Los mismos topes de una comanda (POST /rounds); el 0 lo decide quien llama.
    private static decimal? Quantity(JsonElement element) =>
        element.TryGetProperty("quantity", out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetDecimal(out var quantity)
        && quantity is >= 0 and <= PosLimits.MaxQuantity
        && PosLimits.HasValidScale(quantity)
            ? quantity
            : null;

    // Las opciones conocidas, sin repetir; null si la forma no es una lista de textos.
    private static List<Guid>? Variants(JsonElement element, IReadOnlyDictionary<string, Guid> refs)
    {
        if (ArrayOf(element, "refs") is not { } array)
        {
            return null;
        }

        var variants = new List<Guid>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            if (refs.TryGetValue(item.GetString()!, out var variantId) && !variants.Contains(variantId))
            {
                variants.Add(variantId);
            }
        }

        return variants;
    }
}
