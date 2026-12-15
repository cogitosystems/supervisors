using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Cogito.Supervisor.Providers.Aws;

// The image a machine's instance is run from (R25, ADR-0058). Its source is Debian 13's AMI for the architecture, from
// Debian's public parameter. A type without NitroTPM 2.0 and UEFI gets it as it is, and so does any type when it is
// registered with TpmSupport v2.0. Otherwise the image is the group's cogito-<group>-debian-13-<arch>-<source AMI>: found
// by its name and tags, or made by copying the source and registering the copy's root snapshot with UEFI, TpmSupport
// v2.0 and ENA, the copy then deregistered. It is waited for up to 20 minutes, after which the deploy fails and the next
// attempt carries on where it was left (a copy, or an image, of that name is found). A name another supervisor of the
// group made first is found, not made. After making an image, and at most once a day per region, the group's images that
// aren't from a current source and that no instance uses (other than one terminated) are deregistered, and their
// snapshots deleted.
internal sealed class AwsImages(IAwsCloud cloud, AwsOptions options, ILogger logger, TimeProvider time)
{
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(20);

    public static readonly TimeSpan Poll = TimeSpan.FromSeconds(15);

    public static readonly TimeSpan CleanupInterval = TimeSpan.FromDays(1);

    private readonly ConcurrentDictionary<string, DateTimeOffset> cleaned = new(StringComparer.Ordinal);

    // One image made at a time per name, so that two deploys here don't both copy.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> making = new(StringComparer.Ordinal);

    // Debian's names for the architectures harnesses run on.
    public static string DebianArch(string architecture) =>
        architecture switch
        {
            "x64" => "amd64",
            "arm64" => "arm64",
            _ => throw new WorkFailedException($"Harnesses run on x64 or arm64 instances, not {architecture}."),
        };

    public static string NameOf(string group, string debianArch, string sourceImageId) => $"cogito-{group}-debian-13-{debianArch}-{sourceImageId}";

