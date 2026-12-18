using System.Diagnostics;
using System.Text.Json;
using BuildingBlocks.Infrastructure.Pdf;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Purchases.Application;
using Modules.Purchases.Infrastructure.Pdf;
using Modules.Tenancy.Application;
using Qep.Testing;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// El agujero que estas pruebas tapan: la plantilla <c>purchase-order.typ</c> **no la compila nadie** en el
/// camino de <c>dotnet build</c> ni de <c>dotnet test</c>. Es un recurso embebido que viaja como texto, así
/// que romperla —renombrar un campo del DTO, equivocarse en la sintaxis— deja el build verde y las pruebas
/// verdes, y falla recién en producción cuando alguien descarga el PDF: el servicio responde 400 y el caso de
/// uso tira <c>purchases.order.pdf_render_failed</c>. Mismo patrón que
/// <c>QuotationTemplateTests</c> de Quotations.
///
/// Los documentos se arman con <see cref="PurchaseOrderPdfMapper"/> desde un <see cref="PurchaseOrderDetailDto"/>
/// (el camino real: el mapper formatea, el renderer serializa) y todo lo que se verifica sale del **mismo
/// request** que <see cref="PurchaseOrderPdfRenderer"/> le manda a <c>qcode-pdf</c> —<c>source</c> y <c>data</c>
/// capturados de la llamada real sobre el handler falso—, no de una copia. Cada documento se compila con
/// <c>typst compile</c> pasando <c>--input data=data.json</c>, tal como lo lee la plantilla
/// (<c>json(sys.inputs.data)</c>).
/// </summary>
public sealed class PurchaseOrderTemplateTests
{
    private static readonly TimeZoneInfo Bogota = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");

    // ------------------------------------------------------------------ los cinco casos

