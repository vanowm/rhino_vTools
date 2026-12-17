using System;
using System.Collections.Generic;
using Rhino;
using Rhino.Commands;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input;
using Rhino.Input.Custom;

namespace vTools.Commands;

/// <summary>
/// Native line-length editor command ported from LineLength.py.
/// </summary>
public sealed class vLineLength : vToolsCommand
{
  // Defaults and customizable constants
  [global::vTools.CommandDefault("vLineLength", "vTools.Commands.vLineLength.DefaultDesiredLength", "Length in model units; greater than zero.", OptionKeys = "desiredLength")] private const double DefaultDesiredLength = 10.0; // Length in model units; greater than zero.

  private static readonly double ConfiguredDefaultDesiredLength = global::vTools.CommandDefaults.Get("vLineLength", "vTools.Commands.vLineLength.DefaultDesiredLength", DefaultDesiredLength); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vLineLength", "vTools.Commands.vLineLength.DefaultExtendWithLine", "true adds straight extensions; false extends the source curve geometry.", OptionKeys = "extendWithLine")] private const bool DefaultExtendWithLine = false; // true adds straight extensions; false extends the source curve geometry.

  private static readonly bool ConfiguredDefaultExtendWithLine = global::vTools.CommandDefaults.Get("vLineLength", "vTools.Commands.vLineLength.DefaultExtendWithLine", DefaultExtendWithLine); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vLineLength", "vTools.Commands.vLineLength.DefaultMode", "Mode constant: ModeTotal, ModeAdd, or ModeSubtract.", OptionKeys = "mode")] private const int DefaultMode = ModeTotal; // Mode constant: ModeTotal, ModeAdd, or ModeSubtract.

  private static readonly int ConfiguredDefaultMode = global::vTools.CommandDefaults.Get("vLineLength", "vTools.Commands.vLineLength.DefaultMode", DefaultMode); // Resolved once from advanced defaults; restart Rhino after changes.
  private const int BoxDragThreshold = 4; // Screen-pixel movement distinguishing a click from an endpoint-selection drag.
  [global::vTools.CommandDefault("vLineLength", "vTools.Commands.vLineLength.BoxLineThickness", "Selection rectangle outline width in screen pixels; positive.")] private const int BoxLineThickness = 1; // Selection rectangle outline width in screen pixels; positive.

  private static readonly int ConfiguredBoxLineThickness = global::vTools.CommandDefaults.Get("vLineLength", "vTools.Commands.vLineLength.BoxLineThickness", BoxLineThickness); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vLineLength", "vTools.Commands.vLineLength.CurveSnapToleranceFactor", "Document-tolerance multiplier for snapped single-curve picking.")] private const double CurveSnapToleranceFactor = 2.0; // Document-tolerance multiplier for snapped single-curve picking.

  private static readonly double ConfiguredCurveSnapToleranceFactor = global::vTools.CommandDefaults.Get("vLineLength", "vTools.Commands.vLineLength.CurveSnapToleranceFactor", CurveSnapToleranceFactor); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vLineLength", "vTools.Commands.vLineLength.BoxColor", "RGB selection-box outline color.", "#FF1E90FF")] private static readonly System.Drawing.Color BoxColor = global::vTools.CommandDefaults.GetColor("vLineLength", "vTools.Commands.vLineLength.BoxColor", System.Drawing.Color.DodgerBlue); // RGB selection-box outline color.
  [global::vTools.CommandChoicesAttribute("vLineLength", "mode", true, "Total", "Add", "Subtract")] private static readonly string[] ModeNames = global::vTools.CommandChoices.Values(typeof(global::vTools.Commands.vLineLength), nameof(ModeNames)); // Command option names in mode-index order.

  private const int ModeTotal = 0; // Persisted mode index that sets the final total length.
  private const int ModeAdd = 1; // Persisted mode index that adds the entered length.
  private const int ModeSubtract = 2; // Persisted mode index that subtracts the entered length.

  private const string OptionsSectionName = "vLineLength";
  private const string DesiredLengthKey = "desiredLength";
  private const string ExtendWithLineKey = "extendWithLine";
  private const string ModeKey = "mode";

