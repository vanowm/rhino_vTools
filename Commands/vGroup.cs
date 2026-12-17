using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Rhino;
using Rhino.Commands;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Geometry.Intersect;
using Rhino.Input;
using Rhino.Input.Custom;
using Rhino.UI;
using Color = System.Drawing.Color;

namespace vTools.Commands;

/// <summary>
/// Groups selected objects by closed-curve boundaries.
/// </summary>
public sealed class vGroup : vToolsCommand
{
  // Option defaults
  [CommandDefault("vGroup", "vTools.Commands.vGroup.DefaultStoredBoundaryTolerance", "Model units; zero selects the document-derived tolerance.", ApplyOnNextUse = true)] private const double DefaultStoredBoundaryTolerance = 0.0; // Model units; zero selects the document-derived tolerance.

  private static double ConfiguredDefaultStoredBoundaryTolerance => CommandDefaults.Get("vGroup", "vTools.Commands.vGroup.DefaultStoredBoundaryTolerance", DefaultStoredBoundaryTolerance);
  [CommandDefault("vGroup", "vTools.Commands.vGroup.DefaultFlattenGroups", "true replaces nested memberships with one group; false preserves existing groups.", OptionKeys = "flattenGroups", ApplyOnNextUse = true)] private const bool DefaultFlattenGroups = false; // true replaces nested memberships with one group; false preserves existing groups.

  private static bool ConfiguredDefaultFlattenGroups => CommandDefaults.Get("vGroup", "vTools.Commands.vGroup.DefaultFlattenGroups", DefaultFlattenGroups);

  // Customizable boundary behavior
  [CommandDefault("vGroup", "vTools.Commands.vGroup.ConnectivitySortTolerance", "Maximum endpoint gap in model units used only to order source curves before boundary solving; positive value.", ApplyOnNextUse = true)] private const double ConnectivitySortTolerance = 1.0; // Maximum endpoint gap in model units used only to order source curves before boundary solving; positive value.

  private static double ConfiguredConnectivitySortTolerance => CommandDefaults.Get("vGroup", "vTools.Commands.vGroup.ConnectivitySortTolerance", ConnectivitySortTolerance);
  [CommandDefault("vGroup", "vTools.Commands.vGroup.BoundaryHatchColor", "Preview fill ARGB components, each in the range 0 through 255.", "#C794E4FF", ApplyOnNextUse = true)]
  private static Color BoundaryHatchColor => CommandDefaults.GetColor("vGroup", "vTools.Commands.vGroup.BoundaryHatchColor", Color.FromArgb(199, 148, 228, 255));
  [CommandDefault("vGroup", "vTools.Commands.vGroup.BoundaryOutlineColor", "Preview outline ARGB components, each in the range 0 through 255.", "#E6FF3C00", ApplyOnNextUse = true)]
  private static Color BoundaryOutlineColor => CommandDefaults.GetColor("vGroup", "vTools.Commands.vGroup.BoundaryOutlineColor", Color.FromArgb(230, 255, 60, 0));
  private const int ProgressRefreshMilliseconds = 125; // Minimum interval between progress reports within a stage, in milliseconds.
  private const int ProgressPairBatch = 128; // Number of candidate pairs between progress checkpoints in the intersection search.
  private const int ProgressMaximum = 100; // Status-bar range upper bound; stage boundaries below are approximate shares of this range.
  private const int NativeCurveMeasureMinimum = 32; // Minimum number of source curves before preparing a native batch.
  private const int IndexedChainMinimum = 256; // Minimum number of source curves for indexed endpoint searches.
  private const double EndpointSearchPadding = 2.0; // Broad-phase radius multiplier; exact endpoint distance still uses the unpadded tolerance.
  private const string NativeCurveMeasureExport = "VToolsGroup_MeasureChainCurves"; // Embedded C++ entry point for curve length and endpoints.

  [StructLayout(LayoutKind.Sequential)]
  private readonly struct ChainCurveMeasurement(double length, Point3d start, Point3d end)
  {
    internal readonly double Length = length;
    internal readonly Point3d Start = start;
    internal readonly Point3d End = end;
  }

  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  private delegate int MeasureChainCurves(in nint curves, int count, out ChainCurveMeasurement measurements);

  private static readonly Lazy<MeasureChainCurves?> NativeChainMeasurement = new(
    () => Marshal.SizeOf<ChainCurveMeasurement>() == 7 * sizeof(double)
      ? EmbeddedRhinoNative.TryBind<MeasureChainCurves>(NativeCurveMeasureExport) : null);

  private const string LogName = "vGroup";
  private const string OptionsSectionName = "vGroup";

  private static double? _boundaryTolerance;
  private static bool _flattenGroups = ConfiguredDefaultFlattenGroups;

  public override string EnglishName => "vGroup";

  protected override Result RunCommand(RhinoDoc doc, RunMode mode)
  {
    LoadPersistedOptions();
    var selection = SelectObjects(doc);
    if (selection == null)
      return Result.Cancel;

    if (!selection.HasBoundaryGeometry)
    {
      RhinoApp.WriteLine("vGroup: select at least one curve, surface, polysurface, or face boundary.");
      return Result.Nothing;
    }

    double configuredTolerance=_boundaryTolerance??ConfiguredDefaultStoredBoundaryTolerance;
    var boundaryTolerance = configuredTolerance > 0.0
      ? configuredTolerance
      : DefaultBoundaryTolerance(doc);
    var initialTolerance=boundaryTolerance;

    // Display outer boundaries as each connected part is solved.
    var previewConduit = new BoundaryPreviewConduit();
    previewConduit.Enabled = true;
    BoundarySolve solve;
    try
    {
      solve = SolveBoundaries(doc, selection, boundaryTolerance, log: true, conduit: previewConduit);
    }
    finally
    {
      previewConduit.Enabled = false;
    }
    if (solve.NearMissGap < double.MaxValue)
      Log.Write(LogName, $"  near-miss: open chain with gap={solve.NearMissGap:G4} (raise Tolerance to close)");
    if (!ConfirmBoundaryTolerance(doc, selection, ref boundaryTolerance, ref solve))
      return Result.Cancel;

    if(boundaryTolerance!=initialTolerance)_boundaryTolerance=boundaryTolerance;

    if (solve.Boundaries.Count == 0)
    {
      Log.Write(LogName, "No closed planar boundary found - see details above.");
      RhinoApp.WriteLine("vGroup: no closed planar boundary found in selection.");
      return Result.Nothing;
    }

    var groupCount = CreateGroups(doc, selection, solve);
    if (groupCount < 0) return Result.Cancel;

    if (groupCount == 0)
      RhinoApp.WriteLine("vGroup: no enclosed objects found.");
    else
      RhinoApp.WriteLine($"vGroup: created {groupCount} group{(groupCount == 1 ? "" : "s")}.");

    doc.Views.Redraw();
    return Result.Success;
  }

