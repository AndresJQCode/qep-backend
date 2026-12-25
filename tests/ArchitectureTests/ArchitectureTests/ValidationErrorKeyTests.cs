using System.Reflection;
using Api;
using FluentValidation;
using FluentValidation.Validators;
using Microsoft.Extensions.DependencyInjection;

namespace ArchitectureTests;

/// <summary>
/// <c>ApiExceptionHandler</c> ya baja a camelCase las claves del mapa <c>errors</c> del 422, así que un
/// <c>OverridePropertyName</c> que sólo cambia mayúsculas sobra. Esta guarda lo detecta en los validadores reales.
/// </summary>
public sealed class ValidationErrorKeyTests
{
    private const string SnapshotFile = "ValidationErrorKeys.snapshot.txt";

    // El PropertyName de estos tres sale por la fila del Excel (ImportCustomers, ServiceContractsImportAnalyzer,
    // ProductImportAnalyzer), sin pasar por ApiExceptionHandler: la regla de redundancia no les aplica.
    private static readonly HashSet<string> ExcelRowValidators = new(StringComparer.Ordinal)
    {
        "ExcelCustomerRowRules",
        "ExcelServiceContractsRowRules",
        "ExcelProductRowRules",
    };

    // Validadores que ni el contenedor ni un validador padre alcanzan, construidos a mano.
    private static IEnumerable<IValidator> HandBuiltValidators() => [];

    // Validadores que no se recorren, cada uno con su motivo.
    private static readonly Dictionary<string, string> Excluded = new(StringComparer.Ordinal);

    [Fact]
    public async Task EveryValidatorRuleKeepsItsHttpKey()
    {
        var walk = await WalkAsync();
        var actual = walk.Rules
            .Select(reached => $"{reached.Root.FullName} | {reached.Path} | {HttpKey(reached)}")
            .Order(StringComparer.Ordinal)
            .ToArray();

        var snapshotPath = Path.Combine(RepositoryRoot(), "tests", "ArchitectureTests", "ArchitectureTests", SnapshotFile);
        var expected = File.Exists(snapshotPath)
            ? await File.ReadAllLinesAsync(snapshotPath, TestContext.Current.CancellationToken)
            : [];

        if (expected.SequenceEqual(actual, StringComparer.Ordinal))
        {
            return;
        }

        var actualPath = Path.Combine(AppContext.BaseDirectory, "ValidationErrorKeys.actual.txt");
        await File.WriteAllLinesAsync(actualPath, actual, TestContext.Current.CancellationToken);

        Assert.Fail(
            $"""
            Las claves del mapa `errors` no coinciden con {snapshotPath}.
            Las claves actuales quedaron en {actualPath}.
            Sólo en el snapshot:
            {string.Join(Environment.NewLine, expected.Except(actual).Take(30))}
            Sólo en el código:
            {string.Join(Environment.NewLine, actual.Except(expected).Take(30))}
            """);
    }

    [Fact]
    public async Task NoValidatorOverridesAPropertyNameOnlyToCamelCaseIt()
    {
        var walk = await WalkAsync();

        // Un validador hijo llega desde varios padres (Create y Update): se cuenta una vez por regla declarada, o sea el máximo
        // de reglas iguales que aparecen dentro de un mismo recorrido.
        var redundant = walk.Rules
            .Where(reached => !ExcelRowValidators.Contains(reached.Owner.Name))
            .Where(reached => RedundantOverride.Applies(reached.Model, reached.Rule))
            .GroupBy(reached => (
                Module: ModuleOf(reached.Owner),
                Owner: reached.Owner.Name,
                Model: reached.Model.Name,
                Default: RedundantOverride.DefaultName(reached.Model, reached.Rule),
                Override: reached.Rule.PropertyName))
            .SelectMany(group => Enumerable.Repeat(
                $"{group.Key.Module} | {group.Key.Owner} <{group.Key.Model}>: {group.Key.Default} → {group.Key.Override}",
                group.GroupBy(reached => (reached.Root, reached.Path)).Max(occurrence => occurrence.Count())))
            .Order(StringComparer.Ordinal)
            .ToArray();

        var perModule = redundant
            .GroupBy(line => line[..line.IndexOf(' ', StringComparison.Ordinal)])
            .Select(group => $"{group.Key}: {group.Count()}");

        Assert.True(
            redundant.Length == 0,
            $"""
            {redundant.Length} OverridePropertyName sólo pasan el nombre a camelCase, que ya hace ApiExceptionHandler. Quítalos.
            Por módulo: {string.Join(", ", perModule)}
            {string.Join(Environment.NewLine, redundant)}
            """);
    }

