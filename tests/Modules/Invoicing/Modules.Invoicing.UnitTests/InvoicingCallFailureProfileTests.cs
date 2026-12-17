using Modules.Invoicing.Application;

namespace Modules.Invoicing.UnitTests;

/// <summary>Spec 2026-12-16, CA-2: lo que cada Proveedor de facturación declara de sus llamadas fallidas. Uno que no declara qué
/// enmascara no se puede registrar sin que algo falle.</summary>
public sealed class InvoicingCallFailureProfileTests
{
    private static readonly InvoicingCredentialMask Mask = new("X-Fake-Key", "<FAKE_KEY>");

    [Fact]
    public void AProfileNeedsOperationsAndMasks()
    {
        Assert.Throws<ArgumentException>(() => new InvoicingCallFailureProfile([], [Mask]));
        Assert.Throws<ArgumentException>(() => new InvoicingCallFailureProfile(["Send"], []));
    }

    [Fact]
    public void AnOperationIsNotBlankAndAtMostForty()
    {
        Assert.Throws<ArgumentException>(() => new InvoicingCallFailureProfile([" "], [Mask]));
        Assert.Throws<ArgumentException>(() => new InvoicingCallFailureProfile([new string('o', 41)], [Mask]));
        Assert.Equal(40, Assert.Single(new InvoicingCallFailureProfile([new string('o', 40)], [Mask]).Operations).Length);
    }

    [Fact]
    public void AMaskNeedsItsCredentialAndItsPlaceholder()
    {
        Assert.Throws<ArgumentException>(() => new InvoicingCredentialMask(" ", "<FAKE_KEY>"));
        Assert.Throws<ArgumentException>(() => new InvoicingCredentialMask("X-Fake-Key", " "));
    }

    [Fact]
    public void AValidProfileKeepsWhatItWasGiven()
    {
        var profile = new InvoicingCallFailureProfile(["Send", "Read"], [Mask]);

        Assert.Equal(["Send", "Read"], profile.Operations);
        Assert.Equal(("X-Fake-Key", "<FAKE_KEY>"), (profile.Masks[0].Credential, profile.Masks[0].Placeholder));
    }
}
