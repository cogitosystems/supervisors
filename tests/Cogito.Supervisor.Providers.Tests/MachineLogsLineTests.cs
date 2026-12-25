using System.IO.Compression;

namespace Cogito.Supervisor.Providers.Tests;

// Setup's logs --latest's last line (feature 0088, launcher contract 2.8, ADR-0097): base64 of Brotli of machine-logs'
// JSON, decoded with its decompression bounded; anything else is a FormatException naming what it isn't.
public sealed class MachineLogsLineTests
{
    public const string Json =
        """{"entries":[{"time":"2026-12-23T14:02:11.204Z","level":"error","source":"Cogito2.Gateway.Host","log":"gateway","text":"The store didn't open.","cut":false},{"time":"2026-12-23T14:02:12Z","log":"bootstrap","text":"done","cut":true,"added_later":1}],"missing":["sandbox"]}""";

    [Test]
    public async Task ALineIsDecoded()
    {
        var logs = MachineLogsLine.Decode(MachineLogsLine.Encode(Json));

        await Assert.That(logs.Outcome).IsEqualTo(LogsOutcomes.Done);
        await Assert.That(logs.Entries.Select(entry => (entry.Log, entry.Level, entry.Source, entry.Text, entry.Cut))).IsEquivalentTo(
            [("gateway", "error", "Cogito2.Gateway.Host", "The store didn't open.", false), ("bootstrap", (string?)null, (string?)null, "done", true)]);
        await Assert.That(logs.Missing).IsEquivalentTo(["sandbox"]);
    }

    [Test]
    public async Task TheLastBase64LineIsFound()
    {
        var line = MachineLogsLine.Encode(Json);

        await Assert.That(MachineLogsLine.Find(["Reading the gateway's log.", line, "trailing words"])).IsEqualTo(line);
        await Assert.That(MachineLogsLine.Find(["nothing here", "{\"entries\":[]}"])).IsNull();
    }

    [Test]
    public async Task NotBase64IsRefused()
    {
        var refused = Assert.Throws<FormatException>(() => MachineLogsLine.Decode("not*base64"));

        await Assert.That(refused.Message).Contains("base64");
    }

    [Test]
    public async Task NotBrotliIsRefused()
    {
        var refused = Assert.Throws<FormatException>(() => MachineLogsLine.Decode(Convert.ToBase64String("plain text, not compressed at all"u8)));

        await Assert.That(refused.Message).Contains("Brotli");
    }

    [Test]
    public async Task NotTheJsonOfMachineLogsIsRefused()
    {
        await Assert.That(Assert.Throws<FormatException>(() => MachineLogsLine.Decode(MachineLogsLine.Encode("[1,2"))).Message).Contains("machine-logs");
        await Assert.That(Assert.Throws<FormatException>(() => MachineLogsLine.Decode(MachineLogsLine.Encode("{\"missing\":[]}"))).Message).Contains("machine-logs");
    }

    // a decompression bomb: a short line that would decompress past the bound
    [Test]
    public async Task ALineThatDecompressesPastItsBoundIsRefused()
    {
        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            brotli.Write(new byte[MachineLogsLine.MaxDecoded + 1]);
        }

        var line = Convert.ToBase64String(output.ToArray());

        await Assert.That(line.Length).IsLessThan(64 * 1024);
        await Assert.That(Assert.Throws<FormatException>(() => MachineLogsLine.Decode(line)).Message).Contains("MiB");
    }
}
