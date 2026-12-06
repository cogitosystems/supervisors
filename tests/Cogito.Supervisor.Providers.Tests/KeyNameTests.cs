namespace Cogito.Supervisor.Providers.Tests;

/// <summary>
/// A harness's key name, <see cref="SetupActions.KeyNameOf"/> (feature 0036 R3, ADR-0059): <c>key_of</c> when it names
/// another harness, otherwise the harness itself, as 32 lower-case hexadecimal digits.
/// </summary>
public sealed class KeyNameTests
{
    private static readonly string Harness = Guid.NewGuid().ToString("N");

    [Test]
    public async Task WithoutKeyOfTheKeyNameIsTheHarness()
    {
        var work = new FakeWork(FakeWork.Deploy(Harness));

        await Assert.That(SetupActions.KeyNameOf(work)).IsEqualTo(Harness);
        await Assert.That(SetupActions.ReadsAnothersKey(work)).IsFalse();
    }

    [Test]
    public async Task KeyOfNamingAnotherHarnessIsTheKeyName()
    {
        var other = Guid.NewGuid().ToString("N");
        var work = new FakeWork(FakeWork.Deploy(Harness) with { KeyOf = other.ToUpperInvariant() });

        await Assert.That(SetupActions.KeyNameOf(work)).IsEqualTo(other);
        await Assert.That(SetupActions.ReadsAnothersKey(work)).IsTrue();
    }

    // Scenario: key_of naming the harness itself is its own key
    [Test]
    public async Task KeyOfNamingTheHarnessItselfIsAsNone()
    {
        var work = new FakeWork(FakeWork.Deploy(Harness) with { KeyOf = Harness });

        await Assert.That(SetupActions.KeyNameOf(work)).IsEqualTo(Harness);
        await Assert.That(SetupActions.ReadsAnothersKey(work)).IsFalse();
    }
}
