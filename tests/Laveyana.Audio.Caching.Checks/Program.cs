string directory = Path.Combine(Path.GetTempPath(), "laveyana-caching-checks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);
try
{
    CachingChecks.CheckCursorContracts();
    CachingChecks.CheckTruncatedRead(directory);
    await CachingChecks.CheckPublicContractAsync(directory);
    await CachingChecks.RunPrefetchAsync(directory);
    Console.WriteLine("OK: standalone PCM cache checks.");
}
finally
{
    Directory.Delete(directory, recursive: true);
}
