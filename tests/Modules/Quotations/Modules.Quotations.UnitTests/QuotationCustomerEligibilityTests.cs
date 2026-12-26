using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>Spec 2026-10-10 §6.3 (RF10): un incompleto es <c>client_incomplete</c>, antes que
/// <c>client_cuc_missing</c> (un incompleto tampoco tiene CUC, y la pantalla tiene que decir «completa la ficha»).</summary>
public sealed class QuotationCustomerEligibilityTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();

    private static QuotationCustomerRef Ref(string? cuc, bool isActive = true, bool isComplete = true, Guid? tenantId = null) =>
        new(ClientId, tenantId ?? TenantId, cuc, isActive, "Laura", null, null, WithRetention: false, VatSurplus: false, IsComplete: isComplete);

    [Theory]
    [InlineData(null, true, false, "quotation.quotation.client_incomplete")]
    [InlineData("CLI08000001", false, false, "quotation.quotation.client_incomplete")]
    [InlineData(null, true, true, "quotation.quotation.client_cuc_missing")]
    [InlineData("CLI08000001", false, true, "quotation.quotation.client_inactive")]
    public void TheChecksRunInOrder(string? cuc, bool isActive, bool isComplete, string expectedCode)
    {
        var error = Assert.Throws<QuotationsDomainException>(() => QuotationCustomerEligibility.Ensure(Ref(cuc, isActive, isComplete), TenantId, ClientId));
        Assert.Equal(expectedCode, error.Code);
    }

    [Fact]
    public void AnotherTenantIsStillNotFoundEvenIfIncomplete()
    {
        var error = Assert.Throws<QuotationsDomainException>(() =>
            QuotationCustomerEligibility.Ensure(Ref(null, isComplete: false, tenantId: Guid.CreateVersion7()), TenantId, ClientId));
        Assert.Equal("quotation.quotation.client_not_found", error.Code);
    }

    [Fact]
    public void ACompleteActiveCustomerWithCucPasses() =>
        QuotationCustomerEligibility.Ensure(Ref("CLI08000001"), TenantId, ClientId);

    // Cliente de otra empresa, ficha incompleta, sin CUC e inactivo: los cuatro rechazos.
    public static TheoryData<string?, bool, bool, bool, string> Rejections => new()
    {
        { "CLI08000001", true, true, true, "quotation.quotation.client_not_found" },
        { null, true, false, false, "quotation.quotation.client_incomplete" },
        { null, true, true, false, "quotation.quotation.client_cuc_missing" },
        { "CLI08000001", false, true, false, "quotation.quotation.client_inactive" },
    };

    // Los mismos textos sirven al cotizar, cambiar el cliente, enviar y convertir: ninguno nombra la acción.
    [Theory]
    [InlineData("CLI08000001", true, true, true, "El cliente no existe en tu empresa.")]
    [InlineData(null, true, false, false, "La ficha del cliente está incompleta. Complétala primero.")]
    [InlineData(null, true, true, false, "El cliente no tiene CUC. Completa su ficha primero.")]
    [InlineData("CLI08000001", false, true, false, "El cliente está inactivo.")]
    public void EachRejectionSaysItInWordsThatFitEveryAction(
        string? cuc, bool isActive, bool isComplete, bool otherTenant, string message) =>
        Assert.Equal(message, Rejected(cuc, isActive, isComplete, otherTenant, field: null).Message);

    private static QuotationsDomainException Rejected(
        string? cuc, bool isActive, bool isComplete, bool otherTenant, string? field) =>
        Assert.Throws<QuotationsDomainException>(() => QuotationCustomerEligibility.Ensure(
            Ref(cuc, isActive, isComplete, otherTenant ? Guid.CreateVersion7() : null), TenantId, ClientId, field));

    [Theory]
    [MemberData(nameof(Rejections))]
    public void WithAFieldEachErrorMarksIt(string? cuc, bool isActive, bool isComplete, bool otherTenant, string code)
    {
        var error = Rejected(cuc, isActive, isComplete, otherTenant, "CustomerId");

        Assert.Equal(code, error.Code);
        var marked = Assert.Single(error.FieldErrors);
        Assert.Equal("CustomerId", marked.Key);
        Assert.Equal([error.Message], marked.Value);
    }

    [Theory]
    [MemberData(nameof(Rejections))]
    public void WithoutAFieldThereAreNoFieldErrors(string? cuc, bool isActive, bool isComplete, bool otherTenant, string code)
    {
        var error = Rejected(cuc, isActive, isComplete, otherTenant, field: null);

        Assert.Equal(code, error.Code);
        Assert.Empty(error.FieldErrors);
    }
}
