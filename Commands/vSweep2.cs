using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Rhino;
using Rhino.ApplicationSettings;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input;
using Rhino.Input.Custom;

namespace vTools.Commands;

[Guid("54c9165a-6efe-48b5-8ce9-285aa917fec9")]
[CommandStyle(Style.ScriptRunner)]
public sealed class vSweep2 : vToolsCommand
{
  // Defaults and customizable constants
  [global::vTools.CommandDefault("vSweep2", "vTools.Commands.vSweep2.DefaultFlipNormal", "On: Plain OK also reverses the final surface. Off: Only Flip reverses it.")]
  private const bool DefaultFlipNormal = false; // true reverses plain OK as well; false flips only when Flip is clicked.
  private const int DialogPollMilliseconds = 60; // UI-thread polling interval while waiting for the native options dialog.
  private const string OptionsDialogTitle = "Sweep 2 Rail Options"; // Native English dialog caption, checked before adding a control.
  private const string SlashButtonCaption = "Add Slash"; // Native button used as a second identity check.
  private const string FlipButtonCaption = "Flip"; // Accept and reverse the sweep from the dialog's bottom row.
  private const int CaptionBufferLength = 256; // Maximum dialog/control text length read when matching the native layout.
  private const int FooterInset = 8; // Minimum horizontal inset in pixels at 96 DPI.
  private const int MinFooterGap = 6; // Minimum gap between footer buttons in pixels at 96 DPI.
  private const int FooterAlignmentTolerance = 2; // Maximum vertical alignment difference in pixels at 96 DPI.
  private const int FooterTextPaddingX = 24; // Total horizontal padding around the label in pixels at 96 DPI.
  private const int FooterTextPaddingY = 8; // Total vertical padding around the label in pixels at 96 DPI.
  private const int RailFitDegree = 3; // Cubic fitting for replay of sweeps made by the original vSweep2.

  private const string Tag = "vSweep2";
  private const string NativeCommand = "Sweep2";
  private const int OriginalSweepHistoryVersion = 1;
  private const int LegacyLinkedFlipHistoryVersion = 2;
  private const int SourceSweepKey = 0;

  // Keep the original history schema readable for drawings made with the earlier command.
  private const int InputCountKey = 0;
  private const int FlipKey = 1;
  private const int HeightKey = 2;
  private const int FitRailsKey = 3;
  private const int ClosedKey = 4;
  private const int SectionModeKey = 5;
  private const int SectionPointsKey = 6;
  private const int SectionToleranceKey = 7;
  private const int AbsoluteToleranceKey = 8;
  private const int AngleToleranceKey = 9;
  private const int PieceIndexKey = 10;
  private const int PieceCountKey = 11;
  private const int FirstInputKey = 32;
  private static readonly SweepRebuild[] SectionModes = [SweepRebuild.None, SweepRebuild.Rebuild, SweepRebuild.Refit];

  public override string EnglishName => Tag;

