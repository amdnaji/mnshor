namespace Mnshor.Services;

public sealed record IncomingPdfFile(string FileName, byte[] Data);

/// <summary>
/// Holds an in-memory PDF handed off from an external OS intent ("Open with Mnshor")
/// or from the built-in PDF Viewer quick-action bar (Sign / Split / Merge).
/// </summary>
public interface IIncomingFileService
{
    IncomingPdfFile? PendingFile { get; }
    event Action? FileReceived;

    void SetPendingFile(string fileName, byte[] data);
    IncomingPdfFile? PeekPendingFile();
    IncomingPdfFile? ConsumePendingFile();
}

public sealed class InMemoryIncomingFileService : IIncomingFileService
{
    private IncomingPdfFile? _pendingFile;
    private readonly object _lock = new();

    public IncomingPdfFile? PendingFile
    {
        get
        {
            lock (_lock)
            {
                return _pendingFile;
            }
        }
    }

    public event Action? FileReceived;

    public void SetPendingFile(string fileName, byte[] data)
    {
        lock (_lock)
        {
            _pendingFile = new IncomingPdfFile(
                string.IsNullOrWhiteSpace(fileName) ? "document.pdf" : fileName,
                data);
        }

        FileReceived?.Invoke();
    }

    public IncomingPdfFile? PeekPendingFile() => PendingFile;

    public IncomingPdfFile? ConsumePendingFile()
    {
        lock (_lock)
        {
            var file = _pendingFile;
            _pendingFile = null;
            return file;
        }
    }
}
