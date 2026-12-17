using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Rhino;
using Rhino.Commands;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input;
using Rhino.Input.Custom;

namespace vTools.Commands;

/// <summary>
/// Native curve-to-spline conversion command ported from Curve2Spline.py.
/// Supports curves and points; points are treated as single anchor endpoints.
/// </summary>
public sealed class vCurveToSpline : vToolsCommand
{
  // Option defaults
  [CommandDefault(OptionsSectionName, "vTools.Commands.vCurveToSpline.DefaultIgnoreShortEnds",
    "On: omit short, near-perpendicular returns at free ends.\nOff: interpolate the complete input.", OptionKeys = IgnoreShortEndsKey, ApplyOnNextUse = true)]
  private const bool DefaultIgnoreShortEnds = true; // true skips short end hooks; false retains all input points.
  [CommandDefault(OptionsSectionName, "vTools.Commands.vCurveToSpline.ShortEndLengthInches",
    "Maximum length of an end return in inches when IgnoreShortEnds is on. Must be positive.", ApplyOnNextUse = true)]
  private const double ShortEndLengthInches = 1.5; // Maximum arc length of each return in inches, inclusive.
  [CommandDefault(OptionsSectionName, "vTools.Commands.vCurveToSpline.ShortEndAngleToleranceDegrees",
    "Maximum deviation from perpendicular at an end return, in degrees from 0 to less than 90.", ApplyOnNextUse = true)]
  private const double ShortEndAngleToleranceDegrees = 20; // Degrees on either side of a right angle, [0,90).
  [global::vTools.CommandDefault("vCurveToSpline", "vTools.Commands.vCurveToSpline.DefaultJoinModeIndex", "Zero-based JoinModes index: None, Connected, or All.", OptionKeys = "joinMode")] private const int DefaultJoinModeIndex = 2; // Zero-based JoinModes index: None, Connected, or All.

  private static readonly int ConfiguredDefaultJoinModeIndex = global::vTools.CommandDefaults.Get("vCurveToSpline", "vTools.Commands.vCurveToSpline.DefaultJoinModeIndex", DefaultJoinModeIndex); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vCurveToSpline", "vTools.Commands.vCurveToSpline.DefaultSmoothClose", "true closes joined output smoothly; false preserves a closing kink.", OptionKeys = "smoothClose")] private const bool DefaultSmoothClose = false; // true closes joined output smoothly; false preserves a closing kink.

  private static readonly bool ConfiguredDefaultSmoothClose = global::vTools.CommandDefaults.Get("vCurveToSpline", "vTools.Commands.vCurveToSpline.DefaultSmoothClose", DefaultSmoothClose); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vCurveToSpline", "vTools.Commands.vCurveToSpline.DefaultReplaceOriginal", "true deletes converted inputs; false keeps them.", OptionKeys = "replaceOriginal")] private const bool DefaultReplaceOriginal = false; // true deletes converted inputs; false keeps them.

