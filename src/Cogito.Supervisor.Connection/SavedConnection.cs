namespace Cogito.Supervisor.Connection;

/// <summary>
/// Where a connection key lives once a host has been given one (spike #138): beside its identity key, in the host's
/// own store, so that the key is needed on the first run alone. Like <see cref="IdentityKey.LoadOrCreate"/>, it deals
/// only in strings through delegates, and the store is the host's.
/// </summary>
public static class SavedConnection
{
    /// <summary>
    /// The connection to use: <paramref name="given"/>, which is then saved in place of whatever was saved before, or
    /// else the one saved by an earlier run, or <see langword="null"/> when there is neither and the host must ask.
    /// The names saved under are <paramref name="prefix"/>-<c>platform-url</c>, -<c>node-id</c> and
    /// -<c>enrollment-token</c>.
    /// <para>
    /// <paramref name="onNewKey"/> is called, before the key is saved, when <paramref name="given"/> creates the saved
    /// connection or replaces a different one. The gateway renews its identity key there, so that a new connection key
    /// always means a new identity (ADR-0260); a key given again unchanged, as a service's command line gives it on
    /// every start, is not new. The supervisor passes none.
    /// </para>
    /// </summary>
    public static ConnectionKey? LoadOrSave(
        ConnectionKey? given,
        Func<string, string?> load,
        Action<string, string> save,
        string prefix,
        Action? onNewKey = null)
    {
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(save);
        ArgumentException.ThrowIfNullOrEmpty(prefix);

        var url = load($"{prefix}-platform-url");
        var nodeId = load($"{prefix}-node-id");
        var token = load($"{prefix}-enrollment-token");

        var saved = Uri.TryCreate(url, UriKind.Absolute, out var platform) && !string.IsNullOrEmpty(nodeId) && !string.IsNullOrEmpty(token)
            ? new ConnectionKey(platform, nodeId, token)
            : null;

        if (given is null)
        {
            return saved;
        }

        if (given != saved)
        {
            onNewKey?.Invoke();
        }

        save($"{prefix}-platform-url", given.PlatformBaseUrl.ToString());
        save($"{prefix}-node-id", given.NodeId);
        save($"{prefix}-enrollment-token", given.EnrollmentToken);
        return given;
    }
}
