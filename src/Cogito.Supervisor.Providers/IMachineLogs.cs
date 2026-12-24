using Cogito.Supervisor.Connection;

namespace Cogito.Supervisor.Providers;

// A provider that can read a machine's latest logs (feature 0088, ADR-0096): optional beside IMachineProvider, so that a
// fork's provider that hasn't added it keeps compiling, and each ask of it is answered failed. A read checks the machine as
// work does (no server, or one not running, is unreachable) and runs Setup's logs --latest on it (launcher contract 2.8)
// on a channel of its own, sized to what that channel carries, and never under the machine's lock: it may run beside any
// other target. It never throws for the machine or its channel: what went wrong is the answer's outcome and message.
public interface IMachineLogs
{
    // The machine's latest logs, or with harness (32 hexadecimal digits) that harness's on it.
    Task<MachineLogs> LatestAsync(Machine machine, string? harness, CancellationToken cancellationToken);
}

// What a read of logs ends as (protocol 1.15, ADR-0098).
public static class LogsOutcomes
{
    // Setup read the logs, some perhaps missing.
    public const string Done = "done";

    // Anything else, with why.
    public const string Failed = "failed";

    // Setup refused the target: a Setup before launcher contract 2.8.
    public const string TooOld = "too_old";

    // No server, one not running, or a channel that couldn't run the read or ran out of its minute.
    public const string Unreachable = "unreachable";

    // The ask's scope isn't one this supervisor knows.
    public const string Unknown = "unknown";
}

// A read's outcome, a message for people on every outcome but done, and with done the entries, oldest first, and the logs
// of the scope that aren't on the machine.
public sealed record MachineLogs(string Outcome, string? Message, IReadOnlyList<LogEntry> Entries, IReadOnlyList<string> Missing)
{
    public static MachineLogs Done(IReadOnlyList<LogEntry> entries, IReadOnlyList<string> missing) => new(LogsOutcomes.Done, null, entries, missing);

    public static MachineLogs Unreachable(string message) => new(LogsOutcomes.Unreachable, message, [], []);

    public static MachineLogs Failed(string message) => new(LogsOutcomes.Failed, message, [], []);

    public static MachineLogs TooOld(string message) => new(LogsOutcomes.TooOld, message, [], []);
}
