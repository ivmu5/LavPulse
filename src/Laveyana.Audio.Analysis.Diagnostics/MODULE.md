# Laveyana.Audio.Analysis.Diagnostics

Portable numerical trace codec and analysis measurement records. The project is dependency-free and uses the existing LavPulse source license. It supports the existing LPTR v1/v2 binary layouts, numeric representations and checksums.

## Contract

- `TraceCsv.Restore(input, output, token)`: auto-detects v1/v2 and restores invariant CSV; accepts non-seekable streams. v1 uses bounded whole-table storage; v2 uses bounded compressed blocks and supports f32/f64/i32/i64/bool, explicit or implicit integer coordinates.
- `BlockTrace.WriteRegularFloat32(output, names, rows, start, hop, sample, token)`: LPTR v2 writer with implicit i64 frame coordinate and finite float32 columns. Sample callback receives row and zero-based numeric column (excluding the clock); reads by column within each block. Rejects invalid dimensions, names, clock overflow and schemas exceeding the reader's limits before writing.
- `BlockTrace.ReadRegularFloat32(input, header, hop, row, maxRows, token)`: typed streaming v2 reader; exact expected columns and clock step; the callback's span is borrowed only during the call. Callbacks receive provisional rows before the final footer is checked; callers must stage state or files until the method returns successfully.
- Streams remain owned by the caller. Partial output is possible after an exception or cancellation. The CLI continues publishing a file only after complete successful conversion. Checksums detect corruption, not authenticity.
- `TrackAnalysisRun` and `TrackAnalysisTiming` carry analysis measurements with the existing names, constructors and serialized fields. Playback forwards both types and records the measurements. Storage persists them with the analysis result.

## Local development

```sh
dotnet run --project tests/Laveyana.Audio.Analysis.Diagnostics.Checks -c Release
dotnet build tools/rhythm-traces/LavPulse.TraceCsv.csproj -c Release
```

For report integration run `dotnet run --project tests/Laveyana.Audio.Playback.Checks -c Release`. Existing Python interoperability tools live in `tools/rhythm-traces`; legacy and mixed-type fixtures are generated with those producers. Native acceptance remains separate.
