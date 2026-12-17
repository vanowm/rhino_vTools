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

/// <summary>Moves coincident control points on other curves after a grip edit.</summary>
[CommandStyle(Style.NotUndoable)]
public sealed class vToggleLinkedGrips : vToolsCommand
{
  // Defaults and customizable constants
  [CommandDefault(Section, Prefix + nameof(DefaultEnabled), "On: move coincident control points on other curves after a grip edit.\nOff: edit only the selected grips.", OptionKeys = EnabledKey, ApplyOnNextUse = true)]
  private const bool DefaultEnabled = false; // true follows curve grip edits; false leaves grip editing to Rhino.
  [CommandDefault(Section, Prefix + nameof(DefaultTrackOnCurve), "On: endpoints follow the curve they touch. Drag along it to slide or away to detach.\nOff: link only coincident control points.", OptionKeys = TrackKey, ApplyOnNextUse = true)]
  private const bool DefaultTrackOnCurve = true; // true tracks endpoint-to-curve contacts; false links control points only.
  [CommandDefault(Section, Prefix + nameof(DefaultChildren), "On: with TrackOnCurve, follow chains of touching endpoints through each changed curve.\nOff: follow only the curves you directly edit.", OptionKeys = ChildrenKey, ApplyOnNextUse = true)]
  private const bool DefaultChildren = false; // true follows indirect contacts; false stops at direct followers.
  [CommandDefault(Section, Prefix + nameof(DefaultIncludeLocked), "On: include locked curves and curves on locked layers without unlocking them.\nOff: leave locked curves unchanged.", OptionKeys = LockedKey, ApplyOnNextUse = true)]
  private const bool DefaultIncludeLocked = false; // true includes locked objects and layers; false excludes them.
  [CommandDefault(Section, Prefix + nameof(DefaultIncludeHidden), "On: include hidden curves and curves on hidden layers without showing them.\nOff: leave hidden curves unchanged.", OptionKeys = HiddenKey, ApplyOnNextUse = true)]
  private const bool DefaultIncludeHidden = false; // true includes hidden objects and layers; false excludes them.
  private const string BadgeLabel = "LG"; // Active model viewport indicator for linked grips.
  private const int BadgeHeight = 14; // Display pixels, matching the perpendicular gumball indicator.
  private static readonly Point2d BadgePosition = new(2, 38); // Display pixels below the PG indicator.
  private const int BadgeOutline = 1; // Outline radius in display pixels.

  private const string Section = nameof(vToggleLinkedGrips);
  private const string Prefix = "vTools.Commands." + Section + ".";
  private const string EnabledKey = "enabled";
  private const string TrackKey = "trackOnCurve";
  private const string ChildrenKey = "children";
  private const string LockedKey = "includeLocked";
  private const string HiddenKey = "includeHidden";

  private static bool _enabled, _trackOnCurve, _includeLocked, _includeHidden, _children, _applying;
  private static readonly Dictionary<uint, Edit> Pending = new();
  private static readonly Badge Indicator = new();

  public override string EnglishName => Section;

