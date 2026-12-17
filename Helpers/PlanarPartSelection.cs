using System.Drawing;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input;
using Rhino.Input.Custom;

namespace vTools;

internal static class PlanarPartSelection
{
  // Shared selection and geometry defaults
  private const bool SelectGroups = true; // true picks group members together; false picks individual objects only.
  [global::vTools.CommandDefault("PlanarPartSelection", "vTools.PlanarPartSelection.BoundarySamples", "Samples used to identify source boundary attributes; three or greater.")] private const int BoundarySamples = 17; // Samples used to identify source boundary attributes; three or greater.

  private static readonly int ConfiguredBoundarySamples = global::vTools.CommandDefaults.Get("PlanarPartSelection", "vTools.PlanarPartSelection.BoundarySamples", BoundarySamples); // Resolved once from advanced defaults; restart Rhino after changes.
  [global::vTools.CommandDefault("PlanarPartSelection", "vTools.PlanarPartSelection.BoundaryToleranceFactor", "Model-tolerance multiplier for coincidence and object-to-part assignment.")] private const double BoundaryToleranceFactor = 2.0; // Model-tolerance multiplier for coincidence and object-to-part assignment.

  private static readonly double ConfiguredBoundaryToleranceFactor = global::vTools.CommandDefaults.Get("PlanarPartSelection", "vTools.PlanarPartSelection.BoundaryToleranceFactor", BoundaryToleranceFactor); // Resolved once from advanced defaults; restart Rhino after changes.
  private const bool DefaultRequirePlanarDetails = true; // true requires all part curves to share the outline plane for splitting; false lets nesting carry original off-plane details.
  private const string ReferenceLayerName = "Reference"; // Leaf layer excluded from loose nesting perimeter candidates when non-reference closed curves exist.
  private const string PlotLayerName = "Plot"; // Conventional leaf layer for plot boxes and other non-cutting details.

  internal sealed record Item(Guid Id, GeometryBase Geometry, ObjectAttributes Attributes, Color Color)
  {
    internal string LayerPath { get; init; } = "";
  }
  internal sealed class Part(Curve outline, Plane plane, ObjectAttributes attributes, List<Item> items) : IDisposable
  {
    internal Curve Outline { get; private set; } = outline;
    internal Plane Plane { get; } = plane;
    internal ObjectAttributes Attributes { get; } = attributes;
    internal List<Item> Items { get; } = items;
    internal void ReplaceOutline(Curve replacement)
    {
      if(ReferenceEquals(Outline,replacement)) return;
      Outline.Dispose(); Outline=replacement;
    }
    public void Dispose()
    {
      Outline.Dispose(); Attributes.Dispose();
      foreach(var item in Items) { item.Geometry.Dispose(); item.Attributes.Dispose(); }
    }
  }
  private sealed record Region(Curve Outline, Plane Plane, List<RhinoObject> Objects)
  {
    internal BoundingBox Bounds { get; }=Outline.GetBoundingBox(Plane);
  }

  internal static List<Guid> Pick(RhinoDoc doc, string prompt, Action<GetObject> configure,
    Action<GetObject,GetResult> handleOption, out Result result)
  {
    using var getter = new GetObject();
    getter.SetCommandPrompt(prompt);
    getter.GeometryFilter = ObjectType.Curve|ObjectType.Annotation|ObjectType.Point|ObjectType.TextDot;
    getter.GroupSelect = SelectGroups;
    getter.SubObjectSelect = false;
    getter.EnablePreSelect(true,true);
    getter.AlreadySelectedObjectSelect = true;
    getter.EnableClearObjectsOnEntry(false);
    getter.EnableUnselectObjectsOnExit(false);
    getter.DeselectAllBeforePostSelect = false;
    getter.AcceptNothing(true);
    while(true)
    {
      getter.ClearCommandOptions(); configure(getter);
      var input = getter.GetMultiple(0,0);
      result = getter.CommandResult();
      if(result != Result.Success) return [];
      if(input is GetResult.Option or GetResult.Number) { handleOption(getter,input); continue; }
      if(input is not (GetResult.Object or GetResult.Nothing)) { result=Result.Cancel; return []; }
      var selected = doc.Objects.GetSelectedObjects(false,false).Where(obj=>Supported(obj.Geometry)).Select(obj=>obj.Id).ToList();
      if(selected.Count==0 && input==GetResult.Object)
        selected.AddRange(getter.Objects().Where(reference=>reference.Object() is { } obj && Supported(obj.Geometry)).Select(reference=>reference.ObjectId).Distinct());
      return selected;
    }
  }

