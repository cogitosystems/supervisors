namespace Cogito.Supervisor.Providers.Tests;

// A step scope a test opens for itself, as WorkService does for an attempt (ADR-0092), and the steps it recorded.
internal sealed class StepScopes : IDisposable
{
    public const string Subject = "0f8e7d6c5b4a49388271605f4e3d2c1b";

    private readonly StepScope scope;

    public StepScopes(params string[] secrets)
    {
        this.scope = StepScope.Open(StepScope.HarnessWork, Subject, 3, secrets, TimeProvider.System);
    }

    public StepScope Scope => this.scope;

    // What was recorded, in order: what the sender would read.
    public IReadOnlyList<Step> Steps
    {
        get
        {
            var steps = new List<Step>();
            while (this.scope.Queue.TryRead(out var step))
            {
                steps.Add(step);
            }

            return steps;
        }
    }

    public void Dispose() => this.scope.Dispose();
}
