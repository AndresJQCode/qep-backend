using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Npgsql;

namespace Modules.Quotations.Infrastructure.Persistence;

internal sealed class QuotationsUnitOfWork(QuotationsDbContext dbContext) : IQuotationsUnitOfWork
{
    // Discriminar por nombre de indice y no solo por SqlState es deliberado -- la leccion de
    // SDD-CT-06: 23505 solo dice que se violo algun indice unico.
    private const string QuotationNumberIndex = "IX_quotations_tenant_number";

    // Order.QuotationId es 1:1 (IX_orders_quotation, único). En el camino normal no se alcanza:
    // convertir deja la cotización en Converted y EnsureConvertibleToOrder rechaza una segunda
    // conversión por estado. Queda de red para dos conversiones simultáneas que lean la cotización
    // antes de que cualquiera guarde, y para las convertidas antes de que existiera Converted, que
    // siguen en Sent (no hubo backfill). Sin traducir, saldría como 500 con el nombre de la
    // constraint adentro. Cambia junto con la migración que renombra el índice: la prueba es
    // OrderApiTests.ConvertingAQuotationThatAlreadyHasAnOrderIsAlreadyConverted.
    private const string OrderQuotationIndex = "IX_orders_quotation";

    // El número lo asigna IOrderNumberGenerator con un contador atómico por tenant, pero desde el
    // spec 2026-09-17 el formato es dato que se escribe a mano por SQL: un prefijo mal configurado
    // (por ejemplo uno que ya trae el año) puede armar el mismo texto que un pedido ya emitido y sí
    // alcanza este índice en la práctica. Sin traducir, saldría 500 con el nombre de la constraint
    // adentro. La prueba es
    // OrderApiTests.AMisconfiguredPrefixThatCollidesWithAnAlreadyIssuedOrderNumberIsRejected.
    private const string OrderNumberIndex = "IX_orders_tenant_number";

    // La PK del layout de columnas del Excel de pedidos (spec 2026-09-24, D9): sin fila, los dos
    // primeros PUT viajan con If-Match "1", pasan el chequeo de versión en memoria y los dos
    // intentan INSERT. El segundo choca acá, y es el mismo 412 que si la versión hubiera cambiado
    // —no un 422 de dominio, porque el tenant no hizo nada mal: alguien más guardó primero—. La
    // prueba es OrdersExportLayoutPersistenceTests.TwoFirstSavesForTheSameTenantEndInAConcurrencyConflict.
    private const string OrdersExportLayoutKey = "PK_orders_export_layouts";

    // The quotation settings keys (spec 2026-10-08, D7). QuotationSettingsStore.SaveAsync upserts and
    // locks the parent row inside the handler's transaction, so concurrent PUTs serialize and these
    // are not reached in the normal path. Safety net, like OrdersExportLayoutKey: a 412 and never a
    // 500 with the constraint name inside, should a future writer skip the store's lock.
    private const string QuotationSettingsKey = "PK_tenant_quotation_settings";

    private const string MinimumTotalsKey = "PK_tenant_minimum_totals";

    // La clave de idempotencia del pedido externo (spec de Shopify D-S23). ExternalOrderService busca antes de
    // crear, pero dos llamadas simultáneas con la misma clave (el webhook y la conciliación) pueden buscar las dos
    // antes de que alguna guarde: este índice cierra la carrera, y el servicio resuelve el código devolviendo el
    // pedido que ganó. La prueba es ExternalOrderServiceTests.CreateAsyncConcurrentSameExternalKeyCreatesOneOrder.
    private const string OrderExternalKeyIndex = "IX_orders_tenant_external_key";

    // Lo mismo para las cotizaciones con clave: el borrador de un agente IA (spec 2026-10-29 §8.3, D-A16) y la copia al
    // duplicar una de proyecto (spec 794). Los dos buscan antes de crear, y este índice cierra la carrera de un reintento;
    // devuelven la cotización que ganó.
    private const string QuotationExternalKeyIndex = "IX_quotations_tenant_external_key";

    // El nombre de una transportadora, o cualquiera de sus alias, ya es de otra del mismo tenant
    // (spec 2026-10-17). Es la regla de negocio, no una red: la comprobación previa en el handler
    // no cierra la carrera entre dos altas simultáneas, este índice sí.
    private const string CarrierNameIndex = "IX_carrier_names_tenant_name";

    // Una parte por rol en cada pedido (spec 2026-10-26 §4.4). Dos trabajos de Shopify que ponen la parte de envío del mismo
    // pedido leen los dos el pedido sin ella y el segundo choca acá. Es el mismo 412 que si la versión del pedido hubiera
    // cambiado —ganó otro—: el trabajo reintenta y ve la parte ya puesta. La prueba es
    // ExternalOrderServiceTests.AttachShippingLosingTheRaceForTheShippingPartyIsAConcurrencyConflict.
    private const string OrderPartyRoleIndex = "IX_order_parties_order_role";