  internal static bool Supported(GeometryBase geometry) => geometry is Curve or AnnotationBase or Rhino.Geometry.Point or TextDot;

  internal static IReadOnlyList<RhinoObject> ConnectedPerimeter(RhinoDoc doc, RhinoObject seed, double tolerance)
    => TracePerimeter(seed, doc.Objects.GetObjectList(ObjectType.Curve).Where(obj =>
      obj.Visible && !obj.IsDeleted && !NestTableMetadata.IsDecoration(doc,obj)), tolerance);

  internal static IReadOnlyList<RhinoObject> TracePerimeter(RhinoObject seed, IEnumerable<RhinoObject> candidates, double tolerance)
  {
    if (seed.Geometry is not Curve curve) return [];
    if (curve.IsClosed) return [seed];
    var available = candidates.Where(obj => obj.Id != seed.Id && obj.Attributes.LayerIndex == seed.Attributes.LayerIndex &&
      obj.Geometry is Curve { IsClosed: false }).ToList();
    var chain = new List<RhinoObject> { seed };
    var start = curve.PointAtStart;
    var end = curve.PointAtEnd;
    while (available.Count > 0)
    {
      int next = -1;
      bool reverse = false;
      for (int i = 0; i < available.Count; i++)
      {
        var candidate = (Curve)available[i].Geometry;
        bool atStart = end.DistanceTo(candidate.PointAtStart) <= tolerance;
        bool atEnd = end.DistanceTo(candidate.PointAtEnd) <= tolerance;
        if (!atStart && !atEnd) continue;
        if (next >= 0 || atStart == atEnd) return []; // A branch cannot identify one perimeter.
        next = i;
        reverse = atEnd;
      }
      if (next < 0) break;
      var member = available[next];
      var edge = (Curve)member.Geometry;
      end = reverse ? edge.PointAtStart : edge.PointAtEnd;
      chain.Add(member);
      if (end.DistanceTo(start) <= tolerance) return chain;
      available.RemoveAt(next);
    }
    return [];
  }

  internal static List<Part> Capture(RhinoDoc doc, IReadOnlyList<Guid> ids, double tolerance,bool requirePlanarDetails=DefaultRequirePlanarDetails)
    => CaptureCore(doc, ids, tolerance, requirePlanarDetails, partitionGroups:true);

  internal static List<Part> CaptureGroup(RhinoDoc doc, IReadOnlyList<Guid> ids, double tolerance)
    => CaptureCore(doc, ids, tolerance, requirePlanarDetails:false, partitionGroups:false);

  private static List<Part> CaptureCore(RhinoDoc doc, IReadOnlyList<Guid> ids, double tolerance,bool requirePlanarDetails,bool partitionGroups)
  {
    var parts=new List<Part>();
    try
    {
      foreach(var part in CaptureSteps(doc,ids,tolerance,requirePlanarDetails,partitionGroups,incremental:false))
        if(part!=null)parts.Add(part);
      return parts;
    }
    catch(Exception ex)
    { foreach(var part in parts) part.Dispose(); Log.Write("PartSelection","capture rejected: {0}",ex.Message); return []; }
  }