  private static double _desiredLength = ConfiguredDefaultDesiredLength;
  private static bool _extendWithLine = ConfiguredDefaultExtendWithLine;
  private static int _mode = ConfiguredDefaultMode;

  /// <summary>
  /// Rhino command name.
  /// </summary>
  public override string EnglishName => "vLineLength";

  /// <summary>
  /// Resizes open curves with Total/Add/Subtract length modes.
  /// </summary>
  protected override Result RunCommand(RhinoDoc doc, RunMode mode)
  {
    LoadPersistedOptions();

    var history = new Stack<UndoRecord[]>();

    try
    {
      while (true)
      {
        var pick = PickCurveWithPreview(doc);
        if (pick.State == PickerState.Cancel)
          return Result.Success;

        if (pick.State == PickerState.Undo)
        {
          if (history.Count == 0)
          {
            RhinoApp.WriteLine("vLineLength: nothing to undo.");
            continue;
          }

          var records = history.Peek();
          var restored = true;
          foreach (var record in records)
            restored &= doc.Objects.Replace(record.ObjectId, record.OriginalCurve);
          if (restored)
          {
            history.Pop();
            foreach (var record in records) record.OriginalCurve.Dispose();
            RhinoApp.WriteLine("vLineLength: undo applied.");
          }
          else RhinoApp.WriteLine("vLineLength: undo failed for one or more curves.");
          doc.Views.Redraw();

          continue;
        }

        if (pick.Curves.Count == 0)
          return Result.Cancel;

        var openCurves = pick.Curves.Where(item => doc.Objects.FindId(item.ObjectId)?.Geometry is Curve { IsClosed: false });
        if (!HistoryBreakWarning.ConfirmEdits(doc, EnglishName, openCurves.Select(item => item.ObjectId)))
          continue;

        var changes = new List<UndoRecord>();
        foreach (var curvePick in pick.Curves)
        {
          if (TryResizePickedCurve(doc, curvePick, out var record)) changes.Add(record);
        }
        if (changes.Count == 0) continue;
        history.Push(changes.ToArray());
        SavePersistedOptions();
        if (pick.Curves.Count > 1)
          RhinoApp.WriteLine($"vLineLength: resized {CountText.Format(changes.Count, "curve")}; {pick.Curves.Count - changes.Count} unchanged.");
        else
          RhinoApp.WriteLine($"vLineLength: curve length set to {ComputeTargetLength(changes[0].OriginalCurve.GetLength(), _desiredLength, _mode):g}");
        doc.Views.Redraw();
      }
    }
    finally
    {
      foreach (var batch in history)
        foreach (var record in batch) record.OriginalCurve.Dispose();
    }
  }

  private static bool TryResizePickedCurve(RhinoDoc doc, CurvePick pick, out UndoRecord record)
  {
      record = default;
      var rhObj = doc.Objects.FindId(pick.ObjectId);
      if (rhObj?.Geometry is not Curve curve)
      {
        RhinoApp.WriteLine("vLineLength: selected curve no longer exists.");
        return false;
      }

      if (curve.IsClosed)
      {
        RhinoApp.WriteLine("vLineLength: closed curves are not supported.");
        return false;
      }

      var original = curve.DuplicateCurve();
      if (original == null)
      {
        RhinoApp.WriteLine("vLineLength: failed to capture curve for undo.");
        return false;
      }

      var extensionStyle = _extendWithLine ? CurveExtensionStyle.Line : CurveExtensionStyle.Smooth;
      var targetLength = ComputeTargetLength(curve.GetLength(), _desiredLength, _mode);

      using var resized = ResizeCurve(curve, targetLength, pick.MovingEnd, extensionStyle, doc.ModelAbsoluteTolerance);
      if (resized == null)
      {
        RhinoApp.WriteLine("vLineLength: failed to resize curve.");
        original.Dispose();
        return false;
      }

      if (!doc.Objects.Replace(pick.ObjectId, resized))
      {
        RhinoApp.WriteLine("vLineLength: failed to update curve.");
        original.Dispose();
        return false;
      }

      record = new UndoRecord(pick.ObjectId, original);
      return true;
  }

