using System.IO;

namespace PlayerDlna;

// Always-on diagnostic log: one file per day under %LOCALAPPDATA%\PlayerDlna\logs, kept for two
// weeks. It is the only trace of what happened before a problem, so it does not depend on a
// command-line switch, and it is what the "export diagnostics" action ships.
public sealed class FileLog : IDisposable
{
    private static readonly TimeSpan Retention = TimeSpan.FromDays(14);
    private static readonly string LogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PlayerDlna",
        "logs");

    private readonly object _lock = new();
    private StreamWriter? _writer;
    private DateTime _writerDate;

    public string DirectoryPath => LogDirectory;
    public string? CurrentFilePath { get; private set; }

    public FileLog()
    {
        Directory.CreateDirectory(LogDirectory);
        DeleteOldFiles();
        Open(DateTime.Today);
        Write("File logging started");
    }

    public string[] ListFiles()
    {
        try
        {
            return Directory.GetFiles(LogDirectory, "playerdlna-*.log").OrderBy(name => name).ToArray();
        }
        catch
        {
            return [];
        }
    }

    public void Write(string message)
    {
        var now = DateTime.Now;
        lock (_lock)
        {
            if (_writer is null)
                return;

            if (now.Date != _writerDate)
            {
                _writer.Dispose();
                Open(now.Date);
            }

            _writer.WriteLine($"{now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.CurrentManagedThreadId}] {message}");
        }
    }

    private void Open(DateTime date)
    {
        _writerDate = date;
        CurrentFilePath = Path.Combine(LogDirectory, $"playerdlna-{date:yyyyMMdd}.log");
        _writer = new StreamWriter(new FileStream(CurrentFilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        {
            AutoFlush = true
        };
    }

    private void DeleteOldFiles()
    {
        try
        {
            var cutoff = DateTime.Now - Retention;
            foreach (var file in Directory.GetFiles(LogDirectory, "playerdlna-*.log"))
            {
                if (File.GetLastWriteTime(file) < cutoff)
                    File.Delete(file);
            }
        }
        catch
        {
            // A locked or unreadable log file is not worth failing the start for.
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }
}