  private static readonly bool ConfiguredDefaultReplaceOriginal = global::vTools.CommandDefaults.Get("vCurveToSpline", "vTools.Commands.vCurveToSpline.DefaultReplaceOriginal", DefaultReplaceOriginal); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("vCurveToSpline", "vTools.Commands.vCurveToSpline.DefaultSmooth", "true smooths joins between segments; false preserves segment transitions.", OptionKeys = "smooth")] private const bool DefaultSmooth = true; // true smooths joins between segments; false preserves segment transitions.

  private static readonly bool ConfiguredDefaultSmooth = global::vTools.CommandDefaults.Get("vCurveToSpline", "vTools.Commands.vCurveToSpline.DefaultSmooth", DefaultSmooth); // Resolved once from advanced defaults; restart Rhino after changes.

  [global::vTools.CommandChoicesAttribute("vCurveToSpline", "joinMode", false, "None", "Connected", "All")] private static readonly string[] JoinModes = global::vTools.CommandChoices.Values(typeof(global::vTools.Commands.vCurveToSpline), nameof(JoinModes)); // Command option names in join-mode index order.
  private const string OptionsSectionName = "vCurveToSpline";
  private const string JoinModeKey = "joinMode";
  private const string SmoothCloseKey = "smoothClose";
  private const string ReplaceOriginalKey = "replaceOriginal";
  private const string SmoothKey = "smooth";
  private const string IgnoreShortEndsKey = "ignoreShortEnds";
  private static bool _ignoreShortEnds = DefaultIgnoreShortEnds;
  private static int _joinModeIndex = ConfiguredDefaultJoinModeIndex;
  private static bool _smoothClose = ConfiguredDefaultSmoothClose;
  private static bool _replaceOriginal = ConfiguredDefaultReplaceOriginal;
  private static bool _smooth = ConfiguredDefaultSmooth;

  /// <summary>Unified representation of a selected curve or point object.</summary>
  private readonly struct Segment
  {
    /// <summary>Control points: one for a point object, N for a curve.</summary>
    public IReadOnlyList<Point3d> Points { get; }
    private readonly Point3d _start;
    private readonly Point3d _end;
    private readonly bool _isClosed;

    public Segment(IReadOnlyList<Point3d> points, Point3d start, Point3d end, bool isClosed)
    {
      Points = points;
      _start = start;
      _end = end;
      _isClosed = isClosed;
    }

    public Point3d Start => _start;
    public Point3d End   => _end;
    public bool IsClosed => _isClosed;

    /// <summary>Returns the control-point list, optionally reversed.</summary>
    public IReadOnlyList<Point3d> OrientedPoints(bool reverse)
    {
      if (!reverse) return Points;
      var pts = Points.ToList();
      pts.Reverse();
      return pts;
    }
  }

  /// <summary>
  /// Rhino command name.
  /// </summary>
  public override string EnglishName => "vCurveToSpline";

  /// <summary>
  /// Executes curve-to-spline conversion using interpolated control point chains.
  /// </summary>
  protected override Result RunCommand(RhinoDoc doc, RunMode mode)
  {
    LoadPersistedOptions();
    Log.Write("vCurveToSpline", $"BEGIN joinMode={JoinModes[_joinModeIndex]} smoothClose={_smoothClose}");

    var pickResult = TryGetSelectedSegmentsAndJoinMode(doc, out var selectedSegments, out var joinMode, out var smoothClose, out var smooth);
    _joinModeIndex = Array.IndexOf(JoinModes, joinMode);
    if (_joinModeIndex < 0)
      _joinModeIndex = ConfiguredDefaultJoinModeIndex;
    SavePersistedOptions();

    if (pickResult != Result.Success)
    {
      Log.Write("vCurveToSpline", $"END result={pickResult}");
      return pickResult;
    }

    Log.Write("vCurveToSpline", $"selected segments={selectedSegments.Count} joinMode={joinMode} smoothClose={smoothClose} smooth={smooth} ignoreShortEnds={_ignoreShortEnds}");
    var tolerance = doc.ModelAbsoluteTolerance;
    var originalIds = _replaceOriginal
      ? SelectedGeometryObjects(doc).Select(o => o.Id).ToList()
      : null;
    var newCurveIds = new List<Guid>();

    var curves = BuildInterpCurves(selectedSegments, joinMode, smoothClose, smooth, tolerance);
    try
    {
      if (curves.Count > 0 && originalIds != null && !HistoryBreakWarning.ConfirmEdits(doc, EnglishName, originalIds))
        return Result.Cancel;
      foreach (var interpCurve in curves)
      {
        var id = doc.Objects.AddCurve(interpCurve);
        if (id != Guid.Empty)
          newCurveIds.Add(id);
      }
    }
    finally { foreach (var curve in curves) curve.Dispose(); }

    if (newCurveIds.Count == 0)
    {
      RhinoApp.WriteLine("vCurveToSpline: Failed to create InterpCrv.");
      Log.Write("vCurveToSpline", "END result=Failure (no curves created)");
      return Result.Failure;
    }

    // Keep focus on generated outputs.
    doc.Objects.UnselectAll();
    foreach (var id in newCurveIds)
      doc.Objects.Select(id);

    if (_replaceOriginal && originalIds != null)
      foreach (var id in originalIds)
        doc.Objects.Delete(id, true);

    doc.Views.Redraw();
    Log.Write("vCurveToSpline", $"END result=Success created={newCurveIds.Count}");
    return Result.Success;
  }

  /// <summary>
  /// Loads persisted command options from the shared config.
  /// </summary>
  private static void LoadPersistedOptions()
  {
    _ignoreShortEnds = CommandDefaults.Get(OptionsSectionName, "vTools.Commands.vCurveToSpline.DefaultIgnoreShortEnds", DefaultIgnoreShortEnds);
    var loadedIndex = ToolsOptionStore.Read(
      OptionsSectionName,
      section =>
      {
        var index = _joinModeIndex;
        if (ToolsOptionStore.TryGetString(section, JoinModeKey, out var joinMode))
        {
          var stringIndex = Array.FindIndex(JoinModes, mode => string.Equals(mode, joinMode, StringComparison.OrdinalIgnoreCase));
          if (stringIndex >= 0)
            index = stringIndex;
        }

        if (ToolsOptionStore.TryGetDouble(section, JoinModeKey, out var numericIndex))
        {
          var roundedIndex = (int)Math.Round(numericIndex, MidpointRounding.AwayFromZero);
          if (roundedIndex >= 0 && roundedIndex < JoinModes.Length)
            index = roundedIndex;
        }

        if (ToolsOptionStore.TryGetBool(section, SmoothCloseKey, out var smoothClose))
          _smoothClose = smoothClose;

        if (ToolsOptionStore.TryGetBool(section, ReplaceOriginalKey, out var replaceOriginal))
          _replaceOriginal = replaceOriginal;

        if (ToolsOptionStore.TryGetBool(section, SmoothKey, out var smooth))
          _smooth = smooth;

        if (ToolsOptionStore.TryGetBool(section, IgnoreShortEndsKey, out var ignoreShortEnds))
          _ignoreShortEnds = ignoreShortEnds;

        return index;
      });

    _joinModeIndex = Math.Max(0, Math.Min(JoinModes.Length - 1, loadedIndex));
  }

  /// <summary>
  /// Saves current command options to the shared config.
  /// </summary>
  private static void SavePersistedOptions()
  {
    var modeName = JoinModes[Math.Max(0, Math.Min(_joinModeIndex, JoinModes.Length - 1))];
    _ = ToolsOptionStore.Update(OptionsSectionName, section =>
    {
      section[JoinModeKey] = modeName;
      section[SmoothCloseKey] = _smoothClose;
      section[ReplaceOriginalKey] = _replaceOriginal;
      section[SmoothKey] = _smooth;
      section[IgnoreShortEndsKey] = _ignoreShortEnds;
    });
  }

  private static bool TryGetJoinModeIndexFromShortcut(string shortcut, out int joinModeIndex)
  {
    joinModeIndex = -1;
    if (string.IsNullOrWhiteSpace(shortcut))
      return false;

    shortcut = shortcut.Trim();

    for (int i = 0; i < JoinModes.Length; i++)
    {
      var joinMode = JoinModes[i];
      for (int len = 1; len <= joinMode.Length; len++)
      {
        if (string.Equals(shortcut, joinMode[..len], StringComparison.OrdinalIgnoreCase))
        {
          joinModeIndex = i;
          return true;
        }
      }
    }

    return false;
  }

  /// <summary>
  /// Gets selected curves and/or points plus join mode, with dynamic preview while editing options.
  /// </summary>
  private static Result TryGetSelectedSegmentsAndJoinMode(
    RhinoDoc doc,
    out List<Segment> segments,
    out string joinMode,
    out bool smoothClose,
    out bool smooth)
  {
    segments    = new List<Segment>();
    joinMode    = JoinModes[Math.Max(0, Math.Min(_joinModeIndex, JoinModes.Length - 1))];
    smoothClose = _smoothClose;
    smooth      = _smooth;

    var tolerance = doc.ModelAbsoluteTolerance;
    var go = new GetObject();
    go.EnableTransparentCommands(true);
    go.SetCommandPrompt("Select curves and/or points to convert to InterpCrv");
    go.GeometryFilter = ObjectType.Curve | ObjectType.Point;
    go.AcceptNothing(true);
    go.AcceptString(true);
    go.EnablePreSelect(true, true);
    go.EnableClearObjectsOnEntry(false);
    go.EnableUnselectObjectsOnExit(false);
    go.DeselectAllBeforePostSelect = false;

    var preview = new InterpPreviewConduit(doc, joinMode, smoothClose, tolerance)
    {
      Enabled = true
    };

    var preselectedWaitingForEnter = false;
    // Tracks current selection so conditional options can be shown/hidden per-iteration.
    var currentSegments = new List<Segment>();
    doc.Views.Redraw();

    try
    {
      while (true)
      {
        bool isNoneJoin     = string.Equals(joinMode, "None", StringComparison.OrdinalIgnoreCase);
        bool smoothRelevant = !isNoneJoin && currentSegments.Count >= 2;
        bool smoothCloseRelevant = false;
        if (currentSegments.Count > 0)
        {
          foreach (var grp in SegmentGroupsForMode(currentSegments, joinMode, tolerance))
          {
            if (grp.Count == 0) continue;
            var chain = string.Equals(joinMode, "All", StringComparison.OrdinalIgnoreCase)
              ? OrderSegmentsByClosestEndpointPairs(grp, tolerance)
              : OrderSegmentsAsChain(grp, tolerance);
            if (IsClosedOutput(grp, chain, tolerance)) { smoothCloseRelevant = true; break; }
          }
        }

        go.ClearCommandOptions();
        var joinOptionIndex = go.AddOptionList("Join", JoinModes, _joinModeIndex);
        var ignoreShortEndsOption = new OptionToggle(_ignoreShortEnds, "No", "Yes");
        go.AddOptionToggle("IgnoreShortEnds", ref ignoreShortEndsOption);
        var replaceOriginalOption      = new OptionToggle(_replaceOriginal, "No", "Yes");
        var replaceOriginalOptionIndex = go.AddOptionToggle("ReplaceOriginal", ref replaceOriginalOption);
        // Smooth and SmoothClose are only shown when they affect the current selection.
        var smoothOption      = new OptionToggle(_smooth, "No", "Yes");
        var smoothOptionIndex = smoothRelevant ? go.AddOptionToggle("Smooth", ref smoothOption) : -1;
        var smoothCloseOption      = new OptionToggle(_smoothClose, "No", "Yes");
        var smoothCloseOptionIndex = smoothCloseRelevant ? go.AddOptionToggle("SmoothClose", ref smoothCloseOption) : -1;

        var getResult = go.GetMultiple(1, 0);
        if (go.CommandResult() != Result.Success)
          return go.CommandResult();

        if (getResult == GetResult.Option)
        {
          var option = go.Option();

          if (ignoreShortEndsOption.CurrentValue != _ignoreShortEnds)
          {
            _ignoreShortEnds = ignoreShortEndsOption.CurrentValue;
            currentSegments = SegmentsFromDocumentSelection(doc, joinMode);
            doc.Views.Redraw();
            SavePersistedOptions();
          }

          if (smoothOptionIndex >= 0 && smoothOption.CurrentValue != _smooth)
          {
            _smooth = smoothOption.CurrentValue;
            smooth  = _smooth;
            Log.Write("vCurveToSpline", $"Smooth -> {_smooth}");
            preview.SetSmooth(_smooth);
            doc.Views.Redraw();
            SavePersistedOptions();
          }

          if (smoothCloseOptionIndex >= 0 && smoothCloseOption.CurrentValue != _smoothClose)
          {
            _smoothClose = smoothCloseOption.CurrentValue;
            smoothClose = _smoothClose;
            Log.Write("vCurveToSpline", $"SmoothClose -> {_smoothClose}");
            preview.SetSmoothClose(_smoothClose);
            doc.Views.Redraw();
            SavePersistedOptions();
          }

          if (replaceOriginalOption.CurrentValue != _replaceOriginal)
          {
            _replaceOriginal = replaceOriginalOption.CurrentValue;
            Log.Write("vCurveToSpline", $"ReplaceOriginal -> {_replaceOriginal}");
            SavePersistedOptions();
          }

          if (option != null && option.Index == joinOptionIndex)
          {
            _joinModeIndex = option.CurrentListOptionIndex;
            joinMode = JoinModes[Math.Max(0, Math.Min(_joinModeIndex, JoinModes.Length - 1))];
            Log.Write("vCurveToSpline", $"Join -> {joinMode}");
            preview.SetJoinMode(joinMode);
            doc.Views.Redraw();
            SavePersistedOptions();
          }
          continue;
        }

        if (getResult == GetResult.String)
        {
          var shortcut = (go.StringResult() ?? string.Empty).Trim();
          // Allow toggling hidden Smooth/SmoothClose by typing them when not shown.
          if ("SmoothClose".StartsWith(shortcut, StringComparison.OrdinalIgnoreCase) &&
              !string.Equals(shortcut, "Smooth", StringComparison.OrdinalIgnoreCase) &&
              shortcut.Length >= 7)
          {
            _smoothClose = !_smoothClose; smoothClose = _smoothClose;
            Log.Write("vCurveToSpline", $"SmoothClose shortcut -> {_smoothClose}");
            preview.SetSmoothClose(_smoothClose); doc.Views.Redraw(); SavePersistedOptions();
          }
          else if ("Smooth".StartsWith(shortcut, StringComparison.OrdinalIgnoreCase) &&
                   shortcut.Length >= 2 &&
                   !("SmoothClose".StartsWith(shortcut, StringComparison.OrdinalIgnoreCase) && shortcut.Length > "Smooth".Length))
          {
            _smooth = !_smooth; smooth = _smooth;
            Log.Write("vCurveToSpline", $"Smooth shortcut -> {_smooth}");
            preview.SetSmooth(_smooth); doc.Views.Redraw(); SavePersistedOptions();
          }
          else if (TryGetJoinModeIndexFromShortcut(shortcut, out var shortcutJoinModeIndex))
          {
            _joinModeIndex = shortcutJoinModeIndex;
            joinMode = JoinModes[_joinModeIndex];
            Log.Write("vCurveToSpline", $"Join shortcut -> {joinMode}");
            preview.SetJoinMode(joinMode);
            doc.Views.Redraw();
            SavePersistedOptions();
          }
          continue;
        }

        if (getResult == GetResult.Object)
        {
          segments = SegmentsFromDocumentSelection(doc, joinMode);
          currentSegments = segments;
          Log.Write("vCurveToSpline", $"Object: segments={segments.Count} preselected={go.ObjectsWerePreselected}");
          preview.SetJoinMode(joinMode);
          preview.SetSmoothClose(smoothClose);
          preview.SetSmooth(smooth);
          doc.Views.Redraw();

          if (go.ObjectsWerePreselected && !preselectedWaitingForEnter)
          {
            preselectedWaitingForEnter = true;
            go.EnablePreSelect(false, true);
            continue;
          }

          if (segments.Count > 0)
            return Result.Success;

          continue;
        }

        if (getResult == GetResult.Nothing)
        {
          segments = SegmentsFromDocumentSelection(doc, joinMode);
          Log.Write("vCurveToSpline", $"Nothing: segments={segments.Count}");
          return segments.Count > 0 ? Result.Success : Result.Cancel;
        }

        if (getResult == GetResult.Cancel)
          return Result.Cancel;

        return Result.Cancel;
      }
    }
    finally
    {
      preview.Enabled = false;
      doc.Views.Redraw();
    }
  }

  /// <summary>
  /// Returns selected curve and point objects from the document selection set.
  /// </summary>
  private static List<RhinoObject> SelectedGeometryObjects(RhinoDoc doc)
  {
    var result = new List<RhinoObject>();
    var seenIds = new HashSet<Guid>();

    foreach (var rhinoObject in doc.Objects.GetSelectedObjects(false, false))
    {
      if (rhinoObject == null)
        continue;
      if (!seenIds.Add(rhinoObject.Id))
        continue;
      if (rhinoObject.Geometry is Curve || rhinoObject.Geometry is Rhino.Geometry.Point)
        result.Add(rhinoObject);
    }

    return result;
  }

  // Find physical free ends before Join=All introduces connections across gaps.
  // A null span omits a separate return; partial spans are taken from temporary geometry only.
  private static Interval?[] BodySpans(GeometryBase[] geometry, bool join, double tolerance, double maxLength, double maxDot)
  {
    var spans = new Interval?[geometry.Length];
    var ends = new Point3d[2 * geometry.Length];
    for (int i = 0; i < geometry.Length; i++)
    {
      if (geometry[i] is Curve curve)
      {
        spans[i] = curve.Domain;
        ends[2*i] = curve.PointAtStart;
        ends[2*i+1] = curve.PointAtEnd;
      }
      else if (geometry[i] is Rhino.Geometry.Point point)
        ends[2*i] = ends[2*i+1] = point.Location;
    }
    var nodes = new int[ends.Length];
    OrderedPointIndex.Collect(ends, tolerance, nodes);
    var contacts = Enumerable.Range(0, ends.Length).ToLookup(index => nodes[index]);

    for (int i = 0; i < geometry.Length; i++)
    {
      if (geometry[i] is not Curve curve || curve.IsClosed || PointsMatch(ends[2*i], ends[2*i+1], tolerance)) continue;
      var start = contacts[nodes[2*i]];
      var end = contacts[nodes[2*i+1]];
      bool freeStart = start.Count() == 1, freeEnd = end.Count() == 1;
      if (!freeStart && !freeEnd) continue;

      // A separate line counts only at an unbranched joint with a longer curve.
      if (join && freeStart != freeEnd && curve.IsLinear(tolerance))
      {
        var joint = freeStart ? end : start;
        if (joint.Count() == 2 && curve.GetLength() <= maxLength)
        {
          int other = joint.First(index => index/2 != i);
          if (geometry[other/2] is Curve neighbor && neighbor.GetLength() > curve.GetLength() + tolerance &&
              Perpendicular(freeStart ? curve.TangentAtEnd : curve.TangentAtStart,
                other%2 == 0 ? neighbor.TangentAtStart : neighbor.TangentAtEnd))
            spans[i] = null;
        }
        continue;
      }

      var domain = curve.Domain;
      double a = freeStart ? AfterReturn(curve, domain.T0, domain.T1) : domain.T0;
      double b = freeEnd ? AfterReturn(curve, domain.T1, domain.T0) : domain.T1;
      if (a >= b || (a == domain.T0 && b == domain.T1)) continue;
      var body = new Interval(a,b);
      if (curve.GetLength(body) > tolerance) spans[i] = body;
    }
    return spans;

    bool Perpendicular(Vector3d a, Vector3d b) =>
      a.Unitize() && b.Unitize() && Math.Abs(a * b) <= maxDot;

    double AfterReturn(Curve curve, double from, double to)
    {
      // Measure the actual curve, not the first leg of its NURBS control polygon.
      if (!curve.GetNextDiscontinuity(Continuity.G1_continuous, from, to, maxDot, 0, out double kink))
        return from;
      var span = new Interval(Math.Min(from,kink), Math.Max(from,kink));
      double length = curve.GetLength(span);
      if (length <= tolerance || length > maxLength || curve.GetLength() <= 2*length + tolerance) return from;
      var before = curve.DerivativeAt(kink, 1, CurveEvaluationSide.Below);
      var after = curve.DerivativeAt(kink, 1, CurveEvaluationSide.Above);
      return before is { Length: > 1 } && after is { Length: > 1 } && Perpendicular(before[1],after[1]) ? kink : from;
    }
  }

  private static List<Segment> SegmentsFromObjects(IEnumerable<RhinoObject> objects, RhinoDoc doc, string joinMode)
  {
    var tolerance = doc.ModelAbsoluteTolerance;
    var geometry = objects.Select(obj => obj.Geometry).ToArray();
    Interval?[]? spans = null;
    if (_ignoreShortEnds)
    {
      double length = CommandDefaults.Get(OptionsSectionName, "vTools.Commands.vCurveToSpline.ShortEndLengthInches", ShortEndLengthInches);
      double angle = CommandDefaults.Get(OptionsSectionName, "vTools.Commands.vCurveToSpline.ShortEndAngleToleranceDegrees", ShortEndAngleToleranceDegrees);
      if (!double.IsFinite(length) || length <= 0) length = ShortEndLengthInches;
      if (!(angle >= 0 && angle < 90)) angle = ShortEndAngleToleranceDegrees;
      spans = BodySpans(geometry, joinMode != "None", tolerance,
        length * RhinoMath.UnitScale(UnitSystem.Inches, doc.ModelUnitSystem) + RhinoMath.ZeroTolerance,
        Math.Sin(RhinoMath.ToRadians(angle)) + RhinoMath.ZeroTolerance);
    }
    var segments = new List<Segment>();
    for (int index = 0; index < geometry.Length; index++)
    {
      if (geometry[index] is Curve source)
      {
        if (spans != null && !spans[index].HasValue) continue;
        using var trimmed = spans != null && spans[index] is Interval span && span != source.Domain
          ? source.Trim(span) : null;
        var curve = trimmed ?? source;
        using var nurbs = curve.ToNurbsCurve();
        if (nurbs == null) continue;
        var pts = new List<Point3d>(nurbs.Points.Count);
        for (var i = 0; i < nurbs.Points.Count; i++)
          pts.Add(nurbs.Points[i].Location);
        if (pts.Count >= 1)
        {
          var isClosed = curve.IsClosed ||
            PointsMatch(curve.PointAtStart, curve.PointAtEnd, tolerance);
          segments.Add(new Segment(pts, curve.PointAtStart, curve.PointAtEnd, isClosed));
        }
      }
      else if (geometry[index] is Rhino.Geometry.Point point)
      {
        segments.Add(new Segment(new[] { point.Location }, point.Location, point.Location, false));
      }
    }
    return segments;
  }

  /// <summary>
  /// Builds a Segment list from the current document selection (unordered fallback).
  /// </summary>
  private static List<Segment> SegmentsFromDocumentSelection(RhinoDoc doc, string joinMode)
    => SegmentsFromObjects(SelectedGeometryObjects(doc), doc, joinMode);

  /// <summary>
  /// Builds interpolated curves according to selected join mode.
  /// </summary>
  private static List<Curve> BuildInterpCurves(
    IReadOnlyList<Segment> segments,
    string joinMode,
    bool smoothClose,
    bool smooth,
    double tolerance)
  {
    var interpCurves = new List<Curve>();
    bool isNone = string.Equals(joinMode, "None", StringComparison.OrdinalIgnoreCase);

    foreach (var group in SegmentGroupsForMode(segments, joinMode, tolerance))
    {
      if (group.Count == 0)
        continue;

      var orderedChain = string.Equals(joinMode, "All", StringComparison.OrdinalIgnoreCase)
        ? OrderSegmentsByClosestEndpointPairs(group, tolerance)
        : OrderSegmentsAsChain(group, tolerance);

      // Smooth=No on a joined group: create one InterpCrv per segment then join (kinks preserved).
      if (!smooth && !isNone && orderedChain.Count > 1)
      {
        var pieces = new List<Curve>();
        foreach (var (segIndex, reverse) in orderedChain)
        {
          var singleChain = new List<(int, bool)> { (segIndex, reverse) };
          var pts = BuildInterpPoints(group, singleChain, tolerance, false);
          var piece = CreateInterpCurve(pts, group[segIndex].IsClosed, false, tolerance);
          if (piece != null) pieces.Add(piece);
        }
        var joined = Curve.JoinCurves(pieces, tolerance);
        if (joined != null)
          foreach (var c in joined) interpCurves.Add(c);
        continue;
      }

      var closedOutput = IsClosedOutput(group, orderedChain, tolerance);
      var interpPoints = BuildInterpPoints(group, orderedChain, tolerance, closedOutput && !smoothClose);
      var interpCurve  = CreateInterpCurve(interpPoints, closedOutput, smoothClose, tolerance);
      if (interpCurve != null)
        interpCurves.Add(interpCurve);
    }

    return interpCurves;
  }

  /// <summary>
  /// Splits segments into per-output groups based on join mode.
  /// </summary>
  private static List<List<Segment>> SegmentGroupsForMode(IReadOnlyList<Segment> segments, string joinMode, double tolerance)
  {
    if (segments.Count == 0)
      return new List<List<Segment>>();

    if (string.Equals(joinMode, "None", StringComparison.OrdinalIgnoreCase))
      return segments.Select(s => new List<Segment> { s }).ToList();

    if (string.Equals(joinMode, "Connected", StringComparison.OrdinalIgnoreCase))
      return GroupTouchingSegments(segments, tolerance);

    return new List<List<Segment>> { segments.ToList() };
  }

  /// <summary>
  /// Returns true when either endpoint pair of two segments is within tolerance.
  /// </summary>
  private static bool SegmentsTouch(Segment a, Segment b, double tolerance)
  {
    return PointsMatch(a.Start, b.Start, tolerance) ||
           PointsMatch(a.Start, b.End,   tolerance) ||
           PointsMatch(a.End,   b.Start, tolerance) ||
           PointsMatch(a.End,   b.End,   tolerance);
  }

  /// <summary>
  /// Returns true when the ordered output should be interpolated as a closed loop.
  /// </summary>
  private static bool IsClosedOutput(
    IReadOnlyList<Segment> segments,
    IReadOnlyList<(int SegmentIndex, bool Reverse)> orderedChain,
    double tolerance)
  {
    if (orderedChain.Count == 0)
      return false;

    if (orderedChain.Count == 1)
      return segments[orderedChain[0].SegmentIndex].IsClosed;

    var first = orderedChain[0];
    var last = orderedChain[^1];
    var chainStart = first.Reverse
      ? segments[first.SegmentIndex].End
      : segments[first.SegmentIndex].Start;
    var chainEnd = last.Reverse
      ? segments[last.SegmentIndex].Start
      : segments[last.SegmentIndex].End;

    return PointsMatch(chainStart, chainEnd, tolerance);
  }

  /// <summary>
  /// Groups segments into connected components by endpoint touching.
  /// </summary>
  private static List<List<Segment>> GroupTouchingSegments(IReadOnlyList<Segment> segments, double tolerance)
  {
    var count = segments.Count;
    if (count <= 1)
      return new List<List<Segment>> { segments.ToList() };

    var adjacency = new List<int>[count];
    for (var i = 0; i < count; i++)
      adjacency[i] = new List<int>();

    for (var i = 0; i < count; i++)
    {
      for (var j = i + 1; j < count; j++)
      {
        if (!SegmentsTouch(segments[i], segments[j], tolerance))
          continue;

        adjacency[i].Add(j);
        adjacency[j].Add(i);
      }
    }

    var visited = new bool[count];
    var groups = new List<List<Segment>>();

    for (var start = 0; start < count; start++)
    {
      if (visited[start])
        continue;

      var stack = new Stack<int>();
      stack.Push(start);
      visited[start] = true;

      var group = new List<Segment>();
      while (stack.Count > 0)
      {
        var index = stack.Pop();
        group.Add(segments[index]);

        foreach (var neighbor in adjacency[index])
        {
          if (visited[neighbor])
            continue;
          visited[neighbor] = true;
          stack.Push(neighbor);
        }
      }

      groups.Add(group);
    }

    return groups;
  }

  /// <summary>
  /// Orders one segment group into a path by using actual endpoint connectivity.
  /// For open chains, it follows the endpoint graph so start/end are detected from geometry,
  /// not from original curve direction. Closed loops fall back to the original tour logic.
  /// </summary>
  private static List<(int SegmentIndex, bool Reverse)> OrderSegmentsAsChain(IReadOnlyList<Segment> segments, double tolerance)
  {
    var count = segments.Count;
    if (count == 1)
      return new List<(int, bool)> { (0, false) };

    if (TryBuildOpenPath(segments, tolerance, out var openPath))
      return openPath;

    // Fallback: greedy nearest-neighbour closed tour (start from 0 — arbitrary for a tour).
    var tour = new List<(int SegmentIndex, bool Reverse)>(count);
    var remaining = new HashSet<int>(Enumerable.Range(0, count));
    tour.Add((0, false));
    remaining.Remove(0);

    while (remaining.Count > 0)
    {
      var (si, rev) = tour[tour.Count - 1];
      var currentExit = rev ? segments[si].Start : segments[si].End;

      (int Si, bool Rev, Point3d Exit)? best = null;
      double? bestDist = null;

      foreach (var ci in remaining)
      {
        foreach (var flip in new[] { false, true })
        {
          var entry = flip ? segments[ci].End   : segments[ci].Start;
          var exit  = flip ? segments[ci].Start : segments[ci].End;
          var d = currentExit.DistanceTo(entry);
          if (bestDist == null || d < bestDist.Value)
          { bestDist = d; best = (ci, flip, exit); }
        }
      }

      if (!best.HasValue) break;
      tour.Add((best.Value.Si, best.Value.Rev));
      remaining.Remove(best.Value.Si);
    }

    // Step 2: 2-opt improvement on the closed tour.
    Improve2OptTour(segments, tour);

    // Step 3: cut the longest edge in the tour — that gap is the intended open-path endpoint pair.
    var longestIdx = 0;
    var longestDist = 0.0;
    for (var i = 0; i < count; i++)
    {
      var next = (i + 1) % count;
      var exitPt  = tour[i].Reverse  ? segments[tour[i].SegmentIndex].Start  : segments[tour[i].SegmentIndex].End;
      var entryPt = tour[next].Reverse ? segments[tour[next].SegmentIndex].End : segments[tour[next].SegmentIndex].Start;
      var d = exitPt.DistanceTo(entryPt);
      if (d > longestDist) { longestDist = d; longestIdx = i; }
    }

    var path = new List<(int, bool)>(count);
    for (var i = 0; i < count; i++)
      path.Add(tour[(longestIdx + 1 + i) % count]);

    return path;
  }