  protected override Result RunCommand(RhinoDoc doc, RunMode mode)
  {
    var requestFlip = CommandDefaults.Get(Tag, "vTools.Commands.vSweep2.DefaultFlipNormal", DefaultFlipNormal);
    using var flipButton = new NativeFlipButton(requestFlip);
    var created = new List<Guid>();
    bool sweeping = false;
    Result? result = null;
    bool recordingEnabled = HistorySettings.RecordingEnabled;

    bool IsSweep(CommandEventArgs e) => e.Document?.RuntimeSerialNumber == doc.RuntimeSerialNumber &&
      e.CommandEnglishName.Equals(NativeCommand, StringComparison.OrdinalIgnoreCase);

    void Begin(object? sender, CommandEventArgs e)
    {
      if (!IsSweep(e)) return;
      sweeping = true;
      flipButton.Start();
    }

    void End(object? sender, CommandEventArgs e)
    {
      if (!IsSweep(e)) return;
      sweeping = false;
      result = e.CommandResult;
      flipButton.Stop();
    }

    void Added(object? sender, RhinoObjectEventArgs e)
    {
      if (sweeping && e.TheObject is { IsReference: false, Geometry: Brep or Surface } obj &&
          obj.Document?.RuntimeSerialNumber == doc.RuntimeSerialNumber)
        created.Add(obj.Id);
    }

    Command.BeginCommand += Begin;
    Command.EndCommand += End;
    RhinoDoc.AddRhinoObject += Added;
    try
    {
      // The in-place flip needs the native Sweep2 record, even when recording was off.
      if (!recordingEnabled) HistorySettings.RecordingEnabled = true;
      try
      {
        CommandLineRecall.RunInternal(() => RhinoApp.RunScript(doc.RuntimeSerialNumber, "_" + NativeCommand, false));
      }
      finally
      {
        flipButton.Stop();
        Command.BeginCommand -= Begin;
        Command.EndCommand -= End;
        RhinoDoc.AddRhinoObject -= Added;
      }

      if (result != Result.Success) return result ?? Result.Failure;
      if (!flipButton.WasShown)
      {
        Log.Write(Tag, "No compatible native Sweep2 options window was located; output was left unchanged.");
        RhinoApp.WriteLine("vSweep2: Flip normal was unavailable in this Sweep2 dialog.");
        return Result.Success;
      }
      if (flipButton.Flip) FlipResult(doc, created);
      return Result.Success;
    }
    finally
    {
      if (!recordingEnabled) HistorySettings.RecordingEnabled = false;
    }
  }

  private static void FlipResult(RhinoDoc doc, List<Guid> created)
  {
    var sources = created.Distinct().Select(doc.Objects.FindId)
      .Where(obj => obj is { IsDeleted: false, Visible: true, Geometry: Brep or Surface }).ToArray();
    if (sources is not [RhinoObject source] || !source.HasHistoryRecord())
    {
      ReportUnavailable("In-place Flip requires one native Sweep2 result with History.");
      return;
    }

    if (!Sweep2Native.TryGet(Tag, out var sdk))
    {
      ReportUnavailable(Sweep2Native.UnavailableMessage);
      return;
    }

    uint undo = doc.UndoRecordingEnabled && !doc.UndoRecordingIsActive ? doc.BeginUndoRecord("Flip Sweep2 normal") : 0;
    try
    {
      if (sdk.Apply(doc, source.Id, Sweep2Native.Action.FlipNew, Tag))
        RhinoApp.WriteLine("vSweep2: Flipped in place and verified History replay. No duplicate added.");
    }
    finally
    {
      if (undo != 0) doc.EndUndoRecord(undo);
      doc.Views.Redraw();
    }

    static void ReportUnavailable(string reason)
    {
      Log.Write(Tag, $"Kept native Sweep2 unchanged: {reason}");
      RhinoApp.WriteLine($"vSweep2: The native sweep was kept unchanged. {reason}");
    }
  }

  private static Brep? ReverseSurface(GeometryBase? geometry)
  {
    var reversed = geometry switch
    {
      Brep brep => brep.DuplicateBrep(),
      Surface surface => surface.ToBrep(),
      _ => null
    };
    reversed?.Flip();
    return reversed;
  }

  protected override bool ReplayHistory(ReplayHistoryData data)
  {
    if (data.HistoryVersion == OriginalSweepHistoryVersion) return ReplayOriginalSweep(data);
    if (data.Results is not { Length: 1 } results)
      return false;
    if (data.HistoryVersion != LegacyLinkedFlipHistoryVersion)
      return Sweep2Native.TryGet(Tag, out var sdk) && sdk.Replay(data, results[0]);
    try
    {
      using var source = data.GetRhinoObjRef(SourceSweepKey);
      using var reversed = ReverseSurface(source?.Object()?.Geometry);
      return reversed != null && results[0].UpdateToBrep(reversed, results[0].ExistingObject?.Attributes);
    }
    catch (Exception ex)
    {
      Log.Write(Tag, $"Could not replay the sweep flip: {ex}");
      return false;
    }
  }