  private static SelectionData? SelectObjects(RhinoDoc doc)
  {
    using var go = new GetObject();
    go.EnableTransparentCommands(true);
    go.SetCommandPrompt("Select objects to group by curve or face boundary");
    go.GroupSelect = true;
    go.SubObjectSelect = true;
    go.GetMultiple(1, 0);

    if (go.CommandResult() != Result.Success)
      return null;

    var result = new SelectionData();
    var curvePairs = new List<(Curve Crv, Guid Id)>();
    var faceSources = new HashSet<FaceBoundarySource>();
    var seenObjects = new HashSet<Guid>();
    foreach (var objRef in go.Objects())
    {
      var id = objRef.ObjectId;
      if (id == Guid.Empty)
        continue;

      if (seenObjects.Add(id))
        result.AllIds.Add(id);
      var obj = doc.Objects.FindId(id);
      if (obj?.Geometry is Curve curve)
      {
        curvePairs.Add((curve, id));
        continue;
      }

      if (obj?.Geometry is not Brep brep)
        continue;

      var component = objRef.GeometryComponentIndex;
      if (component.ComponentIndexType == ComponentIndexType.BrepFace &&
          component.Index >= 0 && component.Index < brep.Faces.Count)
      {
        faceSources.Add(new FaceBoundarySource(id, component.Index));
        continue;
      }

      for (var faceIndex = 0; faceIndex < brep.Faces.Count; faceIndex++)
        faceSources.Add(new FaceBoundarySource(id, faceIndex));
    }

    OrderSelectedCurves(curvePairs, result);
    result.FaceSources.AddRange(faceSources);
    return result;
  }

  private static void OrderSelectedCurves(List<(Curve Crv, Guid Id)> curves, SelectionData selection)
  {
    if (curves.Count == 0)
      return;

    var clock = System.Diagnostics.Stopwatch.StartNew();
    var measurements = new ChainCurveMeasurement[curves.Count];
    var nativeCount = 0;
    if (curves.Count >= NativeCurveMeasureMinimum && curves.Any(item => CanBatchChainMeasurement(item.Crv)) &&
        NativeChainMeasurement.Value is { } measure)
    {
      var pointers = curves.Select(item => CanBatchChainMeasurement(item.Crv)
        ? Rhino.Runtime.Interop.NativeGeometryConstPointer(item.Crv) : 0).ToArray();
      nativeCount = measure(in pointers[0], pointers.Length, out measurements[0]);
      GC.KeepAlive(curves);
    }

    var measured = new List<(Curve Curve, Guid Id, ChainCurveMeasurement Geometry)>(curves.Count);
    for (var i = 0; i < curves.Count; i++)
    {
      var (curve, id) = curves[i];
      var geometry = nativeCount > 0 && measurements[i].Length >= 0
        ? measurements[i]
        : new ChainCurveMeasurement(curve.GetLength(), curve.PointAtStart, curve.PointAtEnd);
      measured.Add((curve, id, geometry));
    }

    // Keep the longest-first sort and the original input order of the comparison scan.
    measured.Sort((a, b) => b.Geometry.Length.CompareTo(a.Geometry.Length));
    var sortedGeometry = measured.Select(item => item.Geometry).ToArray();
    var comparisons = WalkCurveChains(sortedGeometry, ConfiguredConnectivitySortTolerance, Visit);
    Log.Write(LogName, $"  source curve order curves={curves.Count} native={nativeCount} endpoint_checks={comparisons} elapsed_ms={clock.ElapsedMilliseconds}");

    Point3d Visit(int index, bool flip)
    {
      var (curve, id, geometry) = measured[index];
      if (flip)
      {
        curve = curve.DuplicateCurve();
        curve.Reverse();
      }
      selection.ExplicitCurves.Add(curve);
      selection.ExplicitCurveIds.Add(id);
      return flip ? curve.PointAtEnd : geometry.End;
    }
  }

  private static bool CanBatchChainMeasurement(Curve curve) => curve is LineCurve or ArcCurve or PolylineCurve;

  private static long WalkCurveChains(ChainCurveMeasurement[] sorted, double tolerance, Func<int, bool, Point3d> visit)
  {
    var used = new bool[sorted.Length];
    var remaining = sorted.Length;
    var seed = 0;
    long comparisons = 0;
    var padding = tolerance * EndpointSearchPadding;
    BoundingBoxPairIndex? index = null;
    if (sorted.Length >= IndexedChainMinimum && tolerance > 0 && double.IsFinite(padding))
    {
      var bounds = new BoundingBox[2 * sorted.Length];
      for (var i = 0; i < sorted.Length; i++)
      {
        bounds[2 * i] = new BoundingBox(sorted[i].Start, sorted[i].Start);
        bounds[2 * i + 1] = new BoundingBox(sorted[i].End, sorted[i].End);
      }
      var candidateIndex = new BoundingBoxPairIndex(bounds, padding);
      if (candidateIndex.CanPrunePointQueries)
        index = candidateIndex;
    }
    var nearby = new List<int>();

    while (remaining > 0)
    {
      while (used[seed]) seed++;
      used[seed] = true;
      remaining--;
      var chainEnd = visit(seed, false);

      while (remaining > 0)
      {
        var bestIndex = -1;
        var bestDistance = tolerance;
        var bestFlip = false;
        if (index == null)
        {
          for (var i = 0; i < sorted.Length; i++)
          {
            if (used[i]) continue;
            Check(i, false);
            Check(i, true);
          }
        }
        else
        {
          index.FindContaining(chainEnd, nearby);
          // The index emits curve order, start before end, so equal distances keep the first match.
          foreach (var endpoint in nearby)
          {
            int i = endpoint / 2;
            if (!used[i]) Check(i, endpoint % 2 != 0);
          }
        }
        if (bestIndex < 0) break;
        used[bestIndex] = true;
        remaining--;
        chainEnd = visit(bestIndex, bestFlip);

        void Check(int candidate, bool flip)
        {
          comparisons++;
          var endpoint = flip ? sorted[candidate].End : sorted[candidate].Start;
          var distance = chainEnd.DistanceTo(endpoint);
          if (!(distance < bestDistance)) return;
          bestIndex = candidate;
          bestDistance = distance;
          bestFlip = flip;
        }
      }
    }
    return comparisons;
  }

