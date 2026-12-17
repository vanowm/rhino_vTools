using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input;
using Rhino.Input.Custom;
using Rhino.UI;
using RhinoPoint2d = Rhino.Geometry.Point2d;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace vTools.Commands;

/// <summary>
/// Native trim/extend workflow with optional auto-cutter mode.
/// </summary>
public sealed class vTrim : vToolsCommand
{
  // Defaults and customizable constants
  [global::vTools.CommandDefault("vTrim", "vTools.Commands.vTrim.DefaultExtendAsLine", "true extends with a tangent line; false extends the native curve form.", OptionKeys = "extendAsLine")] private const bool DefaultExtendAsLine = true; // true extends with a tangent line; false extends the native curve form.

  private static readonly bool ConfiguredDefaultExtendAsLine = global::vTools.CommandDefaults.Get("vTrim", "vTools.Commands.vTrim.DefaultExtendAsLine", DefaultExtendAsLine); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vTrim", "vTools.Commands.vTrim.DefaultJoinAfterTrim", "true joins touching trim results; false keeps them separate.", OptionKeys = "joinAfterTrim")] private const bool DefaultJoinAfterTrim = true; // true joins touching trim results; false keeps them separate.

  private static readonly bool ConfiguredDefaultJoinAfterTrim = global::vTools.CommandDefaults.Get("vTrim", "vTools.Commands.vTrim.DefaultJoinAfterTrim", DefaultJoinAfterTrim); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vTrim", "vTools.Commands.vTrim.MinimumHoverPickRadiusPixels", "Minimum screen-space radius, in pixels, for retaining the curve under the cursor.")] private const double MinimumHoverPickRadiusPixels = 6.0; // Minimum screen-space radius, in pixels, for retaining the curve under the cursor.

  private static readonly double ConfiguredMinimumHoverPickRadiusPixels = global::vTools.CommandDefaults.Get("vTrim", "vTools.Commands.vTrim.MinimumHoverPickRadiusPixels", MinimumHoverPickRadiusPixels); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vTrim", "vTools.Commands.vTrim.HoverPickRadiusPaddingPixels", "Extra pixels added to Rhino's configured mouse pickbox radius.")] private const double HoverPickRadiusPaddingPixels = 2.0; // Extra pixels added to Rhino's configured mouse pickbox radius.

  private static readonly double ConfiguredHoverPickRadiusPaddingPixels = global::vTools.CommandDefaults.Get("vTrim", "vTools.Commands.vTrim.HoverPickRadiusPaddingPixels", HoverPickRadiusPaddingPixels); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vTrim", "vTools.Commands.vTrim.HoverCandidateSwitchAdvantageSquaredPixels", "Squared-pixel advantage a new overlapping curve needs before replacing the retained hover.")] private const double HoverCandidateSwitchAdvantageSquaredPixels = 4.0; // Squared-pixel advantage a new overlapping curve needs before replacing the retained hover.

  private static readonly double ConfiguredHoverCandidateSwitchAdvantageSquaredPixels = global::vTools.CommandDefaults.Get("vTrim", "vTools.Commands.vTrim.HoverCandidateSwitchAdvantageSquaredPixels", HoverCandidateSwitchAdvantageSquaredPixels); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vTrim", "vTools.Commands.vTrim.HoverCurveSampleCount", "Initial screen-space samples used to locate the cursor along a non-linear curve; 2 or greater.")] private const int HoverCurveSampleCount = 64; // Initial screen-space samples used to locate the cursor along a non-linear curve; 2 or greater.

  private static readonly int ConfiguredHoverCurveSampleCount = global::vTools.CommandDefaults.Get("vTrim", "vTools.Commands.vTrim.HoverCurveSampleCount", HoverCurveSampleCount); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vTrim", "vTools.Commands.vTrim.HoverCurveRefinementIterations", "Ternary refinements applied around the best sampled curve parameter; zero or greater.")] private const int HoverCurveRefinementIterations = 10; // Ternary refinements applied around the best sampled curve parameter; zero or greater.

  private static readonly int ConfiguredHoverCurveRefinementIterations = global::vTools.CommandDefaults.Get("vTrim", "vTools.Commands.vTrim.HoverCurveRefinementIterations", HoverCurveRefinementIterations); // Resolved once from advanced defaults; restart Rhino after changes.
  private const double HoverCurveFallbackSpanDivisor = 192.0; // Domain divisor used when neighbouring screen-pick samples collapse; greater than zero.
  [global::vTools.CommandDefault("vTrim", "vTools.Commands.vTrim.MinApproximateCrossingAngleDegrees", "Minimum tangent angle, in degrees, for accepting a world or projected near-contact outside the strict tolerance.")] private const double MinApproximateCrossingAngleDegrees = 5.0; // Minimum tangent angle, in degrees, for accepting a world or projected near-contact outside the strict tolerance.

  private static readonly double ConfiguredMinApproximateCrossingAngleDegrees = global::vTools.CommandDefaults.Get("vTrim", "vTools.Commands.vTrim.MinApproximateCrossingAngleDegrees", MinApproximateCrossingAngleDegrees); // Resolved once from advanced defaults; restart Rhino after changes.
  private const int FailedAutoTrimDiagnosticCount = 3; // Number of nearest 3-D curve gaps recorded when a clicked AutoClosest trim has no preview.
  private const double CutterBoundsRelativePadding = 1e-12; // Relative model-coordinate padding against rounding during bounds tests; never changes contact tolerance.
  [global::vTools.CommandDefault("vTrim", "vTools.Commands.vTrim.BoxDragThresholdPixels", "Minimum screen-pixel drag before selecting trim sections instead of accepting a hover click.")] private const int BoxDragThresholdPixels = 4; // Minimum screen-pixel drag before selecting trim sections instead of accepting a hover click.

  private static readonly int ConfiguredBoxDragThresholdPixels = global::vTools.CommandDefaults.Get("vTrim", "vTools.Commands.vTrim.BoxDragThresholdPixels", BoxDragThresholdPixels); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vTrim", "vTools.Commands.vTrim.BoxLineThicknessPixels", "Screen-pixel selection rectangle stroke; positive.")] private const int BoxLineThicknessPixels = 1; // Screen-pixel selection rectangle stroke; positive.

  private static readonly int ConfiguredBoxLineThicknessPixels = global::vTools.CommandDefaults.Get("vTrim", "vTools.Commands.vTrim.BoxLineThicknessPixels", BoxLineThicknessPixels); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vTrim", "vTools.Commands.vTrim.BoxMinimumSidePixels", "Minimum rectangle side in screen pixels; prevents singular pick transforms for straight horizontal/vertical drags.")] private const int BoxMinimumSidePixels = 1; // Minimum rectangle side in screen pixels; prevents singular pick transforms for straight horizontal/vertical drags.

  private static readonly int ConfiguredBoxMinimumSidePixels = global::vTools.CommandDefaults.Get("vTrim", "vTools.Commands.vTrim.BoxMinimumSidePixels", BoxMinimumSidePixels); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vTrim", "vTools.Commands.vTrim.BoxPreviewIntervalMilliseconds", "Minimum milliseconds between box-plan previews; release always evaluates the final rectangle.")] private const int BoxPreviewIntervalMilliseconds = 80; // Minimum milliseconds between box-plan previews; release always evaluates the final rectangle.

  private static readonly int ConfiguredBoxPreviewIntervalMilliseconds = global::vTools.CommandDefaults.Get("vTrim", "vTools.Commands.vTrim.BoxPreviewIntervalMilliseconds", BoxPreviewIntervalMilliseconds); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vTrim", "vTools.Commands.vTrim.BoxBoundsPaddingPixels", "Screen-pixel padding for conservative target/cutter bounding-box rejection during box preview.")] private const float BoxBoundsPaddingPixels = 2.0f; // Screen-pixel padding for conservative target/cutter bounding-box rejection during box preview.

  private static readonly float ConfiguredBoxBoundsPaddingPixels = global::vTools.CommandDefaults.Get("vTrim", "vTools.Commands.vTrim.BoxBoundsPaddingPixels", BoxBoundsPaddingPixels); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vTrim", "vTools.Commands.vTrim.BoxColor", "RGB box-preview color; removed sections retain the shared removal-preview style.", "#FF1E90FF")] private static readonly Color BoxColor = global::vTools.CommandDefaults.GetColor("vTrim", "vTools.Commands.vTrim.BoxColor", Color.DodgerBlue); // RGB box-preview color; removed sections retain the shared removal-preview style.
  [global::vTools.CommandDefault("vTrim", "vTools.Commands.vTrim.OverlapParameterToleranceFraction", "Curve-domain fraction used to merge coincident overlap endpoints; positive and less than one.")] private const double OverlapParameterToleranceFraction = 1e-10; // Curve-domain fraction used to merge coincident overlap endpoints; positive and less than one.

  private static readonly double ConfiguredOverlapParameterToleranceFraction = global::vTools.CommandDefaults.Get("vTrim", "vTools.Commands.vTrim.OverlapParameterToleranceFraction", OverlapParameterToleranceFraction); // Resolved once from advanced defaults; restart Rhino after changes.
  private const int ControlVirtualKey = 0x11; // Windows VK_CONTROL code; reads the physical modifier state independently of Rhino's input-message queue.
  private const int TabVirtualKey = 0x09; // Windows VK_TAB code; cycles hover candidates only in the active quick-trim picker.
  private const int AltVirtualKey = 0x12; // Windows VK_MENU code; Alt+Tab remains an operating-system shortcut.
  private const int TabHookGetMessage = 3; // Windows WH_GETMESSAGE hook type; scoped to Rhino's UI thread, not a global keyboard hook.
  private const int TabMessageRemoved = 1; // Windows PM_REMOVE flag; inspect messages only when removed from the queue.
  private const uint TabKeyDownMessage = 0x0100; // Windows WM_KEYDOWN message; consumes handled Tab presses before Rhino receives them.
  private const uint TabKeyUpMessage = 0x0101; // Windows WM_KEYUP message; releases the handled Tab state.
  private const uint TabCharacterMessage = 0x0102; // Windows WM_CHAR message; prevents a handled Tab from reaching command-line text.
  private const uint TabRootAncestor = 2; // Windows GA_ROOT flag; excludes dialogs and unrelated application windows.
  private const long TabPreviousKeyState = 1L << 30; // Windows key-message bit 30; held-key autorepeat must not queue extra cycles.
  [CommandHighlightDefault("vTrim","vTools.Commands.vTrim.TargetHighlightStyle","Trim or extend target","#FF808080","#00FFFFFF","#00FFFFFF",0,StrokeEmphasis=2,OutlineEmphasis=0,UseObjectCurveColor=true)]
  private static readonly PreviewDisplay.ObjectHighlightStyle TargetHighlightStyle = CommandDefaults.Highlight("vTrim","vTools.Commands.vTrim.TargetHighlightStyle",new(
    Color.Gray, Color.Transparent, Color.Transparent, 1.0)
    { StrokeEmphasis = 2, OutlineEmphasis = 0, UseObjectCurveColor = true }); // Source-colored wires, two pixels bolder, no outline/fill; red/green trim/extend previews remain on top.

  private const string OptionsSectionName = "vTrim";
  private const string ExtendAsLineKey = "extendAsLine";
  private const string JoinAfterTrimKey = "joinAfterTrim";

  private static bool _extendAsLine = ConfiguredDefaultExtendAsLine;
  private static bool _joinAfterTrim = ConfiguredDefaultJoinAfterTrim;
  private static bool _restartingAfterTrimDelegate;
  private static EventHandler? _nativeTrimLaunchIdleHandler;
  private static Guid[]? _pendingNativeTrimCutters;
  private static uint _pendingNativeTrimDocSerial;

  public override string EnglishName => "vTrim";

  protected override Result RunCommand(RhinoDoc doc, RunMode mode)
  {
    // Silent no-op re-run after delegating to _-Trim — registers vTrim as the
    // repeatable last command without showing any prompt.
    if (_restartingAfterTrimDelegate)
    {
      _restartingAfterTrimDelegate = false;
      return Result.Success;
    }

    CancelPendingNativeTrimLaunch();
    LoadPersistedOptions();

    var history = new SessionHistory();
    var hoverPreference = new TrimHoverPreference();

    var cutters = PickCutters(doc);
    if (cutters.State == PickerState.Cancel)
      return Result.Cancel;

    // Explicit cutters selected: delegate to built-in _-Trim with those cutters
    // pre-selected so the user gets native trim behaviour.
    if (!cutters.AutoMode && cutters.CutterIds.Count > 0)
    {
      SavePersistedOptions();
      return QueueBuiltInTrimWithCutters(doc, cutters.CutterIds);
    }

    // Auto-mode: deselect any remnants and run the custom hover-trim loop.
    doc.Objects.UnselectAll();
    doc.Views.Redraw();

    while (true)
    {
      var pick = PickTarget(doc, cutters.AutoMode, cutters.CutterIds, _extendAsLine, _joinAfterTrim, allowDone: true, hoverPreference: hoverPreference);
      if (pick.State == PickerState.Cancel)
      {
        SavePersistedOptions();
        return Result.Cancel;
      }

      if (pick.State == PickerState.Done)
      {
        SavePersistedOptions();
        return Result.Success;
      }

      if (pick.State == PickerState.Undo)
      {
        if (!TryUndo(doc, history))
          RhinoApp.WriteLine("vTrim: nothing to undo.");

        doc.Views.Redraw();
        continue;
      }

      if (pick.State == PickerState.Redo)
      {
        if (!TryRedo(doc, history))
          RhinoApp.WriteLine("vTrim: nothing to redo.");

        doc.Views.Redraw();
        continue;
      }

      _extendAsLine = pick.ExtendAsLine;
      _joinAfterTrim = pick.JoinAfterTrim;
      SavePersistedOptions();

      if(pick.BoxSelection is {} box)
      {
        using(box)
        {
          if (!HistoryBreakWarning.ConfirmEdits(doc, EnglishName, box.Actions.Select(action => action.ObjectId)))
            continue;
          if(ApplyBoxTrimSelection(doc,box,out var boxRecord)&&boxRecord!=null)history.Push(boxRecord);
          else RhinoApp.WriteLine("vTrim: multi-curve edit could not be applied; previous curves restored.");
        }
        doc.Objects.UnselectAll();doc.Views.Redraw();continue;
      }

      if (pick.TargetObject == null || pick.TargetCurve == null || !pick.PickPoint.IsValid)
        continue;

      if ((pick.ExtendMode ? pick.PreviewExtendPlan != null : pick.PreviewTrimPlan != null) &&
          !HistoryBreakWarning.ConfirmEdits(doc, EnglishName, pick.TargetObject.Id))
        continue;

      Log.Write(
        "vTrim",
        "click mode={0} preview={1} target={2} point=({3:G17},{4:G17},{5:G17}) cutters={6} target_length={7:G17} pick_position={8:G17} removed_length={9:G17} output_lengths={10} preview_failure={11} view={12} view_projection={13}",
        pick.ExtendMode ? "extend" : "trim",
        pick.HadValidPreview,
        pick.TargetObject.Id,
        pick.PickPoint.X,
        pick.PickPoint.Y,
        pick.PickPoint.Z,
        cutters.AutoMode ? "auto" : cutters.CutterIds.Count.ToString(),
        TargetCurveLength(pick),
        PickPosition(pick),
        PreviewCurveLength(pick),
        PreviewOutputLengths(pick),
        string.IsNullOrWhiteSpace(pick.PreviewFailure) ? "none" : pick.PreviewFailure,
        doc.Views.ActiveView?.ActiveViewport.Name ?? "none",
        AllowViewProjection(doc, cutters.AutoMode));
      if (cutters.AutoMode && !pick.ExtendMode && pick.PreviewTrimPlan == null)
        LogFailedAutoTrimContacts(doc, pick.TargetObject, pick.TargetCurve);

      var changed = false;
      ActionRecord? record = null;
      if (pick.ExtendMode)
      {
        changed = ExtendCurveObject(
          doc,
          pick.TargetObject,
          pick.PreviewExtendPlan,
          out record);
      }
      else
      {
        changed = TrimCurveObject(
          doc,
          pick.TargetObject,
          pick.PreviewTrimPlan,
          out record);
      }

      if (changed)
      {
        if (record != null)
          history.Push(record);

        doc.Objects.UnselectAll();
        doc.Views.Redraw();
      }
      else
      {
        doc.Objects.UnselectAll();
        doc.Views.Redraw();
        RhinoApp.WriteLine("vTrim: click did not produce a valid trim/extend result.");
      }
    }
  }

  private static Result QueueBuiltInTrimWithCutters(RhinoDoc doc, IReadOnlyList<Guid> cutterIds)
  {
    var validIds = cutterIds.Where(id => id != Guid.Empty).Distinct().ToArray();
    if (validIds.Length == 0)
    {
      RhinoApp.WriteLine("vTrim: no valid cutting curves selected.");
      return Result.Cancel;
    }

    _pendingNativeTrimCutters = validIds;
    _pendingNativeTrimDocSerial = doc.RuntimeSerialNumber;

    if (_nativeTrimLaunchIdleHandler != null)
      RhinoApp.Idle -= _nativeTrimLaunchIdleHandler;

    _nativeTrimLaunchIdleHandler = OnLaunchNativeTrimOnIdle;
    RhinoApp.Idle += _nativeTrimLaunchIdleHandler;

    return Result.Success;
  }

  private static void CancelPendingNativeTrimLaunch()
  {
    if (_nativeTrimLaunchIdleHandler != null)
    {
      RhinoApp.Idle -= _nativeTrimLaunchIdleHandler;
      _nativeTrimLaunchIdleHandler = null;
    }

    _pendingNativeTrimCutters = null;
    _pendingNativeTrimDocSerial = 0u;
  }

  private static void OnLaunchNativeTrimOnIdle(object? sender, EventArgs e)
  {
    var doc = RhinoDoc.ActiveDoc;
    if (DeferredNativeCommand.IsDispatching || RhinoApp.InCommand != 0 ||
        doc != null && (doc.InCommand(false) != 0 || RhinoGet.InGet(doc)))
      return;

    if (_nativeTrimLaunchIdleHandler != null)
    {
      RhinoApp.Idle -= _nativeTrimLaunchIdleHandler;
      _nativeTrimLaunchIdleHandler = null;
    }

    var cutterIds = _pendingNativeTrimCutters;
    var docSerial = _pendingNativeTrimDocSerial;
    _pendingNativeTrimCutters = null;
    _pendingNativeTrimDocSerial = 0u;

    if (cutterIds == null || cutterIds.Length == 0)
      return;

    if (doc == null || doc.RuntimeSerialNumber != docSerial)
      return;

    doc.Objects.UnselectAll();

    var selectedCutters = new List<Guid>();
    foreach (var id in cutterIds)
    {
      if (id == Guid.Empty)
        continue;
      var obj = doc.Objects.FindId(id);
      if (obj?.Geometry is not Curve)
        continue;
      if (doc.Objects.Select(id))
        selectedCutters.Add(id);
    }

    doc.Views.Redraw();

    if (selectedCutters.Count == 0)
    {
      RhinoApp.WriteLine("vTrim: no valid cutting curves for native Trim.");
      return;
    }

    // _-Trim (scripted) auto-accepts pre-selected cutting curves without
    // requiring an extra Enter confirmation, then waits for target picks.
    DeferredNativeCommand.Run(doc, "_-Trim", _ =>
    {
      if (RhinoDoc.ActiveDoc?.RuntimeSerialNumber != docSerial)
        return;

      doc.Objects.UnselectAll();
      doc.Views.Redraw();

      // Register vTrim as the repeat command only after native trimming finishes.
      _restartingAfterTrimDelegate = true;
      DeferredNativeCommand.Run(doc, "_vTrim", _ => _restartingAfterTrimDelegate = false);
    });
  }

  private static void LoadPersistedOptions()
  {
    var loaded = ToolsOptionStore.Read(
      OptionsSectionName,
      section =>
      {
        var extendAsLine = _extendAsLine;
        var joinAfterTrim = _joinAfterTrim;

        if (ToolsOptionStore.TryGetBool(section, ExtendAsLineKey, out var persistedExtendAsLine))
          extendAsLine = persistedExtendAsLine;

        if (ToolsOptionStore.TryGetBool(section, JoinAfterTrimKey, out var persistedJoinAfterTrim))
          joinAfterTrim = persistedJoinAfterTrim;

        return (extendAsLine, joinAfterTrim);
      });

    _extendAsLine = loaded.extendAsLine;
    _joinAfterTrim = loaded.joinAfterTrim;
  }

  private static void SavePersistedOptions()
  {
    _ = ToolsOptionStore.Update(
      OptionsSectionName,
      section =>
      {
        section[ExtendAsLineKey] = _extendAsLine;
        section[JoinAfterTrimKey] = _joinAfterTrim;
      });
  }

  private enum PickerState
  {
    Ok,
    Done,
    Undo,
    Redo,
    Cancel
  }

