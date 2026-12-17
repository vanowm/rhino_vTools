using System;
using System.Collections.Generic;
using System.Linq;
using Rhino;
using Rhino.Commands;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input;
using Rhino.Input.Custom;
using DrawingColor = System.Drawing.Color;

namespace vTools.Commands;

/// <summary>
/// Projects selected curves and points to a selected surface or polysurface.
/// </summary>
public sealed class vProjectToSurface : vToolsCommand
{
  // Defaults
  [CommandDefault(CommandName, "vTools.Commands.vProjectToSurface.DefaultSplit",
    "On: Keep projected curves separate for each target face.\nOff: Join touching projections across target faces.",
    OptionKeys = SplitKey, ApplyOnNextUse = true)]
  private const bool DefaultSplit = true; // True keeps projection pieces per face; false joins them across faces.

  private const string CommandName = "vProjectToSurface";
  private const string SplitKey = "split";

  public override string EnglishName => CommandName;

  protected override Result RunCommand(RhinoDoc doc, RunMode mode)
  {
    var tolerance = Math.Max(doc.ModelAbsoluteTolerance, RhinoMath.ZeroTolerance);
    var split = new OptionToggle(LoadSplit(), "No", "Yes");

    using var targets = PickTargetBreps(doc, split);
    if (targets == null)
      return Result.Cancel;

    if (targets.Faces.Length == 0)
    {
      RhinoApp.WriteLine($"{CommandName}: select at least one target surface or polysurface.");
      return Result.Nothing;
    }

    UnselectObjects(doc, targets.ObjectIds);

    var sources = PickSources(doc, targets.Faces, tolerance, split);
    if (sources == null)
      return Result.Cancel;

    if (sources.Count == 0)
    {
      RhinoApp.WriteLine($"{CommandName}: select at least one curve or point.");
      return Result.Nothing;
    }

    var outputIds = new List<Guid>();
    var skipped = 0;

    var undoRecord = doc.BeginUndoRecord(CommandName);
    try
    {
      foreach (var source in sources)
      {
        switch (source.Geometry)
        {
          case Curve curve:
            var curveIds = AddProjectedCurves(doc, curve, source.Attributes, targets.Faces, tolerance, split.CurrentValue);
            if (curveIds.Count == 0)
              skipped++;
            outputIds.AddRange(curveIds);
            break;

          case Point point:
            var pointId = AddProjectedPoint(doc, point.Location, source.Attributes, targets.Faces, tolerance);
            if (pointId == Guid.Empty)
              skipped++;
            else
              outputIds.Add(pointId);
            break;
        }
      }
    }
    finally
    {
      if (undoRecord > 0)
        doc.EndUndoRecord(undoRecord);
    }

    if (outputIds.Count == 0)
    {
      RhinoApp.WriteLine($"{CommandName}: no selected geometry touched the target surface.");
      return Result.Nothing;
    }

    doc.Objects.UnselectAll();
    foreach (var id in outputIds)
      doc.Objects.FindId(id)?.Select(true);

    doc.Views.Redraw();

    RhinoApp.WriteLine(
      $"{CommandName}: projected {outputIds.Count} object{(outputIds.Count == 1 ? "" : "s")}" +
      (skipped > 0 ? $" | skipped {skipped}" : ""));

    return Result.Success;
  }

  private static bool LoadSplit()
    => ToolsOptionStore.Read(CommandName, section =>
      ToolsOptionStore.TryGetBool(section, SplitKey, out var saved)
        ? saved
        : CommandDefaults.Get(CommandName, "vTools.Commands.vProjectToSurface.DefaultSplit", DefaultSplit));

  private static void SaveSplit(bool split)
    => _ = ToolsOptionStore.Update(CommandName, section => section[SplitKey] = split);

