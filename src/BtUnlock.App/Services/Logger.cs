using System.Collections.ObjectModel;
using System.Text;
using BtUnlock.Models;

namespace BtUnlock.Services;

/// <summary>
/// 受保护数据目录内的运行日志：单文件上限 1 MB，最多保留两份轮转备份；
/// 调试日志默认关闭（仅设置 BTUNLOCK_DEBUG=1 时输出），绝不记录密码、用户名与完整 MAC。
/// </summary>
public sealed class Logger
{
    private const long MaxLogBytes = 1024 * 1024;
    private const int MaxBackups = 2;

    public ObservableCollection<LogEntry> Entries { get; } = new();
    /// <summary>每条日志产生时触发（可能来自后台线程）。UI 层订阅后在 Dispatcher 上追加到 Entries。</summary>
    public event Action<LogEntry>? EntryLogged;
    private readonly object _lock = new();
    private readonly string _logPath;
    private StreamWriter? _writer;
    private bool _dirReady;
    /// <summary>调试日志默认关闭，仅排障时通过环境变量显式开启。</summary>
    public bool EnableDebug { get; set; } =
        Environment.GetEnvironmentVariable("BTUNLOCK_DEBUG") == "1";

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
                if (!_dirReady)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_logPath)!);
                    _dirReady = true;
                }
                // 常开追加流，避免每条日志都打开/关闭文件，降低磁盘与句柄开销
                if (_writer == null)
                {
                    RotateIfNeeded();
                    _writer = new StreamWriter(
                        new FileStream(_logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
                        new UTF8Encoding(false)) { AutoFlush = true };
                }
                else if (new FileInfo(_logPath).Length >= MaxLogBytes)
                {
                    _writer.Dispose();
                    _writer = null;
                    RotateIfNeeded();
                    _writer = new StreamWriter(
                        new FileStream(_logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
                        new UTF8Encoding(false)) { AutoFlush = true };
                }
                _writer.WriteLine($"{e.Time:yyyy-MM-dd HH:mm:ss} [{level}] {message}");
            }
            catch
            {
                try { _writer?.Dispose(); } catch { }
                _writer = null;
            }
        }
    }

    private void RotateIfNeeded()
    {
        var fi = new FileInfo(_logPath);
        if (!fi.Exists || fi.Length < MaxLogBytes) return;
        var oldest = _logPath + "." + MaxBackups;
        if (File.Exists(oldest)) { try { File.Delete(oldest); } catch { return; } }
        for (int i = MaxBackups - 1; i >= 1; --i)
        {
            var src = _logPath + "." + i;
            if (File.Exists(src))
            {
                try { File.Move(src, _logPath + "." + (i + 1)); } catch { return; }
            }
        }
        try { File.Move(_logPath, _logPath + ".1"); } catch { }
    }

    public void Info(string m) => Log(m, "INFO");
    public void Warn(string m) => Log(m, "WARN");
    public void Error(string m) => Log(m, "ERROR");
    public void Debug(string m)
    {
        if (!EnableDebug) return;
        Log(m, "DEBUG");
    }

    /// <summary>仅写入日志文件的排障细节：DEBUG 级别不会出现在界面记录中。</summary>
    public void Technical(string m) => Log(m, "DEBUG");

    public void Clear()
    {
        lock (_lock)
        {
            try { Entries.Clear(); } catch { }
            try { _writer?.Dispose(); } catch { }
            _writer = null;
            try { if (File.Exists(_logPath)) File.Delete(_logPath); } catch { }
        }
    }
}
