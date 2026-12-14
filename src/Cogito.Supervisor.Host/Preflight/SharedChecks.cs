using System.Globalization;
using System.Net;

namespace Cogito.Supervisor.Host.Preflight;

/// <summary>
/// The checks every provider shares (R1, ADR-0329): the platform answers, the secret store reads back the identity key,
/// the data folder's volume has room, and the folder harnesses are kept in can be written. Each reads, or writes a probe
/// it deletes at once; none changes anything else.
/// </summary>
public static class SharedChecks
{
    public const string Platform = "platform";

    public const string SecretStore = "secret-store";

    public const string Disk = "disk";

    public const string DataFolder = "data-folder";

    /// <summary>Below this much free space on the data folder's volume, <c>disk</c> is a warning.</summary>
    public const long WarnBelow = 5L * 1024 * 1024 * 1024;

    /// <summary>Below this much, <c>disk</c> fails.</summary>
    public const long FailBelow = 1L * 1024 * 1024 * 1024;

    /// <summary>The folder under the data folder that holds each harness's own.</summary>
    public const string HarnessesFolder = "harnesses";

    /// <summary><c>GET {address}/health</c> answers <c>200</c>, anonymously: nothing enrolled is needed.</summary>
    public static async Task<PreflightCheck> PlatformAsync(HttpClient http, Uri? address, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);

        if (address is null)
        {
            return PreflightCheck.Failed(Platform, "This supervisor has no connection yet: give it the connection key the web app showed when it was added.");
        }

        var health = new Uri(address.AbsoluteUri.EndsWith('/') ? address : new Uri(address.AbsoluteUri + "/"), "health");
        try
        {
            using var response = await http.GetAsync(health, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return response.StatusCode == HttpStatusCode.OK
                ? PreflightCheck.Passed(Platform, $"The platform at {address} answers.")
                : PreflightCheck.Failed(
                    Platform,
                    $"The platform at {address} answered {(int)response.StatusCode} to {health}: it may be starting or failing, so check again shortly, and check that the connection key names the right address.");
        }
        catch (HttpRequestException exception)
        {
            return PreflightCheck.Failed(
                Platform,
                $"The platform at {address} could not be reached ({exception.Message}): check this machine's network, DNS, proxy and firewall towards it.");
        }
    }

    /// <summary>
    /// The store reads back this supervisor's identity key. Before the supervisor has first connected it holds none,
    /// which is expected; once it has, none is a failure.
    /// </summary>
    public static PreflightCheck SecretStoreHolds(Func<string?> identity, bool expected)
    {
        ArgumentNullException.ThrowIfNull(identity);

        string? key;
        try
        {
            key = identity();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return PreflightCheck.Failed(SecretStore, $"The secret store could not be read: {exception.Message}");
        }

        if (key is not null)
        {
            return PreflightCheck.Passed(SecretStore, "The secret store opens and holds this supervisor's identity key.");
        }

        return expected
            ? PreflightCheck.Failed(SecretStore, "The secret store holds no identity key, though this supervisor has connected: its data folder may have been replaced. Give it a new connection key from the web app.")
            : PreflightCheck.Passed(SecretStore, "The secret store opens; it holds no identity key yet, and one is made when the supervisor first connects.");
    }

    /// <summary>
    /// The free space on the data folder's volume: 5 GiB or more passes, under 1 GiB fails. When harnesses' data is not
    /// kept there (<paramref name="harnessData"/> false: a cloud provider's), it passes, saying what is free.
    /// </summary>
    public static PreflightCheck FreeSpace(IPreflightMachine machine, string dataDirectory, bool harnessData = true)
    {
        ArgumentNullException.ThrowIfNull(machine);

        var free = machine.FreeBytes(dataDirectory);
        var found = string.Create(CultureInfo.InvariantCulture, $"{free / (1024.0 * 1024 * 1024):0.0} GiB free on the volume of {dataDirectory}");
        if (!harnessData)
        {
            return PreflightCheck.Passed(Disk, $"{found}; its harnesses' data is kept on their machines.");
        }

        return free switch
        {
            < FailBelow => PreflightCheck.Failed(Disk, $"{found}, under 1 GiB: free some space, or move the data folder to a larger volume."),
            < WarnBelow => PreflightCheck.Warning(Disk, $"{found}, under 5 GiB: free some space before harnesses fill it."),
            _ => PreflightCheck.Passed(Disk, $"{found}."),
        };
    }

    /// <summary>The folder harnesses are kept in exists or is made, and a probe file is made in it and deleted.</summary>
    public static PreflightCheck DataFolderWritable(IPreflightMachine machine, string dataDirectory)
    {
        ArgumentNullException.ThrowIfNull(machine);

        var folder = Path.Combine(dataDirectory, HarnessesFolder);
        var probe = Path.Combine(folder, $".preflight-{Guid.NewGuid():N}");
        try
        {
            machine.CreateDirectory(folder);
            machine.CreateFile(probe);
            machine.DeleteFile(probe);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return PreflightCheck.Failed(DataFolder, $"{folder} cannot be written ({exception.Message}): give the supervisor's own user its data folder.");
        }

        return PreflightCheck.Passed(DataFolder, $"{folder} can be written.");
    }
}
