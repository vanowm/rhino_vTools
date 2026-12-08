using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using Rhino;
using Rhino.ApplicationSettings;

namespace vTools;

internal sealed class CommandHistoryCleanup : IDisposable
{
  // History safety limits and native output whitelists
  internal const int MaximumHistoryCharacters = 1000000; // Maximum UTF-16 characters replayed; larger histories are left untouched.
  private const int MinimumRetainedHistoryCharacters = 256; // Minimum exact suffix overlap for recognizing Rhino's front-of-history rollover.
  private static readonly char[] LineEndings = ['\r','\n']; // Supported history line separators: CRLF, CR and LF.
  private const string UnrollMeshProgress = "Creating meshes... Press Esc to cancel"; // Routine native redraw message from the flat-part viewport preview.
  private static readonly string[] UnrollProgressLines = [
    "Calculating starting area... Press Esc to cancel",
    "Calculating ending area... Press Esc to cancel",
    "Calculating starting area...",
    "Calculating ending area...",
    UnrollMeshProgress,
    "Area difference is within tolerance."]; // Exact English routine messages; warnings, numerical discrepancies and unknown/localized output are preserved.
  private static readonly Regex UnrollCount = new(@"^(?:\d+|One|Two|Three|Four|Five|Six|Seven|Eight|Nine|Ten) surfaces? unrolled\.$",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase); // Native per-call surface count, including worded small counts; the outer command reports its own result.
  private static readonly Regex UnrollSelectionCount = new(@"^(?:\d+|One|Two|Three|Four|Five|Six|Seven|Eight|Nine|Ten) (?:text dots?|points?|curves?|(?:open |closed )?(?:surfaces?|polysurfaces?)) added to selection\.$",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase); // Routine selection counts from the internal SelID macro; other selection messages are retained.
  private static readonly Regex UnrollAreaWarning = new(@"^Area is .+ (?:bigger|smaller) after unrolling\.?$",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase); // English numerical area warning; retained and qualified with its owning part.
  private const string ExportSavedPrefix = "File successfully saved as "; // English native export success prefix; removed only when its path matches this export's temporary file.
  private const int WindowClassNameCapacity = 256; // UTF-16 character capacity for a Windows control class name, including its terminator.
  private const int SetRedrawMessage = 0x000B; // WM_SETREDRAW: suspend drawing by the control itself as well as normal paint messages.
  private const uint RefreshControlFlags = 0x0505; // RDW_FRAME | RDW_UPDATENOW | RDW_ERASE | RDW_INVALIDATE: restore command text and its frame.
  private const string RedrawDisabledProperty = "SysSetRedraw"; // Nonzero if Windows already suspended the control's redraw.

  [ThreadStatic] private static bool _replaying;
  private readonly string _owner;
  private readonly string _before;
  private readonly Func<string,bool> _removeLine;
  private Func<string,string>? _rewriteLine;
  private bool _allowHistoryRollover;
  private bool _disposed;
  private CommandPaintScope? _paintScope;
  private string? _promptBefore;

  private CommandHistoryCleanup(string owner,string before,Func<string,bool> removeLine)
  { _owner=owner; _before=before; _removeLine=removeLine; }

  internal static CommandHistoryCleanup? Begin(string owner,bool enabled,Func<string,bool> removeLine)
  {
    if(!enabled||_replaying) return null;
    try
    {
      var before=RhinoApp.CommandHistoryWindowText??string.Empty;
      if(before.Length>MaximumHistoryCharacters)
      { Log.Write(owner,"history cleanup skipped: history exceeds {0} characters",MaximumHistoryCharacters); return null; }
      return new(owner,before,removeLine);
    }
    catch(Exception ex) { Log.Write(owner,"history cleanup could not start: {0}",ex); return null; }
  }

  internal static CommandHistoryCleanup? BeginUnroll(string owner,int partNumber,bool quietNative)
  {
    var scope=Begin(owner,true,line=>quietNative&&(IsUnrollProgress(line)||UnrollAreaWarning.IsMatch(line.Trim())));
    if(scope!=null)
    {
      scope._rewriteLine=line=>FormatUnrollLine(owner,partNumber,line);
      scope._allowHistoryRollover=true;
      if(quietNative) scope.SuspendUnrollDisplay();
    }
    return scope;
  }

  internal static CommandHistoryCleanup? BeginUnrollRedraw(string owner,bool quietNative)
  {
    var scope=Begin(owner,quietNative,line=>string.Equals(line.Trim(),UnrollMeshProgress,StringComparison.OrdinalIgnoreCase));
    if(scope!=null)
    {
      scope._allowHistoryRollover=true;
      scope.SuspendUnrollDisplay();
    }
    return scope;
  }

