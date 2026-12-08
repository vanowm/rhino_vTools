using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Rhino;
using Rhino.ApplicationSettings;
using Rhino.Commands;
using Rhino.Input;
using vTools.Commands;

namespace vTools;

/// <summary>Recalls commands in idle Rhino without changing native shortcut bindings.</summary>
internal sealed class CommandLineRecall : IDisposable
{
  // Settings and native command pane signatures.
  [CommandDefault("Command Line","vTools.CommandLineRecall.Enabled",
    "On: Plain Up and Down recall commands in idle Rhino. Off: Leave the keys entirely to Rhino.")]
  private const bool Enabled=true; // true enables idle command recall; false leaves Rhino shortcuts in control.
  [CommandDefault("Command Line","vTools.CommandLineRecall.RequireCommandLineFocus",
    "On: Up and Down recall commands only when the command entry is focused. Off: Also replace Up and Down nudging in the idle viewport.")]
  private const bool RequireCommandLineFocus=false; // true requires explicit command-entry focus; false also recalls from the viewport.
  [CommandDefault("Command Line","vTools.CommandLineRecall.HistoryLimit",
    "Number of recent commands kept for this Rhino session, from 1 to 1000.")]
  private const int HistoryLimit=100; // Positive session history capacity, clamped to MaximumHistoryLimit.
  private const int MaximumHistoryLimit=1000; // Upper bound on retained names per Rhino session.
  private const int MaximumDraftLength=32768; // Maximum UTF-16 characters read from the command entry; larger drafts are untouched.
  private const int NativeEchoTailCharacters=4096; // Characters scanned at the end of Rhino's native history for a command echo.
  private const string DefaultCommandEchoPrompt="Command:"; // English native prompt, also used if no localized prompt is available.
  private const int WindowClassCapacity=256; // UTF-16 characters in a Win32 class-name buffer.
  private const int CommandPaneId=59424; // Native Rhino command pane, including docked and floating instances.
  private const int HistoryControlId=101,PromptControlId=102,EntryControlId=106; // Native rich edit controls inside the command pane.
  private const int WindowStyleIndex=-16; // GWL_STYLE: query edit styles without changing them.
  private const int EditMultiline=0x0004,EditReadOnly=0x0800; // ES_MULTILINE and ES_READONLY distinguish the pane's three controls.
  private const int KeyboardHook=2,KeyAction=0; // WH_KEYBOARD, HC_ACTION: process only keys removed from this UI thread's queue.
  private const long KeyReleased=1L<<31; // Win32 transition flag; key-up events are not changed.
  private const uint EditSetSelection=0x00B1; // EM_SETSEL: place the caret after the recalled command.

  private static readonly Func<CommandEventArgs,bool>? IsHidden=typeof(CommandEventArgs)
    .GetProperty("CommandIsHiddenFromUser",BindingFlags.Instance|BindingFlags.Public)?.GetMethod?.CreateDelegate<Func<CommandEventArgs,bool>>();
  private static CommandLineRecall? _instance;
  private readonly RecallHistory _history=new();
  private readonly KeyboardCallback _callback;
  private readonly List<InternalScript> _internalScripts=[];
  private SubmittedCommand? _submitted;
  private FilterInvocation? _filterInvocation;
  private NativeEcho? _lastNativeEcho;
  private EchoCorrection? _echoCorrection;
  private string _echoPrompt=DefaultCommandEchoPrompt;
  private IntPtr _hook,_entry;
  private int _internalDepth;
  private bool _keyFailureLogged,_submissionRunning;

  private sealed record SubmittedCommand(string Line,string Name,bool IsAlias);
  private sealed record FilterInvocation(uint Document,string Line,bool HasSubmittedAlias);
  private sealed record NativeEcho(int Position,string Line);
  private sealed record EchoCorrection(Guid Command,uint Document,string Recorded,string? Submitted);
  private sealed class InternalScript(string name,uint document)
  {
    internal string Name {get;}=name;
    internal uint Document {get;}=document;
  }