  protected override Result RunCommand(RhinoDoc doc, RunMode mode)
  {
    bool enabled = !_enabled, track = _trackOnCurve, locked = _includeLocked, hidden = _includeHidden, children = _children;
    if (mode == RunMode.Scripted)
    {
      using var getter = new GetOption();
      getter.SetCommandPrompt("Linked grips settings. Press Enter to save");
      getter.AcceptNothing(true);
      var enableOption = new OptionToggle(_enabled, "Off", "On");
      var trackOption = new OptionToggle(track, "Off", "On");
      var lockedOption = new OptionToggle(locked, "Off", "On");
      var hiddenOption = new OptionToggle(hidden, "Off", "On");
      var childOption = new OptionToggle(children, "Off", "On");
      // Hidden one-letter options reserve these initials before Rhino assigns accelerators.
      getter.AddOptionToggle("Enabled", ref enableOption);
      getter.AddOptionToggle("TrackOnCurve", ref trackOption);
      getter.AddOptionToggle("Locked", ref lockedOption);
      getter.AddOptionToggle("Hidden", ref hiddenOption);
      getter.AddOptionToggle("Children", ref childOption);
      while (true)
      {
        var result = getter.Get();
        if (getter.CommandResult() != Result.Success) return getter.CommandResult();
        if (result == GetResult.Nothing) break;
        if (result != GetResult.Option) return Result.Failure;
      }
      enabled = enableOption.CurrentValue;
      track = trackOption.CurrentValue;
      locked = lockedOption.CurrentValue;
      hidden = hiddenOption.CurrentValue;
      children = childOption.CurrentValue;
    }
    if (!ToolsOptionStore.Update(Section, options =>
    {
      if (enabled != _enabled) options[EnabledKey] = enabled;
      if (track != _trackOnCurve) options[TrackKey] = track;
      if (locked != _includeLocked) options[LockedKey] = locked;
      if (hidden != _includeHidden) options[HiddenKey] = hidden;
      if (children != _children) options[ChildrenKey] = children;
    }))
    {
      Log.Write(Section, $"Cannot save linked grips: {ToolsOptionStore.LastError}");
      RhinoApp.WriteLine($"{Section}: {ToolsOptionStore.LastError}");
      return Result.Failure;
    }
    RefreshSettings();
    RhinoApp.WriteLine(_enabled
      ? $"Linked grips: ON (track on curve: {(_trackOnCurve ? "on" : "off")}, children: {(!_trackOnCurve ? "inactive" : _children ? "on" : "off")}, locked: {(_includeLocked ? "included" : "excluded")}, hidden: {(_includeHidden ? "included" : "excluded")})"
      : "Linked grips: OFF");
    return Result.Success;
  }

  internal static void RefreshSettings()
  {
    var enabled = ToolsOptionStore.Read(Section, options =>
    {
      bool Read(string key, string name, bool factory) =>
        ToolsOptionStore.TryGetBool(options, key, out var value) ? value : CommandDefaults.Get(Section, Prefix + name, factory);
      _trackOnCurve = Read(TrackKey, nameof(DefaultTrackOnCurve), DefaultTrackOnCurve);
      _children = Read(ChildrenKey, nameof(DefaultChildren), DefaultChildren);
      _includeLocked = Read(LockedKey, nameof(DefaultIncludeLocked), DefaultIncludeLocked);
      _includeHidden = Read(HiddenKey, nameof(DefaultIncludeHidden), DefaultIncludeHidden);
      return Read(EnabledKey, nameof(DefaultEnabled), DefaultEnabled);
    });
    if (enabled == _enabled) return;
    if (enabled)
    {
      _enabled = true;
      RhinoDoc.BeforeTransformObjects += OnTransform;
      RhinoDoc.ReplaceRhinoObject += OnReplace;
      RhinoDoc.CloseDocument += OnClose;
      Command.UndoRedo += OnUndoRedo;
      RhinoApp.Idle += OnIdle;
      Indicator.Enabled = true;
    }
    else Stop();
    RhinoDoc.ActiveDoc?.Views.Redraw();
  }

  internal static void Stop()
  {
    if (!_enabled) return;
    _enabled = false;
    Indicator.Enabled = false;
    RhinoApp.Idle -= OnIdle;
    Command.UndoRedo -= OnUndoRedo;
    RhinoDoc.CloseDocument -= OnClose;
    RhinoDoc.ReplaceRhinoObject -= OnReplace;
    RhinoDoc.BeforeTransformObjects -= OnTransform;
    foreach (var edit in Pending.Values) edit.Dispose();
    Pending.Clear();
  }

  private sealed class Badge : DisplayConduit
  {
    protected override void DrawForeground(DrawEventArgs e)
    {
      if (e.Display.IsPrinting || e.Display.IsInViewCapture ||
          e.Viewport.Id != RhinoDoc.ActiveDoc?.Views.ActiveView?.ActiveViewport.Id) return;
      for (int x = -1; x <= 1; x += 2)
        for (int y = -1; y <= 1; y += 2)
          e.Display.Draw2dText(BadgeLabel, Color.Black,
            new Point2d(BadgePosition.X + x * BadgeOutline, BadgePosition.Y + y * BadgeOutline), false, BadgeHeight);
      e.Display.Draw2dText(BadgeLabel, Color.White, BadgePosition, false, BadgeHeight);
    }
  }

