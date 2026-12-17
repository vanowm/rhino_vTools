using System;
using System.IO;
using System.Text;

namespace vTools;

/// <summary>
/// Append-only diagnostic log shared by all vTools commands and helpers.
///
/// Usage:
///   Log.Write("message");                      // plain, caller name auto-captured
///   Log.Write("vGroup", "message");            // tagged with command name
///   Log.Write("vGroup", "x={0} y={1}", x, y); // tagged + formatted
///
/// A single file named vtools.log beside the loaded plug-in DLL is used per
/// session and cleared on startup.
/// Call  Log.Initialize()  once from  PlugIn.OnLoad.
/// </summary>
internal static class Log
{
  // Defaults for high-volume diagnostic scopes.
  private const int BatchFlushMilliseconds = 100; // Maximum scheduled delay, in milliseconds, after the first queued line.
  private const int BatchFlushCharacters = 16_384; // Flush early at this many UTF-16 characters to bound the pending buffer.

  private static string? _path;
  private static readonly object _lock = new();
  private static int _batchDepth;
  private static StringBuilder? _pending;
  private static Timer? _flushTimer;

  /// <summary>Full path of the log file resolved at startup, or null on failure.</summary>
  public static string? FilePath => _path;

  /// <summary>Coalesces diagnostic writes while a high-volume command runs.</summary>
  internal static IDisposable BeginBatch()
  {
    lock (_lock)
    {
      if (_batchDepth++ == 0)
      {
        _pending = new StringBuilder();
        _flushTimer = new Timer(static _ =>
        {
          lock (_lock) FlushBatch();
        }, null, Timeout.Infinite, Timeout.Infinite);
      }
    }
    return new BatchScope();
  }

  private sealed class BatchScope : IDisposable
  {
    private bool _disposed;

    public void Dispose()
    {
      lock (_lock)
      {
        if (_disposed) return;
        _disposed = true;
        if (--_batchDepth != 0) return;
        _flushTimer?.Dispose();
        _flushTimer = null;
        FlushBatch();
        _pending = null;
      }
    }
  }

  // ── Startup ───────────────────────────────────────────────────────────────

  /// <summary>
  /// Clears the log file and resolves its path.  Call once from
  /// <c>PlugIn.OnLoad</c> so each Rhino session starts with a fresh file.
  /// </summary>
  public static void Initialize()
  {
    try
    {
      lock (_lock)
      {
        _path = ResolvePath();
        if (!string.IsNullOrEmpty(_path))
          File.WriteAllText(_path, $"[{DateTime.Now:HH:mm:ss.fff}] vTools log initialized\n");
      }
    }
    catch { }
  }

  // ── Write overloads ───────────────────────────────────────────────────────

  /// <summary>Appends a plain message.</summary>
  public static void Write(string message)
    => Append(message);

  /// <summary>Appends a tagged message (tag is typically the command name).</summary>
  public static void Write(string tag, string message)
    => Append($"[{tag}] {message}");

  /// <summary>Appends a tagged formatted message.</summary>
  public static void Write(string tag, string format, params object[] args)
    => Append($"[{tag}] {string.Format(format, args)}");

  // ── Internal ──────────────────────────────────────────────────────────────

  private static void Append(string text)
  {
    try
    {
      lock (_lock)
      {
        _path ??= ResolvePath();
        if (string.IsNullOrEmpty(_path)) return;
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] {text}\n";
        if (_pending == null)
        {
          File.AppendAllText(_path, line);
          return;
        }

        bool needsTimer = _pending.Length == 0;
        _pending.Append(line);
        if (_pending.Length >= BatchFlushCharacters)
        {
          _flushTimer?.Change(Timeout.Infinite, Timeout.Infinite);
          FlushBatch();
        }
        else if (needsTimer)
          _flushTimer?.Change(BatchFlushMilliseconds, Timeout.Infinite);
      }
    }
    catch { }
  }

  // All callers hold the same lock used to timestamp and enqueue lines.
  private static void FlushBatch()
  {
    if (_pending is not { Length: > 0 } pending || string.IsNullOrEmpty(_path)) return;
    var text = pending.ToString();
    pending.Clear();
    try { File.AppendAllText(_path, text); }
    catch { }
  }

  private static string ResolvePath()
  {
    try
    {
      return PluginPaths.ResolveFile("vTools.log");
    }
    catch { return string.Empty; }
  }
}
