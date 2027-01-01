using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Laveyana.Audio.Playback;

namespace Laveyana.LavPulse.Diagnostics;

[Flags]
internal enum DiagnosticCategory
{
    None = 0, Interface = 1, Analysis = 2, Audio = 4, System = 8, Error = 16, Catalog = 32,
    All = Interface | Analysis | Audio | System | Error | Catalog
}

[Flags]
internal enum DiagnosticFailureSource
{
    None = 0, Application = 1, Analyzer = 2, Crash = 4,
    All = Application | Analyzer | Crash
}

internal enum DiagnosticLevel { Off, Minimal, Basic, Extended, Research }
internal enum DiagnosticSeverity { Information, Warning, Error, Critical, Anomaly }

internal sealed record DiagnosticOptions(DiagnosticLevel Level = DiagnosticLevel.Basic,
    DiagnosticCategory Categories = DiagnosticCategory.All, int MaxMiB = 16, int RetentionDays = 7,
    DiagnosticFailureSource FailureSources = DiagnosticFailureSource.All)
{
    internal DiagnosticOptions Validated => this with
    {
        Level = (DiagnosticLevel)Math.Clamp((int)Level, (int)DiagnosticLevel.Off, (int)DiagnosticLevel.Research),
        MaxMiB = Math.Clamp(MaxMiB, 1, 128),
        RetentionDays = Math.Clamp(RetentionDays, 1, 90),
        Categories = Categories & DiagnosticCategory.All,
        FailureSources = FailureSources & DiagnosticFailureSource.All
    };

    internal static DiagnosticLevel MigrateLevel(int value) => (DiagnosticLevel)Math.Clamp(value, 0, 3) switch
    {
        DiagnosticLevel.Off => DiagnosticLevel.Off,
        var old => old + 1
    };
}

internal readonly record struct DiagnosticEvent(Guid Session, long ElapsedTicks, long ClockFrequency, DateTimeOffset Utc,
    DiagnosticCategory Category, string Event, string AppVersion, Guid? Operation, string? Track,
    double? Value, double? Secondary, string? Detail, DiagnosticSeverity Severity = DiagnosticSeverity.Information,
    Guid? Capture = null, string? Deck = null, DiagnosticException[]? Failure = null,
    Dictionary<string, double>? Metrics = null, DiagnosticFailureSource? FailureSource = null)
{
    // Old journals did not record source; only infer from established event names
    // and severity, never from free-form exception text.
    internal DiagnosticFailureSource EffectiveFailureSource => FailureSource ??
        (EffectiveSeverity == DiagnosticSeverity.Critical ? DiagnosticFailureSource.Crash :
            Event?.StartsWith("analysis.", StringComparison.Ordinal) == true ? DiagnosticFailureSource.Analyzer :
            DiagnosticFailureSource.Application);

    internal DiagnosticSeverity EffectiveSeverity => Severity == DiagnosticSeverity.Information && Category == DiagnosticCategory.Error
        ? DiagnosticSeverity.Error : Severity;
}

internal sealed record DiagnosticException(string Type, int HResult, string[] Methods, int? Parent = null)
{
    // Method names and HRESULTs retain the causal chain without messages, file paths or captured values.
    internal static DiagnosticException[] Read(Exception exception)
    {
        var chain = new List<DiagnosticException>(4);
        var pending = new Queue<(Exception Failure, int? Parent)>(4);
        pending.Enqueue((exception, null));
        while (chain.Count < 4 && pending.TryDequeue(out var item))
        {
            var failure = item.Failure;
            var stack = new StackTrace(failure, fNeedFileInfo: false);
            var methods = new List<string>(Math.Min(stack.FrameCount, 10));
            for (int i = 0; i < Math.Min(stack.FrameCount, 10); i++)
            {
                if (stack.GetFrame(i)?.GetMethod() is not { } method) continue;
                methods.Add(DiagnosticText.Limit(method.DeclaringType?.Name + "." + method.Name, 104));
            }
            int parent = chain.Count;
            chain.Add(new(DiagnosticText.Limit(failure.GetType().FullName ?? failure.GetType().Name, 144), failure.HResult,
                methods.ToArray(), item.Parent));
            if (failure is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions.Take(4 - chain.Count - pending.Count))
                    pending.Enqueue((inner, parent));
            }
            else if (failure.InnerException is { } inner && chain.Count + pending.Count < 4)
                pending.Enqueue((inner, parent));
        }
        return chain.ToArray();
    }
}