  // Never retain Rhino grip references across a replacement. Compare the committed
  // control net with the original one, not a proposed mouse or gumball transform.
  private sealed record Source(Point3d[] Before, HashSet<Point3d> Grips)
  {
    internal Curve? Original { get; init; }

    internal IEnumerable<Move> Changes(Point3d[] after)
    {
      if (after.Length != Before.Length) yield break;
      for (int i = 0; i < Before.Length; i++)
      {
        var from = Before[i];
        if (!after[i].IsValid || from.DistanceTo(after[i]) <= RhinoMath.ZeroTolerance) continue;
        // A rational CV can round differently when read from the grip vs. the curve.
        if (Grips.Contains(from) || Grips.Any(p => p.EpsilonEquals(from, RhinoMath.ZeroTolerance)))
          yield return new Move(from, after[i]);
      }
    }
  }
  private sealed class Edit : IDisposable
  {
    internal readonly Dictionary<Guid, Source> Sources = new();
    internal readonly HashSet<Guid> WholeObjects = new();

    public void Dispose()
    {
      foreach (var source in Sources.Values) source.Original?.Dispose();
    }
  }

  private static void OnTransform(object? sender, RhinoTransformObjectsEventArgs e)
  {
    if (_applying || e.ObjectsWillBeCopied || e.GripCount == 0) return;
    try
    {
      var grips = e.Grips.OfType<GripObject>().ToLookup(g => g.OwnerId);
      Edit? edit = null;
      foreach (var owner in e.GripOwners.OfType<CurveObject>())
        edit = Capture(owner, grips[owner.Id]) ?? edit;
      if (edit != null && e.ObjectCount > 0)
        foreach (var obj in e.Objects) edit.WholeObjects.Add(obj.Id);
    }
    catch (Exception ex) { Log.Write(Section, $"Grip transform capture failed: {ex}"); }
  }

  private static void OnReplace(object? sender, RhinoReplaceObjectEventArgs e)
  {
    // Direct grips and GripUpdate can replace the owner without a transform event.
    if (_applying || e.OldRhinoObject is not CurveObject { GripsOn: true } owner ||
        e.NewRhinoObject is not CurveObject) return;
    try
    {
      if (owner.GetGrips() is { } grips) Capture(owner, grips.Where(g => g.Moved));
    }
    catch (Exception ex) { Log.Write(Section, $"Grip replacement capture failed: {ex}"); }
  }

  private static Edit? Capture(CurveObject owner, IEnumerable<GripObject> grips)
  {
    if (owner.Document is not { IsHeadless: false, UndoActive: false, RedoActive: false } doc ||
        owner.Attributes.Space != ActiveSpace.ModelSpace || owner.IsReference || owner.IsInstanceDefinitionGeometry ||
        owner.HasHistoryRecord() || vSeam.IsAttachedAllowance(owner)) return null;
    // The stored control net, not the grip subtype, identifies actual control points.
    var locations = grips.Select(g => g.OriginalLocation).Where(p => p.IsValid).ToHashSet();
    if (locations.Count == 0) return null;
    if (!Pending.TryGetValue(doc.RuntimeSerialNumber, out var edit))
      Pending[doc.RuntimeSerialNumber] = edit = new Edit();
    if (edit.Sources.TryGetValue(owner.Id, out var source)) source.Grips.UnionWith(locations);
    else edit.Sources.Add(owner.Id, new Source(ControlPoints(owner.CurveGeometry).ToArray(), locations)
    {
      Original = _trackOnCurve ? owner.CurveGeometry.DuplicateCurve() : null
    });
    return edit;
  }

  private static void Discard(uint serial)
  {
    if (Pending.Remove(serial, out var edit)) edit.Dispose();
  }

  private static void OnClose(object? sender, DocumentEventArgs e) => Discard(e.DocumentSerialNumber);

  private static void OnUndoRedo(object? sender, UndoRedoEventArgs e)
  {
    if ((e.IsBeginUndo || e.IsBeginRedo) && RhinoDoc.ActiveDoc is { } doc) Discard(doc.RuntimeSerialNumber);
  }