  private static Brep[] MakeSweep(Curve[] curves, SweepOptions options, double tolerance, double angleTolerance)
  {
    if (options.Closed && (!curves[0].IsClosed || !curves[1].IsClosed))
      return [];
    // Leave straight rails exact even when fitting is enabled.
    var fitRailA = options.FitRails && !curves[0].IsLinear(tolerance);
    var fitRailB = options.FitRails && !curves[1].IsLinear(tolerance);
    using var fitA = fitRailA ? curves[0].Fit(RailFitDegree, tolerance, angleTolerance) : null;
    using var fitB = fitRailB ? curves[1].Fit(RailFitDegree, tolerance, angleTolerance) : null;
    if ((fitRailA && fitA == null) || (fitRailB && fitB == null))
      return [];

    var sweep = Brep.CreateFromSweep(fitA ?? curves[0], fitB ?? curves[1], curves.Skip(2), Point3d.Unset, Point3d.Unset,
      options.Closed, tolerance, options.SectionMode,
      options.SectionMode == SweepRebuild.Rebuild ? options.SectionPoints : 0,
      options.SectionMode == SweepRebuild.Refit ? options.SectionTolerance > 0 ? options.SectionTolerance : tolerance : 0,
      options.MaintainHeight, autoAdjust: true) ?? [];
    if (sweep.Any(brep => !brep.IsValid))
    {
      DisposeGeometry(sweep);
      return [];
    }
    return sweep;
  }

  private static bool ReplayOriginalSweep(ReplayHistoryData data)
  {
    if (data.Results is not { Length: 1 } results ||
        !data.TryGetInt(InputCountKey, out var count) || count < 3 ||
        !data.TryGetBool(FlipKey, out var flip) || !data.TryGetBool(HeightKey, out var height) ||
        !data.TryGetBool(FitRailsKey, out var fitRails) || !data.TryGetBool(ClosedKey, out var closed) ||
        !data.TryGetInt(SectionModeKey, out var mode) || !data.TryGetInt(SectionPointsKey, out var points) ||
        !data.TryGetDouble(SectionToleranceKey, out var sectionTolerance) ||
        !data.TryGetDouble(AbsoluteToleranceKey, out var tolerance) || !data.TryGetDouble(AngleToleranceKey, out var angle) ||
        !data.TryGetInt(PieceIndexKey, out var index) || !data.TryGetInt(PieceCountKey, out var expectedPieces) ||
        index < 0 || index >= expectedPieces || !SectionModes.Contains((SweepRebuild)mode))
      return false;

    var refs = new List<ObjRef>();
    try
    {
      var curves = new List<Curve>();
      for (var i = 0; i < count; i++)
      {
        var input = data.GetRhinoObjRef(FirstInputKey + i);
        if (input == null) return false;
        refs.Add(input);
        if (input.Curve() is not { IsValid: true } curve) return false;
        curves.Add(curve);
      }

      var options = new SweepOptions(flip, height, fitRails, closed, (SweepRebuild)mode, points, sectionTolerance);
      var pieces = MakeSweep(curves.ToArray(), options, tolerance, angle);
      try
      {
        if (pieces.Length != expectedPieces)
        {
          Log.Write(Tag, $"History replay kept the previous sweep: expected {expectedPieces} pieces, got {pieces.Length}.");
          return false;
        }
        if (flip) pieces[index].Flip();
        return results[0].UpdateToBrep(pieces[index], results[0].ExistingObject?.Attributes);
      }
      finally { DisposeGeometry(pieces); }
    }
    catch (Exception ex)
    {
      Log.Write(Tag, $"Sweep History replay failed: {ex}");
      return false;
    }
    finally { foreach (var input in refs) input.Dispose(); }
  }

  private static void DisposeGeometry(IEnumerable<Brep> pieces)
  {
    foreach (var piece in pieces) piece.Dispose();
  }

  private sealed record SweepOptions(bool Flip, bool MaintainHeight, bool FitRails, bool Closed,
    SweepRebuild SectionMode, int SectionPoints, double SectionTolerance);