  private sealed record CutterPick(PickerState State, bool AutoMode, List<Guid> CutterIds);

  private sealed class TargetPick
  {
    public PickerState State { get; set; }
    public RhinoObject? TargetObject { get; set; }
    public Curve? TargetCurve { get; set; }
    public Point3d PickPoint { get; set; } = Point3d.Unset;
    public bool ExtendMode { get; set; }
    public bool ExtendAsLine { get; set; }
    public bool JoinAfterTrim { get; set; }
    public bool HadValidPreview { get; set; }
    public TrimPlan? PreviewTrimPlan { get; set; }
    public ExtendPlan? PreviewExtendPlan { get; set; }
    public string PreviewFailure { get; set; } = string.Empty;
    public BoxTrimSelection? BoxSelection { get; set; }
  }

  private static double PreviewCurveLength(TargetPick pick)
  {
    var curve = pick.ExtendMode
      ? pick.PreviewExtendPlan?.AddedPiece
      : pick.PreviewTrimPlan?.RemovedPiece;
    if (curve == null)
      return 0.0;

    try
    {
      return curve.GetLength();
    }
    catch
    {
      return 0.0;
    }
  }

  private static double TargetCurveLength(TargetPick pick)
  {
    try
    {
      return pick.TargetCurve?.GetLength() ?? 0.0;
    }
    catch
    {
      return 0.0;
    }
  }

  private static double PickPosition(TargetPick pick)
  {
    try
    {
      if (pick.TargetCurve == null ||
          !pick.TargetCurve.ClosestPoint(pick.PickPoint, out var parameter))
        return double.NaN;

      return pick.TargetCurve.Domain.NormalizedParameterAt(parameter);
    }
    catch
    {
      return double.NaN;
    }
  }

  private static string PreviewOutputLengths(TargetPick pick)
  {
    if (pick.ExtendMode)
    {
      var extendedCurve = pick.PreviewExtendPlan?.ExtendedCurve;
      if (extendedCurve == null)
        return "none";

      var length = TryGetCurveLength(extendedCurve);
      return length.HasValue ? length.Value.ToString("G17") : "none";
    }

    if (pick.PreviewTrimPlan == null)
      return "none";

    return string.Join(
      ",",
      pick.PreviewTrimPlan.Output.Select(curve =>
        (TryGetCurveLength(curve) ?? 0.0).ToString("G17")));
  }

  private sealed class CurveSnapshot
  {
    public CurveSnapshot(Guid objectId, Curve curve, ObjectAttributes attributes)
    {
      ObjectId = objectId;
      Curve = curve;
      Attributes = attributes;
    }

    public Guid ObjectId { get; }
    public Curve Curve { get; }
    public ObjectAttributes Attributes { get; }
  }

  private sealed class ActionRecord
  {
    public required CurveSnapshot BeforeTarget { get; init; }
    public required CurveSnapshot? AfterTarget { get; init; }
    public uint DeletedTargetSerial { get; set; }
    public List<CurveSnapshot> AddedCurves { get; } = new();
    public List<Guid> ActiveAddedIds { get; } = new();
    public List<ActionRecord> BatchRecords { get; } = new();
  }

  private sealed class TrimPlan
  {
    public required Curve RemovedPiece { get; init; }
    public required List<Curve> Output { get; init; }
  }
  private sealed record BoxTrimAction(Guid ObjectId,TrimPlan Plan,Curve[] Removed);
  private sealed class BoxTrimSelection(List<BoxTrimAction> actions) : IDisposable
  {
    public List<BoxTrimAction> Actions {get;}=actions;
    public bool ExtendMode {get;init;}
    public void Dispose()
    {
      var curves=new HashSet<Curve>(ReferenceEqualityComparer.Instance);
      foreach(var action in Actions){curves.UnionWith(action.Removed);curves.UnionWith(action.Plan.Output);}
      foreach(var curve in curves)curve.Dispose();Actions.Clear();
    }
  }

  private static BoxTrimSelection CopyTrimSelection(BoxTrimSelection selection) => new(
    selection.Actions.Select(action =>
    {
      var removed = action.Removed.Select(curve => curve.DuplicateCurve()).ToArray();
      return new BoxTrimAction(action.ObjectId, new TrimPlan
        { RemovedPiece = removed[0], Output = action.Plan.Output.Select(curve => curve.DuplicateCurve()).ToList() }, removed);
    }).ToList()) { ExtendMode = selection.ExtendMode };

  private static BoxTrimSelection? BuildOverlapSelection(
    RhinoDoc doc, RhinoObject target, Curve targetCurve, Point3d pickPoint, TrimPlan? plan, bool join)
  {
    var actions = new List<BoxTrimAction>();
    try
    {
      var candidates = EnumerateDocCurves(doc).Where(item => item.Obj.Id != target.Id && !item.Obj.IsReference &&
        !item.Obj.IsLocked && item.Obj.IsSelectable(true, false, false, false)).ToArray();
      if (plan != null)
      {
        var removed = plan.RemovedPiece.DuplicateCurve();
        actions.Add(new(target.Id, new TrimPlan
          { RemovedPiece = removed, Output = plan.Output.Select(curve => curve.DuplicateCurve()).ToList() }, new[] { removed }));
      }
      else
      {
        // Coincident curves can supply their own trim limits when no separate
        // cutter exists, including a duplicate covered over its full length.
        foreach (var (_, curve) in candidates)
        {
          if (!curve.ClosestPoint(pickPoint, out double parameter) || curve.PointAt(parameter).DistanceTo(pickPoint) > doc.ModelAbsoluteTolerance) continue;
          if (BuildOverlapTrimAction(target.Id, targetCurve, new[] { curve }, pickPoint, doc.ModelAbsoluteTolerance, join) is not {} primary) continue;
          actions.Add(primary);
          break;
        }
        if (actions.Count == 0) return null;
      }
      var primaryRemoved = actions[0].Removed;
      var bounds = primaryRemoved[0].GetBoundingBox(false);
      foreach (var piece in primaryRemoved.Skip(1)) bounds.Union(piece.GetBoundingBox(false));
      bounds.Inflate(doc.ModelAbsoluteTolerance);
      foreach (var (obj, curve) in candidates)
      {
        if (!BoundingBox.Intersection(bounds, curve.GetBoundingBox(false)).IsValid) continue;
        if (BuildOverlapTrimAction(obj.Id, curve, primaryRemoved, pickPoint, doc.ModelAbsoluteTolerance, join) is {} action)
          actions.Add(action);
      }
      return new(actions);
    }
    catch (Exception ex)
    {
      new BoxTrimSelection(actions).Dispose();
      Log.Write("vTrim", "overlap preview failed target={0}: {1}", target.Id, ex.Message);
      return null;
    }
  }

  private static List<Interval> MergeTrimOverlapIntervals(Interval domain, IEnumerable<Interval> intervals)
  {
    double epsilon = Math.Abs(domain.Length) * ConfiguredOverlapParameterToleranceFraction;
    var merged = new List<Interval>();
    foreach (var interval in intervals.Select(value => new Interval(
        Math.Max(domain.T0, Math.Min(value.T0, value.T1)), Math.Min(domain.T1, Math.Max(value.T0, value.T1))))
      .Where(value => value.Length > epsilon).OrderBy(value => value.T0))
    {
      if (merged.Count == 0 || interval.T0 > merged[^1].T1 + epsilon) merged.Add(interval);
      else merged[^1] = new Interval(merged[^1].T0, Math.Max(merged[^1].T1, interval.T1));
    }
    return merged;
  }

  private static BoxTrimAction? BuildOverlapTrimAction(
    Guid objectId, Curve curve, IReadOnlyList<Curve> removedPieces, Point3d pickPoint, double tolerance, bool join)
  {
    if (!curve.ClosestPoint(pickPoint, out double pickedParameter) || curve.PointAt(pickedParameter).DistanceTo(pickPoint) > tolerance)
      return null;
    var overlaps = new List<Interval>();
    foreach (var removedPiece in removedPieces)
    {
      using var intersections = Rhino.Geometry.Intersect.Intersection.CurveCurve(curve, removedPiece, tolerance, tolerance);
      if (intersections != null) overlaps.AddRange(intersections.Where(item => item.IsOverlap).Select(item => item.OverlapA));
    }
    var intervals = NormalizeTrimOverlapIntervals(curve, overlaps, tolerance);
    double epsilon = Math.Abs(curve.Domain.Length) * ConfiguredOverlapParameterToleranceFraction;
    if (!intervals.Any(interval => pickedParameter >= interval.T0 - epsilon && pickedParameter <= interval.T1 + epsilon))
      return null;
    var removed = new List<Curve>();
    var kept = new List<Curve>();
    try
    {
      Curve Piece(double start, double end)
      {
        var piece = start <= curve.Domain.T0 + epsilon && end >= curve.Domain.T1 - epsilon
          ? curve.DuplicateCurve() : curve.Trim(start, end);
        if (piece == null || !piece.IsValid)
        {
          piece?.Dispose();
          throw new InvalidOperationException($"Cannot split a coincident trim section: {curve.GetType().Name} domain={curve.Domain.T0:G17},{curve.Domain.T1:G17} interval={start:G17},{end:G17}.");
        }
        return piece;
      }
      double start = curve.Domain.T0;
      foreach (var interval in intervals)
      {
        if (interval.T0 > start + epsilon) kept.Add(Piece(start, interval.T0));
        var piece = Piece(interval.T0, interval.T1);
        if (piece.GetLength() <= RhinoMath.ZeroTolerance)
        { piece.Dispose(); throw new InvalidOperationException("Degenerate coincident trim section."); }
        removed.Add(piece);
        start = interval.T1;
      }
      if (removed.Count == 0) { foreach (var piece in kept) piece.Dispose(); return null; }
      if (start < curve.Domain.T1 - epsilon) kept.Add(Piece(start, curve.Domain.T1));
      if (join && kept.Count > 1)
      {
        var joined = Curve.JoinCurves(kept, tolerance);
        if (joined is { Length: > 0 })
        {
          foreach (var piece in kept) piece.Dispose();
          kept = joined.ToList();
        }
      }
      return new(objectId, new TrimPlan { RemovedPiece = removed[0], Output = kept }, removed.ToArray());
    }
    catch
    {
      foreach (var piece in removed.Concat(kept)) piece.Dispose();
      throw;
    }
  }

  private static List<Interval> NormalizeTrimOverlapIntervals(Curve curve, IEnumerable<Interval> overlaps, double tolerance)
  {
    var normalized = new List<Interval>();
    var domain = curve.Domain;
    foreach (var overlap in MergeTrimOverlapIntervals(domain, overlaps))
    {
      double start = overlap.T0, end = overlap.T1;
      if (start > domain.T0 && curve.GetLength(new Interval(domain.T0, start)) <= tolerance) start = domain.T0;
      if (end < domain.T1 && curve.GetLength(new Interval(end, domain.T1)) <= tolerance) end = domain.T1;
      if (normalized.Count > 0 && (start <= normalized[^1].T1 ||
          curve.GetLength(new Interval(normalized[^1].T1, start)) <= tolerance))
        normalized[^1] = new Interval(normalized[^1].T0, Math.Max(normalized[^1].T1, end));
      else normalized.Add(new Interval(start, end));
    }
    return normalized;
  }
  private static Rectangle TrimBoxRectangle(System.Drawing.Point start,System.Drawing.Point end)=>
    new(Math.Min(start.X,end.X),Math.Min(start.Y,end.Y),Math.Max(ConfiguredBoxMinimumSidePixels,Math.Abs(end.X-start.X)),Math.Max(ConfiguredBoxMinimumSidePixels,Math.Abs(end.Y-start.Y)));
  private static RectangleF? BoxCurveBounds(Curve curve,Rhino.Display.RhinoViewport viewport)
  {
    var points=curve.GetBoundingBox(false).GetCorners().Select(viewport.WorldToClient).ToArray();
    if(points.Length==0||points.Any(point=>!point.IsValid))return null;
    var bounds=RectangleF.FromLTRB((float)points.Min(point=>point.X),(float)points.Min(point=>point.Y),
      (float)points.Max(point=>point.X),(float)points.Max(point=>point.Y));
    bounds.Inflate(ConfiguredBoxBoundsPaddingPixels,ConfiguredBoxBoundsPaddingPixels);return bounds;
  }
  private sealed class BoxSelectionCache : IDisposable
  {
    private readonly RhinoDoc _doc;
    private readonly Rhino.Display.RhinoViewport _viewport;
    private readonly bool _extendAsLine;
    private readonly (RhinoObject Obj,Curve Curve)[] _curves;
    private readonly Dictionary<Curve,RectangleF?> _bounds=new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Curve,NurbsCurve> _pickCurves=new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Guid,Curve[]> _pieces=[];
    private readonly Dictionary<(Guid Id,bool Start,bool End),BoxTrimAction?> _extensions=[];
    private readonly RTree _index=new();
    private readonly List<int> _unbounded=[];
    public BoxSelectionCache(RhinoDoc doc,Rhino.Display.RhinoViewport viewport,bool extendAsLine)
    {
      _doc=doc;_viewport=viewport;_extendAsLine=extendAsLine;_curves=EnumerateDocCurves(doc).ToArray();
      for(int i=0;i<_curves.Length;i++)
      {
        if(Bounds(_curves[i].Curve) is {} box)_index.Insert(ScreenBox(box),i);else _unbounded.Add(i);
      }
    }
    private static BoundingBox ScreenBox(RectangleF box)=>new(new Point3d(box.Left,box.Top,0),new Point3d(box.Right,box.Bottom,0));
    private RectangleF? Bounds(Curve curve)
    {if(!_bounds.TryGetValue(curve,out var box))_bounds[curve]=box=BoxCurveBounds(curve,_viewport);return box;}
    private IEnumerable<int> Candidates(RectangleF box)
    {
      var ids=new List<int>(_unbounded);_index.Search(ScreenBox(box),(_,e)=>ids.Add(e.Id));return ids;
    }
    private bool Hit(Curve curve,PickContext context,Rectangle rectangle)
    {
      if(Bounds(curve) is {} box&&!box.IntersectsWith(rectangle))return false;
      if(!_pickCurves.TryGetValue(curve,out var nurbs))_pickCurves[curve]=nurbs=curve.ToNurbsCurve();
      return nurbs!=null&&context.PickFrustumTest(nurbs,out _,out _,out _);
    }
    private Curve[] Pieces(RhinoObject obj,Curve curve)
    {
      if(_pieces.TryGetValue(obj.Id,out var pieces))return pieces;
      // The gesture owns these fragments; rectangle updates only repeat native pick tests.
      var candidates=Bounds(curve) is {} box?Candidates(box):Enumerable.Range(0,_curves.Length);
      var cutters=candidates.Where(i=>_curves[i].Obj.Id!=obj.Id).Select(i=>_curves[i].Curve).ToArray();
      var split=CollectPreparedSplitParameters(_doc,curve,cutters,AllowViewProjection(_doc,true),out var working);
      try{return _pieces[obj.Id]=split.Count==0?[]:SplitTargetCurve(_doc,working,split)??[];}
      finally{if(!ReferenceEquals(working,curve))working.Dispose();}
    }
    private BoxTrimAction? Extension(RhinoObject obj,Curve curve,bool start,bool end)
    {
      var key=(obj.Id,start,end);if(_extensions.TryGetValue(key,out var action))return action;
      Curve? output=null;var added=new List<Curve>();
      foreach(bool atStart in new[]{true,false})
      {
        if(atStart?!start:!end)continue;
        var current=output??curve;
        if(!TryBuildExtendPlan(_doc,obj,current,atStart?current.PointAtStart:current.PointAtEnd,_extendAsLine,true,[],out var plan,out _)||plan==null)continue;
        output?.Dispose();output=plan.ExtendedCurve;added.Add(plan.AddedPiece);
      }
      action=output==null?null:new(obj.Id,new TrimPlan{RemovedPiece=added[0],Output=[output]},added.ToArray());
      _extensions[key]=action;return action;
    }
    public BoxTrimSelection Build(Rectangle rectangle,bool crossing,bool join,bool extend)
    {
      var actions=new List<BoxTrimAction>();
      if(_viewport.ParentView is not {} view)return new(actions){ExtendMode=extend};
      using var context=new PickContext{View=view,PickStyle=crossing?PickStyle.CrossingPick:PickStyle.WindowPick,PickMode=PickMode.Wireframe,PickGroupsEnabled=false};
      context.SetPickTransform(_viewport.GetPickTransform(rectangle));context.UpdateClippingPlanes();
      using var crossingContext=new PickContext{View=view,PickStyle=PickStyle.CrossingPick,PickMode=PickMode.Wireframe,PickGroupsEnabled=false};
      crossingContext.SetPickTransform(_viewport.GetPickTransform(rectangle));crossingContext.UpdateClippingPlanes();
      foreach(int i in Candidates(rectangle))
      {
        var (obj,curve)=_curves[i];
        if(obj.IsReference||!obj.IsSelectable(true,false,false,false))continue;
        if(extend)
        {
          if(curve.IsClosed)continue;
          bool Inside(Point3d point){var pixel=_viewport.WorldToClient(point);return pixel.IsValid&&rectangle.Contains((int)Math.Round(pixel.X),(int)Math.Round(pixel.Y));}
          bool start=Inside(curve.PointAtStart),end=Inside(curve.PointAtEnd);
          if((start||end)&&Extension(obj,curve,start,end) is {} extension)
          {
            var added=extension.Removed.Select(piece=>piece.DuplicateCurve()).ToArray();
            actions.Add(new(obj.Id,new TrimPlan{RemovedPiece=added[0],Output=extension.Plan.Output.Select(piece=>piece.DuplicateCurve()).ToList()},added));
          }
          continue;
        }
        if(!Hit(curve,crossingContext,rectangle))continue;
        var pieces=Pieces(obj,curve);var removed=new List<Curve>();var kept=new List<Curve>();
        foreach(var piece in pieces)if(Hit(piece,context,rectangle))removed.Add(piece);else kept.Add(piece);
        if(removed.Count==0||kept.Count==0)continue;
        removed=removed.Select(piece=>piece.DuplicateCurve()).ToList();kept=kept.Select(piece=>piece.DuplicateCurve()).ToList();
        if(join&&kept.Count>1)
        {var joined=Curve.JoinCurves(kept,_doc.ModelAbsoluteTolerance);if(joined is {Length:>0}){foreach(var piece in kept)piece.Dispose();kept=joined.ToList();}}
        actions.Add(new(obj.Id,new TrimPlan {RemovedPiece=removed[0],Output=kept},removed.ToArray()));
      }
      return new(actions){ExtendMode=extend};
    }
    public void Dispose()
    {
      foreach(var curve in _pickCurves.Values)curve?.Dispose();
      foreach(var curve in _pieces.Values.SelectMany(pieces=>pieces))curve.Dispose();
      foreach(var action in _extensions.Values.OfType<BoxTrimAction>())
      {foreach(var curve in action.Removed)curve.Dispose();foreach(var curve in action.Plan.Output)curve.Dispose();}
      _index.Dispose();
    }
  }
  private static bool ApplyBoxTrimSelection(RhinoDoc doc,BoxTrimSelection selection,out ActionRecord? actionRecord)
  {
    actionRecord=null;var records=new List<ActionRecord>();bool success=true;
    foreach(var action in selection.Actions)
    {
      if(doc.Objects.FindId(action.ObjectId) is not {IsLocked:false,IsReference:false,Geometry:Curve} target||
        !TrimCurveObject(doc,target,action.Plan,out var record)||record==null){success=false;break;}
      records.Add(record);
      if(record.AddedCurves.Count!=Math.Max(0,action.Plan.Output.Count-1)){success=false;break;}
    }
    if(success&&records.Count>0){records[0].BatchRecords.AddRange(records.Skip(1));actionRecord=records[0];}
    else foreach(var record in records.AsEnumerable().Reverse())ApplyRecordState(doc,record,false);
    Log.Write("vTrim","box {0} actions={1} applied={2}",selection.ExtendMode?"extend":"trim",selection.Actions.Count,success);
    return success&&actionRecord!=null;
  }

  private sealed class ExtendPlan
  {
    public required Curve ExtendedCurve { get; init; }
    public required Curve AddedPiece { get; init; }
  }

  private sealed class SessionHistory
  {
    private readonly Stack<ActionRecord> _undo = new();
    private readonly Stack<ActionRecord> _redo = new();

    public void Push(ActionRecord record)
    {
      _undo.Push(record);
      _redo.Clear();
    }

    public bool TryPopUndo(out ActionRecord? record)
    {
      if (_undo.Count == 0)
      {
        record = null;
        return false;
      }

      record = _undo.Pop();
      return true;
    }

    public bool TryPopRedo(out ActionRecord? record)
    {
      if (_redo.Count == 0)
      {
        record = null;
        return false;
      }

      record = _redo.Pop();
      return true;
    }