  internal static void Start()
  {
    if(OperatingSystem.IsWindows()&&_instance==null)_instance=new CommandLineRecall();
  }

  internal static void Stop()
  {
    _instance?.Dispose();
    _instance=null;
  }

  private CommandLineRecall()
  {
    _callback=OnKey;
    Command.BeginCommand+=RecordCommand;
    Command.EndCommand+=CorrectLateEcho;
    RhinoApp.Idle+=Install;
  }

  private void Install(object? sender,EventArgs e)
  {
    IntPtr main=RhinoApp.MainWindowHandle();
    if(main==IntPtr.Zero)return;
    RhinoApp.Idle-=Install;
    uint thread=GetWindowThreadProcessId(main,out uint owner);
    if(thread!=0&&owner==Environment.ProcessId)_hook=SetWindowsHookEx(KeyboardHook,_callback,IntPtr.Zero,thread);
    if(_hook==IntPtr.Zero)Log.Write(nameof(CommandLineRecall),"could not install command-entry key routing");
    else
    {
      if(!Command.InCommand()&&(RhinoApp.CommandPrompt??"").Trim() is {Length:>0} prompt&&prompt.EndsWith(':'))
        _echoPrompt=prompt;
      _lastNativeEcho=FindNativeEcho(RhinoApp.CommandHistoryWindowText??"",_echoPrompt);
    }
  }

  public void Dispose()
  {
    Command.BeginCommand-=RecordCommand;
    Command.EndCommand-=CorrectLateEcho;
    RhinoApp.Idle-=Install;
    RhinoApp.Idle-=ExpireInternalScripts;
    _internalScripts.Clear();
    ClearSubmission();
    if(_hook!=IntPtr.Zero)UnhookWindowsHookEx(_hook);
    _hook=IntPtr.Zero;
  }

  private void RecordCommand(object? sender,CommandEventArgs e)
  {
    if(IsInternalInvocation(e))return;
    bool filterCommand=string.Equals(e.CommandEnglishName,nameof(vFilterExec),StringComparison.OrdinalIgnoreCase);
    if(filterCommand)_filterInvocation=null;
    _history.Reset();
    string name;
    string? submittedLine=null;
    string? echo=null;
    bool hasSubmittedAlias=false;
    if(_submitted is {IsAlias:true} alias)
    {
      // An alias can begin with a hidden macro helper instead of a visible command.
      name=alias.Line;
      hasSubmittedAlias=_submissionRunning=true;
    }
    else
    {
      var stack=Command.GetCommandStack();
      // Depending on host timing the new command may already be on the stack.
      bool nested=stack is {Length:>1}||stack is {Length:1}&&stack[0]!=e.CommandId;
      if(IsHidden?.Invoke(e)==true)return;
      if(string.IsNullOrWhiteSpace(e.CommandEnglishName))return;
      echo=TakeMatchingNativeEcho(e);
      if(_submitted is {} submitted&&MatchesCommand(submitted.Name,e))submittedLine=submitted.Line;
      // A user-entered apostrophe is distinct from an internal nested command.
      if((nested||_submissionRunning)&&!HasPrefix(submittedLine,'\'')&&!HasPrefix(echo,'\''))return;
      name=string.IsNullOrWhiteSpace(e.CommandLocalName)?"_"+e.CommandEnglishName:e.CommandLocalName;
      if(submittedLine!=null)
      {
        name=MergeEcho(submittedLine,echo);
        _submissionRunning=true;
      }
      else if(echo!=null)name=echo;
    }
    _submitted=null;
    if(filterCommand)
    {
      // vFilterExec knows the invoking alias and whether this run only registers Rhino's repeat entry.
      _filterInvocation=new(e.DocumentRuntimeSerialNumber,name,hasSubmittedAlias);
      return;
    }
    AddHistory(name);
    _echoCorrection=!hasSubmittedAlias&&echo==null&&PrefixLength(submittedLine??"")==0
      ?new(e.CommandId,e.DocumentRuntimeSerialNumber,name,submittedLine):null;
  }