  private sealed class NativeFlipButton : IDisposable
  {
    private const int IdOk = 1;
    private const int IdCancel = 2;
    private const int IdHelp = 9;
    private const int FlipButtonId = 0x5409;
    private const int DefaultDpi = 96;
    private const uint CommandMessage = 0x0111;
    private const uint NcDestroyMessage = 0x0082;
    private const uint GetFontMessage = 0x0031;
    private const uint SetFontMessage = 0x0030;
    private const uint ButtonClickMessage = 0x00F5;
    private const uint PushButtonStyle = 0x40010000; // WS_CHILD | WS_TABSTOP | BS_PUSHBUTTON.
    private const uint NoActivate = 0x0010;
    private const uint NoZOrder = 0x0004;
    private const uint NoSize = 0x0001;
    private const uint NoMove = 0x0002;
    private const uint Show = 0x0040;

    private readonly System.Windows.Forms.Timer _timer = new() { Interval = DialogPollMilliseconds };
    private readonly uint _threadId = GetCurrentThreadId();
    private readonly SubclassCallback _callback;
    private readonly bool _flipByDefault;
    private nint _dialog;
    private nint _flipButton;
    private nint _okButton;
    private nint _lastAttempt;
    private FooterButton[] _originalFooter = [];
    private bool _acceptingFlip;

    internal bool Flip { get; private set; }
    internal bool WasShown { get; private set; }

    internal NativeFlipButton(bool initial)
    {
      _flipByDefault = initial;
      _callback = HandleMessage;
      _timer.Tick += FindDialog;
    }

    internal void Start() => _timer.Start();
    internal void Stop() => _timer.Stop();

    private void FindDialog(object? sender, EventArgs e)
    {
      if (_dialog != 0 && IsWindowVisible(_dialog)) return;
      try
      {
        EnumThreadWindows(_threadId, (window, _) =>
        {
          if (!IsWindowVisible(window) || window == _lastAttempt ||
              !Caption(window).Equals(OptionsDialogTitle, StringComparison.OrdinalIgnoreCase))
            return true;

          nint slash = 0;
          EnumChildWindows(window, (child, _) =>
          {
            if (!Caption(child).Equals(SlashButtonCaption, StringComparison.OrdinalIgnoreCase)) return true;
            slash = child;
            return false;
          }, 0);
          if (slash == 0) return true;
          _lastAttempt = window;
          Attach(window);
          return _dialog != window;
        }, 0);
      }
      catch (Exception ex)
      {
        Stop();
        Log.Write(Tag, $"Could not extend the native Sweep2 options dialog: {ex}");
      }
    }

