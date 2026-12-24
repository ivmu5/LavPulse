using Laveyana.Audio.Analysis.Scheduling;

var references = typeof(TrackAnalysisSlots).Assembly.GetReferencedAssemblies();
if (references.Any(reference => reference.Name is "Laveyana.Audio.Playback" or "Laveyana.Audio.Storage" or "Laveyana.LavPulse" ||
    reference.Name?.StartsWith("Microsoft.Maui", StringComparison.Ordinal) == true))
    throw new InvalidOperationException("Scheduling depends on a host, storage or playback assembly.");
await SchedulingChecks.RunAsync();
await OrchestrationChecks.RunAsync();