  private static bool ConfirmBoundaryTolerance(
    RhinoDoc doc,
    SelectionData selection,
    ref double boundaryTolerance,
    ref BoundarySolve solve)
  {
    var conduit = new BoundaryPreviewConduit { Solve = solve };
    conduit.Enabled = true;
    doc.Views.Redraw();

    try
    {
      var toleranceOption = new OptionDouble(boundaryTolerance, RhinoMath.ZeroTolerance, double.MaxValue);
      while (true)
      {
        using var go = new GetOption();
        go.SetCommandPrompt("Adjust boundary tolerance. Press Enter to create groups");
        go.AcceptNothing(true);
        go.AcceptNumber(true, true);
        go.AddOptionDouble("Tolerance", ref toleranceOption);
        var flattenGroupsToggle = new OptionToggle(_flattenGroups, "No", "Yes");
        go.AddOptionToggle("FlattenGroups", ref flattenGroupsToggle);

        var result = go.Get();
        if (flattenGroupsToggle.CurrentValue != _flattenGroups)
        {
          _flattenGroups = flattenGroupsToggle.CurrentValue;
          SavePersistedOptions();
        }
        if (go.CommandResult() != Result.Success)
          return false;

        if (result == GetResult.Nothing)
          return true;

        if (result != GetResult.Option && result != GetResult.Number)
          return false;

        var nextTolerance = result == GetResult.Number
          ? Math.Max(go.Number(), RhinoMath.ZeroTolerance)
          : Math.Max(toleranceOption.CurrentValue, RhinoMath.ZeroTolerance);
        toleranceOption.CurrentValue = nextTolerance;
        if (Math.Abs(nextTolerance - boundaryTolerance) <= RhinoMath.ZeroTolerance)
          continue;

        boundaryTolerance = nextTolerance;
        solve = SolveBoundaries(doc, selection, boundaryTolerance, log: true, conduit: conduit);
        conduit.Solve = solve;
        var nearMissHint = solve.NearMissGap < double.MaxValue
          ? $" | Nearest open-chain gap: {solve.NearMissGap:G4} — raise Tolerance to close it"
          : string.Empty;
        RhinoApp.WriteLine($"vGroup: {solve.Boundaries.Count} boundar{(solve.Boundaries.Count == 1 ? "y" : "ies")} found | Tolerance {boundaryTolerance:G}{nearMissHint}");
        doc.Views.Redraw();
      }
    }
    finally
    {
      conduit.Enabled = false;
      conduit.Solve = null;
      doc.Views.Redraw();
    }
  }

  private static BoundarySolve SolveBoundaries(
    RhinoDoc doc,
    SelectionData selection,
    double boundaryTolerance,
    bool log,
    BoundaryPreviewConduit? conduit = null)
  {
    var tol = doc.ModelAbsoluteTolerance;
    using var progress = new GroupProgress(doc, updateWhileWorking: true);
    progress.Begin("Preparing boundaries", 0);
    var solve = new BoundarySolve(boundaryTolerance);
    if (conduit != null)
      conduit.Solve = solve;
    PrepareBoundaryCurves(doc, selection, tol, boundaryTolerance, log);

    if (log)
    {
      Log.Write(LogName,
        $"--- run start --- tol={tol:G4} boundaryTol={boundaryTolerance:G4} " +
        $"explicitCurves={selection.ExplicitCurves.Count} faces={selection.FaceSources.Count} " +
        $"boundaryCurves={selection.Curves.Count} totalObjects={selection.AllIds.Count}");
      LogInputCurves(selection, tol);
    }

    if (selection.Curves.Count == 0)
      return solve;

    // Exclude very short curves (notches, tick marks) from boundary topology — still used for member detection.
    // Exclude notch objects from boundary topology — still used for member detection.
    var splitParams = CollectSplitParameters(selection, tol, boundaryTolerance, log, progress);
    progress.Begin("Splitting curves", 58, 62, selection.Curves.Count);
    SplitInputCurves(selection, splitParams, solve.CoreSegments, solve.CoreOriginIndices, log, progress);
    progress.Begin("Trimming open ends", 62);
    TrimDeadEnds(solve.CoreSegments, solve.CoreOriginIndices, boundaryTolerance, log);
    progress.Begin("Finding connected curves", 67);
    JoinCoreSegments(solve, doc, tol, boundaryTolerance, log, progress, conduit);
    BuildBoundaryMembers(doc, selection, solve, tol, progress);

    if (log)
      Log.Write(LogName, $"  boundaries found: {solve.Boundaries.Count}");

    progress.Finish();
    return solve;
  }

  private static void PrepareBoundaryCurves(
    RhinoDoc doc,
    SelectionData selection,
    double documentTolerance,
    double boundaryTolerance,
    bool log)
  {
    selection.Curves.Clear();
    selection.CurveSourceIds.Clear();
    for (var index = 0; index < selection.ExplicitCurves.Count; index++)
    {
      selection.Curves.Add(selection.ExplicitCurves[index]);
      selection.CurveSourceIds.Add(
        new HashSet<Guid> { selection.ExplicitCurveIds[index] });
    }

    if (selection.FaceSources.Count == 0)
      return;

    var inputFaces = new List<Brep>();
    var inputSourceIds = new List<Guid>();
    foreach (var source in selection.FaceSources)
    {
      var brep = doc.Objects.FindId(source.ObjectId)?.Geometry as Brep;
      if (brep == null || source.FaceIndex < 0 ||
          source.FaceIndex >= brep.Faces.Count)
        continue;

      var duplicate = brep.Faces[source.FaceIndex].DuplicateFace(
        duplicateMeshes: false);
      if (duplicate == null || !duplicate.IsValid)
      {
        duplicate?.Dispose();
        continue;
      }

      inputFaces.Add(duplicate);
      inputSourceIds.Add(source.ObjectId);
    }

    if (inputFaces.Count == 0)
      return;

    var joinTolerance = Math.Max(documentTolerance, boundaryTolerance);
    Brep[]? joinedFaces = null;
    List<int[]>? indexMap = null;
    try
    {
      joinedFaces = Brep.JoinBreps(
        inputFaces,
        joinTolerance,
        doc.ModelAngleToleranceRadians,
        out indexMap);

      if (joinedFaces == null || joinedFaces.Length == 0 ||
          indexMap == null || indexMap.Count != joinedFaces.Length)
      {
        foreach (var joined in joinedFaces ?? Array.Empty<Brep>())
          joined.Dispose();
        joinedFaces = inputFaces
          .Select(face => face.DuplicateBrep())
          .Where(face => face != null)
          .Cast<Brep>()
          .ToArray();
        indexMap = Enumerable.Range(0, joinedFaces.Length)
          .Select(index => new[] { index })
          .ToList();
      }

      var generatedCurveCount = 0;
      for (var joinedIndex = 0; joinedIndex < joinedFaces.Length; joinedIndex++)
      {
        var sourceIds = indexMap[joinedIndex]
          .Where(index => index >= 0 && index < inputSourceIds.Count)
          .Select(index => inputSourceIds[index])
          .ToHashSet();
        if (sourceIds.Count == 0)
          continue;

        var nakedEdges = joinedFaces[joinedIndex].DuplicateNakedEdgeCurves(
          nakedOuter: true,
          nakedInner: true);
        foreach (var edge in nakedEdges ?? Array.Empty<Curve>())
        {
          if (edge == null || !edge.IsValid)
          {
            edge?.Dispose();
            continue;
          }

          selection.Curves.Add(edge);
          selection.CurveSourceIds.Add(new HashSet<Guid>(sourceIds));
          generatedCurveCount++;
        }
      }

      if (log)
      {
        Log.Write(
          LogName,
          $"  face boundaries: inputs={inputFaces.Count} " +
          $"joinedPatches={joinedFaces.Length} nakedCurves={generatedCurveCount} " +
          $"joinTolerance={joinTolerance:G4}");
      }
    }
    finally
    {
      foreach (var joined in joinedFaces ?? Array.Empty<Brep>())
        joined.Dispose();
      foreach (var input in inputFaces)
        input.Dispose();
    }
  }

