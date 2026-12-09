namespace Cogito.Supervisor.Connection.Tests;

/// <summary>
/// The problem types a refusal is named by, which the platform's own tests pin from its side (ADR-0334), and what the
/// client makes of each.
/// </summary>
public sealed class RefusalsTests
{
    [Test]
    [Arguments("urn:cogito2:supervisor:disabled", Refusal.Disabled)]
    [Arguments("urn:cogito2:harness:disabled", Refusal.Disabled)]
    [Arguments("urn:cogito2:supervisor:tenant-disabled", Refusal.TenantNotEnabled)]
    [Arguments("urn:cogito2:harness:tenant-disabled", Refusal.TenantNotEnabled)]
    [Arguments("urn:cogito2:supervisor:account-removed", Refusal.AccountRemoved)]
    [Arguments("urn:cogito2:harness:account-removed", Refusal.AccountRemoved)]
    [Arguments("urn:cogito2:supervisor:account-suspended", Refusal.AccountSuspended)]
    [Arguments("urn:cogito2:harness:account-suspended", Refusal.AccountSuspended)]
    [Arguments("urn:cogito2:supervisor:deleted", Refusal.Deleted)]
    [Arguments("urn:cogito2:harness:deleted", Refusal.Deleted)]
    [Arguments("urn:cogito2:harness:replaced", Refusal.Replaced)]
    [Arguments("urn:cogito2:supervisor:plan-limit", Refusal.PlanLimit)]
    [Arguments("urn:cogito2:supervisor:kind-not-offered", Refusal.KindNotOffered)]
    [Arguments("urn:cogito2:supervisor:not-official", Refusal.NotOfficial)]
    [Arguments("urn:cogito2:harness:a-reason-not-known-yet", Refusal.Disabled)]
    [Arguments("https://tools.ietf.org/html/rfc9110#section-15.5.4", Refusal.Disabled)]
    [Arguments(null, Refusal.Disabled)]
    public async Task AProblemTypeNamesItsRefusal(string? type, Refusal refusal) =>
        await Assert.That(Refusals.FromProblemType(type)).IsEqualTo(refusal);

    [Test]
    [Arguments(Refusal.Disabled, 3, false)]
    [Arguments(Refusal.TenantNotEnabled, 3, false)]
    [Arguments(Refusal.AccountRemoved, 3, false)]
    [Arguments(Refusal.AccountSuspended, 3, false)]
    [Arguments(Refusal.Deleted, 5, true)]
    [Arguments(Refusal.Replaced, 5, true)]
    [Arguments(Refusal.PlanLimit, 3, false)]
    [Arguments(Refusal.KindNotOffered, 3, false)]
    [Arguments(Refusal.NotOfficial, 3, false)]
    public async Task ARefusalThatCanBeUndoneExitsThreeAndOneForGoodFive(Refusal refusal, int exitCode, bool final)
    {
        await Assert.That(refusal.ExitCode()).IsEqualTo(exitCode);
        await Assert.That(refusal.IsFinal()).IsEqualTo(final);
    }

    // Feature 0048, F9: the plan limit says why in its own words, and what the owner does
    [Test]
    public async Task ThePlanLimitSaysWhyAndWhatToDo()
    {
        await Assert.That(Refusal.PlanLimit.Reason()).IsEqualTo("the account's plan allows no more supervisors");
        await Assert.That(Refusal.PlanLimit.Remedy()).Contains("new connection key");
    }

    // Feature 0052, F2-F3, ADR-0073: the plan's refusals at enrolment say why in their own words, and what the owner does
    [Test]
    public async Task AKindThePlanDoesNotOfferSaysWhyAndWhatToDo()
    {
        await Assert.That(Refusal.KindNotOffered.Reason()).IsEqualTo("the account's plan does not offer this supervisor's kind");
        await Assert.That(Refusal.KindNotOffered.Remedy()).IsEqualTo("change the plan to one that offers it, or run a kind it offers");
    }

    [Test]
    public async Task ABuildThatIsNotOfficialSaysWhyAndWhatToDo()
    {
        await Assert.That(Refusal.NotOfficial.Reason()).IsEqualTo("the account's plan admits only official supervisors, and this is not an official build");
        await Assert.That(Refusal.NotOfficial.Remedy()).IsEqualTo("run an official release of this supervisor, or change the plan");
    }
}
