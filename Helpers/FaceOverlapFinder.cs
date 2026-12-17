using System.Diagnostics;
using Rhino;
using Rhino.Geometry;

namespace vTools.Commands;

internal static class FaceOverlapFinder
{
  private const int BufferedPairLimit = 65_536; // Maximum exact-check candidates retained by a progress-counting scan; larger scans repeat the bounds query.
  private const double PlanarEnvelopeToleranceFactor = 2; // Extra allowance, in summed trim and match tolerances, for safe Boolean rejection.
  // Detection defaults and customizable limits
  [global::vTools.CommandDefault("FaceOverlapFinder", "vTools.Commands.FaceOverlapFinder.DefaultInteriorGridDivisions", "Number of equal U/V cells sampled inside each curved face; integer >= 2.")] private const int DefaultInteriorGridDivisions = 10; // Number of equal U/V cells sampled inside each curved face; integer >= 2.

  private static readonly int ConfiguredDefaultInteriorGridDivisions = global::vTools.CommandDefaults.Get("FaceOverlapFinder", "vTools.Commands.FaceOverlapFinder.DefaultInteriorGridDivisions", DefaultInteriorGridDivisions); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("FaceOverlapFinder", "vTools.Commands.FaceOverlapFinder.DefaultBoundarySamples", "Samples taken around each face loop to detect narrow curved overlaps; integer >= 2.")] private const int DefaultBoundarySamples = 16; // Samples taken around each face loop to detect narrow curved overlaps; integer >= 2.

  private static readonly int ConfiguredDefaultBoundarySamples = global::vTools.CommandDefaults.Get("FaceOverlapFinder", "vTools.Commands.FaceOverlapFinder.DefaultBoundarySamples", DefaultBoundarySamples); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("FaceOverlapFinder", "vTools.Commands.FaceOverlapFinder.DefaultNormalAngleDegrees", "Maximum angular difference between coincident face normals, in degrees from parallel or antiparallel.")] private const double DefaultNormalAngleDegrees = 2.0; // Maximum angular difference between coincident face normals, in degrees from parallel or antiparallel.

  private static readonly double ConfiguredDefaultNormalAngleDegrees = global::vTools.CommandDefaults.Get("FaceOverlapFinder", "vTools.Commands.FaceOverlapFinder.DefaultNormalAngleDegrees", DefaultNormalAngleDegrees); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("FaceOverlapFinder", "vTools.Commands.FaceOverlapFinder.MinimumPlanarAreaToleranceFactor", "Multiplier applied to tolerance squared when rejecting edge-only planar contact.")] private const double MinimumPlanarAreaToleranceFactor = 4.0; // Multiplier applied to tolerance squared when rejecting edge-only planar contact.

  private static readonly double ConfiguredMinimumPlanarAreaToleranceFactor = global::vTools.CommandDefaults.Get("FaceOverlapFinder", "vTools.Commands.FaceOverlapFinder.MinimumPlanarAreaToleranceFactor", MinimumPlanarAreaToleranceFactor); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("FaceOverlapFinder", "vTools.Commands.FaceOverlapFinder.PlanarBooleanRefinementLevels", "Number of planar-intersection attempts from the requested tolerance toward finer tolerances; integer >= 1.")] private const int PlanarBooleanRefinementLevels = 3; // Number of planar-intersection attempts from the requested tolerance toward finer tolerances; integer >= 1.

  private static readonly int ConfiguredPlanarBooleanRefinementLevels = global::vTools.CommandDefaults.Get("FaceOverlapFinder", "vTools.Commands.FaceOverlapFinder.PlanarBooleanRefinementLevels", PlanarBooleanRefinementLevels); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("FaceOverlapFinder", "vTools.Commands.FaceOverlapFinder.PlanarBooleanToleranceScale", "Tolerance multiplier applied at each planar-intersection refinement level; greater than 0.0 and less than 1.0.")] private const double PlanarBooleanToleranceScale = 0.1; // Tolerance multiplier applied at each planar-intersection refinement level; greater than 0.0 and less than 1.0.

  private static readonly double ConfiguredPlanarBooleanToleranceScale = global::vTools.CommandDefaults.Get("FaceOverlapFinder", "vTools.Commands.FaceOverlapFinder.PlanarBooleanToleranceScale", PlanarBooleanToleranceScale); // Resolved once from advanced defaults; restart Rhino after changes.

  internal readonly record struct FaceReference(Guid ObjectId, int FaceIndex);

  internal readonly record struct FacePair(FaceReference First, FaceReference Second);

  internal sealed record FaceItem(FaceReference Reference, BrepFace Face);

  internal sealed record Result(
    HashSet<FaceReference> OverlappingFaces,
    IReadOnlyList<FacePair> OverlappingPairs,
    int FaceCount,
    int PairChecks,
    int OverlapHits);

  // Only the search worker writes these counters; callers read them after the scan finishes.
  internal sealed class SearchProfile
  {
    internal long SetupTicks, FacePreparationTicks, SampleBuildTicks, ProjectionTicks, PlanarTicks, BooleanTicks;
    internal int SampleBatches, BuiltSamples, ProjectionChecks, SkippedSamples, InteriorHits, BooleanAttempts, PlanarRejections;

    public override string ToString() => FormattableString.Invariant(
      $"setup_ms={Ms(SetupTicks):F2} prepare_ms={Ms(FacePreparationTicks):F2} sample_ms={Ms(SampleBuildTicks):F2} projection_ms={Ms(ProjectionTicks):F2} planar_ms={Ms(PlanarTicks):F2} boolean_ms={Ms(BooleanTicks):F2} sample_batches={SampleBatches} samples={BuiltSamples} projected={ProjectionChecks} skipped_samples={SkippedSamples} interior_hits={InteriorHits} planar_rejections={PlanarRejections} booleans={BooleanAttempts}");

    private static double Ms(long ticks) => ticks * (1000.0 / Stopwatch.Frequency);
  }

  internal static Result Find(
    IReadOnlyCollection<FaceItem> inputFaces,
    double coincidenceTolerance,
    double areaTolerance,
    Func<FaceReference, FaceReference, bool>? pairFilter = null,
    CancellationToken cancellation = default,
    Action<int, int>? reportProgress = null,
    Action<FacePair>? reportOverlap = null,
    SearchProfile? profile = null)
  {
    long setupStarted=profile==null?0:Stopwatch.GetTimestamp();
    coincidenceTolerance = Math.Max(
      coincidenceTolerance,
      RhinoMath.ZeroTolerance);
    areaTolerance = Math.Max(areaTolerance, RhinoMath.ZeroTolerance);
    var faces = inputFaces
      .Where(item => item.Face != null && item.Face.IsValid)
      .Select(item => (Item: item, Bounds: item.Face.GetBoundingBox(accurate: false)))
      .Where(item => item.Bounds.IsValid)
      .ToList();
    var prepared = new PreparedFace?[faces.Count];
    cancellation.ThrowIfCancellationRequested();
    var index = new BoundingBoxPairIndex(faces.Select(face => face.Bounds).ToArray(),coincidenceTolerance);

    PreparedFace Prepared(int index)
    {
      if(prepared[index] is {} existing)return existing;
      long started=profile==null?0:Stopwatch.GetTimestamp();
      var created=Prepare(faces[index].Item,faces[index].Bounds,coincidenceTolerance,areaTolerance,profile);
      if(profile!=null)profile.FacePreparationTicks+=Stopwatch.GetTimestamp()-started;
      return prepared[index]=created;
    }

    var overlaps = new HashSet<FaceReference>();
    var overlappingPairs = new List<FacePair>();
    var pairChecks = 0;
    var overlapHits = 0;

    IEnumerable<(int First, int Second)> CandidatePairs()
    {
      bool Included(int first,int second)=>pairFilter==null||pairFilter(faces[first].Item.Reference,faces[second].Item.Reference);
      if(index.ScanDirectly)
      {
        for(int first=0;first+1<faces.Count;first++)
          for(int second=first+1;second<faces.Count;second++)
          {
            cancellation.ThrowIfCancellationRequested();
            if(Included(first,second)&&BoundingBoxPairIndex.BoundsMeet(faces[first].Bounds,faces[second].Bounds,coincidenceTolerance))
              yield return (first,second);
          }
        yield break;
      }
      var later=new List<int>();
      for (var firstIndex = 0; firstIndex < faces.Count; firstIndex++)
      {
        cancellation.ThrowIfCancellationRequested();
        index.FindLater(firstIndex,later);
        foreach (int secondIndex in later)
        {
          cancellation.ThrowIfCancellationRequested();
          if (Included(firstIndex,secondIndex))
            yield return (firstIndex, secondIndex);
        }
      }
    }

    int total=0;
    List<(int First,int Second)>? buffer=reportProgress==null?null:[];
    if(reportProgress!=null)
      foreach(var pair in CandidatePairs())
      {
        if(total++==BufferedPairLimit)buffer=null;
        buffer?.Add(pair);
      }
    if(profile!=null)profile.SetupTicks+=Stopwatch.GetTimestamp()-setupStarted;
    reportProgress?.Invoke(0, total);
    foreach (var (firstIndex, secondIndex) in (IEnumerable<(int,int)>?)buffer??CandidatePairs())
    {
      cancellation.ThrowIfCancellationRequested();
      var first = Prepared(firstIndex);
      var second = Prepared(secondIndex);
      if (FacesShareArea(first, second, coincidenceTolerance, areaTolerance, profile))
      {
        overlaps.Add(first.Reference);
        overlaps.Add(second.Reference);
        var pair = new FacePair(first.Reference, second.Reference);
        overlappingPairs.Add(pair);
        overlapHits++;
        reportOverlap?.Invoke(pair);
      }
      pairChecks++;
      reportProgress?.Invoke(pairChecks, total);
    }

    return new Result(
      overlaps,
      overlappingPairs,
      faces.Count,
      pairChecks,
      overlapHits);
  }

  internal static List<Brep> CreateOverlapAreas(
    IReadOnlyCollection<FaceItem> inputFaces,
    IReadOnlyCollection<FacePair> overlappingPairs,
    double coincidenceTolerance,
    double areaTolerance)
  {
    coincidenceTolerance = Math.Max(
      coincidenceTolerance,
      RhinoMath.ZeroTolerance);
    areaTolerance = Math.Max(areaTolerance, RhinoMath.ZeroTolerance);
    var facesByReference = inputFaces.ToDictionary(face => face.Reference);
    var prepared = new Dictionary<FaceReference,PreparedFace>();
    var overlapAreas = new List<Brep>();

    PreparedFace ForArea(FaceItem face)
    {
      if(!prepared.TryGetValue(face.Reference,out var value))
        prepared[face.Reference]=value=Prepare(face,BoundingBox.Empty,coincidenceTolerance,areaTolerance);
      return value;
    }
    foreach (var pair in overlappingPairs)
    {
      if (!facesByReference.TryGetValue(pair.First, out var firstItem) ||
          !facesByReference.TryGetValue(pair.Second, out var secondItem))
        continue;

      var first=ForArea(firstItem);
      var second=ForArea(secondItem);
      var planarAreas = CreatePlanarOverlapAreas(
        first,
        second,
        coincidenceTolerance,
        areaTolerance);
      if (planarAreas is { Count: > 0 })
      {
        Log.Write(
          "vOverlaps",
          $"area pair={pair.First.ObjectId}:{pair.First.FaceIndex}/" +
          $"{pair.Second.ObjectId}:{pair.Second.FaceIndex} mode=planar " +
          $"breps={planarAreas.Count} regions={planarAreas.Sum(area => area.Faces.Count)} " +
          $"area={planarAreas.Sum(BrepArea):G6}");
        overlapAreas.AddRange(planarAreas);
        continue;
      }

      var containedArea = CreateContainedOverlapArea(
        first,
        second,
        coincidenceTolerance,
        areaTolerance);
      if (containedArea != null)
      {
        Log.Write(
          "vOverlaps",
          $"area pair={pair.First.ObjectId}:{pair.First.FaceIndex}/" +
          $"{pair.Second.ObjectId}:{pair.Second.FaceIndex} mode=contained " +
          $"regions={containedArea.Faces.Count} area={BrepArea(containedArea):G6}");
        overlapAreas.Add(containedArea);
      }
      else
      {
        Log.Write(
          "vOverlaps",
          $"area pair={pair.First.ObjectId}:{pair.First.FaceIndex}/" +
          $"{pair.Second.ObjectId}:{pair.Second.FaceIndex} mode=unresolved");
      }
    }

    return overlapAreas;
  }

  private static PreparedFace Prepare(
    FaceItem item,
    BoundingBox bounds,
    double coincidenceTolerance,
    double areaTolerance,
    SearchProfile? profile = null)
  {
    var isPlanar = item.Face.TryGetPlane(
      out var plane,
      coincidenceTolerance);

    return new PreparedFace(
      item.Reference,
      item.Face,
      isPlanar ? plane : null,
      SampleSearchBounds(bounds,coincidenceTolerance+areaTolerance),
      new Lazy<IReadOnlyCollection<FaceSample>>(Sample),
      new Lazy<double>(()=>FaceArea(item.Face)),
      new Lazy<PlanarEnvelope?>(()=>CreatePlanarEnvelope(item.Face)));

    IReadOnlyCollection<FaceSample> Sample()
    {
      long started=profile==null?0:Stopwatch.GetTimestamp();
      var samples=BuildSamples(item.Face,areaTolerance);
      if(profile!=null)
      {
        profile.SampleBuildTicks+=Stopwatch.GetTimestamp()-started;
        profile.SampleBatches++;
        profile.BuiltSamples+=samples.Count;
      }
      return samples;
    }
  }

  private static BoundingBox SampleSearchBounds(BoundingBox bounds,double padding)
  {
    if(!bounds.IsValid||!double.IsFinite(padding)||padding<0)return BoundingBox.Empty;
    // Allow for both the sample distance and the face trim tolerance, plus outward rounding.
    return new BoundingBox(
      new Point3d(Math.BitDecrement(bounds.Min.X-padding),Math.BitDecrement(bounds.Min.Y-padding),Math.BitDecrement(bounds.Min.Z-padding)),
      new Point3d(Math.BitIncrement(bounds.Max.X+padding),Math.BitIncrement(bounds.Max.Y+padding),Math.BitIncrement(bounds.Max.Z+padding)));
  }

  private static List<FaceSample> BuildSamples(BrepFace face, double tolerance)
  {
    var samples = new List<FaceSample>();
    var uDomain = face.Domain(0);
    var vDomain = face.Domain(1);

    for (var uIndex = 0; uIndex < ConfiguredDefaultInteriorGridDivisions; uIndex++)
    {
      var u = uDomain.ParameterAt((uIndex + 0.5) / ConfiguredDefaultInteriorGridDivisions);
      for (var vIndex = 0; vIndex < ConfiguredDefaultInteriorGridDivisions; vIndex++)
      {
        var v = vDomain.ParameterAt((vIndex + 0.5) / ConfiguredDefaultInteriorGridDivisions);
        if (face.IsPointOnFace(u, v, tolerance) != PointFaceRelation.Interior)
          continue;

        AddSample(samples, face, u, v);
      }
    }

    foreach (var loop in face.Loops)
    {
      using var loopCurve = loop.To3dCurve();
      if (loopCurve == null || !loopCurve.IsValid)
        continue;

      var parameters = loopCurve.DivideByCount(ConfiguredDefaultBoundarySamples, includeEnds: false);
      if (parameters == null)
        continue;

      foreach (var parameter in parameters)
      {
        var point = loopCurve.PointAt(parameter);
        if (!face.ClosestPoint(point, out var u, out var v))
          continue;
        AddSample(samples, face, u, v);
      }
    }

    return samples;
  }

  private static void AddSample(
    ICollection<FaceSample> samples,
    BrepFace face,
    double u,
    double v)
  {
    var normal = face.NormalAt(u, v);
    if (!normal.Unitize())
      return;
    samples.Add(new FaceSample(face.PointAt(u, v), normal));
  }

  private static bool FacesShareArea(
    PreparedFace first,
    PreparedFace second,
    double coincidenceTolerance,
    double areaTolerance,
    SearchProfile? profile)
  {
    // An interior hit already proves the same positive result as the planar Boolean.
    if (SamplesReach(first,second) || SamplesReach(second,first))
      return true;

    long started=profile==null?0:Stopwatch.GetTimestamp();
    bool overlap=PlanarFacesShareArea(first,second,coincidenceTolerance,areaTolerance,profile);
    if(profile!=null)profile.PlanarTicks+=Stopwatch.GetTimestamp()-started;
    return overlap;

    bool SamplesReach(PreparedFace source,PreparedFace target)
    {
      var samples=source.Samples.Value;
      long started=profile==null?0:Stopwatch.GetTimestamp();
      bool hit=SamplesReachInterior(samples,target.Face,target.SampleBounds,coincidenceTolerance,areaTolerance,profile);
      if(profile!=null)
      {
        profile.ProjectionTicks+=Stopwatch.GetTimestamp()-started;
        if(hit)profile.InteriorHits++;
      }
      return hit;
    }
  }

  private static bool PlanarFacesShareArea(
    PreparedFace first,
    PreparedFace second,
    double coincidenceTolerance,
    double areaTolerance,
    SearchProfile? profile)
  {
    var intersections = CreatePlanarOverlapAreas(
      first,
      second,
      coincidenceTolerance,
      areaTolerance,
      stopAtFirstOverlap: true, profile: profile);
    if (intersections == null)
      return false;
    try
    {
      return intersections.Count > 0;
    }
    finally
    {
      foreach (var intersection in intersections)
        intersection.Dispose();
    }
  }

  private static List<Brep>? CreatePlanarOverlapAreas(
    PreparedFace first,
    PreparedFace second,
    double coincidenceTolerance,
    double areaTolerance,
    bool stopAtFirstOverlap = false,
    SearchProfile? profile = null)
  {
    if (first.Plane is not {} firstPlane || second.Plane is not {} secondPlane ||
        !PlanesCoincide(firstPlane, secondPlane, coincidenceTolerance))
      return null;

    if (stopAtFirstOverlap && EnvelopesAreSeparated(first.Envelope.Value,second.Envelope.Value,coincidenceTolerance,areaTolerance))
    {
      if(profile!=null)profile.PlanarRejections++;
      return null;
    }

    using var firstFace = first.Face.DuplicateFace(duplicateMeshes: false);
    using var secondFace = second.Face.DuplicateFace(duplicateMeshes: false);
    if (firstFace == null || secondFace == null)
      return null;

    List<Brep>? bestAreas = null;
    var bestArea = -1.0;
    var minimumReferenceArea =
      Math.Min(first.Area.Value, second.Area.Value) * 1e-12;
    var comparisonTolerance = Math.Max(
      areaTolerance * areaTolerance * 1e-3,
      RhinoMath.ZeroTolerance);
    for (var level = 0; level < ConfiguredPlanarBooleanRefinementLevels; level++)
    {
      var booleanTolerance = Math.Max(
        areaTolerance * Math.Pow(ConfiguredPlanarBooleanToleranceScale, level),
        RhinoMath.ZeroTolerance);
      var candidateAreas = TryCreatePlanarOverlapAreas(
        firstFace,
        secondFace,
        firstPlane,
        booleanTolerance,
        minimumReferenceArea,
        profile);
      if (candidateAreas == null)
        continue;

      if (stopAtFirstOverlap && candidateAreas.Count > 0)
      {
        DisposeBreps(bestAreas);
        return candidateAreas;
      }
      var candidateArea = candidateAreas.Sum(BrepArea);
      var isBetter = bestAreas == null ||
                     candidateArea > bestArea + comparisonTolerance ||
                     Math.Abs(candidateArea - bestArea) <= comparisonTolerance &&
                     candidateAreas.Count > bestAreas.Count;
      if (isBetter)
      {
        DisposeBreps(bestAreas);
        bestAreas = candidateAreas;
        bestArea = candidateArea;
      }
      else
      {
        DisposeBreps(candidateAreas);
      }
    }

    return bestAreas;
  }

  private static List<Brep>? TryCreatePlanarOverlapAreas(
    Brep firstFace,
    Brep secondFace,
    Plane plane,
    double tolerance,
    double minimumReferenceArea,
    SearchProfile? profile)
  {
    Brep[]? intersections;
    long started=profile==null?0:Stopwatch.GetTimestamp();
    try
    {
      intersections = Brep.CreatePlanarIntersection(
        firstFace,
        secondFace,
        plane,
        tolerance);
    }
    catch
    {
      return null;
    }
    finally
    {
      if(profile!=null)
      {
        profile.BooleanAttempts++;
        profile.BooleanTicks+=Stopwatch.GetTimestamp()-started;
      }
    }
    if (intersections == null)
      return null;

    var minimumArea = Math.Max(
      tolerance * tolerance * ConfiguredMinimumPlanarAreaToleranceFactor,
      minimumReferenceArea);
    var validAreas = new List<Brep>();
    foreach (var intersection in intersections)
    {
      using var properties = AreaMassProperties.Compute(intersection);
      if (properties != null && Math.Abs(properties.Area) > minimumArea)
        validAreas.Add(intersection);
      else
        intersection.Dispose();
    }

    return validAreas;
  }

  private static void DisposeBreps(IEnumerable<Brep>? breps)
  {
    if (breps == null)
      return;

    foreach (var brep in breps)
      brep.Dispose();
  }

  private static Brep? CreateContainedOverlapArea(
    PreparedFace first,
    PreparedFace second,
    double coincidenceTolerance,
    double areaTolerance)
  {
    var firstContained = SamplesLieOnFace(
      first.Samples.Value,
      second.Face,
      coincidenceTolerance,
      areaTolerance);
    var secondContained = SamplesLieOnFace(
      second.Samples.Value,
      first.Face,
      coincidenceTolerance,
      areaTolerance);
    if (!firstContained && !secondContained)
      return null;

    var containedFace = firstContained && secondContained
      ? first.Area.Value <= second.Area.Value ? first : second
      : firstContained ? first : second;
    return containedFace.Face.DuplicateFace(duplicateMeshes: true);
  }

  private static bool SamplesLieOnFace(
    IReadOnlyCollection<FaceSample> samples,
    BrepFace target,
    double coincidenceTolerance,
    double areaTolerance)
  {
    if (samples.Count == 0)
      return false;

    var minimumNormalDot = Math.Cos(RhinoMath.ToRadians(ConfiguredDefaultNormalAngleDegrees));
    foreach (var sample in samples)
    {
      if (!target.ClosestPoint(sample.Point, out var u, out var v) ||
          target.PointAt(u, v).DistanceTo(sample.Point) > coincidenceTolerance ||
          target.IsPointOnFace(u, v, areaTolerance) == PointFaceRelation.Exterior)
        return false;

      var targetNormal = target.NormalAt(u, v);
      if (!targetNormal.Unitize() ||
          Math.Abs(targetNormal * sample.Normal) < minimumNormalDot)
        return false;
    }

    return true;
  }

  private static double FaceArea(BrepFace face)
  {
    using var properties = AreaMassProperties.Compute(face);
    return properties?.Area ?? 0.0;
  }

  private static double BrepArea(Brep brep)
  {
    using var properties = AreaMassProperties.Compute(brep);
    return properties?.Area ?? 0.0;
  }

  private static bool SamplesReachInterior(
    IReadOnlyCollection<FaceSample> samples,
    BrepFace target,
    BoundingBox sampleBounds,
    double coincidenceTolerance,
    double areaTolerance,
    SearchProfile? profile)
  {
    var minimumNormalDot = Math.Cos(RhinoMath.ToRadians(ConfiguredDefaultNormalAngleDegrees));
    bool hasBounds=sampleBounds.IsValid;
    foreach (var sample in samples)
    {
      var point=sample.Point;
      if(hasBounds&&
        (point.X<sampleBounds.Min.X||point.X>sampleBounds.Max.X||point.Y<sampleBounds.Min.Y||point.Y>sampleBounds.Max.Y||
         point.Z<sampleBounds.Min.Z||point.Z>sampleBounds.Max.Z)&&point.IsValid)
      {
        if(profile!=null)profile.SkippedSamples++;
        continue;
      }
      if(profile!=null)profile.ProjectionChecks++;
      if (!target.ClosestPoint(sample.Point, out var u, out var v))
        continue;

      var targetPoint = target.PointAt(u, v);
      if (targetPoint.DistanceTo(sample.Point) > coincidenceTolerance)
        continue;
      if (target.IsPointOnFace(u, v, areaTolerance) != PointFaceRelation.Interior)
        continue;

      var targetNormal = target.NormalAt(u, v);
      if (!targetNormal.Unitize())
        continue;
      if (Math.Abs(targetNormal * sample.Normal) >= minimumNormalDot)
        return true;
    }

    return false;
  }

  private static bool PlanesCoincide(
    Plane first,
    Plane second,
    double tolerance)
  {
    var minimumNormalDot = Math.Cos(RhinoMath.ToRadians(ConfiguredDefaultNormalAngleDegrees));
    return Math.Abs(first.Normal * second.Normal) >= minimumNormalDot &&
           Math.Abs(first.DistanceTo(second.Origin)) <= tolerance &&
           Math.Abs(second.DistanceTo(first.Origin)) <= tolerance;
  }

  private static PlanarEnvelope? CreatePlanarEnvelope(BrepFace face)
  {
    // Only use the convex hull of an exact planar outer boundary, not a sampled approximation of the trims.
    if(!face.TryGetPlane(out var plane,RhinoMath.ZeroTolerance)||face.OuterLoop is not {} outer||
      face.Loops.Count(loop=>loop.LoopType==BrepLoopType.Outer)!=1)return null;
    var normal=plane.Normal;
    var (x,y,z)=(Math.Abs(normal.X),Math.Abs(normal.Y),Math.Abs(normal.Z));
    int drop=x>=y&&x>=z?0:y>=z?1:2;
    var points=new List<Point2d>();
    double trimTolerance=0,scale=1;
    foreach(var trim in outer.Trims)
    {
      if(trim.Edge is not {} edge||!double.IsFinite(edge.Tolerance)||edge.Tolerance<0)return null;
      trimTolerance=Math.Max(trimTolerance,edge.Tolerance);
      using var curve=edge.ToNurbsCurve();
      if(curve==null||!curve.IsValid)return null;
      foreach(var control in curve.Points)
      {
        var p=control.Location;
        if(!p.IsValid||!double.IsFinite(control.Weight)||control.Weight<=0)return null;
        scale=Math.Max(scale,Math.Max(Math.Abs(p.X),Math.Max(Math.Abs(p.Y),Math.Abs(p.Z))));
        points.Add(drop==0?new Point2d(p.Y,p.Z):drop==1?new Point2d(p.X,p.Z):new Point2d(p.X,p.Y));
      }
    }

    var sorted=points.Distinct().OrderBy(p=>p.X).ThenBy(p=>p.Y).ToArray();
    if(sorted.Length<3)return null;
    var hull=new Point2d[sorted.Length*2];
    int count=0;
    bool Push(Point2d p,int floor)
    {
      while(count>=floor)
      {
        var a=hull[count-2];var b=hull[count-1];
        double turn=(b.X-a.X)*(p.Y-a.Y)-(b.Y-a.Y)*(p.X-a.X);
        if(!double.IsFinite(turn))return false;
        if(turn>0)break;
        count--;
      }
      hull[count++]=p;
      return true;
    }
    foreach(var p in sorted)if(!Push(p,2))return null;
    int upper=count+1;
    for(int i=sorted.Length-2;i>=0;i--)if(!Push(sorted[i],upper))return null;
    return count>3?new PlanarEnvelope(plane,drop,hull[..(count-1)],trimTolerance,scale):null;
  }

  private static bool EnvelopesAreSeparated(PlanarEnvelope? first,PlanarEnvelope? second,double coincidence,double area)
  {
    if(first==null||second==null||first.Drop!=second.Drop||
      Vector3d.CrossProduct(first.Plane.Normal,second.Plane.Normal).Length>RhinoMath.ZeroTolerance)return false;
    double padding=PlanarEnvelopeToleranceFactor*(coincidence+area+first.EdgeTolerance+second.EdgeTolerance)+
      RhinoMath.SqrtEpsilon*Math.Max(first.Scale,second.Scale);
    if(!double.IsFinite(padding)||padding<0)return false;
    return Separated(first.Hull,second.Hull,padding)||Separated(second.Hull,first.Hull,padding);

    static bool Separated(Point2d[] source,Point2d[] target,double padding)
    {
      for(int i=0;i<source.Length;i++)
      {
        var a=source[i];var b=source[(i+1)%source.Length];
        double x=a.Y-b.Y,y=b.X-a.X;
        double limit=-padding*Math.Sqrt(x*x+y*y);
        bool outside=true;
        foreach(var p in target)
          if(!((p.X-a.X)*x+(p.Y-a.Y)*y<limit)){outside=false;break;}
        if(outside)return true;
      }
      return false;
    }
  }

  private sealed record PreparedFace(
    FaceReference Reference,
    BrepFace Face,
    Plane? Plane,
    BoundingBox SampleBounds,
    Lazy<IReadOnlyCollection<FaceSample>> Samples,
    Lazy<double> Area,
    Lazy<PlanarEnvelope?> Envelope);

  private sealed record PlanarEnvelope(Plane Plane,int Drop,Point2d[] Hull,double EdgeTolerance,double Scale);

  private readonly record struct FaceSample(Point3d Point, Vector3d Normal);
}