    private void Attach(nint dialog)
    {
      if (!GetClientRect(dialog, out var client) || GetDlgItem(dialog, FlipButtonId) != 0) return;
      var children = new List<nint>();
      EnumChildWindows(dialog, (child, _) =>
      {
        if (GetParent(child) == dialog && IsWindowVisible(child)) children.Add(child);
        return true;
      }, 0);
      nint ok = FindButton(IdOk, "OK"), cancel = FindButton(IdCancel, "Cancel"), help = FindButton(IdHelp, "Help");
      if (ok == 0 || cancel == 0 || !ReadBounds(ok, dialog, out var okBounds) ||
          !ReadBounds(cancel, dialog, out var cancelBounds) || cancelBounds.Left < okBounds.Right) return;
      int dpi = (int)GetDpiForWindow(dialog);
      if (dpi <= 0) dpi = DefaultDpi;
      int Scale(int size) => Math.Max(1, (size * dpi + DefaultDpi / 2) / DefaultDpi);
      if (Math.Abs(okBounds.Top - cancelBounds.Top) > Scale(FooterAlignmentTolerance)) return;
      var footer = new List<FooterButton> { new(ok, okBounds), new(cancel, cancelBounds) };
      if (help != 0 && help != ok && help != cancel && ReadBounds(help, dialog, out var helpBounds) &&
          Math.Abs(okBounds.Top - helpBounds.Top) <= Scale(FooterAlignmentTolerance))
        footer.Add(new(help, helpBounds));
      footer.Sort((left, right) => left.Bounds.Left.CompareTo(right.Bounds.Left));
      // Match the largest native button and leave room for every label in its actual dialog font.
      int buttonWidth = footer.Max(item => item.Bounds.Width);
      int buttonHeight = footer.Max(item => item.Bounds.Height);
      foreach (var item in footer) IncludeLabel(item.Window, Caption(item.Window));
      IncludeLabel(ok, FlipButtonCaption);
      int inset = Scale(FooterInset);
      int minGap = Scale(MinFooterGap);
      int totalButtonWidth = (footer.Count + 1) * buttonWidth;
      int gap = Math.Min(Math.Max(minGap, cancelBounds.Left - okBounds.Right),
        (client.Width - inset * 2 - totalButtonWidth) / footer.Count);
      if (gap < minGap || buttonWidth <= 0 || buttonHeight <= 0) return;
      int width = totalButtonWidth + gap * footer.Count;
      int x = Math.Clamp((footer[0].Bounds.Left + footer[^1].Bounds.Right - width) / 2,
        inset, client.Right - inset - width);
      int y = Math.Min(okBounds.Top, client.Bottom - inset - buttonHeight);
      if (y < client.Top) return;
      var row = new Rect { Left = x, Right = x + width, Top = y, Bottom = y + buttonHeight };
      if (children.Any(child => !footer.Any(item => item.Window == child) && ReadBounds(child, dialog, out var bounds) &&
          bounds.Left < row.Right && bounds.Right > row.Left && bounds.Top < row.Bottom && bounds.Bottom > row.Top))
        return;

      var moved = new List<FooterButton>();
      int flipX = 0;
      foreach (var item in footer)
      {
        moved.Add(new(item.Window, new Rect { Left = x, Top = y, Right = x + buttonWidth, Bottom = y + buttonHeight }));
        x += buttonWidth + gap;
        if (item.Window != ok) continue;
        flipX = x;
        x += buttonWidth + gap;
      }
      Detach();
      var button = CreateWindowEx(0, "Button", FlipButtonCaption, PushButtonStyle, flipX, y, buttonWidth, buttonHeight,
        dialog, FlipButtonId, 0, 0);
      if (button == 0) return;
      if (!SetWindowSubclass(dialog, _callback, 0, 0))
      {
        DestroyWindow(button);
        return;
      }

      _dialog = dialog;
      _flipButton = button;
      _okButton = ok;
      _originalFooter = footer.ToArray();
      var font = SendMessage(ok, GetFontMessage, 0, 0);
      if (font != 0) SendMessage(button, SetFontMessage, font, 1);
      if (!PositionFooter(moved) || !SetWindowPos(button, ok, 0, 0, 0, 0, NoMove | NoSize | NoActivate | Show))
      {
        Detach();
        return;
      }
      WasShown = true;

      void IncludeLabel(nint control, string label)
      {
        if (!MeasureLabel(control, label, out var size)) return;
        buttonWidth = Math.Max(buttonWidth, size.Width + Scale(FooterTextPaddingX));
        buttonHeight = Math.Max(buttonHeight, size.Height + Scale(FooterTextPaddingY));
      }

      nint FindButton(int id, string caption)
      {
        var control = GetDlgItem(dialog, id);
        if (children.Contains(control) && IsButton(control)) return control;
        return children.FirstOrDefault(child => IsButton(child) && Caption(child).Equals(caption, StringComparison.OrdinalIgnoreCase));
      }
    }

    private static bool PositionFooter(IReadOnlyList<FooterButton> buttons)
    {
      var batch = BeginDeferWindowPos(buttons.Count);
      if (batch == 0) return false;
      foreach (var item in buttons)
      {
        batch = DeferWindowPos(batch, item.Window, 0, item.Bounds.Left, item.Bounds.Top, item.Bounds.Width, item.Bounds.Height, NoZOrder | NoActivate);
        if (batch == 0) return false;
      }
      return EndDeferWindowPos(batch);
    }

    private static bool ReadBounds(nint child, nint dialog, out Rect bounds)
    {
      if (!GetWindowRect(child, out bounds)) return false;
      MapWindowPoints(0, dialog, ref bounds, 2);
      return true;
    }