    // Spec 2026-12-17 R4: la orden vinculada se imprime como el pedido del mayorista —«Vr. unitario» con IVA
    // y «Vr. total»— con unitario × cantidad = importe impreso y subtotal + IVA = total (7 × 10.000 al 19 %:
    // total 70.000, IVA extraído 11.176, subtotal sin IVA 58.824).
    [Fact]
    public async Task TheTemplateCompilesWithALinkedOrderAndPrintsTheVatIncludedColumns()
    {
        var document = Map(Detail(
            [Line(7m, 8403.36m, 58824m, unitPriceWithTax: 10000m, total: 70000m)],
            new PurchaseOrderTotalsDto(58824m, 11176m, 70000m),
            mode: PurchaseOrderModes.Linked));

        Assert.True(document.PricesIncludeTax);
        await AssertCompilesAsync(document);

        var text = await RenderedTextAsync(document);
        foreach (var expected in new[]
        {
            "Vr. unitario", "Vr. total", "$ 10.000", "$ 70.000", "$ 58.824", "$ 11.176", "19 %",
            "Valores con IVA incluido; el subtotal de abajo es sin IVA.",
        })
        {
            Assert.Contains(expected, text, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("Costo", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Subtotal", text, StringComparison.Ordinal);
    }

    // La orden externa (el costo lo pactó el proveedor, sin IVA) se imprime como antes: «Costo» y «Subtotal».
    [Fact]
    public async Task TheTemplateCompilesWithAnExternalOrderAndPrintsCostAndSubtotal()
    {
        var document = Map(Detail(
            [Line(2m, 100m, 200m)],
            new PurchaseOrderTotalsDto(200m, 38m, 238m)));

        Assert.False(document.PricesIncludeTax);
        await AssertCompilesAsync(document);

        var text = await RenderedTextAsync(document);
        foreach (var expected in new[] { "Costo", "Subtotal", "$ 100", "$ 200", "$ 38", "$ 238" })
        {
            Assert.Contains(expected, text, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("Vr. unitario", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Vr. total", text, StringComparison.Ordinal);
    }

    // Spec 2026-11-19: una orden vinculada que nació sin precio y todavía no se aprueba. El mapper imprime
    // «—» donde no hay monto (la plantilla no tiene otra cosa que imprimir: el texto ya viene formateado) y
    // no sale ningún símbolo de moneda en todo el documento.
    [Fact]
    public async Task TheTemplateCompilesWithoutPricesAndPrintsDashesInsteadOfAmounts()
    {
        var document = Map(Detail(
            [Line(2m, null, null)],
            null,
            showPrices: false,
            mode: PurchaseOrderModes.Linked));

        Assert.False(document.ShowsAmounts);
        Assert.False(document.PricesIncludeTax);
        await AssertCompilesAsync(document);

        var text = await RenderedTextAsync(document);
        Assert.Contains("—", text, StringComparison.Ordinal);
        Assert.Contains("2", text, StringComparison.Ordinal);
        Assert.Contains("19 %", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$", text, StringComparison.Ordinal);
    }

    // D-5: lo que confirmó el proveedor manda en la línea y la plantilla lo aclara bajo la tabla.
    [Fact]
    public async Task TheTemplateCompilesWithConfirmedValuesAndNotesThem()
    {
        var document = Map(Detail(
            [Line(3m, 50m, 500m, confirmedQuantity: 5m, confirmedUnitCost: 100m, lineStatus: "Changed")],
            new PurchaseOrderTotalsDto(500m, 95m, 595m),
            status: "Confirmed"));

        Assert.True(document.ShowsConfirmedValues);
        await AssertCompilesAsync(document);

        var text = await RenderedTextAsync(document);
        foreach (var expected in new[] { "Cantidades y costos confirmados por el proveedor.", "$ 100", "$ 500", "$ 595" })
        {
            Assert.Contains(expected, text, StringComparison.Ordinal);
        }
    }

    // Lo que Typst interpretaría como código, matemática, escape, contenido, negrita, énfasis, referencia o
    // etiqueta en el nombre de un producto o en las notas sale literal: la plantilla sólo imprime `#valor`.
    // Las notas van en dos líneas y el salto se conserva como `linebreak()` (`parrafos` lo une así); el
    // envoltorio une las partes con un espacio, así que en el texto extraído el `\n` lleva espacios alrededor
    // y cada línea se verifica por aparte.
    [Fact]
    public async Task TheTemplateCompilesWithTypstSyntaxInProductNamesAndNotes()
    {
        const string Name = "#let x = 1 *bold* _it_ $a$ @ref <tag> #pagebreak() [y]";
        const string Notes = "Costos en *peso* $x$ #eval(\"1+1\") @v <n>\nsegunda línea";
        var document = Map(Detail(
            [Line(2m, 100m, 200m, name: Name)],
            new PurchaseOrderTotalsDto(200m, 38m, 238m),
            notes: Notes));

        await AssertCompilesAsync(document);

        var text = await RenderedTextAsync(document);
        foreach (var expected in new[] { Name, "Costos en *peso* $x$ #eval(\"1+1\") @v <n>", "segunda línea" })
        {
            Assert.Contains(expected, text, StringComparison.Ordinal);
        }
    }

    // ------------------------------------------------------------------ el request real

    private static async Task<(string Source, JsonElement Data)> CapturedRequestAsync(PurchaseOrderPdfDocument document)
    {
        var handler = QCodePdfStubHandler.Returning();
        var renderer = new PurchaseOrderPdfRenderer(
            new QCodePdfClient(
                new SingleClientFactory(handler),
                NullLogger<QCodePdfClient>.Instance),
            Options.Create(new PurchasesPdfOptions { BaseUrl = "https://pdf.purchases.test", ApiKey = "clave-de-compras", TimeoutSeconds = 12 }));
        await renderer.RenderAsync(document, TestContext.Current.CancellationToken);

        var body = handler.Last.Json();
        Assert.False(body.TryGetProperty("assets", out _), "la orden no lleva logo");
        return (body.GetProperty("source").GetString()!, body.GetProperty("data"));
    }

    // ------------------------------------------------------------------ compilación y texto

    private static async Task AssertCompilesAsync(PurchaseOrderPdfDocument document)
    {
        var typst = RequireTypst();
        var workspace = await WorkspaceForAsync(document);
        try
        {
            var (exitCode, _, diagnostics) = await RunAsync(
                typst, workspace.FullName, ["compile", "--input", "data=data.json", "purchase-order.typ", "purchase-order.pdf"]);

            Assert.True(exitCode == 0, $"typst no pudo compilar la plantilla:\n{diagnostics}");
            var output = Path.Combine(workspace.FullName, "purchase-order.pdf");
            Assert.True(File.Exists(output), "typst devolvió 0 pero no dejó el PDF.");

            var bytes = await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
            Assert.Equal("%PDF"u8.ToArray(), bytes[..4]);
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    // Un envoltorio que incluye la plantilla tal cual y recorre el contenido que produce, campo por campo,
    // hasta el texto (mismo enfoque que QuotationTemplateTests): el PDF lleva el texto comprimido y el export
    // HTML de Typst descarta `grid`, así que leer el árbol de contenido es la forma de ver qué imprime la
    // plantilla sin agregar dependencias. El pie va en `context` y no se ve, lo que acá sobra.
    private const string TextoPlano = """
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
        #metadata(plano(include "purchase-order.typ")) <texto>
        """;

    private static async Task<string> RenderedTextAsync(PurchaseOrderPdfDocument document)
    {
        var typst = RequireTypst();
        var workspace = await WorkspaceForAsync(document);
        try
        {
            var wrapper = Path.Combine(workspace.FullName, "texto.typ");
            await File.WriteAllTextAsync(wrapper, TextoPlano, TestContext.Current.CancellationToken);
            var (exitCode, output, diagnostics) = await RunAsync(
                typst,
                workspace.FullName,
                ["query", "--input", "data=data.json", "texto.typ", "<texto>", "--field", "value", "--one"]);

            Assert.True(exitCode == 0, $"typst no pudo leer el texto de la plantilla:\n{diagnostics}");
            return JsonSerializer.Deserialize<string>(output)!;
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    private static async Task<DirectoryInfo> WorkspaceForAsync(PurchaseOrderPdfDocument document)
    {
        var (source, data) = await CapturedRequestAsync(document);

        // Mismo layout que arma `qcode-pdf`: la plantilla y su `data.json` en el mismo directorio, porque la
        // ruta de `--input` se resuelve relativa al `.typ` y no al directorio de trabajo.
        var workspace = Directory.CreateTempSubdirectory("qep-typst");
        await File.WriteAllTextAsync(
            Path.Combine(workspace.FullName, "purchase-order.typ"), source, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Combine(workspace.FullName, "data.json"),
            data.GetRawText(),
            TestContext.Current.CancellationToken);

        return workspace;
    }

    private static string RequireTypst()
    {
        var typst = FindTypst();
        if (typst is null)
        {
            // En CI la ausencia del binario no puede ser un skip: sería el mismo agujero con otra forma, y en
            // verde. El workflow que corra estas pruebas tiene que instalar typst.
            Assert.SkipWhen(
                !RunningOnCi,
                "`typst` no está en PATH ni en TYPST_BIN. Instálalo para ejercer esta prueba: " +
                "https://github.com/typst/typst/releases");

            Assert.Fail("`typst` tiene que estar instalado en CI para compilar la plantilla.");
        }

        return typst!;
    }

    private static bool RunningOnCi =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI"));

    private static async Task<(int ExitCode, string Output, string Diagnostics)> RunAsync(
        string executable, string workingDirectory, string[] arguments)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"No se pudo iniciar {executable}.");

        // Las dos salidas se leen a la vez: una sola leída hasta el final puede bloquear al proceso si la otra
        // llena su buffer.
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
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(directory.Trim(), name);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException)
            {
                // Una entrada de PATH con caracteres inválidos no es motivo para no seguir buscando.
            }
        }

        return null;
    }

    // ------------------------------------------------------------------ los documentos

    private static PurchaseOrderPdfDocument Map(PurchaseOrderDetailDto detail) =>
        PurchaseOrderPdfMapper.Map(
            detail,
            new PurchasesSupplierRef(PurchaseOrderTestData.SupplierId, "Textiles Andinos", "NIT", "900123456", true),
            "Verde SAS",
            new TenantRegionalSettings("America/Bogota", "dd/MM/yyyy", "COP", "1.234,56"),
            Bogota);

    private static PurchaseOrderDetailDto Detail(
        IReadOnlyList<PurchaseOrderLineDto> lines,
        PurchaseOrderTotalsDto? totals,
        string status = "Sent",
        bool showPrices = true,
        string mode = PurchaseOrderModes.External,
        string notes = "Entregar en bodega principal") =>
        new(
            Guid.CreateVersion7(),
            "OC-2026-0007",
            status,
            false,
            1,
            new PurchaseOrderSupplierDto(PurchaseOrderTestData.SupplierId, "Textiles Andinos", true),
            "COP",
            notes,
            new PurchaseOrderMemberDto(PurchaseOrderTestData.MemberId, "Ana Compras"),
            PurchaseOrderTestData.Now,
            lines,
            totals,
            totals?.Total,
            [],
            [],
            Mode: mode,
            ShowPrices: showPrices);

    private static PurchaseOrderLineDto Line(
        decimal? quantity,
        decimal? unitCost,
        decimal? subtotal,
        decimal? confirmedQuantity = null,
        decimal? confirmedUnitCost = null,
        string lineStatus = "Pending",
        string code = "SKU-1",
        string name = "Camiseta – M / Azul",
        decimal taxRatePercent = 19m,
        decimal? unitPriceWithTax = null,
        decimal? total = null) =>
        new(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            code,
            name,
            quantity,
            confirmedQuantity,
            unitCost,
            confirmedUnitCost,
            taxRatePercent,
            lineStatus,
            subtotal,
            UnitPriceWithTax: unitPriceWithTax,
            Total: total);

    // ------------------------------------------------------------------ envío, excedente y retenciones (spec 2026-12-17 rama 1, R7)

    private static PurchaseOrderTotalsDto TotalsWithPhoto(bool vatSurplus) =>
        new(
            58824m, vatSurplus ? 0m : 11176m, vatSurplus ? 67227m : 80000m,
            FreightSubtotal: 8403m, FreightTax: vatSurplus ? 0m : 1597m, VatSurplus: vatSurplus,
            RetentionAmount: 1471m, NetTotal: vatSurplus ? 65756m : 78529m,
            Withholdings: [new PurchaseOrderWithholdingDto("Retefuente", 2.5m, 58824m, 1471m)]);

    // Los rótulos de los totales salen en mayúsculas (`rotulo`): se comparan sin distinguirlas.
    // El caso base: 7 × 10.000 al 19 %, envío 10.000 cobrado al 19 %, Retefuente 2,5 % → total facturado 80.000 y
    // neto a pagar 78.529, con el desglose por tasa (nombre, %, base, monto).
    [Fact]
    public async Task TheTemplatePrintsFreightWithholdingsAndTheNetTotal()
    {
        var document = Map(Detail(
            [Line(7m, 8403.36m, 58824m, unitPriceWithTax: 10000m, total: 70000m)],
            TotalsWithPhoto(vatSurplus: false),
            mode: PurchaseOrderModes.Linked));

        await AssertCompilesAsync(document);

        var text = await RenderedTextAsync(document);
        foreach (var expected in new[]
        {
            "Envío", "$ 8.403", "IVA del envío", "$ 1.597", "$ 80.000",
            "Retefuente", "2,5 %", "$ 58.824", "$ 1.471", "Neto a pagar", "$ 78.529",
        })
        {
            Assert.Contains(expected, text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain("Excedente de IVA", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TheTemplatePrintsTheVatSurplusNoteAndNoFreightTax()
    {
        var document = Map(Detail(
            [Line(7m, 8403.36m, 58824m, unitPriceWithTax: 10000m, total: 70000m)],
            TotalsWithPhoto(vatSurplus: true),
            mode: PurchaseOrderModes.Linked));

        await AssertCompilesAsync(document);

        var text = await RenderedTextAsync(document);
        foreach (var expected in new[] { "Excedente de IVA", "$ 8.403", "$ 67.227", "Neto a pagar", "$ 65.756" })
        {
            Assert.Contains(expected, text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain("IVA del envío", text, StringComparison.OrdinalIgnoreCase);
    }

    // R6: una orden sin estos datos imprime como hoy.
    [Fact]
    public async Task TheTemplatePrintsNoFreightOrWithholdingsWithoutThePhoto()
    {
        var document = Map(Detail(
            [Line(7m, 8403.36m, 58824m, unitPriceWithTax: 10000m, total: 70000m)],
            new PurchaseOrderTotalsDto(58824m, 11176m, 70000m),
            mode: PurchaseOrderModes.Linked));

        await AssertCompilesAsync(document);

        var text = await RenderedTextAsync(document);
        foreach (var forbidden in new[] { "Envío", "Retención", "Retenciones", "Neto a pagar", "Excedente" })
        {
            Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    // Spec 2026-12-18 R5: la orden externa (costo sin IVA) con envío y retenciones escritos a mano imprime lo mismo que la vinculada:
    // 7 × 10.000 al 19 %, envío 10.000 + IVA 1.900, Retefuente 2,5 % → total facturado 95.200 y neto a pagar 93.450.
    [Fact]
    public async Task TheTemplatePrintsTheWrittenFreightAndWithholdingsOfAnExternalOrder()
    {
        var document = Map(Detail(
            [Line(7m, 10000m, 70000m)],
            new PurchaseOrderTotalsDto(
                70000m, 13300m, 95200m, 10000m, 1900m, false, 1750m, 93450m,
                [new PurchaseOrderWithholdingDto("Retefuente", 2.5m, 70000m, 1750m)])));

        await AssertCompilesAsync(document);

        var text = await RenderedTextAsync(document);
        foreach (var expected in new[]
        {
            "Envío", "$ 10.000", "IVA del envío", "$ 1.900", "$ 95.200",
            "Retefuente", "2,5 %", "$ 70.000", "$ 1.750", "Neto a pagar", "$ 93.450",
        })
        {
            Assert.Contains(expected, text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain("Excedente de IVA", text, StringComparison.OrdinalIgnoreCase);
    }

    // Un nombre de retención con sintaxis de Typst sale literal, como los de producto.
    [Fact]
    public async Task TheTemplatePrintsTypstSyntaxInAWithholdingNameLiterally()
    {
        const string Name = "#let x = 1 *r* $a$ @ref <tag>";
        var totals = TotalsWithPhoto(vatSurplus: false) with
        {
            Withholdings = [new PurchaseOrderWithholdingDto(Name, 2.5m, 58824m, 1471m)],
        };
        var document = Map(Detail([Line(7m, 8403.36m, 58824m, unitPriceWithTax: 10000m, total: 70000m)], totals, mode: PurchaseOrderModes.Linked));

        await AssertCompilesAsync(document);

        Assert.Contains(Name, await RenderedTextAsync(document), StringComparison.OrdinalIgnoreCase);
    }
}