  private static void LoadPersistedOptions()
  {
    var values = ToolsOptionStore.Read(
      OptionsSectionName,
      section =>
      {
        var desiredLength = _desiredLength;
        var extendWithLine = _extendWithLine;
        var mode = _mode;

        if (ToolsOptionStore.TryGetDouble(section, DesiredLengthKey, out var persistedLength) && persistedLength > RhinoMath.ZeroTolerance)
          desiredLength = persistedLength;

        if (ToolsOptionStore.TryGetBool(section, ExtendWithLineKey, out var persistedExtend))
          extendWithLine = persistedExtend;

        if (ToolsOptionStore.TryGetDouble(section, ModeKey, out var persistedMode))
        {
          var index = (int)Math.Round(persistedMode, MidpointRounding.AwayFromZero);
          mode = ClampMode(index);
        }

        return (desiredLength, extendWithLine, mode);
      });

    _desiredLength = Math.Max(values.desiredLength, RhinoMath.ZeroTolerance);
    _extendWithLine = values.extendWithLine;
    _mode = ClampMode(values.mode);
  }

  private static void SavePersistedOptions()
  {
    _ = ToolsOptionStore.Update(
      OptionsSectionName,
      section =>
      {
        section[DesiredLengthKey] = Math.Abs(_desiredLength);
        section[ExtendWithLineKey] = _extendWithLine;
        section[ModeKey] = _mode;
      });
  }

