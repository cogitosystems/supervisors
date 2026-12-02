using Cogito.Supervisor.EndToEnd.StandIn;

namespace Cogito.Supervisor.Image.Tests;

/// <summary>
/// A scenario of the test variant's image (feature 0008): its own stand-in platform on its own loopback port, and its own
/// containers and volumes, named for it, which it removes at its end. It fails if any body the stand-in received broke
/// its schema or any signature did not verify.
/// </summary>
public abstract class ImageTest
{
    /// <summary>How long a scenario waits for what it expects: it bounds a failure, since a loaded machine is slow.</summary>
    protected static readonly TimeSpan Within = TimeSpan.FromMinutes(2);

    private readonly string id = Guid.NewGuid().ToString("N")[..12];
    private readonly List<string> containers = [];
    private readonly List<string> volumes = [];
    private SupervisorContainer? latest;

    protected StandInPlatform Platform { get; private set; } = null!;

    protected IReadOnlyList<Received> SupervisorSent(string route) =>
        this.Platform.From(StandInNode.Supervisors, this.Platform.Supervisor.Id, route);

    [Before(Test)]
    public async Task StartStandInAsync() => this.Platform = await StandInPlatform.StartAsync();

    [After(Test)]
    public async Task CleanUpAsync()
    {
        foreach (var container in this.containers)
        {
            await SupervisorContainer.Remove(container);
        }

        foreach (var volume in this.volumes)
        {
            await SupervisorContainer.RemoveVolume(volume);
        }

        await this.Platform.DisposeAsync();
        if (this.Platform.Failures.Count > 0)
        {
            throw new InvalidOperationException(
                $"The stand-in refused what the protocol doesn't allow:\n  {string.Join("\n  ", this.Platform.Failures)}");
        }
    }

    /// <summary>A new, empty volume's name, removed at the test's end.</summary>
    protected string NewVolume()
    {
        var volume = $"supervisor-image-test-{this.id}-{this.volumes.Count}";
        this.volumes.Add(volume);
        return volume;
    }

    /// <summary>A new container's name, removed at the test's end.</summary>
    protected string NewName()
    {
        var name = $"supervisor-image-test-{this.id}-c{this.containers.Count}";
        this.containers.Add(name);
        return name;
    }

    /// <summary>Starts a container of the image on <paramref name="volume"/>, given <paramref name="initialKey"/> if any.</summary>
    protected async Task<SupervisorContainer> StartAsync(string volume, string? initialKey = null, IEnumerable<string>? arguments = null)
    {
        var environment = initialKey is null ? null : new Dictionary<string, string> { ["Connection__InitialKey"] = initialKey };
        return this.latest = await SupervisorContainer.StartAsync(this.NewName(), volume, environment, arguments);
    }

    /// <summary>Waits for <paramref name="condition"/>; failing, it names <paramref name="what"/>, what the stand-in saw and what the container said.</summary>
    protected async Task EventuallyAsync(Func<bool> condition, string what)
    {
        var deadline = DateTimeOffset.UtcNow + Within;
        while (!condition())
        {
            if (DateTimeOffset.UtcNow > deadline)
            {
                throw new TimeoutException(
                    $"The stand-in never saw {what} within {Within}.\n{this.Platform.Describe()}\nThe container said:\n{(this.latest is null ? string.Empty : await this.latest.SaidAsync())}");
            }

            await Task.Delay(100);
        }
    }

    /// <summary>Waits for a heartbeat the stand-in took from the supervisor after <paramref name="since"/>.</summary>
    protected Task BeatsAsync(DateTimeOffset since) =>
        this.EventuallyAsync(
            () => this.SupervisorSent("heartbeat").Any(beat => beat.Taken && beat.At > since),
            $"a heartbeat from the supervisor after {since:HH:mm:ss.fff}");

    /// <summary>The enrolments the stand-in took.</summary>
    protected int Enrolments => this.SupervisorSent("enroll").Count(enrolment => enrolment.Taken);

    /// <summary>Starts a container with a new connection key as its initial key, and waits for it to beat: enrolled.</summary>
    protected async Task<(SupervisorContainer Container, string Volume, string Key)> EnrolledAsync()
    {
        var volume = this.NewVolume();
        var key = this.Platform.IssueSupervisorKey();
        var container = await this.StartAsync(volume, key);
        await this.BeatsAsync(DateTimeOffset.MinValue);
        return (container, volume, key);
    }
}