  private static List<SourceItem>? PickSources(
    RhinoDoc doc, IReadOnlyList<TargetFace> faces, double tolerance, OptionToggle split)
  {
    using var go = new GetObject();
    go.EnableTransparentCommands(true);
    go.SetCommandPrompt("Select curves and points to project. Press Enter to create");
    go.GeometryFilter = ObjectType.Curve | ObjectType.Point;
    go.SubObjectSelect = false;
    go.GroupSelect = true;
    go.AcceptNothing(true);
    go.EnablePreSelect(true, true);
    go.AlreadySelectedObjectSelect = true;
    go.EnableClearObjectsOnEntry(false);
    go.EnableUnselectObjectsOnExit(false);
    go.DeselectAllBeforePostSelect = false;
    go.AddOptionToggle("Split", ref split);

    using var preview = new ProjectionPreviewConduit(doc, faces, tolerance)
    {
      Split = split.CurrentValue,
      Enabled = true
    };

    EventHandler<RhinoObjectSelectionEventArgs> onSelectionChanged = (_, _) =>
    {
      preview.Invalidate();
      doc.Views.Redraw();
    };

    RhinoDoc.SelectObjects += onSelectionChanged;
    RhinoDoc.DeselectObjects += onSelectionChanged;

    var preselectedWaitingForEnter = false;
    try
    {
      while (true)
      {
        var result = go.GetMultiple(1, 0);
        if (result == GetResult.Option)
        {
          preview.Split = split.CurrentValue;
          SaveSplit(split.CurrentValue);
        }

        preview.Invalidate();
        doc.Views.Redraw();

        if (result == GetResult.Option)
          continue;

        if (go.CommandResult() != Result.Success)
          return null;

        if (result == GetResult.Object)
        {
          if (go.ObjectsWerePreselected && !preselectedWaitingForEnter)
          {
            preselectedWaitingForEnter = true;
            go.EnablePreSelect(false, true);
            continue;
          }

          var selectedSources = SourceItemsFromDocumentSelection(doc);
          if (selectedSources.Count > 0)
            return selectedSources;

          return SourceItemsFromGetObject(go);
        }

        if (result == GetResult.Nothing)
          return SourceItemsFromDocumentSelection(doc);

        if (result == GetResult.Cancel)
          return null;
      }
    }
    finally
    {
      RhinoDoc.SelectObjects -= onSelectionChanged;
      RhinoDoc.DeselectObjects -= onSelectionChanged;
      preview.Enabled = false;
      doc.Views.Redraw();
    }
  }

  private static TargetSelection? PickTargetBreps(RhinoDoc doc, OptionToggle split)
  {
    using var go = new GetObject();
    go.EnableTransparentCommands(true);
    go.SetCommandPrompt("Select target surfaces or polysurfaces");
    go.GeometryFilter = ObjectType.Surface | ObjectType.PolysrfFilter;
    go.SubObjectSelect = false;
    go.GroupSelect = true;
    go.EnablePreSelect(true, true);
    go.EnableClearObjectsOnEntry(false);
    go.EnableUnselectObjectsOnExit(false);
    go.DeselectAllBeforePostSelect = false;
    go.AddOptionToggle("Split", ref split);

    GetResult result;
    while ((result = go.GetMultiple(1, 0)) == GetResult.Option)
      SaveSplit(split.CurrentValue);

    if (result != GetResult.Object || go.ObjectCount < 1 || go.CommandResult() != Result.Success)
      return null;

    var breps = new List<Brep>();
    var objectIds = new HashSet<Guid>();
    for (var i = 0; i < go.ObjectCount; i++)
    {
      var objRef = go.Object(i);
      if (objRef == null)
        continue;

      var rhObj = objRef.Object();
      if (rhObj != null)
        objectIds.Add(rhObj.Id);

      var brep = objRef.Brep();
      if (brep != null)
      {
        var duplicate = brep.DuplicateBrep();
        if (duplicate != null)
          breps.Add(duplicate);
        continue;
      }

      var surface = objRef.Surface();
      if (surface == null)
        continue;

      var surfaceBrep = surface.ToBrep();
      if (surfaceBrep != null)
        breps.Add(surfaceBrep);
    }

    return new TargetSelection(breps, objectIds);
  }

  private static void UnselectObjects(RhinoDoc doc, IEnumerable<Guid> objectIds)
  {
    var changed = false;
    foreach (var id in objectIds)
      changed |= (doc.Objects.FindId(id)?.Select(false) ?? 0) > 0;

    if (changed)
      doc.Views.Redraw();
  }

