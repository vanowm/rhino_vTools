using System;
using System.Runtime.InteropServices;
using System.Text;
using Rhino;
using Timer = System.Windows.Forms.Timer;

namespace vTools;

internal sealed class DocumentTitleIndicator : IDisposable
{
  [CommandDefault("vToolsPlugIn", "vTools.DocumentTitleIndicator.ShowUnsavedDocumentMarker",
    "On: append * to the document name in Rhino's title when there are unsaved changes.\nOff: leave Rhino's title unchanged. Applied after Rhino restarts.")]
  private const bool ShowUnsavedDocumentMarker=true; // True marks unsaved changes; false leaves the window title alone.
  private const int RefreshIntervalMilliseconds=250; // Positive UI polling interval in milliseconds; independent of viewport redraws.
  private const char TitleMarker='*'; // No space between the document caption and the unsaved marker.
  private const string RhinoTitleSeparator=" - Rhino"; // Matches the Rhino or Rhinoceros app name after the document caption.

  private static DocumentTitleIndicator? _instance;
  private readonly Timer _timer=new(){Interval=RefreshIntervalMilliseconds};
  private readonly StringBuilder _captionBuffer=new();
  private IntPtr _window;
  private (string Original,string Marked)? _ownedCaption;

  internal static void Start()
  {
    if(!OperatingSystem.IsWindows()||_instance!=null||
       !CommandDefaults.Get("vToolsPlugIn","vTools.DocumentTitleIndicator.ShowUnsavedDocumentMarker",ShowUnsavedDocumentMarker))return;
    _instance=new DocumentTitleIndicator();
    _instance._timer.Start();
  }

  internal static void Stop()
  {
    _instance?.Dispose();
    _instance=null;
  }

  private DocumentTitleIndicator() => _timer.Tick+=Refresh;

  private void Refresh(object? sender,EventArgs args)
  {
    bool modified=RhinoDoc.ActiveDoc is {IsHeadless:false,Modified:true};
    if(modified||_ownedCaption!=null)
      RefreshCaption(RhinoApp.MainWindowHandle(),modified);
  }

  private void RefreshCaption(IntPtr window,bool modified)
  {
    if(window!=_window)
    {
      ClearCaptionMarker();
      _window=window;
    }
    if(!modified)
    {
      ClearCaptionMarker();
      return;
    }

    var caption=ReadCaption(window);
    if(caption==null||caption==_ownedCaption?.Marked)return;
    _ownedCaption=null;
    if(caption.Contains(TitleMarker))return; // Another owner already has a marker.
    int separator=caption.LastIndexOf(RhinoTitleSeparator,StringComparison.OrdinalIgnoreCase);
    var marked=caption.Insert(separator>0?separator:caption.Length,TitleMarker.ToString());
    if(SetWindowText(window,marked))_ownedCaption=(caption,marked);
  }

  private void ClearCaptionMarker()
  {
    var owned=_ownedCaption;
    _ownedCaption=null;
    // Rhino can replace its caption on save or on a document switch. Do not overwrite it.
    if(owned is { } caption&&ReadCaption(_window)==caption.Marked)
      SetWindowText(_window,caption.Original);
  }

  private string? ReadCaption(IntPtr window)
  {
    if(window==IntPtr.Zero)return null;
    int length=GetWindowTextLength(window);
    if(length<=0)return null;
    _captionBuffer.Clear();
    _captionBuffer.EnsureCapacity(length+1);
    return GetWindowText(window,_captionBuffer,_captionBuffer.Capacity)>0?_captionBuffer.ToString():null;
  }

  public void Dispose()
  {
    _timer.Dispose();
    ClearCaptionMarker();
  }

  [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr window);
  [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr window,StringBuilder text,int capacity);
  [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool SetWindowText(IntPtr window,string text);
}