  private void CorrectLateEcho(object? sender,CommandEventArgs e)
  {
    if(_echoCorrection is not { } correction||correction.Command!=e.CommandId||correction.Document!=e.DocumentRuntimeSerialNumber)
      return;
    _echoCorrection=null;
    if(TakeMatchingNativeEcho(e) is {} echo)
      _history.ReplaceNewest(correction.Recorded,correction.Submitted!=null?MergeEcho(correction.Submitted,echo):echo);
  }

  private string? TakeMatchingNativeEcho(CommandEventArgs e)
  {
    var current=FindNativeEcho(RhinoApp.CommandHistoryWindowText??"",_echoPrompt);
    if(current==_lastNativeEcho)return null;
    _lastNativeEcho=current;
    return current!=null&&MatchesCommand(InvocationName(current.Line),e)?current.Line:null;
  }

  private static NativeEcho? FindNativeEcho(string history,string prompt)
  {
    int limit=Math.Max(0,history.Length-NativeEchoTailCharacters);
    for(int end=history.Length;end>limit;)
    {
      int newline=history.LastIndexOf('\n',end-1,end-limit);
      int start=newline<0?limit:newline+1;
      var line=history.AsSpan(start,end-start).Trim();
      int prefix=line.StartsWith(prompt,StringComparison.OrdinalIgnoreCase)?prompt.Length:
        line.StartsWith(DefaultCommandEchoPrompt,StringComparison.OrdinalIgnoreCase)?DefaultCommandEchoPrompt.Length:0;
      if(prefix>0&&line.Length>prefix&&!line[prefix..].Trim().IsEmpty)
        return new(start,line[prefix..].Trim().ToString());
      if(newline<0)break;
      end=newline;
    }
    return null;
  }

  private static bool MatchesCommand(string name,CommandEventArgs e)=>
    string.Equals(name,e.CommandEnglishName,StringComparison.OrdinalIgnoreCase)||
    string.Equals(name,e.CommandLocalName,StringComparison.OrdinalIgnoreCase);

  private static int PrefixLength(string line)
  {
    int length=0;
    while(length<line.Length&&line[length] is ('!' or '_' or '-' or '\''))length++;
    if(length>0&&length<line.Length&&char.IsWhiteSpace(line[length]))
    {
      // Rhino permits separated starting flags such as `! _-Export`.
      while(length<line.Length&&(char.IsWhiteSpace(line[length])||line[length] is ('!' or '_' or '-' or '\'')))length++;
    }
    return length;
  }

  private static bool HasPrefix(string? line,char prefix)=>
    line!=null&&line.AsSpan(0,PrefixLength(line)).Contains(prefix);

  private static string InvocationName(string line)
  {
    var token=line.AsSpan(PrefixLength(line));
    int end=0;
    while(end<token.Length&&!char.IsWhiteSpace(token[end]))end++;
    return token[..end].ToString();
  }

  private static string MergeEcho(string submitted,string? echo)
  {
    if(echo==null||PrefixLength(submitted)>0)return submitted;
    return echo[..PrefixLength(echo)]+submitted;
  }

  internal static T RunInternal<T>(Func<T> run)
  {
    if(_instance is not {} recall)return run();
    recall._internalDepth++;
    try{return run();}
    finally{recall._internalDepth--;}
  }

  internal static bool RunInternalScript(string command,Func<bool> dispatch,uint document=0)
  {
    if(_instance is not {} recall)return dispatch();
    var pending=new InternalScript(command,document==0?RhinoDoc.ActiveDoc?.RuntimeSerialNumber??0:document);
    recall._internalScripts.Add(pending);
    bool accepted=false;
    try{return accepted=RunInternal(dispatch);}
    finally
    {
      if(!accepted)recall._internalScripts.Remove(pending);
      if(recall._internalScripts.Contains(pending))
      {
        // RunScript can return before Rhino starts the command. Keep the exact command until it starts or Rhino goes idle.
        RhinoApp.Idle-=recall.ExpireInternalScripts;
        RhinoApp.Idle+=recall.ExpireInternalScripts;
      }
    }
  }