  private static void LogInputCurves(SelectionData selection, double tol)
  {
    for (var i = 0; i < selection.Curves.Count; i++)
    {
      var curve = selection.Curves[i];
      var start = curve.PointAtStart;
      var end = curve.PointAtEnd;
      Log.Write(LogName,
        $"  curve[{i}] {curve.GetType().Name} IsClosed={curve.IsClosed}" +
        $" TryGetPlane={curve.TryGetPlane(out _, tol)}" +
        $" start=({start.X:F3},{start.Y:F3},{start.Z:F3})" +
        $" end=({end.X:F3},{end.Y:F3},{end.Z:F3})" +
        $" gap={start.DistanceTo(end):G4}");
    }
  }

  private static Dictionary<int, List<double>> CollectSplitParameters(
    SelectionData selection,
    double tol,
    double boundaryTolerance,
    bool log,
    GroupProgress progress)
  {
    long pairs = (long)selection.Curves.Count * (selection.Curves.Count - 1) / 2;
    long candidates = 0;
    var watch=System.Diagnostics.Stopwatch.StartNew();
    progress.Begin("Checking intersections", 5, 58, pairs);
    var bboxes = new BoundingBox[selection.Curves.Count];
    for (var i = 0; i < selection.Curves.Count; i++)
    {
      bboxes[i] = selection.Curves[i].GetBoundingBox(false);
      bboxes[i].Inflate(boundaryTolerance);
    }

    var splitParams = new Dictionary<int, List<double>>();
    var index = new BoundingBoxPairIndex(bboxes,0);
    var later = new List<int>();
    for (var i = 0; i+1 < selection.Curves.Count; i++)
    {
      long rowStart=(long)i*(2L*selection.Curves.Count-i-1)/2;
      progress.Report(rowStart);
      index.FindLater(i,later);
      foreach (int j in later)
      {
        if (candidates++ % ProgressPairBatch == 0) progress.Report(rowStart+j-i);
        using var events = Intersection.CurveCurve(selection.Curves[i], selection.Curves[j], tol, tol);
        var pointCount = 0;
        var overlapCount = 0;
        if (events != null)
        {
          foreach (var ev in events)
          {
            if (ev.IsPoint)
            {
              pointCount++;
              AddSplitParam(splitParams, i, ev.ParameterA);
              AddSplitParam(splitParams, j, ev.ParameterB);
            }
            else
            {
              overlapCount++;
            }
          }
        }

        if (log && (pointCount > 0 || overlapCount > 0))
          Log.Write(LogName, $"  intersect[{i},{j}] pointEvents={pointCount} overlapEvents={overlapCount}");
      }
    }

    progress.Report(pairs);
    Log.Write(LogName,$"  boundary intersection pairs={pairs} candidates={candidates} elapsed_ms={watch.ElapsedMilliseconds}");
    return splitParams;
  }

  private static void AddSplitParam(Dictionary<int, List<double>> splitParams, int curveIndex, double parameter)
  {
    if (!splitParams.TryGetValue(curveIndex, out var list))
    {
      list = new List<double>();
      splitParams[curveIndex] = list;
    }

    list.Add(parameter);
  }

  private static void SplitInputCurves(
    SelectionData selection,
    Dictionary<int, List<double>> splitParams,
    List<Curve> segments,
    List<int> segmentOriginIndices,
    bool log,
    GroupProgress progress)
  {
    for (var i = 0; i < selection.Curves.Count; i++)
    {
      progress.Report(i);
      if (!splitParams.TryGetValue(i, out var parameters) || parameters.Count == 0)
      {
        segments.Add(selection.Curves[i]);
        segmentOriginIndices.Add(i);
        if (log)
          Log.Write(LogName, $"  split[{i}] no intersections -> kept as-is");
        continue;
      }

      var split = selection.Curves[i].Split(parameters);
      if (split != null && split.Length > 0)
      {
        foreach (var segment in split)
        {
          if (segment == null)
            continue;
          segments.Add(segment);
          segmentOriginIndices.Add(i);
        }

        if (log)
          Log.Write(LogName, $"  split[{i}] {CountText.Format(parameters.Count, "parameter")} -> {CountText.Format(split.Length, "segment")}");
      }
      else
      {
        segments.Add(selection.Curves[i]);
        segmentOriginIndices.Add(i);
        if (log)
          Log.Write(LogName, $"  split[{i}] Split() returned null/empty -> kept as-is");
      }
    }
  }