    public void PushUndo(ActionRecord record)
    {
      _undo.Push(record);
    }

    public void PushRedo(ActionRecord record)
    {
      _redo.Push(record);
    }
  }

  private static bool TryUndo(RhinoDoc doc, SessionHistory history)
  {
    if (!history.TryPopUndo(out var record) || record == null)
      return false;

    if (!ApplyRecordState(doc, record, redo: false))
    {
      history.PushUndo(record);
      return false;
    }

    history.PushRedo(record);
    return true;
  }

  private static bool TryRedo(RhinoDoc doc, SessionHistory history)
  {
    if (!history.TryPopRedo(out var record) || record == null)
      return false;

    if (!ApplyRecordState(doc, record, redo: true))
    {
      history.PushRedo(record);
      return false;
    }

    history.PushUndo(record);
    return true;
  }

  private static bool ApplyRecordState(RhinoDoc doc, ActionRecord record, bool redo)
  {
    if(record.BatchRecords.Count>0)
    {
      var actions=new[]{record}.Concat(record.BatchRecords).ToArray();
      var applied=new List<ActionRecord>();
      foreach(var action in redo?actions:actions.AsEnumerable().Reverse())
      {
        if(!ApplySingleRecordState(doc,action,redo))
        {foreach(var previous in applied.AsEnumerable().Reverse())ApplySingleRecordState(doc,previous,!redo);return false;}
        applied.Add(action);
      }
      return true;
    }
    return ApplySingleRecordState(doc,record,redo);
  }
  private static bool ApplySingleRecordState(RhinoDoc doc,ActionRecord record,bool redo)
  {
    if (redo)
    {
      if (record.AfterTarget == null)
      {
        var target = doc.Objects.FindId(record.BeforeTarget.ObjectId);
        if (target == null) return false;
        uint serial = target.RuntimeSerialNumber;
        if (!doc.Objects.Delete(target.Id, true)) return false;
        record.DeletedTargetSerial = serial;
        return true;
      }
      if (!RestoreTargetSnapshot(doc, record.AfterTarget))
        return false;

      record.ActiveAddedIds.Clear();
      foreach (var add in record.AddedCurves)
      {
        var id = doc.Objects.AddCurve(add.Curve.DuplicateCurve(), add.Attributes.Duplicate());
        if (id != Guid.Empty)
          record.ActiveAddedIds.Add(id);
      }

      return true;
    }

    foreach (var id in record.ActiveAddedIds)
    {
      if (id != Guid.Empty)
        doc.Objects.Delete(id, true);
    }

    record.ActiveAddedIds.Clear();
    return RestoreTargetSnapshot(doc, record.BeforeTarget, record.DeletedTargetSerial);
  }

  private static bool RestoreTargetSnapshot(RhinoDoc doc, CurveSnapshot snapshot, uint deletedSerial = 0)
  {
    if (doc.Objects.FindId(snapshot.ObjectId) == null && deletedSerial != 0)
    {
      var deleted = doc.Objects.Find(deletedSerial);
      if (deleted == null || deleted.Id != snapshot.ObjectId || !deleted.IsDeleted ||
          !doc.Objects.Undelete(deletedSerial)) return false;
    }
    if (!doc.Objects.Replace(snapshot.ObjectId, snapshot.Curve.DuplicateCurve()))
      return false;

    _ = doc.Objects.ModifyAttributes(snapshot.ObjectId, snapshot.Attributes.Duplicate(), true);
    return true;
  }

  private static bool TryCaptureCurveSnapshot(RhinoDoc doc, Guid objectId, out CurveSnapshot? snapshot)
  {
    snapshot = null;
    var obj = doc.Objects.FindId(objectId);
    if (obj?.Geometry is not Curve curve)
      return false;

    snapshot = new CurveSnapshot(objectId, curve.DuplicateCurve(), obj.Attributes.Duplicate());
    return true;
  }

  private static ActionRecord? BuildActionRecord(RhinoDoc doc, CurveSnapshot beforeTarget, Guid targetId, IReadOnlyList<Guid>? addedIds)
  {
    if (!TryCaptureCurveSnapshot(doc, targetId, out var afterTarget) || afterTarget == null)
      return null;

    var record = new ActionRecord
    {
      BeforeTarget = beforeTarget,
      AfterTarget = afterTarget
    };

    if (addedIds == null)
      return record;

    foreach (var id in addedIds)
    {
      if (id == Guid.Empty)
        continue;

      if (!TryCaptureCurveSnapshot(doc, id, out var addSnap) || addSnap == null)
        continue;

      record.AddedCurves.Add(addSnap);
      record.ActiveAddedIds.Add(id);
    }

    return record;
  }

  private static CutterPick PickCutters(RhinoDoc doc)
  {
    using var go = new GetObject();
    go.EnableTransparentCommands(true);
    go.SetCommandPrompt("Select cutting curves or press Enter for AutoClosest");
    go.GeometryFilter = ObjectType.Curve;
    go.SubObjectSelect = false;
    go.GroupSelect = false;
    go.AcceptNothing(true);
    go.EnablePreSelect(false, true);
    go.EnableClearObjectsOnEntry(false);
    go.EnableUnselectObjectsOnExit(true);
    go.DeselectAllBeforePostSelect = false;

    var result = go.GetMultiple(1, 0);
    if (go.CommandResult() != Result.Success)
      return new CutterPick(PickerState.Cancel, true, new List<Guid>());

    if (result == GetResult.Nothing)
      return new CutterPick(PickerState.Ok, true, new List<Guid>());

    var cutterIds = new List<Guid>();
    var seen = new HashSet<Guid>();
    for (var i = 0; i < go.ObjectCount; i++)
    {
      var objRef = go.Object(i);
      if (objRef == null)
        continue;

      var id = objRef.ObjectId;
      if (id == Guid.Empty || !seen.Add(id))
        continue;

      cutterIds.Add(id);
    }

    return new CutterPick(cutterIds.Count > 0 ? PickerState.Ok : PickerState.Cancel, false, cutterIds);
  }

  private static TargetPick PickTarget(
    RhinoDoc doc,
    bool autoMode,
    IReadOnlyList<Guid> cutterIds,
    bool extendAsLine,
    bool joinAfterTrim,
    bool allowDone,
    TrimHoverPreference hoverPreference)
  {
    var pick = new TargetPick
    {
      State = PickerState.Cancel,
      ExtendAsLine = extendAsLine,
      JoinAfterTrim = joinAfterTrim
    };

    while (true)
    {
      using var go = new GetObject();
      go.EnableTransparentCommands(true);
      go.GeometryFilter = ObjectType.Curve;
      go.SubObjectSelect = false;
      go.EnablePreSelect(false, true);
      go.AcceptNothing(true);
      go.AcceptString(true);
      go.AcceptCustomMessage(true);
      go.DeselectAllBeforePostSelect = false;
      go.EnableClearObjectsOnEntry(false);
      go.EnableUnselectObjectsOnExit(true);
      go.EnableHighlight(false);

      var extendToggle = new OptionToggle(extendAsLine, "Smooth", "Line");
      var joinToggle = new OptionToggle(joinAfterTrim, "No", "Yes");
      go.AddOptionToggle("Extend", ref extendToggle);
      go.AddOptionToggle("Join", ref joinToggle);

      using var preview = new TrimPreviewConduit(doc, autoMode, cutterIds, extendAsLine, joinAfterTrim)
      {
        Enabled = true
      };

      var hover = new TrimHoverMouseCallback(doc, preview, hoverPreference)
      {
        Enabled = true
      };
      using var tabKeys = new TrimTabKeySession(hover.QueueNextCurve);

      var lastShiftState = ShiftPressed();
      preview.SetExtendMode(lastShiftState);
      preview.SetOverlapMode(ControlPressed());
      var modeLocked = false;
      var lockedExtendMode = lastShiftState;
      var shiftReleaseTicks = 0;
      string? lastPrompt = null;

      void RefreshPrompt()
      {
        var modeLabel = modeLocked
          ? (lockedExtendMode ? "Extend" : "Trim")
          : (lastShiftState ? "Extend" : "Trim");

        var prompt = modeLocked
          ? $"Select curve to trim; mode locked: {modeLabel}; Enter when done"
          : $"Click a curve or drag a box (Shift: extend; Ctrl: overlaps; Tab: choose curve; current: {modeLabel}); Enter when done";
        if (hover.CycleCaption.Length > 0) prompt += "; " + hover.CycleCaption;

        if (string.Equals(prompt, lastPrompt, StringComparison.Ordinal))
          return;

        go.SetCommandPrompt(prompt);
        lastPrompt = prompt;
      }

      RefreshPrompt();

      System.Windows.Forms.Timer? shiftTimer = null;

      void OnIdleShiftRefresh(object? _sender, EventArgs _args)
      {
        if (!modeLocked && hover.ApplyPendingCycles()) { RefreshPrompt(); doc.Views.Redraw(); }
        if (!modeLocked && preview.SetOverlapMode(ControlPressed())) doc.Views.Redraw();
        var clickCapture = hover.LastClick;
        if (clickCapture.HasCapture && !modeLocked)
        {
          modeLocked = true;
          lockedExtendMode = clickCapture.ExtendMode;
          lastShiftState = lockedExtendMode;
          preview.SetExtendMode(lockedExtendMode);
          RefreshPrompt();
          doc.Views.Redraw();
          return;
        }

        if (modeLocked)
        {
          if (preview.HoverExtendMode != lockedExtendMode)
          {
            preview.SetExtendMode(lockedExtendMode);
            doc.Views.Redraw();
          }

          return;
        }

        var currentShift = ShiftPressed();
        if (currentShift)
        {
          shiftReleaseTicks = 0;
          if (lastShiftState)
            return;

          lastShiftState = true;
          preview.SetExtendMode(true);
          RefreshPrompt();
          doc.Views.Redraw();
        }
        else
        {
          if (!lastShiftState) { shiftReleaseTicks = 0; return; }

          // Debounce: require 2 consecutive shift-up reads (~60 ms) before flipping
          // to trim, so single-frame ShiftPressed() glitches don't cause twitching.
          shiftReleaseTicks++;
          if (shiftReleaseTicks < 2)
            return;

          shiftReleaseTicks = 0;
          lastShiftState = false;
          preview.SetExtendMode(false);
          RefreshPrompt();
          doc.Views.Redraw();
        }
      }

      RhinoApp.Idle += OnIdleShiftRefresh;

      try
      {
        shiftTimer = new System.Windows.Forms.Timer
        {
          Interval = 30
        };
        shiftTimer.Tick += OnIdleShiftRefresh;
        shiftTimer.Start();
      }
      catch
      {
        shiftTimer = null;
      }

      doc.Views.Redraw();

      GetResult result;
      try
      {
        result = go.Get();
      }
      finally
      {
        if (shiftTimer != null)
        {
          try
          {
            shiftTimer.Stop();
          }
          catch
          {
          }

          try
          {
            shiftTimer.Tick -= OnIdleShiftRefresh;
          }
          catch
          {
          }

          try
          {
            shiftTimer.Dispose();
          }
          catch
          {
          }
        }

        RhinoApp.Idle -= OnIdleShiftRefresh;
        doc.Objects.UnselectAll();
        hover.Enabled = false;
        hover.ClearPendingOverlap();
        preview.ClearBox();
        preview.Enabled = false;
        doc.Views.Redraw();
      }

      if (result != GetResult.CustomMessage && go.CommandResult() != Result.Success)
      {
        pick.State = PickerState.Cancel;
        return pick;
      }

      if (result == GetResult.Option)
      {
        extendAsLine = extendToggle.CurrentValue;
        joinAfterTrim = joinToggle.CurrentValue;
        pick.ExtendAsLine = extendAsLine;
        pick.JoinAfterTrim = joinAfterTrim;
        continue;
      }

      if (result == GetResult.String)
      {
        var text = (go.StringResult() ?? string.Empty).Trim().ToLowerInvariant();
        while (text.StartsWith("_", StringComparison.Ordinal) || text.StartsWith("-", StringComparison.Ordinal))
          text = text[1..];

        if (text is "u" or "undo")
        {
          pick.State = PickerState.Undo;
          pick.ExtendAsLine = extendAsLine;
          pick.JoinAfterTrim = joinAfterTrim;
          return pick;
        }

        if (text is "r" or "redo")
        {
          pick.State = PickerState.Redo;
          pick.ExtendAsLine = extendAsLine;
          pick.JoinAfterTrim = joinAfterTrim;
          return pick;
        }

        RhinoApp.WriteLine("vTrim: unknown hidden keyword. Use 'u'/'undo' or 'r'/'redo'.");
        continue;
      }

      if (result == GetResult.Nothing)
      {
        if (!allowDone)
          continue;

        pick.State = PickerState.Done;
        pick.ExtendAsLine = extendAsLine;
        pick.JoinAfterTrim = joinAfterTrim;
        return pick;
      }

      if (result == GetResult.CustomMessage)
      {
        if(go.CustomMessage() is BoxTrimSelection box)
        {
          pick.State=PickerState.Ok;pick.BoxSelection=box;pick.ExtendAsLine=extendAsLine;pick.JoinAfterTrim=joinAfterTrim;
          return pick;
        }
        if (go.CustomMessage() is HoverClickCapture click && click.CanAccept &&
            doc.Objects.FindId(click.ObjectId!.Value) is { Geometry: Curve curve } target)
        {
          pick.State = PickerState.Ok;
          pick.TargetObject = target;
          pick.TargetCurve = curve;
          pick.PickPoint = click.Point;
          pick.ExtendMode = click.ExtendMode;
          pick.ExtendAsLine = extendAsLine;
          pick.JoinAfterTrim = joinAfterTrim;
          pick.HadValidPreview = true;
          pick.PreviewTrimPlan = click.TrimPlan;
          pick.PreviewExtendPlan = click.ExtendPlan;
          pick.PreviewFailure = click.PreviewFailure ?? string.Empty;
          Log.Write("vTrim", "accepted preview click target={0} mode={1}; native pick bypassed",
            target.Id, click.ExtendMode ? "extend" : "trim");
          return pick;
        }

        continue;
      }

      if (result != GetResult.Object || go.ObjectCount == 0)
      {
        pick.State = PickerState.Cancel;
        return pick;
      }

      var objRef = go.Object(0);
      if (objRef == null)
      {
        pick.State = PickerState.Cancel;
        return pick;
      }

      var targetObj = objRef.Object();
      var targetCurve = objRef.Curve();
      if (targetObj == null || targetCurve == null)
      {
        pick.State = PickerState.Cancel;
        return pick;
      }

      var clickHover = hover.LastClick;
      if (clickHover.HasCapture && clickHover.ObjectId.HasValue)
      {
        var capturedObject = doc.Objects.FindId(clickHover.ObjectId.Value);
        if (capturedObject?.Geometry is Curve capturedCurve)
        {
          if (capturedObject.Id != targetObj.Id)
            Log.Write(
              "vTrim",
              "using highlighted click target={0} instead of native pick={1}",
              capturedObject.Id,
              targetObj.Id);
          targetObj = capturedObject;
          targetCurve = capturedCurve;
        }
      }

      var pickPoint = objRef.SelectionPoint();
      if (!pickPoint.IsValid)
      {
        if (targetCurve.GetLength() > RhinoMath.ZeroTolerance && targetCurve.LengthParameter(0.5 * targetCurve.GetLength(), out var tMid))
          pickPoint = targetCurve.PointAt(tMid);
        else
          pickPoint = targetCurve.PointAtStart;
      }

      var pickedExtendMode = clickHover.HasCapture
        ? clickHover.ExtendMode
        : preview.HoverExtendMode;
      var previewMatchesTarget = clickHover.HasCapture &&
                                 clickHover.ObjectId.HasValue &&
                                 clickHover.ObjectId.Value == targetObj.Id;

      if (previewMatchesTarget && clickHover.Point.IsValid)
        pickPoint = clickHover.Point;

      var trimPlan = previewMatchesTarget ? clickHover.TrimPlan : null;
      var extendPlan = previewMatchesTarget ? clickHover.ExtendPlan : null;
      var previewFailure = previewMatchesTarget
        ? clickHover.PreviewFailure ?? string.Empty
        : string.Empty;

      if ((pickedExtendMode && extendPlan == null) || (!pickedExtendMode && trimPlan == null))
      {
        preview.SetHover(targetObj, targetCurve, pickPoint, pickedExtendMode);
        trimPlan = pickedExtendMode ? null : preview.CurrentTrimPlan;
        extendPlan = pickedExtendMode ? preview.CurrentExtendPlan : null;
        previewFailure = preview.CurrentPreviewFailure;
      }

      pick.State = PickerState.Ok;
      pick.TargetObject = targetObj;
      pick.TargetCurve = targetCurve;
      pick.PickPoint = pickPoint;
      pick.ExtendMode = pickedExtendMode;
      pick.ExtendAsLine = extendAsLine;
      pick.JoinAfterTrim = joinAfterTrim;
      pick.HadValidPreview = trimPlan != null || extendPlan != null;
      pick.PreviewTrimPlan = trimPlan;
      pick.PreviewExtendPlan = extendPlan;
      pick.PreviewFailure = previewFailure;
      if (!pickedExtendMode && preview.CurrentOverlapSelection is {} overlapSelection)
        pick.BoxSelection = CopyTrimSelection(overlapSelection);
      return pick;
    }
  }

  private static bool ShiftPressed()
  {
    try
    {
      return (System.Windows.Forms.Control.ModifierKeys & System.Windows.Forms.Keys.Shift) == System.Windows.Forms.Keys.Shift;
    }
    catch
    {
      return false;
    }
  }

  private static bool ControlPressed()
  {
    try { return (GetAsyncKeyState(ControlVirtualKey) & 0x8000) != 0; }
    catch { return (System.Windows.Forms.Control.ModifierKeys & System.Windows.Forms.Keys.Control) != 0; }
  }

  [System.Runtime.InteropServices.DllImport("user32.dll")]
  private static extern short GetAsyncKeyState(int virtualKey);

  private readonly struct HoverClickCapture
  {
    public bool HasCapture { get; init; }
    public Guid? ObjectId { get; init; }
    public Point3d Point { get; init; }
    public bool ExtendMode { get; init; }
    public bool HadValidPreview { get; init; }
    public TrimPlan? TrimPlan { get; init; }
    public ExtendPlan? ExtendPlan { get; init; }
    public string? PreviewFailure { get; init; }
    public bool CanAccept => HasCapture && HadValidPreview &&
      ObjectId.HasValue && ObjectId.Value != Guid.Empty && Point.IsValid &&
      (ExtendMode ? ExtendPlan != null : TrimPlan != null);
  }

  private sealed class TrimHoverPreference
  {
    public Guid? PreferredId { get; private set; }

    public Guid? PreferredAmong(IEnumerable<Guid> available) =>
      PreferredId.HasValue && available.Contains(PreferredId.Value) ? PreferredId : null;

    public Guid? Cycle(IEnumerable<Guid> available, Guid? current)
    {
      var ids = available.Where(id => id != Guid.Empty).Distinct().OrderBy(id => id).ToArray();
      if (ids.Length < 2) return null;
      int index = Array.IndexOf(ids, current ?? Guid.Empty);
      PreferredId = ids[(index + 1) % ids.Length];
      return PreferredId;
    }
  }

  private sealed class TrimTabMessageState
  {
    private bool _captured;
    public bool Handle(uint message, int key, long flags, bool control, bool alt, Func<bool> queueCycle)
    {
      if (key != TabVirtualKey) return false;
      if (message == TabKeyUpMessage && _captured) { _captured = false; return true; }
      if (message == TabCharacterMessage) return _captured;
      if (message != TabKeyDownMessage || control || alt) return false;
      if ((flags & TabPreviousKeyState) != 0) return _captured;
      if (!queueCycle()) return false;
      _captured = true;
      return true;
    }
  }

  private sealed class TrimTabKeySession : IDisposable
  {
    private readonly Func<bool> _queueCycle;
    private readonly TrimTabMessageState _state = new();
    private readonly HookProc _callback;
    private readonly IntPtr _mainWindow;
    private IntPtr _hook;

    public TrimTabKeySession(Func<bool> queueCycle)
    {
      _queueCycle = queueCycle;
      _callback = ReadMessage;
      _mainWindow = RhinoApp.MainWindowHandle();
      if (!OperatingSystem.IsWindows() || _mainWindow == IntPtr.Zero) return;
      uint thread = GetWindowThreadProcessId(_mainWindow, out _);
      if (thread != 0) _hook = SetWindowsHookEx(TabHookGetMessage, _callback, IntPtr.Zero, thread);
      if (_hook == IntPtr.Zero) Log.Write("vTrim", "Could not install picker-local Tab routing.");
    }

