using Rhino.Geometry;

namespace vTools;

internal sealed class BoundingBoxPairIndex
{
  // Index defaults
  private const int LeafCapacity = 8; // Positive maximum number of entries tested directly by a leaf query.
  private const int MinimumIndexedBoxes = 512; // Below this number of boxes a direct scan avoids index setup, traversal and sorting.

  private sealed record Node(BoundingBox Bounds,int Start,int End,Node? Left,Node? Right);

  private readonly BoundingBox[] _bounds;
  private readonly int[] _indexed=[];
  private readonly int[] _invalid=[];
  private readonly Node? _root;
  private readonly double _tolerance;
  private readonly bool _allMeet;
  internal bool ScanDirectly=>_root==null&&!_allMeet;
  internal bool CanPrunePointQueries => _root != null;

  internal BoundingBoxPairIndex(BoundingBox[] bounds,double tolerance)
  {
    _bounds=bounds;
    _tolerance=tolerance;
    var commonMin=new Point3d(double.NegativeInfinity,double.NegativeInfinity,double.NegativeInfinity);
    var commonMax=new Point3d(double.PositiveInfinity,double.PositiveInfinity,double.PositiveInfinity);
    foreach(var box in bounds)
    {
      if(!box.IsValid)continue;
      commonMin=new(Math.Max(commonMin.X,box.Min.X),Math.Max(commonMin.Y,box.Min.Y),Math.Max(commonMin.Z,box.Min.Z));
      commonMax=new(Math.Min(commonMax.X,box.Max.X),Math.Min(commonMax.Y,box.Max.Y),Math.Min(commonMax.Z,box.Max.Z));
    }
    _allMeet=commonMin.X<=commonMax.X+tolerance&&commonMin.Y<=commonMax.Y+tolerance&&commonMin.Z<=commonMax.Z+tolerance;
    if(_allMeet||bounds.Length<MinimumIndexedBoxes)return;
    var valid=new List<int>(bounds.Length);
    var invalid=new List<int>();
    var centers=BoundingBox.Empty;
    for(int i=0;i<bounds.Length;i++)
      if(bounds[i].IsValid){valid.Add(i);centers.Union(bounds[i].Center);}
      else invalid.Add(i);
    _indexed=valid.ToArray();
    _invalid=invalid.ToArray();
    if(_indexed.Length==0)return;
    if(_indexed.Length>LeafCapacity)
    {
      var span=centers.Diagonal;
      int axis=span.X>=span.Y&&span.X>=span.Z?0:span.Y>=span.Z?1:2;
      var coordinates=new double[_indexed.Length];
      for(int i=0;i<_indexed.Length;i++)coordinates[i]=bounds[_indexed[i]].Center[axis];
      Array.Sort(coordinates,_indexed);
    }
    _root=Build(0,_indexed.Length);
  }

  private Node Build(int start,int end)
  {
    if(end-start<=LeafCapacity)
    {
      var extent=BoundingBox.Empty;
      for(int i=start;i<end;i++)extent.Union(_bounds[_indexed[i]]);
      return new(extent,start,end,null,null);
    }
    int middle=start+(end-start)/2;
    var left=Build(start,middle);
    var right=Build(middle,end);
    var bounds=left.Bounds;
    bounds.Union(right.Bounds);
    return new(bounds,start,end,left,right);
  }

  internal void FindLater(int first,List<int> results)
  {
    results.Clear();
    var box=_bounds[first];
    if(_allMeet||!box.IsValid)
    {
      for(int i=first+1;i<_bounds.Length;i++)results.Add(i);
      return;
    }
    if(_root==null)
    {
      for(int i=first+1;i<_bounds.Length;i++)
        if(!_bounds[i].IsValid||BoundsMeet(box,_bounds[i],_tolerance))results.Add(i);
      return;
    }
    Search(_root,box,first,results);
    foreach(int index in _invalid)
      if(index>first)results.Add(index);
    // Preserve input pair order for exact tests, tie resolution and progressive highlights.
    results.Sort();
  }

  private void Search(Node node,BoundingBox box,int first,List<int> results)
  {
    if(!BoundsMeet(box,node.Bounds,_tolerance))return;
    if(node.Left!=null)
    {
      Search(node.Left,box,first,results);
      Search(node.Right!,box,first,results);
      return;
    }
    for(int i=node.Start;i<node.End;i++)
    {
      int index=_indexed[i];
      if(index>first&&BoundsMeet(box,_bounds[index],_tolerance))results.Add(index);
    }
  }

  internal void FindContaining(Point3d point,List<int> results)
  {
    results.Clear();
    if(!point.IsValid)
    {
      for(int i=0;i<_bounds.Length;i++)results.Add(i);
      return;
    }
    if(_root==null)
    {
      for(int i=0;i<_bounds.Length;i++)
        if(!_bounds[i].IsValid||ContainsPoint(_bounds[i],point))results.Add(i);
      return;
    }
    SearchContaining(_root,point,results);
    results.AddRange(_invalid);
    results.Sort();
  }

  private void SearchContaining(Node node,Point3d point,List<int> results)
  {
    if(!ContainsPoint(node.Bounds,point))return;
    if(node.Left!=null)
    {
      SearchContaining(node.Left,point,results);
      SearchContaining(node.Right!,point,results);
      return;
    }
    for(int i=node.Start;i<node.End;i++)
    {
      int index=_indexed[i];
      if(ContainsPoint(_bounds[index],point))results.Add(index);
    }
  }

  private bool ContainsPoint(BoundingBox bounds,Point3d point)=>
    point.X>=bounds.Min.X-_tolerance&&point.X<=bounds.Max.X+_tolerance&&
    point.Y>=bounds.Min.Y-_tolerance&&point.Y<=bounds.Max.Y+_tolerance&&
    point.Z>=bounds.Min.Z-_tolerance&&point.Z<=bounds.Max.Z+_tolerance;

  internal static bool BoundsMeet(BoundingBox first,BoundingBox second,double tolerance)=>
    first.Min.X<=second.Max.X+tolerance&&first.Max.X+tolerance>=second.Min.X&&
    first.Min.Y<=second.Max.Y+tolerance&&first.Max.Y+tolerance>=second.Min.Y&&
    first.Min.Z<=second.Max.Z+tolerance&&first.Max.Z+tolerance>=second.Min.Z;
}