    [Fact]
    public async Task EveryReachableValidatorIsCoveredOrExcluded()
    {
        var walk = await WalkAsync();

        var missing = ValidatorTypes()
            .Where(type => !walk.Validators.Contains(type) && !Excluded.ContainsKey(type.Name))
            .Select(type => type.FullName)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            missing.Length == 0,
            "Validadores que el recorrido no alcanza: constrúyelos en HandBuiltValidators o exclúyelos con su motivo:"
            + Environment.NewLine + string.Join(Environment.NewLine, missing));
    }

    // Ancla contra el «pasa por vacía»: si el recorrido dejara de encontrar reglas, las otras tres no dirían nada.
    [Fact]
    public async Task TheWalkFindsTheKnownValidators()
    {
        var walk = await WalkAsync();
        var names = walk.Validators.Select(type => type.Name).ToHashSet(StringComparer.Ordinal);

        Assert.Contains("UpdateCoordinadoraSettingsValidator", names);
        Assert.Contains("ListInvoicingCallFailuresValidator", names);
        Assert.Contains(walk.Rules, reached => reached.Owner.Name == "CoordinadoraPackageInputValidator" && reached.Path != ".");
        Assert.True(walk.Rules.Count >= 2000, $"El recorrido sólo encontró {walk.Rules.Count} reglas.");
    }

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

    private static string HttpKey(ReachedRule reached)
    {
        var key = string.IsNullOrEmpty(reached.Rule.PropertyName)
            ? "<sin nombre>"
            : ErrorKeyCasing.ToCamelCasePath(reached.Rule.PropertyName);

        return reached.IsCollection ? key + "[]" : key;
    }

    // Los validadores públicos entran por el contenedor real (AddValidatorsFromAssembly…); los internos, por el padre que los anida.
    private static async Task<ValidatorWalk> WalkAsync()
    {
        var services = CompositionRootTests.BuildPlatformServices();
        var contracts = services
            .Select(descriptor => descriptor.ServiceType)
            .Where(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IValidator<>))
            .Distinct()
            .ToArray();

        var walk = new ValidatorWalk();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var resolved = contracts
            .SelectMany(contract => scope.ServiceProvider.GetServices(contract))
            .Cast<IValidator>()
            .Concat(HandBuiltValidators())
            .DistinctBy(validator => validator.GetType());

        foreach (var validator in resolved)
        {
            walk.Visit(validator);
        }

        return walk;
    }

    private static Type[] ValidatorTypes() =>
        Directory
            .GetFiles(AppContext.BaseDirectory, "Modules.*.Application.dll")
            .Append(Path.Combine(AppContext.BaseDirectory, "Bootstrapper.dll"))
            .Select(Assembly.LoadFrom)
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsAbstract: false, IsInterface: false } && type.IsAssignableTo(typeof(IValidator)))
            .ToArray();

    private static string ModuleOf(Type validator) =>
        validator.Namespace?.Split('.') is ["Modules", var module, ..] ? module : validator.Namespace ?? "?";

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "BuildingBlocks")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException($"No se encontró la raíz del repositorio subiendo desde {AppContext.BaseDirectory}.");
    }

    /// <summary>Una regla alcanzada. <c>Owner</c> es el validador con nombre que la declara (el de <c>ChildRules</c> es anónimo y
    /// cuenta para quien lo escribe) y <c>Model</c> el tipo que valida esa regla.</summary>
    private sealed record ReachedRule(Type Root, string Path, Type Owner, Type Model, IValidationRule Rule, bool IsCollection);

    private sealed class ValidatorWalk
    {
        public List<ReachedRule> Rules { get; } = [];

        public HashSet<Type> Validators { get; } = [];

        public void Visit(IValidator root)
        {
            var type = root.GetType();
            Validators.Add(type);
            VisitRules(type, type, ".", ModelOf(type), root.CreateDescriptor().Rules);
        }

        private void VisitRules(Type root, Type owner, string path, Type model, IEnumerable<IValidationRule> rules)
        {
            foreach (var rule in rules)
            {
                var isCollection = rule.GetType().GetInterfaces()
                    .Any(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(ICollectionRule<,>));
                Rules.Add(new ReachedRule(root, path, owner, model, rule, isCollection));

                var step = string.IsNullOrEmpty(rule.PropertyName)
                    ? "<sin nombre>"
                    : ErrorKeyCasing.ToCamelCasePath(rule.PropertyName);
                var childPath = (path == "." ? string.Empty : path + " > ") + step + (isCollection ? "[]" : string.Empty);

                foreach (var component in rule.Components)
                {
                    if (component.Validator is not IChildValidatorAdaptor adaptor)
                    {
                        continue;
                    }

                    var child = ChildOf(adaptor);
                    var childType = child.GetType();
                    var anonymous = childType.Assembly == typeof(IValidator).Assembly;
                    // Un anidado de una base genérica llega cerrado; la cobertura compara contra la definición.
                    Validators.Add(childType.IsGenericType ? childType.GetGenericTypeDefinition() : childType);
                    VisitRules(
                        root,
                        anonymous ? owner : childType,
                        $"{childPath} {(anonymous ? "ChildRules" : childType.Name)}",
                        ModelOf(childType),
                        child.CreateDescriptor().Rules);
                }

                if (rule.DependentRules is { } dependent)
                {
                    VisitRules(root, owner, childPath + " dependent", model, dependent);
                }
            }
        }

        // Los validadores anidados del repo son instancias fijas: el adaptador los entrega con un contexto vacío del modelo padre.
        private static IValidator ChildOf(IChildValidatorAdaptor adaptor)
        {
            var getValidator = adaptor.GetType().GetMethod("GetValidator", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException($"{adaptor.GetType().Name} no expone GetValidator.");
            var parentContext = Activator.CreateInstance(
                typeof(ValidationContext<>).MakeGenericType(adaptor.GetType().GetGenericArguments()[0]), [null]);

            return getValidator.Invoke(adaptor, [parentContext, null]) as IValidator
                ?? throw new InvalidOperationException($"El adaptador de {adaptor.ValidatorType.Name} no entregó su validador.");
        }

        private static Type ModelOf(Type validator)
        {
            for (var type = validator; type is not null; type = type.BaseType)
            {
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(AbstractValidator<>))
                {
                    return type.GetGenericArguments()[0];
                }
            }

            throw new InvalidOperationException($"{validator.FullName} no hereda de AbstractValidator<T>.");
        }
    }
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
