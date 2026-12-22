using System.Reflection;
using Microsoft.Extensions.Hosting;

namespace ArchitectureTests;

/// <summary>
/// Tarjeta 594: todo worker periódico declara qué hace con las dos guardas de la empresa de un tenant (la eliminación pedida y el módulo
/// apagado), en <see cref="PeriodicWorkerGuardInventory"/>. La razón principal de la tarjeta es que no se pueda olvidar una guarda: un
/// periódico nuevo sin entrada rompe <see cref="EveryPeriodicWorkerDeclaresItsGuards"/>. Mira el IL de los ensamblados, no el texto del
/// código, así que un worker que arma su ciclo por otra vía también aparece.
/// </summary>
public sealed class PeriodicWorkerGuardInventoryTests
{
    private static readonly string[] OurAssemblyPatterns = ["Modules.*.dll", "Bootstrapper.dll", "BuildingBlocks.*.dll"];

    // Las respuestas que no dicen nada: un motivo así es el atajo que la tarjeta prohíbe.
    private static readonly string[] GenericReasons = ["no aplica", "n/a", "na", "no hace falta", "no la necesita", "no lo necesita", "no necesita"];

    private const int MinimumReasonLength = 25;

    private static readonly Lazy<Assembly[]> Assemblies = new(() =>
        [.. OurAssemblyPatterns
            .SelectMany(pattern => Directory.GetFiles(AppContext.BaseDirectory, pattern))
            .Select(Assembly.LoadFrom)]);

    // Un periódico empieza su ciclo llamando al ciclo común (PeriodicLoop) o, si escribe el suyo, creando un PeriodicTimer.
    private static bool StartsALoop(MethodBase callee) =>
        callee is ConstructorInfo { DeclaringType.FullName: "System.Threading.PeriodicTimer" } || CallsThePeriodicLoop(callee);

    private static bool CallsThePeriodicLoop(MethodBase callee) =>
        callee.Name == "RunAsync" && callee.DeclaringType?.FullName == "BuildingBlocks.Application.PeriodicLoop";

