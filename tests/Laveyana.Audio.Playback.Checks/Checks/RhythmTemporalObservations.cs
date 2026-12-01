using System.Buffers;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>FP32 inference for the offline RWC sequence experiment.</summary>
internal sealed class RhythmTemporalObservations
{
    internal const int InputChannels = 8;
    internal const int OutputChannels = 2;
    internal const int Hidden = 24;
    internal const int ReceptiveRadius = 126;
    private static readonly int[] Dilations = [1, 2, 4, 8, 16, 32];
    private readonly Weights _weights;

    internal sealed record Layer(float[] Kernel, float[] Bias);
    internal sealed record Block(Layer Temporal, Layer Mix);
    internal sealed record Weights(int Version, Layer Projection, Block[] Blocks, Layer Readout);

    internal RhythmTemporalObservations(Weights weights)
    {
        if (weights.Version != 1 || weights.Blocks is not { Length: 6 } ||
            !IsValid(weights.Projection, Hidden * InputChannels, Hidden) ||
            !IsValid(weights.Readout, OutputChannels * Hidden, OutputChannels) ||
            weights.Blocks.Any(block => block is null ||
                !IsValid(block.Temporal, Hidden * 5, Hidden) || !IsValid(block.Mix, Hidden * Hidden, Hidden)))
            throw new InvalidDataException("Invalid temporal observation network shape or coefficients.");
        _weights = weights;
    }

    private static bool IsValid(Layer? layer, int weightCount, int biasCount) =>
        layer?.Kernel is { } kernel && kernel.Length == weightCount && kernel.All(float.IsFinite) &&
        layer.Bias is { } bias && bias.Length == biasCount && bias.All(float.IsFinite);

    internal static RhythmTemporalObservations Load(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 1024 * 1024) throw new InvalidDataException("Unexpected weight file size.");
        var weights = JsonSerializer.Deserialize(stream, RhythmWeightJson.Default.Weights) ??
            throw new InvalidDataException("No weights supplied.");
        return new(weights);
    }

    internal void Infer(ReadOnlySpan<float> features, Span<float> activation,
        CancellationToken token = default, int chunkSize = 4096)
    {
        int length = features.Length / InputChannels;
        if (features.Length % InputChannels != 0 || activation.Length != length * OutputChannels)
            throw new ArgumentException("Expected interleaved eight-feature input and two-head output.");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chunkSize);
        token.ThrowIfCancellationRequested();
        if (length == 0) return;

        int capacity = (int)Math.Min(length, (long)chunkSize + 2 * ReceptiveRadius);
        float[] first = ArrayPool<float>.Shared.Rent(checked(capacity * Hidden));
        float[]? second = null;
        try
        {
            second = ArrayPool<float>.Shared.Rent(first.Length);
            for (int start = 0; start < length;)
            {
                int end = start + Math.Min(chunkSize, length - start);
                int left = Math.Max(0, start - ReceptiveRadius);
                int right = end + Math.Min(ReceptiveRadius, length - end);
                int rows = right - left;
                var a = first.AsSpan(0, rows * Hidden);
                var b = second.AsSpan(0, rows * Hidden);
                Project(features.Slice(left * InputChannels, rows * InputChannels), a, token);

                for (int k = 0; k < Dilations.Length; k++)
                {
                    ApplyBlock(a, b, rows, _weights.Blocks[k], Dilations[k], token);
                    Span<float> scratch = a;
                    a = b;
                    b = scratch;
                }
                Readout(a.Slice((start - left) * Hidden, (end - start) * Hidden),
                    activation.Slice(start * OutputChannels, (end - start) * OutputChannels), token);
                start = end;
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(first);
            if (second is not null) ArrayPool<float>.Shared.Return(second);
        }
    }

    private void Project(ReadOnlySpan<float> features, Span<float> state, CancellationToken token)
    {
        for (int i = 0; i < features.Length / InputChannels; i++)
        {
            if ((i & 127) == 0) token.ThrowIfCancellationRequested();
            var row = features.Slice(i * InputChannels, InputChannels);
            for (int c = 0; c < Hidden; c++)
                state[i * Hidden + c] = Math.Max(0f, Affine(row, _weights.Projection, c));
        }
    }

    private static void ApplyBlock(ReadOnlySpan<float> state, Span<float> output, int rows,
        Block block, int dilation, CancellationToken token)
    {
        Span<float> convolution = stackalloc float[Hidden];
        for (int i = 0; i < rows; i++)
        {
            if ((i & 127) == 0) token.ThrowIfCancellationRequested();
            block.Temporal.Bias.AsSpan().CopyTo(convolution);
            for (int tap = 0; tap < 5; tap++)
            {
                int source = i + (tap - 2) * dilation;
                if ((uint)source >= (uint)rows) continue;
                for (int c = 0; c < Hidden; c++)
                    convolution[c] += state[source * Hidden + c] * block.Temporal.Kernel[c * 5 + tap];
            }
            int row = i * Hidden;
            for (int c = 0; c < Hidden; c++)
                output[row + c] = state[row + c] + Math.Max(0f, Affine(convolution, block.Mix, c));
        }
    }

    private void Readout(ReadOnlySpan<float> state, Span<float> output, CancellationToken token)
    {
        for (int i = 0; i < state.Length / Hidden; i++)
        {
            if ((i & 127) == 0) token.ThrowIfCancellationRequested();
            var row = state.Slice(i * Hidden, Hidden);
            for (int h = 0; h < OutputChannels; h++)
            {
                float logit = Affine(row, _weights.Readout, h);
                output[i * OutputChannels + h] = 1f / (1f + MathF.Exp(-logit));
            }
        }
    }

    private static float Affine(ReadOnlySpan<float> x, Layer layer, int row)
    {
        var weights = layer.Kernel.AsSpan(row * x.Length, x.Length);
        int i = 0;
        float sum = layer.Bias[row];
        if (Vector.IsHardwareAccelerated)
            for (; i <= x.Length - Vector<float>.Count; i += Vector<float>.Count)
                sum += Vector.Dot(new Vector<float>(weights[i..]), new Vector<float>(x[i..]));
        for (; i < x.Length; i++)
            sum += x[i] * weights[i];
        return sum;
    }
}

[JsonSerializable(typeof(RhythmTemporalObservations.Weights))]
internal sealed partial class RhythmWeightJson : JsonSerializerContext;
