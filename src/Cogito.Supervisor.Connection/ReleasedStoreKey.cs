using Cogito.Supervisor.Secrets;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Connection;

/// <summary>
/// A node the platform refuses its store key for good: the host ends with <see cref="ExitCode"/>, one of
/// <see cref="ExitCodes"/>, so that a service manager does not start it again.
/// </summary>
public sealed class RefusedStoreKeyException(string message, int exitCode) : StoreKeyException(message)
{
    public int ExitCode { get; } = exitCode;
}

/// <summary>
/// The key source <c>cogito2</c> (ADR-0271, ADR-0276): the store key is held by Cogito² and released to the node at
/// every start, for a host with nothing to seal a key with. The node's identity and connection therefore live beside
/// its store, in <see cref="IdentityFile"/>, written when a connection key is accepted, which always makes a new
/// identity (ADR-0260), and read at each start: from the credential an installed weak host's unit decrypts, when there
/// is one, else from <c>identity.json</c> (Feature 0030, ADR-0045). The installer is handed a new identity to seal
/// instead of having it written. Reading the key enrols the node if the platform does not know its
/// identity yet, asks for the key by a signed request, and opens the sealed answer. A new connection key replaces the
/// file only once the platform has released the key to its identity, so a key the platform refuses leaves the node as
/// it was.
/// <para>
/// A refusal stops the host with the beat's exit codes (ADR-0334): 3 for one that can be undone, 5 for one for good, and 4
/// for a supervisor in an environment of another kind. Under <see cref="OnRefusal.Wait"/> (ADR-0333) a refusal is logged
/// instead and asked about again after the refusal retry, before the host is built; one for good is never asked about
/// again. So, unattended, are a connection key the platform refuses at enrolment and a request for the key it rejects, as
/// a node whose data folder was lost meets them (ADR-0023): exiting would only have its runtime start it again. A platform that cannot be reached is tried for <see cref="DefaultRetry"/> and then
/// exit code 2, after which a service manager starts the node again.
/// </para>
/// <para>
/// The source works before the host is built, because the store it opens is what the host is built on. After
/// <see cref="Read"/> it holds the <see cref="Identity"/> and the <see cref="Connection"/> the host connects with,
/// neither of which is in the store.
/// </para>
/// </summary>
public sealed class ReleasedStoreKey : IStoreKeySource, IDisposable
{
    /// <summary>How long an unreachable platform is tried before the start is given up.</summary>
    public static readonly TimeSpan DefaultRetry = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan InitialBackoff = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(15);

    private readonly Connector connector;
    private readonly ConnectionKey? given;
    private readonly Func<ConnectionKey?> ask;
    private readonly ILogger logger;
    private readonly Func<HttpMessageHandler> transport;
    private readonly TimeProvider time;
    private readonly TimeSpan retry;
    private readonly OnRefusal onRefusal;
    private readonly TimeSpan refusedRetry;
    private readonly string? credentialsDirectory;
    private readonly Action<ConnectionKey, IdentityKey>? save;

    /// <param name="given">The connection key given at this start, or none.</param>
    /// <param name="ask">Asks for a connection key when there is none given and none saved; answers none when nobody can be asked.</param>
    /// <param name="transport">What the requests are sent with; by default the system's handler.</param>
    /// <param name="onRefusal">Whether a refusal exits, by default, or waits (ADR-0333).</param>
    /// <param name="refusedRetry">How long a node waiting on a refusal waits before it asks again.</param>
    /// <param name="credentialsDirectory">
    /// systemd's <c>$CREDENTIALS_DIRECTORY</c>, where an installed weak host's sealed identity is, or none (Feature 0030).
    /// </param>
    /// <param name="save">
    /// What is done with a new identity once the platform has released the key to it; by default it is written to
    /// <c>identity.json</c>. The installer seals it instead (ADR-0045).
    /// </param>
    public ReleasedStoreKey(
        Connector connector,
        ConnectionKey? given,
        Func<ConnectionKey?> ask,
        ILogger logger,
        Func<HttpMessageHandler>? transport = null,
        TimeProvider? time = null,
        TimeSpan? retry = null,
        OnRefusal onRefusal = OnRefusal.Exit,
        TimeSpan? refusedRetry = null,
        string? credentialsDirectory = null,
        Action<ConnectionKey, IdentityKey>? save = null)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(ask);
        ArgumentNullException.ThrowIfNull(logger);

