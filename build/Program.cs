using Build;
using static Bullseye.Targets;
using static SimpleExec.Command;

// The targets (feature 0004 R3). Each calls dotnet; CI runs the same targets and holds no build logic of its own.
var root = Repository.Root();
var solution = Path.Join(root, "Supervisors.slnx");
var artifacts = Path.Join(root, "artifacts");

// `--variant <project>`, the container variant the target image builds (feature 0008 R3), or, repeated, those
// images-push pushes (ADR-0025), is the build program's option, not Bullseye's
var variants = new List<string>();
while (Array.IndexOf(args, "--variant") is var at and >= 0)
{
    if (at + 1 >= args.Length)
    {
        Console.Error.WriteLine("--variant needs a project folder, such as src/Cogito.Supervisor.Local.");
        Environment.Exit(2);
    }

    variants.Add(args[at + 1]);
    args = [.. args[..at], .. args[(at + 2)..]];
}

Target(
    "build",
    "Builds every project in Release, and with it artifacts/variants: the variants the projects declare (ADR-0024).",
    () =>
    {
        Variants.Clear(artifacts);
        return RunAsync("dotnet", ["build", solution, "-c", "Release"]);
    });

Target(
    "test",
    "Runs every test project, writing their reports to artifacts/test-results; on Linux, it first builds the test variant's image, which the image tests run.",
    dependsOn: ["build"],
    async () =>
    {
        if (OperatingSystem.IsLinux())
        {
            await Image.BuildAsync(root, artifacts, Image.TestVariant);
        }

        await RunAsync("dotnet", ["test", "--solution", solution, "-c", "Release", "--no-build", "--results-directory", Path.Join(artifacts, "test-results"), "--report-trx"]);
    });

Target(
    "archive",
    "Writes a supervisor archive per variant and runtime identifier to artifacts/archives.",
    dependsOn: ["build"],
    () => Archive.BuildAsync(root, artifacts, Variants.Read(artifacts)));

Target(
    "inputs",
    "Gathers what a tag publishes for the releases repository into artifacts/inputs: the archives, install-<version>.sh, supervisor.pem and SHA256SUMS.",
    dependsOn: ["archive"],
    () => Inputs.GatherAsync(root, artifacts, Variants.Read(artifacts)));

Target(
    "smoke",
    "Runs each variant's archive for this machine with no settings, and expects it to refuse within a minute, saying why, with exit code 2 (no key source) or 1 (its provider refused its options): either proves it started here.",
    dependsOn: ["archive"],
    () => Smoke.RunAsync(root, artifacts, Variants.Read(artifacts)));

Target(
    "image",
    "Builds a container variant's image for this machine and loads it as supervisor-<variant>:<version>: --variant <project>.",
    dependsOn: ["build"],
    () => Image.BuildAsync(root, artifacts, Image.Named(variants, Variants.Read(artifacts))));

Target(
    "images-push",
    "Builds each container variant's image, or with --variant <project> (repeated) only those, for linux/amd64 and linux/arm64 and pushes it to ghcr.io; with none, pushes nothing.",
    dependsOn: ["build"],
    () => Image.PushAsync(root, artifacts, Variants.Read(artifacts), variants));

Target(
    "standalone",
    "Fails on a reference or import out of the repository, or a package from a source other than nuget.org.",
    () => Standalone.CheckAsync(root, solution));

Target(
    "templates",
    "Fails if a template under deploy/ has lost a resource the previous release's made, unless a moved block or its README's Upgrading section accounts for it (ADR-0086).",
    () => Templates.CheckAsync(root));

Target("default", dependsOn: ["standalone", "templates", "test", "archive"]);

await RunTargetsAndExitAsync(args, ex => ex is SimpleExec.ExitCodeException or BuildException);