  private static List<Guid> AddProjectedCurves(
    RhinoDoc doc,
    Curve source,
    ObjectAttributes attributes,
    IReadOnlyList<TargetFace> faces,
    double tolerance,
    bool split)
  {
    var curvesToAdd = BuildProjectedCurves(source, faces, tolerance, split);
    var ids = new List<Guid>();
    try
    {
      using var outputAttributes = attributes.Duplicate();
      outputAttributes.LayerIndex = doc.Layers.CurrentLayerIndex;
      foreach (var curve in curvesToAdd)
      {
        var id = doc.Objects.AddCurve(curve, outputAttributes);
        if (id != Guid.Empty)
          ids.Add(id);
      }
    }
    finally
    {
      foreach (var curve in curvesToAdd)
        curve.Dispose();
    }

    return ids;
  }

  private static List<Curve> BuildProjectedCurves(
    Curve source, IReadOnlyList<TargetFace> faces, double tolerance, bool split)
  {
    var output = new List<Curve>();
    if (split)
    {
      foreach (var face in faces)
        AppendJoinedProjection(PullCurveToFace(source, face.Face, tolerance), tolerance, output);
    }
    else
    {
      AppendJoinedProjection(faces.SelectMany(face => PullCurveToFace(source, face.Face, tolerance)), tolerance, output);
    }

    return output;
  }

  private static void AppendJoinedProjection(IEnumerable<Curve> pieces, double tolerance, List<Curve> output)
  {
    var projected = new List<Curve>();
    foreach (var curve in pieces)
    {
      if (IsUsableCurve(curve, tolerance))
        projected.Add(curve);
      else
        curve?.Dispose();
    }

    var joined = projected.Count > 1 ? Curve.JoinCurves(projected, tolerance) : null;
    if (joined == null || joined.Length == 0)
    {
      output.AddRange(projected);
      return;
    }

    foreach (var curve in projected)
      curve.Dispose();
    foreach (var curve in joined)
    {
      if (IsUsableCurve(curve, tolerance))
        output.Add(curve);
      else
        curve?.Dispose();
    }
  }

  private static Curve[] PullCurveToFace(Curve source, BrepFace face, double tolerance)
  {
    try
    {
      return source.PullToBrepFace(face, tolerance) ?? Array.Empty<Curve>();
    }
    catch
    {
      try { return Curve.PullToBrepFace(source, face, tolerance) ?? Array.Empty<Curve>(); }
      catch { return Array.Empty<Curve>(); }
    }
  }

  private static Guid AddProjectedPoint(
    RhinoDoc doc,
    Point3d point,
    ObjectAttributes attributes,
    IReadOnlyList<TargetFace> faces,
    double tolerance)
  {
    return TryClosestPointOnFaces(faces, point, tolerance, out var projected)
      ? doc.Objects.AddPoint(projected, attributes.Duplicate())
      : Guid.Empty;
  }

  private static bool TryClosestPointOnFaces(
    IReadOnlyList<TargetFace> faces,
    Point3d point,
    double tolerance,
    out Point3d projected)
  {
    projected = Point3d.Unset;
    if (faces.Count == 0)
      return false;

    var bestDistanceSquared = double.MaxValue;
    var bestReach = double.PositiveInfinity;
    var toleranceSquared = tolerance * tolerance;
    foreach (var target in faces)
    {
      if (DefinitelyBeyondReach(point, target.Bounds, bestReach))
        continue;

      var face = target.Face;
      try
      {
        if (!face.ClosestPoint(point, out var u, out var v))
          continue;

        var relation = face.IsPointOnFace(u, v);
        if (relation == PointFaceRelation.Exterior)
          continue;

        var candidate = face.PointAt(u, v);
        if (!candidate.IsValid)
          continue;

        var distanceSquared = point.DistanceToSquared(candidate);
        if (distanceSquared > bestDistanceSquared + toleranceSquared)
          continue;

        bestDistanceSquared = distanceSquared;
        // Keep the old later-face tie rule; the extra tolerance only widens the broad phase.
        bestReach = Math.Sqrt(bestDistanceSquared + toleranceSquared) + tolerance;
        projected = candidate;
      }
      catch
      {
      }
    }

    return projected.IsValid;
  }