    private IntPtr ReadMessage(int code, IntPtr removed, IntPtr pointer)
    {
      try
      {
        if (code >= 0 && removed.ToInt64() == TabMessageRemoved && pointer != IntPtr.Zero)
        {
          var message = System.Runtime.InteropServices.Marshal.PtrToStructure<NativeMessage>(pointer);
          bool rhinoWindow = message.Window != IntPtr.Zero &&
            (message.Window == _mainWindow || GetAncestor(message.Window, TabRootAncestor) == _mainWindow);
          if (rhinoWindow && _state.Handle(message.Message, unchecked((int)message.WParam.ToUInt64()), message.LParam.ToInt64(),
                (GetKeyState(ControlVirtualKey) & 0x8000) != 0, (GetKeyState(AltVirtualKey) & 0x8000) != 0, _queueCycle))
            System.Runtime.InteropServices.Marshal.WriteInt32(pointer, IntPtr.Size, 0);
        }
      }
      catch (Exception ex) { Log.Write("vTrim", "Picker-local Tab routing failed: {0}", ex.Message); }
      return CallNextHookEx(_hook, code, removed, pointer);
    }

    public void Dispose()
    {
      if (_hook == IntPtr.Zero) return;
      UnhookWindowsHookEx(_hook);
      _hook = IntPtr.Zero;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private readonly struct NativePoint { public readonly int X, Y; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private readonly struct NativeMessage
    {
      public readonly IntPtr Window;
      public readonly uint Message;
      public readonly UIntPtr WParam;
      public readonly IntPtr LParam;
      public readonly uint Time;
      public readonly NativePoint Point;
      public readonly uint Private;
    }
    private delegate IntPtr HookProc(int code, IntPtr removed, IntPtr pointer);
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int type, HookProc callback, IntPtr module, uint thread);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr removed, IntPtr pointer);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetKeyState(int key);
  }

  private sealed record AutoCutterContact(Curve Curve, List<double> Parameters);
  private sealed record PreparedTrim(Curve Target, Curve Working, List<double> Parameters, Curve[] Cutters);
  private sealed record CachedExtend(ExtendPlan? Plan, string Failure);

  private sealed class AutoPreviewSearch : IDisposable
  {
    private readonly RhinoDoc _doc;
    private (RhinoObject Obj, Curve Curve)[]? _curves;
    private RTree? _index;
    private readonly List<int> _unbounded = [];
    private Plane? _viewPlane;
    private Transform? _toPlan;
    private bool _project, _dirty = true;
    private double _tolerance, _viewScale;
    private uint _targetSerial;
    private List<AutoCutterContact>? _contacts;
    private PreparedTrim? _prepared;
    private readonly Dictionary<(CurveEnd End, bool AsLine), CachedExtend> _extensions = [];
    private int _trimSearches, _trimHits, _prepareHits, _extendSearches, _extendHits;
    private long _eligiblePairs, _candidatePairs, _searchTicks;
    public int Revision { get; private set; }
    public bool DrawingChanged => _dirty;
    public bool NeedsRefresh
    {
      get
      {
        if (_dirty || _tolerance != Math.Max(RhinoMath.ZeroTolerance, _doc.ModelAbsoluteTolerance)) return true;
        var plane = ActiveViewPlane(_doc);
        return _project != (AllowViewProjection(_doc, autoMode: true) && plane.HasValue) || !Nullable.Equals(_viewPlane, plane);
      }
    }

    public AutoPreviewSearch(RhinoDoc doc)
    {
      _doc = doc;
      RhinoDoc.AddRhinoObject += Invalidate;
      RhinoDoc.DeleteRhinoObject += Invalidate;
      RhinoDoc.UndeleteRhinoObject += Invalidate;
      RhinoDoc.ReplaceRhinoObject += Invalidate;
      RhinoDoc.ModifyObjectAttributes += Invalidate;
      RhinoDoc.LayerTableEvent += Invalidate;
    }

    private void Invalidate(object? sender, EventArgs args) => _dirty = true;

    public void Begin(RhinoObject target)
    {
      // Extend also consults the active view during final validation, even for a world-space search.
      var plane = ActiveViewPlane(_doc);
      bool project = AllowViewProjection(_doc, autoMode: true) && plane.HasValue;
      double tolerance = Math.Max(RhinoMath.ZeroTolerance, _doc.ModelAbsoluteTolerance);
      if (_dirty || _project != project || !Nullable.Equals(_viewPlane, plane) || _tolerance != tolerance)
      {
        _curves = null;
        _index?.Dispose();
        _index = null;
        _unbounded.Clear();
        _viewPlane = plane;
        _project = project;
        _tolerance = tolerance;
        _toPlan = project ? Transform.PlaneToPlane(plane!.Value, Plane.WorldXY) : null;
        _viewScale = plane.HasValue ? CoordinateScale(plane.Value.Origin) : 0;
        _targetSerial = 0;
        _dirty = false;
        Revision++;
        ClearTarget();
      }

      if (_targetSerial == target.RuntimeSerialNumber) return;
      ClearTarget();
      _targetSerial = target.RuntimeSerialNumber;
    }

    private void ClearTarget()
    {
      _contacts = null;
      if (_prepared is { } prepared && !ReferenceEquals(prepared.Target, prepared.Working))
        prepared.Working.Dispose();
      _prepared = null;
      // Click captures may still use completed plans after the picker is closed.
      _extensions.Clear();
    }

    private (RhinoObject Obj, Curve Curve)[] Curves => _curves ??= EnumerateDocCurves(_doc).ToArray();
    public List<Curve> Drivers(Guid targetId) => Curves.Where(item => item.Obj.Id != targetId).Select(item => item.Curve).ToList();

    private BoundingBox Bounds(Curve curve)
    {
      try
      {
        var bounds = curve.GetBoundingBox(false);
        return CutterBroadPhaseBox(bounds, _toPlan, _tolerance, _viewScale);
      }
      catch (InvalidOperationException) { return BoundingBox.Unset; }
    }

    public IEnumerable<(RhinoObject Obj, Curve Curve)> Candidates(Curve probe)
    {
      var curves = Curves;
      _eligiblePairs += curves.Length;
      var query = Bounds(probe);
      if (query.IsValid)
      {
        if (_index == null)
        {
          _index = new RTree();
          for (int i = 0; i < curves.Length; i++)
          {
            var box = Bounds(curves[i].Curve);
            if (!box.IsValid || !_index.Insert(box, i)) _unbounded.Add(i);
          }
        }

        var hits = new List<int>(_unbounded);
        if (_index.Search(query, (_, args) => hits.Add(args.Id)))
        {
          // Keep the document order used to break ties in the original search.
          hits.Sort();
          _candidatePairs += hits.Count;
          return hits.Select(i => curves[i]);
        }
      }
      _candidatePairs += curves.Length;
      return curves;
    }

    public List<AutoCutterContact> Contacts(Guid targetId, Curve target)
    {
      if (_contacts != null) { _trimHits++; return _contacts; }
      _trimSearches++;
      var started = Stopwatch.GetTimestamp();
      try { return _contacts = ReadAutoCutterContacts(_doc, targetId, target, Candidates(target), _project ? _viewPlane : null); }
      finally { _searchTicks += Stopwatch.GetTimestamp() - started; }
    }

    public PreparedTrim Prepare(Curve target, IReadOnlyList<Curve> cutters, bool project)
    {
      if (_prepared is { } saved)
      {
        if (saved.Cutters.SequenceEqual(cutters, ReferenceEqualityComparer.Instance))
        {
          _prepareHits++;
          return saved;
        }
        if (!ReferenceEquals(saved.Target, saved.Working)) saved.Working.Dispose();
        _prepared = null;
      }
      var started = Stopwatch.GetTimestamp();
      try
      {
        var split = CollectPreparedSplitParameters(_doc, target, cutters, project, out var working);
        return _prepared = new PreparedTrim(target, working, split, cutters.ToArray());
      }
      finally { _searchTicks += Stopwatch.GetTimestamp() - started; }
    }

    public CachedExtend Extend(RhinoObject target, Curve curve, Point3d point, bool asLine)
    {
      if (!TryGetExtendAnchor(curve, point, out var end, out _)) return new CachedExtend(null, "could not resolve the clicked endpoint");
      var key = (end, asLine);
      if (_extensions.TryGetValue(key, out var cached)) { _extendHits++; return cached; }
      _extendSearches++;
      var started = Stopwatch.GetTimestamp();
      try
      {
        TryBuildExtendPlan(_doc, target, curve, point, asLine, autoMode: true, [], out var plan, out var failure, this);
        return _extensions[key] = new CachedExtend(plan, failure);
      }
      finally { _searchTicks += Stopwatch.GetTimestamp() - started; }
    }

    public void Dispose()
    {
      RhinoDoc.AddRhinoObject -= Invalidate;
      RhinoDoc.DeleteRhinoObject -= Invalidate;
      RhinoDoc.UndeleteRhinoObject -= Invalidate;
      RhinoDoc.ReplaceRhinoObject -= Invalidate;
      RhinoDoc.ModifyObjectAttributes -= Invalidate;
      RhinoDoc.LayerTableEvent -= Invalidate;
      ClearTarget();
      _index?.Dispose();
      if (_trimSearches != 0 || _extendSearches != 0)
        Log.Write("vTrim", $"hover contacts: trim searches={_trimSearches} reused={_trimHits} prepared reused={_prepareHits}; extend searches={_extendSearches} reused={_extendHits}; cutter candidates={_candidatePairs}/{_eligiblePairs}; cold search ms={_searchTicks * 1000.0 / Stopwatch.Frequency:F1}");
    }
  }

  private static double CoordinateScale(Point3d point) => Math.Max(Math.Abs(point.X), Math.Max(Math.Abs(point.Y), Math.Abs(point.Z)));

  private static BoundingBox CutterBroadPhaseBox(BoundingBox bounds, Transform? toPlan, double tolerance, double viewScale)
  {
    if (!bounds.IsValid) return BoundingBox.Unset;
    var scale = Math.Max(1, Math.Max(viewScale, Math.Max(CoordinateScale(bounds.Min), CoordinateScale(bounds.Max))));
    bounds.Inflate(tolerance + CutterBoundsRelativePadding * scale);
    if (!bounds.IsValid || toPlan == null) return bounds;
    if (!bounds.Transform(toPlan.Value) || !bounds.IsValid) return BoundingBox.Unset;
    // Plan-view intersections are allowed at different depths; only the two in-plane axes can exclude a cutter.
    return new BoundingBox(new Point3d(bounds.Min.X, bounds.Min.Y, 0), new Point3d(bounds.Max.X, bounds.Max.Y, 0));
  }

  private sealed class TrimPreviewConduit : Rhino.Display.DisplayConduit, IDisposable
  {
    private readonly RhinoDoc _doc;
    private readonly bool _autoMode;
    private readonly IReadOnlyList<Guid> _cutterIds;
    private readonly AutoPreviewSearch? _autoSearch;
    private readonly PreviewDisplay.ObjectHighlighter _targetHighlight;
    private bool _overlapMode;
    private TrimPlan? _baseTrimPlan;
    public BoxTrimSelection? CurrentOverlapSelection { get; private set; }
    private Rectangle? _box;
    private Guid _boxViewport;
    private BoxTrimSelection? _boxSelection;
    private BoxSelectionCache? _boxCache;
    private Transform _boxView;
    private bool _boxExtendAsLine;
    public void ClearBox(){_boxSelection?.Dispose();_boxSelection=null;_boxCache?.Dispose();_boxCache=null;_box=null;_targetHighlight.SetObjects([]);}
    public void SetBox(Rhino.Display.RhinoViewport viewport,Rectangle rectangle,bool crossing,bool extend=false)
    {
      var view=viewport.GetTransform(Rhino.DocObjects.CoordinateSystem.World,Rhino.DocObjects.CoordinateSystem.Screen);
      if(_boxCache==null||_boxViewport!=viewport.Id||_boxView!=view||_boxExtendAsLine!=ExtendAsLine)
      {_boxCache?.Dispose();_boxCache=new(_doc,viewport,ExtendAsLine);_boxView=view;_boxExtendAsLine=ExtendAsLine;}
      _boxSelection?.Dispose();_box=rectangle;_boxViewport=viewport.Id;
      _boxSelection=_boxCache.Build(rectangle,crossing,JoinAfterTrim,extend);
      _targetHighlight.SetObjects(_boxSelection.Actions.Select(action => action.ObjectId));
    }
    public BoxTrimSelection? TakeBoxSelection(){var result=_boxSelection;_boxSelection=null;_box=null;return result;}

    public TrimPreviewConduit(RhinoDoc doc, bool autoMode, IReadOnlyList<Guid> cutterIds, bool extendAsLine, bool joinAfterTrim)
    {
      _doc = doc;
      _autoMode = autoMode;
      _cutterIds = cutterIds;
      _autoSearch = autoMode ? new AutoPreviewSearch(doc) : null;
      _targetHighlight = new PreviewDisplay.ObjectHighlighter(doc, TargetHighlightStyle)
        { RedrawOnChange = false, DrawOnTop = true, AutomaticForegroundDrawing = false, AutomaticShadedDrawing = false };
      ExtendAsLine = extendAsLine;
      JoinAfterTrim = joinAfterTrim;
    }

    public bool SetOverlapMode(bool enabled)
    {
      enabled &= _autoMode;
      if (_overlapMode == enabled) return false;
      _overlapMode = enabled;
      RefreshOverlapPreview();
      return true;
    }

    public void Dispose()
    {
      Enabled = false;
      ClearBox();
      CurrentOverlapSelection?.Dispose();
      CurrentOverlapSelection = null;
      _autoSearch?.Dispose();
      _targetHighlight.Dispose();
    }

    public Guid? HoverObjectId { get; private set; }
    public RhinoObject? HoverObject { get; private set; }
    public Curve? HoverCurve { get; private set; }
    public Point3d HoverPoint { get; private set; } = Point3d.Unset;
    public bool HoverExtendMode { get; private set; }
    public bool SearchNeedsRefresh => _autoSearch?.NeedsRefresh == true;
    public bool SearchDrawingChanged => _autoSearch?.DrawingChanged == true;
    public bool ExtendAsLine { get; set; }
    public bool JoinAfterTrim { get; set; }
    public bool HasValidActionPreview { get; private set; }
    public TrimPlan? CurrentTrimPlan { get; private set; }
    public ExtendPlan? CurrentExtendPlan { get; private set; }
    public string CurrentPreviewFailure { get; private set; } = string.Empty;
    private Guid? _lastValidObjectId;
    private Point3d _lastValidPoint = Point3d.Unset;
    private bool _lastValidExtendMode;
    private TrimPlan? _lastValidTrimPlan;
    private ExtendPlan? _lastValidExtendPlan;
    private Plane? _lastValidViewPlane;
    private int _lastValidSearchRevision;

    public void SetHover(RhinoObject? obj, Curve? curve, Point3d point, bool extendMode)
    {
      HasValidActionPreview = false;
      CurrentTrimPlan = null;
      _baseTrimPlan = null;
      CurrentExtendPlan = null;
      CurrentPreviewFailure = string.Empty;
      HoverObject = obj;
      HoverObjectId = obj?.Id;
      HoverCurve = curve;
      HoverPoint = point;
      HoverExtendMode = extendMode;
      ResolveCurrentAction(extendMode);
    }

    public void SetExtendMode(bool extendMode)
    {
      if (HoverExtendMode == extendMode)
        return;

      ResolveCurrentAction(extendMode);
    }

    public void ResolveCurrentAction(bool extendMode)
    {
      CurrentOverlapSelection?.Dispose();
      CurrentOverlapSelection = null;
      _targetHighlight.SetObjects([]);
      HoverExtendMode = extendMode;
      HasValidActionPreview = false;
      CurrentTrimPlan = null;
      CurrentExtendPlan = null;
      CurrentPreviewFailure = string.Empty;

      if (HoverObject == null || HoverCurve == null || !HoverPoint.IsValid)
      {
        CurrentPreviewFailure = "hover target is unavailable";
        return;
      }

      _autoSearch?.Begin(HoverObject);
      if (HoverExtendMode)
      {
        ExtendPlan? extendPlan;
        string extendFailure;
        if (_autoSearch != null)
        {
          var cached = _autoSearch.Extend(HoverObject, HoverCurve, HoverPoint, ExtendAsLine);
          extendPlan = cached.Plan;
          extendFailure = cached.Failure;
        }
        else
          TryBuildExtendPlan(
              _doc,
              HoverObject,
              HoverCurve,
              HoverPoint,
              ExtendAsLine,
              _autoMode,
              _cutterIds,
              out extendPlan,
              out extendFailure);
        if (extendPlan != null)
        {
          HasValidActionPreview = true;
          CurrentExtendPlan = extendPlan;
          CacheCurrentAction();
          UpdateTargetHighlight();
        }
        else
        {
          CurrentPreviewFailure = extendFailure;
          RestoreCachedActionIfApplicable();
          UpdateTargetHighlight();
        }

        return;
      }

      var cutters = ResolveCuttersForTarget(
        _doc,
        HoverObject,
        HoverCurve,
        HoverPoint,
        _autoMode,
        _cutterIds,
        _autoSearch);
      var allowProjection = AllowViewProjection(_doc, _autoMode);
      if (TryBuildTrimPlan(
            _doc,
            HoverCurve,
            HoverPoint,
            cutters,
            allowViewProjection: allowProjection,
            allowBoundaryExtend: false,
            extendAsLine: ExtendAsLine,
            joinAfterTrim: JoinAfterTrim,
            out var trimPlan,
            out var trimFailure,
            _autoSearch?.Prepare(HoverCurve, cutters, allowProjection)) && trimPlan != null)
      {
        HasValidActionPreview = true;
        CurrentTrimPlan = trimPlan;
        CacheCurrentAction();
      }
      else
      {
        CurrentPreviewFailure = trimFailure;
        RestoreCachedActionIfApplicable();
      }
      _baseTrimPlan = CurrentTrimPlan;
      RefreshOverlapPreview();
    }

    private void RefreshOverlapPreview()
    {
      CurrentOverlapSelection?.Dispose();
      CurrentOverlapSelection = null;
      if (HoverExtendMode) { UpdateTargetHighlight(); return; }
      CurrentTrimPlan = _baseTrimPlan;
      HasValidActionPreview = CurrentTrimPlan != null;
      if (_overlapMode && HoverObject != null && HoverCurve != null && HoverPoint.IsValid)
      {
        CurrentOverlapSelection = BuildOverlapSelection(_doc, HoverObject, HoverCurve, HoverPoint, _baseTrimPlan, JoinAfterTrim);
        if (CurrentOverlapSelection == null)
        {
          HasValidActionPreview = false;
          CurrentPreviewFailure = "coincident trim preview could not be built";
        }
        else
        {
          HasValidActionPreview = true;
          CurrentTrimPlan = CurrentOverlapSelection.Actions[0].Plan;
          CurrentPreviewFailure = string.Empty;
        }
      }
      else if (HasValidActionPreview) CurrentPreviewFailure = string.Empty;
      UpdateTargetHighlight();
    }

    private void UpdateTargetHighlight() => _targetHighlight.SetObjects(
      CurrentTrimPlan == null && CurrentExtendPlan == null ? [] : CurrentOverlapSelection != null
        ? CurrentOverlapSelection.Actions.Select(action => action.ObjectId)
        : HoverObjectId.HasValue ? new[] { HoverObjectId.Value } : []);

    private void CacheCurrentAction()
    {
      _lastValidObjectId = HoverObjectId;
      _lastValidPoint = HoverPoint;
      _lastValidExtendMode = HoverExtendMode;
      _lastValidTrimPlan = CurrentTrimPlan;
      _lastValidExtendPlan = CurrentExtendPlan;
      _lastValidViewPlane = AllowViewProjection(_doc, _autoMode) ? ActiveViewPlane(_doc) : null;
      _lastValidSearchRevision = _autoSearch?.Revision ?? 0;
    }

    private void RestoreCachedActionIfApplicable()
    {
      if (_lastValidSearchRevision != (_autoSearch?.Revision ?? 0) || !HoverObjectId.HasValue ||
          HoverObjectId != _lastValidObjectId ||
          HoverCurve == null ||
          !HoverPoint.IsValid ||
          !_lastValidPoint.IsValid ||
          HoverExtendMode != _lastValidExtendMode ||
          !Nullable.Equals(_lastValidViewPlane,
            AllowViewProjection(_doc, _autoMode) ? ActiveViewPlane(_doc) : null))
        return;

      if (HoverExtendMode)
      {
        if (_lastValidExtendPlan == null ||
            !TryGetExtendAnchor(HoverCurve, HoverPoint, out var currentEnd, out _) ||
            !TryGetExtendAnchor(HoverCurve, _lastValidPoint, out var cachedEnd, out _) ||
            currentEnd != cachedEnd)
          return;

        CurrentExtendPlan = _lastValidExtendPlan;
      }
      else
      {
        if (_lastValidTrimPlan == null)
          return;

        var retainTolerance = Math.Max(
          _doc.ModelAbsoluteTolerance * 10.0,
          RhinoMath.ZeroTolerance * 100.0);
        if (DistanceToCurve(_lastValidTrimPlan.RemovedPiece, HoverPoint) > retainTolerance)
          return;

        CurrentTrimPlan = _lastValidTrimPlan;
      }

      HasValidActionPreview = true;
      CurrentPreviewFailure = string.Empty;
    }