  private static PickResult PickCurveWithPreview(RhinoDoc doc)
  {
    using var gp = new GetPoint();
    gp.EnableTransparentCommands(true);
    gp.SetCommandPrompt("Click a snapped open curve, or drag a box around ends to resize");
    gp.AcceptNothing(true);
    gp.AcceptNumber(true, false);
    gp.AcceptString(true);

    var lengthOption = new OptionDouble(_desiredLength, RhinoMath.UnsetValue, RhinoMath.UnsetValue);
    var extendToggle = new OptionToggle(_extendWithLine, "Smooth", "Line");
    var modeIndex = _mode;

    var preview = new LineLengthPreviewConduit { Enabled = true };
    System.Drawing.Point? boxStart = null;
    var boxEnd = System.Drawing.Point.Empty;
    RhinoViewport? boxViewport = null;
    var dragging = false;
    gp.MouseDown += (_, e) =>
    {
      boxStart = e.WindowPoint;
      boxEnd = e.WindowPoint;
      boxViewport = e.Viewport;
      dragging = false;
    };
    gp.MouseMove += (_, e) =>
    {
      if (!boxStart.HasValue || !e.LeftButtonDown || boxViewport?.Id != e.Viewport.Id) return;
      boxEnd = e.WindowPoint;
      dragging |= IsBoxDrag(boxStart.Value, boxEnd);
    };

    EventHandler<GetPointDrawEventArgs> drawPreview = (_, e) =>
    {
      if (dragging && boxViewport != null && e.Viewport.Id != boxViewport.Id) return;
      preview.ClearPreview();

      if (dragging && boxStart.HasValue && boxViewport != null)
      {
        var rectangle = SelectionRectangle(boxStart.Value, boxEnd);
        e.Display.Draw2dRectangle(rectangle, BoxColor, ConfiguredBoxLineThickness, System.Drawing.Color.Transparent);
        var items = new List<CurvePreviewItem>();
        foreach (var pick in PickBoxEnds(doc, boxViewport, rectangle))
        {
          if (doc.Objects.FindId(pick.ObjectId)?.Geometry is not Curve selected) continue;
          var target = ComputeTargetLength(selected.GetLength(), Math.Abs(lengthOption.CurrentValue), modeIndex);
          var boxStyle = extendToggle.CurrentValue ? CurveExtensionStyle.Line : CurveExtensionStyle.Smooth;
          using var resized = ResizeCurve(selected, target, pick.MovingEnd, boxStyle, doc.ModelAbsoluteTolerance);
          if (resized == null) continue;
          bool added = target >= selected.GetLength();
          var changed = BuildChangedSegment(selected, resized, selected.GetLength(), target,
            pick.MovingEnd, added ? ModeAdd : ModeSubtract);
          if (changed != null) items.Add(new CurvePreviewItem(changed, added));
        }
        preview.SetPreview(items);
        return;
      }

      if (!TryFindOpenCurveAtPoint(doc, e.CurrentPoint, out RhinoObject? _, out var curve) || curve == null)
        return;

      var currentLength = curve.GetLength();
      var targetLength = ComputeTargetLength(currentLength, Math.Abs(lengthOption.CurrentValue), modeIndex);
      var movingEnd = ResolveMovingEndForMode(
        curve,
        e.CurrentPoint,
        modeIndex,
        currentLength,
        targetLength);
      var style = extendToggle.CurrentValue ? CurveExtensionStyle.Line : CurveExtensionStyle.Smooth;

      using var previewCurve = ResizeCurve(curve, targetLength, movingEnd, style, doc.ModelAbsoluteTolerance);
      if (previewCurve == null)
        return;

      var changeMode = targetLength < currentLength ? ModeSubtract : ModeAdd;
      var changedSegment = BuildChangedSegment(
        curve,
        previewCurve,
        currentLength,
        targetLength,
        movingEnd,
        changeMode);

      if (changedSegment == null)
      {
        var originalMovingPoint = movingEnd == CurveEnd.Start ? curve.PointAtStart : curve.PointAtEnd;
        var previewMovingPoint = movingEnd == CurveEnd.Start ? previewCurve.PointAtStart : previewCurve.PointAtEnd;
        if (originalMovingPoint.DistanceTo(previewMovingPoint) > doc.ModelAbsoluteTolerance)
          changedSegment = new LineCurve(originalMovingPoint, previewMovingPoint);
      }

      if (changedSegment != null)
      {
        preview.SetPreview(new List<CurvePreviewItem>
        {
          new(changedSegment, changeMode == ModeAdd)
        });
      }
    };

    gp.DynamicDraw += drawPreview;

    try
    {
      while (true)
      {
        gp.ClearCommandOptions();
        gp.AddOptionDouble("Length", ref lengthOption);
        gp.AddOptionToggle("ExtendMode", ref extendToggle);
        var modeOptionIndex = gp.AddOptionList("Mode", ModeNames, modeIndex);

        boxStart = null;
        boxViewport = null;
        dragging = false;
        var result = gp.Get(onMouseUp: true);
        if (gp.CommandResult() != Result.Success)
          return new PickResult(PickerState.Cancel, Array.Empty<CurvePick>());

        if (result == GetResult.Number)
        {
          var numberValue = gp.Number();
          if (Math.Abs(numberValue) <= RhinoMath.ZeroTolerance)
          {
            RhinoApp.WriteLine("vLineLength: length must be non-zero.");
            continue;
          }

          if (numberValue < 0.0)
          {
            if (modeIndex == ModeTotal)
            {
              RhinoApp.WriteLine("vLineLength: negative length is not allowed in Total mode.");
              continue;
            }

            modeIndex = modeIndex == ModeSubtract ? ModeAdd : ModeSubtract;
            lengthOption.CurrentValue = Math.Abs(numberValue);
          }
          else
          {
            lengthOption.CurrentValue = numberValue;
          }

          _desiredLength = Math.Abs(lengthOption.CurrentValue);
          _extendWithLine = extendToggle.CurrentValue;
          _mode = ClampMode(modeIndex);
          SavePersistedOptions();
          continue;
        }

        if (result == GetResult.String)
        {
          var text = (gp.StringResult() ?? string.Empty).Trim().ToLowerInvariant();
          if (text is "undo" or "_undo" or "u")
            return new PickResult(PickerState.Undo, Array.Empty<CurvePick>());
          if (text is "total" or "t")
            modeIndex = ModeTotal;
          else if (text is "add" or "a" or "+")
            modeIndex = ModeAdd;
          else if (text is "subtract" or "sub" or "s" or "-")
            modeIndex = ModeSubtract;
          else if (text is "add/subtract" or "addsubtract" or "as" or "sa")
            modeIndex = modeIndex == ModeAdd ? ModeSubtract : ModeAdd;
          else
          {
            RhinoApp.WriteLine("vLineLength: unknown hidden mode keyword. Use total, add, subtract, add/subtract.");
            continue;
          }

          _desiredLength = Math.Abs(lengthOption.CurrentValue);
          _extendWithLine = extendToggle.CurrentValue;
          _mode = ClampMode(modeIndex);
          SavePersistedOptions();
          continue;
        }

        if (result == GetResult.Option)
        {
          var option = gp.Option();
          if (option != null && option.Index == modeOptionIndex)
            modeIndex = ClampMode(option.CurrentListOptionIndex);

          if (modeIndex == ModeAdd && lengthOption.CurrentValue < 0.0)
          {
            modeIndex = ModeSubtract;
            lengthOption.CurrentValue = Math.Abs(lengthOption.CurrentValue);
          }

          if (Math.Abs(lengthOption.CurrentValue) <= RhinoMath.ZeroTolerance)
          {
            RhinoApp.WriteLine("vLineLength: length must be non-zero.");
            continue;
          }

          _desiredLength = Math.Abs(lengthOption.CurrentValue);
          _extendWithLine = extendToggle.CurrentValue;
          _mode = ClampMode(modeIndex);
          SavePersistedOptions();
          continue;
        }

        if (result != GetResult.Point)
          return new PickResult(PickerState.Cancel, Array.Empty<CurvePick>());

        if (dragging && boxStart.HasValue && boxViewport != null)
        {
          var picks = PickBoxEnds(doc, boxViewport, SelectionRectangle(boxStart.Value, boxEnd));
          if (picks.Count == 0)
          {
            RhinoApp.WriteLine("vLineLength: no editable open-curve ends inside the box.");
            continue;
          }
          _desiredLength = Math.Abs(lengthOption.CurrentValue);
          _extendWithLine = extendToggle.CurrentValue;
          _mode = ClampMode(modeIndex);
          SavePersistedOptions();
          return new PickResult(PickerState.Select, picks);
        }

        if (!TryFindOpenCurveAtPoint(doc, gp.Point(), out var rhObj, out var hitCurve) || rhObj == null || hitCurve == null)
        {
          RhinoApp.WriteLine("vLineLength: hover and click directly on an open curve.");
          continue;
        }

        var currentLength = hitCurve.GetLength();
        var targetLength = ComputeTargetLength(
          currentLength,
          Math.Abs(lengthOption.CurrentValue),
          modeIndex);
        var movingEnd = ResolveMovingEndForMode(
          hitCurve,
          gp.Point(),
          modeIndex,
          currentLength,
          targetLength);

        _desiredLength = Math.Abs(lengthOption.CurrentValue);
        _extendWithLine = extendToggle.CurrentValue;
        _mode = ClampMode(modeIndex);
        SavePersistedOptions();

        return new PickResult(PickerState.Select, new[] { new CurvePick(rhObj.Id, movingEnd) });
      }
    }
    finally
    {
      gp.DynamicDraw -= drawPreview;
      preview.ClearPreview();
      preview.Enabled = false;
      doc.Views.Redraw();
    }
  }

