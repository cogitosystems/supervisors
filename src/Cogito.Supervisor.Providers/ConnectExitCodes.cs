using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Providers;

// What the gateway's connect exit codes say, as Setup passes them on.
public static class ConnectExitCodes
{
    public static string Meaning(int exitCode) =>
        exitCode switch
        {
            2 => "it has no store key, or its key does not open its store.",
            ExitCodes.Disabled => "the platform refuses the harness until it is let back in: it is disabled, its tenant is not enabled or its account was removed.",
            ExitCodes.WrongKind => "the platform refused it.",
            ExitCodes.Replaced => "the platform refuses the harness for good: it was deleted, or given a new key since.",
            _ => "see the gateway's log in its data folder.",
        };
}