  private bool IsInternalInvocation(CommandEventArgs e)
  {
    int queued=_internalScripts.FindIndex(script=>(script.Document==0||script.Document==e.DocumentRuntimeSerialNumber)&&
      string.Equals(script.Name,e.CommandEnglishName,StringComparison.OrdinalIgnoreCase));
    if(queued>=0)_internalScripts.RemoveAt(queued);
    return queued>=0||_internalDepth!=0||DeferredNativeCommand.IsDispatching;
  }

  private void ExpireInternalScripts(object? sender,EventArgs e)
  {
    if(_internalDepth!=0||Command.InCommand()||Command.InScriptRunnerCommand())return;
    _internalScripts.Clear();
    RhinoApp.Idle-=ExpireInternalScripts;
  }

  internal static void CompleteFilterInvocation(uint document,string? alias,bool repeatRegistration)
  {
    if(_instance is not {} recall||recall._filterInvocation is not { } invocation||invocation.Document!=document)return;
    recall._filterInvocation=null;
    if(!repeatRegistration)recall.AddHistory(invocation.HasSubmittedAlias?invocation.Line:alias??invocation.Line);
  }

  private void AddHistory(string name)
  {
    _echoCorrection=null;
    int limit=Math.Clamp(CommandDefaults.Get("Command Line","vTools.CommandLineRecall.HistoryLimit",HistoryLimit),1,MaximumHistoryLimit);
    _history.Add(name,limit);
  }

  private IntPtr OnKey(int code,IntPtr key,IntPtr state)
  {
    try
    {
      var pressed=(Keys)key.ToInt32();
      if(code==KeyAction&&(state.ToInt64()&KeyReleased)==0&&pressed is (Keys.Up or Keys.Down or Keys.Enter or Keys.Space)&&
        Control.ModifierKeys==Keys.None&&
        CommandDefaults.Get("Command Line","vTools.CommandLineRecall.Enabled",Enabled))
      {
        IntPtr focus=GetFocus();
        if(pressed is Keys.Enter or Keys.Space)CaptureSubmission(focus,Command.InCommand());
        else if(TryRouteRecall(focus,pressed==Keys.Up))return (IntPtr)1;
      }
    }
    catch(Exception ex)
    {
      ReportKeyFailure(ex);
    }
    return CallNextHookEx(_hook,code,key,state);
  }

  private void CaptureSubmission(IntPtr focus,bool insideCommand)
  {
    if(!insideCommand)ClearSubmission();
    if(focus==IntPtr.Zero)return;
    IntPtr entry=focus;
    if(!IsCommandEntry(focus))
    {
      IntPtr main=RhinoApp.MainWindowHandle();
      if(!IsViewportFocus(focus,main,ActiveViewHandle()))return;
      entry=FindCommandEntry(main);
    }
    if(entry==IntPtr.Zero||ReadEntry(entry) is not {} input)return;
    string line=input.Trim();
    string name=InvocationName(line);
    if(name.Length==0)return;
    bool alias=CommandAliasList.IsAlias(name);
    if(insideCommand&&(!(HasPrefix(line,'!')||HasPrefix(line,'\''))||!alias&&!Command.IsCommand(name)))return;
    ClearSubmission();
    _submitted=new(line,name,alias);
    // Drop unconsumed input at idle and keep a submitted line's expansion out of the history.
    RhinoApp.Idle+=EndSubmissionAtIdle;
  }

  private void EndSubmissionAtIdle(object? sender,EventArgs e)
  {
    if(!Command.InCommand()&&!Command.InScriptRunnerCommand())ClearSubmission();
  }

  private void ClearSubmission()
  {
    _submitted=null;
    _submissionRunning=false;
    RhinoApp.Idle-=EndSubmissionAtIdle;
  }

