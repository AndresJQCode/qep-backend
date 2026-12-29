using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Modules.Customers.Application;
using Modules.Customers.Domain;

namespace Modules.Customers.Infrastructure.Persistence;

// Spec 901 §3.1: decide, mirando lo que está por guardarse, a qué clientes hay que revisarles los borradores. La condición es
// el cambio y no el guardado: editar el teléfono o importar filas iguales no publica nada.
internal static class CustomerTaxDataChanges
{
    /// <summary>Un mensaje por cliente cuyos borradores hay que revisar; vacío si nada tributario cambió.</summary>
    public static IReadOnlyList<CustomersOutboxMessage> Collect(ChangeTracker changeTracker)
    {
        var entries = changeTracker.Entries().ToList();
        var customers = entries
            .Where(entry => entry.Entity is Customer)
            .ToDictionary(entry => ((Customer)entry.Entity).Id);
        var messages = new Dictionary<(Guid TenantId, Guid CustomerId), DateTimeOffset>();

        foreach (var entry in entries)
        {
            switch (entry.Entity)
            {
                case Customer customer when entry.State == EntityState.Modified:
                    if (entry.Property(nameof(Customer.VatSurplus)).IsModified)
                    {
                        messages.TryAdd((customer.TenantId, customer.Id.Value), customer.UpdatedAt);
                    }

                    // La fusión: las cotizaciones del fusionado pasan al que queda, así que el aviso es para él.
                    if (entry.Property(nameof(Customer.MergedIntoId)).IsModified && customer.MergedIntoId is { } survivor)
                    {
                        messages.TryAdd((customer.TenantId, survivor.Value), customer.UpdatedAt);
                    }

                    break;

                // CustomerBillingProfileTaxRate es otro tipo: las tasas de un perfil de facturación no entran.
                case CustomerTaxRate or CustomerWithholdingAgentCity
                    when entry.State is EntityState.Added or EntityState.Deleted:
                    var ownerId = entry.Property("CustomerId");
                    var id = (CustomerId)(entry.State == EntityState.Deleted ? ownerId.OriginalValue : ownerId.CurrentValue)!;

                    // Un cliente que se está creando o borrando no tiene borradores que revisar.
                    var owner = customers[id];
                    if (owner.State is not (EntityState.Added or EntityState.Deleted))
                    {
                        var changed = (Customer)owner.Entity;
                        messages.TryAdd((changed.TenantId, changed.Id.Value), changed.UpdatedAt);
                    }

                    break;
            }
        }

        return messages
            .Select(message => new CustomersOutboxMessage
            {
                Id = Guid.CreateVersion7(),
                EventName = CustomersIntegrationEvents.CustomerTaxDataChanged,
                PayloadJson = JsonSerializer.Serialize(new TaxDataChangedPayload(message.Key.TenantId, message.Key.CustomerId)),
                CorrelationId = message.Key.CustomerId.ToString(),
                OccurredAt = message.Value,
            })
            .ToList();
    }

    // Nombres en minúscula como el resto de los payloads del outbox: el consumidor los lee por nombre.
    private sealed record TaxDataChangedPayload(Guid tenantId, Guid customerId);
}