  private void SuspendUnrollDisplay()
  {
    _promptBefore=RhinoApp.CommandPrompt;
    _paintScope=CommandPaintScope.TryBegin(_owner,_before,_promptBefore);
  }

  internal static CommandHistoryCleanup? BeginExport(string owner,string temporaryPath)
    =>Begin(owner,true,line=>IsExportProgress(line,temporaryPath));

  internal static bool IsExportProgress(string line,string temporaryPath)=>string.IsNullOrWhiteSpace(line)||
    string.Equals(line.Trim(),ExportSavedPrefix+temporaryPath+".",StringComparison.OrdinalIgnoreCase);

  internal static string FormatUnrollLine(string owner,int partNumber,string line) =>
    UnrollAreaWarning.IsMatch(line.Trim())?$"{owner}: part #{partNumber} native unroll: {line.Trim()}":line;

  internal static bool IsUnrollProgress(string line)
  {
    var text=line.Trim();
    return UnrollProgressLines.Contains(text,StringComparer.OrdinalIgnoreCase)||UnrollCount.IsMatch(text)||UnrollSelectionCount.IsMatch(text);
  }

  internal static bool TryFilter(string before,string current,Func<string,bool> removeLine,out string replacement,out int removed,
    bool allowHistoryRollover=false)
    => TryRewrite(before,current,removeLine,null,allowHistoryRollover,out replacement,out removed);

  private static int RetainedHistoryLength(string before,string current,bool allowHistoryRollover)
  {
    if(current.StartsWith(before,StringComparison.Ordinal)) return before.Length;
    if(!allowHistoryRollover||current.Length<MinimumRetainedHistoryCharacters) return -1;

    // Rhino trims the oldest text at capacity. Require its entire surviving suffix, not just the anchor.
    var anchor=current[..MinimumRetainedHistoryCharacters];
    for(int offset=before.IndexOf(anchor,StringComparison.Ordinal);offset>=0;
        offset=before.IndexOf(anchor,offset+1,StringComparison.Ordinal))
    {
      int retained=before.Length-offset;
      if(retained<current.Length&&before.AsSpan(offset).SequenceEqual(current.AsSpan(0,retained))) return retained;
    }
    return -1;
  }

  private static bool TryRewrite(string before,string current,Func<string,bool> removeLine,Func<string,string>? rewriteLine,bool allowHistoryRollover,
    out string replacement,out int removed)
  {
    replacement=current; removed=0;
    if(current.Length>MaximumHistoryCharacters) return false;
    int start=RetainedHistoryLength(before,current,allowHistoryRollover);
    if(start<0) return false;
    var filtered=new StringBuilder(current.Length); filtered.Append(current,0,start);
    bool continuesHistoryLine=allowHistoryRollover&&start>0&&current[start-1] is not ('\r' or '\n');
    while(start<current.Length)
    {
      int end=current.IndexOfAny(LineEndings,start);
      if(end<0) end=current.Length;
      int next=end;
      if(next<current.Length) { next++; if(current[end]=='\r'&&next<current.Length&&current[next]=='\n') next++; }
      var line=current.Substring(start,end-start);
      if(!continuesHistoryLine&&removeLine(line)) removed++;
      else
      {
        var rewritten=continuesHistoryLine?line:rewriteLine?.Invoke(line)??line;
        if(!string.Equals(line,rewritten,StringComparison.Ordinal)) removed++;
        filtered.Append(rewritten); filtered.Append(current,end,next-end);
      }
      continuesHistoryLine=false;
      start=next;
    }
    if(removed==0) return false;
    replacement=filtered.ToString(); return true;
  }

  public void Dispose()
  {
    if(_disposed) return; _disposed=true;
    if(_replaying) { _paintScope?.Dispose(); return; }
    var timer=System.Diagnostics.Stopwatch.StartNew();
    try
    {
      var current=RhinoApp.CommandHistoryWindowText??string.Empty;
      if(!TryRewrite(_before,current,_removeLine,_rewriteLine,_allowHistoryRollover,out var replacement,out int removed)) return;
      if(!string.Equals(current,RhinoApp.CommandHistoryWindowText,StringComparison.Ordinal))
      { Log.Write(_owner,"history cleanup skipped: history changed during filtering"); return; }
      bool capture=RhinoApp.CommandWindowCaptureEnabled;
      _replaying=true;
      try
      {
        // Replaying prior history must not flood another caller's active output capture.
        if(capture) RhinoApp.CommandWindowCaptureEnabled=false;
        RhinoApp.ClearCommandHistoryWindow();
        try { RhinoApp.Write("{0}",replacement); }
        catch
        {
          RhinoApp.ClearCommandHistoryWindow(); RhinoApp.Write("{0}",current);
          throw;
        }
      }
      finally
      {
        try { RhinoApp.CommandWindowCaptureEnabled=capture; }
        finally { _replaying=false; }
      }
      Log.Write(_owner,"history cleanup removed or qualified {0} native lines; elapsed_ms={1} history_chars={2}",removed,timer.ElapsedMilliseconds,current.Length);
    }
    catch(Exception ex) { Log.Write(_owner,"history cleanup failed; command result unchanged: {0}",ex); }
    finally
    {
      try
      {
        if(_paintScope!=null&&_promptBefore!=null)
        {
          bool echo=AppearanceSettings.EchoPromptsToHistoryWindow;
          try { AppearanceSettings.EchoPromptsToHistoryWindow=false; RhinoApp.SetCommandPrompt(_promptBefore); }
          finally { AppearanceSettings.EchoPromptsToHistoryWindow=echo; }
        }
      }
      catch(Exception ex) { Log.Write(_owner,"command prompt restore failed: {0}",ex.Message); }
      finally { _paintScope?.Dispose(); }
    }
  }