    [Fact]
    public void EveryPeriodicWorkerDeclaresItsGuards()
    {
        var periodic = Assemblies.Value
            .SelectMany(assembly => IlScanner.CallersOf(assembly, StartsALoop))
            .Select(method => TopLevel(method.DeclaringType!))
            .Where(type => typeof(BackgroundService).IsAssignableFrom(type) && !type.IsAbstract)
            .Select(type => type.FullName!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        var declared = PeriodicWorkerGuardInventory.Workers
            .Select(entry => entry.TypeFullName)
            .Order(StringComparer.Ordinal)
            .ToArray();

        // Falta una entrada: un periódico nuevo tiene que decir qué hace con las dos guardas. Sobra una: el worker se fue o dejó de ser periódico.
        Assert.Equal(declared, periodic);
    }

    [Fact]
    public void OnlyBackgroundServicesCallThePeriodicLoop()
    {
        var callers = Assemblies.Value.SelectMany(assembly => IlScanner.CallersOf(assembly, CallsThePeriodicLoop));

        // Un tipo que no es un worker (un helper, un servicio de otra clase) que arme su ciclo con PeriodicLoop no pasaría por el inventario.
        Assert.Empty(NotConcreteBackgroundServices(callers));
    }

    // La prueba de la prueba: un tipo que no es un BackgroundService y llama al ciclo común tiene que aparecer.
    [Fact]
    public void ACallerThatIsNotABackgroundServiceIsDetected()
    {
        var callers = new[] { typeof(FakeLoopCaller).GetMethod(nameof(FakeLoopCaller.Start))!, typeof(FakeLoopCaller.Nested).GetMethod("Call")! };

        Assert.Equal([typeof(FakeLoopCaller).FullName!], NotConcreteBackgroundServices(callers));
    }

    [Fact]
    public void EveryEntryIsStillAPeriodicWorker()
    {
        var entries = PeriodicWorkerGuardInventory.Workers.Select(entry => entry.TypeFullName).ToArray();

        Assert.Equal(entries.Length, entries.Distinct(StringComparer.Ordinal).Count());
        var notWorkers = entries
            .Where(name => FindType(name) is not { } type || !typeof(BackgroundService).IsAssignableFrom(type))
            .ToArray();
        Assert.Empty(notWorkers);
    }

    [Fact]
    public void EveryAppliedByTypeAsksForItsGuard()
    {
        var failures = new List<string>();
        foreach (var (worker, which, answer) in Answers().Where(answer => answer.Answer.Kind == GuardKind.AppliedBy))
        {
            if (string.IsNullOrWhiteSpace(answer.Asks) || answer.Types.Count == 0)
            {
                failures.Add($"{worker} ({which}): AppliedBy sin la pregunta o sin los tipos que la hacen.");
                continue;
            }

            foreach (var typeName in answer.Types)
            {
                if (FindType(typeName) is not { } type)
                {
                    failures.Add($"{worker} ({which}): el tipo {typeName} no existe.");
                }
                else if (!CalleesOf(type).Contains(answer.Asks, StringComparer.Ordinal))
                {
                    failures.Add($"{worker} ({which}): {typeName} no llama a {answer.Asks}.");
                }
            }
        }

        Assert.Empty(failures);
    }

    [Fact]
    public void EverySweepEntryUsesTenantSweep()
    {
        var sweepWorkers = Answers()
            .Where(answer => answer.Answer.Kind == GuardKind.Sweep)
            .Select(answer => answer.Worker)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var usingTheSweep = PeriodicWorkerGuardInventory.Workers
            .Where(entry => FindType(entry.TypeFullName) is { } type && CalleesOf(type).Contains("TenantSweep.RunAsync", StringComparer.Ordinal))
            .Select(entry => entry.TypeFullName)
            .Order(StringComparer.Ordinal)
            .ToArray();

        // Los dos sentidos: el que declara Sweep lo llama, y el que lo llama lo declara (si no, su guarda quedaría sin dueño).
        Assert.Equal(sweepWorkers, usingTheSweep);
    }

    [Fact]
    public void EveryExemptionAndGapSaysWhy()
    {
        var failures = new List<string>();
        foreach (var (worker, which, answer) in Answers().Where(answer => answer.Answer.Kind is GuardKind.NotNeeded or GuardKind.Gap))
        {
            var reason = answer.Reason.Trim();
            if (reason.Length < MinimumReasonLength || GenericReasons.Contains(reason.TrimEnd('.').ToLowerInvariant(), StringComparer.Ordinal))
            {
                failures.Add($"{worker} ({which}): el motivo está vacío o no dice nada: «{reason}».");
            }

            // Una brecha va con su tarjeta; una exención nunca es el cajón de una brecha.
            if (answer.Kind == GuardKind.Gap && !reason.Contains("https://trello.com/c/", StringComparison.Ordinal))
            {
                failures.Add($"{worker} ({which}): la brecha no lleva la URL de su tarjeta (https://trello.com/c/…).");
            }
        }

        Assert.Empty(failures);
    }

    // La lista de brechas está congelada: sólo puede encoger. Una brecha nueva no entra sin editar FrozenGaps, y arreglar una obliga a sacarla.
    [Fact]
    public void TheGapsOnlyShrink()
    {
        var gaps = Answers()
            .Where(answer => answer.Answer.Kind == GuardKind.Gap)
            .Select(answer => $"{answer.Worker}:{answer.Which}")
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(PeriodicWorkerGuardInventory.FrozenGaps.Order(StringComparer.Ordinal).ToArray(), gaps);
    }

    private static string[] NotConcreteBackgroundServices(IEnumerable<MethodBase> callers) =>
        [.. callers
            .Select(method => TopLevel(method.DeclaringType!))
            .Where(type => !typeof(BackgroundService).IsAssignableFrom(type) || type.IsAbstract)
            .Select(type => type.FullName!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];

    private static IEnumerable<(string Worker, string Which, GuardAnswer Answer)> Answers() =>
        PeriodicWorkerGuardInventory.Workers.SelectMany(entry => new[]
        {
            (entry.TypeFullName, "deletion", entry.Deletion),
            (entry.TypeFullName, "module", entry.Module),
        });

    private static Type TopLevel(Type type)
    {
        while (type.DeclaringType is { } declaring)
        {
            type = declaring;
        }

        return type;
    }

    private static Type? FindType(string fullName) =>
        Assemblies.Value
            .SelectMany(assembly => assembly.GetTypes())
            .SingleOrDefault(type => type.FullName == fullName);

    // «Tipo.Método» de todo lo que llama o crea el tipo, con sus tipos anidados (las máquinas de estado de los async y las clausuras).
    private static HashSet<string> CalleesOf(Type type) =>
        [.. IlScanner.MethodsOf(WithNested(type))
            .SelectMany(IlScanner.CalleesOf)
            .Select(callee => $"{callee.DeclaringType?.Name}.{callee.Name}")];

    private static IEnumerable<Type> WithNested(Type type)
    {
        yield return type;
        foreach (var nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic).SelectMany(WithNested))
        {
            yield return nested;
        }
    }
}

/// <summary>Un tipo de mentira que no es un <c>BackgroundService</c>: sus métodos hacen de «quien llama a <c>PeriodicLoop.RunAsync</c>».</summary>
internal sealed class FakeLoopCaller
{
    public static void Start()
    {
    }

    internal sealed class Nested
    {
        public static void Call()
        {
        }
    }
}