  private static void TrimDeadEnds(
    List<Curve> segments,
    List<int> segmentOriginIndices,
    double boundaryTolerance,
    bool log)
  {
    if (segments.Count == 0)
      return;

    var endpoints = new Point3d[segments.Count * 2];
    for (var i = 0; i < segments.Count; i++)
    {
      endpoints[i*2] = segments[i].PointAtStart;
      endpoints[i*2+1] = segments[i].PointAtEnd;
    }
    var nodes=new int[endpoints.Length];
    int nodeCount=OrderedPointIndex.Collect(endpoints,boundaryTolerance,nodes).Count;
    var removed=FindDanglingSegments(nodes,nodeCount,out int removedCount,out int trimRounds);
    if(removedCount>0)
    {
      int kept=0;
      for(int i=0;i<segments.Count;i++)
      {
        if(removed[i])continue;
        segments[kept]=segments[i];segmentOriginIndices[kept]=segmentOriginIndices[i];kept++;
      }
      segments.RemoveRange(kept,removedCount);
      segmentOriginIndices.RemoveRange(kept,removedCount);
    }

    if (log)
    {
      Log.Write(LogName,
        $"  dead-end trimming: {trimRounds} rounds, {removedCount} removed," +
        $" {segments.Count} core segments remain");
      if (segments.Count == 0)
        Log.Write(LogName, "  no core segments after trimming -> no boundaries");
    }
  }

  private static bool[] FindDanglingSegments(int[] nodes,int nodeCount,out int removedCount,out int trimRounds)
  {
    var degree=new int[nodeCount];
    var firstIncident=new int[nodeCount];Array.Fill(firstIncident,-1);
    var nextIncident=new int[nodes.Length];
    for(int end=0;end<nodes.Length;end++)
    {
      int node=nodes[end];degree[node]++;
      nextIncident[end]=firstIncident[node];firstIncident[node]=end;
    }
    var leaves=new Queue<(int Node,int Round)>();
    for(int node=0;node<nodeCount;node++)if(degree[node]==1)leaves.Enqueue((node,1));
    var removed=new bool[nodes.Length/2];
    removedCount=0;trimRounds=1;
    while(leaves.TryDequeue(out var leaf))
    {
      if(degree[leaf.Node]!=1)continue;
      int end=firstIncident[leaf.Node];
      while(end>=0&&removed[end/2])end=nextIncident[end];
      if(end<0)continue;
      // The two entries for an edge are consecutive, and a loop adds two to its node's degree.
      int other=nodes[end^1];
      removed[end/2]=true;removedCount++;degree[leaf.Node]--;
      trimRounds=Math.Max(trimRounds,leaf.Round+1);
      if(--degree[other]==1)leaves.Enqueue((other,leaf.Round+1));
    }
    return removed;
  }

  private static void JoinCoreSegments(
    BoundarySolve solve,
    RhinoDoc doc,
    double tol,
    double boundaryTolerance,
    bool log,
    GroupProgress progress,
    BoundaryPreviewConduit? conduit = null)
  {
    if (solve.CoreSegments.Count == 0)
      return;

    if (log)
      Log.Write(LogName, $"  joining {solve.CoreSegments.Count} core segments...");

    var components = GroupBoundaryTopology.ConnectedComponents(
      solve.CoreSegments.Select(curve => curve.PointAtStart).ToArray(),
      solve.CoreSegments.Select(curve => curve.PointAtEnd).ToArray(), boundaryTolerance);
    if (log)
      Log.Write(LogName, $"  connected boundary components={components.Count}");
    progress.Begin("Tracing closed boundaries", 72, 86, components.Count);
    int completed = 0;
    var candidateIndex = 0;
    foreach (var component in components)
    {
      var curves = component.Select(index => solve.CoreSegments[index]).ToArray();
      var candidates = new List<Curve>();
      try
      {
        candidates = GroupBoundaryTopology.PlanarRegions(curves, tol, boundaryTolerance);
      }
      catch (Exception ex)
      {
        Log.Write(LogName, $"  planar regions unavailable: {ex.Message}; trying endpoint joins");
      }
      // Region tracing follows closed cycles through junctions instead of greedily
      // joining unrelated branches. Endpoint joining remains available for small gaps.
      if (candidates.Count == 0)
        candidates.AddRange(Curve.JoinCurves(curves, boundaryTolerance) ?? Array.Empty<Curve>());
      if (log)
        Log.Write(LogName, $"  component segments={curves.Length} candidate loops/chains={candidates.Count}");
      foreach (var candidate in candidates)
        AddBoundaryCandidate(candidate, candidateIndex++, solve, doc, tol, boundaryTolerance, log, conduit);
      progress.Report(++completed);
    }
  }

  private static void AddBoundaryCandidate(
    Curve candidate, int index, BoundarySolve solve, RhinoDoc doc,
    double tol, double boundaryTolerance, bool log, BoundaryPreviewConduit? conduit)
  {
    var curve = TryCloseSmallGap(candidate, boundaryTolerance, log, index);
    if (!ReferenceEquals(curve, candidate))
      candidate.Dispose();
    var start = curve.PointAtStart;
    var end = curve.PointAtEnd;
    var hasPlane = curve.TryGetPlane(out var plane, tol);

    if (log)
    {
      var len = curve.GetLength();
      var bbox = curve.GetBoundingBox(accurate: false);
      Log.Write(LogName,
        $"  joined[{index}] {curve.GetType().Name} IsClosed={curve.IsClosed} TryGetPlane={hasPlane}" +
        $" len={len:F3}" +
        $" bbox={bbox.Min.X:F1},{bbox.Min.Y:F1}..{bbox.Max.X:F1},{bbox.Max.Y:F1}" +
        $" gap={start.DistanceTo(end):G4}");
    }

    if (!curve.IsClosed || !hasPlane)
    {
      // Track the gap of the largest open chain — most likely the intended outer boundary.
      var gap = curve.PointAtStart.DistanceTo(curve.PointAtEnd);
      if (gap > 0 && solve.NearMissSourceLength < curve.GetLength())
      {
        solve.NearMissGap = gap;
        solve.NearMissSourceLength = curve.GetLength();
      }
      curve.Dispose();
      return;
    }

    solve.Boundaries.Add(new BoundaryInfo(curve, plane, BuildHatchLines(curve, plane, doc.ModelAbsoluteTolerance, boundaryTolerance)));
    UpdateDiscoveryBoundaryIndices(solve, tol, doc.ModelAngleToleranceRadians);
    if (conduit != null) { conduit.Solve = solve; doc.Views.Redraw(); RhinoApp.Wait(); }
  }

  private static void UpdateDiscoveryBoundaryIndices(BoundarySolve solve, double tolerance, double angleTolerance)
  {
    var latest = solve.Boundaries.Count - 1;
    var boundary = solve.Boundaries[latest];
    if (solve.DiscoveryBoundaryIndices.Any(index => ContainsBoundary(
          solve.Boundaries[index], boundary, tolerance, solve.Tolerance, angleTolerance)))
      return;
    solve.DiscoveryBoundaryIndices.RemoveAll(index => ContainsBoundary(
      boundary, solve.Boundaries[index], tolerance, solve.Tolerance, angleTolerance));
    solve.DiscoveryBoundaryIndices.Add(latest);
  }

