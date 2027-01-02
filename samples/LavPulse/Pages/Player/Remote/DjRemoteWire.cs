using System.Buffers.Binary;
using System.Text.Json;

namespace Laveyana.LavPulse.Remote;

// Versioned local wire contract. The identical source lives in both applications;
// neither executable nor either application's dependency graph references the other.
public sealed record DjRemoteRequest(string Address, double Value, long ReceivedTimestamp = 0);
public sealed record DjRemoteDeck(string Title, string Bpm, bool Selected, bool Playing,
    float Volume, double Rate, double Seek);
public sealed record DjRemoteState(string QueueSelection, DjRemoteDeck[] Decks);
public sealed record DjRemoteResponse(bool Accepted, DjRemoteState? State = null);

public static class DjRemoteWire
{
    public const string PipeName = "Laveyana.LavPulse.Dj.v1";
    public const string Prefix = "/lavpulse/dj/";
    public const string Snapshot = "snapshot";
    private const int MaxFrame = 32768;

    public static bool TryNormalize(string? address, double value, out double normalized, out bool continuous)
    {
        normalized = value;
        continuous = false;
        if (!double.IsFinite(value) || address is null || !address.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        var path = address.AsSpan(Prefix.Length);
        if (path.SequenceEqual("queue/prev") || path.SequenceEqual("queue/next")) return value == 1;
        if (path.Length < 8 || !path[..5].SequenceEqual("deck/") ||
            path[5] is < 'a' or > 'd' || path[6] != '/') return false;
        string action = path[7..].ToString();
        switch (action)
        {
            case "select": case "load": case "play/toggle": case "sync": case "tap":
            case "beat/prev": case "beat/next": case "phase/prev": case "phase/next":
            case "bpm/down": case "bpm/up":
                return value == 1;
            case "volume": case "seek":
                continuous = true;
                return value is >= 0 and <= 1;
            case "rate":
                // OSC floats round the upper endpoint (1.2f) slightly above 1.2.
                continuous = true;
                if (value is < .799999 or > 1.200001) return false;
                normalized = Math.Clamp(value, .8, 1.2);
                return true;
            default: return false;
        }
    }

    public static bool IsValidState(DjRemoteState? state) =>
        state is { QueueSelection: not null, Decks.Length: 4 } &&
        state.Decks.All(deck => deck is { Title: not null, Bpm: not null } &&
            deck.Volume is >= 0 and <= 1 && deck.Rate is >= .8 and <= 1.2 &&
            deck.Seek is >= 0 and <= 1);

    // Length-prefixed UTF-8 JSON. Explicit bounds prevent unbounded reads.
    public static async ValueTask WriteAsync<T>(Stream stream, T value, CancellationToken token)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        if (bytes.Length is < 1 or > MaxFrame) throw new InvalidDataException("Invalid DJ bridge frame size.");
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        await stream.WriteAsync(header, token).ConfigureAwait(false);
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    public static async ValueTask<T> ReadAsync<T>(Stream stream, CancellationToken token) where T : class
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
        int size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size is < 1 or > MaxFrame) throw new InvalidDataException("Invalid DJ bridge frame size.");
        byte[] bytes = new byte[size];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(bytes) ?? throw new InvalidDataException("Empty DJ bridge frame.");
    }
}