  // Null marks a safe pause on the Rhino thread. Consumers own yielded parts and
  // must discard the entire result if the final assignment check fails.
  internal static IEnumerable<Part?> CaptureSteps(RhinoDoc doc,IReadOnlyList<Guid> ids,double tolerance,
    bool requirePlanarDetails,bool partitionGroups,bool incremental)
  {
    var selected=ids.Select(doc.Objects.FindId).OfType<RhinoObject>().ToList();
    var regions=new List<Region>();
    int assigned=0,partCount=0;
    try
    {
      // Preserve distinct group identities even when two part boundaries touch.
      var groupSizes=new Dictionary<int,int>();
      int GroupSize(int index)
      {
        if(!groupSizes.TryGetValue(index,out int size))groupSizes[index]=size=doc.Groups.GroupObjectCount(index);
        return size;
      }
      var buckets=selected.GroupBy(obj=>!partitionGroups?-1:(obj.Attributes.GetGroupList()??[])
        .Where(index=>doc.Groups[index] is {IsDeleted:false})
        .OrderBy(GroupSize).FirstOrDefault(-1));
      foreach(var bucket in buckets)
      {
        if(incremental)yield return null;
        var objects=bucket.ToList();
        var curves=objects.Select(obj=>obj.Geometry).OfType<Curve>().ToArray();
        if(curves.Length==0) continue;
        var loops=BoundaryLoops(doc,objects,tolerance,requirePlanarDetails,joinOpenPerimeters:!partitionGroups||bucket.Key>=0);
        var candidates=loops.Where(curve=>curve.IsClosed && curve.TryGetPlane(out _,tolerance)).ToList();
        var areas=new Dictionary<Curve,double?>();
        foreach(var candidate in candidates)
        {
          using var mass=AreaMassProperties.Compute(candidate);
          areas[candidate]=mass?.Area;
        }
        foreach(var candidate in candidates)
        {
          candidate.TryGetPlane(out var plane,tolerance);
          if(areas[candidate] is not {} area || area<=tolerance*tolerance) continue;
          bool nested=candidates.Any(other=>!ReferenceEquals(candidate,other) && ContainsCurve(other,candidate,plane,tolerance,!requirePlanarDetails,areas[other],area));
          if(!nested) regions.Add(new Region(candidate.DuplicateCurve(),AlignedPlane(plane,doc.Views.ActiveView?.ActiveViewport.ConstructionPlane()??plane),objects));
        }
        foreach(var loop in loops) loop.Dispose();
      }
      if(regions.Count==0)
      {
        // Small notch subgroups may not contain the whole boundary; try their parent selection together.
        var curves=selected.Select(obj=>obj.Geometry).OfType<Curve>().ToArray();
        var loops=BoundaryLoops(doc,selected,tolerance,requirePlanarDetails);
        foreach(var loop in loops)
          if(loop.IsClosed && loop.TryGetPlane(out var plane,tolerance))
            regions.Add(new Region(loop.DuplicateCurve(),AlignedPlane(plane,doc.Views.ActiveView?.ActiveViewport.ConstructionPlane()??plane),selected));
        foreach(var loop in loops) loop.Dispose();
      }
      var assignments=Enumerable.Range(0,regions.Count).Select(_=>new List<RhinoObject>()).ToArray();
      var membership=new Dictionary<RhinoObject,List<int>>();
      for(int index=0;index<regions.Count;index++)
        foreach(var obj in regions[index].Objects)
        {
          if(!membership.TryGetValue(obj,out var indices)) membership[obj]=indices=[];
          indices.Add(index);
        }
      bool Contains(int index,Point3d point)
      {
        var region=regions[index]; var delta=point-region.Plane.Origin;
        double x=delta*region.Plane.XAxis,y=delta*region.Plane.YAxis,padding=tolerance*ConfiguredBoundaryToleranceFactor;
        if(x<region.Bounds.Min.X-padding||x>region.Bounds.Max.X+padding||y<region.Bounds.Min.Y-padding||y>region.Bounds.Max.Y+padding) return false;
        return region.Outline.Contains(point,region.Plane,padding) is PointContainment.Inside or PointContainment.Coincident;
      }
      foreach(var obj in selected)
      {
        if(incremental)yield return null;
        var point=RepresentativePoint(obj.Geometry);
        var bucket=membership.GetValueOrDefault(obj)??[];
        var choices=bucket.Where(index=>Contains(index,point)).ToArray();
        if(choices.Length==0) choices=Enumerable.Range(0,regions.Count).Where(index=>!bucket.Contains(index)&&Contains(index,point)).ToArray();
        if(choices.Length==0) choices=bucket.ToArray();
        if(choices.Length==0) choices=Enumerable.Range(0,regions.Count).ToArray();
        if(choices.Length==0) continue;
        var best=choices.Length==1?choices[0]:choices.OrderBy(index=>Distance(regions[index].Outline,point)).First();
        assignments[best].Add(obj);
      }
      for(int index=0; index<regions.Count; index++)
      {
        if(incremental)yield return null;
        var region=regions[index]; var objects=assignments[index];
        if(objects.Count==0) continue;
        var boundary=objects.Where(obj=>obj.Geometry is Curve curve && Coincident(curve,region.Outline,tolerance))
          .OrderByDescending(obj=>((Curve)obj.Geometry).GetLength()).FirstOrDefault();
        if(boundary==null) continue;
        if(requirePlanarDetails&&objects.Select(obj=>obj.Geometry).OfType<Curve>().Any(curve=>!curve.IsInPlane(region.Plane,tolerance)))
          throw new InvalidOperationException("Selected part curves must share a plane.");
        if(!requirePlanarDetails)
          foreach(var detail in objects.Where(obj=>obj.Geometry is Curve curve&&!curve.IsInPlane(region.Plane,tolerance)))
            Log.Write("PartSelection","nest detail retained off plane id={0} layer={1}",detail.Id,doc.Layers[detail.Attributes.LayerIndex].FullPath);
        var items=objects.Select(obj=>new Item(obj.Id,obj.Geometry.Duplicate(),obj.Attributes.Duplicate(),obj.Attributes.DrawColor(doc))
          {LayerPath=doc.Layers[obj.Attributes.LayerIndex].FullPath}).ToList();
        assigned+=items.Count;
        partCount++;
        yield return new Part(region.Outline.DuplicateCurve(),region.Plane,boundary.Attributes.Duplicate(),items);
      }
      if(assigned!=selected.Count)
        throw new InvalidOperationException("Some selected geometry could not be assigned to a closed part boundary.");
      Log.Write("PartSelection","captured parts={0} objects={1}",partCount,selected.Count);
    }
    finally { foreach(var region in regions) region.Outline.Dispose(); }
  }

