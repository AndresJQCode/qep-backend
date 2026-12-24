using System.Diagnostics;
using System.Text.Json;
using BuildingBlocks.Application.Pdf;
using BuildingBlocks.Infrastructure.Pdf;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure.Pdf;
using Qep.Testing;
using static Modules.Projects.UnitTests.PreInvoicePdfSamples;

namespace Modules.Projects.UnitTests;

/// <summary>
/// La plantilla <c>pre-invoice.typ</c> no la compila <c>dotnet build</c>: es un recurso embebido que viaja como texto a <c>qcode-pdf</c>.
/// Aquí los documentos salen del mapper, el renderer es el real y lo que se compila con el <c>typst</c> local es el mismo
/// <c>source</c> y <c>data</c> que habrían llegado al servicio. Mismo enfoque que <c>PurchaseOrderTemplateTests</c>. El pie y la marca de
/// agua van en la página y no salen en el texto extraído: se miran en el PNG.
/// </summary>
public sealed class ProjectPreInvoiceTemplateTests
{
    private const string Voided = "Esta prefactura está anulada y no es válida.";

    [Fact]
    public async Task TheMilestonePreInvoiceCompilesAndSaysItHasNoFiscalValue()
    {
        var text = await CompiledTextAsync(Document(Milestone()));

        foreach (var expected in new[]
        {
            "Prefactura", "Documento sin valor fiscal", "US$ 4.570.000,00", "Verde Esencial S.A.S.", "NIT 900.123.456-1",
            "Bancolombia", "100-USD",
        })
        {
            Assert.Contains(expected, text, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("Retenc", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Horas", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TheHoursPreInvoiceCompilesWithItsAdvance()
    {
        var text = await CompiledTextAsync(Document(HoursWithAdvance()));

        foreach (var expected in new[]
        {
            "$ 5.760.000,00", "-$ 2.000.000,00", "-$ 166.666,67", "-$ 1.833.333,33", "$ 3.760.000,00",
            "IVA 19 %", "$ 59.533,33", "$ 3.819.533,33", "WEB-4 Talleres", "1:30",
        })
        {
            Assert.Contains(expected, text, StringComparison.Ordinal);
        }

        // Los rótulos de los totales salen en mayúsculas (`rotulo`): se comparan sin distinguirlas.
        Assert.Contains("Anticipo descontado", text, StringComparison.OrdinalIgnoreCase);

        var many = HoursWithAdvance();
        many = many with
        {
            Detail = many.Detail with
            {
                Lines = [.. Enumerable.Range(1, 300).Select(index => Line($"Historia {index}", 30, 19, 47_500m))],
            },
        };
        Assert.Contains("Historia 300", await CompiledTextAsync(Document(many)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutAnAccountTheBlockIsNotPrinted()
    {
        var with = await CompiledTextAsync(Document(Milestone()));
        var without = await CompiledTextAsync(Document(Milestone() with { Account = null }));

        Assert.Contains("Transfiere a", with, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Transfiere a", without, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Bancolombia", without, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AVoidedPreInvoiceSaysSo()
    {
        var voided = await CompiledTextAsync(Document(Milestone() with { Status = ProjectPreInvoiceStatus.Voided }));
        var current = await CompiledTextAsync(Document(Milestone()));

        Assert.Contains(Voided, voided, StringComparison.Ordinal);
        Assert.DoesNotContain(Voided, current, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TypstSyntaxInTheDataIsPrintedAsText()
    {
        const string Customer = "Cliente #let x = 1 *bold* $a$ @ref <tag> #pagebreak()";
        const string Concept = "Concepto #let x = 1 *bold* $a$ @ref <tag> #pagebreak()";
        const string Title = "Título #let x = 1 *bold* $a$ @ref <tag> #pagebreak()";
        var source = Hours(
            [Line(Title, 90, 19, 142_500m)],
            Charge("Executed", Concept, 142_500m, 142_500m, 0m, 27_075m, 169_575m),
            [new ProjectChargeTaxDto(19, 142_500m, 27_075m)]) with
        {
            Customer = new ProjectPreInvoiceDocumentParty(Customer, null, null),
        };
        var document = Document(source);

        var text = await CompiledTextAsync(document);

        foreach (var expected in new[] { Customer, Concept, $"WEB-4 {Title}" })
        {
            Assert.Contains(expected, text, StringComparison.Ordinal);
        }

        var request = await CapturedRequestAsync(document);
        var code = string.Join('\n', request.GetProperty("source").GetString()!.Split('\n')
            .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        Assert.DoesNotContain("eval(", code, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheLogoTravelsAsAnAsset()
    {
        // Un PNG de 1×1: lo mínimo que typst acepta como imagen.
        var png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");
        var document = ProjectPreInvoicePdfMapper.Map(Milestone(), new ProjectsPdfLogo("logo.png", png));

        var request = await CapturedRequestAsync(document);

        Assert.Equal(Convert.ToBase64String(png), request.GetProperty("assets").GetProperty("logo.png").GetString());
        var logo = request.GetProperty("data").GetProperty("logo");
        Assert.Equal("fileName", Assert.Single(logo.EnumerateObject()).Name);
        await CompiledTextAsync(document);

        var without = await CapturedRequestAsync(Document(Milestone()));
        Assert.False(without.TryGetProperty("assets", out _));
    }

    [Fact]
    public async Task TheFileIsNamedAfterTheNumber()
    {
        var handler = QCodePdfStubHandler.Returning();

        var file = await Renderer(handler).RenderAsync(Document(Milestone()), TestContext.Current.CancellationToken);

        Assert.Equal("Prefactura-7.pdf", file.FileName);
        Assert.Equal("Prefactura-7.pdf", handler.Last.Json().GetProperty("filename").GetString());
    }

    // ------------------------------------------------------------------ el request real

    private static ProjectPreInvoicePdfDocument Document(ProjectPreInvoiceDocumentSource source) => ProjectPreInvoicePdfMapper.Map(source);

    private static ProjectPreInvoicePdfRenderer Renderer(QCodePdfStubHandler handler) =>
        new(new StubProjectsPdfGateway(new QCodePdfClient(new SingleClientFactory(handler), NullLogger<QCodePdfClient>.Instance)));

    private static async Task<JsonElement> CapturedRequestAsync(ProjectPreInvoicePdfDocument document)
    {
        var handler = QCodePdfStubHandler.Returning();
        await Renderer(handler).RenderAsync(document, TestContext.Current.CancellationToken);
        return handler.Last.Json();
    }

    /// <summary>El puerto de salida sobre el cliente compartido real; el destino y la clave los pone el adaptador de Bootstrapper.</summary>
    private sealed class StubProjectsPdfGateway(IQCodePdfClient client) : IProjectsPdfGateway
    {
        public Task<byte[]> RenderAsync(
            string source, object data, string fileName, ProjectsPdfLogo? logo, CancellationToken cancellationToken) =>
            client.RenderAsync(
                new QCodePdfRequest(
                    new QCodePdfTarget("https://pdf.projects.test", "clave-de-prueba", TimeSpan.FromSeconds(10)),
                    "projects.pre_invoice.pdf_render_failed",
                    source,
                    data,
                    fileName,
                    logo is null ? null : [new QCodePdfAsset(logo.FileName, logo.Content)]),
                cancellationToken);
    }

    // ------------------------------------------------------------------ compilación y texto

    // Recorre el contenido que produce la plantilla hasta el texto: el PDF lleva el texto comprimido.
    private const string PlainText = """
        #let plano(c) = {
          if type(c) == str { return c }
          if type(c) != content { return "" }
          if c.func() == linebreak { return "\n" }
          let campos = c.fields()
          if "text" in campos and type(campos.text) == str { return campos.text }
          let partes = ()
          for (_, valor) in campos {
            if type(valor) == content { partes.push(plano(valor)) }
            else if type(valor) == array {
              for elemento in valor { if type(elemento) == content { partes.push(plano(elemento)) } }
            }
          }
          if partes.len() == 0 { "" } else { partes.join(" ") }
        }
        #metadata(plano(include "pre-invoice.typ")) <texto>
        """;

    /// <summary>Compila el PDF y devuelve el texto que imprime la plantilla, con lo que el renderer habría mandado al servicio.</summary>
    private static async Task<string> CompiledTextAsync(ProjectPreInvoicePdfDocument document)
    {
        var typst = RequireTypst();
        var request = await CapturedRequestAsync(document);

        // El layout de `qcode-pdf`: la plantilla, su `data.json` y `assets/` en el mismo directorio.
        var workspace = Directory.CreateTempSubdirectory("qep-typst");
        try
        {
            var token = TestContext.Current.CancellationToken;
            await File.WriteAllTextAsync(Path.Combine(workspace.FullName, "pre-invoice.typ"), request.GetProperty("source").GetString(), token);
            await File.WriteAllTextAsync(Path.Combine(workspace.FullName, "data.json"), request.GetProperty("data").GetRawText(), token);
            await File.WriteAllTextAsync(Path.Combine(workspace.FullName, "texto.typ"), PlainText, token);
            if (request.TryGetProperty("assets", out var assets))
            {
                var folder = workspace.CreateSubdirectory("assets");
                foreach (var asset in assets.EnumerateObject())
                {
                    await File.WriteAllBytesAsync(Path.Combine(folder.FullName, asset.Name), asset.Value.GetBytesFromBase64(), token);
                }
            }

            var (compiled, _, errors) = await RunAsync(
                typst, workspace.FullName, ["compile", "--input", "data=data.json", "pre-invoice.typ", "pre-invoice.pdf"]);
            Assert.True(compiled == 0, $"typst no pudo compilar la plantilla:\n{errors}");

            var (queried, output, diagnostics) = await RunAsync(
                typst, workspace.FullName, ["query", "--input", "data=data.json", "texto.typ", "<texto>", "--field", "value", "--one"]);
            Assert.True(queried == 0, $"typst no pudo leer el texto de la plantilla:\n{diagnostics}");
            return JsonSerializer.Deserialize<string>(output)!;
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    private static string RequireTypst()
    {
        var typst = FindTypst();
        if (typst is null)
        {
            // En CI la ausencia del binario no puede ser un skip: sería el mismo agujero con otra forma, y en verde.
            Assert.SkipWhen(
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")),
                "`typst` no está en PATH ni en TYPST_BIN. Instálalo para ejercer esta prueba: https://github.com/typst/typst/releases");
            Assert.Fail("`typst` tiene que estar instalado en CI para compilar la plantilla.");
        }

        return typst!;
    }

    private static async Task<(int ExitCode, string Output, string Diagnostics)> RunAsync(
        string executable, string workingDirectory, string[] arguments)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"No se pudo iniciar {executable}.");
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var diagnostics = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, await output, await diagnostics);
    }

    // `TYPST_BIN` es la misma variable que el `Dockerfile` de `qcode-pdf` le fija al servicio.
    private static string? FindTypst()
    {
        var configured = Environment.GetEnvironmentVariable("TYPST_BIN");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            return configured;
        }

        var name = OperatingSystem.IsWindows() ? "typst.exe" : "typst";
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Join(directory.Trim(), name))
            .FirstOrDefault(File.Exists);
    }
}
