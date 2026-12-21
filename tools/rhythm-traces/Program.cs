using Laveyana.Audio.Analysis.Diagnostics;
using System.Text;

string? temporary = null;
if (args.Length != 2)
{
    Console.Error.WriteLine("Usage — LavPulse.TraceCsv input.lptr output.csv");
    return 2;
}
using var stop = new CancellationTokenSource();
ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
Console.CancelKeyPress += cancel;
try
{
    using var source = File.OpenRead(args[0]);
    string outputPath = Path.GetFullPath(args[1]);
    temporary = Path.Combine(Path.GetDirectoryName(outputPath)!, $".lavpulse-{Guid.NewGuid():N}.csv");
    using (var output = new StreamWriter(new FileStream(temporary, FileMode.CreateNew, FileAccess.Write)))
    {
        TraceCsv.Restore(source, output, stop.Token);
    }
    stop.Token.ThrowIfCancellationRequested();
    File.Move(temporary, outputPath);
    temporary = null;
    return 0;
}
catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 130; }
catch (Exception error) when (error is IOException or InvalidDataException or DecoderFallbackException or System.Text.Json.JsonException or FormatException
                              or KeyNotFoundException or InvalidOperationException)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
finally
{
    Console.CancelKeyPress -= cancel;
    if (temporary is not null) File.Delete(temporary);
}
