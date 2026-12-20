DecodingChecks.CheckNativeRate();
DecodingChecks.CheckDecoderContracts();
DecodingChecks.CheckPcm16Conversion();
if (Type.GetType("Laveyana.Audio.Playback.Pcm16, Laveyana.Audio.Decoding") != typeof(Laveyana.Audio.Playback.Pcm16))
    throw new InvalidOperationException("The legacy Decoding PCM16 type did not resolve through the forwarder.");
DecodingChecks.CheckPublicEntryPoint();
Console.WriteLine("OK: standalone managed decoding and PCM contracts.");