  private static void OnIdle(object? sender, EventArgs e)
  {
    if (_applying || Pending.Count == 0 || RhinoDoc.ActiveDoc is not { UndoActive: false, RedoActive: false } doc ||
        doc.InCommand(false) != 0 || !Pending.Remove(doc.RuntimeSerialNumber, out var edit)) return;
    _applying = true;
    var replacements = new Dictionary<Guid, Curve>();
    try
    {
      var moves = new List<Move>();
      var hosts = new List<Host>();
      foreach (var (id, source) in edit.Sources)
      {
        if (edit.WholeObjects.Contains(id) || doc.Objects.FindId(id) is not CurveObject obj || !CanFollow(doc, obj)) continue;
        var curve = obj.CurveGeometry;
        var changes = source.Changes(ControlPoints(curve).ToArray()).ToArray();
        if (changes.Length == 0) continue;
        if (_trackOnCurve && source.Original is { } before)
        {
          if (!before.IsClosed && SlideEnds(doc, edit, before, curve, changes) is { } corrected)
          {
            replacements.Add(id, corrected);
            curve = corrected;
            changes = source.Changes(ControlPoints(curve).ToArray()).ToArray();
          }
          if (changes.Length > 0) hosts.Add(new Host(before, curve, doc.ModelAbsoluteTolerance));
        }
        moves.AddRange(changes);
      }
      if (moves.Count > 0) PlanFollowers(doc, edit, new Links(moves, doc.ModelAbsoluteTolerance), hosts, replacements);
      if (replacements.Count > 0) Apply(doc, replacements);
    }
    catch (Exception ex) { Log.Write(Section, $"Linked grip update failed: {ex}"); }
    finally
    {
      foreach (var curve in replacements.Values) curve.Dispose();
      edit.Dispose();
      _applying = false;
    }
  }

  private readonly record struct Move(Point3d From, Point3d To);

  private sealed class Links
  {
    private readonly Move[] _moves;
    private readonly double _tolerance;
    internal readonly BoundingBox Bounds;

    internal Links(IEnumerable<Move> moves, double tolerance)
    {
      _moves = moves.Distinct().OrderBy(m => m.From.X).ToArray();
      _tolerance = tolerance;
      var bounds = new BoundingBox(_moves.Select(m => m.From));
      bounds.Inflate(tolerance);
      Bounds = bounds;
    }

    internal Point3d Target(Point3d point)
    {
      if (!Bounds.Contains(point)) return point;
      int lo = 0, hi = _moves.Length;
      while (lo < hi)
      {
        int mid = lo + (hi - lo) / 2;
        if (_moves[mid].From.X < point.X - _tolerance) lo = mid + 1;
        else hi = mid;
      }
      double best = _tolerance;
      Point3d? target = null;
      for (int i = lo; i < _moves.Length && _moves[i].From.X <= point.X + _tolerance; i++)
      {
        var move = _moves[i];
        double distance = point.DistanceTo(move.From);
        if (distance > best) continue;
        if (distance == best && target.HasValue && target.Value != move.To) target = point;
        else target = move.To;
        best = distance;
      }
      return target ?? point;
    }
  }

  private static bool CanFollow(RhinoDoc doc, RhinoObject obj)
  {
    if (obj.IsReference || obj.IsInstanceDefinitionGeometry || obj.Attributes.Space != ActiveSpace.ModelSpace ||
        (!_includeHidden && (obj.IsHidden || !obj.Visible)) || (!_includeLocked && obj.IsLocked) ||
        obj.HasHistoryRecord() || vSeam.IsAttachedAllowance(obj)) return false;
    var layer = doc.Layers.FindIndex(obj.Attributes.LayerIndex);
    while (layer != null)
    {
      if ((!_includeLocked && layer.IsLocked) || (!_includeHidden && !layer.IsVisible)) return false;
      if (layer.ParentLayerId == Guid.Empty) return true;
      layer = doc.Layers.FindId(layer.ParentLayerId);
    }
    return false;
  }

