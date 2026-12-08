using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using vTools.Commands;

namespace vTools;

// Rhino copies object user strings, not document records keyed by a part's ID.
// Resolve the new IDs before carrying over records or rebinding dependent geometry.
internal static class PartCopyLinks
{
  private readonly record struct CopyKey(ObjectType Type,int Layer,string? Name,string? Seam,string? Notch);
  private readonly record struct CopySource(Guid Id,uint TransformedCrc);
  private sealed record CopyBatch(uint Document,Transform Transform,Dictionary<CopyKey,List<CopySource>> Originals,
    bool Mirrored, IReadOnlyList<PartGroupData.Snapshot> PartData)
  {
    internal HashSet<Guid> Added { get; }=[];
  }

  private static readonly Dictionary<long,CopyBatch> Active=[];
  private static readonly List<CopyBatch> Ready=[];

  internal static void Start()
  {
    RhinoDoc.BeforeTransformObjects+=BeforeTransform;
    RhinoDoc.AddRhinoObject+=ObjectAdded;
    RhinoDoc.AfterTransformObjects+=AfterTransform;
    RhinoDoc.CloseDocument+=DocumentClosed;
    Command.EndCommand+=CommandEnded;
    RhinoApp.Idle+=OnIdle;
  }

  internal static void Stop()
  {
    RhinoApp.Idle-=OnIdle;
    Command.EndCommand-=CommandEnded;
    RhinoDoc.CloseDocument-=DocumentClosed;
    RhinoDoc.AfterTransformObjects-=AfterTransform;
    RhinoDoc.AddRhinoObject-=ObjectAdded;
    RhinoDoc.BeforeTransformObjects-=BeforeTransform;
    Active.Clear();Ready.Clear();
  }

  internal static bool IsCapturing(RhinoDoc doc)=>Active.Values.Any(batch=>batch.Document==doc.RuntimeSerialNumber);

  private static void BeforeTransform(object? sender,RhinoTransformObjectsEventArgs e)
  {
    if(!e.ObjectsWillBeCopied)return;
    var rigidType=e.Transform.RigidType;
    if(rigidType is not (TransformRigidType.Rigid or TransformRigidType.RigidReversing))return;
    try
    {
      var objects=e.Objects;
      if(objects.FirstOrDefault()?.Document is not {IsHeadless:false,UndoActive:false,RedoActive:false} doc)return;
      if(CaptureBatch(doc,objects,e.Transform,mirrored:rigidType==TransformRigidType.RigidReversing) is {} batch)
        Active[e.TransformEventId]=batch;
    }
    catch(Exception error){Log.Write(nameof(PartCopyLinks),"Could not track this copy: {0}",error);}
  }

  private static CopyBatch? CaptureBatch(RhinoDoc doc,RhinoObject[] objects,Transform transform,bool mirrored)
  {
    var partData=Array.Empty<PartGroupData.Snapshot>();
    IEnumerable<RhinoObject> sources;
    if(mirrored)
    {
      var ids=objects.Select(obj=>obj.Id).ToHashSet();
      partData=PartGroupData.Capture(doc,ids).Select(snapshot=>MirrorSourceMembers(doc,snapshot,ids))
        .OfType<PartGroupData.Snapshot>().ToArray();
      if(partData.Length==0)return null;
      var recordedMembers=partData.SelectMany(snapshot=>snapshot.Members).ToHashSet();
      sources=objects.Where(obj=>obj.Geometry is Curve&&recordedMembers.Contains(obj.Id));
    }
    else
    {
      if(!objects.Any(obj=>vSeam.HasCopyLink(obj.Attributes)||MatchingNotches.HasMetadata(obj.Attributes)))return null;
      sources=objects.Where(IsLocalPartItem);
    }
    var originals=new Dictionary<CopyKey,List<CopySource>>();
    foreach(var obj in sources)
    {
      using var moved=obj.Geometry.Duplicate();
      if(!moved.Transform(transform))continue;
      var key=Key(obj);
      if(!originals.TryGetValue(key,out var ids))originals[key]=ids=[];
      ids.Add(new(obj.Id,moved.DataCRC(0)));
    }
    return originals.Count==0?null:new(doc.RuntimeSerialNumber,transform,originals,mirrored,partData);
  }

