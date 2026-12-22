using System.Collections.ObjectModel;
using BtUnlock.Models;

namespace BtUnlock.Services;

public sealed class Logger
{
    public ObservableCollection<LogEntry> Entries { get; } = new();
    /// <summary>每条日志产生时触发（可能来自后台线程）。UI 层订阅后在 Dispatcher 上追加到 Entries。</summary>
    public event Action<LogEntry>? EntryLogged;
    private readonly object _lock = new();
    private const int MaxEntries = 400;
    private readonly string _logPath;

    public Logger(string? logPath = null)
    {
        _logPath = logPath ?? Path.Combine(AppConfig.DataDir, "btunlock.log");
    }

    public void Log(string message, string level = "INFO")
    {
        var e = new LogEntry { Level = level, Message = message };
        lock (_lock)
        {
            try { EntryLogged?.Invoke(e); } catch { }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_logPath)!);
                File.AppendAllText(_logPath, $"{e.Time:yyyy-MM-dd HH:mm:ss} [{level}] {message}\r\n");
            }
            catch { }
        }
    }

    public void Info(string m) => Log(m, "INFO");
    public void Warn(string m) => Log(m, "WARN");
    public void Error(string m) => Log(m, "ERROR");
    public void Debug(string m) => Log(m, "DEBUG");

    public void Clear()
    {
        lock (_lock)
        {
            try { Entries.Clear(); } catch { }
            try { if (File.Exists(_logPath)) File.Delete(_logPath); } catch { }
        }
    }
}