    protected override void DrawOverlay(Rhino.Display.DrawEventArgs e)
    {
      if (e.RhinoDoc.RuntimeSerialNumber != _doc.RuntimeSerialNumber) return;
      _targetHighlight.DrawForegroundHighlights(e);
      if(_box is {} rectangle)
      {
        if(e.Viewport.Id==_boxViewport)
        {
          e.Display.Draw2dRectangle(rectangle,BoxColor,ConfiguredBoxLineThicknessPixels,Color.Transparent);
          foreach(var action in _boxSelection?.Actions??[])
            foreach(var piece in action.Removed)
              if(_boxSelection!.ExtendMode)PreviewDisplay.DrawAddedCurve(e.Display,piece);else PreviewDisplay.DrawRemovedCurve(e.Display,piece);
        }
        return;
      }
      // Draw explicit cutter curves highlighted so the user can see them
      // even after they are deselected.
      if (!_autoMode && _cutterIds.Count > 0)
      {
        var cutterColor = Rhino.ApplicationSettings.AppearanceSettings.SelectedObjectColor;
        foreach (var id in _cutterIds)
        {
          if (id == Guid.Empty)
            continue;
          var obj = _doc.Objects.FindId(id);
          if (obj?.Geometry is Curve cutterCurve)
            PreviewDisplay.DrawCurve(e.Display, cutterCurve, cutterColor, 1);
        }
      }

      if (HoverObject == null || HoverCurve == null || !HoverPoint.IsValid)
        return;

      if (HoverExtendMode)
      {
        if (CurrentExtendPlan != null)
        {
          PreviewDisplay.DrawAddedCurve(e.Display, CurrentExtendPlan.AddedPiece);
          if (NeedsEndpointCue(e.Viewport, e.Display, CurrentExtendPlan.AddedPiece))
            PreviewDisplay.DrawAddedPoint(e.Display, ExtensionEndpoint(CurrentExtendPlan.AddedPiece));
        }
      }
      else
      {
        if (CurrentOverlapSelection != null)
        {
          foreach (var action in CurrentOverlapSelection.Actions)
            foreach (var removed in action.Removed)
              PreviewDisplay.DrawRemovedCurve(e.Display, removed);
        }
        else if (CurrentTrimPlan != null)
        {
          PreviewDisplay.DrawRemovedCurve(e.Display, CurrentTrimPlan.RemovedPiece);
          if (NeedsEndpointCue(e.Viewport, e.Display, CurrentTrimPlan.RemovedPiece))
            PreviewDisplay.DrawRemovedPoint(e.Display, CurveMidpoint(CurrentTrimPlan.RemovedPiece));
        }
      }
    }

    private static bool NeedsEndpointCue(
      Rhino.Display.RhinoViewport viewport,
      Rhino.Display.DisplayPipeline display,
      Curve curve)
    {
      var screenStart = viewport.WorldToClient(curve.PointAtStart);
      var screenEnd = viewport.WorldToClient(curve.PointAtEnd);
      var dx = screenEnd.X - screenStart.X;
      var dy = screenEnd.Y - screenStart.Y;
      var screenLength = Math.Sqrt((dx * dx) + (dy * dy));
      var minimumVisibleLength = Math.Max(6.0, PreviewDisplay.Thickness(display, 2) * 2.0);
      return screenLength < minimumVisibleLength;
    }

    private Point3d ExtensionEndpoint(Curve addedPiece)
    {
      if (HoverCurve == null)
        return addedPiece.PointAtEnd;

      var startDistance = DistanceToCurve(HoverCurve, addedPiece.PointAtStart);
      var endDistance = DistanceToCurve(HoverCurve, addedPiece.PointAtEnd);
      return startDistance > endDistance
        ? addedPiece.PointAtStart
        : addedPiece.PointAtEnd;
    }

    private static double DistanceToCurve(Curve curve, Point3d point)
    {
      return curve.ClosestPoint(point, out var parameter)
        ? curve.PointAt(parameter).DistanceTo(point)
        : double.PositiveInfinity;
    }

    private static Point3d CurveMidpoint(Curve curve)
    {
      try
      {
        var length = curve.GetLength();
        if (length > RhinoMath.ZeroTolerance &&
            curve.LengthParameter(length * 0.5, out var parameter))
          return curve.PointAt(parameter);
      }
      catch
      {
      }

      return curve.PointAt(curve.Domain.ParameterAt(0.5));
    }
  }

  private sealed class TrimHoverMouseCallback : MouseCallback
  {
    private readonly RhinoDoc _doc;
    private readonly TrimPreviewConduit _preview;
    private readonly TrimHoverPreference _preference;
    private readonly int _commandDepth;
    private List<HoverCurveCandidate> _candidates = new();
    private Rhino.Display.RhinoViewport? _hoverViewport;
    private int _pendingCycles;
    public string CycleCaption { get; private set; } = string.Empty;
    private RhinoObject? _lastHoverObject;
    private Curve? _lastHoverCurve;
    private Guid? _lastHoverObjectId;
    private System.Drawing.Point? _dragStart;
    private Guid _dragViewport;
    private bool _dragging;
    private long _boxPreviewTick;
    private HoverClickCapture _pendingClick;
    private BoxTrimSelection? _pendingOverlap;
    public void ClearPendingOverlap() { _pendingOverlap?.Dispose(); _pendingOverlap = null; _pendingCycles = 0; }

    public TrimHoverMouseCallback(RhinoDoc doc, TrimPreviewConduit preview, TrimHoverPreference preference)
    {
      _doc = doc;
      _preview = preview;
      _preference = preference;
      _commandDepth = doc.InCommand(false);
    }

    public bool QueueNextCurve()
    {
      if (!Enabled || _doc.InCommand(false) != _commandDepth || _dragStart.HasValue || _candidates.Count < 2 || _hoverViewport?.ParentView is not {} view ||
          RhinoDoc.ActiveDoc?.RuntimeSerialNumber != _doc.RuntimeSerialNumber ||
          !view.ScreenRectangle.Contains(System.Windows.Forms.Cursor.Position)) return false;
      _pendingCycles++;
      return true;
    }

    public bool ApplyPendingCycles()
    {
      int cycles = _pendingCycles;
      _pendingCycles = 0;
      if (cycles == 0 || !Enabled || _doc.InCommand(false) != _commandDepth || _dragStart.HasValue || _hoverViewport?.ParentView is not {} view ||
          RhinoDoc.ActiveDoc?.RuntimeSerialNumber != _doc.RuntimeSerialNumber ||
          !view.ScreenRectangle.Contains(System.Windows.Forms.Cursor.Position)) return false;
      var point = view.ScreenToClient(System.Windows.Forms.Cursor.Position);
      var candidates = PickCurveCandidates(_doc, _hoverViewport, point);
      EnsurePreferredCandidate(_hoverViewport, point, candidates);
      Guid? chosen = _preview.HoverObjectId;
      for (int index = 0; index < cycles; index++) chosen = _preference.Cycle(candidates.Select(item => item.Object.Id), chosen);
      var target = candidates.FirstOrDefault(item => item.Object.Id == chosen);
      if (target == null) return false;
      _candidates = candidates;
      _lastHoverObject = target.Object; _lastHoverCurve = target.Curve; _lastHoverObjectId = target.Object.Id;
      _doc.Views.ActiveView = view;
      _preview.SetHover(target.Object, target.Curve, target.Point, _preview.HoverExtendMode);
      string layer = _doc.Layers.FindIndex(target.Object.Attributes.LayerIndex)?.FullPath ?? string.Empty;
      var name = target.Object.Attributes.Name;
      int position = Array.IndexOf(candidates.Select(item => item.Object.Id).OrderBy(id => id).ToArray(), target.Object.Id) + 1;
      CycleCaption = $"preferred curve {position}/{candidates.Count}: {layer}" + (string.IsNullOrWhiteSpace(name) ? string.Empty : " / " + name);
      Log.Write("vTrim", "Tab hover target={0} candidates={1}; preference retained", target.Object.Id, candidates.Count);
      return true;
    }

    private void EnsurePreferredCandidate(Rhino.Display.RhinoViewport viewport, System.Drawing.Point screenPoint, List<HoverCurveCandidate> candidates)
    {
      if (_preference.PreferredId is not {} id || candidates.Any(item => item.Object.Id == id) ||
          _doc.Objects.FindId(id) is not { Geometry: Curve curve } obj || !obj.IsSelectable(true, false, false, false)) return;
      var cursor = new Point2d(screenPoint.X, screenPoint.Y);
      double radius = PickboxRadiusPixels();
      if (!CurveBboxNearCursor(curve, viewport, cursor, radius)) return;
      var sample = CurveBestScreenPick(curve, viewport, cursor);
      if (sample.Point.IsValid && sample.DistanceSquared.HasValue && sample.DistanceSquared.Value <= radius * radius)
        candidates.Add(new(obj, curve, sample.Point, sample.DistanceSquared.Value));
    }

    public HoverClickCapture LastClick { get; private set; }

    protected override void OnMouseDown(MouseCallbackEventArgs e)
    {
      // Only capture left-click; middle/right are pan/zoom and must not trigger modeLocked.
      try { if (e.MouseButton != Rhino.UI.MouseButton.Left) { base.OnMouseDown(e); return; } } catch { }
      if(e.View is {} view)_doc.Views.ActiveView=view;
      ApplyPendingCycles();

      var shiftDown = ShiftPressed();
      try
      {
        shiftDown = shiftDown || e.ShiftKeyDown;
      }
      catch
      {
      }

      if (_preview.SearchNeedsRefresh && e.View?.ActiveViewport is {} viewport)
      {
        var candidates = PickCurveCandidates(_doc, viewport, e.ViewportPoint);
        EnsurePreferredCandidate(viewport, e.ViewportPoint, candidates);
        var preferred = _preference.PreferredAmong(candidates.Select(item => item.Object.Id));
        var target = candidates.FirstOrDefault(item => item.Object.Id == preferred) ??
          candidates.OrderBy(item => item.DistanceSquared).ThenBy(item => item.Object.Id).FirstOrDefault();
        _preview.SetHover(target?.Object, target?.Curve, target?.Point ?? Point3d.Unset, shiftDown);
        _doc.Views.Redraw();
      }
      else
        _preview.SetExtendMode(shiftDown);
      _preview.SetOverlapMode(ControlPressed());
      ClearPendingOverlap();
      if (!shiftDown && _preview.CurrentOverlapSelection is {} overlap)
        _pendingOverlap = CopyTrimSelection(overlap);

      var trimPlan = shiftDown ? null : _preview.CurrentTrimPlan;
      var extendPlan = shiftDown ? _preview.CurrentExtendPlan : null;

      _pendingClick = new HoverClickCapture
      {
        HasCapture = true,
        ObjectId = _preview.HoverObjectId,
        Point = _preview.HoverPoint,
        ExtendMode = shiftDown,
        HadValidPreview = _preview.HasValidActionPreview && (trimPlan != null || extendPlan != null),
        TrimPlan = trimPlan,
        ExtendPlan = extendPlan,
        PreviewFailure = _preview.CurrentPreviewFailure
      };
      _dragStart=e.ViewportPoint;_dragViewport=e.View?.ActiveViewport.Id??Guid.Empty;_dragging=false;_boxPreviewTick=0;
      e.Cancel=true;
      base.OnMouseDown(e);
    }
    protected override void OnMouseUp(MouseCallbackEventArgs e)
    {
      if(e.MouseButton!=Rhino.UI.MouseButton.Left||_dragStart is not {} start){base.OnMouseUp(e);return;}
      e.Cancel=true;_dragStart=null;
      if(_dragging)
      {
        ClearPendingOverlap();
        if(e.View?.ActiveViewport is {} viewport&&viewport.Id==_dragViewport)
        {
          _preview.SetBox(viewport,TrimBoxRectangle(start,e.ViewportPoint),e.ViewportPoint.X<start.X,_pendingClick.ExtendMode);
          if(_preview.TakeBoxSelection() is {} selection)
          {if(selection.Actions.Count>0)GetBaseClass.PostCustomMessage(selection);else selection.Dispose();}
        }
        _preview.ClearBox();_doc.Views.Redraw();
      }
      else
      {
        if (_preview.SearchNeedsRefresh)
        {
          ClearPendingOverlap();
          LastClick = default;
          base.OnMouseUp(e);
          return;
        }
        LastClick=_pendingClick;
        if (_pendingOverlap is {} overlap)
        { _pendingOverlap = null; GetBaseClass.PostCustomMessage(overlap); }
        else if(LastClick.CanAccept)GetBaseClass.PostCustomMessage(LastClick);
      }
      base.OnMouseUp(e);
    }

    protected override void OnMouseMove(MouseCallbackEventArgs e)
    {
      var view = e.View;
      var viewport = view?.ActiveViewport;
      var vpClient = e.ViewportPoint;
      if (viewport == null)
      {
        base.OnMouseMove(e);
        return;
      }
      if(_dragStart is {} start&&viewport.Id==_dragViewport)
      {
        _dragging|=Math.Abs(vpClient.X-start.X)>=ConfiguredBoxDragThresholdPixels||Math.Abs(vpClient.Y-start.Y)>=ConfiguredBoxDragThresholdPixels;
        if(_dragging)
        {
          e.Cancel=true;
          if(System.Environment.TickCount64-_boxPreviewTick>=ConfiguredBoxPreviewIntervalMilliseconds)
          {_preview.SetBox(viewport,TrimBoxRectangle(start,vpClient),vpClient.X<start.X,_pendingClick.ExtendMode);_boxPreviewTick=System.Environment.TickCount64;_doc.Views.Redraw();}
          base.OnMouseMove(e);return;
        }
      }

      var screenPoint = new System.Drawing.Point(
        (int)Math.Round((double)vpClient.X),
        (int)Math.Round((double)vpClient.Y));
      _hoverViewport = viewport;
      _candidates = PickCurveCandidates(_doc, viewport, screenPoint);
      EnsurePreferredCandidate(viewport, screenPoint, _candidates);
      Guid? preferredId = _preference.PreferredAmong(_candidates.Select(item => item.Object.Id));
      var preferred = _candidates.FirstOrDefault(item => item.Object.Id == preferredId);
      var candidate = preferred ?? _candidates.OrderBy(item => item.DistanceSquared).ThenBy(item => item.Object.Id).FirstOrDefault();
      var hoverObj = candidate?.Object;
      var hoverCurve = candidate?.Curve;
      var hoverPoint = candidate?.Point ?? Point3d.Unset;

      if (preferred == null && !_preview.SearchDrawingChanged && _lastHoverObject != null && _lastHoverCurve != null)
      {
        var viewportPoint = new Point2d(screenPoint.X, screenPoint.Y);
        var previousSample = CurveBestScreenPick(_lastHoverCurve, viewport, viewportPoint);
        var retainRadius = PickboxRadiusPixels();
        var previousInRange = previousSample.Point.IsValid &&
                              previousSample.DistanceSquared.HasValue &&
                              previousSample.DistanceSquared.Value <= retainRadius * retainRadius;
        var pickedDistance = hoverPoint.IsValid
          ? PixelDistanceSquared(viewport, viewportPoint, hoverPoint)
          : null;
        var previousIsPreferred = previousInRange &&
          (hoverObj == null ||
           hoverObj.Id == _lastHoverObject.Id ||
           !pickedDistance.HasValue ||
           previousSample.DistanceSquared!.Value <=
             pickedDistance.Value + ConfiguredHoverCandidateSwitchAdvantageSquaredPixels);

        if (previousIsPreferred)
        {
          hoverObj = _lastHoverObject;
          hoverCurve = _lastHoverCurve;
          hoverPoint = previousSample.Point;
        }
      }

      // Skip redraw when still nothing is hovered — no visual state changed.
      if (hoverObj == null && _lastHoverObjectId == null)
      {
        base.OnMouseMove(e);
        return;
      }

      _lastHoverObjectId = hoverObj?.Id;
      _lastHoverObject = hoverObj;
      _lastHoverCurve = hoverCurve;

      // HoverExtendMode is owned by the shift timer — do not overwrite it here.
      _preview.SetHover(hoverObj, hoverCurve, hoverPoint, _preview.HoverExtendMode);
      _doc.Views.Redraw();

      base.OnMouseMove(e);
    }

    private sealed record HoverCurveCandidate(RhinoObject Object, Curve Curve, Point3d Point, double DistanceSquared);

    private static List<HoverCurveCandidate> PickCurveCandidates(
      RhinoDoc doc,
      Rhino.Display.RhinoViewport viewport,
      System.Drawing.Point screenPoint)
    {
      var candidates = new List<HoverCurveCandidate>();

      var view = viewport.ParentView;
      if (view == null ||
          !viewport.GetFrustumLine(screenPoint.X, screenPoint.Y, out var pickLine))
        return candidates;

      using var pickContext = new PickContext
      {
        View = view,
        PickLine = pickLine,
        PickStyle = PickStyle.PointPick,
        PickMode = PickMode.Wireframe,
        PickGroupsEnabled = false,
        SubObjectSelectionEnabled = false
      };
      pickContext.SetPickTransform(viewport.GetPickTransform(screenPoint));
      pickContext.UpdateClippingPlanes();

      var picked = doc.Objects.PickObjects(pickContext);
      if (picked == null)
        return candidates;

      var cursorPoint = new Point2d(screenPoint.X, screenPoint.Y);
      double radius = PickboxRadiusPixels();
      try
      {
      foreach (var objRef in picked)
      {
        var obj = objRef.Object();
        if (obj?.Geometry is not Curve curve || obj.IsReference || !obj.IsSelectable(true, false, false, false) || candidates.Any(item => item.Object.Id == obj.Id))
          continue;

        var sample = CurveBestScreenPick(curve, viewport, cursorPoint);
        var point = sample.Point;
        var distanceSquared = sample.DistanceSquared;

        var selectionPoint = objRef.SelectionPoint();
        var selectionDistanceSquared = selectionPoint.IsValid
          ? PixelDistanceSquared(viewport, cursorPoint, selectionPoint)
          : null;
        if (selectionDistanceSquared.HasValue &&
            (!distanceSquared.HasValue || selectionDistanceSquared.Value < distanceSquared.Value))
        {
          point = selectionPoint;
          distanceSquared = selectionDistanceSquared;
        }

        if (!point.IsValid || !distanceSquared.HasValue ||
            distanceSquared.Value > radius * radius)
          continue;

        candidates.Add(new(obj, curve, point, distanceSquared.Value));
      }
      }
      finally { foreach (var objRef in picked) objRef.Dispose(); }
      return candidates;
    }

    private static double PickboxRadiusPixels()
    {
      try
      {
        return Math.Max(
          ConfiguredMinimumHoverPickRadiusPixels,
          Rhino.ApplicationSettings.ModelAidSettings.MousePickboxRadius +
            ConfiguredHoverPickRadiusPaddingPixels);
      }
      catch
      {
        return ConfiguredMinimumHoverPickRadiusPixels;
      }
    }
  }

  private readonly struct ScreenPickSample
  {
    public Point3d Point { get; init; }
    public double? DistanceSquared { get; init; }
  }

  private static ScreenPickSample CurveBestScreenPick(Curve curve, Rhino.Display.RhinoViewport viewport, RhinoPoint2d vpPoint)
  {
    var lineSample = LineBestScreenPick(curve, viewport, vpPoint);
    if (lineSample.Point.IsValid && lineSample.DistanceSquared.HasValue)
      return lineSample;

    if (!TryGetDomain(curve, out var d0, out var d1) || Math.Abs(d1 - d0) <= 1.0e-12)
      return default;

    var parameters = new List<double>();
    try
    {
      var div = curve.DivideByCount(ConfiguredHoverCurveSampleCount, true);
      if (div != null)
        parameters.AddRange(div.Select(v => (double)v));
    }
    catch
    {
    }

    if (parameters.Count == 0)
    {
      for (var i = 0; i <= ConfiguredHoverCurveSampleCount; i++)
      {
        var t = d0 + ((d1 - d0) * (i / (double)ConfiguredHoverCurveSampleCount));
        parameters.Add(t);
      }
    }

    var bestT = d0;
    double? bestD2 = null;

    foreach (var t in parameters)
    {
      var pt = curve.PointAt(t);
      var d2 = PixelDistanceSquared(viewport, vpPoint, pt);
      if (!d2.HasValue)
        continue;

      if (!bestD2.HasValue || d2.Value < bestD2.Value)
      {
        bestD2 = d2.Value;
        bestT = t;
      }
    }

    if (!bestD2.HasValue)
      return default;

    var idx = parameters.FindIndex(v => Math.Abs(v - bestT) <= 1.0e-15);
    if (idx < 0)
      idx = 0;

    var left = parameters[Math.Max(0, idx - 1)];
    var right = parameters[Math.Min(parameters.Count - 1, idx + 1)];
    if (right <= left)
    {
      left = Math.Max(d0, bestT - ((d1 - d0) / HoverCurveFallbackSpanDivisor));
      right = Math.Min(d1, bestT + ((d1 - d0) / HoverCurveFallbackSpanDivisor));
    }

    for (var i = 0; i < ConfiguredHoverCurveRefinementIterations; i++)
    {
      var t1 = left + ((right - left) / 3.0);
      var t2 = right - ((right - left) / 3.0);

      var p1 = curve.PointAt(t1);
      var p2 = curve.PointAt(t2);
      var d21 = PixelDistanceSquared(viewport, vpPoint, p1);
      var d22 = PixelDistanceSquared(viewport, vpPoint, p2);
      if (!d21.HasValue || !d22.HasValue)
        break;

      if (d21.Value <= d22.Value)
      {
        right = t2;
        if (d21.Value < bestD2.Value)
        {
          bestD2 = d21.Value;
          bestT = t1;
        }
      }
      else
      {
        left = t1;
        if (d22.Value < bestD2.Value)
        {
          bestD2 = d22.Value;
          bestT = t2;
        }
      }
    }

    return new ScreenPickSample
    {
      Point = curve.PointAt(bestT),
      DistanceSquared = bestD2
    };
  }

