using BuildingBlocks.Application;
using BuildingBlocks.Domain.Catalog;
using BuildingBlocks.Domain.Taxes;
using FluentValidation;
using Modules.Catalog.Domain;

namespace Modules.Catalog.Application;

/// <summary>Una fila que pasó todas las reglas: lo que la vista previa le muestra a la pantalla.</summary>
/// <param name="Name">El nombre del producto que dice la fila, recortado.</param>
/// <param name="Action"><see cref="ProductImportActions"/>.</param>
/// <param name="VariantName">El texto de «Variante» de la fila, recortado; <c>null</c> si viene vacío.</param>
public sealed record ProductImportValidRow(int RowNumber, string Code, string Name, string Action, string? VariantName);

/// <summary>
/// Un producto nuevo, ya construido por el dominio (<c>Product.Create</c> es puro): la confirmación sólo lo agrega. <c>StartsInactive</c>:
/// la fila dice «Inactivo», así que se desactiva justo después de agregarlo (un producto nace activo).
/// </summary>
public sealed record PlannedProductCreate(int RowNumber, Product Product, bool StartsInactive);

/// <summary>
/// Lo que la confirmación le aplica a un producto guardado, sin haberlo tocado: el análisis sólo calcula. <c>Variants</c> trae **todas**
/// las variantes guardadas (las que el archivo no menciona, tal cual), resueltas como las del PUT; <c>TracksInventory</c> es <c>null</c> si
/// la fila no lo cambia. <c>IsChanged</c> es falso si nada difiere de lo guardado: ese producto no se toca, no sube su versión ni deja
/// historial ni auditoría (la ida y vuelta de una exportación no cambia nada).
/// </summary>
public sealed record PlannedProductUpdate(
    Product Product,
    string Name,
    string? Description,
    TaxRateId? TaxRateId,
    bool? TracksInventory,
    IReadOnlyList<ProductVariantInput> Variants,
    bool IsActiveAfter,
    bool IsChanged);

public sealed record ProductImportPlan(
    IReadOnlyList<PlannedProductCreate> Creates,
    IReadOnlyList<PlannedProductUpdate> Updates);

/// <summary>
/// Lo que la vista previa y la confirmación ven del archivo. <c>TotalRows</c> son las filas con datos. <c>OccurredAt</c> es el instante con
/// el que se armó el plan: el mismo con el que la confirmación lo aplica.
/// </summary>
public sealed record ProductImportAnalysis(
    string FileName,
    int TotalRows,
    IReadOnlyList<ProductImportValidRow> ValidRows,
    IReadOnlyList<ProductImportRowIssueDto> Errors,
    IReadOnlyList<ProductImportRowIssueDto> Warnings,
    ProductImportPlan Plan,
    DateTimeOffset OccurredAt);

