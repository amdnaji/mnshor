namespace Mnshor.Maui.Services;

public sealed record ActivePdfDocument(Guid VersionId, string FileName, byte[] Data);

/// <summary>
/// Tracks the currently active PDF across all native MAUI tabs (Viewer, Sign, Split, Merge)
/// so switching tabs carries the user's open document seamlessly without re-picking.
/// </summary>
public sealed class ActiveDocumentService
{
    private readonly object _lock = new();
    private ActivePdfDocument? _current;

    public ActivePdfDocument? Current
    {
        get
        {
            lock (_lock)
            {
                return _current;
            }
        }
    }

    public ActivePdfDocument SetCurrent(string fileName, byte[] data)
    {
        var doc = new ActivePdfDocument(
            Guid.NewGuid(),
            string.IsNullOrWhiteSpace(fileName) ? "document.pdf" : fileName,
            data);

        lock (_lock)
        {
            _current = doc;
        }

        return doc;
    }
}
