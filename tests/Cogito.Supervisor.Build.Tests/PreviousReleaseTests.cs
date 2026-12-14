using Build;
using static SimpleExec.Command;

namespace Cogito.Supervisor.Build.Tests;

/// <summary>
/// The release the check compares with (feature 0072 R6): the highest release tag merged into <c>HEAD</c> and not on
/// it, in a temporary git repository.
/// </summary>
public sealed class PreviousReleaseTests : IDisposable
{
    private readonly DirectoryInfo repository = Directory.CreateTempSubdirectory("cogito-releases-");

    public void Dispose()
    {
        try
        {
            // git makes its objects read-only
            foreach (var file in this.repository.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                file.Attributes = FileAttributes.Normal;
            }

            this.repository.Delete(recursive: true);
        }
        catch (IOException)
        {
            // Best-effort temp cleanup.
        }
    }

    [Test]
    public async Task ARepositoryWithNoTagsHasNone()
    {
        await this.GitAsync("init", "-q");
        await this.CommitAsync();

        await Assert.That(await Templates.PreviousReleaseAsync(this.repository.FullName)).IsNull();
    }

    [Test]
    public async Task ItIsTheHighestReleaseByVersionNotByName()
    {
        await this.GitAsync("init", "-q");
        foreach (var tag in new[] { "0.2.9", "0.2.10", "0.10.0-rc.1", "not-a-release" })
        {
            await this.CommitAsync();
            await this.GitAsync("tag", tag);
        }

        await this.CommitAsync();

        await Assert.That(await Templates.PreviousReleaseAsync(this.repository.FullName)).IsEqualTo("0.2.10");
    }

    [Test]
    public async Task OnATagItIsTheOneBefore()
    {
        await this.GitAsync("init", "-q");
        await this.CommitAsync();
        await this.GitAsync("tag", "0.2.9");
        await this.CommitAsync();
        await this.GitAsync("tag", "0.3.0");

        await Assert.That(await Templates.PreviousReleaseAsync(this.repository.FullName)).IsEqualTo("0.2.9");
    }

    [Test]
    public async Task ATagNotMergedIntoHeadIsNotIt()
    {
        await this.GitAsync("init", "-q", "-b", "main");
        await this.CommitAsync();
        await this.GitAsync("tag", "0.2.9");
        await this.GitAsync("checkout", "-q", "-b", "other");
        await this.CommitAsync();
        await this.GitAsync("tag", "0.3.0");
        await this.GitAsync("checkout", "-q", "main");
        await this.CommitAsync();

        await Assert.That(await Templates.PreviousReleaseAsync(this.repository.FullName)).IsEqualTo("0.2.9");
    }

    private Task CommitAsync() => this.GitAsync("commit", "-q", "--allow-empty", "-m", "commit");

    // whatever the machine's git signs, these commits and tags aren't signed
    private Task GitAsync(params string[] arguments) =>
        RunAsync(
            "git",
            ["-c", "user.name=test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false", "-c", "tag.gpgsign=false", .. arguments],
            workingDirectory: this.repository.FullName,
            noEcho: true);
}