    // Un archivo en dos comentarios a la vez (spec 2026-12-15 §2, D-14). El handler pregunta a Storage si el archivo es de esta
    // cotización y está disponible, pero no si ya está en otro comentario: dos comentarios simultáneos con el mismo archivo pasan los
    // dos y el segundo choca acá. Es el mismo 422 que un archivo ajeno, en el campo FileIds. La prueba es
    // ProjectQuotationCommentsApiTests.TheSameFileCannotBeInTwoComments.
    private const string CommentFileIndex = QuotationsDbContext.CommentFileIndex;

    // Lo pedido de un pedido sin captura (tarjeta 941): dos ediciones a la vez lo leen vacío y lo capturan las dos; la segunda
    // choca acá. Es el mismo 412 que si la versión hubiera cambiado —ganó otra—. La prueba es
    // WholesaleReasonApiTests.CapturingTheSameOrderTwiceAtOnceIsAConcurrencyConflict.
    private const string OrderRequestedLinesKey = "PK_order_requested_lines";

    // IOrderNumberGenerator recibe el mismo QuotationsDbContext scoped que esta clase, así que su
    // SQL crudo corre en esta conexión y queda dentro de la transacción. Si alguna vez se
    // registrara con un DbContext propio, el incremento volvería a autocommitearse aparte.
    public async Task<IQuotationsTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
        new QuotationsTransaction(await dbContext.Database.BeginTransactionAsync(cancellationToken));

