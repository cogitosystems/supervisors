namespace Cogito.Supervisor.Launcher;

/// <summary>The launcher stopping, with its exit code: <c>2</c> a refusal of its own, <c>1</c> the unexpected. Its message is its last line.</summary>
internal sealed class LauncherException(int code, string message) : Exception(message)
{
    public const int Refused = 2;

    public const int Failed = 1;

    public int Code { get; } = code;

    public static LauncherException Refuse(string message) => new(Refused, message);
}
