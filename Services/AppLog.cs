namespace Ryreap.ModLoader.Services;

/// <summary>
/// Plain-text log in %LocalAppData%\Ryreap Mod Loader\logs\, one file per app session, newest 5 kept.
/// Only Ryreap's own messages are written: never tokens, credentials, or contents of any MeowNet file.
/// </summary>
public sealed class AppLog
{
    public const int FilesToKeep = 5;
    private const string FilePrefix = "ryreap-";
    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _clock;
    private string? _currentFile;

    public AppLog(string logsDirectory, Func<DateTimeOffset>? clock = null)
    {
        LogsDirectory = Path.GetFullPath(logsDirectory);
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public string LogsDirectory { get; }
    public string? CurrentFile => _currentFile;

    public void Info(string message) => Write("INFO", message);
    public void Warn(string message) => Write("WARN", message);
    public void Error(string message) => Write("ERROR", message);

    private void Write(string level, string message)
    {
        // One entry per line: flatten newlines so a message can't fake extra log lines.
        var line = $"{_clock():yyyy-MM-dd HH:mm:ss.fff zzz} [{level}] {message.Replace('\r', ' ').Replace('\n', ' ')}{Environment.NewLine}";
        try
        {
            lock (_gate)
            {
                _currentFile ??= StartNewFile();
                File.AppendAllText(_currentFile, line);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Logging must never break the app.
        }
    }

    private string StartNewFile()
    {
        Directory.CreateDirectory(LogsDirectory);
        var path = Path.Combine(LogsDirectory, $"{FilePrefix}{_clock():yyyyMMdd-HHmmss-fff}.log");
        if (File.Exists(path)) path = Path.Combine(LogsDirectory, $"{FilePrefix}{_clock():yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.log");
        File.WriteAllText(path, string.Empty);
        Prune();
        return path;
    }

    private void Prune()
    {
        foreach (var old in Directory.GetFiles(LogsDirectory, $"{FilePrefix}*.log").OrderByDescending(Path.GetFileName, StringComparer.Ordinal).Skip(FilesToKeep))
            try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
