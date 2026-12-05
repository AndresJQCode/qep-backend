using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.UnitTests.Inventory;

public sealed class SerialUnitTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Owner = Guid.CreateVersion7();
    private static readonly Guid Variant = Guid.CreateVersion7();
    private static readonly Guid Supplier = Guid.CreateVersion7();

    // Spec serie §5.2: nace en la ubicación virtual de origen, suelta y sin lote; el ledger la mueve al destino en el mismo lote.
    [Fact]
    public void ARegisteredSerialIsBornLooseAtTheVirtualSource()
    {
        var unit = SerialUnit.Register(Tenant, Owner, Variant, "  IMEI-1  ", Supplier, StockStatus.Available);

        Assert.NotEqual(Guid.Empty, unit.Id);
        Assert.Equal(Tenant, unit.TenantId);
        Assert.Equal(Owner, unit.OwnerId);
        Assert.Equal(Variant, unit.VariantId);
        Assert.Equal("IMEI-1", unit.Serial);
        Assert.Equal(Supplier, unit.CurrentLocationId);
        Assert.Equal(StockStatus.Available, unit.Status);
        Assert.Null(unit.HandlingUnitId);
        Assert.Null(unit.LotId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankSerialIsRejected(string serial) =>
        Assert.Throws<ArgumentException>(() => SerialUnit.Register(Tenant, Owner, Variant, serial, Supplier, StockStatus.Available));

    [Fact]
    public void ASerialLongerThanTheColumnIsRejected() =>
        Assert.Throws<ArgumentException>(() =>
            SerialUnit.Register(Tenant, Owner, Variant, new string('9', SerialUnit.MaxLength + 1), Supplier, StockStatus.Available));

    [Fact]
    public void MovingASerialTakesTheHandlingUnitOfTheDestination()
    {
        var unit = SerialUnit.Register(Tenant, Owner, Variant, "IMEI-1", Supplier, StockStatus.Available);
        var placa = Guid.CreateVersion7();
        var dock = Guid.CreateVersion7();

        unit.MoveTo(dock, StockStatus.Received, placa);

        Assert.Equal(dock, unit.CurrentLocationId);
        Assert.Equal(StockStatus.Received, unit.Status);
        Assert.Equal(placa, unit.HandlingUnitId);

        unit.MoveTo(Supplier, StockStatus.Available, null);

        Assert.Null(unit.HandlingUnitId);
    }

    // Spec serie §5.3 (D-8): una serie devuelta que vuelve a entrar toma el dueño del documento.
    [Fact]
    public void AReenteringSerialTakesTheOwnerOfTheDocument()
    {
        var unit = SerialUnit.Register(Tenant, Owner, Variant, "IMEI-1", Supplier, StockStatus.Available);
        var other = Guid.CreateVersion7();

        unit.Reenter(other);

        Assert.Equal(other, unit.OwnerId);
    }

    // Spec serie D-6: los 422 de serie dicen qué textos fallaron, para que la app marque cuál de los escaneos sobra.
    [Fact]
    public void ASerialExceptionCarriesTheFailingSerials()
    {
        var exception = new SerialException(WmsErrorCodes.SerialUnknown, "No conocemos esa serie.", ["A", "B"]);

        Assert.Equal("wms.serial.unknown", exception.Code);
        Assert.Equal(["A", "B"], (IReadOnlyList<string>)exception.ProblemExtensions["serials"]!);
    }
}