  private static ScreenPickSample LineBestScreenPick(Curve curve, Rhino.Display.RhinoViewport viewport, RhinoPoint2d vpPoint)
  {
    var (start, end) = LineEndpoints(curve);
    if (!start.HasValue || !end.HasValue)
      return default;

    RhinoPoint2d c0;
    RhinoPoint2d c1;
    try
    {
      c0 = viewport.WorldToClient(start.Value);
      c1 = viewport.WorldToClient(end.Value);
    }
    catch
    {
      return default;
    }

    var x0 = (double)c0.X;
    var y0 = (double)c0.Y;
    var x1 = (double)c1.X;
    var y1 = (double)c1.Y;
    var px = vpPoint.X;
    var py = vpPoint.Y;

    var vx = x1 - x0;
    var vy = y1 - y0;
    var denom = (vx * vx) + (vy * vy);
    var t = denom <= 1.0e-12
      ? 0.0
      : Math.Max(0.0, Math.Min(1.0, (((px - x0) * vx) + ((py - y0) * vy)) / denom));

    var cx = x0 + (vx * t);
    var cy = y0 + (vy * t);
    var dx = cx - px;
    var dy = cy - py;
    var d2 = (dx * dx) + (dy * dy);

    var bestPoint = start.Value + ((end.Value - start.Value) * t);
    return new ScreenPickSample
    {
      Point = bestPoint,
      DistanceSquared = d2
    };
  }

  /// <summary>
  /// Returns true if the curve's world bounding box projects to a screen region
  /// that overlaps the cursor position within <paramref name="marginPx"/> pixels.
  /// Conservative: passes curves that cannot be cheaply ruled out.
  /// </summary>
  private static bool CurveBboxNearCursor(Curve curve, Rhino.Display.RhinoViewport viewport, RhinoPoint2d vpPoint, double marginPx)
  {
    BoundingBox bbox;
    try { bbox = curve.GetBoundingBox(false); }
    catch { return true; }
    if (!bbox.IsValid)
      return true;

    var minX = double.MaxValue;
    var minY = double.MaxValue;
    var maxX = double.MinValue;
    var maxY = double.MinValue;

    foreach (var corner in bbox.GetCorners())
    {
      try
      {
        var sc = viewport.WorldToClient(corner);
        if (sc.X < minX) minX = sc.X;
        if (sc.Y < minY) minY = sc.Y;
        if (sc.X > maxX) maxX = sc.X;
        if (sc.Y > maxY) maxY = sc.Y;
      }
      catch { return true; }
    }

    return vpPoint.X >= minX - marginPx && vpPoint.X <= maxX + marginPx
        && vpPoint.Y >= minY - marginPx && vpPoint.Y <= maxY + marginPx;
  }

  private static (Point3d? Start, Point3d? End) LineEndpoints(Curve curve)
  {
    if (curve is LineCurve lineCurve)
    {
      var line = lineCurve.Line;
      return (line.From, line.To);
    }

    try
    {
      if (curve.IsLinear(RhinoDoc.ActiveDoc?.ModelAbsoluteTolerance ?? 1.0e-6))
        return (curve.PointAtStart, curve.PointAtEnd);
    }
    catch
    {
    }

    return (null, null);
  }

  private static double? PixelDistanceSquared(Rhino.Display.RhinoViewport viewport, RhinoPoint2d vpPoint, Point3d worldPoint)
  {
    try
    {
      var client = viewport.WorldToClient(worldPoint);
      var dx = client.X - vpPoint.X;
      var dy = client.Y - vpPoint.Y;
      return (dx * dx) + (dy * dy);
    }
    catch
    {
      return null;
    }
  }

  private static IEnumerable<(RhinoObject Obj, Curve Curve)> EnumerateDocCurves(RhinoDoc doc)
  {
    var settings = new ObjectEnumeratorSettings
    {
      IncludeLights = false,
      IncludeGrips = false,
      IncludePhantoms = false,
      NormalObjects = true,
      LockedObjects = false,
      HiddenObjects = false
    };

    foreach (var obj in doc.Objects.GetObjectList(settings))
    {
      if (obj == null || obj.ObjectType != ObjectType.Curve)
        continue;

      if (obj.Geometry is not Curve curve)
        continue;

      yield return (obj, curve);
    }
  }

  private static List<Curve> ResolveCuttersForTarget(
    RhinoDoc doc,
    RhinoObject targetObj,
    Curve targetCurve,
    Point3d pickPoint,
    bool autoMode,
    IReadOnlyList<Guid> cutterIds,
    AutoPreviewSearch? search)
  {
    if (autoMode)
      return FindAutoCutters(targetCurve, pickPoint, search?.Contacts(targetObj.Id, targetCurve) ??
        ReadAutoCutterContacts(doc, targetObj.Id, targetCurve, EnumerateDocCurves(doc),
          AllowViewProjection(doc, autoMode: true) ? ActiveViewPlane(doc) : null));

    var cutters = new List<Curve>();
    foreach (var id in cutterIds)
    {
      if (id == Guid.Empty || id == targetObj.Id)
        continue;

      var obj = doc.Objects.FindId(id);
      if (obj?.Geometry is not Curve curve)
        continue;

      cutters.Add(curve);
    }

    return cutters;
  }

  private static List<double> UniqueParams(IEnumerable<double> values, double tolerance)
  {
    var sorted = values.OrderBy(v => v).ToList();
    var unique = new List<double>();
    foreach (var v in sorted)
    {
      if (unique.Count == 0 || Math.Abs(v - unique[^1]) > tolerance)
        unique.Add(v);
    }

    return unique;
  }

  private static bool AllowViewProjection(RhinoDoc doc, bool autoMode)
  {
    var viewport = doc.Views.ActiveView?.ActiveViewport;
    return !autoMode || (viewport != null && viewport.IsParallelProjection && viewport.IsPlanView);
  }

  private static Plane? ActiveViewPlane(RhinoDoc doc)
  {
    try
    {
      var viewport = doc.Views.ActiveView?.ActiveViewport;
      if (viewport == null)
        return null;

      var x = viewport.CameraX;
      var y = viewport.CameraY;
      if (x.IsTiny() || y.IsTiny() || !x.Unitize() || !y.Unitize())
        return null;

      var plane = new Plane(viewport.CameraLocation, x, y);
      return plane.IsValid ? plane : null;
    }
    catch
    {
      return null;
    }
  }

  private static Curve? ProjectCurveToPlane(Curve curve, Plane? plane)
  {
    if (plane == null)
      return null;

    try
    {
      // Project the NURBS form so intersection parameters can be mapped back exactly.
      var projected = curve.ToNurbsCurve();
      if (projected != null && projected.Transform(Transform.PlanarProjection(plane.Value)))
        return projected;
      projected?.Dispose();
      return null;
    }
    catch
    {
      return null;
    }
  }

  private static bool TryGetDomain(Curve curve, out double d0, out double d1)
  {
    d0 = 0.0;
    d1 = 0.0;

    try
    {
      var domain = curve.Domain;
      d0 = domain.T0;
      d1 = domain.T1;
      return true;
    }
    catch
    {
      return false;
    }
  }

  private static double StrictCurveContactTolerance(RhinoDoc doc, Curve curveA, Curve curveB)
  {
    var documentTolerance = Math.Max(RhinoMath.ZeroTolerance, doc.ModelAbsoluteTolerance);
    var shortestLength = double.PositiveInfinity;

    foreach (var curve in new[] { curveA, curveB })
    {
      try
      {
        var length = curve.GetLength();
        if (double.IsFinite(length) && length > RhinoMath.ZeroTolerance)
          shortestLength = Math.Min(shortestLength, length);
      }
      catch
      {
      }
    }

    if (!double.IsFinite(shortestLength))
      return documentTolerance;

    var scaleTolerance = Math.Max(RhinoMath.ZeroTolerance, shortestLength * 1.0e-6);
    return Math.Min(documentTolerance, scaleTolerance);
  }

  private static List<double> CollectInteriorCurveCurveParams(
    Curve curveA,
    Curve curveB,
    double d0,
    double d1,
    double endTol,
    RhinoDoc doc,
    bool includeEndpoints = false,
    double? intersectionTolerance = null)
  {
    var result = new List<double>();
    var tolerance = Math.Max(
      RhinoMath.ZeroTolerance,
      intersectionTolerance ?? doc.ModelAbsoluteTolerance);
    var events = Rhino.Geometry.Intersect.Intersection.CurveCurve(
      curveA,
      curveB,
      tolerance,
      tolerance);
    if (events == null)
      return result;

    var isClosed = curveA.IsClosed;
    var endpointTolerance = tolerance;

    void AddParameter(double parameter)
    {
      if (isClosed)
      {
        if (parameter < d0 - endTol || parameter > d1 + endTol)
          return;

        result.Add(parameter >= d1 - endTol ? d0 : Math.Max(d0, parameter));
        return;
      }

      if (includeEndpoints)
      {
        if (parameter >= d0 - endTol && parameter <= d1 + endTol)
          result.Add(Math.Max(d0, Math.Min(d1, parameter)));
        return;
      }

      Point3d point;
      try
      {
        point = curveA.PointAt(parameter);
      }
      catch
      {
        return;
      }

      if (point.DistanceTo(curveA.PointAtStart) <= endpointTolerance ||
          point.DistanceTo(curveA.PointAtEnd) <= endpointTolerance)
        return;

      if (parameter > d0 + endTol && parameter < d1 - endTol)
        result.Add(parameter);
    }

    foreach (var ev in events)
    {
      if (ev.IsPoint)
      {
        AddParameter(ev.ParameterA);
      }
      else if (ev.IsOverlap)
      {
        AddParameter(ev.OverlapA.T0);
        AddParameter(ev.OverlapA.T1);
      }
    }

    return result;
  }

  private static List<double> CollectCurveContactParams(
    RhinoDoc doc,
    Curve targetCurve,
    Curve cutterCurve,
    double d0,
    double d1,
    double endTol,
    bool includeTargetEndpoints = false)
  {
    double strictTolerance = StrictCurveContactTolerance(doc, targetCurve, cutterCurve);
    var parameters = CollectInteriorCurveCurveParams(
      targetCurve,
      cutterCurve,
      d0,
      d1,
      endTol,
      doc,
      includeTargetEndpoints,
      strictTolerance);

    double contactTolerance = Math.Max(RhinoMath.ZeroTolerance, doc.ModelAbsoluteTolerance);
    if (parameters.Count == 0 && strictTolerance < contactTolerance)
    {
      var approximate = CollectInteriorCurveCurveParams(
        targetCurve, cutterCurve, d0, d1, endTol, doc,
        includeTargetEndpoints, contactTolerance);
      foreach (double parameter in approximate)
      {
        var targetPoint = targetCurve.PointAt(parameter);
        if (!cutterCurve.ClosestPoint(targetPoint, out double cutterParameter))
          continue;
        double gap = targetPoint.DistanceTo(cutterCurve.PointAt(cutterParameter));
        if (gap > contactTolerance)
          continue;
        var targetTangent = targetCurve.TangentAt(parameter);
        var cutterTangent = cutterCurve.TangentAt(cutterParameter);
        if (!targetTangent.Unitize() || !cutterTangent.Unitize())
          continue;
        double angle = Vector3d.VectorAngle(targetTangent, cutterTangent);
        angle = Math.Min(angle, Math.PI - angle);
        if (gap <= strictTolerance ||
            angle >= RhinoMath.ToRadians(ConfiguredMinApproximateCrossingAngleDegrees))
          parameters.Add(parameter);
      }
    }
    double tangentTolerance = RhinoMath.ToRadians(2.0);
    foreach (var endpoint in new[]
    {
      (Point: cutterCurve.PointAtStart, Tangent: cutterCurve.TangentAtStart),
      (Point: cutterCurve.PointAtEnd, Tangent: cutterCurve.TangentAtEnd),
    })
    {
      if (!targetCurve.ClosestPoint(endpoint.Point, out double targetParameter))
        continue;
      Point3d targetPoint = targetCurve.PointAt(targetParameter);
      if (targetPoint.DistanceTo(endpoint.Point) > contactTolerance)
        continue;

      if (!includeTargetEndpoints && !targetCurve.IsClosed &&
          (targetPoint.DistanceTo(targetCurve.PointAtStart) <= contactTolerance ||
           targetPoint.DistanceTo(targetCurve.PointAtEnd) <= contactTolerance))
        continue;

      Vector3d cutterTangent = endpoint.Tangent;
      Vector3d targetTangent = targetCurve.TangentAt(targetParameter);
      if (!cutterTangent.Unitize() || !targetTangent.Unitize())
        continue;
      double angle = Vector3d.VectorAngle(cutterTangent, targetTangent);
      angle = Math.Min(angle, Math.PI - angle);
      if (angle > tangentTolerance)
        continue;

      parameters.Add(targetParameter >= d1 - endTol ? d0 : targetParameter);
    }

    return UniqueParams(parameters, Math.Max(1.0e-9, Math.Abs(d1 - d0) * 1.0e-8));
  }

  private static double? NearestPickDistanceForParams(Curve targetCurve, Point3d pickPoint, IEnumerable<double> parameters)
  {
    double? best = null;
    foreach (var t in parameters)
    {
      try
      {
        var pt = targetCurve.PointAt(t);
        var d = pt.DistanceTo(pickPoint);
        if (!best.HasValue || d < best.Value)
          best = d;
      }
      catch
      {
      }
    }

    return best;
  }

  private static List<double> CollectViewContactParams(
    RhinoDoc doc,
    Curve targetCurve,
    Curve cutterCurve,
    double d0,
    double d1,
    double endTol,
    Plane? viewPlane,
    bool includeTargetEndpoints = false)
  {
    var worldParams = CollectCurveContactParams(
      doc, targetCurve, cutterCurve, d0, d1, endTol, includeTargetEndpoints);

    var viewParams = new List<double>();
    using var targetProj = ProjectCurveToPlane(targetCurve, viewPlane);
    using var cutterProj = ProjectCurveToPlane(cutterCurve, viewPlane);
    if (targetProj != null && cutterProj != null && TryGetDomain(targetProj, out var p0, out var p1))
    {
      var projEndTol = Math.Max(1.0e-9, Math.Abs(p1 - p0) * 1.0e-9);
      var projRaw = CollectCurveContactParams(
        doc, targetProj, cutterProj, p0, p1, projEndTol, includeTargetEndpoints);

      foreach (var tp in projRaw)
      {
        if (!targetCurve.GetCurveParameterFromNurbsFormParameter(tp, out double tOrig))
          continue;

        if (targetCurve.IsClosed)
        {
          if (tOrig >= d0 - endTol && tOrig <= d1 + endTol)
            viewParams.Add(tOrig >= d1 - endTol ? d0 : Math.Max(d0, tOrig));
        }
        else if (includeTargetEndpoints && tOrig >= d0 - endTol && tOrig <= d1 + endTol)
        {
          viewParams.Add(Math.Max(d0, Math.Min(d1, tOrig)));
        }
        else if (tOrig > d0 + endTol && tOrig < d1 - endTol)
        {
          viewParams.Add(tOrig);
        }
      }
    }

    return UniqueParams(worldParams.Concat(viewParams), Math.Max(1.0e-9, Math.Abs(d1 - d0) * 1.0e-8));
  }

  private static List<double> CollectSplitParameters(
    RhinoDoc doc,
    Curve targetCurve,
    IReadOnlyList<Curve> cutterCurves,
    bool allowViewProjection)
  {
    if (!TryGetDomain(targetCurve, out var d0, out var d1))
      return new List<double>();

    var endTol = Math.Max(1.0e-9, Math.Abs(d1 - d0) * 1.0e-9);
    var viewPlane = allowViewProjection ? ActiveViewPlane(doc) : null;

    var parameters = new List<double>();
    foreach (var cutter in cutterCurves)
    {
      parameters.AddRange(allowViewProjection
        ? CollectViewContactParams(doc, targetCurve, cutter, d0, d1, endTol, viewPlane)
        : CollectCurveContactParams(
          doc, targetCurve, cutter, d0, d1, endTol));
    }

    if (parameters.Count == 0)
      return new List<double>();

    return UniqueParams(parameters, Math.Max(1.0e-9, Math.Abs(d1 - d0) * 1.0e-8));
  }

  private static List<double> SanitizeSplitParameters(Curve targetCurve, IReadOnlyList<double> splitParameters)
  {
    if (!TryGetDomain(targetCurve, out var d0, out var d1))
      return new List<double>();

    var boundaryTol = Math.Max(1.0e-9, Math.Abs(d1 - d0) * 1.0e-9);
    if (targetCurve.IsClosed)
    {
      var closed = splitParameters
        .Where(t => t >= d0 - boundaryTol && t <= d1 + boundaryTol)
        .Select(t => t >= d1 - boundaryTol ? d0 : Math.Max(d0, t));
      return UniqueParams(closed, Math.Max(1.0e-9, Math.Abs(d1 - d0) * 1.0e-8));
    }

    var valid = splitParameters.Where(t => t > d0 + boundaryTol && t < d1 - boundaryTol);
    return UniqueParams(valid, Math.Max(1.0e-9, Math.Abs(d1 - d0) * 1.0e-8));
  }

  private static List<double> CollectPreparedSplitParameters(
    RhinoDoc doc,
    Curve targetCurve,
    IReadOnlyList<Curve> cutterCurves,
    bool allowViewProjection,
    out Curve workingCurve)
  {
    workingCurve = targetCurve;

    if (!targetCurve.IsClosed)
    {
      return SanitizeSplitParameters(
        targetCurve,
        CollectSplitParameters(doc, targetCurve, cutterCurves, allowViewProjection));
    }

    var initial = SanitizeSplitParameters(
      targetCurve,
      CollectSplitParameters(doc, targetCurve, cutterCurves, allowViewProjection));
    if (initial.Count < 2 || !TryGetDomain(targetCurve, out var d0, out var d1))
      return initial;

    var period = d1 - d0;
    if (period <= RhinoMath.ZeroTolerance)
      return initial;

    var contacts = initial
      .Select(t => t >= d1 ? d0 : Math.Max(d0, Math.Min(d1, t)))
      .OrderBy(t => t)
      .ToList();
    var seamCandidates = new List<(double Gap, double Parameter)>();
    for (var i = 0; i < contacts.Count; i++)
    {
      var start = contacts[i];
      var end = i + 1 < contacts.Count ? contacts[i + 1] : contacts[0] + period;
      var gap = end - start;
      if (gap <= RhinoMath.ZeroTolerance)
        continue;

      var parameter = start + (gap * 0.5);
      while (parameter >= d1)
        parameter -= period;
      seamCandidates.Add((gap, parameter));
    }

    Curve? bestCurve = null;
    var bestSplit = new List<double>();
    foreach (var candidate in seamCandidates.OrderByDescending(item => item.Gap))
    {
      var reseamed = targetCurve.DuplicateCurve();
      if (reseamed == null || !reseamed.ChangeClosedCurveSeam(candidate.Parameter))
        continue;

      var split = SanitizeSplitParameters(
        reseamed,
        CollectSplitParameters(doc, reseamed, cutterCurves, allowViewProjection));
      if (split.Count > bestSplit.Count)
      {
        bestCurve = reseamed;
        bestSplit = split;
      }

      if (split.Count >= initial.Count)
        break;
    }

    if (bestCurve != null && bestSplit.Count >= 2)
    {
      workingCurve = bestCurve;
      return bestSplit;
    }

    return initial;
  }

