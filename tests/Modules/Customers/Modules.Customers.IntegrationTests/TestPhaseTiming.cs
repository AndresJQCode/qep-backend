using System.Diagnostics;

namespace Modules.Customers.IntegrationTests;

/// <summary>
/// Mide cuanto tarda cada fase de una prueba de integracion (clon de la base, arranque del host, cierre del
/// host, borrado de la base) para saber que parte del tiempo es infraestructura y cual es la prueba.
/// No hace nada salvo que <c>QEP_TEST_PHASE_TIMING=1</c>. Cada medicion es una linea
/// <c>fase=&lt;fase&gt; ms=&lt;n&gt; prueba=&lt;nombre&gt;</c> en los mensajes de diagnostico de xUnit.
/// </summary>
internal static class TestPhaseTiming
{
    private static readonly bool Enabled =
        Environment.GetEnvironmentVariable("QEP_TEST_PHASE_TIMING") == "1";

    public static IDisposable Measure(string phase) =>
        Enabled ? new Scope(phase) : NoopScope.Instance;

    private sealed class NoopScope : IDisposable
    {
        public static readonly NoopScope Instance = new();

        public void Dispose()
        {
        }
    }

    private sealed class Scope(string phase) : IDisposable
    {
        private readonly long _start = Stopwatch.GetTimestamp();

        public void Dispose()
        {
            var ms = (long)Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
            var context = TestContext.Current;
            var test = context.Test?.TestDisplayName ?? "-";
            context.SendDiagnosticMessage($"fase={phase} ms={ms} prueba={test}");
        }
    }
}