private readonly struct SegmentEndpoint
{
  public int SegmentIndex { get; }
  public bool IsStart { get; }

  public SegmentEndpoint(int segmentIndex, bool isStart)
  {
    SegmentIndex = segmentIndex;
    IsStart = isStart;
  }

  public Point3d Point(IReadOnlyList<Segment> segments) =>
    IsStart ? segments[SegmentIndex].Start : segments[SegmentIndex].End;
}

private readonly struct EndpointPair
{
  public SegmentEndpoint A { get; }
  public SegmentEndpoint B { get; }
  public double Distance { get; }

  public EndpointPair(SegmentEndpoint a, SegmentEndpoint b, double distance)
  {
    A = a;
    B = b;
    Distance = distance;
  }
}

private sealed class DisjointSet
{
  private readonly int[] _parent;

  public DisjointSet(int count)
  {
    _parent = Enumerable.Range(0, count).ToArray();
  }

  public int Find(int value)
  {
    while (_parent[value] != value)
    {
      _parent[value] = _parent[_parent[value]];
      value = _parent[value];
    }

    return value;
  }

  public void Union(int a, int b)
  {
    var rootA = Find(a);
    var rootB = Find(b);
    if (rootA != rootB)
      _parent[rootB] = rootA;
  }
}

private static List<(int SegmentIndex, bool Reverse)> OrderSegmentsByClosestEndpointPairs(
  IReadOnlyList<Segment> segments,
  double tolerance)
{
  var count = segments.Count;
  if (count <= 1)
    return new List<(int, bool)> { (0, false) };

  // Build all possible endpoint-to-endpoint connections between different curves.
  var candidates = new List<EndpointPair>();

  for (var i = 0; i < count; i++)
  {
    var iStart = new SegmentEndpoint(i, true);
    var iEnd   = new SegmentEndpoint(i, false);

    for (var j = i + 1; j < count; j++)
    {
      var jStart = new SegmentEndpoint(j, true);
      var jEnd   = new SegmentEndpoint(j, false);

      candidates.Add(new EndpointPair(iStart, jStart, iStart.Point(segments).DistanceTo(jStart.Point(segments))));
      candidates.Add(new EndpointPair(iStart, jEnd,   iStart.Point(segments).DistanceTo(jEnd.Point(segments))));
      candidates.Add(new EndpointPair(iEnd,   jStart, iEnd.Point(segments).DistanceTo(jStart.Point(segments))));
      candidates.Add(new EndpointPair(iEnd,   jEnd,   iEnd.Point(segments).DistanceTo(jEnd.Point(segments))));
    }
  }

  candidates.Sort((a, b) => a.Distance.CompareTo(b.Distance));

  // Pick N-1 closest endpoint pairs while preventing:
  // - one endpoint being used twice
  // - one curve having more than two neighbors
  // - cycles
  var endpointUsed = new bool[count, 2]; // 0=start, 1=end
  var segmentDegree = new int[count];
  var dsu = new DisjointSet(count);
  var connectors = new List<EndpointPair>();

  foreach (var candidate in candidates)
  {
    var a = candidate.A;
    var b = candidate.B;

    var aSlot = a.IsStart ? 0 : 1;
    var bSlot = b.IsStart ? 0 : 1;

    if (endpointUsed[a.SegmentIndex, aSlot])
      continue;

    if (endpointUsed[b.SegmentIndex, bSlot])
      continue;

    if (segmentDegree[a.SegmentIndex] >= 2)
      continue;

    if (segmentDegree[b.SegmentIndex] >= 2)
      continue;

    if (dsu.Find(a.SegmentIndex) == dsu.Find(b.SegmentIndex))
      continue;

    connectors.Add(candidate);

    endpointUsed[a.SegmentIndex, aSlot] = true;
    endpointUsed[b.SegmentIndex, bSlot] = true;

    segmentDegree[a.SegmentIndex]++;
    segmentDegree[b.SegmentIndex]++;

    dsu.Union(a.SegmentIndex, b.SegmentIndex);

    if (connectors.Count == count - 1)
      break;
  }

  if (connectors.Count != count - 1)
    return OrderSegmentsAsChain(segments, tolerance);

  // Build adjacency from selected endpoint pairs.
  var bySegment = new List<EndpointPair>[count];
  for (var i = 0; i < count; i++)
    bySegment[i] = new List<EndpointPair>();

  foreach (var connector in connectors)
  {
    bySegment[connector.A.SegmentIndex].Add(connector);
    bySegment[connector.B.SegmentIndex].Add(connector);
  }

  // The spline endpoints are the two curves with only one paired endpoint.
  var startSegment = -1;
  for (var i = 0; i < count; i++)
  {
    if (bySegment[i].Count == 1)
    {
      startSegment = i;
      break;
    }
  }

  if (startSegment < 0)
    return OrderSegmentsAsChain(segments, tolerance);

  var result = new List<(int SegmentIndex, bool Reverse)>(count);
  var visited = new bool[count];

  var currentSegment = startSegment;
  var currentConnector = bySegment[currentSegment][0];
  var connectedEndpoint = EndpointForSegment(currentConnector, currentSegment);

  // Start at the unpaired outside end, exit through the paired closest end.
  var reverse = connectedEndpoint.IsStart;
  result.Add((currentSegment, reverse));
  visited[currentSegment] = true;

  var exitIsStart = reverse;

  while (result.Count < count)
  {
    EndpointPair? nextConnector = null;

    foreach (var connector in bySegment[currentSegment])
    {
      var endpoint = EndpointForSegment(connector, currentSegment);
      if (endpoint.IsStart == exitIsStart)
      {
        nextConnector = connector;
        break;
      }
    }

    if (!nextConnector.HasValue)
      break;

    var nextEndpoint = OtherEndpoint(nextConnector.Value, currentSegment);
    var nextSegment = nextEndpoint.SegmentIndex;

    if (visited[nextSegment])
      break;

    // Enter the next curve through the endpoint paired to the previous curve.
    // If entry is the curve end, reverse it so the oriented points start there.
    var nextReverse = !nextEndpoint.IsStart;

    result.Add((nextSegment, nextReverse));
    visited[nextSegment] = true;

    currentSegment = nextSegment;

    // Continue from the opposite end of the current curve.
    exitIsStart = nextReverse;
  }

  if (result.Count != count)
    return OrderSegmentsAsChain(segments, tolerance);

  return result;
}