  private static int ClosestPieceIndex(IReadOnlyList<Curve> pieces, Point3d pickPoint)
  {
    var bestIndex = -1;
    var bestD2 = double.MaxValue;

    for (var i = 0; i < pieces.Count; i++)
    {
      var piece = pieces[i];
      if (piece == null)
        continue;

      if (!piece.ClosestPoint(pickPoint, out var t))
        continue;

      var cp = piece.PointAt(t);
      var d2 = cp.DistanceToSquared(pickPoint);
      if (d2 < bestD2)
      {
        bestD2 = d2;
        bestIndex = i;
      }
    }

    return bestIndex;
  }

  private static Curve? TrimOpenCurveFromEnd(Curve targetCurve, Point3d pickPoint, IReadOnlyList<double> splitParameters)
  {
    if (targetCurve == null || targetCurve.IsClosed || splitParameters.Count == 0)
      return null;

    if (!targetCurve.ClosestPoint(pickPoint, out var tPick))
      return null;

    var domain = targetCurve.Domain;
    var d0 = domain.T0;
    var d1 = domain.T1;
    var tFirst = splitParameters.Min();
    var tLast = splitParameters.Max();
    if (tPick <= tFirst)
    {
      try
      {
        return targetCurve.Trim(new Interval(tFirst, d1));
      }
      catch
      {
        return null;
      }
    }

    if (tPick >= tLast)
    {
      try
      {
        return targetCurve.Trim(new Interval(d0, tLast));
      }
      catch
      {
        return null;
      }
    }

    return null;
  }

  private static Curve? TrimOpenCurveFromEndRemovedPiece(Curve targetCurve, Point3d pickPoint, IReadOnlyList<double> splitParameters)
  {
    if (targetCurve == null || targetCurve.IsClosed || splitParameters.Count == 0)
      return null;

    if (!targetCurve.ClosestPoint(pickPoint, out var tPick))
      return null;

    var domain = targetCurve.Domain;
    var d0 = domain.T0;
    var d1 = domain.T1;
    var tFirst = splitParameters.Min();
    var tLast = splitParameters.Max();
    if (tPick <= tFirst)
    {
      try
      {
        return targetCurve.Trim(new Interval(d0, tFirst));
      }
      catch
      {
        return null;
      }
    }

    if (tPick >= tLast)
    {
      try
      {
        return targetCurve.Trim(new Interval(tLast, d1));
      }
      catch
      {
        return null;
      }
    }

    return null;
  }

  private static double? TryGetCurveLength(Curve curve)
  {
    try
    {
      return curve.GetLength();
    }
    catch
    {
      return null;
    }
  }

  private static Curve? ExtendCurveToCuttersFromPick(
    RhinoDoc doc,
    Curve targetCurve,
    Point3d pickPoint,
    IReadOnlyList<Curve> cutterCurves,
    bool extendAsLine)
  {
    if (cutterCurves == null || cutterCurves.Count == 0)
      return null;

    if (!TryGetExtendAnchorAndDirection(targetCurve, pickPoint, out var movingEnd, out _, out _))
      return null;

    var style = extendAsLine ? CurveExtensionStyle.Line : CurveExtensionStyle.Smooth;
    var ends = movingEnd == CurveEnd.Start
      ? new[] { CurveEnd.Start, CurveEnd.End }
      : new[] { CurveEnd.End, CurveEnd.Start };

    var sourceLength = TryGetCurveLength(targetCurve);
    var minGain = Math.Max(doc.ModelAbsoluteTolerance, 1.0e-8);

    foreach (var end in ends)
    {
      try
      {
        var candidate = targetCurve.Extend(end, style, cutterCurves.ToArray());
        if (candidate == null)
          continue;

        if (sourceLength.HasValue)
        {
          var candidateLength = TryGetCurveLength(candidate);
          if (candidateLength.HasValue && candidateLength.Value <= sourceLength.Value + minGain)
            continue;
        }

        return candidate;
      }
      catch
      {
      }
    }

    return null;
  }

  private static bool TryBuildTrimPlan(
    RhinoDoc doc,
    Curve targetCurve,
    Point3d pickPoint,
    IReadOnlyList<Curve> cutterCurves,
    bool allowViewProjection,
    bool allowBoundaryExtend,
    bool extendAsLine,
    bool joinAfterTrim,
    out TrimPlan? plan,
    out string failure,
    PreparedTrim? prepared = null)
  {
    plan = null;
    failure = string.Empty;

    var workingCurve = prepared?.Working ?? targetCurve;
    var split = prepared?.Parameters ?? CollectPreparedSplitParameters(
      doc,
      targetCurve,
      cutterCurves,
      allowViewProjection,
      out workingCurve);

    if (split.Count == 0 && allowBoundaryExtend)
    {
      var extended = ExtendCurveToCuttersFromPick(doc, workingCurve, pickPoint, cutterCurves, extendAsLine);
      if (extended != null)
      {
        split = CollectPreparedSplitParameters(
          doc,
          extended,
          cutterCurves,
          allowViewProjection,
          out workingCurve);
      }
    }

    if (split.Count == 0)
    {
      failure = "no valid trim intersections";
      return false;
    }

    var direct = TrimOpenCurveFromEnd(workingCurve, pickPoint, split);
    if (direct != null)
    {
      var removed = TrimOpenCurveFromEndRemovedPiece(workingCurve, pickPoint, split);
      if (removed == null)
      {
        failure = "could not resolve removed end segment";
        return false;
      }

      try
      {
        if (!direct.IsValid || direct.GetLength() <= doc.ModelAbsoluteTolerance)
        {
          failure = "trim result is too short or invalid";
          return false;
        }
      }
      catch
      {
        failure = "trim result could not be measured";
        return false;
      }

      plan = new TrimPlan
      {
        RemovedPiece = removed,
        Output = new List<Curve> { direct }
      };
      return true;
    }

    Curve[]? pieces = SplitTargetCurve(doc, workingCurve, split);

    if (pieces == null || pieces.Length < 2)
    {
      failure = "target could not be split";
      return false;
    }

    var removeIndex = ClosestPieceIndex(pieces, pickPoint);
    if (removeIndex < 0 || pieces[removeIndex] == null)
    {
      failure = "clicked segment could not be resolved";
      return false;
    }

    var keep = new List<Curve>();
    foreach (var (piece, index) in pieces.Select((piece, index) => (piece, index)))
    {
      if (index == removeIndex || piece == null)
        continue;

      try
      {
        if (piece.IsValid && piece.GetLength() > doc.ModelAbsoluteTolerance)
          keep.Add(piece);
      }
      catch
      {
      }
    }

    if (keep.Count == 0)
    {
      failure = "trim would remove the entire curve";
      return false;
    }

    var output = new List<Curve>(keep);
    if (joinAfterTrim)
    {
      try
      {
        var joined = Curve.JoinCurves(keep, doc.ModelAbsoluteTolerance);
        if (joined != null && joined.Length > 0)
          output = joined.Where(curve => curve != null && curve.IsValid).ToList();
      }
      catch
      {
      }
    }

    if (output.Count == 0)
    {
      failure = "trim output is invalid";
      return false;
    }

    plan = new TrimPlan
    {
      RemovedPiece = pieces[removeIndex],
      Output = output
    };
    return true;
  }

  private static Curve[]? SplitTargetCurve(
    RhinoDoc doc, Curve curve, IReadOnlyList<double> splitParameters)
  {
    try
    {
      var direct = curve.Split(splitParameters);
      if (direct != null && direct.Length >= 2)
        return direct;
    }
    catch
    {
    }

    if (!curve.IsClosed || !TryGetDomain(curve, out var d0, out var d1))
      return null;

    var parameters = SanitizeSplitParameters(curve, splitParameters);
    if (parameters.Count < 2)
      return null;

    var pieces = new List<Curve>();
    double parameterTolerance = Math.Max(1.0e-9, Math.Abs(d1 - d0) * 1.0e-9);
    for (int i = 0; i < parameters.Count; i++)
    {
      double start = parameters[i];
      double end = parameters[(i + 1) % parameters.Count];
      var reseamed = curve.DuplicateCurve();
      if (reseamed == null || !reseamed.ChangeClosedCurveSeam(start))
        continue;

      Point3d endPoint = curve.PointAt(end);
      if (!reseamed.ClosestPoint(endPoint, out double reseamedEnd))
        continue;
      var domain = reseamed.Domain;
      if (reseamedEnd <= domain.T0 + parameterTolerance)
        reseamedEnd = domain.T1;
      var piece = reseamed.Trim(domain.T0, reseamedEnd);
      if (piece == null || !piece.IsValid ||
          piece.GetLength() <= doc.ModelAbsoluteTolerance)
        continue;
      pieces.Add(piece);
    }

    return pieces.Count >= 2 ? pieces.ToArray() : null;
  }

  private static bool TrimCurveObject(
    RhinoDoc doc,
    RhinoObject targetObj,
    TrimPlan? plan,
    out ActionRecord? actionRecord)
  {
    actionRecord = null;

    if (plan == null)
    {
      const string failure = "no valid preview plan was captured";
      RhinoApp.WriteLine($"vTrim: {failure}.");
      Log.Write("vTrim", "trim rejected target={0} reason={1}", targetObj.Id, failure);
      return false;
    }

    if (!TryCaptureCurveSnapshot(doc, targetObj.Id, out var beforeTarget) || beforeTarget == null)
    {
      RhinoApp.WriteLine("vTrim: failed to capture target state.");
      Log.Write("vTrim", "trim rejected target={0} reason=snapshot failed", targetObj.Id);
      return false;
    }

    var attr = targetObj.Attributes.Duplicate();
    if (plan.Output.Count == 0)
    {
      uint serial = targetObj.RuntimeSerialNumber;
      if (!doc.Objects.Delete(targetObj.Id, true)) return false;
      actionRecord = new ActionRecord { BeforeTarget = beforeTarget, AfterTarget = null, DeletedTargetSerial = serial };
      Log.Write("vTrim", "trim applied target={0} output=0; coincident section covered entire curve", targetObj.Id);
      return true;
    }
    if (!doc.Objects.Replace(targetObj.Id, plan.Output[0]))
    {
      RhinoApp.WriteLine("vTrim: failed to replace target curve.");
      Log.Write("vTrim", "trim apply failed target={0} reason=replace failed", targetObj.Id);
      return false;
    }

    var addedIds = new List<Guid>();
    for (var i = 1; i < plan.Output.Count; i++)
    {
      var id = doc.Objects.AddCurve(plan.Output[i], attr);
      if (id != Guid.Empty)
        addedIds.Add(id);
    }

    actionRecord = BuildActionRecord(doc, beforeTarget, targetObj.Id, addedIds);
    Log.Write(
      "vTrim",
      "trim applied target={0} output={1} added={2}",
      targetObj.Id,
      plan.Output.Count,
      addedIds.Count);

    return true;
  }

  private static List<AutoCutterContact> ReadAutoCutterContacts(RhinoDoc doc, Guid targetId, Curve targetCurve,
    IEnumerable<(RhinoObject Obj, Curve Curve)> candidates, Plane? viewPlane)
  {
    var contacts = new List<AutoCutterContact>();
    if (!TryGetDomain(targetCurve, out var d0, out var d1))
      return contacts;

    var endTol = Math.Max(1.0e-9, Math.Abs(d1 - d0) * 1.0e-9);
    foreach (var (obj, curve) in candidates)
    {
      if (obj.Id == targetId)
        continue;

      var paramsForCurve = viewPlane.HasValue
        ? CollectViewContactParams(doc, targetCurve, curve, d0, d1, endTol, viewPlane,
          includeTargetEndpoints: true)
        : CollectCurveContactParams(doc, targetCurve, curve, d0, d1, endTol,
          includeTargetEndpoints: true);
      if (paramsForCurve.Count > 0) contacts.Add(new AutoCutterContact(curve, paramsForCurve));
    }
    return contacts;
  }

  private static List<Curve> FindAutoCutters(Curve targetCurve, Point3d pickPoint, IReadOnlyList<AutoCutterContact> intersections)
  {
    if (!TryGetDomain(targetCurve, out var d0, out var d1))
      return new List<Curve>();
    var endTol = Math.Max(1.0e-9, Math.Abs(d1 - d0) * 1.0e-9);
    var ranked = new List<(double Distance, Curve Curve, List<double> Parameters)>();
    foreach (var contact in intersections)
    {
      var nearest = NearestPickDistanceForParams(targetCurve, pickPoint, contact.Parameters);
      if (!nearest.HasValue)
        continue;

      ranked.Add((nearest.Value, contact.Curve, contact.Parameters));
    }

    if (!targetCurve.ClosestPoint(pickPoint, out double pickParameter))
      return ranked.OrderBy(r => r.Distance).Select(r => r.Curve).Take(2).ToList();

    if (!targetCurve.IsClosed)
    {
      // An interior removal needs a boundary on each side along the target, not
      // just the single intersection closest in world space.
      var openContacts = ranked.SelectMany(item => item.Parameters
        .Where(parameter => parameter > d0 + endTol && parameter < d1 - endTol)
        .Select(parameter => (item.Curve, Parameter: parameter))).ToList();
      var preceding = openContacts.Where(contact => contact.Parameter <= pickParameter)
        .OrderByDescending(contact => contact.Parameter).FirstOrDefault();
      var following = openContacts.Where(contact => contact.Parameter > pickParameter)
        .OrderBy(contact => contact.Parameter).FirstOrDefault();
      var openCutters = new List<Curve>();
      if (preceding.Curve != null)
        openCutters.Add(preceding.Curve);
      if (following.Curve != null && !ReferenceEquals(following.Curve, preceding.Curve))
        openCutters.Add(following.Curve);
      return openCutters;
    }

    double period = d1 - d0;
    double parameterTolerance = Math.Max(1.0e-9, Math.Abs(period) * 1.0e-9);
    var contacts = ranked.SelectMany(item => item.Parameters.Select(parameter =>
    {
      double normalized = parameter >= d1 - parameterTolerance ? d0 : parameter;
      double forward = normalized - pickParameter;
      while (forward < 0.0) forward += period;
      double backward = pickParameter - normalized;
      while (backward < 0.0) backward += period;
      return (item.Curve, Forward: forward, Backward: backward);
    })).Where(contact =>
      contact.Forward > parameterTolerance || contact.Backward > parameterTolerance).ToList();

    if (contacts.Count == 0)
      return new List<Curve>();

    var selected = new List<Curve>();
    var before = contacts.OrderBy(contact => contact.Backward).First();
    var after = contacts.OrderBy(contact => contact.Forward).First();
    selected.Add(before.Curve);
    if (!ReferenceEquals(after.Curve, before.Curve))
      selected.Add(after.Curve);
    return selected;
  }

  private static void LogFailedAutoTrimContacts(
    RhinoDoc doc, RhinoObject target, Curve targetCurve)
  {
    var gaps = new List<(Guid Id, double Distance)>();
    foreach (var (candidate, curve) in EnumerateDocCurves(doc))
    {
      if (candidate.Id == target.Id)
        continue;
      try
      {
        if (targetCurve.ClosestPoints(curve, out Point3d onTarget, out Point3d onCutter))
          gaps.Add((candidate.Id, onTarget.DistanceTo(onCutter)));
      }
      catch (Exception ex)
      {
        Log.Write("vTrim", $"auto contact diagnostic skipped cutter={candidate.Id}: {ex.Message}");
      }
    }
    var nearest = gaps.OrderBy(item => item.Distance)
      .Take(FailedAutoTrimDiagnosticCount)
      .Select(item => $"{item.Id}:{item.Distance:G6}");
    Log.Write("vTrim", $"auto contact target={target.Id} " +
      $"modelTolerance={doc.ModelAbsoluteTolerance:G6} " +
      $"nearest3dGaps=[{string.Join(", ", nearest)}]");
  }

  private static bool TryGetExtendAnchor(Curve curve, Point3d pickPoint, out CurveEnd movingEnd, out Point3d anchor)
  {
    var start = curve.PointAtStart;
    var end = curve.PointAtEnd;

    if (pickPoint.DistanceToSquared(start) <= pickPoint.DistanceToSquared(end))
    {
      movingEnd = CurveEnd.Start;
      anchor = start;
    }
    else
    {
      movingEnd = CurveEnd.End;
      anchor = end;
    }

    return true;
  }

  private static bool TryGetExtendAnchorAndDirection(Curve curve, Point3d pickPoint, out CurveEnd movingEnd, out Point3d anchor, out Vector3d direction)
  {
    direction = Vector3d.Zero;

    if (!TryGetExtendAnchor(curve, pickPoint, out movingEnd, out anchor))
      return false;

    direction = movingEnd == CurveEnd.Start
      ? -curve.TangentAtStart
      : curve.TangentAtEnd;

    if (!direction.Unitize())
      return false;

    return true;
  }

  private static Curve? TryBoundaryExtendToSelectedCutters(
    RhinoDoc doc,
    RhinoObject targetObj,
    Curve targetCurve,
    CurveEnd movingEnd,
    Point3d anchor,
    bool extendAsLine,
    IReadOnlyCollection<Guid> candidateIds,
    bool strictValidation)
  {
    var drivers = ExtendDriverCurves(doc, targetObj.Id, candidateIds);
    if (drivers.Count == 0)
      return null;

    var styles = extendAsLine
      ? new[] { CurveExtensionStyle.Line, CurveExtensionStyle.Smooth }
      : new[] { CurveExtensionStyle.Smooth, CurveExtensionStyle.Line };

    foreach (var style in styles)
    {
      Curve? byBoundary;
      try
      {
        byBoundary = targetCurve.Extend(movingEnd, style, drivers.ToArray());
      }
      catch
      {
        byBoundary = null;
      }

      if (byBoundary == null)
        continue;

      if (!strictValidation)
        return byBoundary;

      var validatedBoundary = ValidateExtendedCandidate(doc, byBoundary, anchor, movingEnd, drivers, out _);
      if (validatedBoundary != null)
        return validatedBoundary;
    }

    return null;
  }

  private static bool IsForwardHit(Point3d anchor, Vector3d direction, Point3d candidate, double minForward, double pathTolerance, out double forwardDistance)
  {
    forwardDistance = double.PositiveInfinity;
    var vector = candidate - anchor;
    var forward = Vector3d.Multiply(vector, direction);
    if (forward <= minForward)
      return false;

    var lateral = vector - (direction * forward);
    if (lateral.Length > pathTolerance)
      return false;

    forwardDistance = forward;
    return true;
  }

  private static double Cross2d(double ax, double ay, double bx, double by)
  {
    return (ax * by) - (ay * bx);
  }

  private static bool TryIntersectRayWithSegment2d(
    double ox,
    double oy,
    double rx,
    double ry,
    double ax,
    double ay,
    double bx,
    double by,
    out double rayT,
    out double segmentU)
  {
    rayT = 0.0;
    segmentU = 0.0;

    var sx = bx - ax;
    var sy = by - ay;
    var denom = Cross2d(rx, ry, sx, sy);
    if (Math.Abs(denom) <= 1.0e-12)
      return false;

    var qx = ax - ox;
    var qy = ay - oy;

    var t = Cross2d(qx, qy, sx, sy) / denom;
    var u = Cross2d(qx, qy, rx, ry) / denom;

    if (t < 0.0 || u < -1.0e-9 || u > 1.0 + 1.0e-9)
      return false;

    rayT = t;
    segmentU = Math.Max(0.0, Math.Min(1.0, u));
    return true;
  }

  private static List<double> CurveSampleParameters(Curve curve, int divisions)
  {
    var parameters = new List<double>();
    var count = Math.Max(32, divisions);

    if (!TryGetDomain(curve, out var d0, out var d1) || Math.Abs(d1 - d0) <= 1.0e-12)
      return parameters;

    try
    {
      var div = curve.DivideByCount(count, true);
      if (div != null)
        parameters.AddRange(div.Select(v => (double)v));
    }
    catch
    {
    }

    if (parameters.Count == 0)
    {
      for (var i = 0; i <= count; i++)
      {
        var t = d0 + ((d1 - d0) * (i / (double)count));
        parameters.Add(t);
      }
    }

    return parameters;
  }

