using Rhino.Geometry;

namespace vTools;

internal static class OrderedPointIndex
{
  // Point index defaults
  private const int MinimumIndexedPoints = 256; // Smaller sets use a direct scan to avoid building buckets.
  private const double CellScale = 2.0; // Cell size in point-merge tolerances, leaving room for adjacent lookup despite rounding.
  private const double MinimumIndexTolerance = 1e-150; // Smaller model-unit tolerances use direct checks to avoid underflow in the broad phase.
  private const double CellCoordinateLimit = 281474976710656d; // Max absolute cell coordinate (2^48), preserving fractional precision for lookup.

  internal static List<Point3d> Collect(ReadOnlySpan<Point3d> points,double tolerance,Span<int> assignments=default)
  {
    var representatives=new List<Point3d>();
    if(!assignments.IsEmpty&&assignments.Length!=points.Length)
      throw new ArgumentException("Provide one assignment slot per point.",nameof(assignments));
    double size=tolerance*CellScale;
    var cells=points.Length>=MinimumIndexedPoints&&tolerance>=MinimumIndexTolerance&&double.IsFinite(size)
      ?new (long X,long Y,long Z)[points.Length]:null;
    if(cells!=null)
      for(int i=0;i<points.Length;i++)
      {
        var point=points[i];
        double x=point.X/size,y=point.Y/size,z=point.Z/size;
        if(!point.IsValid||Math.Abs(x)>CellCoordinateLimit||Math.Abs(y)>CellCoordinateLimit||Math.Abs(z)>CellCoordinateLimit)
        {cells=null;break;}
        cells[i]=((long)Math.Floor(x),(long)Math.Floor(y),(long)Math.Floor(z));
      }

    Dictionary<(long X,long Y,long Z),List<int>>? buckets=cells==null?null:new();
    for(int i=0;i<points.Length;i++)
    {
      var point=points[i];
      int match=representatives.Count;
      if(cells!=null&&buckets!=null)
      {
        var cell=cells[i];
        // Only existing representatives qualify; the first match in input order stays authoritative.
        for(long x=cell.X-1;x<=cell.X+1;x++)
          for(long y=cell.Y-1;y<=cell.Y+1;y++)
            for(long z=cell.Z-1;z<=cell.Z+1;z++)
              if(buckets.TryGetValue((x,y,z),out var nearby))
                foreach(int candidate in nearby)
                {
                  if(candidate>=match)break;
                  if(point.DistanceTo(representatives[candidate])<=tolerance){match=candidate;break;}
                }
        if(match==representatives.Count)
        {
          if(!buckets.TryGetValue(cell,out var local))buckets[cell]=local=[];
          local.Add(match);
        }
      }
      else
        for(int candidate=0;candidate<representatives.Count;candidate++)
          if(point.DistanceTo(representatives[candidate])<=tolerance){match=candidate;break;}
      if(!assignments.IsEmpty)assignments[i]=match;
      if(match==representatives.Count)representatives.Add(point);
    }
    return representatives;
  }
}