  private bool TryRouteRecall(IntPtr focus,bool older)
  {
    var doc=RhinoDoc.ActiveDoc;
    if(focus==IntPtr.Zero||_internalDepth!=0||DeferredNativeCommand.IsDispatching||
      Command.InCommand()||Command.InScriptRunnerCommand()||RhinoApp.InCommand!=0||
      doc!=null&&(doc.InCommand(false)!=0||RhinoGet.InGet(doc)))return false;
    if(IsCommandEntry(focus))
    {
      RecallInEntry(focus,older,focusOnRecall:false);
      return true;
    }
    if(CommandDefaults.Get("Command Line","vTools.CommandLineRecall.RequireCommandLineFocus",RequireCommandLineFocus)||
      NestWorkflow.ActiveWindow is {IsDisposed:false,Visible:true} nest&&doc?.RuntimeSerialNumber==nest.DocumentSerial)
      return false;
    IntPtr main=RhinoApp.MainWindowHandle();
    if(!IsViewportFocus(focus,main,ActiveViewHandle()))return false;
    IntPtr entry=FindCommandEntry(main);
    if(entry!=IntPtr.Zero)RecallInEntry(entry,older,focusOnRecall:true);
    // Viewport recall owns these keys even with empty history or a hidden command pane.
    return true;
  }

  private static bool IsViewportFocus(IntPtr focus,IntPtr main,IntPtr view)=>
    focus==main||view!=IntPtr.Zero&&(focus==view||IsChild(view,focus));
  private static IntPtr ActiveViewHandle()=>RhinoDoc.ActiveDoc?.Views.ActiveView?.Handle??IntPtr.Zero;

  private IntPtr FindCommandEntry(IntPtr main)
  {
    bool Usable(IntPtr window)=>IsCommandEntry(window)&&IsWindowVisible(window)&&IsWindowEnabled(window);
    if(Usable(_entry))return _entry;
    if(main==IntPtr.Zero)return IntPtr.Zero;
    IntPtr entry=IntPtr.Zero;
    bool Scan(IntPtr window,IntPtr state)
    {
      if(!Usable(window))return true;
      entry=window;
      return false;
    }
    EnumChildWindows(main,Scan,IntPtr.Zero);
    if(entry!=IntPtr.Zero)return entry;
    uint thread=GetWindowThreadProcessId(main,out _);
    if(thread!=0)
      EnumThreadWindows(thread,(window,state)=>
      {
        if(window!=main&&IsWindowVisible(window))EnumChildWindows(window,Scan,IntPtr.Zero);
        return entry==IntPtr.Zero;
      },IntPtr.Zero);
    return entry;
  }

  private void RecallInEntry(IntPtr entry,bool older,bool focusOnRecall)
  {
    if(entry!=_entry)
    {
      _entry=entry;
      _history.Reset();
    }
    try
    {
      if(ReadEntry(entry) is {} current&&_history.Move(current,older,out string replacement)&&replacement!=current)
      {
        if(focusOnRecall)SetFocus(entry);
        if((!focusOnRecall||GetFocus()==entry)&&SetWindowText(entry,replacement))
          SendMessage(entry,EditSetSelection,(IntPtr)replacement.Length,(IntPtr)replacement.Length);
        else _history.Reset();
      }
    }
    catch(Exception ex){ReportKeyFailure(ex);}
  }

  private static string? ReadEntry(IntPtr entry)
  {
    int length=GetWindowTextLength(entry);
    if(length>MaximumDraftLength)return null;
    var text=new StringBuilder(length+1);
    GetWindowText(entry,text,text.Capacity);
    return text.ToString();
  }

  private void ReportKeyFailure(Exception ex)
  {
    _history.Reset();
    if(_keyFailureLogged)return;
    _keyFailureLogged=true;
    Log.Write(nameof(CommandLineRecall),"command-entry key routing failed: {0}",ex.Message);
  }

  internal static bool IsCommandEntry(IntPtr focus)
  {
    if(focus==IntPtr.Zero||GetDlgCtrlID(focus)!=EntryControlId)return false;
    IntPtr pane=GetParent(focus);
    return pane!=IntPtr.Zero&&GetDlgCtrlID(pane)==CommandPaneId&&
      IsRichEdit(focus,0)&&IsRichEdit(GetDlgItem(pane,HistoryControlId),EditReadOnly|EditMultiline)&&
      IsRichEdit(GetDlgItem(pane,PromptControlId),EditReadOnly);
  }