internal static partial class DiagnosticText
{
    internal static string Limit(string text, int length) => text.Length <= length ? text : text[..length];

    internal static bool IsTrackId(ReadOnlySpan<char> value)
    {
        if (value.Length is not (32 or 64)) return false;
        foreach (char character in value)
            if (!char.IsAsciiHexDigit(character)) return false;
        return true;
    }

    internal static string Note(string text)
    {
        string value = Limit(text.Trim(), 512);
        value = SensitiveAssignment().Replace(value, "[redacted]");
        value = SensitivePath().Replace(value, "[redacted]");
        return Token().Replace(value, "[redacted]");
    }

    [GeneratedRegex(@"(?i)\b(?:password|passwd|secret|token|api[_-]?key|authorization|пароль|токен|ключ)\s*[:=]\s*(?:bearer\s+\S+|""[^""]*""|'[^']*'|\S+)", RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveAssignment();

    [GeneratedRegex(@"(?i)(?:""(?:[A-Z]:[\\/]|[\\/]|(?:file|https?)://)[^""]*""|(?:\b[A-Z]:[\\/]|\\\\|(?<![\w/])/(?=[a-z0-9._-])|\b(?:file|https?)://)[^\s""']+)", RegexOptions.CultureInvariant)]
    private static partial Regex SensitivePath();

    [GeneratedRegex(@"(?i)\bbearer\s+\S+|\beyJ[\w-]+\.[\w-]+\.[\w-]+\b|\b(?:ghp_|github_pat_|sk-)[\w-]+", RegexOptions.CultureInvariant)]
    private static partial Regex Token();
}

internal sealed record DiagnosticEnvironment(string AppVersion, string? Commit, string Os, string Runtime,
    string Architecture, int LogicalProcessors, long GcAvailableBytes, long? PhysicalMemoryBytes,
    string? GraphicsBackend, string? AudioBackend, string[] Simd, Dictionary<string, string> Libraries)
{
    internal static DiagnosticEnvironment Read(string version, string? commit = null, string? graphics = null,
        string? audio = null, long? physicalMemory = null, Dictionary<string, string>? libraries = null)
    {
        var simd = new List<string>(4);
        if (System.Numerics.Vector.IsHardwareAccelerated) simd.Add("Vector<T>");
        if (System.Runtime.Intrinsics.Arm.AdvSimd.IsSupported) simd.Add("AdvSimd");
        if (System.Runtime.Intrinsics.X86.Sse2.IsSupported) simd.Add("SSE2");
        if (System.Runtime.Intrinsics.X86.Avx2.IsSupported) simd.Add("AVX2");
        return new(version, commit, RuntimeInformation.OSDescription, RuntimeInformation.FrameworkDescription,
            RuntimeInformation.ProcessArchitecture.ToString(), Environment.ProcessorCount,
            GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, physicalMemory, graphics, audio, simd.ToArray(), libraries ?? []);
    }
}

internal sealed record DiagnosticCaptureInfo(Guid Session, Guid? Capture, DateTimeOffset StartedUtc,
    DateTimeOffset LastUtc, bool Ended);

internal sealed record DiagnosticArchiveContext(DiagnosticEnvironment Environment, Dictionary<string, string> Configuration,
    IntelligentAutoMixDiagnostics? CurrentAutomix = null);

internal sealed record DiagnosticArchiveEntry(string Path, int Records, long Bytes, string Sha256);

internal sealed record DiagnosticArchiveManifest(string Format, int SchemaVersion, int EventSchemaVersion,
    DateTimeOffset ExportedUtc, Guid ExportingSession, long DroppedRecords, string[] Categories,
    DateTimeOffset? Since, DateTimeOffset? Until, Guid? Session, Guid? Operation, Guid? Capture,
    bool IncludesJournalTrackIds, bool IncludesComments, bool IncludesTrackEvidence, bool IncludesOriginalAudio,
    int Records, int Warnings, int Errors, int Anomalies,
    Dictionary<string, string> Units, DiagnosticArchiveEntry[] Entries,
    string[]? FailureSources = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(DiagnosticEvent))]
[JsonSerializable(typeof(DiagnosticArchiveManifest))]
[JsonSerializable(typeof(DiagnosticEnvironment))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class DiagnosticJson : JsonSerializerContext;