  private static Curve TryCloseSmallGap(Curve curve, double boundaryTolerance, bool log, int index)
  {
    if (curve.IsClosed)
      return curve;

    var start = curve.PointAtStart;
    var end = curve.PointAtEnd;
    var gap = start.DistanceTo(end);
    if (gap <= 0.0 || gap > boundaryTolerance)
      return curve;

    using var bridge = new LineCurve(end, start);
    var reclosed = Curve.JoinCurves(new Curve[] { curve, bridge }, boundaryTolerance);
    if (reclosed?.Length == 1 && reclosed[0] != null && reclosed[0].IsClosed)
    {
      if (log)
        Log.Write(LogName, $"  joined[{index}] gap={gap:G4} <= closingTol={boundaryTolerance:G4} -> bridged and closed");
      return reclosed[0];
    }

    foreach (var unused in reclosed ?? Array.Empty<Curve>())
      unused?.Dispose();
    return curve;
  }

  private static void BuildBoundaryMembers(
    RhinoDoc doc,
    SelectionData selection,
    BoundarySolve solve,
    double tol,
    GroupProgress progress)
  {
    progress.Begin("Assigning objects", 86, 96, solve.Boundaries.Count);
    solve.BoundaryMembers.Clear();
    solve.GroupBoundaryIndices.Clear();

    // Pre-fetch all objects and their bboxes once to avoid repeated FindId calls.
    var allObjects = new (RhinoObject? Obj, BoundingBox Bbox)[selection.AllIds.Count];
    for (var k = 0; k < selection.AllIds.Count; k++)
    {
      var obj = doc.Objects.FindId(selection.AllIds[k]);
      allObjects[k] = (obj, obj?.Geometry?.GetBoundingBox(accurate: false) ?? BoundingBox.Empty);
    }

    var boundaryBboxes = solve.Boundaries.Select(b => b.Curve.GetBoundingBox(false)).ToArray();
    var midpoints=solve.CoreSegments.Select(curve=>curve.PointAt(curve.Domain.Mid)).ToArray();

    foreach (var (boundary, bndBbox) in solve.Boundaries.Zip(boundaryBboxes, (b, bb) => (b, bb)))
    {
      var members = new HashSet<Guid>();
      var localBounds=boundary.Curve.GetBoundingBox(boundary.Plane);

      for (var i = 0; i < solve.CoreSegments.Count; i++)
      {
        var midpoint = midpoints[i];
        if(localBounds.IsValid)
        {
          var relative=midpoint-boundary.Plane.Origin;
          double x=relative*boundary.Plane.XAxis, y=relative*boundary.Plane.YAxis;
          if(x<localBounds.Min.X-tol||x>localBounds.Max.X+tol||y<localBounds.Min.Y-tol||y>localBounds.Max.Y+tol)
            continue;
        }
        var containment = boundary.Curve.Contains(midpoint, boundary.Plane, tol);
        if (containment == PointContainment.Coincident)
        {
          foreach (var sourceId in selection.CurveSourceIds[solve.CoreOriginIndices[i]])
            members.Add(sourceId);
        }
      }

      for (var k = 0; k < allObjects.Length; k++)
      {
        var id = selection.AllIds[k];
        if (members.Contains(id)) continue;
        var (obj, objBbox) = allObjects[k];
        if (obj == null) continue;

        // Skip objects whose bbox doesn't overlap the boundary bbox at all.
        if (objBbox.IsValid && (objBbox.Min.X > bndBbox.Max.X || objBbox.Max.X < bndBbox.Min.X ||
                                 objBbox.Min.Y > bndBbox.Max.Y || objBbox.Max.Y < bndBbox.Min.Y))
          continue;

        if (AnyPointInsideBoundary(obj, objBbox, bndBbox, boundary.Curve, boundary.Plane, tol))
          members.Add(id);
      }

      Log.Write(LogName, $"  boundary members={members.Count}/{selection.AllIds.Count}");
      solve.BoundaryMembers.Add(members);
      progress.Report(solve.BoundaryMembers.Count);
    }

    // Compare nested loops in their common plane, allowing the configured small depth gap.
    progress.Begin("Checking nested boundaries", 96, ProgressMaximum, solve.BoundaryMembers.Count);
    var nestedIndices = new HashSet<int>();
    for (var inner = 0; inner < solve.BoundaryMembers.Count; inner++)
    {
      for (var outer = 0; outer < solve.BoundaryMembers.Count; outer++)
      {
        if (outer == inner) continue;
        if (!ContainsBoundary(
              solve.Boundaries[outer], solve.Boundaries[inner],
              tol, solve.Tolerance, doc.ModelAngleToleranceRadians))
          continue;
        nestedIndices.Add(inner);
        foreach (var id in solve.BoundaryMembers[inner])
          solve.BoundaryMembers[outer].Add(id);
      }
      progress.Report(inner + 1);
    }
    solve.GroupBoundaryIndices.AddRange(
      SelectGroupBoundaryIndices(solve.BoundaryMembers, nestedIndices));
    solve.MembersReady = true;
    Log.Write(LogName, $"  grouping boundaries={solve.GroupBoundaryIndices.Count} candidates={solve.Boundaries.Count}");
  }

  private static bool ContainsBoundary(
    BoundaryInfo outer,
    BoundaryInfo inner,
    double tolerance,
    double boundaryTolerance,
    double angleTolerance)
  {
    if (Math.Abs(outer.Plane.Normal * inner.Plane.Normal) < Math.Cos(angleTolerance))
      return false;
    var toPlane = Transform.PlaneToPlane(outer.Plane, Plane.WorldXY);
    var outerBox = outer.Curve.GetBoundingBox(toPlane);
    var innerBox = inner.Curve.GetBoundingBox(toPlane);
    if (!outerBox.IsValid || !innerBox.IsValid ||
        innerBox.Min.X < outerBox.Min.X - tolerance || innerBox.Max.X > outerBox.Max.X + tolerance ||
        innerBox.Min.Y < outerBox.Min.Y - tolerance || innerBox.Max.Y > outerBox.Max.Y + tolerance ||
        innerBox.Min.Z > outerBox.Max.Z + boundaryTolerance ||
        innerBox.Max.Z < outerBox.Min.Z - boundaryTolerance)
      return false;
    using var projectedInner = Curve.ProjectToPlane(inner.Curve, outer.Plane);
    return projectedInner != null && Curve.PlanarClosedCurveRelationship(
      projectedInner, outer.Curve, outer.Plane, tolerance) == RegionContainment.AInsideB;
  }

