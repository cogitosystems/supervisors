using Build;
using static Bullseye.Targets;
using static SimpleExec.Command;

// The targets (feature 0004 R3). Each calls dotnet; CI runs the same targets and holds no build logic of its own.
var root = Repository.Root();
var solution = Path.Join(root, "Supervisors.slnx");
var artifacts = Path.Join(root, "artifacts");

Target(
    "build",
    "Builds every project in Release.",
    () => RunAsync("dotnet", ["build", solution, "-c", "Release"]));

Target(
    "test",
    "Runs every test project, writing their reports to artifacts/test-results.",
    dependsOn: ["build"],
    () => RunAsync("dotnet", ["test", "--solution", solution, "-c", "Release", "--no-build", "--results-directory", Path.Join(artifacts, "test-results"), "--report-trx"]));

Target(
    "archive",
    "Writes a supervisor archive per variant and runtime identifier to artifacts/archives.",
    dependsOn: ["build"],
    () => Archive.BuildAsync(root, artifacts));

Target(
    "inputs",
    "Gathers what a tag publishes for the releases repository into artifacts/inputs: the archives, install-<version>.sh and SHA256SUMS.",
    dependsOn: ["archive"],
    () => Inputs.GatherAsync(root, artifacts));

Target(
    "smoke",
    "Runs each variant's archive for this machine with no key source, and expects it to refuse with exit code 2.",
    dependsOn: ["archive"],
    () => Smoke.RunAsync(root, artifacts));

Target(
    "standalone",
    "Fails on a reference or import out of the repository, or a package from a source other than nuget.org.",
    () => Standalone.CheckAsync(root, solution));

Target("default", dependsOn: ["standalone", "test", "archive"]);

await RunTargetsAndExitAsync(args, ex => ex is SimpleExec.ExitCodeException or BuildException);
