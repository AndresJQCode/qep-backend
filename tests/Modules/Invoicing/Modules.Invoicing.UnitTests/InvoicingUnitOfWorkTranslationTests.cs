using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Modules.Invoicing.Domain;
using Modules.Invoicing.Infrastructure.Persistence;
using Npgsql;

namespace Modules.Invoicing.UnitTests;

/// <summary>
/// Spec 2026-12-15 §2: las violaciones de los índices únicos se traducen por el <b>nombre</b> del índice, no sólo por el SqlState 23505:
/// el candado del pedido da la respuesta amable y el índice cierra la carrera.
/// </summary>
public sealed class InvoicingUnitOfWorkTranslationTests
{
    private static DbUpdateException UniqueViolation(string constraint) =>
        new("save", new PostgresException("duplicate", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation, constraintName: constraint));

    [Fact]
    public void ASecondCurrentInvoiceOfTheSameKindIsAlreadyExists()
    {
        var translated = InvoicingUnitOfWork.Translate(UniqueViolation(InvoicingDbContext.InvoicesTenantOrderKindIndex));

        var conflict = Assert.IsType<ResourceConflictException>(translated);
        Assert.Equal("invoicing.invoice.already_exists", conflict.Code);
    }

    [Fact]
    public void ASecondCurrentInvoiceOfTheSameProjectChargeIsAlreadyExists()
    {
        var translated = InvoicingUnitOfWork.Translate(UniqueViolation(InvoicingDbContext.InvoicesTenantProjectChargeIndex));

        var conflict = Assert.IsType<ResourceConflictException>(translated);
        Assert.Equal("invoicing.invoice.already_exists", conflict.Code);
    }

    // Dos tandas a la vez con el mismo pedido: el índice cierra la carrera con el mismo 409 que da la consulta del handler.
    [Fact]
    public void AnOpenItemOfTheSameOrderIsOrderInProgress()
    {
        var translated = InvoicingUnitOfWork.Translate(UniqueViolation(InvoicingDbContext.InvoiceBatchItemsTenantOrderOpenIndex));

        var conflict = Assert.IsType<ResourceConflictException>(translated);
        Assert.Equal("invoicing.batch.order_in_progress", conflict.Code);
    }

    [Fact]
    public void AnotherUniqueIndexIsNotTranslated() =>
        Assert.Null(InvoicingUnitOfWork.Translate(UniqueViolation("IX_other")));

    [Fact]
    public void ALostVersionIsAConcurrencyConflictEvenThoughItInheritsFromDbUpdateException()
    {
        var translated = InvoicingUnitOfWork.Translate(new DbUpdateConcurrencyException("lost"));

        Assert.IsType<RequestConcurrencyException>(translated);
    }
}