  private static List<Curve> BoundaryLoops(RhinoDoc doc,IReadOnlyList<RhinoObject> objects,double tolerance,bool requirePlanarDetails,bool joinOpenPerimeters=false)
  {
    var curves=objects.Select(obj=>obj.Geometry).OfType<Curve>().ToArray();
    if(requirePlanarDetails) return GroupBoundaryTopology.PlanarRegions(curves,tolerance,tolerance);
    var closed=objects.Where(obj=>obj.Geometry is Curve {IsClosed:true} curve&&curve.TryGetPlane(out _,tolerance)).ToArray();
    var cutting=closed.Where(obj=>!string.Equals(doc.Layers[obj.Attributes.LayerIndex].FullPath.Split("::").Last(),ReferenceLayerName,StringComparison.OrdinalIgnoreCase)).ToArray();
    if(cutting.Length>0) closed=cutting;
    var loops=closed.Select(obj=>((Curve)obj.Geometry).DuplicateCurve()).ToList();
    if(joinOpenPerimeters)
    {
      // Close the physical perimeter before testing containment of closed internal details.
      // Notch marks are carried with the part but must not branch the joined boundary.
      var edges=objects.Where(obj=>obj.Geometry is Curve {IsClosed:false}&&
        !MatchingNotches.HasMetadata(obj.Attributes)&&
        !string.Equals(obj.Attributes.Name,"Notch",StringComparison.OrdinalIgnoreCase)&&
        obj.Attributes.GetUserString(MatchingNotches.Prefix+"object_role")!="notch").ToArray();
      var cuts=edges.Where(obj=>Commands.NestWorkflow.IsCuttingPartLayer(doc,obj.Attributes)).ToArray();
      if(cuts.Length==0||!AddJoinedLoops(cuts))AddJoinedLoops(edges);

      bool AddJoinedLoops(RhinoObject[] source)
      {
        if(source.Length==0)return false;
        int before=loops.Count;
        foreach(var joined in Curve.JoinCurves(source.Select(obj=>(Curve)obj.Geometry),tolerance))
        {
          if(joined.IsClosed&&joined.TryGetPlane(out _,tolerance))loops.Add(joined);
          else joined.Dispose();
        }
        return loops.Count>before;
      }
    }
    return loops.Count>0?loops:GroupBoundaryTopology.PlanarRegions(curves,tolerance,tolerance);
  }

