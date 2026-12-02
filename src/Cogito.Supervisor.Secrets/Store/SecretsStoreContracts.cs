// Copied from cogitosystems/extensions@073cbdd897d9e285fccc9a834c6acdbaf13f5f6b,
// src/Cogito.Extensions.Secrets/SecretsStoreContracts.cs, with only its namespace changed
// (feature 0001, ADR-0004). The ADRs it names are cogito2's.

using System.Text.Json.Serialization;

namespace Cogito.Supervisor.Secrets;

[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class SecretsStoreJsonContext : JsonSerializerContext
{
}