  private static IEnumerable<CurveObject> OtherCurves(RhinoDoc doc, Edit edit)
  {
    var settings = new ObjectEnumeratorSettings
    {
      ObjectTypeFilter = ObjectType.Curve, NormalObjects = true, HiddenObjects = _includeHidden,
      LockedObjects = _includeLocked, ReferenceObjects = false, IdefObjects = false
    };
    foreach (var obj in doc.Objects.GetObjectList(settings).OfType<CurveObject>())
      if (!edit.Sources.ContainsKey(obj.Id) && !edit.WholeObjects.Contains(obj.Id)) yield return obj;
  }

  private static bool TouchesSpan(Curve curve, Point3d point, double tolerance, out double t)
  {
    if (!curve.ClosestPoint(point, out t, tolerance)) return false;
    // A shared endpoint or polyline vertex is already a grip link, not a slider.
    return !ControlPoints(curve).Any(p => p.DistanceTo(point) <= tolerance);
  }

  private static Curve? SlideEnds(RhinoDoc doc, Edit edit, Curve before, Curve after, Move[] changes)
  {
    var start = before.PointAtStart;
    var end = before.PointAtEnd;
    bool dragStart = changes.Any(m => m.From.EpsilonEquals(start, RhinoMath.ZeroTolerance));
    bool dragEnd = changes.Any(m => m.From.EpsilonEquals(end, RhinoMath.ZeroTolerance));
    if (!dragStart && !dragEnd) return null;

    var tolerance = doc.ModelAbsoluteTolerance;
    var first = after.PointAtStart;
    var last = after.PointAtEnd;
    double firstDistance = double.PositiveInfinity, lastDistance = double.PositiveInfinity;
    foreach (var obj in OtherCurves(doc, edit))
    {
      var curve = obj.CurveGeometry;
      var bounds = curve.GetBoundingBox(false);
      bounds.Inflate(tolerance);
      bool testStart = dragStart && bounds.Contains(start);
      bool testEnd = dragEnd && bounds.Contains(end);
      if ((!testStart && !testEnd) || !CanFollow(doc, obj)) continue;

      // At a crossing, use the original contact whose projection best fits the drag.
      void Project(Point3d from, Point3d released, ref Point3d target, ref double best)
      {
        if (!TouchesSpan(curve, from, tolerance, out var contact) || !curve.ClosestPoint(released, out var t)) return;
        var projected = curve.PointAt(t);
        double distance = released.DistanceTo(projected);
        if (!projected.IsValid || distance >= best) return;
        // Don't undo a pull away from the curve. Only correct small sideways drift on a slide.
        if (distance > tolerance)
        {
          if (distance >= curve.PointAt(contact).DistanceTo(projected)) return;
          var viewport = doc.Views.ActiveView?.ActiveViewport;
          if (viewport == null || !viewport.GetWorldToScreenScale(released, out double scale) ||
              !(scale > 0) || distance * scale > Rhino.ApplicationSettings.ModelAidSettings.OsnapPickboxRadius) return;
        }
        target = projected;
        best = distance;
      }

      if (testStart) Project(start, after.PointAtStart, ref first, ref firstDistance);
      if (testEnd) Project(end, after.PointAtEnd, ref last, ref lastDistance);
    }

    if (first.DistanceTo(after.PointAtStart) <= RhinoMath.ZeroTolerance &&
        last.DistanceTo(after.PointAtEnd) <= RhinoMath.ZeroTolerance) return null;
    var corrected = after.DuplicateCurve();
    if (SetEnds(corrected, first, last)) return corrected;
    corrected.Dispose();
    Log.Write(Section, "Rhino could not constrain the dragged endpoint to its original curve.");
    return null;
  }

  private sealed class Host
  {
    private readonly Curve _before, _after;
    internal readonly BoundingBox Bounds;

    internal Host(Curve before, Curve after, double tolerance)
    {
      _before = before;
      _after = after;
      var box = before.GetBoundingBox(false);
      box.Inflate(tolerance);
      Bounds = box;
    }