  private sealed class CommandPaintScope : IDisposable
  {
    private static bool _unavailableReported;
    private readonly List<IntPtr> _suspendedControls = new();

    internal static CommandPaintScope? TryBegin(string owner,string history,string prompt)
    {
      if(!OperatingSystem.IsWindows()) return null;
      var scope=new CommandPaintScope();
      try
      {
        var main=RhinoApp.MainWindowHandle();
        if(main==IntPtr.Zero) return null;
        uint thread=GetCurrentThreadId();
        var controls=new List<IntPtr>();
        EnumChildWindows(main,(window,_)=>
        {
          if(IsWindowVisible(window)&&GetWindowThreadProcessId(window,IntPtr.Zero)==thread&&IsEditControl(window))
            controls.Add(window);
          return true;
        },IntPtr.Zero);
        var histories=controls.Where(window=>MatchesHistory(ReadWindowText(window),history)).ToArray();
        var parents=histories.Select(GetParent).Where(parent=>parent!=IntPtr.Zero&&parent!=main).ToHashSet();
        foreach(var window in controls)
        {
          // Keep the command input active. Only the history and its adjacent prompt are display text.
          if(!histories.Contains(window)&&
             (!parents.Contains(GetParent(window))||string.IsNullOrWhiteSpace(prompt)||
              !string.Equals(ReadWindowText(window).Trim(),prompt.Trim(),StringComparison.Ordinal))) continue;
          if(GetProp(window,RedrawDisabledProperty)!=IntPtr.Zero) continue;
          UpdateWindow(window);
          SendMessage(window,SetRedrawMessage,IntPtr.Zero,IntPtr.Zero);
          scope._suspendedControls.Add(window);
        }
        if(scope._suspendedControls.Count>0) return scope;
        if(!_unavailableReported)
        {
          _unavailableReported=true;
          Log.Write(owner,"command-pane paint guard unavailable; retaining safe post-call history cleanup");
        }
      }
      catch(Exception ex) { Log.Write(owner,"command-pane paint guard unavailable: {0}",ex.Message); }
      scope.Dispose();
      return null;
    }

    private static bool IsEditControl(IntPtr window)
    {
      var name=new StringBuilder(WindowClassNameCapacity);
      GetClassName(window,name,name.Capacity);
      return name.ToString().Contains("RichEdit",StringComparison.OrdinalIgnoreCase)||
        name.ToString().Equals("Edit",StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadWindowText(IntPtr window)
    {
      int length=GetWindowTextLength(window);
      if(length<=0||length>MaximumHistoryCharacters) return string.Empty;
      var text=new StringBuilder(length+1);
      GetWindowText(window,text,text.Capacity);
      return text.ToString();
    }

    private static bool MatchesHistory(string text,string history)
    {
      var normalized=text.Replace("\r\n","\n").Replace('\r','\n').TrimEnd('\n');
      return normalized.Contains('\n')&&history.Replace("\r\n","\n").Replace('\r','\n').TrimEnd('\n')
        .EndsWith(normalized,StringComparison.Ordinal);
    }

    public void Dispose()
    {
      for(int i=_suspendedControls.Count-1;i>=0;i--)
      {
        var window=_suspendedControls[i];
        if(!IsWindow(window)) continue;
        SendMessage(window,SetRedrawMessage,new IntPtr(1),IntPtr.Zero);
        RedrawWindow(window,IntPtr.Zero,IntPtr.Zero,RefreshControlFlags);
      }
      _suspendedControls.Clear();
    }

    private delegate bool WindowCallback(IntPtr window,IntPtr state);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent,WindowCallback callback,IntPtr state);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr window,StringBuilder name,int capacity);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr window);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr window,StringBuilder text,int capacity);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,IntPtr processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr window,string name);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr window,int message,IntPtr wParam,IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool UpdateWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr window,IntPtr rectangle,IntPtr region,uint flags);
  }
}