  private static bool IsBoxDrag(System.Drawing.Point start, System.Drawing.Point end) =>
    Math.Abs(start.X - end.X) >= BoxDragThreshold || Math.Abs(start.Y - end.Y) >= BoxDragThreshold;

  private static System.Drawing.Rectangle SelectionRectangle(System.Drawing.Point start, System.Drawing.Point end) =>
    new(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y),
      Math.Max(1, Math.Abs(end.X - start.X)), Math.Max(1, Math.Abs(end.Y - start.Y)));

  private static List<CurvePick> PickBoxEnds(RhinoDoc doc, RhinoViewport viewport, System.Drawing.Rectangle rectangle)
  {
    var picks = new List<CurvePick>();
    var view = viewport.ParentView;
    if (view == null) return picks;
    using var context = new PickContext { View = view, PickStyle = PickStyle.CrossingPick,
      PickMode = PickMode.Wireframe, PickGroupsEnabled = false };
    context.SetPickTransform(viewport.GetPickTransform(rectangle));
    context.UpdateClippingPlanes();
    var center = new Point2d(rectangle.Left + rectangle.Width / 2.0, rectangle.Top + rectangle.Height / 2.0);
    var settings = new ObjectEnumeratorSettings { ObjectTypeFilter = ObjectType.Curve,
      NormalObjects = true, LockedObjects = false, HiddenObjects = false, ReferenceObjects = false };
    foreach (var obj in doc.Objects.GetObjectList(settings))
    {
      if (obj.Geometry is not Curve curve || curve.IsClosed || !obj.IsSelectable(true, false, false, false)) continue;
      bool start = context.PickFrustumTest(curve.PointAtStart, out _, out _);
      bool end = context.PickFrustumTest(curve.PointAtEnd, out _, out _);
      if (!start && !end) continue;
      var movingEnd = !end ? CurveEnd.Start : !start ? CurveEnd.End :
        viewport.WorldToClient(curve.PointAtStart).DistanceTo(center) <= viewport.WorldToClient(curve.PointAtEnd).DistanceTo(center)
          ? CurveEnd.Start : CurveEnd.End;
      picks.Add(new CurvePick(obj.Id, movingEnd));
    }
    return picks;
  }

  private static bool TryFindOpenCurveAtPoint(RhinoDoc doc, Point3d worldPoint, out RhinoObject? bestObject, out Curve? bestCurve)
  {
    bestObject = null;
    bestCurve = null;

    if (!worldPoint.IsValid)
      return false;

    var bestDistance = double.MaxValue;
    var snapTolerance = doc.ModelAbsoluteTolerance * ConfiguredCurveSnapToleranceFactor;

    var settings = new ObjectEnumeratorSettings
    {
      ObjectTypeFilter = ObjectType.Curve,
      NormalObjects = true,
      LockedObjects = false,
      HiddenObjects = false,
      DeletedObjects = false
    };

    foreach (var rhObj in doc.Objects.GetObjectList(settings))
    {
      if (rhObj?.Geometry is not Curve curve || curve.IsClosed)
        continue;

      if (!curve.ClosestPoint(worldPoint, out var t))
        continue;

      var curvePoint = curve.PointAt(t);
      var distance = curvePoint.DistanceTo(worldPoint);
      if (distance > snapTolerance || distance >= bestDistance)
        continue;

      bestDistance = distance;
      bestObject = rhObj;
      bestCurve = curve;
    }

    return bestObject != null && bestCurve != null;
  }

  private static double ComputeTargetLength(double currentLength, double desiredLength, int mode)
  {
    return mode switch
    {
      ModeTotal => desiredLength,
      ModeAdd => currentLength + desiredLength,
      _ => currentLength - desiredLength
    };
  }

  private static Curve? BuildChangedSegment(Curve sourceCurve, Curve previewCurve, double currentLength, double targetLength, CurveEnd movingEnd, int mode)
  {
    if (mode == ModeSubtract)
    {
      var domain = sourceCurve.Domain;
      if (movingEnd == CurveEnd.Start)
      {
        var removedLength = currentLength - targetLength;
        if (!sourceCurve.LengthParameter(removedLength, out var splitParam))
          return null;

        return sourceCurve.Trim(new Interval(domain.T0, splitParam));
      }

      if (!sourceCurve.LengthParameter(targetLength, out var splitParamFromEnd))
        return null;

      return sourceCurve.Trim(new Interval(splitParamFromEnd, domain.T1));
    }

    var originalMovingPoint = movingEnd == CurveEnd.Start ? sourceCurve.PointAtStart : sourceCurve.PointAtEnd;
    if (!previewCurve.ClosestPoint(originalMovingPoint, out var split))
      return null;

    var previewDomain = previewCurve.Domain;
    return movingEnd == CurveEnd.Start
      ? previewCurve.Trim(new Interval(previewDomain.T0, split))
      : previewCurve.Trim(new Interval(split, previewDomain.T1));
  }

  private static CurveEnd ResolveMovingEndForMode(
    Curve curve,
    Point3d pickPoint,
    int mode,
    double currentLength,
    double targetLength)
  {
    var hoveredEnd = PickCurveEndFromPoint(curve, pickPoint);
    if (mode == ModeTotal && targetLength < currentLength)
      return hoveredEnd == CurveEnd.Start ? CurveEnd.End : CurveEnd.Start;

    return hoveredEnd;
  }

  private static CurveEnd PickCurveEndFromPoint(Curve curve, Point3d pickPoint)
  {
    var startDistance = pickPoint.DistanceTo(curve.PointAtStart);
    var endDistance = pickPoint.DistanceTo(curve.PointAtEnd);
    return startDistance <= endDistance ? CurveEnd.Start : CurveEnd.End;
  }

  private static Curve? TrimToLength(Curve curve, double desiredLength, CurveEnd movingEnd)
  {
    var domain = curve.Domain;

    if (movingEnd == CurveEnd.End)
    {
      if (!curve.LengthParameter(desiredLength, out var trimParam))
        return null;
      return curve.Trim(new Interval(domain.T0, trimParam));
    }

    var lengthToTrimFromStart = curve.GetLength() - desiredLength;
    if (!curve.LengthParameter(lengthToTrimFromStart, out var trimFromStart))
      return null;

    return curve.Trim(new Interval(trimFromStart, domain.T1));
  }

  private static Curve? ResizeCurve(Curve curve, double desiredLength, CurveEnd movingEnd, CurveExtensionStyle extensionStyle, double tolerance)
  {
    var currentLength = curve.GetLength();

    if (desiredLength <= RhinoMath.ZeroTolerance)
      return null;

    if (Math.Abs(currentLength - desiredLength) <= tolerance)
      return curve.DuplicateCurve();

    if (desiredLength < currentLength)
      return TrimToLength(curve, desiredLength, movingEnd);

    var delta = desiredLength - currentLength;
    return curve.Extend(movingEnd, delta, extensionStyle);
  }

  private static int ClampMode(int mode)
  {
    if (mode < ModeTotal)
      return ModeTotal;
    if (mode > ModeSubtract)
      return ModeSubtract;
    return mode;
  }

  private enum PickerState
  {
    Select,
    Undo,
    Cancel
  }

  private readonly record struct CurvePick(Guid ObjectId, CurveEnd MovingEnd);

  private readonly record struct PickResult(PickerState State, IReadOnlyList<CurvePick> Curves);

  private readonly record struct UndoRecord(Guid ObjectId, Curve OriginalCurve);

  private readonly record struct CurvePreviewItem(Curve Curve, bool IsAdded);

  private sealed class LineLengthPreviewConduit : DisplayConduit
  {
    private List<CurvePreviewItem> _curveItems = new();

    public void ClearPreview()
    {
      foreach (var item in _curveItems) item.Curve.Dispose();
      _curveItems = new List<CurvePreviewItem>();
    }

    public void SetPreview(List<CurvePreviewItem>? curveItems)
    {
      ClearPreview();
      _curveItems = curveItems ?? new List<CurvePreviewItem>();
    }

    protected override void DrawOverlay(DrawEventArgs e)
    {
      e.Display.EnableDepthTesting(false);
      e.Display.EnableDepthWriting(false);

      try
      {
        foreach (var item in _curveItems)
        {
          if (item.IsAdded)
            PreviewDisplay.DrawAddedCurve(e.Display, item.Curve);
          else
            PreviewDisplay.DrawRemovedCurve(e.Display, item.Curve);
        }
      }
      finally
      {
        e.Display.EnableDepthWriting(true);
        e.Display.EnableDepthTesting(true);
      }
    }
  }
}