  private static PartGroupData.Snapshot? MirrorSourceMembers(RhinoDoc doc,PartGroupData.Snapshot snapshot,HashSet<Guid> inputs)
  {
    if(snapshot.Members.IsSubsetOf(inputs))return snapshot;
    // Reinforcement points can be on hidden layers. Every other member must have been submitted.
    if(snapshot.Members.Any(id=>!inputs.Contains(id)&&doc.Objects.FindId(id)?.Geometry is not Point))return null;
    return snapshot with { Members=snapshot.Members.Where(inputs.Contains).ToHashSet() };
  }

  internal static void TransferMirroredPartData(RhinoDoc doc,IEnumerable<Guid> sourceIds,IEnumerable<Guid> outputIds,Transform transform)
  {
    try
    {
      // vMirror has the confirmed output IDs before it reselects them, even if native event delivery is deferred.
      if(CaptureBatch(doc,sourceIds.Select(doc.Objects.FindId).OfType<RhinoObject>().ToArray(),transform,mirrored:true) is not {} batch)return;
      batch.Added.UnionWith(outputIds);
      Rebind(doc,batch);
    }
    catch(Exception error)
    {
      Log.Write(nameof(PartCopyLinks),"Could not transfer mirrored part data: {0}",error);
      RhinoApp.WriteLine("vMirror: the mirror succeeded, but the part data could not be copied.");
    }
  }

  private static bool IsLocalPartItem(RhinoObject obj)=>obj.Geometry is Curve or TextEntity or TextDot &&
    obj.Attributes.GetUserString("vNest.instance")==null;

  private static CopyKey Key(RhinoObject obj)=>new(obj.ObjectType,obj.Attributes.LayerIndex,obj.Attributes.Name,
    vSeam.CopyIdentity(obj.Attributes),MatchingNotches.CopyMemberIdentity(obj.Attributes));

  private static void ObjectAdded(object? sender,RhinoObjectEventArgs e)
  {
    if(Active.Count==0 || e.TheObject is not {} obj || obj.Document is not {} doc)return;
    foreach(var batch in Active.Values.Where(batch=>batch.Document==doc.RuntimeSerialNumber&&(batch.Mirrored||IsLocalPartItem(obj))))
      batch.Added.Add(obj.Id);
  }

  private static void AfterTransform(object? sender,RhinoAfterTransformObjectsEventArgs e)
  {
    if(Active.Remove(e.TransformEventId,out var batch) && batch.Added.Count>0)Ready.Add(batch);
  }

  private static void CommandEnded(object? sender,CommandEventArgs e)
  {
    if(e.Document is {IsHeadless:false,UndoRecordingIsActive:true} doc && RhinoApp.InCommand<=1)Finish(doc);
  }

  private static void OnIdle(object? sender,EventArgs e)
  {
    if((Active.Count==0&&Ready.Count==0)||RhinoApp.InCommand!=0)return;
    Active.Clear();
    foreach(var number in Ready.Select(batch=>batch.Document).Distinct().ToArray())
      if(RhinoDoc.FromRuntimeSerialNumber(number) is {} doc)Finish(doc);
      else Ready.RemoveAll(batch=>batch.Document==number);
  }

  private static void DocumentClosed(object? sender,DocumentEventArgs e)
  {
    uint number=e.Document.RuntimeSerialNumber;
    Ready.RemoveAll(batch=>batch.Document==number);
    foreach(var id in Active.Where(pair=>pair.Value.Document==number).Select(pair=>pair.Key).ToArray())Active.Remove(id);
  }

