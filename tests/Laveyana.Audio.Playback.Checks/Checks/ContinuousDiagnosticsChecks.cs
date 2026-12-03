using System.IO.Compression;
using Laveyana.LavPulse.Diagnostics;

internal static partial class Program
{
    private static async Task CheckContinuousDiagnosticsAsync(string directory)
    {
        string logs = Path.Combine(directory, "continuous-diagnostics");
        var session = new DiagnosticSession(logs, "test-version", new(DiagnosticLevel.Off), capacity: 4);
        session.Record(DiagnosticCategory.Error, "disabled");
        Require(!Directory.Exists(logs), "Disabled diagnostics created storage.");
        session.Configure(new(DiagnosticLevel.Basic, DiagnosticCategory.All, 1, 1));

        for (int i = 0; i < 10_000; i++) session.Record(DiagnosticCategory.Interface, "burst", value: i);
        var operation = Guid.NewGuid();
        session.Record(DiagnosticCategory.Error, "terminal", operation, track: "0123456789abcdef0123456789abcdef");
        session.Record(DiagnosticCategory.Error, "research-only", level: DiagnosticLevel.Research);
        await session.DisposeAsync();
        Require(session.DroppedRecords > 0, "A saturated diagnostic queue must report loss.");

        var log = Directory.GetFiles(logs, "*_Error.jsonl").Single();
        await File.AppendAllTextAsync(log, "{\"partial\":");
        string expired = Path.Combine(logs, "expired_Interface.jsonl");
        File.WriteAllBytes(expired, new byte[131072]);
        File.SetLastWriteTimeUtc(expired, DateTime.UtcNow.AddDays(-3));
        await session.ApplyStorageLimitsAsync(default);
        Require(!File.Exists(expired), "Retention failed to delete an expired diagnostic segment.");

        var selection = new DiagnosticSelection(DiagnosticCategory.Error, Session: session.Id, Operation: operation);
        var summary = await session.InspectAsync(selection, default);
        Require(summary.Events == 1 && summary.Recent[0].Event == "terminal", "A critical event was lost or partial JSON entered the report.");
        string archive = Path.Combine(directory, "continuous-diagnostics.zip");
        await session.ExportAsync(archive, selection, default);
        using (var zip = ZipFile.OpenRead(archive))
        {
            Require(zip.Entries.Count == 2, "The ZIP must contain a manifest and the selected error category.");
            using var reader = new StreamReader(zip.GetEntry("Error.jsonl")!.Open());
            string json = await reader.ReadToEndAsync();
            Require(json.Contains("test-version") && !json.Contains("0123456789abcdef"), "The default export exposed a track identifier.");
        }

        await session.ClearAsync(DiagnosticCategory.Error, default);
        Require(!File.Exists(log) && (await session.InspectAsync(selection, default)).Events == 0, "Cleared events remained accessible.");
        Console.WriteLine("OK: continuous diagnostics levels, overflow priority, retention, recovery, export privacy and cleanup.");
    }
}
