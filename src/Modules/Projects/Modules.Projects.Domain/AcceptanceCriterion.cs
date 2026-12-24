namespace Modules.Projects.Domain;

/// <summary>Criterio de aceptación (<c>AcceptanceCriterion</c>): condición con casilla que una historia debe cumplir. Hijo de
/// <see cref="ProjectStory"/>, que reemplaza la lista entera en cada edición.</summary>
public sealed class AcceptanceCriterion
{
    public const int TextMaxLength = 500;

    private AcceptanceCriterion()
    {
        Text = string.Empty;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid StoryId { get; private set; }

    /// <summary>Desde 1, en el orden en que se dibuja.</summary>
    public int Position { get; private set; }

    public string Text { get; private set; }

    public bool Done { get; private set; }

    internal static AcceptanceCriterion Create(Guid tenantId, Guid storyId, string text, bool done, int position) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            StoryId = storyId,
            Position = position,
            Text = Normalize(text),
            Done = done,
        };

    /// <summary>Aplica los valores nuevos; devuelve si algo cambió.</summary>
    internal bool Place(string text, bool done, int position)
    {
        var normalized = Normalize(text);
        var changed = Text != normalized || Done != done || Position != position;
        Text = normalized;
        Done = done;
        Position = position;
        return changed;
    }

    /// <summary>La red del dominio: el 422 con campo lo da antes el validador de Application.</summary>
    private static string Normalize(string text)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length is 0 or > TextMaxLength)
        {
            throw new ArgumentException($"A criterion has 1 to {TextMaxLength} characters.", nameof(text));
        }

        return trimmed;
    }
}
