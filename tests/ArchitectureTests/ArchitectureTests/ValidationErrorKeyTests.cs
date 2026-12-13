using Api;
using FluentValidation;

namespace ArchitectureTests;

/// <summary>
/// <c>ApiExceptionHandler</c> ya baja a camelCase las claves del mapa <c>errors</c> del 422, así que un
/// <c>OverridePropertyName</c> que sólo cambia mayúsculas sobra. Esta guarda lo detecta en los validadores reales.
/// </summary>
public sealed class ValidationErrorKeyTests
{
    [Theory]
    [InlineData("SenderName as senderName", true)]
    [InlineData("SenderName as sender", false)]
    [InlineData("SenderName without override", false)]
    [InlineData("Q as q", false)]
    [InlineData("the model itself as text", false)]
    [InlineData("Data.Name as name", false)]
    [InlineData("each Lines as lines", true)]
    [InlineData("Project as PROJECT", false)]
    public void TheGuardFlagsOnlyOverridesThatChangeNothingOverHttp(string rule, bool redundant)
    {
        var declared = Assert.Single(Toy(rule).CreateDescriptor().Rules);

        Assert.Equal(redundant, RedundantOverride.Applies(typeof(ToyModel), declared));
    }

    private static InlineValidator<ToyModel> Toy(string rule)
    {
        var validator = new InlineValidator<ToyModel>();

        switch (rule)
        {
            case "SenderName as senderName":
                validator.RuleFor(model => model.SenderName).NotEmpty().OverridePropertyName("senderName");
                break;
            case "SenderName as sender":
                validator.RuleFor(model => model.SenderName).NotEmpty().OverridePropertyName("sender");
                break;
            case "SenderName without override":
                validator.RuleFor(model => model.SenderName).NotEmpty();
                break;
            case "Q as q":
                validator.RuleFor(model => model.Q).NotEmpty().OverridePropertyName("q");
                break;
            case "the model itself as text":
                validator.RuleFor(model => model).NotNull().OverridePropertyName("text");
                break;
            case "Data.Name as name":
                validator.RuleFor(model => model.Data.Name).NotEmpty().OverridePropertyName("name");
                break;
            case "each Lines as lines":
                validator.RuleForEach(model => model.Lines).NotEmpty().OverridePropertyName("lines");
                break;
            case "Project as PROJECT":
                validator.RuleFor(model => model.Project).NotEmpty().OverridePropertyName("PROJECT");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(rule), rule, "Unknown toy rule.");
        }

        return validator;
    }

    private sealed record ToyData(string Name);

    private sealed record ToyModel(string SenderName, string Q, string Project, ToyData Data, IReadOnlyList<string> Lines);
}

/// <summary>
/// Un override es redundante cuando FluentValidation deduce un nombre por defecto para la regla, el override es distinto y
/// ambos dan la misma clave HTTP. Un override idéntico al nombre por defecto no se puede ver: no cambia nada observable.
/// </summary>
internal static class RedundantOverride
{
    public static string? DefaultName(Type model, IValidationRule rule) =>
        ValidatorOptions.Global.PropertyNameResolver(model, rule.Member, rule.Expression);

    public static bool Applies(Type model, IValidationRule rule)
    {
        var byDefault = DefaultName(model, rule);

        return !string.IsNullOrEmpty(byDefault)
            && rule.PropertyName is { } declared
            && !string.Equals(declared, byDefault, StringComparison.Ordinal)
            && string.Equals(
                ErrorKeyCasing.ToCamelCasePath(declared),
                ErrorKeyCasing.ToCamelCasePath(byDefault),
                StringComparison.Ordinal);
    }
}