        this.connector = connector;
        this.given = given;
        this.ask = ask;
        this.logger = logger;
        this.transport = transport ?? (() => new SocketsHttpHandler());
        this.time = time ?? TimeProvider.System;
        this.retry = retry ?? DefaultRetry;
        this.onRefusal = onRefusal;
        this.refusedRetry = refusedRetry ?? new ConnectionOptions().RefusedRetry;
        this.credentialsDirectory = string.IsNullOrWhiteSpace(credentialsDirectory) ? null : credentialsDirectory;
        this.save = save;
    }

    public string Description => "cogito2 (released by the platform at each start)";

    /// <summary>Released by Cogito² at every start: disabling the node stops it (ADR-0038).</summary>
    public string? Protection => KeyProtection.Platform;

    /// <summary>The identity the node connects with, once <see cref="Read"/> has settled it. The host owns it from then.</summary>
    public IdentityKey? Identity { get; private set; }

    /// <summary>The connection the node uses, once <see cref="Read"/> has settled it.</summary>
    public ConnectionKey? Connection { get; private set; }

    public byte[] Read(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);

        var read = this.Settle(dataDirectory);

        // which identity it read (Feature 0030): the sealed credential, or identity.json, which is in plaintext
        if (read == IdentitySource.Credential)
        {
            this.logger.LogInformation(
                "Read this node's identity from the sealed credential '{Credential}' in {CredentialsDirectory}.",
                IdentityFile.CredentialName,
                this.credentialsDirectory);
        }
        else if (read == IdentitySource.File || this.save is null)
        {
            this.logger.LogWarning(
                "The key source cogito2 keeps this node's identity key in {IdentityFile}, protected only by the file's permissions. Use it on a host with nothing to seal a key with; anywhere else, seal one, or install it with 'supervisor.sh install', which seals its identity.",
                IdentityFile.PathIn(dataDirectory));
        }

        // Before the host is built there is no loop to await on, and nothing else is running.
        var key = ReleaseAsync(this.connector, this.Connection!, this.Identity!, this.logger, this.transport, this.time, this.retry, CancellationToken.None, this.onRefusal, this.refusedRetry)
            .GetAwaiter()
            .GetResult();

        if (read is null)
        {
            if (this.save is { } handOver)
            {
                handOver(this.Connection!, this.Identity!);
            }
            else
            {
                IdentityFile.Write(dataDirectory, this.Connection!, this.Identity!);
            }

            this.logger.LogInformation("Accepted a connection key for {NodeId}: its new identity is saved.", this.Connection!.NodeId);
        }

        return key;
    }

    public void Dispose() => this.Identity?.Dispose();

    /// <summary>
    /// Enrols <paramref name="identity"/> if the platform does not know it yet and is released the node's store key,
    /// which the caller zeroes: what <see cref="Read"/> does at each start, and what a gateway's <c>connect</c> does
    /// once, before it seals the key (ADR-0271).
    /// </summary>
    /// <exception cref="RefusedStoreKeyException">The platform refuses the node, and <paramref name="onRefusal"/> is to exit.</exception>
    /// <exception cref="StoreKeyException">The key was not released, or the platform could not be reached in <paramref name="retry"/>.</exception>
    public static async Task<byte[]> ReleaseAsync(
        Connector connector,
        ConnectionKey connection,
        IdentityKey identity,
        ILogger logger,
        Func<HttpMessageHandler>? transport = null,
        TimeProvider? time = null,
        TimeSpan? retry = null,
        CancellationToken cancellationToken = default,
        OnRefusal onRefusal = OnRefusal.Exit,
        TimeSpan? refusedRetry = null)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(logger);

        var clock = time ?? TimeProvider.System;
        var patience = retry ?? DefaultRetry;
        var waitFor = refusedRetry ?? new ConnectionOptions().RefusedRetry;
        var nodeId = connection.NodeId;

        using var signing = new SignedRequestHandler(() => identity, () => nodeId, clock) { InnerHandler = (transport ?? (() => new SocketsHttpHandler()))() };
        using var http = new HttpClient(signing) { BaseAddress = Address(connection.PlatformBaseUrl), Timeout = TimeSpan.FromSeconds(30) };
        var client = new ConnectionClient(http, connector);

        var giveUpAt = clock.GetUtcNow() + patience;
        var backoff = InitialBackoff;
        var enrolled = false;

        while (true)
        {
            StoreKeyRelease release;
            try
            {
                release = await client.ReleaseStoreKeyAsync(nodeId, cancellationToken);
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // the request timed out
                release = new StoreKeyRelease(ReleaseOutcome.Unreachable);
            }

            switch (release.Outcome)
            {
                case ReleaseOutcome.Released:
                    logger.LogInformation("The store key of {NodeId} was released by {Platform}.", nodeId, connection.PlatformBaseUrl);
                    return release.Key!;

                case ReleaseOutcome.NotEnrolled when !enrolled:
                    switch (await EnrollAsync(client, connection, identity, logger, clock, onRefusal, waitFor, cancellationToken))
                    {
                        case true:
                            enrolled = true;
                            continue;

                        case null:
                            // refused, and waited: ask again from the start
                            giveUpAt = clock.GetUtcNow() + patience;
                            continue;
                    }

                    break;

                case ReleaseOutcome.NotEnrolled:
                    throw new StoreKeyException($"The platform does not know this node's identity although it enrolled; the store key of {nodeId} was not released.");

                case ReleaseOutcome.Refused:
                    await RefusedAsync(nodeId, release.Refusal ?? Refusal.Disabled, "its store key is not released", logger, clock, onRefusal, waitFor, cancellationToken);
                    giveUpAt = clock.GetUtcNow() + patience;
                    continue;

                case ReleaseOutcome.KeyNotHeld:
                    throw new StoreKeyException(
                        $"The platform holds no store key for {nodeId}. {release.Detail ?? "Its environment keeps its keys elsewhere: name that key source."}");

                case ReleaseOutcome.NotFound:
                    throw new StoreKeyException($"{nodeId} is unknown to the platform at {connection.PlatformBaseUrl}; give it a new connection key with --key.");

                case ReleaseOutcome.Rejected when onRefusal == OnRefusal.Exit:
                    throw new StoreKeyException($"The platform refused the request for the store key of {nodeId}: its signature or this machine's clock is wrong.");

                case ReleaseOutcome.Rejected:
                    // Unattended, as a container whose volume was lost, and with it the identity the platform enrolled
                    // (ADR-0023): the platform can't tell a new identity from a bad signature. It waits for a person, as
                    // a refused supervisor does, rather than exit for its runtime to start it again and again.
                    logger.LogError(
                        "The platform refused the request for the store key of {NodeId}: this identity isn't the one it enrolled (was its data folder lost?), or this machine's clock is wrong. Give it a new connection key with --key. It asks again in {Retry}.",
                        nodeId,
                        waitFor);
                    await Task.Delay(waitFor, clock, cancellationToken);
                    giveUpAt = clock.GetUtcNow() + patience;
                    continue;
            }

            // unreachable, or enrolment could not reach it: try again until the time is up
            if (clock.GetUtcNow() + backoff > giveUpAt)
            {
                throw new StoreKeyException(
                    $"The platform at {connection.PlatformBaseUrl} could not be reached for the store key of {nodeId} in {patience.TotalSeconds:0} seconds.");
            }

            logger.LogWarning("The platform could not be reached for the store key of {NodeId}; trying again in {Backoff}.", nodeId, backoff);
            await Task.Delay(backoff, clock, cancellationToken);
            backoff = backoff * 2 < MaxBackoff ? backoff * 2 : MaxBackoff;
        }
    }

    /// <summary>
    /// Enrols the identity; answers <see langword="true"/> once it has, <see langword="false"/> when the platform could
    /// not be reached, and <see langword="null"/> when it refused the node and the node waited (ADR-0333); throws for a
    /// refusal it exits on.
    /// </summary>
    private static async Task<bool?> EnrollAsync(
        ConnectionClient client,
        ConnectionKey connection,
        IdentityKey identity,
        ILogger logger,
        TimeProvider clock,
        OnRefusal onRefusal,
        TimeSpan refusedRetry,
        CancellationToken cancellationToken)
    {
        EnrollAnswer answer;
        try
        {
            answer = await client.EnrollDetailedAsync(connection.NodeId, connection.EnrollmentToken, identity.PublicKeySpki, cancellationToken);
        }
        catch (EnrollmentException exception)
        {
            var message = $"{connection.NodeId} could not enrol: its connection key was refused, used already or has expired. Give it a new one with --key.";
            if (onRefusal == OnRefusal.Exit)
            {
                throw new StoreKeyException(message, exception);
            }

            // unattended, as a container whose volume was lost and whose initial key is spent (ADR-0023): it waits for a
            // person, as a refused supervisor does, rather than exit for its runtime to start it again and again
            logger.LogError("{Message} It asks again in {Retry}.", message, refusedRetry);
            await Task.Delay(refusedRetry, clock, cancellationToken);
            return null;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        switch (answer.Outcome)
        {
            case EnrollOutcome.Refused:
                await RefusedAsync(connection.NodeId, answer.Refusal ?? Refusal.Disabled, "it cannot enrol", logger, clock, onRefusal, refusedRetry, cancellationToken);
                return null;

            case EnrollOutcome.WrongKind:
                // the platform's detail says why and what to do (ADR-0339)
                throw new RefusedStoreKeyException(
                    answer.Detail is { Length: > 0 } detail
                        ? $"{connection.NodeId} cannot enrol: {detail}"
                        : $"{connection.NodeId}'s environment is of another kind than it, so it cannot enrol. Add it to an environment of its own kind.",
                    ExitCodes.WrongKind);

            default:
                logger.LogInformation("{NodeId} enrolled.", connection.NodeId);
                return true;
        }
    }

    /// <summary>
    /// The platform refuses the node at its start (ADR-0333, ADR-0334): under <see cref="OnRefusal.Exit"/> it throws, with
    /// the refusal's exit code; under <see cref="OnRefusal.Wait"/> it logs the refusal and waits
    /// <paramref name="refusedRetry"/> before the caller asks again, or, refused for good, never returns, saying so once a
    /// day.
    /// </summary>
    private static async Task RefusedAsync(
        string nodeId,
        Refusal refusal,
        string consequence,
        ILogger logger,
        TimeProvider clock,
        OnRefusal onRefusal,
        TimeSpan refusedRetry,
        CancellationToken cancellationToken)
    {
        var message = $"{nodeId} was refused by the platform: {refusal.Reason()}, so {consequence}.";
        if (onRefusal == OnRefusal.Exit)
        {
            throw new RefusedStoreKeyException($"{message} {Capitalized(refusal.Remedy())}.", refusal.ExitCode());
        }

        if (refusal.IsFinal())
        {
            while (true)
            {
                logger.LogError("{Message} It asks no more; {Remedy}.", message, refusal.Remedy());
                await Task.Delay(HeartbeatService.FinalRefusalReminder, clock, cancellationToken);
            }
        }

        logger.LogError("{Message} It asks again in {Retry}; it carries on by itself once it is let back in.", message, refusedRetry);
        await Task.Delay(refusedRetry, clock, cancellationToken);
    }

    private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>
    /// The connection and identity to start with: a key given now that is not the one saved makes a new identity, to be
    /// saved once the platform has taken it, and then this answers <see langword="null"/>; otherwise what is saved, and
    /// where it was read from; otherwise one asked for. A sealed identity is never replaced at start (ADR-0045): the
    /// process can't seal, and a plaintext identity beside the sealed one would undo it.
    /// </summary>
    private IdentitySource? Settle(string dataDirectory)
    {
        var saved = IdentityFile.Read(dataDirectory, this.credentialsDirectory);

        if (saved is { } held && (this.given is null || this.given == held.Connection))
        {
            (this.Connection, this.Identity) = (held.Connection, held.Identity);
            return held.Source;
        }

        saved?.Identity.Dispose();
        if (saved?.Source == IdentitySource.Credential)
        {
            throw new StoreKeyException(
                "This supervisor's identity is sealed to this machine, and a new connection key can't be taken at start: reinstall it with the new key ('sudo ./supervisor.sh uninstall', then install).");
        }

        this.Connection = this.given ?? this.ask() ?? throw new StoreKeyException(
            "The key source cogito2 has no connection key: run it once interactively, pass its key with --key <key>, or set Connection:InitialKey.");
        this.Identity = IdentityKey.Create();
        return null;
    }

    private static Uri Address(Uri platform) =>
        platform.AbsoluteUri.EndsWith('/') ? platform : new Uri(platform.AbsoluteUri + "/");
}
