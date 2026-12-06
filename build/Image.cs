using System.Globalization;
using System.Runtime.InteropServices;
using static SimpleExec.Command;

namespace Build;

/// <summary>
/// Container variants' images (feature 0008 R1, R3; ADR-0021, ADR-0022): <c>build/container/Dockerfile</c> over the
/// executable of a variant whose project declares <c>&lt;SupervisorContainer&gt;true&lt;/SupervisorContainer&gt;</c>
/// (ADR-0024), published for each runtime identifier by the step its archive would be
/// (<see cref="Archive.PublishAsync"/>), so that the image's <c>build</c> is the archive's. The image itself is only
/// assembled: nothing is compiled in it and nothing runs for its platform, so both architectures build on either without
/// emulation.
/// </summary>
internal static class Image
{
    /// <summary>
    /// The end-to-end suite's variant: its image is built and tested, and never pushed (ADR-0021). It is under
    /// <c>tests/</c> and declares nothing, so it is named here.
    /// </summary>
    public static readonly Variant TestVariant = new("echo-test", "tests/Cogito.Supervisor.EndToEnd.Variant", Container: true, Clouds: []);

    // the image's context, per variant: <platform>/ holding what it runs for that platform, and data/, empty, /data's owner
    private const string Executable = Archive.Program;
    private const string Settings = "appsettings.json";

    /// <summary>
    /// The one variant named by <paramref name="projects"/> (<c>--variant</c>, a project folder) for the target image: a
    /// container variant of <paramref name="variants"/>, or the test variant.
    /// </summary>
    public static Variant Named(IReadOnlyList<string> projects, IReadOnlyList<Variant> variants)
    {
        var known = variants.Where(variant => variant.Container).Append(TestVariant).ToList();
        if (projects.Count != 1)
        {
            throw new BuildException($"image needs one --variant <project>: one of {Listed(known)}.");
        }

        return Find(projects[0], known, "image");
    }

    /// <summary>
    /// Builds <paramref name="variant"/>'s image for this machine's architecture and loads it as
    /// <c>supervisor-&lt;variant&gt;:&lt;version&gt;</c>, answering the tag.
    /// </summary>
    public static async Task<string> BuildAsync(string root, string artifacts, Variant variant)
    {
        var rid = ThisMachine();
        var (context, version) = await ContextAsync(root, artifacts, variant, [rid]);
        var tag = $"supervisor-{variant.Name}:{version}";

        await RunAsync("docker", ["build", "--platform", PlatformOf(rid), .. await ArgumentsAsync(root, version), "--tag", tag, context]);

        var (size, _) = await ReadAsync("docker", ["image", "inspect", "--format", "{{.Size}}", tag]);
        var megabytes = long.Parse(size.Trim(), CultureInfo.InvariantCulture) / 1_000_000d;
        Console.WriteLine($"Image {tag} for {PlatformOf(rid)}: {megabytes:0.0} MB.");
        return tag;
    }

    /// <summary>
    /// Builds each container variant's image for every runtime identifier, as one manifest, and pushes it to
    /// <c>ghcr.io/&lt;owner&gt;/supervisor-&lt;variant&gt;:&lt;version&gt;</c>: those <paramref name="projects"/> names
    /// (<c>--variant</c>, ADR-0025), all found before any is built, or with none named every one; with no container
    /// variant, it pushes nothing. The test variant's image is never pushed.
    /// </summary>
    public static async Task PushAsync(string root, string artifacts, IReadOnlyList<Variant> variants, IReadOnlyList<string> projects)
    {
        var containers = variants.Where(variant => variant.Container).ToList();
        var pushed = projects.Count == 0
            ? containers
            : projects.Select(project => Find(project, containers, "images-push")).Distinct().ToList();
        if (pushed.Count == 0)
        {
            Console.WriteLine("There is no container variant (<SupervisorContainer>true</SupervisorContainer>, ADR-0024), so no image is pushed.");
            return;
        }

        var owner = Repository().Split('/')[0].ToLowerInvariant();
        foreach (var variant in pushed)
        {
            var (context, version) = await ContextAsync(root, artifacts, variant, Archive.Rids);
            var tag = $"ghcr.io/{owner}/supervisor-{variant.Name}:{version}";
            await RunAsync(
                "docker",
                ["buildx", "build", "--platform", string.Join(',', Archive.Rids.Select(PlatformOf)), .. await ArgumentsAsync(root, version), "--tag", tag, "--push", context]);
            Console.WriteLine($"Pushed {tag} for {string.Join(" and ", Archive.Rids.Select(PlatformOf))}.");
        }
    }

    // the variant of known whose project folder is project, or a failure naming them
    private static Variant Find(string project, IReadOnlyList<Variant> known, string target)
    {
        var wanted = project.Replace('\\', '/').Trim('/');
        return known.SingleOrDefault(variant => string.Equals(variant.Project, wanted, StringComparison.OrdinalIgnoreCase))
            ?? throw new BuildException($"{project} is not a container variant: {target}'s --variant is one of {Listed(known)} (<SupervisorContainer>, ADR-0024).");
    }

    private static string Listed(IReadOnlyList<Variant> known) =>
        known.Count == 0
            ? "none, since no project declares <SupervisorContainer>true</SupervisorContainer>"
            : string.Join(", ", known.Select(variant => variant.Project));

    // artifacts/image/<variant>/: each platform's executable and settings, published as the archive's are, and data/
    private static async Task<(string Context, string Version)> ContextAsync(string root, string artifacts, Variant variant, IReadOnlyList<string> rids)
    {
        var context = Path.Join(artifacts, "image", variant.Name);
        if (Directory.Exists(context))
        {
            Directory.Delete(context, recursive: true);
        }

        Directory.CreateDirectory(Path.Join(context, "data"));
        foreach (var rid in rids)
        {
            var published = await Archive.PublishAsync(root, artifacts, variant, rid);
            var platform = Path.Join(context, PlatformOf(rid));
            Directory.CreateDirectory(platform);
            foreach (var file in new[] { Executable, Settings })
            {
                var path = Path.Join(published, file);
                if (!File.Exists(path))
                {
                    throw new BuildException($"{published} holds no {file}: the publish did not write it.");
                }

                File.Copy(path, Path.Join(platform, file));
            }
        }

        return (context, Archive.VersionOf(root, variant, rids[0]));
    }

    private static async Task<string[]> ArgumentsAsync(string root, string version) =>
    [
        "--file", Path.Join(root, "build", "container", "Dockerfile"),
        "--build-arg", $"VERSION={version}",
        "--build-arg", $"REVISION={await Archive.CommitAsync(root)}",
        "--build-arg", $"SOURCE=https://github.com/{Repository()}",
    ];

    // the repository the images belong to: this one, or in CI the one building, a fork's
    private static string Repository() =>
        Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") is { Length: > 0 } repository ? repository : "cogitosystems/supervisors";

    private static string PlatformOf(string rid) => rid switch
    {
        "linux-x64" => "linux/amd64",
        "linux-arm64" => "linux/arm64",
        _ => throw new BuildException($"There is no image platform for {rid}."),
    };

    // the runtime identifier of this machine's images, which its Linux engine runs natively, whatever this OS is
    private static string ThisMachine() =>
        RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => "linux-x64",
            Architecture.Arm64 => "linux-arm64",
            var other => throw new BuildException($"There is no supervisor image for {other}, only {string.Join(" and ", Archive.Rids)}."),
        };
}