  private static IEnumerable<int> SelectGroupBoundaryIndices(
    IReadOnlyList<HashSet<Guid>> boundaryMembers,
    IReadOnlySet<int> nestedIndices)
  {
    for (var i = 0; i < boundaryMembers.Count; i++)
    {
      var members = boundaryMembers[i];
      if (members.Count < 2 || nestedIndices.Contains(i))
        continue;

      var isSubset = false;
      for (var j = 0; j < boundaryMembers.Count; j++)
      {
        if (j == i)
          continue;

        var otherMembers = boundaryMembers[j];
        if (otherMembers.Count < members.Count)
          continue;

        if (members.IsSubsetOf(otherMembers) &&
            (otherMembers.Count > members.Count || j < i && !nestedIndices.Contains(j)))
        {
          isSubset = true;
          break;
        }
      }

      if (isSubset)
        continue;
      yield return i;
    }
  }

  private static int CreateGroups(RhinoDoc doc, SelectionData selection, BoundarySolve solve)
  {
    var data = PartGroupData.Capture(doc, selection.AllIds);
    var plans = new List<(int Boundary, PartGroupData.Snapshot? Source)>();
    foreach (int index in solve.GroupBoundaryIndices)
    {
      var candidates = PartGroupData.Candidates(data, solve.BoundaryMembers[index]);
      PartGroupData.Snapshot? source = null;
      if ((_flattenGroups || candidates.Length <= 1) && !PartGroupData.TryChooseSource(doc, candidates, out source)) return -1;
      plans.Add((index, source));
    }
    var groupCount = 0;
    using var progress = new GroupProgress(doc, updateWhileWorking: false);
    if (plans.Count > 0) progress.Begin("Creating groups", 0, ProgressMaximum, plans.Count);
    int completed = 0;
    foreach (var plan in plans)
    {
      int i = plan.Boundary;
      var members = solve.BoundaryMembers[i];

      Log.Write(LogName, $"  boundary[{i}] members={members.Count} -> group");
      if (!PartGroupData.ApplyGroup(doc, members, plan.Source, _flattenGroups, out var groupIndex))
      {
        Log.Write(LogName, $"  boundary[{i}] grouping failed; memberships retained");
        progress.Report(++completed);
        continue;
      }
      groupCount++;
      Log.Write(LogName, $"  boundary[{i}] group index={groupIndex} members={members.Count}");
      progress.Report(++completed);
    }

    return groupCount;
  }

  private static void LoadPersistedOptions()
  {
    _flattenGroups = ToolsOptionStore.Read(
      OptionsSectionName,
      section => ToolsOptionStore.TryGetBool(section, "flattenGroups", out var v)
        ? v
        : ConfiguredDefaultFlattenGroups);
  }

  internal static void RefreshBoundaryDefault()=>_boundaryTolerance=null;

  private static void SavePersistedOptions()
  {
    ToolsOptionStore.Update(OptionsSectionName, section => section["flattenGroups"] = _flattenGroups);
  }

  // Returns true if any part of the object is inside or on the boundary.
  private static bool AnyPointInsideBoundary(RhinoObject obj, BoundingBox objBbox,
    BoundingBox bndBbox, Curve boundary, Plane plane, double tol)
  {
    PointContainment Check(Point3d pt) => boundary.Contains(pt, plane, tol);

    if (obj.Geometry is Curve crv)
    {
      foreach (var t in new[] { 0.0, 0.25, 0.5, 0.75, 1.0 })
      {
        var c = Check(crv.PointAtNormalizedLength(t));
        if (c is PointContainment.Inside or PointContainment.Coincident)
          return true;
      }
      // CurveCurve is only needed for straddle: skip when object bbox is fully inside boundary bbox.
      if (objBbox.IsValid && bndBbox.Contains(objBbox))
        return false;
      var events = Intersection.CurveCurve(crv, boundary, tol, 0);
      return events != null && events.Count > 0;
    }

    var p = RepresentativePoint(obj);
    return p.HasValue && Check(p.Value) is PointContainment.Inside or PointContainment.Coincident;
  }

  private static Point3d? RepresentativePoint(RhinoObject obj)
  {
    var geometry = obj.Geometry;
    if (geometry == null)
      return null;

    if (geometry is Point point)
      return point.Location;

    if (geometry is Curve curve)
      return curve.PointAt(curve.Domain.Mid);

    var bbox = geometry.GetBoundingBox(accurate: true);
    return bbox.IsValid ? bbox.Center : null;
  }

  private static double DefaultBoundaryTolerance(RhinoDoc doc)
  {
    return Math.Max(doc.ModelAbsoluteTolerance * 100.0, 1.0e-6);
  }

