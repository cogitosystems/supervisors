namespace Build;

/// <summary>A bundle key's id and its public half, a SubjectPublicKeyInfo PEM, as the installer is given it.</summary>
internal sealed record InstallerKey(string Id, string Pem);

/// <summary>
/// The installer, <c>install/install.sh</c> (feature 0012 R3, R4; ADR-0017), with its two markers written in: the
/// bundle keys it checks a supervisor against, and where it downloads from. The build writes the bundle keys and
/// <see cref="Downloads"/>; the installer's tests write a test key and their stand-in host's address.
/// </summary>
internal static class InstallScript
{
    /// <summary>Where official supervisors are published (epic notes E11): one host, whatever the platform.</summary>
    public const string Downloads = "https://downloads.cogito2.ai";

    public const string KeysMarker = "@BUNDLE_KEYS@";

    public const string DownloadsMarker = "@DOWNLOADS@";

    /// <summary>The installer's source, from the repository at <paramref name="root"/>.</summary>
    public static string TemplateAt(string root) => File.ReadAllText(Path.Join(root, "install", "install.sh"));

    /// <summary>
    /// <paramref name="template"/> with each key, after a comment naming it, in place of <see cref="KeysMarker"/>, and
    /// <paramref name="downloads"/> in place of <see cref="DownloadsMarker"/>.
    /// </summary>
    public static string Write(string template, IReadOnlyList<InstallerKey> keys, string downloads)
    {
        if (!template.Contains(KeysMarker, StringComparison.Ordinal) || !template.Contains(DownloadsMarker, StringComparison.Ordinal))
        {
            throw new BuildException($"The installer has no {KeysMarker} or no {DownloadsMarker} to write the keys and the download host in place of.");
        }

        if (keys.Count == 0)
        {
            throw new BuildException("The installer is given no bundle key, and would refuse every supervisor.");
        }

        // each goes between single quotes in the script, so none may hold one
        foreach (var value in keys.SelectMany(key => new[] { key.Id, key.Pem }).Append(downloads))
        {
            if (value.Contains('\'', StringComparison.Ordinal) || value.Contains('@', StringComparison.Ordinal))
            {
                throw new BuildException($"'{value}' can't be written into the installer: it holds a quote or an '@'.");
            }
        }

        var written = string.Join('\n', keys.Select(key => $"# {key.Id}\n{key.Pem.ReplaceLineEndings("\n").Trim()}"));
        var script = template.ReplaceLineEndings("\n")
            .Replace(KeysMarker, written, StringComparison.Ordinal)
            .Replace(DownloadsMarker, downloads.TrimEnd('/'), StringComparison.Ordinal);

        return script;
    }
}
