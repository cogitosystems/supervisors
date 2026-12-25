namespace Cogito.Supervisor.Providers;

// The one way a step is recorded (feature 0087, ADR-0092): into the attempt's scope current in this flow, and nowhere when
// there is none, so that a read outside an attempt is no step.
public static class Steps
{
    // The kinds of step (protocol 1.14): one of Setup's targets, a fixed script, a call to a cloud's API.
    public const string Program = "program";

    public const string Script = "script";

    public const string Cloud = "cloud";

    // How a step ended.
    public const string Done = "done";

    public const string Failed = "failed";

    public const string TimedOut = "timed_out";

    // Now, by the current scope's clock.
    public static DateTimeOffset Now => (StepScope.Current?.Clock ?? TimeProvider.System).GetUtcNow();

    // A value to redact from the current attempt's steps (ADR-0095).
    public static void Redact(string? value) => StepScope.Current?.Redact(value);

    public static void Record(StepEntry entry) => StepScope.Current?.Add(entry);

    // A cloud call run as a step: done when it returns, failed with the exception's message when it throws, which it
    // still does.
    public static async Task<T> CloudAsync<T>(string name, string? arguments, Func<Task<T>> call)
    {
        ArgumentNullException.ThrowIfNull(call);
        var started = Now;
        T result;
        try
        {
            result = await call();
        }
        catch (Exception exception)
        {
            Record(new StepEntry(Cloud, name, arguments, started, Now, Failed, null, exception.Message, false));
            throw;
        }

        Record(new StepEntry(Cloud, name, arguments, started, Now, Done, null, null, false));
        return result;
    }

    public static Task CloudAsync(string name, string? arguments, Func<Task> call)
    {
        ArgumentNullException.ThrowIfNull(call);
        return CloudAsync(name, arguments, async () =>
        {
            await call();
            return true;
        });
    }

    // A cloud call that answered what it read (a serial or console output): done, with what it returned as output.
    public static async Task<string> CloudReadAsync(string name, string? arguments, Func<Task<string>> call)
    {
        ArgumentNullException.ThrowIfNull(call);
        var started = Now;
        string result;
        try
        {
            result = await call();
        }
        catch (Exception exception)
        {
            Record(new StepEntry(Cloud, name, arguments, started, Now, Failed, null, exception.Message, false));
            throw;
        }

        Record(new StepEntry(Cloud, name, arguments, started, Now, Done, null, result, false));
        return result;
    }

    // A script run, from what it answered: timed out, done for exit 0, or failed.
    public static void ScriptRan(string name, string? arguments, DateTimeOffset startedAt, int exitCode, string output, bool timedOut, bool cut) =>
        Record(new StepEntry(
            Script, name, arguments, startedAt, Now, timedOut ? TimedOut : exitCode == 0 ? Done : Failed, timedOut ? null : exitCode, output, cut));

    // A step that threw before it answered (the cloud refused to run it, a launcher that throws): failed, with no exit code
    // and the exception's message as its output.
    public static void Threw(string kind, string name, string? arguments, DateTimeOffset startedAt, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Record(new StepEntry(kind, name, arguments, startedAt, Now, Failed, null, exception.Message, false));
    }
}