  private static bool TryClosestForwardHitInViewport(
    Rhino.Display.RhinoViewport viewport,
    Curve curve,
    Point3d anchor,
    Vector3d direction,
    double rayLength,
    double minForward,
    out Point3d hitPoint,
    out double extensionDistance)
  {
    hitPoint = Point3d.Unset;
    extensionDistance = double.PositiveInfinity;

    RhinoPoint2d rayStart;
    RhinoPoint2d rayEnd;
    try
    {
      rayStart = viewport.WorldToClient(anchor);
      rayEnd = viewport.WorldToClient(anchor + (direction * rayLength));
    }
    catch
    {
      return false;
    }

    var rx = (double)(rayEnd.X - rayStart.X);
    var ry = (double)(rayEnd.Y - rayStart.Y);
    if ((rx * rx) + (ry * ry) <= 1.0e-12)
      return false;

    var parameters = CurveSampleParameters(curve, 192);
    if (parameters.Count < 2)
      return false;

    Point3d prevWorld;
    RhinoPoint2d prevClient;
    try
    {
      prevWorld = curve.PointAt(parameters[0]);
      prevClient = viewport.WorldToClient(prevWorld);
    }
    catch
    {
      return false;
    }

    for (var i = 1; i < parameters.Count; i++)
    {
      Point3d currWorld;
      RhinoPoint2d currClient;
      try
      {
        currWorld = curve.PointAt(parameters[i]);
        currClient = viewport.WorldToClient(currWorld);
      }
      catch
      {
        prevWorld = Point3d.Unset;
        continue;
      }

      if (!prevWorld.IsValid)
      {
        prevWorld = currWorld;
        prevClient = currClient;
        continue;
      }

      if (TryIntersectRayWithSegment2d(
            rayStart.X,
            rayStart.Y,
            rx,
            ry,
            prevClient.X,
            prevClient.Y,
            currClient.X,
            currClient.Y,
            out _,
            out var segU))
      {
        var candidate = prevWorld + ((currWorld - prevWorld) * segU);
        var forward = Vector3d.Multiply(candidate - anchor, direction);
        if (forward > minForward && forward < extensionDistance)
        {
          extensionDistance = forward;
          hitPoint = candidate;
        }
      }

      prevWorld = currWorld;
      prevClient = currClient;
    }

    return hitPoint.IsValid && double.IsFinite(extensionDistance);
  }

  private static bool TryNearestForwardHitFromOverlap(
    Point3d anchor,
    Vector3d direction,
    Point3d overlapPointA,
    Point3d overlapPointB,
    double minForward,
    double pathTolerance,
    out Point3d bestPoint,
    out double bestDistance)
  {
    bestPoint = Point3d.Unset;
    bestDistance = double.PositiveInfinity;

    var rawA = Vector3d.Multiply(overlapPointA - anchor, direction);
    var rawB = Vector3d.Multiply(overlapPointB - anchor, direction);
    var minRaw = Math.Min(rawA, rawB);
    var maxRaw = Math.Max(rawA, rawB);

    // If overlap starts at/behind the anchor and continues forward,
    // extending would create coincident overlap with the driver.
    if (minRaw <= minForward && maxRaw > minForward)
      return false;

    if (IsForwardHit(anchor, direction, overlapPointA, minForward, pathTolerance, out var dA))
    {
      bestPoint = overlapPointA;
      bestDistance = dA;
    }

    if (IsForwardHit(anchor, direction, overlapPointB, minForward, pathTolerance, out var dB) && dB < bestDistance)
    {
      bestPoint = overlapPointB;
      bestDistance = dB;
    }

    return bestPoint.IsValid && double.IsFinite(bestDistance);
  }

  private static bool TryClosestForwardHit(
    RhinoDoc doc,
    Point3d anchor,
    Vector3d direction,
    Guid targetId,
    IReadOnlyCollection<Guid>? candidateIds,
    bool allowViewProjection,
    out Point3d hitPoint,
    out double extensionDistance,
    AutoPreviewSearch? search = null)
  {
    hitPoint = Point3d.Unset;
    extensionDistance = double.PositiveInfinity;

    var minForward = 1.0e-9;
    var pathTol = allowViewProjection
      ? Math.Max(doc.ModelAbsoluteTolerance * 10.0, 1.0e-4)
      : Math.Max(RhinoMath.ZeroTolerance, doc.ModelAbsoluteTolerance * 1.0e-3);
    var rayLength = Math.Max(10000.0, 100000.0 * doc.ModelAbsoluteTolerance);

    var line = new Line(anchor, anchor + (direction * rayLength));
    using var lineCurve = new LineCurve(line);

    var viewPlane = allowViewProjection ? ActiveViewPlane(doc) : null;
    using var projectedLine = allowViewProjection ? ProjectCurveToPlane(lineCurve, viewPlane) : null;
    var useViewportFallback = candidateIds != null && candidateIds.Count > 0;
    var viewport = doc.Views.ActiveView?.ActiveViewport;

    var candidates = search != null && !useViewportFallback ? search.Candidates(lineCurve) : EnumerateDocCurves(doc);
    foreach (var (obj, curve) in candidates)
    {
      if (obj.Id == targetId)
        continue;

      if (candidateIds != null && !candidateIds.Contains(obj.Id))
        continue;

      var candidateBest = double.PositiveInfinity;
      var candidatePoint = Point3d.Unset;

      var worldTolerance = StrictCurveContactTolerance(doc, lineCurve, curve);
      var worldEvents = Rhino.Geometry.Intersect.Intersection.CurveCurve(
        lineCurve,
        curve,
        worldTolerance,
        worldTolerance);
      if (worldEvents != null)
      {
        foreach (var ev in worldEvents)
        {
          if (ev.IsPoint)
          {
            var point = ev.PointA;
            if (IsForwardHit(anchor, direction, point, minForward, pathTol, out var dist) && dist < candidateBest)
            {
              candidateBest = dist;
              candidatePoint = point;
            }
          }
          else if (ev.IsOverlap)
          {
            var p0 = lineCurve.PointAt(ev.OverlapA.T0);
            var p1 = lineCurve.PointAt(ev.OverlapA.T1);

            if (TryNearestForwardHitFromOverlap(anchor, direction, p0, p1, minForward, pathTol, out var overlapPoint, out var overlapDistance) && overlapDistance < candidateBest)
            {
              candidateBest = overlapDistance;
              candidatePoint = overlapPoint;
            }
          }
        }
      }

      if (projectedLine != null)
      {
        using var projectedCurve = ProjectCurveToPlane(curve, viewPlane);
        if (projectedCurve != null)
        {
          var projectedTolerance = StrictCurveContactTolerance(doc, projectedLine, projectedCurve);
          var projectedEvents = Rhino.Geometry.Intersect.Intersection.CurveCurve(
            projectedLine, projectedCurve, projectedTolerance, projectedTolerance);
          if (projectedEvents != null)
          {
            foreach (var ev in projectedEvents)
            {
              if (ev.IsPoint &&
                  lineCurve.GetCurveParameterFromNurbsFormParameter(ev.ParameterA, out double tLine))
              {
                var point = lineCurve.PointAt(tLine);
                if (IsForwardHit(anchor, direction, point, minForward, pathTol, out var dist) && dist < candidateBest)
                {
                  candidateBest = dist;
                  candidatePoint = point;
                }
              }
              else if (ev.IsOverlap &&
                       lineCurve.GetCurveParameterFromNurbsFormParameter(ev.OverlapA.T0, out double t0) &&
                       lineCurve.GetCurveParameterFromNurbsFormParameter(ev.OverlapA.T1, out double t1))
              {
                if (TryNearestForwardHitFromOverlap(
                      anchor, direction, lineCurve.PointAt(t0), lineCurve.PointAt(t1),
                      minForward, pathTol, out var overlapPoint, out var overlapDistance) && overlapDistance < candidateBest)
                {
                  candidateBest = overlapDistance;
                  candidatePoint = overlapPoint;
                }
              }
            }
          }
        }
      }

      if (useViewportFallback && viewport != null && TryClosestForwardHitInViewport(viewport, curve, anchor, direction, rayLength, minForward, out var viewPoint, out var viewDistance))
      {
        if (viewDistance < candidateBest)
        {
          candidateBest = viewDistance;
          candidatePoint = viewPoint;
        }
      }

      if (candidatePoint.IsValid && candidateBest < extensionDistance)
      {
        extensionDistance = candidateBest;
        hitPoint = candidatePoint;
      }
    }

    return hitPoint.IsValid && double.IsFinite(extensionDistance);
  }

  private static List<Curve> ExtendDriverCurves(RhinoDoc doc, Guid targetId, IReadOnlyCollection<Guid>? candidateIds)
  {
    var curves = new List<Curve>();

    foreach (var (obj, curve) in EnumerateDocCurves(doc))
    {
      if (obj.Id == targetId)
        continue;
      if (candidateIds != null && !candidateIds.Contains(obj.Id))
        continue;

      curves.Add(curve);
    }

    return curves;
  }

  private static Curve? ExtractAddedExtensionPiece(RhinoDoc doc, Curve extendedCurve, Point3d anchor, CurveEnd movingEnd)
  {
    if (!extendedCurve.ClosestPoint(anchor, out var tAnchor))
      return null;

    try
    {
      Curve? addedPiece = movingEnd == CurveEnd.Start
        ? extendedCurve.Trim(new Interval(extendedCurve.Domain.T0, tAnchor))
        : extendedCurve.Trim(new Interval(tAnchor, extendedCurve.Domain.T1));

      if (addedPiece == null)
        return null;

      if (addedPiece.GetLength() <= 1.0e-9)
        return null;

      return addedPiece;
    }
    catch
    {
      return null;
    }
  }

  private static bool CurveOverlapsAnyDriver(RhinoDoc doc, Curve candidate, IReadOnlyList<Curve> drivers)
  {
    if (drivers.Count == 0)
      return false;

    var overlapLenTol = Math.Max(doc.ModelAbsoluteTolerance * 2.0, 1.0e-8);
    foreach (var driver in drivers)
    {
      if (driver == null)
        continue;

      var events = Rhino.Geometry.Intersect.Intersection.CurveCurve(
        candidate,
        driver,
        doc.ModelAbsoluteTolerance,
        doc.ModelAbsoluteTolerance);
      if (events == null)
        continue;

      foreach (var ev in events)
      {
        if (!ev.IsOverlap)
          continue;

        try
        {
          var overlapPiece = candidate.Trim(ev.OverlapA);
          if (overlapPiece != null && overlapPiece.GetLength() > overlapLenTol)
            return true;
        }
        catch
        {
          if (Math.Abs(ev.OverlapA.Length) > 1.0e-9)
            return true;
        }
      }
    }

    return false;
  }

  private static Curve? ValidateExtendedCandidate(
    RhinoDoc doc,
    Curve? extendedCandidate,
    Point3d anchor,
    CurveEnd movingEnd,
    IReadOnlyList<Curve> drivers,
    out string failure)
  {
    failure = string.Empty;
    if (extendedCandidate == null)
    {
      failure = "candidate is null";
      return null;
    }

    var addedPiece = ExtractAddedExtensionPiece(doc, extendedCandidate, anchor, movingEnd);
    if (addedPiece == null)
    {
      failure = "added segment is empty or too short";
      return null;
    }

    var newEndpoint = movingEnd == CurveEnd.Start
      ? extendedCandidate.PointAtStart
      : extendedCandidate.PointAtEnd;
    const double movementTolerance = 1.0e-9; // Minimum endpoint movement in model units accepted as an extension.
    var endpointTolerance = Math.Max(doc.ModelAbsoluteTolerance * 10.0, 1.0e-8);
    var addedDistance = newEndpoint.DistanceTo(anchor);
    if (addedDistance <= movementTolerance)
    {
      failure = $"endpoint moved only {addedDistance:G17} (tolerance {movementTolerance:G17})";
      return null;
    }

    if (!EndpointTouchesAnyDriver(
          doc,
          newEndpoint,
          drivers,
          endpointTolerance,
          out var nearestWorld,
          out var nearestView))
    {
      failure = $"endpoint misses cutters (world {nearestWorld:G17}, view {nearestView:G17}, tolerance {endpointTolerance:G17})";
      return null;
    }

    if (CurveOverlapsAnyDriver(doc, addedPiece, drivers))
    {
      failure = "added segment overlaps a cutter";
      return null;
    }

    return extendedCandidate;
  }

  private static bool EndpointTouchesAnyDriver(
    RhinoDoc doc,
    Point3d endpoint,
    IReadOnlyList<Curve> drivers,
    double tolerance,
    out double nearestWorld,
    out double nearestView)
  {
    nearestWorld = double.PositiveInfinity;
    nearestView = double.PositiveInfinity;
    var viewPlane = ActiveViewPlane(doc);
    foreach (var driver in drivers)
    {
      if (driver == null)
        continue;

      try
      {
        if (driver.ClosestPoint(endpoint, out var parameter))
        {
          var distance = driver.PointAt(parameter).DistanceTo(endpoint);
          nearestWorld = Math.Min(nearestWorld, distance);
          if (distance <= tolerance)
            return true;
        }
      }
      catch
      {
      }

      if (viewPlane == null)
        continue;

      try
      {
        using var projectedDriver = ProjectCurveToPlane(driver, viewPlane);
        var projectedEndpoint = viewPlane.Value.ClosestPoint(endpoint);
        if (projectedDriver != null &&
            projectedDriver.ClosestPoint(projectedEndpoint, out var projectedParameter))
        {
          var distance = projectedDriver.PointAt(projectedParameter).DistanceTo(projectedEndpoint);
          nearestView = Math.Min(nearestView, distance);
          if (distance <= tolerance)
            return true;
        }
      }
      catch
      {
      }
    }

    return false;
  }

  private static Curve? TryBuildExtendedCurve(
    RhinoDoc doc,
    RhinoObject targetObj,
    Curve targetCurve,
    CurveEnd movingEnd,
    Point3d anchor,
    Vector3d direction,
    Point3d hitPoint,
    double extensionDistance,
    bool extendAsLine,
    IReadOnlyCollection<Guid>? candidateIds,
    bool strictValidation,
    bool allowLengthFallback,
    out string failure,
    AutoPreviewSearch? search = null)
  {
    failure = string.Empty;
    var style = extendAsLine ? CurveExtensionStyle.Line : CurveExtensionStyle.Smooth;
    var drivers = search?.Drivers(targetObj.Id) ?? ExtendDriverCurves(doc, targetObj.Id, candidateIds);
    var failures = new List<string>();

    Curve? MaybeValidate(Curve? candidate, string source)
    {
      if (candidate == null)
      {
        failures.Add($"{source}: no candidate");
        return null;
      }

      if (!strictValidation)
        return candidate;

      var validated = ValidateExtendedCandidate(
        doc,
        candidate,
        anchor,
        movingEnd,
        drivers,
        out var validationFailure);
      if (validated == null)
        failures.Add($"{source}: {validationFailure}");
      return validated;
    }

    Curve? MaybeValidateExactHit(Curve? candidate, string source)
    {
      if (candidate == null)
      {
        failures.Add($"{source}: no candidate");
        return null;
      }

      var endpoint = movingEnd == CurveEnd.Start
        ? candidate.PointAtStart
        : candidate.PointAtEnd;
      var hitTolerance = Math.Max(1.0e-8, doc.ModelAbsoluteTolerance * 1.0e-4);
      var hitError = endpoint.DistanceTo(hitPoint);
      if (hitError > hitTolerance)
      {
        failures.Add($"{source}: endpoint misses exact hit by {hitError:G17}");
        return null;
      }

      return MaybeValidate(candidate, source);
    }

    if (targetCurve.IsLinear(StrictCurveContactTolerance(doc, targetCurve, targetCurve)))
    {
      var exactLine = movingEnd == CurveEnd.Start
        ? new LineCurve(hitPoint, targetCurve.PointAtEnd)
        : new LineCurve(targetCurve.PointAtStart, hitPoint);
      var validatedExactLine = MaybeValidateExactHit(exactLine, "exact line");
      if (validatedExactLine != null)
        return validatedExactLine;
    }

    try
    {
      var byHitPoint = targetCurve.Extend(movingEnd, style, hitPoint);
      var validatedHitPoint = MaybeValidateExactHit(byHitPoint, "hit point");
      if (validatedHitPoint != null)
        return validatedHitPoint;
    }
    catch (Exception ex)
    {
      failures.Add($"hit point: {ex.GetType().Name}");
    }

    if (drivers.Count > 0)
    {
      try
      {
        var byBoundary = targetCurve.Extend(movingEnd, style, drivers.ToArray());
        var validatedBoundary = MaybeValidate(byBoundary, "boundary");
        if (validatedBoundary != null)
          return validatedBoundary;
      }
      catch (Exception ex)
      {
        failures.Add($"boundary: {ex.GetType().Name}");
      }
    }

    if (allowLengthFallback)
    {
      try
      {
        var byLength = targetCurve.Extend(movingEnd, extensionDistance, style);
        var validatedByLength = MaybeValidate(byLength, "distance");
        if (validatedByLength != null)
          return validatedByLength;
      }
      catch (Exception ex)
      {
        failures.Add($"distance: {ex.GetType().Name}");
      }

      // Last fallback: line-extend to hit point if boundary extend failed.
      try
      {
        var extra = Math.Max(extensionDistance, doc.ModelAbsoluteTolerance * 2.0);
        var byLength = targetCurve.Extend(movingEnd, extra, CurveExtensionStyle.Line);
        var validatedFallback = MaybeValidate(byLength, "line distance");
        if (validatedFallback != null)
          return validatedFallback;
      }
      catch (Exception ex)
      {
        failures.Add($"line distance: {ex.GetType().Name}");
      }
    }

    failure = failures.Count > 0
      ? string.Join("; ", failures)
      : "no candidate was generated";
    return null;
  }

  private static bool TryBuildExtendPlan(
    RhinoDoc doc,
    RhinoObject targetObj,
    Curve targetCurve,
    Point3d pickPoint,
    bool extendAsLine,
    bool autoMode,
    IReadOnlyList<Guid> cutterIds,
    out ExtendPlan? plan,
    out string failure,
    AutoPreviewSearch? search = null)
  {
    plan = null;
    failure = string.Empty;

    IReadOnlyCollection<Guid>? candidateIds = null;
    if (!autoMode)
      candidateIds = cutterIds.Where(id => id != Guid.Empty && id != targetObj.Id).ToHashSet();

    if (!TryGetExtendAnchorAndDirection(targetCurve, pickPoint, out var movingEnd, out var anchor, out var direction))
    {
      failure = "could not resolve the clicked endpoint";
      return false;
    }

    if (candidateIds != null && candidateIds.Count > 0)
    {
      var boundaryExtended = TryBoundaryExtendToSelectedCutters(
        doc,
        targetObj,
        targetCurve,
        movingEnd,
        anchor,
        extendAsLine,
        candidateIds,
        strictValidation: true);

      if (boundaryExtended != null)
      {
        var boundaryPiece = ExtractAddedExtensionPiece(doc, boundaryExtended, anchor, movingEnd);
        if (boundaryPiece != null)
        {
          plan = new ExtendPlan
          {
            ExtendedCurve = boundaryExtended,
            AddedPiece = boundaryPiece
          };
          return true;
        }
      }
    }

    var hasForwardHit = TryClosestForwardHit(
      doc,
      anchor,
      direction,
      targetObj.Id,
      candidateIds,
      allowViewProjection: AllowViewProjection(doc, autoMode),
      out var hitPoint,
      out var extensionDistance,
      search);
    if (!hasForwardHit)
    {
      failure = "no forward cutter intersection from the clicked endpoint";
      return false;
    }

    var extended = TryBuildExtendedCurve(
      doc,
      targetObj,
      targetCurve,
      movingEnd,
      anchor,
      direction,
      hitPoint,
      extensionDistance,
      extendAsLine,
      candidateIds,
      strictValidation: true,
      allowLengthFallback: true,
      out var buildFailure,
      search);
    if (extended == null)
    {
      failure = $"hit=({hitPoint.X:G17},{hitPoint.Y:G17},{hitPoint.Z:G17}) distance={extensionDistance:G17}; {buildFailure}";
      return false;
    }

    var addedPiece = ExtractAddedExtensionPiece(doc, extended, anchor, movingEnd);
    if (addedPiece == null)
    {
      failure = "the added extension is empty or too short";
      return false;
    }

    plan = new ExtendPlan
    {
      ExtendedCurve = extended,
      AddedPiece = addedPiece
    };
    return true;
  }

  private static bool ExtendCurveObject(
    RhinoDoc doc,
    RhinoObject targetObj,
    ExtendPlan? plan,
    out ActionRecord? actionRecord)
  {
    actionRecord = null;

    if (plan == null)
    {
      const string failure = "no valid preview plan was captured";
      RhinoApp.WriteLine($"vTrim: {failure}.");
      Log.Write("vTrim", "extend rejected target={0} reason={1}", targetObj.Id, failure);
      return false;
    }

    if (!TryCaptureCurveSnapshot(doc, targetObj.Id, out var beforeTarget) || beforeTarget == null)
    {
      RhinoApp.WriteLine("vTrim: failed to capture target state.");
      Log.Write("vTrim", "extend rejected target={0} reason=snapshot failed", targetObj.Id);
      return false;
    }

    if (!doc.Objects.Replace(targetObj.Id, plan.ExtendedCurve))
    {
      RhinoApp.WriteLine("vTrim: failed to replace target curve.");
      Log.Write("vTrim", "extend apply failed target={0} reason=replace failed", targetObj.Id);
      return false;
    }

    actionRecord = BuildActionRecord(doc, beforeTarget, targetObj.Id, null);
    Log.Write("vTrim", "extend applied target={0}", targetObj.Id);
    return true;
  }
}
