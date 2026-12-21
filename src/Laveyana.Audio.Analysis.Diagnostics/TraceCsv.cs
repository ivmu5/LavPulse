namespace Laveyana.Audio.Analysis.Diagnostics;

/// <summary>Restores LPTR v1 or v2 to invariant CSV, including from non-seekable streams.</summary>
public static class TraceCsv
{
    /// <summary>Reads and validates the entire file. On failure, the destination may contain
    /// partial output; callers publishing a file should stage it until this method succeeds.
    /// Does not dispose the input or output.</summary>
    public static void Restore(Stream input, TextWriter output, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        token.ThrowIfCancellationRequested();
        Span<byte> prefix = stackalloc byte[8];
        input.ReadExactly(prefix);
        if (prefix.SequenceEqual("LPTR\u0002\0\0\0"u8))
            BlockTrace.RestoreVersion2(input, output, prefix, token);
        else
            LegacyTraceTable.Read(input, prefix, token).WriteCsv(output, token);
    }
}