    internal Point3d Follow(Point3d point, double tolerance)
    {
      if (!Bounds.Contains(point) || !TouchesSpan(_before, point, tolerance, out double t)) return point;

      // Preserve the local parameter, not the percentage of the total curve length.
      var from = _before.Domain;
      var to = _after.Domain;
      if (_before is PolylineCurve a && _after is PolylineCurve b && a.PointCount == b.PointCount)
      {
        int i = 1;
        while (i < a.PointCount - 1 && t > a.Parameter(i)) i++;
        from = new Interval(a.Parameter(i - 1), a.Parameter(i));
        to = new Interval(b.Parameter(i - 1), b.Parameter(i));
      }
      else if (_before is PolyCurve p && _after is PolyCurve q && p.SegmentCount == q.SegmentCount)
      {
        int i = p.SegmentIndex(t);
        if (i < 0 || i >= p.SegmentCount) return point;
        from = p.SegmentDomain(i);
        to = q.SegmentDomain(i);
      }
      var target = _after.PointAt(to.ParameterAt(from.NormalizedParameterAt(t)));
      return target.IsValid && target.DistanceTo(point) > RhinoMath.ZeroTolerance ? target : point;
    }
  }

  private static bool SetEnds(Curve curve, Point3d first, Point3d last)
  {
    if (curve is LineCurve line) line.Line = new Line(first, last);
    else
    {
      if (curve.PointAtStart != first && !curve.SetStartPoint(first)) return false;
      if (curve.PointAtEnd != last && !curve.SetEndPoint(last)) return false;
    }
    return curve.IsValid && !curve.IsClosed;
  }

  private static void PlanFollowers(RhinoDoc doc, Edit edit, Links links, List<Host> hosts,
    Dictionary<Guid, Curve> replacements)
  {
    double tolerance = doc.ModelAbsoluteTolerance;
    using var endpoints = _trackOnCurve && _children ? new RTree() : null;
    var candidates = new List<CurveObject>();
    var next = new List<Host>();

    Point3d ResolveEnd(Point3d point, IReadOnlyCollection<Host> parents)
    {
      var target = links.Target(point);
      if (target != point) return target;
      foreach (var host in parents)
      {
        var proposed = host.Follow(point, tolerance);
        if (proposed == point) continue;
        if (target != point && target.DistanceTo(proposed) > tolerance) return point;
        target = proposed;
      }
      return target;
    }

    void Plan(CurveObject obj, IReadOnlyCollection<Host> parents, bool direct)
    {
      var curve = obj.CurveGeometry;
      var first = curve.PointAtStart;
      var last = curve.PointAtEnd;
      bool checkGrips = direct && (curve is not (LineCurve or PolylineCurve or NurbsCurve) ||
        BoundingBox.Intersection(links.Bounds, curve.GetBoundingBox(false)).IsValid);
      bool checkEnds = parents.Count > 0 && !curve.IsClosed &&
        parents.Any(h => h.Bounds.Contains(first) || h.Bounds.Contains(last));
      if ((!checkGrips && !checkEnds) || !CanFollow(doc, obj)) return;

      bool grips = checkGrips && ControlPoints(curve).Any(p => links.Target(p) != p);
      var start = checkEnds ? ResolveEnd(first, parents) : first;
      var end = checkEnds ? ResolveEnd(last, parents) : last;
      bool ends = first != start || last != end;
      if (!grips && !ends) return;
      var moved = grips ? MovedCurve(curve, links) : curve.DuplicateCurve();
      if (moved == null) return;
      if ((ends && !SetEnds(moved, start, end)) || !moved.IsValid)
      {
        moved.Dispose();
        Log.Write(Section, $"Skipped invalid linked curve {obj.Id}.");
        return;
      }
      replacements.Add(obj.Id, moved);
      if (endpoints != null) next.Add(new Host(curve, moved, tolerance));
    }

    foreach (var obj in OtherCurves(doc, edit))
    {
      Plan(obj, hosts, true);
      if (endpoints == null || replacements.ContainsKey(obj.Id) || obj.CurveGeometry.IsClosed) continue;
      int index = candidates.Count * 2;
      candidates.Add(obj);
      endpoints.Insert(obj.CurveGeometry.PointAtStart, index);
      endpoints.Insert(obj.CurveGeometry.PointAtEnd, index + 1);
    }

    // Resolve one generation at a time, always using the original contact locations.
    // A planned curve is never revisited, so direct links win and cycles terminate.
    while (endpoints != null && next.Count > 0 && candidates.Count > 0)
    {
      var nearby = new Dictionary<int, HashSet<Host>>();
      foreach (var host in next)
        endpoints.Search(host.Bounds, (_, hit) =>
        {
          int index = hit.Id / 2;
          if (replacements.ContainsKey(candidates[index].Id)) return;
          if (!nearby.TryGetValue(index, out var parents)) nearby.Add(index, parents = new());
          parents.Add(host);
        });
      next.Clear();
      foreach (var (index, parents) in nearby) Plan(candidates[index], parents, false);
    }
  }

