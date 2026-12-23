using BuildingBlocks.Infrastructure;
using Npgsql;

namespace Bootstrapper.UnitTests;

/// <summary>
/// La regla de carrera de escritura que antes tenían cuatro módulos por separado (tarjeta 692): un interbloqueo (<c>40P01</c>) o una falla
/// de serialización (<c>40001</c>) en cualquier punto de la cadena de excepciones. Npgsql la envuelve en un <see cref="InvalidOperationException"/>
/// (falla transitoria) y <c>SaveChanges</c> en un <c>DbUpdateException</c>.
/// </summary>
public sealed class WriteRacesTests
{
    [Theory]
    [InlineData(PostgresErrorCodes.DeadlockDetected)]
    [InlineData(PostgresErrorCodes.SerializationFailure)]
    public void ADeadlockOrSerializationFailureIsAWriteRace(string sqlState) =>
        Assert.True(WriteRaces.IsRace(
            new InvalidOperationException("wrapper", new PostgresException("race", "ERROR", "ERROR", sqlState))));

    [Theory]
    [InlineData(PostgresErrorCodes.DeadlockDetected)]
    [InlineData(PostgresErrorCodes.SerializationFailure)]
    public void ABareRaceIsAWriteRace(string sqlState) =>
        Assert.True(WriteRaces.IsRace(new PostgresException("race", "ERROR", "ERROR", sqlState)));

    [Fact]
    public void AUniqueViolationIsNotAWriteRace() =>
        Assert.False(WriteRaces.IsRace(new PostgresException("dup", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation)));

    [Fact]
    public void AnExceptionWithoutADatabaseErrorIsNotAWriteRace() =>
        Assert.False(WriteRaces.IsRace(new InvalidOperationException("wrapper", new TimeoutException("slow"))));
}
