namespace Cogito.Supervisor.Connection;

/// <summary>
/// Why the platform refuses this node (ADR-0334): a <c>403</c> names it by its problem type. The client references no
/// model, so the problem types are the contract between the two, pinned by tests on both sides.
/// </summary>
public enum Refusal
{
    /// <summary>It is disabled (<c>…:disabled</c>), and is let back in once it is enabled. An unrecognised <c>403</c> is read as this.</summary>
    Disabled,

    /// <summary>Its tenant is not enabled (<c>…:tenant-disabled</c>), and it is let back in once the tenant is enabled.</summary>
    TenantNotEnabled,

    /// <summary>Its account was removed (<c>…:account-removed</c>), and it is let back in once the account is restored.</summary>
    AccountRemoved,

    /// <summary>Its account is suspended (<c>…:account-suspended</c>, ADR-0398), and it is let back in once support lifts it.</summary>
    AccountSuspended,

    /// <summary>It was deleted (<c>…:deleted</c>), for good.</summary>
    Deleted,

    /// <summary>The harness was given a new key, and this machine is no longer it (<c>urn:cogito2:harness:replaced</c>, ADR-0260), for good.</summary>
    Replaced,

    /// <summary>
    /// Its account's plan allows no more supervisors (<c>…:plan-limit</c>, at enrolment, protocol <c>1.9</c>, ADR-0067),
    /// and it may enrol once the plan does.
    /// </summary>
    PlanLimit,

    /// <summary>
    /// Its account's plan doesn't offer its kind (<c>…:kind-not-offered</c>, at enrolment, protocol <c>1.10</c>,
    /// ADR-0073), and it may enrol once the plan does.
    /// </summary>
    KindNotOffered,

    /// <summary>
    /// Its account's plan admits only Official supervisors, and its kind, version and build match no release
    /// (<c>…:not-official</c>, at enrolment, protocol <c>1.10</c>, ADR-0073); it may enrol as an official build, or once
    /// the plan admits it.
    /// </summary>
    NotOfficial,
}

/// <summary>A refusal's problem types, exit codes and words (ADR-0334).</summary>
public static class Refusals
{
    private const string Prefix = "urn:cogito2:";

    /// <summary>
    /// The refusal a <c>403</c>'s problem type names: <c>urn:cogito2:{supervisor|harness}:{reason}</c>. Anything else,
    /// a problem type this client does not know or none, is <see cref="Refusal.Disabled"/>, as every <c>403</c> was
    /// read before the platform named its reasons.
    /// </summary>
    public static Refusal FromProblemType(string? type)
    {
        if (type is null || !type.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return Refusal.Disabled;
        }

        return type[(type.LastIndexOf(':') + 1)..] switch
        {
            "tenant-disabled" => Refusal.TenantNotEnabled,
            "account-removed" => Refusal.AccountRemoved,
            "account-suspended" => Refusal.AccountSuspended,
            "deleted" => Refusal.Deleted,
            "replaced" => Refusal.Replaced,
            "plan-limit" => Refusal.PlanLimit,
            "kind-not-offered" => Refusal.KindNotOffered,
            "not-official" => Refusal.NotOfficial,
            _ => Refusal.Disabled,
        };
    }

    /// <summary>Whether nothing an owner does lets the node back in: it was deleted, or its harness was given a new key.</summary>
    public static bool IsFinal(this Refusal refusal) => refusal is Refusal.Deleted or Refusal.Replaced;

    /// <summary>
    /// The code the node's process ends with when it exits on the refusal: <see cref="ExitCodes.Disabled"/> (3,
    /// refused until allowed) when it can be undone, <see cref="ExitCodes.Replaced"/> (5, refused for good) when it
    /// cannot.
    /// </summary>
    public static int ExitCode(this Refusal refusal) => refusal.IsFinal() ? ExitCodes.Replaced : ExitCodes.Disabled;

    /// <summary>Why, in words for the node's log: "it is disabled".</summary>
    public static string Reason(this Refusal refusal) =>
        refusal switch
        {
            Refusal.TenantNotEnabled => "its tenant is not enabled",
            Refusal.AccountRemoved => "its account was removed",
            Refusal.AccountSuspended => "its account is suspended",
            Refusal.Deleted => "it was deleted",
            Refusal.Replaced => "its harness was given a new key",
            Refusal.PlanLimit => "the account's plan allows no more supervisors",
            Refusal.KindNotOffered => "the account's plan does not offer this supervisor's kind",
            Refusal.NotOfficial => "the account's plan admits only official supervisors, and this is not an official build",
            _ => "it is disabled",
        };

    /// <summary>What would let it back in, in words for the node's log.</summary>
    public static string Remedy(this Refusal refusal) =>
        refusal switch
        {
            Refusal.TenantNotEnabled => "start it again once its tenant is enabled",
            Refusal.AccountRemoved => "start it again once its account is restored",
            Refusal.AccountSuspended => "start it again once its account's suspension is lifted",
            Refusal.Deleted => "nothing lets it back in; remove it from this machine",
            Refusal.Replaced => "this machine is no longer it; run the gateway with the new key on the machine that is",
            Refusal.PlanLimit => "remove a supervisor, or change the plan, then give this one a new connection key",
            Refusal.KindNotOffered => "change the plan to one that offers it, or run a kind it offers",
            Refusal.NotOfficial => "run an official release of this supervisor, or change the plan",
            _ => "start it again once it is enabled",
        };
}