    // The image for an instance of type in region, of architecture x64 or arm64, and whether the instance has a TPM. A wait
    // for the group's image, made now or by another deploy, is reported to work before it begins (feature 0073 R3).
    // WorkFailedException: AWS refused, the image failed, or it is still being made after 20 minutes.
    public async Task<ChosenImage> ForAsync(string region, string architecture, AwsType type, CancellationToken cancellationToken, IMachineWorkReporter? work = null)
    {
        ArgumentNullException.ThrowIfNull(type);
        var arch = DebianArch(architecture);
        var source = await cloud.DebianImageAsync(region, arch, cancellationToken);
        if (!type.Tpm)
        {
            return new ChosenImage(source.ImageId, Tpm: false);
        }

        if (source.TpmSupport)
        {
            return new ChosenImage(source.ImageId, Tpm: true);
        }

        var name = NameOf(options.Group, arch, source.ImageId);
        var gate = this.making.GetOrAdd($"{region}/{name}", _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        bool made;
        GroupImage image;
        try
        {
            (image, made) = await this.FindOrMakeAsync(region, source, name, work, cancellationToken);
        }
        finally
        {
            gate.Release();
        }

        if (made || this.CleanupDue(region))
        {
            await this.CleanupAsync(region, cancellationToken);
        }

        return new ChosenImage(image.ImageId, Tpm: true);
    }

    // R25: the group's image of the name, found, or made from a copy of the source, and waited for until available.
    private async Task<(GroupImage Image, bool Made)> FindOrMakeAsync(
        string region, SourceImage source, string name, IMachineWorkReporter? work, CancellationToken cancellationToken)
    {
        var started = time.GetTimestamp();
        async Task WaitingAsync()
        {
            var message = $"Waiting up to {Timeout.TotalMinutes:0} minutes for group {options.Group}'s image {name} in {region}, copied from Debian 13's {source.ImageId}, with NitroTPM.";
            logger.LogInformation("{Message}", message);
            if (work is not null)
            {
                await work.ReportAsync(MachinePhases.Provisioning, message, cancellationToken);
            }
        }

        if (await cloud.FindImageAsync(region, name, cancellationToken) is { } found)
        {
            if (found.State != ImageState.Available)
            {
                await WaitingAsync();
            }

            return (await this.AvailableAsync(found, started, cancellationToken), false);
        }

        var copyName = name + GroupImage.CopySuffix;
        var copy = await cloud.FindImageAsync(region, copyName, cancellationToken)
            ?? await cloud.CopyImageAsync(region, source, copyName, cancellationToken);
        await WaitingAsync();
        copy = await this.AvailableAsync(copy, started, cancellationToken);

        var image = await cloud.RegisterTpmImageAsync(region, copy, source, name, cancellationToken);
        await cloud.DeregisterImageAsync(copy, deleteSnapshot: false, cancellationToken);
        logger.LogInformation(
            "Made {Image} ({ImageId}) in {Region} from {Source}, with UEFI and NitroTPM 2.0, for group {Group}'s harnesses.", name, image.ImageId, region, source.ImageId, options.Group);
        return (await this.AvailableAsync(image, started, cancellationToken), true);
    }

    // The image once it is available, within 20 minutes of started.
    private async Task<GroupImage> AvailableAsync(GroupImage image, long started, CancellationToken cancellationToken)
    {
        var state = image.State;
        while (true)
        {
            switch (state)
            {
                case ImageState.Available:
                    return image with { State = state };
                case ImageState.Failed:
                    throw new WorkFailedException(
                        $"AWS failed to make group {options.Group}'s image {image.Name} ({image.ImageId}) in {image.Region}: deregister it, and the next attempt makes it again.");
            }

            if (time.GetElapsedTime(started) >= Timeout)
            {
                throw new WorkFailedException(
                    $"Group {options.Group}'s image {image.Name} in {image.Region} is still being made after {Timeout.TotalMinutes:0} minutes: nothing was run, and the next attempt goes on waiting for it.");
            }

            await Task.Delay(Poll, time, cancellationToken);
            state = await cloud.ImageStateAsync(image.Region, image.ImageId, cancellationToken);
        }
    }

    private bool CleanupDue(string region) =>
        !this.cleaned.TryGetValue(region, out var at) || time.GetUtcNow() - at >= CleanupInterval;

    // R25: the group's images in the region not from a current source, and that no instance uses, deregistered, and their
    // snapshots deleted when no image kept has them. A failure is logged and doesn't fail the deploy: the next day's tries
    // again.
    private async Task CleanupAsync(string region, CancellationToken cancellationToken)
    {
        this.cleaned[region] = time.GetUtcNow();
        try
        {
            var current = new HashSet<string>(StringComparer.Ordinal);
            foreach (var arch in (string[])["amd64", "arm64"])
            {
                current.Add((await cloud.DebianImageAsync(region, arch, cancellationToken)).ImageId);
            }

            var images = await cloud.GroupImagesAsync(region, cancellationToken);
            var stale = new List<GroupImage>();
            foreach (var image in images.Where(image => !current.Contains(image.SourceImageId)))
            {
                if (!await cloud.ImageInUseAsync(region, image.ImageId, cancellationToken))
                {
                    stale.Add(image);
                }
            }

            var kept = images.Except(stale).Select(image => image.SnapshotId).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var deleted = new HashSet<string>(StringComparer.Ordinal);
            foreach (var image in stale)
            {
                var deleteSnapshot = image.SnapshotId is { } snapshot && !kept.Contains(snapshot) && deleted.Add(snapshot);
                await cloud.DeregisterImageAsync(image, deleteSnapshot, cancellationToken);
                logger.LogInformation(
                    "Deleted {Image} ({ImageId}) in {Region}{Snapshot}: no instance uses it, and Debian's current AMI is another.",
                    image.Name, image.ImageId, region, deleteSnapshot ? $", with its snapshot {image.SnapshotId}" : string.Empty);
            }
        }
        catch (WorkFailedException exception)
        {
            logger.LogWarning("Group {Group}'s old images in {Region} were not all removed: {Message}", options.Group, region, exception.Message);
        }
    }
}

// The image an instance is run from, and whether the instance has a TPM.
internal sealed record ChosenImage(string ImageId, bool Tpm);
