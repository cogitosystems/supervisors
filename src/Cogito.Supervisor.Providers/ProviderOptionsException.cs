namespace Cogito.Supervisor.Providers;

/// <summary>A provider's options are not ones it can run with; the message says why, to a person.</summary>
public sealed class ProviderOptionsException(string message) : Exception(message);