  private static void Finish(RhinoDoc doc)
  {
    var batches=Ready.Where(batch=>batch.Document==doc.RuntimeSerialNumber).ToArray();
    Ready.RemoveAll(batch=>batch.Document==doc.RuntimeSerialNumber);
    if(doc.UndoActive||doc.RedoActive)return;
    foreach(var batch in batches)
      try { Rebind(doc,batch); }
      catch(Exception error){Log.Write(nameof(PartCopyLinks),"Could not rebind copied geometry: {0}",error);}
  }

  private static void Rebind(RhinoDoc doc,CopyBatch batch)
  {
    var copies=batch.Added.Select(doc.Objects.FindId).OfType<RhinoObject>().Where(obj=>!obj.IsDeleted)
      .ToLookup(Key);
    var map=new Dictionary<Guid,Guid>();
    var seamCandidates=new HashSet<Guid>();
    foreach(var (key,originals) in batch.Originals)
    {
      var candidates=copies[key].ToArray();
      if(key.Seam!=null)seamCandidates.UnionWith(candidates.Select(copy=>copy.Id));
      MatchMembers(doc,batch.Transform,key,originals,candidates,map,batch.Mirrored);
    }
    if(batch.Mirrored)PartGroupData.CopyMirroredRecords(doc,batch.PartData,map,batch.Added);
    else ApplyLinks(doc,map,seamCandidates,batch.Transform,rebindNotches:true);
  }

  internal static Dictionary<Guid,Guid>? MatchCompleteSeamCopy(RhinoDoc doc,Transform transform,
    IReadOnlyList<RhinoObject> originals,IReadOnlyList<RhinoObject> copies)
  {
    if(originals.Count!=copies.Count)return null;
    var map=new Dictionary<Guid,Guid>();
    var byKey=copies.ToLookup(Key);
    foreach(var group in originals.GroupBy(Key))
    {
      var members=new List<CopySource>();
      foreach(var obj in group)
      {
        using var moved=obj.Geometry.Duplicate();
        if(!moved.Transform(transform))return null;
        members.Add(new(obj.Id,moved.DataCRC(0)));
      }
      MatchMembers(doc,transform,group.Key,members,byKey[group.Key].ToArray(),map);
    }
    return map.Count==originals.Count && map.Values.Distinct().Count()==copies.Count?map:null;
  }

  private static void MatchMembers(RhinoDoc doc,Transform transform,CopyKey key,IReadOnlyList<CopySource> originals,
    RhinoObject[] copies,Dictionary<Guid,Guid> map,bool mirrored=false)
  {
    if(copies.Length==0)return;
    var matches=new List<(Guid Original,Guid Copy)>();
    var exact=copies.ToLookup(copy=>copy.Geometry.DataCRC(0));
    foreach(var origin in originals)
    {
      if(key.Notch!=null)
      {
        // Notch and label metadata carries the original member ID even when Rhino adjusts its text geometry.
        matches.AddRange(copies.Where(copy=>copy.Id!=origin.Id).Select(copy=>(origin.Id,copy.Id)));
        continue;
      }
      var sameFingerprint=exact[origin.TransformedCrc].ToArray();
      foreach(var copy in sameFingerprint.Where(copy=>copy.Id!=origin.Id))
        matches.Add((origin.Id,copy.Id));
      if((!mirrored&&key.Seam==null) || sameFingerprint.Length==copies.Length ||
        doc.Objects.FindId(origin.Id)?.Geometry is not Curve source)continue;
      using var expected=source.DuplicateCurve();
      if(!expected.Transform(transform))continue;
      foreach(var copy in copies.Except(sameFingerprint).Where(copy=>copy.Id!=origin.Id))
        if(copy.Geometry is Curve curve && SameCopyCurve(expected,curve,doc.ModelAbsoluteTolerance,mirrored))
          matches.Add((origin.Id,copy.Id));
    }
    var byTarget=matches.ToLookup(match=>match.Copy);
    foreach(var matchesForSource in matches.GroupBy(match=>match.Original))
      if(matchesForSource.Take(2).ToArray() is [var match] && byTarget[match.Copy].Count()==1)
        map.Add(match.Original,match.Copy);
  }