private static SegmentEndpoint EndpointForSegment(EndpointPair pair, int segmentIndex)
{
  if (pair.A.SegmentIndex == segmentIndex)
    return pair.A;

  return pair.B;
}

private static SegmentEndpoint OtherEndpoint(EndpointPair pair, int segmentIndex)
{
  if (pair.A.SegmentIndex == segmentIndex)
    return pair.B;

  return pair.A;
}
  private static bool TryBuildOpenPath(IReadOnlyList<Segment> segments, double tolerance, out List<(int SegmentIndex, bool Reverse)> path)
  {
    var count = segments.Count;
    var nodes = new List<Point3d>();
    var startNode = new int[count];
    var endNode = new int[count];

    for (var i = 0; i < count; i++)
    {
      startNode[i] = GetOrAddEquivalentNode(nodes, segments[i].Start, tolerance);
      endNode[i] = GetOrAddEquivalentNode(nodes, segments[i].End, tolerance);
    }

    var adjacency = new List<List<int>>(nodes.Count);
    for (var i = 0; i < nodes.Count; i++)
      adjacency.Add(new List<int>());

    for (var i = 0; i < count; i++)
    {
      adjacency[startNode[i]].Add(i);
      if (endNode[i] != startNode[i])
        adjacency[endNode[i]].Add(i);
    }

    var endpoints = new List<int>();
    for (var i = 0; i < adjacency.Count; i++)
    {
      if (adjacency[i].Count == 1)
        endpoints.Add(i);
      else if (adjacency[i].Count > 2)
      {
        path = default!;
        return false; // not a simple path
      }
    }

    if (endpoints.Count != 2)
    {
      path = default!;
      return false;
    }

    path = new List<(int SegmentIndex, bool Reverse)>(count);
    var visited = new bool[count];
    var currentNode = endpoints[0];

    while (true)
    {
      var nextSegment = -1;
      foreach (var si in adjacency[currentNode])
      {
        if (!visited[si])
        {
          nextSegment = si;
          break;
        }
      }

      if (nextSegment == -1)
        break;

      var reverse = startNode[nextSegment] != currentNode;
      path.Add((nextSegment, reverse));
      visited[nextSegment] = true;
      currentNode = reverse ? startNode[nextSegment] : endNode[nextSegment];
    }

    if (path.Count != count)
    {
      path = default!;
      return false;
    }

    return true;
  }

  private static int GetOrAddEquivalentNode(List<Point3d> nodes, Point3d point, double tolerance)
  {
    for (var i = 0; i < nodes.Count; i++)
    {
      if (PointsMatch(nodes[i], point, tolerance))
        return i;
    }
    nodes.Add(point);
    return nodes.Count - 1;
  }

  /// <summary>
  /// 2-opt improvement on a closed tour. Reverses sub-tour [i+1..j] when it shortens total length.
  /// </summary>
  private static void Improve2OptTour(IReadOnlyList<Segment> segments, List<(int SegmentIndex, bool Reverse)> tour)
  {
    var count = tour.Count;
    if (count < 4) return;

    Point3d Entry(int idx)
    {
      var (si, rev) = tour[idx];
      return rev ? segments[si].End : segments[si].Start;
    }

    Point3d Exit(int idx)
    {
      var (si, rev) = tour[idx];
      return rev ? segments[si].Start : segments[si].End;
    }

    var improved = true;
    while (improved)
    {
      improved = false;
      for (var i = 0; i < count - 1; i++)
      {
        for (var j = i + 2; j < count; j++)
        {
          if (i == 0 && j == count - 1) continue; // same edge, skip

          var ni = (i + 1) % count;
          var nj = (j + 1) % count;

          var before = Exit(i).DistanceTo(Entry(ni)) + Exit(j).DistanceTo(Entry(nj));
          var after  = Exit(i).DistanceTo(Exit(j))   + Entry(ni).DistanceTo(Entry(nj));

          if (after < before - 1e-10)
          {
            var lo = ni;
            var hi = j;
            while (lo < hi)
            {
              var tmp = (tour[lo].SegmentIndex, !tour[lo].Reverse);
              tour[lo] = (tour[hi].SegmentIndex, !tour[hi].Reverse);
              tour[hi] = tmp;
              lo++; hi--;
            }
            if (lo == hi)
              tour[lo] = (tour[lo].SegmentIndex, !tour[lo].Reverse);

            improved = true;
          }
        }
      }
    }
  }

  /// <summary>
  /// Builds ordered interpolation points from the oriented segment chain.
  /// </summary>
  private static List<Point3d> BuildInterpPoints(
    IReadOnlyList<Segment> segments,
    IReadOnlyList<(int SegmentIndex, bool Reverse)> orderedChain,
    double tolerance,
    bool closeWithKink)
  {
    var interpPoints = new List<Point3d>();

    foreach (var (segIndex, reverse) in orderedChain)
    {
      var segPoints = segments[segIndex].OrientedPoints(reverse);
      if (segPoints.Count == 0)
        continue;

      if (interpPoints.Count > 0 && PointsMatch(interpPoints[^1], segPoints[0], tolerance))
        interpPoints.AddRange(segPoints.Skip(1));
      else
        interpPoints.AddRange(segPoints);
    }

    if (interpPoints.Count > 2 && closeWithKink)
    {
      if (!PointsMatch(interpPoints[0], interpPoints[^1], tolerance))
        interpPoints.Add(interpPoints[0]);
    }
    else if (interpPoints.Count > 2 && PointsMatch(interpPoints[0], interpPoints[^1], tolerance))
    {
      interpPoints.RemoveAt(interpPoints.Count - 1);
    }

    return interpPoints;
  }

  /// <summary>
  /// Creates one interpolated curve from a point chain.
  /// </summary>
  private static Curve? CreateInterpCurve(
    IReadOnlyList<Point3d> interpPoints,
    bool closed,
    bool smoothClose,
    double tolerance)
  {
    if (interpPoints.Count < 2)
      return null;

    static int DegreeFor(int pointCount)
    {
      var degree = 3;
      if (pointCount <= degree)
        degree = Math.Max(1, pointCount - 1);
      return degree;
    }

    if (closed && smoothClose)
    {
      var smoothCurve = Curve.CreateInterpolatedCurve(
        interpPoints,
        DegreeFor(interpPoints.Count),
        CurveKnotStyle.ChordPeriodic);

      if (smoothCurve?.IsClosed == true)
        return smoothCurve;

      Log.Write("vCurveToSpline", "SmoothClose periodic interpolation did not return a closed curve; falling back to kinked close.");
    }

    var curvePoints = interpPoints;
    if (closed && (interpPoints.Count < 2 || !PointsMatch(interpPoints[0], interpPoints[^1], tolerance)))
    {
      var copiedPoints = interpPoints.ToList();
      copiedPoints.Add(copiedPoints[0]);
      curvePoints = copiedPoints;
    }

    var curve = Curve.CreateInterpolatedCurve(
      curvePoints,
      DegreeFor(curvePoints.Count),
      CurveKnotStyle.Chord);

    if (closed && curve != null && !curve.IsClosed)
      curve.MakeClosed(tolerance);

    return curve;
  }

  private static bool PointsMatch(Point3d a, Point3d b, double tolerance)
    => a.DistanceTo(b) <= tolerance;

  /// <summary>
  /// Lightweight viewport conduit that previews interpolated output from current selection.
  /// </summary>
  private sealed class InterpPreviewConduit : DisplayConduit
  {
    private readonly RhinoDoc _doc;
    private readonly double _tolerance;
    private readonly Color _color = Color.OrangeRed;
    private string _joinMode;
    private bool _smoothClose;
    private bool _smooth;
    private string _selectionSignature = string.Empty;
    private List<Curve> _previewCurves = new();

    public InterpPreviewConduit(RhinoDoc doc, string joinMode, bool smoothClose, double tolerance)
    {
      _doc = doc;
      _joinMode = joinMode;
      _smoothClose = smoothClose;
      _smooth = vCurveToSpline._smooth;
      _tolerance = tolerance;
    }

    /// <summary>
    /// Updates the active preview join mode.
    /// </summary>
    public void SetJoinMode(string joinMode)
    {
      _joinMode = joinMode;
      _selectionSignature = string.Empty;
    }

    public void SetSmoothClose(bool smoothClose)
    {
      _smoothClose = smoothClose;
      _selectionSignature = string.Empty;
    }

    public void SetSmooth(bool smooth)
    {
      _smooth = smooth;
      _selectionSignature = string.Empty;
    }

    /// <summary>
    /// Draws current cached preview curves.
    /// </summary>
    protected override void DrawForeground(DrawEventArgs e)
    {
      RefreshCacheIfNeeded();

      foreach (var curve in _previewCurves)
        PreviewDisplay.DrawCurve(e.Display, curve, _color, 2);
    }

    /// <summary>
    /// Rebuilds preview only when selection or join mode changed.
    /// </summary>
    private void RefreshCacheIfNeeded()
    {
      var selectedObjects = SelectedGeometryObjects(_doc);
      var signature = BuildSignature(selectedObjects, _joinMode, _smoothClose, _smooth);
      if (string.Equals(signature, _selectionSignature, StringComparison.Ordinal))
        return;

      _selectionSignature = signature;
      _previewCurves = BuildInterpCurves(SegmentsFromObjects(selectedObjects, _doc, _joinMode), _joinMode, _smoothClose, _smooth, _tolerance);
    }

    private static string BuildSignature(IEnumerable<RhinoObject> objects, string joinMode, bool smoothClose, bool smooth)
    {
      var ids = string.Join("|", objects.Select(obj => obj.Id.ToString("N")));
      return joinMode + "::" + smoothClose + "::" + smooth + "::" + _ignoreShortEnds + "::" + ids;
    }
  }
}
