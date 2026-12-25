namespace Cogito.Supervisor.Providers.Azure;

// A harness VM's fixed scripts, run through managed Run Command (ADR-0030): the environment as its parameters, and no
// protected parameter, since nothing the shared scripts are given is a secret.
internal sealed class AzureScripts(IAzureCloud cloud, string vm) : IMachineScripts
{
    public string Machine => vm;

    public async Task<ScriptResult> RunAsync(string script, IReadOnlyDictionary<string, string> environment, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var result = await cloud.RunAsync(vm, ArmAzureCloud.RunCommandName, script, environment, new Dictionary<string, string>(), timeout, cancellationToken);
        return new ScriptResult(result.ExitCode, result.Output, result.TimedOut, result.Cut);
    }
}
