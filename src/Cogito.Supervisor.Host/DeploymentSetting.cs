using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Host;

/// <summary>
/// Where the supervisor is deployed, as its deployment says in the setting <c>Deployment</c> (feature 0079, ADR-0090),
/// which it reports as the host report's <c>deployment</c> (protocol <c>1.13</c>). The host knows no kind's keys: it
/// reports each key as written, its value trimmed, and leaves out one that breaks the protocol's rules, which would make
/// the platform drop them all (cogito2 ADR-0609), with a warning naming the key and never its value. Nothing relies on
/// it, so it never stops a supervisor.
/// </summary>
internal static partial class DeploymentSetting
{
    /// <summary>The configuration section the deployment sets: <c>Deployment__&lt;key&gt;</c> in the environment.</summary>
    internal const string Section = "Deployment";

    /// <summary>The most keys a <c>deployment</c> may have.</summary>
    internal const int MaxKeys = 16;

    /// <summary>The longest a key may be.</summary>
    internal const int MaxKeyLength = 32;

    /// <summary>The longest a value may be, once trimmed.</summary>
    internal const int MaxValueLength = 256;

    /// <summary>
    /// The deployment to report: each key of <c>Deployment</c> that keeps the protocol's rules, with its value trimmed;
    /// none when no key is left, or when more than <see cref="MaxKeys"/> are. A key with no value is left out silently,
    /// as one the deployment didn't know; any other left out is a warning.
    /// </summary>
    internal static IReadOnlyDictionary<string, string>? Read(IConfiguration configuration, ILogger logger)
    {
        var deployment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var child in configuration.GetSection(Section).GetChildren())
        {
            if (child.GetChildren().Any())
            {
                logger.LogWarning("The setting {Section}:{Key} is not reported: it is a section, not a value.", Section, child.Key);
                continue;
            }

            var value = child.Value?.Trim();
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            if (child.Key.Length > MaxKeyLength || !KeyRule().IsMatch(child.Key))
            {
                logger.LogWarning(
                    "The setting {Section}:{Key} is not reported: its name must be 1 to {MaxKeyLength} lower-case letters, digits and single underscores.",
                    Section,
                    child.Key,
                    MaxKeyLength);
                continue;
            }

            if (value.Length > MaxValueLength)
            {
                logger.LogWarning("The setting {Section}:{Key} is not reported: its value is over {MaxValueLength} characters.", Section, child.Key, MaxValueLength);
                continue;
            }

            deployment[child.Key] = value;
        }

        if (deployment.Count > MaxKeys)
        {
            logger.LogWarning("The setting {Section} has {Count} keys, over {MaxKeys}, so no deployment is reported.", Section, deployment.Count, MaxKeys);
            return null;
        }

        return deployment.Count == 0 ? null : deployment;
    }

    [GeneratedRegex(@"^[a-z0-9]+(_[a-z0-9]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex KeyRule();
}