  private static bool SameCopyCurve(Curve expected,Curve actual,double tolerance,bool mirrored)
  {
    if(SameCurvePath(expected,actual,tolerance))return true;
    if(!mirrored||expected.PointAtStart.DistanceTo(actual.PointAtEnd)>tolerance||
      expected.PointAtEnd.DistanceTo(actual.PointAtStart)>tolerance)return false;
    using var reversed=actual.DuplicateCurve();
    return reversed.Reverse()&&SameCurvePath(expected,reversed,tolerance);
  }

  internal static bool SameCurvePath(Curve expected,Curve actual,double tolerance)
  {
    if(GeometryBase.GeometryEquals(expected,actual))return true;
    if(expected.IsClosed!=actual.IsClosed || expected.PointAtStart.DistanceTo(actual.PointAtStart)>tolerance ||
      expected.PointAtEnd.DistanceTo(actual.PointAtEnd)>tolerance)return false;
    var first=expected.GetBoundingBox(true); var second=actual.GetBoundingBox(true);
    if(first.Min.DistanceTo(second.Min)>tolerance || first.Max.DistanceTo(second.Max)>tolerance ||
      Math.Abs(expected.GetLength()-actual.GetLength())>tolerance)return false;
    if(expected.IsLinear(tolerance) && actual.IsLinear(tolerance))return true;
    bool Fits(Curve a,Curve b)=>Curve.GetDistancesBetweenCurves(a,b,tolerance,out double max,out _,out _,out _,out _,out _) &&
      max<=tolerance;
    return Fits(expected,actual) && Fits(actual,expected);
  }

  internal static bool ApplyLinks(RhinoDoc doc,IReadOnlyDictionary<Guid,Guid> map,IReadOnlySet<Guid> seamCandidates,
    Transform transform,bool rebindNotches)
  {
    var edits=new Dictionary<Guid,ObjectAttributes>();
    ObjectAttributes Edit(RhinoObject obj)
    {
      if(!edits.TryGetValue(obj.Id,out var attributes))edits[obj.Id]=attributes=obj.Attributes.Duplicate();
      return attributes;
    }
    var previous=new Dictionary<Guid,ObjectAttributes>();
    uint undo=0;
    try
    {
      int seams=vSeam.RebindCopiedAllowances(doc,map,seamCandidates,transform,Edit);
      if(!rebindNotches && seams!=seamCandidates.Count)return false;
      if(rebindNotches)
      {
        var notchLinks=new MatchingNotches.IndependentCopyLinks();
        foreach(var (source,target) in map)
          if(doc.Objects.FindId(target) is {IsDeleted:false} obj && MatchingNotches.HasMetadata(obj.Attributes))
            notchLinks.Remap(Edit(obj),source,target,map,transform);
      }
      if(edits.Count==0)return false;
      if(!doc.UndoRecordingIsActive && doc.UndoRecordingEnabled)undo=doc.BeginUndoRecord("Link copied part geometry");
      foreach(var (id,attributes) in edits)
      {
        if(doc.Objects.FindId(id) is not {IsDeleted:false} obj)throw new InvalidOperationException("Copied object is missing.");
        previous[id]=obj.Attributes.Duplicate();
        if(!doc.Objects.ModifyAttributes(id,attributes,true))throw new InvalidOperationException("Could not update copied object attributes.");
      }
      if(seamCandidates.Count>0)Log.Write(nameof(PartCopyLinks),$"Copied seam members={seamCandidates.Count} paired={map.Values.Count(seamCandidates.Contains)} relinked={seams}");
      return true;
    }
    catch
    {
      foreach(var (id,attributes) in previous)
        if(!doc.Objects.ModifyAttributes(id,attributes,true))Log.Write(nameof(PartCopyLinks),"Could not restore copied attributes for {0}.",id);
      throw;
    }
    finally
    {
      if(undo!=0)doc.EndUndoRecord(undo);
      foreach(var attributes in edits.Values.Concat(previous.Values))attributes.Dispose();
    }
  }
}
