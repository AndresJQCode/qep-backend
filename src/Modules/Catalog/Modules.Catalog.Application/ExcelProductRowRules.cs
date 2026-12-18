using System.Globalization;
using FluentValidation;
using FluentValidation.Results;
using Modules.Catalog.Domain;

namespace Modules.Catalog.Application;

/// <summary>
/// Las reglas de una fila del Excel de productos (tarjeta 549), sobre el texto crudo y con un código por regla: copia de
/// <c>ExcelServiceContractsRowRules</c>. Sólo lo que la fila sola puede decidir (obligatorios, largos del dominio y formatos); lo que
/// depende de otras filas o de la base (códigos repetidos, tasas, productos guardados) lo decide <see cref="ProductImportAnalyzer"/>.
///
/// Un <c>RuleFor</c> por regla, cada uno con su <c>When</c>: encadenados, el <c>When</c> de FluentValidation puede gobernar la cadena
/// entera (el defecto que encontró <c>ExcelCustomerRowRulesTests</c>). El nombre de campo de cada falla es la propiedad de
/// <see cref="ExcelProductRow"/> (<c>Code</c>, <c>Name</c>…) y, en los precios y descuentos, el de su columna (<c>Prices.COP</c>,
/// <c>Discounts.1-9</c>): es lo que el frontend marca, sin pasar por <c>ApiExceptionHandler</c>.
/// </summary>
public sealed class ExcelProductRowRules : AbstractValidator<ExcelProductRow>
{
    public ExcelProductRowRules()
    {
        RuleFor(row => row.Code)
            .Must(code => !IsBlank(code))
            .WithErrorCode(ProductImportErrorCodes.Row.CodeRequired)
            .WithMessage("Falta el código del producto.");

        RuleFor(row => row.Code)
            .Must(code => code!.Trim().Length <= ProductVariant.CodeMaxLength)
            .WithErrorCode(ProductImportErrorCodes.Row.CodeTooLong)
            .WithMessage($"El código puede tener hasta {ProductVariant.CodeMaxLength} caracteres.")
            .When(row => !IsBlank(row.Code));

        RuleFor(row => row.Name)
            .Must(name => !IsBlank(name))
            .WithErrorCode(ProductImportErrorCodes.Row.NameRequired)
            .WithMessage("Falta el nombre del producto.");

        RuleFor(row => row.Name)
            .Must(name => name!.Trim().Length <= Product.NameMaxLength)
            .WithErrorCode(ProductImportErrorCodes.Row.NameTooLong)
            .WithMessage($"El nombre puede tener hasta {Product.NameMaxLength} caracteres.")
            .When(row => !IsBlank(row.Name));

        RuleFor(row => row.Description)
            .Must(description => description!.Trim().Length <= ProductDetails.DescriptionMaxLength)
            .WithErrorCode(ProductImportErrorCodes.Row.DescriptionTooLong)
            .WithMessage($"La descripción puede tener hasta {ProductDetails.DescriptionMaxLength} caracteres.")
            .When(row => !IsBlank(row.Description));

        RuleFor(row => row.Barcode)
            .Must(barcode => barcode!.Trim().Length <= ProductVariant.BarcodeMaxLength)
            .WithErrorCode(ProductImportErrorCodes.Row.BarcodeTooLong)
            .WithMessage($"El código de barras puede tener hasta {ProductVariant.BarcodeMaxLength} caracteres.")
            .When(row => !IsBlank(row.Barcode));

        RuleFor(row => row.Status)
            .Must(status => ProductImportCells.TryParseStatus(status, out _))
            .WithErrorCode(ProductImportErrorCodes.Row.StatusInvalid)
            .WithMessage($"El estado debe ser «{ProductSheetColumns.Active}» o «{ProductSheetColumns.Inactive}».")
            .When(row => !IsBlank(row.Status));

        RuleFor(row => row.TracksInventory)
            .Must(value => ProductImportCells.TryParseTracksInventory(value, out _))
            .WithErrorCode(ProductImportErrorCodes.Row.InventoryInvalid)
            .WithMessage($"«{ProductSheetColumns.TracksInventory}» debe ser «{ProductSheetColumns.Yes}» o «{ProductSheetColumns.No}».")
            .When(row => !IsBlank(row.TracksInventory));

        // Un precio por columna de moneda: el nombre del campo lleva la moneda para que la pantalla marque la celda que es.
        RuleFor(row => row.Prices).Custom((prices, context) =>
        {
            foreach (var (currency, text) in prices.Where(entry => !IsBlank(entry.Value)))
            {
                if (!ProductImportCells.TryParsePrice(text, out _))
                {
                    context.AddFailure(new ValidationFailure(
                        $"Prices.{currency}",
                        $"El precio en {currency} debe ser un número de cero en adelante, con máximo dos decimales.")
                    {
                        ErrorCode = ProductImportErrorCodes.Row.PriceInvalid,
                        AttemptedValue = text,
                    });
                }
            }
        });

        RuleFor(row => row.Discounts).Custom((discounts, context) =>
        {
            foreach (var (range, text) in discounts.Where(entry => !IsBlank(entry.Value)))
            {
                if (!ProductImportCells.TryParseDiscount(text, out _))
                {
                    context.AddFailure(new ValidationFailure(
                        $"Discounts.{range}",
                        $"El descuento de {range} unidades debe ser un número entre {PriceScale.MinDiscount} y {PriceScale.MaxDiscount}, con máximo dos decimales.")
                    {
                        ErrorCode = ProductImportErrorCodes.Row.DiscountInvalid,
                        AttemptedValue = text,
                    });
                }
            }
        });
    }