    private sealed class QuotationsTransaction(IDbContextTransaction transaction) : IQuotationsTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken) =>
            transaction.CommitAsync(cancellationToken);

        // Disponer sin commit hace rollback, y el rollback es lo que suelta el lock del contador.
        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }

    public void DiscardPendingChanges() => dbContext.ChangeTracker.Clear();

    public Task HoldCustomerReferenceAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
        CustomerReferenceWrites.HoldAsync(dbContext.Database, tenantId, customerId, cancellationToken);

    // Borrar y fusionar clientes (spec 2026-11-10, P1/P2; tarjeta 587): guardar una cotización o un pedido con cliente es escribir una
    // referencia a customers.customers, que no tiene FK. CustomerReferenceWrites toma el candado compartido de cada
    // cliente y, ya con él, comprueba que la fila exista y siga activa, todo dentro de la transacción que guarda (con transacción
    // abierta, la del handler que trajo el contador de numeración). Si el borrado o la fusión ganaron la carrera, el candado espera a
    // su commit y la comprobación ve el cliente ya borrado, o fusionado (inactivo). Pasan por aquí todos los caminos de escritura, incluido el
    // IExternalOrderWriter (Shopify y tienda pública), porque comparten esta unidad de trabajo. Un pedido manual sin
    // cliente (Guid.Empty) no referencia a nadie. Si el mismo cliente aparece en una cotización y en un pedido, gana el
    // código de la cotización (prioridad más alta).
    private static readonly ReferenceSource[] CustomerReferenceSources =
    [
        new(typeof(Quotation), nameof(Quotation.ClientId), "quotation.quotation.client_not_found", Priority: 1),
        new(typeof(Order), nameof(Order.ClientId), "order.order.client_not_found"),
    ];

    // Borrar compañías (spec 2026-12-12): lo mismo para la compañía de la cuenta de cobro, que es una dependiente (OwnsOne) de la
    // cotización y del pedido: guardar una nueva, o cambiarla, es escribir una referencia a companies.companies, que no tiene FK.
    // El mismo guardado sostiene los dos protocolos (cliente y compañía), en un orden fijo por prefijo de clave. El código es el
    // que ya devuelve la validación previa (QuotationBillingAccountVerifier), para que la carrera responda igual que ella.
    private static readonly OwnedReferenceSource[] CompanyReferenceSources =
    [
        new(
            typeof(Quotation),
            [nameof(Quotation.BillingAccount)],
            nameof(QuotationBillingAccount.CompanyId),
            QuotationBillingAccountVerifier.CompanyNotFoundCode,
            Priority: 1),
        new(
            typeof(Order),
            [nameof(Order.BillingAccount)],
            nameof(QuotationBillingAccount.CompanyId),
            QuotationBillingAccountVerifier.CompanyNotFoundCode),
    ];

    private Task<int> SaveHoldingReferencesAsync(CancellationToken cancellationToken) =>
        ReferenceLock.SaveHoldingAsync(
            dbContext,
            [
                new ReferenceGroup(
                    CustomerReferenceLock.Protocol,
                    ReferenceLock.Collect(dbContext.ChangeTracker, CustomerReferenceSources),
                    reference => new QuotationsDomainException(
                        reference.NotFoundCode, $"Client '{reference.Id}' was not found in this tenant.")),
                new ReferenceGroup(
                    CompanyReferenceLock.Protocol,
                    ReferenceLock.Collect(dbContext.ChangeTracker, Array.Empty<ReferenceSource>(), CompanyReferenceSources),
                    reference => new QuotationsDomainException(
                        reference.NotFoundCode, $"Company '{reference.Id}' was not found in this tenant.")),
            ],
            cancellationToken);

    // La red de la tarjeta 753: el recálculo ya lo comprueba, pero hay caminos que escriben sin pasar por él
    // (integraciones, conversión, el enlace público). La regla es del dominio; aquí sólo se garantiza que nadie la salte,
    // antes de que Postgres responda 22003.
    private void EnsureDocumentAmountsFit()
    {
        foreach (var entry in dbContext.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            switch (entry.Entity)
            {
                case Quotation quotation:
                    quotation.EnsureAmountsFit();
                    break;
                case Order order:
                    order.EnsureAmountsFit();
                    break;
            }
        }
    }

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        EnsureDocumentAmountsFit();

        try
        {
            return await SaveHoldingReferencesAsync(cancellationToken);
        }
        // Antes que DbUpdateException porque DbUpdateConcurrencyException hereda de ella: al
        // reves, el filtro de indice unico la dejaria pasar sin traducir y saldria como 500.
        // Mismo patron que CatalogUnitOfWork/CustomersUnitOfWork.
        catch (DbUpdateConcurrencyException exception)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The quotation changed while the update was being committed.",
                exception);
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException postgres &&
                  postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
                  string.Equals(
                      postgres.ConstraintName,
                      QuotationNumberIndex,
                      StringComparison.Ordinal))
        {
            // No deberia alcanzarse en la practica -- el numero lo asigna
            // IQuotationNumberGenerator con un contador atomico por tenant -- pero traducido
            // igual: un 500 con el nombre de la constraint adentro no le dice nada al llamador.
            throw new QuotationsDomainException(
                "quotation.quotation.number_taken",
                "Another quotation in this tenant already uses that number.");
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException postgres &&
                  postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
                  string.Equals(
                      postgres.ConstraintName,
                      OrderQuotationIndex,
                      StringComparison.Ordinal))
        {
            throw new QuotationsDomainException(
                "quotation.quotation.already_converted",
                "This quotation was already converted to an order.");
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException postgres &&
                  postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
                  string.Equals(
                      postgres.ConstraintName,
                      OrderNumberIndex,
                      StringComparison.Ordinal))
        {
            throw new QuotationsDomainException(
                "order.order.number_taken",
                "Another order in this tenant already uses that number.");
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException postgres &&
                  postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
                  string.Equals(
                      postgres.ConstraintName,
                      OrderExternalKeyIndex,
                      StringComparison.Ordinal))
        {
            throw new QuotationsDomainException(
                ExternalOrderErrors.ExternalKeyTaken,
                "Another order from this source already uses that external key.");
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException postgres &&
                  postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
                  string.Equals(
                      postgres.ConstraintName,
                      QuotationExternalKeyIndex,
                      StringComparison.Ordinal))
        {
            throw new QuotationsDomainException(
                ExternalQuotationErrors.ExternalKeyTaken,
                "Another quotation already uses that external key.");
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException postgres &&
                  postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
                  string.Equals(
                      postgres.ConstraintName,
                      CarrierNameIndex,
                      StringComparison.Ordinal))
        {
            throw new QuotationsDomainException(
                "quotations.carrier.name_taken",
                "Ya hay una transportadora con ese nombre o con alguno de esos nombres externos.");
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException postgres &&
                  postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
                  string.Equals(
                      postgres.ConstraintName,
                      OrdersExportLayoutKey,
                      StringComparison.Ordinal))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The orders export layout was created by another request while this one was being committed.",
                exception);
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException postgres &&
                  postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
                  (string.Equals(postgres.ConstraintName, QuotationSettingsKey, StringComparison.Ordinal) ||
                   string.Equals(postgres.ConstraintName, MinimumTotalsKey, StringComparison.Ordinal)))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The quotation settings were saved by another request while this one was being committed.",
                exception);
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException postgres &&
                  postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
                  string.Equals(postgres.ConstraintName, CommentFileIndex, StringComparison.Ordinal))
        {
            throw new QuotationsDomainException(
                ProjectErrors.CommentFileInvalid,
                "Un archivo del comentario ya está en otro comentario.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["FileIds"] = ["Este archivo ya está en otro comentario: súbelo de nuevo."],
                });
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException postgres &&
                  postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
                  string.Equals(postgres.ConstraintName, OrderPartyRoleIndex, StringComparison.Ordinal))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The order party was written by another process while this one was being committed.",
                exception);
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException postgres &&
                  postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
                  string.Equals(postgres.ConstraintName, OrderRequestedLinesKey, StringComparison.Ordinal))
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The order was changed by another request while this one was being committed.",
                exception);
        }
    }
}
