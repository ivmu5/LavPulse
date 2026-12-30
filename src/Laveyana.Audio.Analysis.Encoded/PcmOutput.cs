namespace Laveyana.Audio.Analysis.Encoded;

/// <summary>Tracks exclusive ownership of an optional preparation output.
/// A pre-existing path must never be deleted or overwritten.</summary>
internal sealed class PcmOutput(string path)
{
    internal string Path { get; } = path;
    private bool _created;

    internal FileStream Open()
    {
        var stream = new FileStream(Path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024);
        _created = true;
        return stream;
    }

    // Strict cleanup before retrying on a different decoder.
    internal void Discard()
    {
        if (!_created) return;
        File.Delete(Path);
        _created = false;
    }

    internal void TryDiscard()
    {
        try { Discard(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