/// <summary>
/// El camino compartido de la vista previa y la confirmación de la importación de productos (tarjeta 549): archivo → filas → reglas de fila
/// → códigos y códigos de barras repetidos en el archivo → tasas, productos y códigos de barras de la base (una consulta por cada cosa, no
/// una por fila) → un plan por producto. **No escribe**: el plan se calcula sobre los agregados sin tocarlos (los productos nuevos se
/// construyen con <c>Product.Create</c>, que es puro), así que la vista previa puede correr sobre agregados con seguimiento sin guardar nada.
/// Como no hay staging, la confirmación vuelve a correr todo sobre el archivo que recibe: lo que cambió entre las dos (otra persona usó un
/// código de barras, borró una tasa) sale como error de esa fila.
///
/// Las reglas de la actualización son las del PUT y las del escritor de Shopify, por las mismas piezas (<c>ProductVariantChanges</c> para
/// heredar lo guardado, <c>ProductVariantReferences</c>, <c>ExternallyManagedProducts</c>): lo propio de acá es lo que un formulario no
/// tiene — el Excel dice sólo una parte de cada variante, y lo que no dice (una columna ausente, una celda de precio vacía) se conserva.
/// </summary>
public sealed class ProductImportAnalyzer(
    IExcelProductImporter importer,
    IValidator<ExcelProductRow> rowRules,
    IProductRepository products,
    ITaxRateRepository taxRates,
    IOptionDefinitionRepository options,
    IClock clock)
{
    private const string ManagedExternallyMessage = "Este dato lo administra Shopify: cámbialo allá.";

    public async Task<ProductImportAnalysis> AnalyzeAsync(
        Guid tenantId, ProductImportFile file, CancellationToken cancellationToken)
    {
        var name = EnsureAcceptableFile(file.FileName, file.SizeInBytes);
        var sheet = importer.Read(file.Content, ProductSheetColumns.MaxRows, cancellationToken);
        if (sheet.Rows.Count == 0)
        {
            throw new CatalogDomainException(ProductImportErrorCodes.Empty, "El archivo no tiene filas con datos.");
        }

        if (sheet.Rows.Count > ProductSheetColumns.MaxRows)
        {
            throw new CatalogDomainException(
                ProductImportErrorCodes.TooManyRows, $"El archivo tiene más de {ProductSheetColumns.MaxRows} filas.");
        }

        var now = clock.UtcNow;
        var state = new State();

        foreach (var row in sheet.Rows)
        {
            foreach (var failure in rowRules.Validate(row).Errors)
            {
                state.Error(row.RowNumber, failure.ErrorCode, failure.ErrorMessage, failure.PropertyName);
            }
        }

        // El repetido se mira entre todas las filas que traen el dato, también las que ya tienen otro error: todas quedan marcadas.
        MarkRepeated(
            sheet.Rows, state, row => Trimmed(row.Code), ProductImportErrorCodes.Row.VariantDuplicate, "Code",
            "El código se repite en otra fila del archivo.");
        if (sheet.HasBarcode)
        {
            MarkRepeated(
                sheet.Rows, state, row => Trimmed(row.Barcode), ProductImportErrorCodes.Row.BarcodeDuplicate, "Barcode",
                "El código de barras se repite en otra fila del archivo.");
        }

        var candidates = sheet.Rows.Where(row => !state.Invalid.Contains(row.RowNumber)).ToList();
        if (candidates.Count > 0)
        {
            await PlanAsync(tenantId, sheet, candidates, now, state, cancellationToken);
        }

        return new ProductImportAnalysis(
            name,
            sheet.Rows.Count,
            state.Valid.OrderBy(row => row.RowNumber).ToList(),
            Ordered(state.Errors),
            Ordered(state.Warnings),
            new ProductImportPlan(state.Creates, state.Updates),
            now);
    }

    private async Task PlanAsync(
        Guid tenantId,
        ExcelProductSheet sheet,
        List<ExcelProductRow> candidates,
        DateTimeOffset now,
        State state,
        CancellationToken cancellationToken)
    {
        // Las tasas del tenant, en una consulta; el nombre se resuelve en memoria. FindByNameAsync no sirve: es una consulta por fila y
        // lanza si dos tasas comparten nombre.
        var resolvedTax = new Dictionary<int, TaxRateId?>();
        if (sheet.HasTaxRate)
        {
            var rates = candidates.Any(row => Trimmed(row.TaxRate) is not null)
                ? (await taxRates.ListAsync(tenantId, cancellationToken)).ToLookup(rate => rate.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                : null;
            foreach (var row in candidates)
            {
                resolvedTax[row.RowNumber] = ResolveTaxRate(row, rates, state);
            }
        }

        // Los productos de los códigos del archivo, una consulta partida con el agregado entero y con seguimiento.
        var found = await products.FindByVariantCodesForUpdateAsync(
            tenantId, [.. candidates.Select(row => Trimmed(row.Code)!).Distinct(StringComparer.Ordinal)], cancellationToken);
        var variantByCode = new Dictionary<string, (Product Product, ProductVariant Variant)>(StringComparer.Ordinal);
        foreach (var product in found)
        {
            foreach (var variant in product.Variants)
            {
                variantByCode.TryAdd(variant.Code, (product, variant));
            }
        }

        // Un código de barras que usa otra variante del tenant. El de la propia variante de la fila no cuenta: lo conserva.
        if (sheet.HasBarcode)
        {
            var barcodes = candidates.Select(row => Trimmed(row.Barcode)).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            var taken = barcodes.Length == 0
                ? new HashSet<string>(StringComparer.Ordinal)
                : await products.FindExistingBarcodesAsync(tenantId, barcodes, cancellationToken);
            foreach (var row in candidates.Where(row => !state.Invalid.Contains(row.RowNumber)))
            {
                if (Trimmed(row.Barcode) is { } barcode
                    && taken.Contains(barcode)
                    && !(variantByCode.TryGetValue(Trimmed(row.Code)!, out var own) && own.Variant.Barcode == barcode))
                {
                    state.Error(
                        row.RowNumber, ProductImportErrorCodes.Row.BarcodeTaken, "Ese código de barras ya lo usa otra variante.", "Barcode");
                }
            }
        }

        candidates = [.. candidates.Where(row => !state.Invalid.Contains(row.RowNumber))];

        // La biblioteca de opciones de los productos que se actualizan, una consulta para todos (ninguna si ninguno tiene opciones).
        var optionIds = found.SelectMany(product => product.OptionIds).Distinct().ToArray();
        var library = optionIds.Length == 0
            ? new Dictionary<Guid, OptionDefinition>()
            : (await ProductOptionLibrary.LoadAsync(options, tenantId, optionIds, cancellationToken)).ToDictionary();

        var context = new Context(tenantId, sheet, now, resolvedTax, library);
        foreach (var row in candidates.Where(row => !variantByCode.ContainsKey(Trimmed(row.Code)!)))
        {
            PlanCreate(context, row, state);
        }

        foreach (var group in candidates
                     .Where(row => variantByCode.ContainsKey(Trimmed(row.Code)!))
                     .GroupBy(row => variantByCode[Trimmed(row.Code)!].Product.Id))
        {
            var entries = group.Select(row => (Row: row, variantByCode[Trimmed(row.Code)!].Variant)).ToList();
            PlanUpdate(context, variantByCode[Trimmed(group.First().Code)!].Product, entries, state);
        }
    }

    // ---- Altas ----

    // Un código nuevo crea un producto **sin opciones**, con su variante por defecto: el Excel no dice qué opciones arman el texto de
    // «Variante», y crearlas a partir de él sería inventar. Un alta con «Variante», sin precio o con un descuento (no hay escala que
    // cambiarle) no se importa.
    private static void PlanCreate(Context context, ExcelProductRow row, State state)
    {
        var problems = new List<(string Code, string Message, string? Field)>();
        if (Trimmed(row.Variant) is not null)
        {
            problems.Add((
                ProductImportErrorCodes.Row.VariantNotSupported,
                "Un producto nuevo no se crea con variantes: déjala vacía y agrega las variantes desde el producto.",
                "Variant"));
        }

        var prices = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var (currency, text) in row.Prices)
        {
            if (ProductImportCells.TryParsePrice(text, out var price) && Trimmed(text) is not null)
            {
                prices[currency] = price;
            }
        }

        if (prices.Count == 0)
        {
            problems.Add((ProductImportErrorCodes.Row.PriceRequired, "Un producto nuevo necesita precio en al menos una moneda.", "Prices"));
        }

        foreach (var (range, text) in row.Discounts)
        {
            if (Trimmed(text) is not null)
            {
                problems.Add((
                    ProductImportErrorCodes.Row.ScaleNotFound,
                    $"Un producto nuevo no tiene escalas de precio: crea la escala de {range} unidades en el producto antes de importar su descuento.",
                    $"Discounts.{range}"));
            }
        }

        if (problems.Count > 0)
        {
            foreach (var (code, message, field) in problems)
            {
                state.Error(row.RowNumber, code, message, field);
            }

            return;
        }

        var active = ProductImportCells.IsActive(row.Status);
        var tracks = ProductImportCells.TracksInventoryOf(row.TracksInventory);

        Product product;
        try
        {
            product = Product.Create(
                ProductId.New(),
                context.TenantId,
                row.Name!.Trim(),
                new ProductDetails
                {
                    Description = context.Sheet.HasDescription ? Trimmed(row.Description) : null,
                    TaxRateId = context.TaxRateOf(row.RowNumber),
                    Kind = ProductKind.Physical,
                    SalesUnit = SalesUnit.Unit,
                },
                [],
                [
                    new ProductVariantInput
                    {
                        Code = Trimmed(row.Code)!,
                        Barcode = context.Sheet.HasBarcode ? Trimmed(row.Barcode) : null,
                        OptionValueIds = [],
                        Pricing = new ProductPricing { Prices = prices },
                        IsActive = true,
                    },
                ],
                [],
                context.Now,
                tracksInventory: tracks ?? true);
        }
        catch (CatalogDomainException exception)
        {
            // Lo que ninguna regla de fila ve y sólo el dominio sabe: la fila queda con su error y la importación no sigue. Hoy ninguna fila
            // llega acá: para un alta sin opciones y con una sola variante, Product.Create sólo lanza por nombre, código, código de barras o
            // descripción vacíos o largos y por precio negativo o moneda mal formada, y todo eso lo frenan antes ExcelProductRowRules
            // (CodeMaxLength, NameMaxLength, DescriptionMaxLength, BarcodeMaxLength, ProductImportCells.TryParsePrice) o el lector
            // (Currencies.IsSupported). Se queda como red para una regla de dominio futura; el invalid que sí se alcanza es el de la
            // actualización (PlanUpdate, ProductVariantReferences.EnsureValid).
            state.Error(row.RowNumber, ProductImportErrorCodes.Row.Invalid, DomainMessage(exception), null);
            return;
        }

        state.Creates.Add(new PlannedProductCreate(row.RowNumber, product, StartsInactive: !active));
        state.Valid.Add(new ProductImportValidRow(
            row.RowNumber, Trimmed(row.Code)!, row.Name!.Trim(), ProductImportActions.Create, Trimmed(row.Variant)));
    }

    // ---- Actualizaciones ----

    // Un producto guardado con las filas del archivo que son de sus variantes. Si alguna fila falla, se saca y se vuelve a planear con las
    // que quedan (su variante se conserva como está); un fallo que es del producto entero saca todas, y el producto no entra al plan.
    private static void PlanUpdate(Context context, Product product, List<(ExcelProductRow Row, ProductVariant Variant)> entries, State state)
    {
        while (entries.Count > 0)
        {
            var outcome = TryPlanUpdate(context, product, entries);
            if (outcome.Failures.Count == 0)
            {
                state.Updates.Add(outcome.Plan!);
                state.Warnings.AddRange(outcome.Warnings);
                foreach (var (row, _) in entries)
                {
                    state.Valid.Add(new ProductImportValidRow(
                        row.RowNumber, Trimmed(row.Code)!, row.Name!.Trim(), ProductImportActions.Update, Trimmed(row.Variant)));
                }

                return;
            }

            var failed = new HashSet<int>();
            foreach (var failure in outcome.Failures)
            {
                foreach (var rowNumber in failure.Rows)
                {
                    state.Error(rowNumber, failure.Code, failure.Message, failure.Field);
                    failed.Add(rowNumber);
                }
            }

            entries = [.. entries.Where(entry => !failed.Contains(entry.Row.RowNumber))];
        }
    }

    private sealed record Failure(IReadOnlyList<int> Rows, string Code, string Message, string? Field);

    private sealed record UpdateOutcome(
        PlannedProductUpdate? Plan, IReadOnlyList<Failure> Failures, IReadOnlyList<ProductImportRowIssueDto> Warnings);

    private static UpdateOutcome TryPlanUpdate(
        Context context, Product product, List<(ExcelProductRow Row, ProductVariant Variant)> entries)
    {
        var sheet = context.Sheet;
        var allRows = entries.Select(entry => entry.Row.RowNumber).ToArray();
        UpdateOutcome Failed(params Failure[] failures) => new(null, failures, []);

        // Los datos del producto son uno solo: las filas de sus variantes tienen que coincidir.
        var conflicts = new List<(string Field, string Label)>();
        if (entries.Select(entry => entry.Row.Name!.Trim()).Distinct(StringComparer.Ordinal).Count() > 1)
        {
            conflicts.Add(("Name", ProductSheetColumns.ProductName));
        }

        if (sheet.HasDescription && entries.Select(entry => Trimmed(entry.Row.Description) ?? string.Empty).Distinct(StringComparer.Ordinal).Count() > 1)
        {
            conflicts.Add(("Description", ProductSheetColumns.Description));
        }

        if (sheet.HasTaxRate && entries.Select(entry => context.TaxRateOf(entry.Row.RowNumber)).Distinct().Count() > 1)
        {
            conflicts.Add(("TaxRate", ProductSheetColumns.TaxRate));
        }

        if (sheet.HasTracksInventory && entries.Select(entry => TracksOf(entry.Row)).Distinct().Count() > 1)
        {
            conflicts.Add(("TracksInventory", ProductSheetColumns.TracksInventory));
        }

        if (conflicts.Count > 0)
        {
            return Failed([.. conflicts.Select(conflict => new Failure(
                allRows,
                ProductImportErrorCodes.Row.ProductFieldsConflict,
                $"Las filas de este producto no coinciden en «{conflict.Label}»: es un solo dato del producto.",
                conflict.Field))]);
        }

        var first = entries[0].Row;
        var name = first.Name!.Trim();
        var description = sheet.HasDescription ? Trimmed(first.Description) : product.Description;
        var taxRateId = sheet.HasTaxRate ? context.TaxRateOf(first.RowNumber) : product.TaxRateId;
        var tracks = sheet.HasTracksInventory ? TracksOf(first) : null;

        var (activeAfter, variantActive) = DesiredStatus(sheet, product, entries);

        // Una solicitud por cada variante guardada, las que el archivo no menciona tal cual: la importación nunca borra. Sin precio ni
        // valores (null): ProductVariantChanges los hereda de lo guardado, con sus escalas, empaques y restricciones.
        var byVariant = entries.ToDictionary(entry => entry.Variant.Id.Value);
        var saved = product.Variants;
        var requests = saved
            .Select(variant => new ProductVariantRequest(
                variant.Id.Value,
                variant.Code,
                byVariant.TryGetValue(variant.Id.Value, out var entry) && sheet.HasBarcode ? Trimmed(entry.Row.Barcode) : variant.Barcode,
                OptionValueIds: null,
                Pricing: null,
                ProductVariantChanges.GalleryFileOf(product, variant.Id.Value),
                variantActive.GetValueOrDefault(variant.Id.Value, variant.IsActive)))
            .ToArray();
        var inputs = ProductVariantChanges.Resolve(product, product.OptionIds, requests, context.Library).ToList();

        // Lo que dice la fila sobre precios y descuentos: sólo las monedas y los rangos con valor; el resto se conserva.
        var scaleFailures = new List<Failure>();
        for (var index = 0; index < saved.Count; index++)
        {
            if (!byVariant.TryGetValue(saved[index].Id.Value, out var entry))
            {
                continue;
            }

            var prices = new Dictionary<string, decimal>(inputs[index].Pricing.Prices, StringComparer.Ordinal);
            foreach (var (currency, text) in entry.Row.Prices)
            {
                if (Trimmed(text) is not null && ProductImportCells.TryParsePrice(text, out var price))
                {
                    prices[currency] = price;
                }
            }

            var scales = inputs[index].Pricing.Scales.ToList();
            foreach (var (range, text) in entry.Row.Discounts)
            {
                if (Trimmed(text) is null || !ProductImportCells.TryParseDiscount(text, out var discount))
                {
                    continue;
                }

                var position = scales.FindIndex(scale => scale.FromUnit == range.FromUnit && scale.ToUnit == range.ToUnit);
                if (position < 0)
                {
                    scaleFailures.Add(new Failure(
                        [entry.Row.RowNumber],
                        ProductImportErrorCodes.Row.ScaleNotFound,
                        $"Este producto no tiene una escala de {range} unidades: la importación sólo cambia el descuento de las que ya existen.",
                        $"Discounts.{range}"));
                    continue;
                }

                scales[position] = scales[position] with { Discount = discount };
            }

            inputs[index] = inputs[index] with { Pricing = inputs[index].Pricing with { Prices = prices, Scales = scales } };
        }

        if (scaleFailures.Count > 0)
        {
            return Failed([.. scaleFailures]);
        }

        // Lo que administra Shopify no se cambia por acá (lo pisaría el siguiente webhook). Lo que es del producto entero marca todas las
        // filas; lo de una variante, la suya.
        var managed = ExternallyManagedProducts.ChangesFromImport(product, name, activeAfter, inputs);
        if (managed.Count > 0)
        {
            return Failed([.. managed
                .GroupBy(change => (change.VariantId, change.Field))
                .Select(group => new Failure(
                    group.Key.VariantId is { } variantId ? [byVariant[variantId].Row.RowNumber] : allRows,
                    ProductImportErrorCodes.Row.ManagedExternally,
                    ManagedExternallyMessage,
                    group.Key.Field))]);
        }

        // Las reglas que sólo se ven con la biblioteca (opciones y valores, al menos una variante activa): las mismas del PUT.
        try
        {
            ProductVariantReferences.EnsureValid(product, product.OptionIds, inputs, context.Library);
        }
        catch (CatalogDomainException exception)
        {
            return Failed(new Failure(allRows, ProductImportErrorCodes.Row.Invalid, DomainMessage(exception), null));
        }

        var warnings = product.Kind == ProductKind.Service
            ? entries
                .Where(entry => TracksOf(entry.Row) == true)
                .Select(entry => new ProductImportRowIssueDto(
                    entry.Row.RowNumber,
                    ProductImportErrorCodes.Row.InventoryIgnoredForService,
                    "Este producto es un servicio: no maneja inventario, así que se ignora.",
                    "TracksInventory"))
                .ToList()
            : [];

        return new UpdateOutcome(
            new PlannedProductUpdate(
                product, name, description, taxRateId, tracks, inputs, activeAfter,
                IsChanged: !IsUnchanged(product, name, description, taxRateId, tracks, activeAfter, inputs)),
            [],
            warnings);
    }

    // «Estado» (spec 2026-12-18, CA-12). Sin opciones es el del producto: «Activo» lo activa y activa su variante, «Inactivo» lo desactiva.
    // Con opciones es el de cada variante, y basta una fila «Activo» para que el producto quede activo; si todas dicen «Inactivo» y el
    // producto ya está inactivo no cambia nada (es lo que la exportación escribe de un producto inactivo, aunque sus variantes sigan
    // activas). Sin la columna, nada cambia.
    private static (bool ProductActive, Dictionary<Guid, bool> VariantActive) DesiredStatus(
        ExcelProductSheet sheet, Product product, IReadOnlyList<(ExcelProductRow Row, ProductVariant Variant)> entries)
    {
        var productActive = product.IsActive;
        var variantActive = new Dictionary<Guid, bool>();
        if (!sheet.HasStatus)
        {
            return (productActive, variantActive);
        }

        var statuses = entries
            .Select(entry => (entry.Variant, Active: ProductImportCells.IsActive(entry.Row.Status)))
            .ToList();
        var anyActive = statuses.Any(status => status.Active);

        if (product.OptionIds.Count == 0)
        {
            productActive = anyActive;
            foreach (var (variant, active) in statuses.Where(status => status.Active))
            {
                variantActive[variant.Id.Value] = active;
            }
        }
        else if (anyActive || product.IsActive)
        {
            productActive = true;
            foreach (var (variant, active) in statuses)
            {
                variantActive[variant.Id.Value] = active;
            }
        }

        return (productActive, variantActive);
    }

    // Nada difiere de lo guardado: el producto se deja como está (como ExternalProductWriter.IsUnchangedAsync).
    private static bool IsUnchanged(
        Product product,
        string name,
        string? description,
        TaxRateId? taxRateId,
        bool? tracks,
        bool activeAfter,
        IReadOnlyList<ProductVariantInput> inputs)
    {
        if (!string.Equals(name, product.Name, StringComparison.Ordinal)
            || activeAfter != product.IsActive
            || !string.Equals(description, product.Description, StringComparison.Ordinal)
            || taxRateId != product.TaxRateId
            || (tracks is { } wanted && Product.TracksInventoryFor(product.Kind, wanted) != product.TracksInventory))
        {
            return false;
        }

        var saved = product.Variants.ToDictionary(variant => variant.Id.Value);
        foreach (var input in inputs)
        {
            var variant = saved[input.Id!.Value];
            if (!string.Equals(Trimmed(input.Barcode), variant.Barcode, StringComparison.Ordinal)
                || input.IsActive != variant.IsActive
                || !ExternallyManagedProducts.SamePrices(input.Pricing.Prices, variant)
                || input.Pricing.Scales.Count != variant.PriceScales.Count
                || variant.PriceScales.Any(scale => !input.Pricing.Scales.Any(candidate =>
                    candidate.FromUnit == scale.FromUnit && candidate.ToUnit == scale.ToUnit && candidate.Discount == scale.Discount)))
            {
                return false;
            }
        }

        return true;
    }

    // ---- Piezas ----

    private static TaxRateId? ResolveTaxRate(ExcelProductRow row, ILookup<string, TaxRate>? rates, State state)
    {
        if (Trimmed(row.TaxRate) is not { } text || rates is null)
        {
            return null;
        }

        // La columna es el IVA que se suma, igual que la lista de la plantilla: una tasa que retiene con el mismo nombre no cuenta. Entre las que
        // suman, la activa gana (el índice del tenant permite el mismo nombre con otro porcentaje o base); una inactiva sólo vale si es la única,
        // como en ProductTaxRateResolver: un producto que ya usa una inactiva tiene que poder ir y volver por la exportación.
        var named = rates[text].ToList();
        var adding = named.Where(rate => rate.Behavior == TaxBehavior.Adds).ToList();
        var candidates = adding.Any(rate => rate.IsActive) ? adding.Where(rate => rate.IsActive).ToList() : adding;
        switch (candidates.Count)
        {
            case 0 when named.Count == 0:
                state.Error(
                    row.RowNumber, ProductImportErrorCodes.Row.TaxRateNotFound, $"No hay una tasa de impuesto llamada «{text}».", "TaxRate");
                return null;
            case 0:
                state.Error(
                    row.RowNumber,
                    ProductImportErrorCodes.Row.TaxRateNotVat,
                    $"«{text}» no es un impuesto que se sume al precio (IVA): un producto sólo lleva ese tipo de tasa.",
                    "TaxRate");
                return null;
            case > 1:
                state.Error(
                    row.RowNumber,
                    ProductImportErrorCodes.Row.TaxRateAmbiguous,
                    $"Hay más de una tasa de impuesto llamada «{text}»: renombra una para poder elegirla.",
                    "TaxRate");
                return null;
        }

        return candidates[0].Id;
    }

    private static bool? TracksOf(ExcelProductRow row) => ProductImportCells.TracksInventoryOf(row.TracksInventory);

    private static void MarkRepeated(
        IReadOnlyList<ExcelProductRow> rows,
        State state,
        Func<ExcelProductRow, string?> key,
        string code,
        string field,
        string message)
    {
        foreach (var group in rows
                     .Select(row => (row.RowNumber, Key: key(row)))
                     .Where(entry => entry.Key is not null)
                     .GroupBy(entry => entry.Key!, StringComparer.Ordinal)
                     .Where(group => group.Count() > 1))
        {
            foreach (var (rowNumber, _) in group)
            {
                state.Error(rowNumber, code, message, field);
            }
        }
    }

    private static string DomainMessage(CatalogDomainException exception) => $"{exception.Message} ({exception.Code})";

    private static string? Trimmed(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static List<ProductImportRowIssueDto> Ordered(IEnumerable<ProductImportRowIssueDto> issues) =>
        issues
            .OrderBy(issue => issue.RowNumber)
            .ThenBy(issue => issue.Field, StringComparer.Ordinal)
            .ThenBy(issue => issue.Code, StringComparer.Ordinal)
            .ToList();

    private static string EnsureAcceptableFile(string? fileName, long sizeInBytes)
    {
        if (string.IsNullOrWhiteSpace(fileName) || sizeInBytes <= 0)
        {
            throw new CatalogDomainException(ProductImportErrorCodes.FileRequired, "Adjunta un archivo .xlsx.");
        }

        if (!fileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            throw new CatalogDomainException(ProductImportErrorCodes.ExtensionInvalid, "Sólo se aceptan archivos .xlsx.");
        }

        if (sizeInBytes > ProductSheetColumns.MaxSizeInBytes)
        {
            throw new CatalogDomainException(
                ProductImportErrorCodes.TooLarge, $"El archivo pasa de {ProductSheetColumns.MaxSizeInBytes / (1024 * 1024)} MB.");
        }

        return fileName.Trim();
    }

    /// <summary>Lo que se lee una vez por archivo y los planes de las filas comparten.</summary>
    private sealed record Context(
        Guid TenantId,
        ExcelProductSheet Sheet,
        DateTimeOffset Now,
        IReadOnlyDictionary<int, TaxRateId?> ResolvedTax,
        IReadOnlyDictionary<Guid, OptionDefinition> Library)
    {
        public TaxRateId? TaxRateOf(int rowNumber) => ResolvedTax.GetValueOrDefault(rowNumber);
    }

    /// <summary>Lo que el análisis va juntando: errores (que sacan la fila de las válidas), avisos, filas válidas y el plan.</summary>
    private sealed class State
    {
        public List<ProductImportRowIssueDto> Errors { get; } = [];

        public List<ProductImportRowIssueDto> Warnings { get; } = [];

        public HashSet<int> Invalid { get; } = [];

        public List<ProductImportValidRow> Valid { get; } = [];

        public List<PlannedProductCreate> Creates { get; } = [];

        public List<PlannedProductUpdate> Updates { get; } = [];

        public void Error(int rowNumber, string code, string message, string? field)
        {
            Errors.Add(new ProductImportRowIssueDto(rowNumber, code, message, field));
            Invalid.Add(rowNumber);
        }
    }
}