  internal static bool IsInteriorPartDetail(RhinoDoc doc,Part part,RhinoObject member)
  {
    double tolerance=doc.ModelAbsoluteTolerance;
    var plane=part.Plane;
    if(member.Geometry is Curve curve)
    {
      if(Commands.NestWorkflow.IsCuttingPartLayer(doc,member.Attributes)||
        !string.Equals(doc.Layers[member.Attributes.LayerIndex].FullPath.Split("::").Last(),PlotLayerName,StringComparison.OrdinalIgnoreCase))return false;
      return Enumerable.Range(0,ConfiguredBoundarySamples).All(index=>
        Contains(plane.ClosestPoint(curve.PointAtNormalizedLength((double)index/(ConfiguredBoundarySamples-1)))));
    }
    return Contains(plane.ClosestPoint(RepresentativePoint(member.Geometry)));

    bool Contains(Point3d point)=>part.Outline.Contains(point,plane,tolerance) is PointContainment.Inside or PointContainment.Coincident;
  }

  private static bool ContainsCurve(Curve outer,Curve inner,Plane plane,double tolerance,bool projectInner,double? outerArea,double innerArea)
  {
    if(outerArea==null || !(outerArea.Value>innerArea+tolerance*tolerance))return false;
    if(projectInner&&outer.TryGetPlane(out var outerPlane,tolerance)) plane=outerPlane;
    using var projection=projectInner?Curve.ProjectToPlane(inner,plane):null;
    var candidate=projection??inner;
    return Enumerable.Range(0,ConfiguredBoundarySamples).All(index=>outer.Contains(candidate.PointAtNormalizedLength((double)index/(ConfiguredBoundarySamples-1)),plane,tolerance)
        is PointContainment.Inside or PointContainment.Coincident);
  }

  internal static Plane AlignedPlane(Plane plane,Plane reference)
  {
    var normal=plane.Normal;
    if(normal*reference.Normal<0) normal=-normal;
    var x=reference.XAxis-(reference.XAxis*normal)*normal;
    if(!x.Unitize()) { x=reference.YAxis-(reference.YAxis*normal)*normal; x.Unitize(); }
    return new Plane(plane.Origin,x,Vector3d.CrossProduct(normal,x));
  }

  internal static bool Coincident(Curve curve,Curve boundary,double tolerance) =>
    Enumerable.Range(0,ConfiguredBoundarySamples).All(index=>
    { var point=curve.PointAtNormalizedLength((double)index/(ConfiguredBoundarySamples-1));
      return boundary.ClosestPoint(point,out var parameter) && point.DistanceTo(boundary.PointAt(parameter))<=tolerance*ConfiguredBoundaryToleranceFactor; });

  internal static Point3d RepresentativePoint(GeometryBase geometry) => geometry switch
  { Rhino.Geometry.Point point=>point.Location, TextDot dot=>dot.Point, Curve curve=>curve.PointAtNormalizedLength(0.5), _=>geometry.GetBoundingBox(true).Center };
  private static double Distance(Curve boundary,Point3d point) => boundary.ClosestPoint(point,out var parameter)?point.DistanceTo(boundary.PointAt(parameter)):double.PositiveInfinity;
}