    private static bool IsBlank(string? value) => string.IsNullOrWhiteSpace(value);
}

/// <summary>
/// Cómo se lee el texto de una celda del Excel de productos: lo comparten las reglas de fila y el análisis, para que lo que una da por
/// válido lo interprete el otro igual.
/// </summary>
internal static class ProductImportCells
{
    // El tope de catalog.product_prices.amount, numeric(18,2): 16 dígitos enteros.
    private const decimal MaxPrice = 10_000_000_000_000_000m;

    private const int MaxDecimals = 2;

    /// <summary>
    /// «Activo» o «Inactivo», sin distinguir mayúsculas; vacío cuenta como activo (como lo dice la tarjeta). Falso si no es ninguno.
    /// </summary>
    public static bool TryParseStatus(string? text, out bool active)
    {
        active = true;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var trimmed = text.Trim();
        if (string.Equals(trimmed, ProductSheetColumns.Active, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(trimmed, ProductSheetColumns.Inactive, StringComparison.OrdinalIgnoreCase))
        {
            active = false;
            return true;
        }

        return false;
    }

    /// <summary>
    /// «Sí» (también «Si») o «No», sin distinguir mayúsculas. Vacío es válido y queda en <c>null</c>: conserva lo guardado (en un alta,
    /// «Sí»). Falso si no es ninguno.
    /// </summary>
    public static bool TryParseTracksInventory(string? text, out bool? tracks)
    {
        tracks = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var trimmed = text.Trim();
        if (string.Equals(trimmed, ProductSheetColumns.Yes, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, ProductSheetColumns.YesWithoutAccent, StringComparison.OrdinalIgnoreCase))
        {
            tracks = true;
            return true;
        }

        if (string.Equals(trimmed, ProductSheetColumns.No, StringComparison.OrdinalIgnoreCase))
        {
            tracks = false;
            return true;
        }

        return false;
    }

    /// <summary>El estado de una fila que ya pasó <see cref="ExcelProductRowRules"/>: vacío es activo.</summary>
    public static bool IsActive(string? text) =>
        TryParseStatus(text, out var active)
            ? active
            : throw new InvalidOperationException($"The status '{text}' did not pass ExcelProductRowRules.");

    /// <summary>«Maneja inventario» de una fila que ya pasó <see cref="ExcelProductRowRules"/>: <c>null</c> si viene vacío.</summary>
    public static bool? TracksInventoryOf(string? text) =>
        TryParseTracksInventory(text, out var tracks)
            ? tracks
            : throw new InvalidOperationException($"The inventory value '{text}' did not pass ExcelProductRowRules.");

    /// <summary>Un precio base: de cero en adelante, con a lo sumo dos decimales, y que cabe en la columna de la base.</summary>
    public static bool TryParsePrice(string? text, out decimal price) =>
        TryParseAmount(text, out price) && price is >= 0m and < MaxPrice;

    /// <summary>Un descuento por escala, entre <see cref="PriceScale.MinDiscount"/> y <see cref="PriceScale.MaxDiscount"/>, con a lo sumo dos decimales.</summary>
    public static bool TryParseDiscount(string? text, out decimal discount) =>
        TryParseAmount(text, out discount) && discount is >= PriceScale.MinDiscount and <= PriceScale.MaxDiscount;

    // El texto invariante que deja el lector (punto decimal, sin separador de miles). Los decimales se cuentan en el texto y no en el
    // valor: «45.000» (45 mil escrito a la colombiana) vale 45 como número, y aceptarlo cambiaría el precio sin avisar.
    private static bool TryParseAmount(string? text, out decimal amount)
    {
        amount = 0m;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        var point = trimmed.IndexOf('.', StringComparison.Ordinal);
        if (point >= 0 && trimmed.Length - point - 1 > MaxDecimals)
        {
            return false;
        }

        return decimal.TryParse(
            trimmed, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);
    }
}
