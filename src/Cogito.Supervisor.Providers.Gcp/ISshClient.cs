namespace Cogito.Supervisor.Providers.Gcp;

// One SSH session to a VM (R7, ADR-0068): the second seam the provider is tested at, SSH.NET behind it.
internal interface ISshClient
{
    // Connects to the target, its host key checked against the one given before anything is sent, logs in as the user
    // with the key, runs command with standardInput (none: an empty one), and waits for it to end or its time to run out.
    // HostKeyRefusedException: the host key isn't the one given; nothing was sent.
    // WorkFailedException: the VM can't be reached or logged in to, or the session was cut off.
    Task<SshResult> RunAsync(SshTarget target, string command, string? standardInput, TimeSpan timeout, CancellationToken cancellationToken);
}

// Where a session goes: the VM's name (for messages), its address and port, the Ed25519 host key it must present (its
// base64, as the guest attributes publish it), the user to log in as and the key to log in with.
internal sealed record SshTarget(string Name, string Host, int Port, string HostKey, string User, LoginKey Key);

// What a command did: its exit code, what it wrote (both streams), and whether it ran out of its time.
internal sealed record SshResult(int ExitCode, string Output, bool TimedOut);

// A VM that presented a host key other than the one Compute Engine publishes (R7): nothing was sent.
internal sealed class HostKeyRefusedException(string message) : Exception(message);
