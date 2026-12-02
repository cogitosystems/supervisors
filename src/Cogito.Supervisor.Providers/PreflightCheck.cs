namespace Cogito.Supervisor.Providers;

/// <summary>A check's status, from best to worst (ADR-0329).</summary>
public enum PreflightStatus
{
    Passed,
    Warning,
    Failed,
}

/// <summary>
/// One check of what the supervisor needs, which changes nothing (ADR-0329): a slug naming it, its status, and a message
/// saying what was found and, when not passed, what to do. A message never carries a secret.
/// </summary>
public sealed record PreflightCheck(string Name, PreflightStatus Status, string Message)
{
    public static PreflightCheck Passed(string name, string message) => new(name, PreflightStatus.Passed, message);

    public static PreflightCheck Warning(string name, string message) => new(name, PreflightStatus.Warning, message);

    public static PreflightCheck Failed(string name, string message) => new(name, PreflightStatus.Failed, message);

    /// <summary>The status as the platform and the console name it: <c>passed</c>, <c>warning</c> or <c>failed</c>.</summary>
    public string StatusName => Names.Of(this.Status);

    /// <summary>The check as it is printed: <c>  {status}  {name}: {message}</c>.</summary>
    public override string ToString() => $"  {this.StatusName}  {this.Name}: {this.Message}";

    public static class Names
    {
        public static string Of(PreflightStatus status) =>
            status switch
            {
                PreflightStatus.Passed => "passed",
                PreflightStatus.Warning => "warning",
                _ => "failed",
            };
    }
}