  private static List<Line> BuildHatchLines(Curve boundary, Plane plane, double tol, double boundaryTolerance)
  {
    var samples = CurveSamples(boundary, 96);
    if (samples.Count == 0)
      return new List<Line>();

    var first = true;
    var minU = 0.0;
    var maxU = 0.0;
    var minV = 0.0;
    var maxV = 0.0;
    foreach (var point in samples)
    {
      if (!plane.ClosestParameter(point, out var u, out var v))
        continue;

      if (first)
      {
        minU = maxU = u;
        minV = maxV = v;
        first = false;
      }
      else
      {
        minU = Math.Min(minU, u);
        maxU = Math.Max(maxU, u);
        minV = Math.Min(minV, v);
        maxV = Math.Max(maxV, v);
      }
    }

    if (first)
      return new List<Line>();

    var width = maxU - minU;
    var height = maxV - minV;
    var diagonal = Math.Sqrt(width * width + height * height);
    if (diagonal <= tol)
      return new List<Line>();

    var centerU = 0.5 * (minU + maxU);
    var centerV = 0.5 * (minV + maxV);
    var spacing = Math.Max(diagonal / 32.0, Math.Max(boundaryTolerance, tol) * 2.0);
    var halfLength = diagonal * 0.75;
    var stepCount = Math.Max(80, Math.Min(220, (int)Math.Ceiling(diagonal / Math.Max(spacing * 0.25, tol))));
    var step = (halfLength * 2.0) / stepCount;

    const double invSqrt2 = 0.7071067811865475;
    var dirU = invSqrt2;
    var dirV = invSqrt2;
    var normU = -invSqrt2;
    var normV = invSqrt2;

    var corners = new[]
    {
      (U: minU - spacing, V: minV - spacing),
      (U: maxU + spacing, V: minV - spacing),
      (U: maxU + spacing, V: maxV + spacing),
      (U: minU - spacing, V: maxV + spacing)
    };

    var minOffset = double.MaxValue;
    var maxOffset = double.MinValue;
    foreach (var corner in corners)
    {
      var offset = (corner.U - centerU) * normU + (corner.V - centerV) * normV;
      minOffset = Math.Min(minOffset, offset);
      maxOffset = Math.Max(maxOffset, offset);
    }

    var result = new List<Line>();
    for (var offset = minOffset; offset <= maxOffset + spacing * 0.5; offset += spacing)
    {
      Point3d? runStart = null;
      Point3d previous = Point3d.Unset;

      for (var i = 0; i <= stepCount; i++)
      {
        var along = -halfLength + step * i;
        var u = centerU + dirU * along + normU * offset;
        var v = centerV + dirV * along + normV * offset;
        var point = plane.PointAt(u, v);
        var containment = boundary.Contains(point, plane, tol);
        var inside = containment is PointContainment.Inside or PointContainment.Coincident;

        if (inside)
        {
          runStart ??= point;
          previous = point;
          continue;
        }

        if (runStart.HasValue && previous.IsValid && runStart.Value.DistanceTo(previous) > tol)
          result.Add(new Line(runStart.Value, previous));

        runStart = null;
        previous = point;
      }

      if (runStart.HasValue && previous.IsValid && runStart.Value.DistanceTo(previous) > tol)
        result.Add(new Line(runStart.Value, previous));
    }

    return result;
  }

  private static List<Point3d> CurveSamples(Curve curve, int count)
  {
    var points = new List<Point3d>();
    if (curve == null || !curve.IsValid)
      return points;

    var parameters = curve.DivideByCount(Math.Max(4, count), true);
    if (parameters != null && parameters.Length > 0)
    {
      foreach (var parameter in parameters)
        points.Add(curve.PointAt(parameter));
      return points;
    }

    points.Add(curve.PointAtStart);
    points.Add(curve.PointAtEnd);
    return points;
  }

  private sealed class GroupProgress(RhinoDoc doc, bool updateWhileWorking) : IDisposable
  {
    private readonly System.Diagnostics.Stopwatch _elapsed = System.Diagnostics.Stopwatch.StartNew();
    private bool _attempted;
    private bool _ownsMeter;
    private long _nextRefresh;
    private string _activity = string.Empty;
    private int _start, _end;
    private long _total;

    internal void Begin(string activity, int start, int end = ProgressMaximum, long total = 0)
    {
      _activity = activity;
      _start = start;
      _end = end;
      _total = total;
      Refresh(0, force: true);
    }

    internal void Report(long completed) => Refresh(completed, force: _total > 0 && completed >= _total);
    internal void Finish() => Begin("Boundaries ready", ProgressMaximum);

    private void Refresh(long completed, bool force)
    {
      if (doc.IsHeadless) return;
      long milliseconds = _elapsed.ElapsedMilliseconds;
      if (!force && milliseconds < _nextRefresh) return;
      _nextRefresh = milliseconds + ProgressRefreshMilliseconds;

      long seconds = milliseconds / 1000;
      string count = _total > 0 ? $" {completed:N0}/{_total:N0}" : string.Empty;
      string label = $"vGroup: {_activity}{count} | {seconds / 60}:{seconds % 60:00}";
      uint serial = doc.RuntimeSerialNumber;
      if (!_attempted)
      {
        _attempted = true;
        _ownsMeter = StatusBar.ShowProgressMeter(serial, 0, ProgressMaximum, label,
          embedLabel: false, showPercentComplete: true) == 1;
      }
      if (_ownsMeter)
      {
        int percent = _total > 0 ? _start + (int)((_end - _start) * completed / _total) : _start;
        StatusBar.UpdateProgressMeter(serial, label, percent, absolute: true);
      }
      if (updateWhileWorking) RhinoApp.Wait();
    }

    public void Dispose()
    {
      if (_ownsMeter) StatusBar.HideProgressMeter(doc.RuntimeSerialNumber);
    }
  }

  private sealed class SelectionData
  {
    public List<Guid> AllIds { get; } = new();
    public List<Curve> ExplicitCurves { get; } = new();
    public List<Guid> ExplicitCurveIds { get; } = new();
    public List<FaceBoundarySource> FaceSources { get; } = new();
    public List<Curve> Curves { get; } = new();
    public List<HashSet<Guid>> CurveSourceIds { get; } = new();
    public bool HasBoundaryGeometry =>
      ExplicitCurves.Count > 0 || FaceSources.Count > 0;
  }

  private readonly record struct FaceBoundarySource(Guid ObjectId, int FaceIndex);

  private sealed class BoundarySolve
  {
    public BoundarySolve(double tolerance)
    {
      Tolerance = tolerance;
    }

    public double Tolerance { get; }
    public List<BoundaryInfo> Boundaries { get; } = new();
    public List<Curve> CoreSegments { get; } = new();
    public List<int> CoreOriginIndices { get; } = new();
    public List<HashSet<Guid>> BoundaryMembers { get; } = new();
    public List<int> GroupBoundaryIndices { get; } = new();
    public List<int> DiscoveryBoundaryIndices { get; } = new();
    public bool MembersReady { get; set; }
    public IReadOnlyList<int> PreviewBoundaryIndices =>
      MembersReady ? GroupBoundaryIndices : DiscoveryBoundaryIndices;
    // Gap of the nearest open chain that could close into a boundary if tolerance were raised.
    public double NearMissGap { get; set; } = double.MaxValue;
    public double NearMissSourceLength { get; set; }
  }

  private sealed record BoundaryInfo(Curve Curve, Plane Plane, List<Line> HatchLines);

  private sealed class BoundaryPreviewConduit : DisplayConduit
  {
    public BoundarySolve? Solve { get; set; }

    protected override void PostDrawObjects(DrawEventArgs e)
    {
      var solve = Solve;
      if (solve == null)
        return;

      foreach (var i in solve.PreviewBoundaryIndices)
      {
        var boundary = solve.Boundaries[i];
        foreach (var line in boundary.HatchLines)
          PreviewDisplay.DrawLine(e.Display, line.From, line.To, BoundaryHatchColor);
        PreviewDisplay.DrawCurve(e.Display, boundary.Curve, BoundaryOutlineColor, 2);
      }
    }
  }
}
