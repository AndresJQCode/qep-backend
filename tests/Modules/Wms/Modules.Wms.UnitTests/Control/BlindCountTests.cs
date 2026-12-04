using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;

namespace Modules.Wms.UnitTests.Control;

/// <summary>Riesgo T8 #3 (opción A del owner, 2026-12-04): un conteo ciego ve juntos lo <c>Available</c> y lo <c>Received</c> del bin, y la
/// diferencia se reparte entre los dos.</summary>
public sealed class BlindCountTests
{
    private static Dictionary<StockStatus, decimal> OnHand(decimal available, decimal received) =>
        new() { [StockStatus.Available] = available, [StockStatus.Received] = received };

    private static string Format(IReadOnlyList<BlindCountShare> shares) =>
        string.Join(",", shares.Select(share => $"{share.Status}|{share.Delta.ToString(System.Globalization.CultureInfo.InvariantCulture)}"));

    [Theory]
    [InlineData(StockStatus.Available, "Available,Received")]
    [InlineData(StockStatus.Received, "Received,Available")]
    [InlineData(StockStatus.Damaged, "Damaged")]
    [InlineData(StockStatus.Quarantine, "Quarantine")]
    public void AvailableAndReceivedAreCountedTogetherAndTheVerifiedKeyGoesFirst(StockStatus status, string expected) =>
        Assert.Equal(expected, string.Join(",", BlindCount.StatusesCountedWith(status)));

    [Theory]
    // Faltó lo cruzado: sale de lo Available, que es lo que el faltante esperaba encontrar.
    [InlineData(-2, "Available|-2")]
    [InlineData(-1, "Available|-1")]
    // Faltó más de lo Available: el resto sale de lo Received.
    [InlineData(-4, "Available|-2,Received|-2")]
    [InlineData(-5, "Available|-2,Received|-3")]
    // Un sobrante es mercancía recibida sin almacenar: va a Received.
    [InlineData(1, "Received|1")]
    [InlineData(0, "")]
    public void TheDifferenceOfACountOfTheAvailableKeyIsTakenFromAvailableFirst(int delta, string expected) =>
        Assert.Equal(expected, Format(BlindCount.Split(StockStatus.Available, OnHand(2, 3), delta)));

    [Theory]
    // El conteo de lo Received (un QtyMismatch del Putaway) descuenta primero de lo Received: no toca lo cruzado mientras alcance.
    [InlineData(-3, "Received|-3")]
    [InlineData(-4, "Available|-1,Received|-3")]
    [InlineData(2, "Received|2")]
    public void TheDifferenceOfACountOfTheReceivedKeyIsTakenFromReceivedFirst(int delta, string expected) =>
        Assert.Equal(expected, Format(BlindCount.Split(StockStatus.Received, OnHand(2, 3), delta)));

    [Fact]
    public void AStatusOutsideTheDockKeepsTheWholeDifference() =>
        Assert.Equal(
            "Damaged|-1",
            Format(BlindCount.Split(StockStatus.Damaged, new Dictionary<StockStatus, decimal> { [StockStatus.Damaged] = 4 }, -1)));

    [Fact]
    public void ANegativeBalanceAbsorbsNothingAndTheRestStaysOnTheVerifiedKey() =>
        // Un saldo que el ledger dejó raro no hace perder la diferencia: lo que nadie absorbe queda en la clave verificada.
        Assert.Equal("Available|-3", Format(BlindCount.Split(StockStatus.Available, OnHand(-1, 0), -3)));
}
