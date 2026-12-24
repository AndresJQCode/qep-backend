using System.Diagnostics.CodeAnalysis;
using BuildingBlocks.Domain.Identification;

namespace Modules.Store.Domain;

/// <summary>El bloque de facturación del pedido, completo y congelado tal como lo escribió el visitante.</summary>
public sealed record StoreRequestBilling
{
    // La tienda, el cliente y la parte del pedido comparten los siete códigos y la misma tabla por país (DocumentTypesByCountry).
    public const int NameMaxLength = 150;

    public const int IdentificationNumberMaxLength = 32;

    public const int EmailMaxLength = 254;

    // EF Core materializa por acá: no puede enlazar el lugar (otro tipo mapeado) a un parámetro del constructor validador, y los datos
    // que lee ya pasaron por él al guardarse.
    private StoreRequestBilling()
    {
        Name = string.Empty;
        IdentificationType = null;
        IdentificationNumber = null;
        Phone = string.Empty;
        PhoneE164 = string.Empty;
        Email = null;
        Address = string.Empty;
        Place = null!;
    }

    public StoreRequestBilling(
        string name,
        string? identificationType,
        string? identificationNumber,
        string phone,
        string phoneE164,
        string? email,
        string address,
        StorePlace place)
    {
        ArgumentNullException.ThrowIfNull(place);

        // El documento va en par: la tienda puede tenerlo opcional (spec 2026-12-14), y lo exige (o no) el validador.
        var type = StoreText.Optional(identificationType, 16, "El tipo de documento")?.ToUpperInvariant();
        var number = StoreText.Optional(identificationNumber, IdentificationNumberMaxLength, "El documento");
        if (type is null != number is null)
        {
            throw new StoreDomainException(StoreErrorCodes.ValidationFailed, "El tipo y el número de documento van juntos.");
        }

        if (type is not null)
        {
            if (!DocumentTypesByCountry.IsKnown(type))
            {
                throw new StoreDomainException(StoreErrorCodes.ValidationFailed, "El tipo de documento no es válido.");
            }

            if (!DocumentTypesByCountry.IsAllowed(type, place.Country))
            {
                throw new StoreDomainException(
                    StoreErrorCodes.DocumentTypeNotAllowed, "El tipo de documento no es válido para el país.");
            }

            // NIT, CC y CE solo llevan dígitos (con punto, guion y espacio). Vive solo en este constructor, no en el
            // vacío que usa EF, así que un pedido ya guardado con letras se sigue leyendo.
            if (!DocumentNumberFormat.IsValidFor(type, number))
            {
                throw new StoreDomainException(
                    StoreErrorCodes.IdentificationNumberNotNumeric, DocumentNumberFormat.NumericTypesMessage);
            }
        }

        Name = StoreText.Required(name, NameMaxLength, "El nombre");
        IdentificationType = type;
        IdentificationNumber = number;
        Phone = StoreText.Required(phone, 32, "El teléfono");
        PhoneE164 = StoreText.Required(phoneE164, 20, "El teléfono normalizado");
        Email = StoreText.Optional(email, EmailMaxLength, "El correo");
        Address = StoreText.Required(address, 200, "La dirección");
        Place = place;
    }

    public string Name { get; }

    /// <summary><c>null</c> junto con <see cref="IdentificationNumber"/> si la tienda tiene el documento opcional y el comprador no lo
    /// dio (spec 2026-12-14).</summary>
    public string? IdentificationType { get; }

    public string? IdentificationNumber { get; }

    [MemberNotNullWhen(true, nameof(IdentificationType), nameof(IdentificationNumber))]
    public bool HasDocument => IdentificationNumber is not null;

    public string Phone { get; }

    public string PhoneE164 { get; }

    /// <summary><c>null</c> si el comprador no lo dio: la tienda puede tener el correo opcional (spec 2026-12-14).</summary>
    public string? Email { get; }

    public string Address { get; }

    public StorePlace Place { get; }
}
