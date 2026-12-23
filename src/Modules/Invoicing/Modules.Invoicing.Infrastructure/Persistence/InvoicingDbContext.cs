using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Modules.Audit.Domain;
using Modules.Audit.Infrastructure.Persistence;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Infrastructure.Persistence;

public sealed class InvoicingDbContext(DbContextOptions<InvoicingDbContext> options)
    : DbContext(options)
{
    public const string Schema = "invoicing";

    /// <summary>La conexión sólo la usa una empresa del tenant (spec 2026-12-15 §2): el índice que cierra la carrera de dos empresas
    /// que piden la misma. <c>InvoicingUnitOfWork</c> lo traduce a 409 <c>connection_taken</c> por su nombre.</summary>
    public const string TenantConnectionIndex = "IX_company_providers_tenant_connection";

    /// <summary>La llave de la fila: dos peticiones que crean la asignación de la misma empresa a la vez chocan aquí y la perdedora
    /// recibe 412, como si hubiera mandado una versión vieja.</summary>
    public const string PrimaryKeyName = "PK_company_providers";

    /// <summary>Una factura vigente por pedido y tipo (todo menos <c>Rejected</c>, <c>Failed</c> y <c>Annulled</c>). El candado del
    /// pedido da la respuesta amable; este índice cierra la carrera. <c>InvoicingUnitOfWork</c> lo traduce por nombre a
    /// <c>409 invoicing.invoice.already_exists</c>.</summary>
    public const string InvoicesTenantOrderKindIndex = "IX_invoices_tenant_order_kind";

    /// <summary>Un Cobro de proyecto tiene a lo sumo una factura vigente (sin flete aparte, así que no lleva el tipo).</summary>
    public const string InvoicesTenantProjectChargeIndex = "IX_invoices_tenant_project_charge";

    /// <summary>Un pedido está a lo sumo en un ítem sin terminar (<c>Pending</c> o <c>Sending</c>). El handler consulta antes para decir
    /// cuáles chocan; este índice cierra la carrera. <c>InvoicingUnitOfWork</c> lo traduce por nombre a
    /// <c>409 invoicing.batch.order_in_progress</c>.</summary>
    public const string InvoiceBatchItemsTenantOrderOpenIndex = "IX_invoice_batch_items_tenant_order_open";

    public DbSet<CompanyInvoicingProvider> CompanyProviders => Set<CompanyInvoicingProvider>();

    internal DbSet<Invoice> Invoices => Set<Invoice>();

    internal DbSet<InvoiceBatch> InvoiceBatches => Set<InvoiceBatch>();

    internal DbSet<InvoiceBatchItem> InvoiceBatchItems => Set<InvoiceBatchItem>();

    internal DbSet<InvoicingCallFailure> CallFailures => Set<InvoicingCallFailure>();

    // Proyección de escritura de audit.entries (ExcludeFromMigrations): el módulo Audit es dueño de la tabla.
    internal DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        AuditDbContext.ConfigureEntry(modelBuilder, ownsTable: false);
        ConfigureCompanyProvider(modelBuilder);
        ConfigureInvoice(modelBuilder);
        ConfigureInvoiceBatch(modelBuilder);
        ConfigureCallFailure(modelBuilder);
    }

    // La empresa es una referencia blanda: otro esquema, sin FK. El borrado de una empresa lo frena CompanyUsageChecker (la fila con
    // conexión cuenta como uso) y el candado de referencias de la empresa serializa la carrera con quien la asigna.
    private static void ConfigureCompanyProvider(ModelBuilder modelBuilder)
    {
        var entity = modelBuilder.Entity<CompanyInvoicingProvider>();
        entity.ToTable("company_providers", Schema, table =>
            table.HasCheckConstraint("CK_company_providers_pair", "(provider_key IS NULL) = (connection_id IS NULL)"));
        entity.HasKey(value => new { value.TenantId, value.CompanyId }).HasName(PrimaryKeyName);
        entity.Property(value => value.TenantId).HasColumnName("tenant_id");
        entity.Property(value => value.CompanyId).HasColumnName("company_id");
        entity.Property(value => value.ProviderKey)
            .HasColumnName("provider_key")
            .HasMaxLength(CompanyInvoicingProvider.ProviderKeyMaxLength);
        entity.Property(value => value.ConnectionId).HasColumnName("connection_id");
        entity.Property(value => value.Version)
            .HasColumnName("version")
            .HasColumnType("bigint")
            .IsConcurrencyToken();
        entity.Property(value => value.CreatedAt).HasColumnName("created_at");
        entity.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        entity.Ignore(value => value.Invoices);
        // Postgres trata los NULL como distintos en un índice único: las filas sin proveedor no chocan entre sí.
        entity.HasIndex(value => new { value.TenantId, value.ConnectionId })
            .IsUnique()
            .HasDatabaseName(TenantConnectionIndex);
    }

    // Las facturas: una fila por documento pedido al proveedor. Sin FKs a otros esquemas (conexión, pedido y usuario son referencias
    // blandas). La petición va en texto y no en jsonb: jsonb la normalizaría y cambiaría los bytes que un reintento reenvía.
    private static void ConfigureInvoice(ModelBuilder modelBuilder)
    {
        var invoice = modelBuilder.Entity<Invoice>();
        // Un solo origen: un pedido o un Cobro de proyecto, nunca los dos ni ninguno.
        invoice.ToTable("invoices", Schema, table =>
            table.HasCheckConstraint("CK_invoices_source", "(order_id IS NULL) <> (project_charge_id IS NULL)"));
        invoice.HasKey(value => value.Id).HasName("PK_invoices");
        invoice.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        invoice.Property(value => value.TenantId).HasColumnName("tenant_id");
        invoice.Property(value => value.ProviderKey).HasColumnName("provider_key").HasMaxLength(Invoice.ProviderKeyMaxLength);
        invoice.Property(value => value.ConnectionId).HasColumnName("connection_id");
        invoice.Property(value => value.StaleAfter).HasColumnName("stale_after");
        invoice.Property(value => value.SendLease).HasColumnName("send_lease");
        invoice.Property(value => value.MissingResolutionDelay).HasColumnName("missing_resolution_delay");
        invoice.Property(value => value.OrderId).HasColumnName("order_id");
        invoice.Property(value => value.ProjectChargeId).HasColumnName("project_charge_id");
        invoice.Property(value => value.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16);
        invoice.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        invoice.Property(value => value.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(Invoice.KeyMaxLength);
        invoice.Property(value => value.RequestJson).HasColumnName("request_json").HasColumnType("text");
        invoice.Property(value => value.ProviderInvoiceId).HasColumnName("provider_invoice_id").HasMaxLength(Invoice.ProviderIdMaxLength);
        invoice.Property(value => value.Number).HasColumnName("number").HasMaxLength(Invoice.NumberMaxLength);
        invoice.Property(value => value.Cufe).HasColumnName("cufe").HasMaxLength(Invoice.CufeMaxLength);
        invoice.Property(value => value.ProviderTotal).HasColumnName("provider_total").HasPrecision(18, 2);
        invoice.Property(value => value.ExpectedPaymentsTotal).HasColumnName("expected_payments_total").HasPrecision(18, 2);
        invoice.Property(value => value.ErrorCode).HasColumnName("error_code").HasMaxLength(Invoice.ErrorCodeMaxLength);
        invoice.Property(value => value.ErrorDetail).HasColumnName("error_detail").HasMaxLength(Invoice.ErrorDetailMaxLength);
        invoice.Property(value => value.Attempts).HasColumnName("attempts");
        invoice.Property(value => value.OrderVersion).HasColumnName("order_version");
        invoice.Property(value => value.OrderChanged).HasColumnName("order_changed");
        invoice.Property(value => value.SendingSince).HasColumnName("sending_since");
        invoice.Property(value => value.UnansweredAt).HasColumnName("unanswered_at");
        invoice.Property(value => value.LastUnansweredAt).HasColumnName("last_unanswered_at");
        invoice.Property(value => value.CreatedBy).HasColumnName("created_by");
        invoice.Property(value => value.CreatedAt).HasColumnName("created_at");
        invoice.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        // Una vigente por pedido y tipo. Parcial por el texto del estado: Rejected, Failed y Annulled liberan el pedido.
        invoice.HasIndex(value => new { value.TenantId, value.OrderId, value.Kind })
            .IsUnique()
            .HasDatabaseName(InvoicesTenantOrderKindIndex)
            .HasFilter("status NOT IN ('Rejected', 'Failed', 'Annulled')");
        // Una vigente por Cobro de proyecto, con la misma lista de estados. Parcial también por el cobro: las de pedido no entran.
        invoice.HasIndex(value => new { value.TenantId, value.ProjectChargeId })
            .IsUnique()
            .HasDatabaseName(InvoicesTenantProjectChargeIndex)
            .HasFilter("project_charge_id IS NOT NULL AND status NOT IN ('Rejected', 'Failed', 'Annulled')");
        // La consulta de «¿hay una abierta?» de la marca manual (Pending y Unknown), por pedido.
        invoice.HasIndex(value => new { value.TenantId, value.OrderId }).HasDatabaseName("IX_invoices_tenant_order");
        // Lo que frena cambiar el proveedor de una empresa: las abiertas (Pending y Unknown) de su conexión.
        invoice.HasIndex(value => new { value.TenantId, value.ConnectionId })
            .HasDatabaseName("IX_invoices_tenant_connection_status")
            .HasFilter("status IN ('Pending', 'Unknown')");
    }

    // Spec 2026-12-16: las llamadas a un Proveedor de facturación que fallaron. Append-only; la expiración (7 días) la hace
    // InvoicingCallFailureLog al escribir.
    private static void ConfigureCallFailure(ModelBuilder modelBuilder)
    {
        var failure = modelBuilder.Entity<InvoicingCallFailure>();
        failure.ToTable("call_failures", Schema);
        failure.HasKey(value => value.Id).HasName("PK_call_failures");
        failure.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        failure.Property(value => value.TenantId).HasColumnName("tenant_id");
        failure.Property(value => value.ProviderKey).HasColumnName("provider_key").HasMaxLength(InvoicingCallFailure.ProviderKeyMaxLength);
        failure.Property(value => value.ConnectionId).HasColumnName("connection_id");
        failure.Property(value => value.Operation).HasColumnName("operation").HasMaxLength(InvoicingCallFailure.OperationMaxLength);
        failure.Property(value => value.Method).HasColumnName("method").HasMaxLength(InvoicingCallFailure.MethodMaxLength);
        failure.Property(value => value.Path).HasColumnName("path").HasMaxLength(InvoicingCallFailure.PathMaxLength);
        failure.Property(value => value.Status).HasColumnName("status");
        failure.Property(value => value.Reason).HasColumnName("reason").HasMaxLength(InvoicingCallFailure.ReasonMaxLength);
        failure.Property(value => value.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(InvoicingCallFailure.IdempotencyKeyMaxLength);
        failure.Property(value => value.ProviderInvoiceId).HasColumnName("provider_invoice_id").HasMaxLength(InvoicingCallFailure.ProviderInvoiceIdMaxLength);
        failure.Property(value => value.RequestCurl).HasColumnName("request_curl").HasColumnType("text");
        failure.Property(value => value.ResponseBody).HasColumnName("response_body").HasColumnType("text");
        failure.Property(value => value.SubjectId).HasColumnName("subject_id");
        failure.Property(value => value.TraceId).HasColumnName("trace_id").HasMaxLength(InvoicingCallFailure.TraceIdMaxLength);
        failure.Property(value => value.OccurredAt).HasColumnName("occurred_at");
        // La lista del tenant, de la más nueva a la más vieja; y la expiración, que busca lo vencido de todos los tenants.
        failure.HasIndex(value => new { value.TenantId, value.OccurredAt }).IsDescending(false, true).HasDatabaseName("IX_call_failures_tenant_occurred");
        failure.HasIndex(value => value.OccurredAt).HasDatabaseName("IX_call_failures_occurred");
    }

    // Las tandas de facturación: una fila por tanda y una por pedido. Sin FKs a otros esquemas (pedido y usuario son referencias
    // blandas); los ítems se borran con su tanda.
    private static void ConfigureInvoiceBatch(ModelBuilder modelBuilder)
    {
        var batch = modelBuilder.Entity<InvoiceBatch>();
        batch.ToTable("invoice_batches", Schema);
        batch.HasKey(value => value.Id).HasName("PK_invoice_batches");
        batch.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        batch.Property(value => value.TenantId).HasColumnName("tenant_id");
        batch.Property(value => value.RequestedBy).HasColumnName("requested_by");
        batch.Property(value => value.CreatedAt).HasColumnName("created_at");
        batch.Property(value => value.FinishedAt).HasColumnName("finished_at");
        batch.Ignore(value => value.IsFinished);
        batch.HasIndex(value => new { value.TenantId, value.CreatedAt }).HasDatabaseName("IX_invoice_batches_tenant_created");
        batch.HasMany(value => value.Items).WithOne().HasForeignKey(item => item.BatchId).OnDelete(DeleteBehavior.Cascade);
        batch.Navigation(value => value.Items).UsePropertyAccessMode(PropertyAccessMode.Field);

        var item = modelBuilder.Entity<InvoiceBatchItem>();
        item.ToTable("invoice_batch_items", Schema);
        item.HasKey(value => value.Id).HasName("PK_invoice_batch_items");
        item.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        item.Property(value => value.BatchId).HasColumnName("batch_id");
        item.Property(value => value.TenantId).HasColumnName("tenant_id");
        item.Property(value => value.OrderId).HasColumnName("order_id");
        item.Property(value => value.Position).HasColumnName("position");
        item.Property(value => value.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        item.Property(value => value.ErrorCode).HasColumnName("error_code").HasMaxLength(InvoiceBatchItem.ErrorCodeMaxLength);
        item.Property(value => value.MissingCodes)
            .HasColumnName("missing_codes")
            .HasMaxLength(InvoiceBatchItem.MissingCodesMaxLength)
            .HasConversion(
                codes => string.Join(',', codes),
                text => text.Length == 0 ? Array.Empty<string>() : text.Split(',', StringSplitOptions.None),
                new ValueComparer<IReadOnlyList<string>>(
                    (left, right) => left!.SequenceEqual(right!),
                    codes => codes.Aggregate(0, (hash, code) => HashCode.Combine(hash, code)),
                    codes => codes.ToArray()));
        item.Property(value => value.InvoiceNumber).HasColumnName("invoice_number").HasMaxLength(InvoiceBatchItem.InvoiceNumberMaxLength);
        // Referencia blanda a invoicing.invoices, como order_id: sin FK.
        item.Property(value => value.InvoiceId).HasColumnName("invoice_id");
        item.Property(value => value.PaymentsJson).HasColumnName("payments_json").HasColumnType("text");
        item.Property(value => value.OrderMarkFailed).HasColumnName("order_mark_failed").HasDefaultValue(false);
        item.Property(value => value.Attempts).HasColumnName("attempts");
        item.Property(value => value.AvailableAt).HasColumnName("available_at");
        item.Property(value => value.LeaseUntil).HasColumnName("lease_until");
        item.Property(value => value.UpdatedAt).HasColumnName("updated_at");
        // Un pedido una sola vez por tanda.
        item.HasIndex(value => new { value.BatchId, value.OrderId }).IsUnique().HasDatabaseName("IX_invoice_batch_items_batch_order");
        // El reclamo del worker: lo pendiente por hora y lo reclamado por vencimiento del lease. Sólo lo no resuelto.
        item.HasIndex(value => new { value.Status, value.AvailableAt })
            .HasDatabaseName("IX_invoice_batch_items_claim")
            .HasFilter("status IN ('Pending', 'Sending')");
        // Un pedido en una sola tanda sin terminar.
        item.HasIndex(value => new { value.TenantId, value.OrderId })
            .IsUnique()
            .HasDatabaseName(InvoiceBatchItemsTenantOrderOpenIndex)
            .HasFilter("status IN ('Pending', 'Sending')");
        item.Ignore(value => value.IsSettled);
    }
}