  private static void Apply(RhinoDoc doc, Dictionary<Guid, Curve> replacements)
  {
    uint undo = 0;
    int updated = 0;
    try
    {
      if (doc.UndoRecordingEnabled && !doc.UndoRecordingIsActive)
      {
        undo = doc.BeginUndoRecord("Move linked grips");
        if (undo == 0) return;
      }
      foreach (var (id, curve) in replacements)
      {
        try
        {
          if (doc.Objects.FindId(id) is not CurveObject obj || !CanFollow(doc, obj)) continue;
          if (doc.Objects.Replace(id, curve, ignoreModes: true)) updated++;
        }
        catch (Exception ex) { Log.Write(Section, $"Cannot move linked grips on {id}: {ex.Message}"); }
      }
    }
    finally
    {
      if (undo != 0) doc.EndUndoRecord(undo);
      if (updated != 0) doc.Views.Redraw();
    }
    if (updated != replacements.Count)
      RhinoApp.WriteLine($"{Section}: could not update {replacements.Count - updated} linked curve(s).");
    Log.Write(Section, $"Updated {updated} of {replacements.Count} linked curves.");
  }

  // Keep the actual segment control nets. Converting an entire polycurve to one
  // spline can introduce extra control points that were never snapped together.
  private static IEnumerable<Point3d> ControlPoints(Curve curve)
  {
    switch (curve)
    {
      case LineCurve:
        yield return curve.PointAtStart;
        yield return curve.PointAtEnd;
        break;
      case PolylineCurve polyline:
        for (int i = 0; i < polyline.PointCount; i++) yield return polyline.Point(i);
        break;
      case PolyCurve poly:
        for (int i = 0; i < poly.SegmentCount; i++)
        {
          using var segment = poly.SegmentCurve(i);
          foreach (var point in ControlPoints(segment)) yield return point;
        }
        break;
      case NurbsCurve nurbs:
        foreach (var point in nurbs.Points) yield return point.Location;
        break;
      default:
        using (var converted = curve.ToNurbsCurve())
          if (converted != null)
            foreach (var point in converted.Points) yield return point.Location;
        break;
    }
  }

  private static Curve? MovedCurve(Curve curve, Links links)
  {
    if (curve is PolyCurve poly)
    {
      var result = new PolyCurve();
      for (int i = 0; i < poly.SegmentCount; i++)
      {
        using var segment = poly.SegmentCurve(i);
        using var copy = ControlPoints(segment).Any(p => links.Target(p) != p)
          ? MovedCurve(segment, links) : segment.DuplicateCurve();
        if (copy != null)
        {
          copy.Domain = poly.SegmentDomain(i);
          if (result.AppendSegment(copy)) continue;
        }
        result.Dispose();
        return null;
      }
      if (!result.HasGap && (!poly.IsClosed || result.IsClosed)) return result;
      result.Dispose();
      return null;
    }

    var moved = curve is LineCurve or PolylineCurve or NurbsCurve ? curve.DuplicateCurve() : curve.ToNurbsCurve();
    if (moved is LineCurve line)
    {
      line.Line = new Line(links.Target(line.PointAtStart), links.Target(line.PointAtEnd));
    }
    else if (moved is PolylineCurve polyline)
    {
      for (int i = 0; i < polyline.PointCount; i++)
        polyline.SetPoint(i, links.Target(polyline.Point(i)));
    }
    else if (moved is NurbsCurve nurbs)
    {
      for (int i = 0; i < nurbs.Points.Count; i++)
      {
        var point = nurbs.Points[i];
        var target = links.Target(point.Location);
        if (target == point.Location || nurbs.Points.SetPoint(i, target, point.Weight)) continue;
        moved.Dispose();
        return null;
      }
    }
    return moved;
  }
}