  private static bool IsRichEdit(IntPtr window,int style)
  {
    if(window==IntPtr.Zero||(GetWindowLong(window,WindowStyleIndex)&(EditMultiline|EditReadOnly))!=style)return false;
    var name=new StringBuilder(WindowClassCapacity);
    GetClassName(window,name,name.Capacity);
    return name.ToString().StartsWith("RichEdit",StringComparison.OrdinalIgnoreCase);
  }

  internal sealed class RecallHistory
  {
    private readonly List<string> _commands=[];
    private int _index=-1;
    private string _draft="";
    internal void Reset(){_index=-1;_draft="";}

    internal void Add(string name,int limit)
    {
      Reset();
      if(_commands.Count==0||!string.Equals(_commands[0],name,StringComparison.OrdinalIgnoreCase))_commands.Insert(0,name);
      if(_commands.Count>limit)_commands.RemoveRange(limit,_commands.Count-limit);
    }

    internal void ReplaceNewest(string before,string after)
    {
      if(_commands.Count==0||!string.Equals(_commands[0],before,StringComparison.Ordinal))return;
      _commands[0]=after;
      if(_commands.Count>1&&string.Equals(_commands[1],after,StringComparison.OrdinalIgnoreCase))_commands.RemoveAt(1);
      Reset();
    }

    internal bool Move(string current,bool older,out string replacement)
    {
      replacement=current;
      if(_index>=0&&!string.Equals(_commands[_index],current,StringComparison.Ordinal))Reset();
      if(_commands.Count==0||_index<0&&!older)return false;
      if(_index<0)_draft=current;
      _index=Math.Clamp(_index+(older?1:-1),-1,_commands.Count-1);
      replacement=_index>=0?_commands[_index]:_draft;
      if(_index<0)_draft="";
      return true;
    }
  }

  private delegate IntPtr KeyboardCallback(int code,IntPtr key,IntPtr state);
  private delegate bool WindowCallback(IntPtr window,IntPtr state);
  [DllImport("user32.dll",SetLastError=true)]private static extern IntPtr SetWindowsHookEx(int kind,KeyboardCallback callback,IntPtr module,uint thread);
  [DllImport("user32.dll")]private static extern bool UnhookWindowsHookEx(IntPtr hook);
  [DllImport("user32.dll")]private static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr key,IntPtr state);
  [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
  [DllImport("user32.dll")]private static extern IntPtr GetFocus();
  [DllImport("user32.dll")]private static extern IntPtr SetFocus(IntPtr window);
  [DllImport("user32.dll")]private static extern bool IsChild(IntPtr parent,IntPtr child);
  [DllImport("user32.dll")]private static extern bool IsWindowVisible(IntPtr window);
  [DllImport("user32.dll")]private static extern bool IsWindowEnabled(IntPtr window);
  [DllImport("user32.dll")]private static extern bool EnumChildWindows(IntPtr parent,WindowCallback callback,IntPtr state);
  [DllImport("user32.dll")]private static extern bool EnumThreadWindows(uint thread,WindowCallback callback,IntPtr state);
  [DllImport("user32.dll")]private static extern int GetDlgCtrlID(IntPtr window);
  [DllImport("user32.dll")]private static extern IntPtr GetParent(IntPtr window);
  [DllImport("user32.dll")]private static extern IntPtr GetDlgItem(IntPtr window,int id);
  [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetWindowLong(IntPtr window,int index);
  [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetClassName(IntPtr window,StringBuilder value,int capacity);
  [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetWindowTextLength(IntPtr window);
  [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetWindowText(IntPtr window,StringBuilder value,int capacity);
  [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern bool SetWindowText(IntPtr window,string value);
  [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern IntPtr SendMessage(IntPtr window,uint message,IntPtr wParam,IntPtr lParam);
}
