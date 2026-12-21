using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Logging;

namespace NexPOS.Infrastructure.Logging;

/// <summary>
/// 轻量结构化按日滚动文件日志提供器，将日志写入独立的 LogsDirectory（默认落盘立即刷新）。
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly string _logsDirectory;
    private readonly LogLevel _minLevel;
    private readonly Lock _writeLock = new();
    private readonly ConcurrentDictionary<string, FileLogger> _loggers = new(StringComparer.Ordinal);
    private bool _disposed;

    public FileLoggerProvider(string logsDirectory, LogLevel minLevel = LogLevel.Information)
    {
        _logsDirectory = logsDirectory;
        _minLevel = minLevel;
        Directory.CreateDirectory(_logsDirectory);
    }

    public ILogger CreateLogger(string categoryName)
        => _loggers.GetOrAdd(categoryName, name => new FileLogger(name, _minLevel, WriteLine));

    private void WriteLine(string formattedLine)
    {
        if (_disposed)
        {
            return;
        }

        var fileName = $"wanxiang-{DateTime.Now:yyyyMMdd}.log";
        var path = Path.Combine(_logsDirectory, fileName);

        lock (_writeLock)
        {
            if (_disposed)
            {
                return;
            }

            Directory.CreateDirectory(_logsDirectory);
            File.AppendAllText(path, formattedLine + Environment.NewLine, Encoding.UTF8);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _loggers.Clear();
    }

    private sealed class FileLogger : ILogger
    {
        private readonly string _categoryName;
        private readonly LogLevel _minLevel;
        private readonly Action<string> _writeLine;

        public FileLogger(string categoryName, LogLevel minLevel, Action<string> writeLine)
        {
            _categoryName = categoryName;
            _minLevel = minLevel;
            _writeLine = writeLine;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && logLevel >= _minLevel;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var message = formatter(state, exception);
            var sb = new StringBuilder();
            sb.Append(DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz"))
              .Append(" | ")
              .Append(logLevel.ToString().ToUpperInvariant())
              .Append(" | ")
              .Append(_categoryName)
              .Append(" | ")
              .Append(message);

            if (exception is not null)
            {
                sb.Append(" | EX=").Append(exception.GetType().Name).Append(": ").Append(exception.Message);
            }

            _writeLine(sb.ToString());
        }
    }
}
