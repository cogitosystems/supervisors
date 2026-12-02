namespace Cogito.Supervisor.Connection.Tests;

/// <summary>A connection key is needed on a node's first run alone: it is saved in the node's own store (spike #138).</summary>
public sealed class SavedConnectionTests : EnrollmentTestBase
{
    private static readonly ConnectionKey First = new(new Uri("http://localhost:5003/"), "first-node", "first-token");

    private static readonly ConnectionKey Second = new(new Uri("https://api.example/"), "second-node", "second-token");

    [Test]
    public async Task AGivenKeyIsUsedAndSaved()
    {
        using (var store = this.OpenStore())
        {
            await Assert.That(SavedConnection.LoadOrSave(First, store.Get, store.Set, "supervisor")).IsEqualTo(First);
        }

        using var reopened = this.OpenStore();
        await Assert.That(SavedConnection.LoadOrSave(null, reopened.Get, reopened.Set, "supervisor")).IsEqualTo(First);
    }

    [Test]
    public async Task NothingGivenOrSavedIsNoConnection()
    {
        using var store = this.OpenStore();

        await Assert.That(SavedConnection.LoadOrSave(null, store.Get, store.Set, "supervisor")).IsNull();
    }

    [Test]
    public async Task AGivenKeyReplacesTheSavedOne()
    {
        using var store = this.OpenStore();
        SavedConnection.LoadOrSave(First, store.Get, store.Set, "supervisor");

        SavedConnection.LoadOrSave(Second, store.Get, store.Set, "supervisor");

        await Assert.That(SavedConnection.LoadOrSave(null, store.Get, store.Set, "supervisor")).IsEqualTo(Second);
    }

    [Test]
    public async Task EachKindKeepsItsOwn()
    {
        using var store = this.OpenStore();
        SavedConnection.LoadOrSave(First, store.Get, store.Set, "supervisor");

        await Assert.That(SavedConnection.LoadOrSave(null, store.Get, store.Set, "harness")).IsNull();
    }

    // The gateway renews its identity key with each new connection key, so a restored store carries no usable identity (ADR-0260).
    [Test]
    public async Task ANewKeyRenewsTheIdentity()
    {
        using var store = this.OpenStore();
        void Renew() => store.Set(IdentityKeyName, IdentityKey.Create().ExportPrivateKey());

        SavedConnection.LoadOrSave(First, store.Get, store.Set, "harness", Renew);
        var first = store.Get(IdentityKeyName);

        SavedConnection.LoadOrSave(Second, store.Get, store.Set, "harness", Renew);
        var second = store.Get(IdentityKeyName);

        await Assert.That(first).IsNotNull();
        await Assert.That(second).IsNotNull();
        await Assert.That(second).IsNotEqualTo(first);
    }

    [Test]
    public async Task TheSavedKeyOrTheSameKeyGivenAgainKeepsTheIdentity()
    {
        using var store = this.OpenStore();
        var renewals = 0;
        SavedConnection.LoadOrSave(First, store.Get, store.Set, "harness", () => renewals++);

        // a later run with nothing given, and a service that passes the same key on every start
        SavedConnection.LoadOrSave(null, store.Get, store.Set, "harness", () => renewals++);
        SavedConnection.LoadOrSave(First, store.Get, store.Set, "harness", () => renewals++);

        await Assert.That(renewals).IsEqualTo(1);
    }
}
