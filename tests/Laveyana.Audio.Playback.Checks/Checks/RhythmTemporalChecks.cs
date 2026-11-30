internal static partial class Program
{
    private static void CheckTemporalObservations()
    {
        const int channels = RhythmTemporalObservations.Hidden;
        var projection = new RhythmTemporalObservations.Layer(new float[channels * 8], new float[channels]);
        projection.Kernel[0] = 1;
        var blocks = new RhythmTemporalObservations.Block[6];
        for (int i = 0; i < blocks.Length; i++)
        {
            var depth = new RhythmTemporalObservations.Layer(new float[channels * 5], new float[channels]);
            var mix = new RhythmTemporalObservations.Layer(new float[channels * channels], new float[channels]);
            depth.Kernel[0] = .17f;
            depth.Kernel[4] = .23f;
            mix.Kernel[0] = 1;
            blocks[i] = new(depth, mix);
        }
        var readout = new RhythmTemporalObservations.Layer(new float[2 * channels], new float[2]);
        readout.Kernel[0] = .7f;
        readout.Kernel[channels] = -.8f;
        var weights = new RhythmTemporalObservations.Weights(1, projection, blocks, readout);
        var model = new RhythmTemporalObservations(weights);

        const int frames = 927;
        var features = new float[frames * 8];
        features[320 * 8] = 1;
        var full = new float[frames * 2];
        var chunks = new float[frames * 2];
        model.Infer(features, full, chunkSize: frames);
        model.Infer(features, chunks, chunkSize: 61);
        int radius = RhythmTemporalObservations.ReceptiveRadius;
        Require(chunks.AsSpan().SequenceEqual(full), "Temporal convolution changed at a chunk boundary.");
        Require(full[0] == .5f && full[320 * 2] > .6f && full[320 * 2 + 1] < .4f &&
            full[(320 + radius) * 2] > .5f && full[(320 + radius + 1) * 2] == .5f,
            "Incorrect channel layout or dilated receptive field.");
        try
        {
            _ = new RhythmTemporalObservations(weights with { Version = 2 });
            throw new InvalidOperationException("Unknown temporal network version was accepted.");
        }
        catch (InvalidDataException) { }

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            model.Infer(features, chunks, cancellation.Token);
            throw new InvalidOperationException("The temporal inference ignored cancellation.");
        }
        catch (OperationCanceledException) { }
        Console.WriteLine("OK: temporal beat inference, channel layout, overlap, and cancellation.");
    }
}