  private static bool DefinitelyBeyondReach(Point3d point, BoundingBox box, double reach) =>
    point.IsValid && box.IsValid && double.IsFinite(reach) &&
    (point.X < box.Min.X - reach || point.X > box.Max.X + reach ||
     point.Y < box.Min.Y - reach || point.Y > box.Max.Y + reach ||
     point.Z < box.Min.Z - reach || point.Z > box.Max.Z + reach);

  private static bool IsUsableCurve(Curve? curve, double tolerance)
  {
    if (curve == null || !curve.IsValid)
      return false;

    try
    {
      return curve.GetLength() > tolerance;
    }
    catch
    {
      return true;
    }
  }

  private static List<SourceItem> SourceItemsFromDocumentSelection(RhinoDoc doc)
    => SourceItemsFromObjects(SelectedSourceObjects(doc));

  private static List<SourceItem> SourceItemsFromGetObject(GetObject go)
  {
    var objects = new List<RhinoObject>();
    var seen = new HashSet<Guid>();
    for (var i = 0; i < go.ObjectCount; i++)
    {
      var rhObj = go.Object(i)?.Object();
      if (rhObj != null && seen.Add(rhObj.Id))
        objects.Add(rhObj);
    }

    return SourceItemsFromObjects(objects);
  }

  private static List<SourceItem> SourceItemsFromObjects(IEnumerable<RhinoObject> objects)
  {
    var sources = new List<SourceItem>();
    var seen = new HashSet<Guid>();
    foreach (var rhObj in objects)
    {
      if (!seen.Add(rhObj.Id))
        continue;

      GeometryBase? duplicate = null;
      if (rhObj.Geometry is Curve curve)
        duplicate = curve.DuplicateCurve();
      else if (rhObj.Geometry is Point point)
        duplicate = new Point(point.Location);

      if (duplicate == null)
        continue;

      var attributes = rhObj.Attributes?.Duplicate() ?? new ObjectAttributes();
      attributes.RemoveFromAllGroups();
      sources.Add(new SourceItem(duplicate, attributes));
    }

    return sources;
  }

  private static List<RhinoObject> SelectedSourceObjects(RhinoDoc doc)
    => doc.Objects.GetSelectedObjects(false, false)
      .Where(obj => obj.Geometry is Curve or Point)
      .ToList();

  private sealed class ProjectionPreviewConduit : DisplayConduit, IDisposable
  {
    [global::vTools.CommandDefault("vProjectToSurface", "vTools.Commands.vProjectToSurface.ProjectionPreviewConduit.PreviewCurveColor", "Projected-curve preview color and alpha.", "#E6FFA500")] private static readonly DrawingColor PreviewCurveColor = global::vTools.CommandDefaults.GetColor("vProjectToSurface", "vTools.Commands.vProjectToSurface.ProjectionPreviewConduit.PreviewCurveColor", DrawingColor.FromArgb(230, 255, 165, 0)); // Projected-curve preview color and alpha.
    [global::vTools.CommandDefault("vProjectToSurface", "vTools.Commands.vProjectToSurface.ProjectionPreviewConduit.PreviewPointColor", "Projected-point preview color and alpha.", "#E6FFEB78")] private static readonly DrawingColor PreviewPointColor = global::vTools.CommandDefaults.GetColor("vProjectToSurface", "vTools.Commands.vProjectToSurface.ProjectionPreviewConduit.PreviewPointColor", DrawingColor.FromArgb(230, 255, 235, 120)); // Projected-point preview color and alpha.

    private readonly RhinoDoc _doc;
    private readonly IReadOnlyList<TargetFace> _faces;
    private readonly double _tolerance;
    private bool _dirty = true;
    private bool _cachedSplit;
    private (Guid Id, uint Serial)[] _selection = [];
    private readonly Dictionary<Guid, PreviewItem> _previews = new();
    private readonly List<PreviewItem> _visible = new();