    private static bool IsButton(nint window)
    {
      var name = new StringBuilder(CaptionBufferLength);
      GetClassName(window, name, name.Capacity);
      return name.ToString().Equals("Button", StringComparison.OrdinalIgnoreCase);
    }

    private static bool MeasureLabel(nint control, string label, out TextSize size)
    {
      size = default;
      var dc = GetDC(control);
      if (dc == 0) return false;
      var font = SendMessage(control, GetFontMessage, 0, 0);
      var previous = font != 0 ? SelectObject(dc, font) : 0;
      try { return GetTextExtentPoint32(dc, label, label.Length, out size); }
      finally
      {
        if (previous != 0 && previous != -1) SelectObject(dc, previous);
        ReleaseDC(control, dc);
      }
    }

    private nint HandleMessage(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
      if (message == CommandMessage && ((long)wParam >> 16) == 0)
      {
        int command = (int)((long)wParam & 0xffff);
        if (command == FlipButtonId && (lParam == _flipButton || lParam == 0))
        {
          if (IsWindowEnabled(_okButton))
          {
            _acceptingFlip = true;
            try { SendMessage(_okButton, ButtonClickMessage, 0, 0); }
            finally { _acceptingFlip = false; }
          }
          return 0;
        }
        if (lParam == _okButton || (lParam == 0 && command == IdOk))
          Flip = _acceptingFlip || _flipByDefault;
      }
      if (message == NcDestroyMessage)
      {
        RemoveWindowSubclass(window, _callback, id);
        _dialog = _flipButton = _okButton = _lastAttempt = 0;
        _originalFooter = [];
      }
      return DefSubclassProc(window, message, wParam, lParam);
    }

    private void Detach()
    {
      if (_dialog != 0) RemoveWindowSubclass(_dialog, _callback, 0);
      if (_flipButton != 0) DestroyWindow(_flipButton);
      if (_originalFooter.Length > 0) PositionFooter(_originalFooter);
      _dialog = _flipButton = _okButton = 0;
      _originalFooter = [];
    }

    private static string Caption(nint window)
    {
      var buffer = new StringBuilder(CaptionBufferLength);
      GetWindowText(window, buffer, buffer.Capacity);
      return buffer.ToString().Replace("&", string.Empty).Trim();
    }

    public void Dispose()
    {
      _timer.Stop();
      _timer.Tick -= FindDialog;
      _timer.Dispose();
      Detach();
    }

