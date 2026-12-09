namespace Cogito.Supervisor.Providers.Local;

/// <summary>
/// Where a <c>local</c> supervisor's one environment is (ADR-0064, ADR-0065): this OS installation, which it knows by its
/// machine id, <c>/etc/machine-id</c>, under the context of every location. A reinstalled OS is a new location; a cloned
/// image that kept its machine id reports another machine's, and is refused.
/// </summary>
public static class LocalMachineId
{
    /// <summary>Where systemd keeps the machine id.</summary>
    public const string File = "/etc/machine-id";

    /// <summary>This machine's location, read from <paramref name="path"/>.</summary>
    /// <exception cref="CatalogueException">There is no machine id there, or it isn't one: the supervisor exits 2.</exception>
    public static string Location(string path = File)
    {
        string text;
        try
        {
            text = System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path).Trim() : string.Empty;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new CatalogueException($"{path} could not be read ({exception.Message}): local's environment is this machine, which it knows by its machine id.");
        }

        if (text.Length == 0)
        {
            throw new CatalogueException(
                $"{path} is missing or empty: local's environment is this machine, which it knows by its machine id. Make one with 'sudo systemd-machine-id-setup'.");
        }

        try
        {
            return Locations.OfMachine(text);
        }
        catch (FormatException)
        {
            throw new CatalogueException(
                $"{path} holds no machine id (32 hexadecimal digits). Make one: 'sudo rm {path} && sudo systemd-machine-id-setup'.");
        }
    }
}
