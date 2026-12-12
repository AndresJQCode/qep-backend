using System.ComponentModel.DataAnnotations;
using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Customers.Application;
using Modules.Customers.Domain;
using Modules.Customers.Infrastructure.Excel;
using Modules.Customers.Infrastructure.Persistence;
using Modules.Customers.Infrastructure.Phones;

namespace Modules.Customers.Infrastructure;

public static class CustomersInfrastructureExtensions
{
    public static IServiceCollection AddCustomersInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("QepDatabase")
            ?? throw new InvalidOperationException(
                "Connection string 'QepDatabase' is required.");

        services.AddDbContext<CustomersDbContext>(options =>
            options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable(
                    "__ef_migrations_history",
                    "customers")));

        services.AddScoped<ICustomerRepository, CustomerRepository>();
        services.AddScoped<IClientClassificationRepository, ClientClassificationRepository>();
        services.AddScoped<ICustomerNoteRepository, CustomerNoteRepository>();
        services.AddScoped<ICustomerTagRepository, CustomerTagRepository>();
        services.AddScoped<ICustomerAudienceRepository, CustomerAudienceRepository>();
        services.AddScoped<ICustomerTagLookup, CustomerTagLookup>();
        // Spec 2026-10-24 §3.2: coincidencias por número de documento normalizado.
        services.AddScoped<ICustomerDuplicateQueries, CustomerDuplicateQueries>();
        services.AddScoped<ICustomersUnitOfWork, CustomersUnitOfWork>();
        // Spec 2026-10-24 §3.2–§3.4: lo que la fusión lee y escribe en customers sin pasar por el agregado.
        services.AddScoped<ICustomerMergeStore, CustomerMergeStore>();
        // Spec 2026-11-10 (borrar clientes) §4.3: lo que el borrado lee y escribe en customers.
        services.AddScoped<ICustomerDeletionStore, CustomerDeletionStore>();
        services.AddScoped<ICustomersAuditPublisher, CustomersAuditPublisher>();
        services.AddScoped<ICucGenerator, CucGenerator>();
        // Spec 2026-12-09: eliminar una empresa.
        services.AddScoped<ITenantDataPurger, CustomersTenantDataPurger>();

        // Fase 5/6: la libreria concreta (ClosedXML) es un detalle de infraestructura, mismo
        // criterio que el resto de este metodo. Application solo conoce los puertos.
        services.AddScoped<IExcelCustomerImporter, ClosedXmlCustomerImporter>();
        // Tarjeta gXTzsqKn, caso 3: el tope de filas de la importación sale de configuración, no de una constante.
        services.AddOptions<CustomerImportOptions>().Bind(configuration.GetSection(CustomerImportOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<CustomerImportOptions>, CustomerImportOptionsValidator>();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<CustomerImportOptions>>().Value.ToLimits());
        services.AddScoped<ICustomerImportTemplateBuilder, ClosedXmlCustomerImportTemplateBuilder>();
        services.AddScoped<ICustomerExportBuilder, ClosedXmlCustomerExportBuilder>();

        // El adaptador que sube a R2 no vive aca sino en el composition root: necesita
        // Modules.Storage, y este modulo no lo referencia.
        services.AddScoped<ICustomerExportEventPublisher, CustomerExportEventPublisher>();
        // Spec 2026-11-10 (borrar clientes) A-9: los adjuntos de un cliente borrado salen a R2 por el outbox.
        services.AddScoped<ICustomerMediaReleasePublisher, CustomerMediaReleasePublisher>();

        // Spec 2026-10-09 §6.5: phone_e164 para que Messaging empareje por teléfono.
        services.AddSingleton<IPhoneNumberNormalizer, LibPhoneNumberNormalizer>();
        services.AddSingleton<IPhoneNumberSplitter, LibPhoneNumberNormalizer>();
        services.AddScoped<ICustomerPhoneDirectory, CustomerPhoneDirectory>();
        // Spec 2026-10-10 §6.2: el cliente de quien escribe por WhatsApp (asegurar, BSUID, nombres, búsqueda).
        services.AddScoped<ICustomerWhatsAppDirectory, CustomerWhatsAppDirectory>();
        // Spec 2026-10-14 decisión 10: la ficha incompleta que nace de un DM de Instagram.
        services.AddScoped<ICustomerInstagramDirectory, CustomerInstagramDirectory>();
        // Spec de Shopify 2026-10-15 §6.2.1: altas de compradores desde una integración, sin persona detrás.
        services.AddScoped<ICustomerProvisioning, CustomerProvisioning>();
        // Spec 2026-11-10: la empresa de un contacto y los contactos de una empresa, para quien los muestra.
        services.AddScoped<ICustomerCompanyDirectory, CustomerCompanyDirectory>();
        // Spec 2026-10-26 D-5: el registro de consentimiento de datos, sólo de inserción.
        services.AddScoped<ICustomerDataConsentRepository, CustomerDataConsentRepository>();
        services.AddScoped<ICustomerDataConsents, CustomerDataConsents>();
        // Chatbot CRM action spec (2026-11-19): one tag added or removed by the chatbot, as the system.
        services.AddScoped<IChatbotCustomerTags, ChatbotCustomerTags>();
        services.AddHostedService<CustomerPhoneBackfillWorker>();

        return services;
    }
}

/// <summary>
/// Tarjeta gXTzsqKn, caso 3: la sección <c>Customers:Import</c>. Se valida al arrancar (<c>ValidateOnStart</c>): un cero o un negativo
/// rechazaría toda importación, y un tope enorme deja otra vez la petición sin acotar (la importación entera va en una unidad de trabajo).
/// El valor por defecto es de 10 000 filas; la exportación topa en 50 000, así que una empresa con más clientes que el tope no puede
/// reimportar su exportación entera de una vez.
/// </summary>
public sealed class CustomerImportOptions
{
    public const string SectionName = "Customers:Import";

    /// <summary>Las filas con datos que admite un archivo; las en blanco no cuentan.</summary>
    [Range(1, 100_000)]
    public int MaxRows { get; set; } = 10_000;

    public CustomerImportLimits ToLimits() => new(MaxRows);
}

internal sealed class CustomerImportOptionsValidator : IValidateOptions<CustomerImportOptions>
{
    public ValidateOptionsResult Validate(string? name, CustomerImportOptions options)
    {
        var results = new List<ValidationResult>();
        return Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true)
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(results.Select(result => $"{CustomerImportOptions.SectionName}: {result.ErrorMessage}"));
    }
}