    private delegate bool EnumWindowCallback(nint window, nint data);
    private delegate nint SubclassCallback(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
      public int Left, Top, Right, Bottom;
      internal readonly int Width => Right - Left;
      internal readonly int Height => Bottom - Top;
    }
    [StructLayout(LayoutKind.Sequential)] private struct TextSize { public int Width, Height; }
    private readonly record struct FooterButton(nint Window, Rect Bounds);

    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint threadId, EnumWindowCallback callback, nint data);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, EnumWindowCallback callback, nint data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] private static extern nint GetParent(nint window);
    [DllImport("user32.dll")] private static extern nint GetDlgItem(nint dialog, int id);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern int MapWindowPoints(nint from, nint to, ref Rect rect, uint count);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(uint exStyle, string name, string text, uint style, int x, int y, int width, int height,
      nint parent, nint id, nint instance, nint parameter);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] private static extern nint BeginDeferWindowPos(int count);
    [DllImport("user32.dll")] private static extern nint DeferWindowPos(nint batch, nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool EndDeferWindowPos(nint batch);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern bool GetTextExtentPoint32(nint dc, string text, int length, out TextSize size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(nint window, SubclassCallback callback, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(nint window, SubclassCallback callback, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(nint window, uint message, nint wParam, nint lParam);
  }
}

[Guid("7ab32b45-379b-45ee-a920-be74994f90a5")]
public sealed class vSweep2Migrate : vToolsCommand
{
  public override string EnglishName => "vSweep2Migrate";

  protected override Result RunCommand(RhinoDoc doc, RunMode mode)
  {
    if (!Sweep2Native.TryGet(EnglishName, out var sdk))
    {
      RhinoApp.WriteLine($"{EnglishName}: {Sweep2Native.UnavailableMessage}");
      return Result.Failure;
    }

    using var pick = new GetObject();
    pick.SetCommandPrompt("Select sweeps flipped by the old vSweep2Sdk plug-in");
    pick.GeometryFilter = ObjectType.Surface | ObjectType.Brep;
    pick.SubObjectSelect = false;
    pick.SetCustomGeometryFilter((obj, _, _) =>
      sdk.GetHistoryKind(doc, obj.Id) == Sweep2Native.HistoryKind.Legacy);
    if (pick.GetMultiple(1, 0) != GetResult.Object)
      return pick.CommandResult();

    var ids = pick.Objects().Select(obj => obj.ObjectId).Distinct().ToArray();
    uint undo = doc.UndoRecordingEnabled && !doc.UndoRecordingIsActive ? doc.BeginUndoRecord("Migrate Sweep2 History") : 0;
    var migrated = 0;
    try
    {
      foreach (var id in ids)
        if (sdk.Apply(doc, id, Sweep2Native.Action.Migrate, EnglishName))
          migrated++;
    }
    finally
    {
      if (undo != 0) doc.EndUndoRecord(undo);
      doc.Views.Redraw();
    }
    RhinoApp.WriteLine($"{EnglishName}: Migrated {CountText.Format(migrated, "sweep")} to vTools without changing direction.");
    return migrated > 0 ? Result.Success : Result.Failure;
  }
}

internal sealed class Sweep2Native
{
  // The native binary carries the host SDK ABI, not the managed runtime version.
  private const int Rhino8HostMajor = 8;
  private const int Rhino9HostMajor = 9;
  private const string LibraryName = "vTools.Sweep2.Native.dll";
  private const string CacheFolder = "Sweep2Native";
  private static readonly Lazy<Sweep2Native?> Loaded = new(Load);

  internal enum HistoryKind { Other, Native, Integrated, Legacy }
  internal enum Action { FlipNew, Migrate, Toggle }
  private enum ApplyResult
  {
    Success, InvalidSource, UnsupportedHistory, DownstreamHistory, NativeReplayFailed, CouldNotPrepare,
    ReplaceFailed, OrientationRestored, HistoryRestored, ReplayRestored, RestoreFailed
  }

  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  private delegate int HostMajorFunction();
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  private delegate ApplyResult ApplyFunction(uint doc, in Guid id, Action action);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  private delegate HistoryKind ClassifyFunction(uint doc, in Guid id);
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  private delegate int ReplayFunction(uint doc, in Guid id, in Guid record, nint brep);

  private readonly ApplyFunction _apply;
  private readonly ClassifyFunction _classify;
  private readonly ReplayFunction _replay;

  private Sweep2Native(nint library)
  {
    int host = Bind<HostMajorFunction>("VToolsSweep2_HostMajor")();
    if (host != RhinoApp.ExeVersion)
      throw new InvalidOperationException($"Sweep2 component was built for Rhino {host}, not Rhino {RhinoApp.ExeVersion}.");
    _apply = Bind<ApplyFunction>("VToolsSweep2_Apply");
    _classify = Bind<ClassifyFunction>("VToolsSweep2_HistoryKind");
    _replay = Bind<ReplayFunction>("VToolsSweep2_Replay");

    T Bind<T>(string name) where T : Delegate =>
      Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));
  }

  internal static bool IsSupportedHost => RhinoApp.ExeVersion is Rhino8HostMajor or Rhino9HostMajor;
  internal static string UnavailableMessage => IsSupportedHost
    ? "The embedded Sweep2 component could not be loaded. See vTools.log."
    : "In-place Sweep2 History support requires Rhino 8 or Rhino 9.";

  internal static bool TryGet(string command, [NotNullWhen(true)] out Sweep2Native? sdk)
  {
    sdk = IsSupportedHost ? Loaded.Value : null;
    if (sdk == null)
      Log.Write(command, UnavailableMessage);
    return sdk != null;
  }

  internal HistoryKind GetHistoryKind(RhinoDoc doc, Guid id) => _classify(doc.RuntimeSerialNumber, in id);

  internal bool Apply(RhinoDoc doc, Guid id, Action action, string command)
  {
    var result = _apply(doc.RuntimeSerialNumber, in id, action);
    Log.Write(command, $"Sweep2 History {action} for {id:D}: {result}.");
    if (result == ApplyResult.Success)
      return true;

    var message = result switch
    {
      ApplyResult.InvalidSource => "An open, local Sweep2 surface with History is required. No changes made.",
      ApplyResult.UnsupportedHistory => "This operation requires one Sweep2 result with all of its original History inputs. No changes made.",
      ApplyResult.DownstreamHistory => "The sweep has downstream History objects. No changes made.",
      ApplyResult.NativeReplayFailed => "Rhino could not replay the original Sweep2 inputs. No changes made.",
      ApplyResult.CouldNotPrepare => "Could not prepare the Sweep2 History edit. No changes made.",
      ApplyResult.ReplaceFailed => "Rhino could not replace the sweep. No changes made.",
      ApplyResult.OrientationRestored => "Rhino did not keep the expected orientation. The previous surface and History were restored.",
      ApplyResult.HistoryRestored => "Rhino did not attach the new History. The previous surface and History were restored.",
      ApplyResult.ReplayRestored => "Rhino could not replay the new History. The previous surface and History were restored.",
      _ => "Could not verify restoration of the previous sweep. Undo before continuing."
    };
    RhinoApp.WriteLine($"{command}: {message}");
    return false;
  }

  internal bool Replay(ReplayHistoryData data, ReplayHistoryResult result)
  {
    try
    {
      if (result.ExistingObject is not { } source)
        return false;
      var id = source.Id;
      var record = data.RecordId;
      using var reversed = new Brep();
      var target = Rhino.Runtime.Interop.NativeGeometryNonConstPointer(reversed);
      if (target != 0 && _replay(data.Document.RuntimeSerialNumber, in id, in record, target) != 0)
        return result.UpdateToBrep(reversed, source.Attributes);
      Log.Write("vSweep2", $"Native Sweep2 replay failed for {id:D}, History record {record:D}.");
      return false;
    }
    catch (Exception ex)
    {
      Log.Write("vSweep2", $"Sweep2 History replay failed: {ex}");
      return false;
    }
  }

  private static Sweep2Native? Load()
  {
    nint library = 0;
    try
    {
      using var resource = typeof(Sweep2Native).Assembly.GetManifestResourceStream(LibraryName)
        ?? throw new InvalidOperationException("The embedded Sweep2 resource is missing.");
      using var contents = new MemoryStream();
      resource.CopyTo(contents);
      var bytes = contents.ToArray();
      var hash = SHA256.HashData(bytes);
      var local = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
      if (string.IsNullOrWhiteSpace(local))
        throw new InvalidOperationException("The local application data folder is unavailable.");
      var directory = Path.Combine(local, "vTools", CacheFolder, Convert.ToHexString(hash));
      var path = Path.Combine(directory, LibraryName);
      if (!Matches())
      {
        Directory.CreateDirectory(directory);
        var pending = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        try
        {
          File.WriteAllBytes(pending, bytes);
          try { File.Move(pending, path, overwrite: true); }
          catch (IOException) when (Matches()) { } // A second Rhino process may already have loaded this build.
        }
        finally { File.Delete(pending); }
      }

      library = NativeLibrary.Load(path);
      return new Sweep2Native(library);

      bool Matches()
      {
        if (!File.Exists(path))
          return false;
        using var installed = File.OpenRead(path);
        return installed.Length == bytes.LongLength && SHA256.HashData(installed).AsSpan().SequenceEqual(hash);
      }
    }
    catch (Exception ex)
    {
      if (library != 0)
        NativeLibrary.Free(library);
      Log.Write("vSweep2", $"Could not load the embedded Sweep2 component: {ex}");
      return null;
    }
  }
}
