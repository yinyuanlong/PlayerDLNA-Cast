using System.IO;

namespace PlayerDlna;

public sealed class FileLog : IDisposable
{
    private readonly object _lock = new();
    private readonly string _path;
    private readonly StreamWriter _writer;

    public string Path => _path;

    public FileLog()
    {
        var directory = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PlayerDlna",
            "logs");
        Directory.CreateDirectory(directory);

        _path = System.IO.Path.Combine(directory, $"playerdlna-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        _writer = new StreamWriter(new FileStream(_path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
        {
            AutoFlush = true
        };

        Write("File logging started");
    }

    public void Write(string message)
    {
        lock (_lock)
        {
            _writer.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.CurrentManagedThreadId}] {message}");
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _writer.Dispose();
        }
    }
}