    public bool Split { get; set; }

    public ProjectionPreviewConduit(RhinoDoc doc, IReadOnlyList<TargetFace> faces, double tolerance)
    {
      _doc = doc;
      _faces = faces;
      _tolerance = tolerance;
    }

    public void Invalidate()
    {
      _dirty = true;
    }

    public void Dispose()
    {
      foreach (var item in _previews.Values)
        item.Dispose();
      _previews.Clear();
      _visible.Clear();
    }

    protected override void DrawForeground(DrawEventArgs e)
    {
      RefreshCacheIfNeeded();

      foreach (var item in _visible)
      {
        foreach (var curve in item.Curves)
          PreviewDisplay.DrawCurve(e.Display, curve, PreviewCurveColor, 2);
        if (item.Point.IsValid)
          e.Display.DrawPoint(item.Point, PointStyle.ActivePoint, 5, PreviewPointColor);
      }
    }

    protected override void CalculateBoundingBox(CalculateBoundingBoxEventArgs e)
    {
      RefreshCacheIfNeeded();

      foreach (var item in _visible)
        if (item.Bounds.IsValid)
          e.IncludeBoundingBox(item.Bounds);
    }

    private void RefreshCacheIfNeeded()
    {
      var selectedObjects = SelectedSourceObjects(_doc).ToArray();
      var keys = selectedObjects.Select(obj => (obj.Id, obj.RuntimeSerialNumber)).ToArray();
      if (!_dirty && _cachedSplit == Split && _selection.AsSpan().SequenceEqual(keys))
        return;

      if (_cachedSplit != Split)
        Dispose();

      _selection = keys;
      _cachedSplit = Split;
      _dirty = false;
      _visible.Clear();
      var selectedIds = keys.Select(key => key.Id).ToHashSet();
      foreach (var id in _previews.Keys.Where(id => !selectedIds.Contains(id)).ToArray())
      {
        _previews[id].Dispose();
        _previews.Remove(id);
      }

      foreach (var obj in selectedObjects)
      {
        if (!_previews.TryGetValue(obj.Id, out var preview) || preview.Serial != obj.RuntimeSerialNumber)
        {
          preview?.Dispose();
          var curves = obj.Geometry is Curve curve ? BuildProjectedCurves(curve, _faces, _tolerance, Split) : [];
          var point = obj.Geometry is Point source && TryClosestPointOnFaces(_faces, source.Location, _tolerance, out var projected)
            ? projected : Point3d.Unset;
          preview = new PreviewItem(obj.RuntimeSerialNumber, curves, point);
          _previews[obj.Id] = preview;
        }
        _visible.Add(preview);
      }
    }

    private sealed class PreviewItem : IDisposable
    {
      internal readonly uint Serial;
      internal readonly List<Curve> Curves;
      internal readonly Point3d Point;
      internal readonly BoundingBox Bounds;

      internal PreviewItem(uint serial, List<Curve> curves, Point3d point)
      {
        Serial = serial;
        Curves = curves;
        Point = point;
        var bounds = point.IsValid ? new BoundingBox(point, point) : BoundingBox.Empty;
        foreach (var curve in curves)
          bounds.Union(curve.GetBoundingBox(true));
        Bounds = bounds;
      }

      public void Dispose()
      {
        foreach (var curve in Curves)
          curve.Dispose();
      }
    }
  }

  private sealed record TargetFace(BrepFace Face, BoundingBox Bounds);

  private sealed class TargetSelection(List<Brep> breps, HashSet<Guid> objectIds) : IDisposable
  {
    public TargetFace[] Faces { get; } = breps.SelectMany(brep => brep.Faces)
      .Select(face => new TargetFace(face, face.GetBoundingBox(false))).ToArray();
    public HashSet<Guid> ObjectIds { get; } = objectIds;

    public void Dispose()
    {
      foreach (var brep in breps)
        brep.Dispose();
    }
  }
  private sealed record SourceItem(GeometryBase Geometry, ObjectAttributes Attributes);
}
