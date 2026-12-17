using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Geometry.Intersect;
using Rhino.Input;
using Rhino.Input.Custom;

namespace vTools.Commands;

/// <summary>Adds seam allowances or converts exact finished edges to cutting edges when Seam is zero.</summary>
public sealed class vSeam : vToolsCommand
{
  // Defaults and customizable geometry settings
  [CommandDefault("vSeam", "vTools.Commands.vSeam.DefaultAllowance", "Seam allowance in model units; zero converts the chosen finished edges to cutting edges.", OptionKeys = "allowance|edgeSeam|partSeam", ApplyOnNextUse = true)]
  private const double DefaultAllowance = 0.5; // Nonnegative seam distance in model units; zero converts source edges.
  private const int DefaultOpenSide = 1; // +1 previews the right side of an open chain; -1 is the left side.
  private const bool DefaultOpenCap = true; // true caps an original open end; false leaves a new split end uncapped.
  [CommandDefault("vSeam", "vTools.Commands.vSeam.DefaultType", "Part offsets the complete boundary; Edge offsets the picked section between kinks.", OptionKeys = "type", ApplyOnNextUse = true)]
  private const SeamType DefaultType = SeamType.Part; // Part or Edge.
  [CommandDefault("vSeam", "vTools.Commands.vSeam.DefaultLayer", "Output layer path or *Current*.", OptionKeys = "layer", ApplyOnNextUse = true)]
  private const string DefaultLayer = "CUT1"; // Existing or new output layer path.
  [CommandDefault("vSeam", "vTools.Commands.vSeam.DefaultChamfer", "true clips acute convex corners at the allowance distance from the finished vertex; false keeps miters.", OptionKeys = "chamfer", ApplyOnNextUse = true)]
  private const bool DefaultChamfer = true; // true chamfers pointy corners; false keeps extended/trimmed miters.
  [CommandDefault("vSeam", "vTools.Commands.vSeam.KinkAngleDegrees", "In Edge mode, connected sections with turns below this angle are picked together, even across separate source curves. In degrees from 0 through 180; zero keeps source junctions separate.", ApplyOnNextUse = true)]
  private const double KinkAngleDegrees = 1.0; // Selectable kink threshold in degrees, zero through 180.
  [CommandDefault("vSeam", "vTools.Commands.vSeam.ChamferInteriorDegrees", "Maximum convex interior angle to chamfer, in degrees from 0 through 180; zero disables angle-based chamfering.", OptionKeys = "chamferAngle", ApplyOnNextUse = true)]
  private const double ChamferInteriorDegrees = 70; // Maximum chamfered interior angle in degrees, inclusive; zero through 180.
  [CommandDefault("vSeam", "vTools.Commands.vSeam.ExtensionFactor", "Maximum corner-extension reach as a multiple of allowance; positive.", ApplyOnNextUse = true)]
  private const double ExtensionFactor = 64; // Positive allowance multiplier for natural curve extensions.
  [CommandDefault("vSeam", "vTools.Commands.vSeam.MatchAngleDegrees", "Maximum tangent/normal angle error when recognizing existing allowance, in degrees; positive.", ApplyOnNextUse = true)]
  private const double MatchAngleDegrees = 5; // Positive legacy allowance recognition angle.
  [CommandDefault("vSeam", "vTools.Commands.vSeam.MatchRelativeDistance", "Maximum relative variation when recognizing an existing allowance; positive and less than one.", ApplyOnNextUse = true)]
  private const double MatchRelativeDistance = 0.015; // Fraction of allowance accepted as distance variation.
  [CommandDefault("vSeam", "vTools.Commands.vSeam.MatchSamples", "Interior samples for recognition and boundary membership; three or greater.", ApplyOnNextUse = true)] private const int MatchSamples = 9; // Interior samples for recognition and boundary membership; three or greater.

  private static int ConfiguredMatchSamples => GeometryDefaults.Value.Samples;
  private const double MinimumMatchCoverage = 0.1; // Minimum source-edge arc-length fraction covered by an adopted allowance; zero through one.
  private const double ParameterFraction = 1e-12; // Domain-relative parameter merging/endpoint tolerance; positive.
  private const double SelfIntersectionConfirmationFactor = 1e-5; // Fraction of document tolerance used to confirm boundary crossings, not to join or offset curves.
  [CommandDefault("vSeam", "vTools.Commands.vSeam.LegacySearchFactor", "Allowance multiplier for nearby ungrouped existing-CUT1 searches; positive.", ApplyOnNextUse = true)] private const double LegacySearchFactor = 8; // Allowance multiplier for nearby ungrouped existing-CUT1 searches; positive.

  private static double ConfiguredLegacySearchFactor => GeometryDefaults.Value.LegacySearch;
  [CommandDefault("vSeam", "vTools.Commands.vSeam.BoundaryToleranceFactor", "Document-tolerance multiplier for source membership; positive.", ApplyOnNextUse = true)] private const double BoundaryToleranceFactor = 2; // Document-tolerance multiplier for source membership; positive.

  private static double ConfiguredBoundaryToleranceFactor => GeometryDefaults.Value.BoundaryTolerance;
  [CommandDefault("vSeam", "vTools.Commands.vSeam.BoundaryJoinToleranceFactor", "Boundary joining tolerance as a positive multiple of document absolute tolerance; 2.1 matches Rhino's default curve joining.", ApplyOnNextUse = true)]
  private const double BoundaryJoinToleranceFactor = 2.1; // Positive document-tolerance multiplier for temporary boundary joining only; source geometry and offset accuracy are unchanged.
  [CommandHighlightDefault("vSeam","vTools.Commands.vSeam.GapHighlightStyle","Boundary error markers","#FFFF0000","#FF000000","#FFFF0000",0,ApplyOnNextUse=true)]
  private static PreviewDisplay.ObjectHighlightStyle BoundaryErrorHighlightStyle => CommandDefaults.Highlight(Section,"vTools.Commands.vSeam.GapHighlightStyle",new(System.Drawing.Color.Red, System.Drawing.Color.Black, System.Drawing.Color.Red, 1)); // Red markers with black outlines for unmatched ends and verified crossings; no surface fill.
  private const CurveExtensionStyle CornerExtensionStyle = CurveExtensionStyle.Line; // Tangent-line extensions join offset ends without curling or changing existing curved sections.
  [CommandDefault("vSeam", "vTools.Commands.vSeam.BoxDragThresholdPixels", "Screen-pixel movement separating a click from a selection-box drag; positive.", ApplyOnNextUse = true)] private const int BoxDragThresholdPixels = 4; // Screen-pixel movement separating a click from a selection-box drag; positive.

  private static int ConfiguredBoxDragThresholdPixels => ReadDefault(nameof(BoxDragThresholdPixels),BoxDragThresholdPixels);
  [CommandDefault("vSeam", "vTools.Commands.vSeam.BoxPreviewIntervalMilliseconds", "Minimum time between box-selection previews in milliseconds; nonnegative.", ApplyOnNextUse = true)] private const int BoxPreviewIntervalMilliseconds = 80; // Minimum time between box-selection previews in milliseconds; nonnegative.

  private static int ConfiguredBoxPreviewIntervalMilliseconds => ReadDefault(nameof(BoxPreviewIntervalMilliseconds),BoxPreviewIntervalMilliseconds);
  [CommandDefault("vSeam", "vTools.Commands.vSeam.BoxLineThicknessPixels", "Selection-box stroke width in screen pixels; positive.", ApplyOnNextUse = true)] private const int BoxLineThicknessPixels = 1; // Selection-box stroke width in screen pixels; positive.

  private static int ConfiguredBoxLineThicknessPixels => ReadDefault(nameof(BoxLineThicknessPixels),BoxLineThicknessPixels);
  [CommandDefault("vSeam", "vTools.Commands.vSeam.PreviewStrokeEmphasis", "Extra pixels above Rhino's normal curve width for the allowance preview; nonnegative.", ApplyOnNextUse = true)] private const int PreviewStrokeEmphasis = 0; // Extra pixels above Rhino's normal curve width for the allowance preview; nonnegative.

  private static int ConfiguredPreviewStrokeEmphasis => ReadDefault(nameof(PreviewStrokeEmphasis),PreviewStrokeEmphasis);
  private const bool PickerObjectSnaps = false; // false prevents native snap highlighting of labels/whole curves; true permits object snaps during picking.
  [CommandDefault("vSeam", "vTools.Commands.vSeam.BoxColor", "RGB color of the temporary selection rectangle.", "#FF1E90FF", ApplyOnNextUse = true)]
  private static System.Drawing.Color BoxColor => CommandDefaults.GetColor(Section, "vTools.Commands.vSeam.BoxColor", System.Drawing.Color.DodgerBlue);
  private const string FinishedLayerName = "PLOT"; // Preferred leaf layer for finished boundaries, without excluding other source layers.
  private const string AllowanceObjectName = "SeamAllowance"; // Default name for generated cut curves, also used to identify unlinked duplicate outputs.
  [CommandDefault("vSeam", "vTools.Commands.vSeam.NewCutLayerColor", "RGB color assigned to newly created seam output layers; existing layer colors are retained.", "#FFCC3333", ApplyOnNextUse = true)]
  private static System.Drawing.Color NewCutLayerColor => CommandDefaults.GetColor(Section,"vTools.Commands.vSeam.NewCutLayerColor",System.Drawing.Color.FromArgb(204,51,51));
  private static readonly CommandDefaults.Reloadable<SeamOptions> ProfileDefaults=new(()=>new SeamOptions(
    ReadDefault(nameof(DefaultAllowance),DefaultAllowance),ReadDefault(nameof(DefaultType),DefaultType),
    ReadDefault(nameof(DefaultLayer),DefaultLayer),ReadDefault(nameof(DefaultChamfer),DefaultChamfer))
    {ChamferAngle=ReadDefault(nameof(ChamferInteriorDegrees),ChamferInteriorDegrees)});
  private sealed record GeometryOptions(int Samples,double LegacySearch,double BoundaryTolerance,
    double KinkCosine,double CornerReach,double MatchCosine,double MatchVariation,double JoinTolerance);
  private static readonly CommandDefaults.Reloadable<GeometryOptions> GeometryDefaults=new(()=>new(
    Math.Max(3,ReadDefault(nameof(MatchSamples),MatchSamples)),ReadDefault(nameof(LegacySearchFactor),LegacySearchFactor),
    ReadDefault(nameof(BoundaryToleranceFactor),BoundaryToleranceFactor),
    Math.Cos(RhinoMath.ToRadians(Math.Clamp(ReadDefault(nameof(KinkAngleDegrees),KinkAngleDegrees),0,180))),
    ReadDefault(nameof(ExtensionFactor),ExtensionFactor),Math.Cos(RhinoMath.ToRadians(ReadDefault(nameof(MatchAngleDegrees),MatchAngleDegrees))),
    ReadDefault(nameof(MatchRelativeDistance),MatchRelativeDistance),ReadDefault(nameof(BoundaryJoinToleranceFactor),BoundaryJoinToleranceFactor)));
  private static SeamOptions Defaults => ProfileDefaults.Value;
  private static double KinkCosine => GeometryDefaults.Value.KinkCosine;
  private static double CornerReach => GeometryDefaults.Value.CornerReach;
  private static double MatchCosine => GeometryDefaults.Value.MatchCosine;
  private static double MatchVariation => GeometryDefaults.Value.MatchVariation;
  private static double JoinToleranceFactor => GeometryDefaults.Value.JoinTolerance;

  private static T ReadDefault<T>(string name,T fallback)=>CommandDefaults.Get(Section,"vTools.Commands.vSeam."+name,fallback);

  private const string Section = "vSeam";
  private const string OwnerKey = "vSeam.owner";
  private const string StampKey = "vSeam.sourceStamp";
  private const string RoleKey = "vSeam.role";
  private const string EdgeKey = "vSeam.edge";
  private const string DistanceKey = "vSeam.allowance";
  private const string VersionKey = "vSeam.version";
  private const string SchemaVersion = "1";
  private const string FinishedCutKey = "vSeam.finishedCut";
  private const string FacingInsetKey = "vSeam.facingInset"; // Identifies a bimini facing's inset, even if it was given a positive width.
  private const string FinishedLayerKey = "vSeam.finishedLayer";
  private const string SourceOwnerKey = "vSeam.sourceOwner";
  private const string SourceRootKey = "vSeam.sourceRoot";
  private const string SourceCurveKey = "vSeam.sourceCurve";
  private const string ProfileKey = "vSeam.allowanceProfile";
  private const string ProfileRootKey = "vSeam.profileRoot";
  private const string JoinedSectionsKey = "vSeam.joinedSections";
  private const string ImportedStyleKey = "vSeam.patternSmithStyle";
  private const string GeometryStampKey = "vSeam.geometryStamp";
  private const string SplitEnvelopeKey = "vSeam.splitEnvelope"; // Marks a full cutting perimeter owned by one split panel.
  private const string DetachedKey = "vSeam.detached";
  private const string DetachedProfileKey = "vSeam.detachedProfile";
  private const string DetachedObjectKey = "vSeam.detachedObject";
  [global::vTools.CommandChoicesAttribute("vSeam", "type", false, "Part", "Edge")] private static readonly string[] Types = global::vTools.CommandChoices.Values(typeof(global::vTools.Commands.vSeam), nameof(Types)); // Visible names in SeamType order.
  private static SeamOptions _settings = Defaults;
  private static double _partAllowance = Defaults.Allowance;
  private static double _edgeAllowance = Defaults.Allowance;

  public override string EnglishName => "vSeam";
  private enum SeamType { Part, Edge }
  private sealed record SeamOptions(double Allowance, SeamType Type, string Layer, bool Chamfer)
  {
    public double ChamferAngle { get; init; } = ChamferInteriorDegrees; // Maximum included interior angle in degrees; zero through 180.
  }
  private sealed record SourceObject(Guid Id, uint Serial, uint GeometryCrc, string AttributesCrc);
  private sealed record ExistingObject(Guid Id, uint Serial, uint GeometryCrc, string AttributesCrc);
  private sealed record Piece(Curve Curve, string Role, int Edge, double Allowance);
  private sealed record DartMouth(int Before, int First, int Second, int After)
  {
    internal bool IsFlank(int index) => index == First || index == Second;
    internal bool ContainsCorner(int index) => index == Before || index == First || index == Second;
  }
  private sealed class AllowanceLocationFailure(InvalidOperationException cause, int edge, bool corner)
    : InvalidOperationException(cause.Message, cause)
  {
    internal int Edge { get; } = edge;
    internal bool Corner { get; } = corner;
  }
  private sealed record AllowanceProfile(double[] Lengths, double[] Distances)
  {
    public string[]? EdgeSources { get; init; }
    public Dictionary<Guid, int>? SourceDirections { get; init; }
    public int? Side { get; init; }
    public bool? Chamfer { get; init; }
    public double? ChamferAngle { get; init; }
    public bool? Open { get; init; }
    public double[]? OpenPlaneNormal { get; init; }
    public bool? CapStart { get; init; }
    public bool? CapEnd { get; init; }
  }
  internal sealed record ImportedAllowance(Guid Id,Guid[] Sources);
  internal sealed record ImportedStyle(double SignedWidth,string Start,string End);
  private const string ImportedJoinedRole = "imported"; // An exact imported offset with built-in joins or caps, not a single vSeam edge.
  private sealed class BoundaryIssueException(string message, Point3d[] locations) : InvalidOperationException(message)
  {
    internal Point3d[] Locations { get; } = locations;
  }

  private sealed record RecoveredBoundary(HashSet<Guid> ClosingIds, Dictionary<Guid,Curve> Trimmed, HashSet<Guid> Offsets);

  private sealed class Part(Curve outline, Plane plane, List<Curve> edges, SourceObject[] sources, int[] groups,
    string owner, string stamp, Point3d pickPoint, double junctionTolerance, double kinkCosine) : IDisposable
  {
    internal Curve Outline { get; } = outline;
    internal Plane Plane { get; } = plane;
    internal List<Curve> Edges { get; } = edges;
    internal int[] SelectionSections { get; } = GroupEdgeSections(edges.Count,outline.IsClosed,(i,j)=>
      IsSmoothSelectionJoin(edges[i],edges[j],junctionTolerance,kinkCosine));
    internal SourceObject[] Sources { get; } = sources;
    internal int[] Groups { get; } = groups;
    internal string Owner { get; } = owner;
    internal string Stamp { get; } = stamp;
    internal Point3d PickPoint { get; set; } = pickPoint;
    internal int OffsetSide { get; set; } = DefaultOpenSide;
    internal bool CapStart { get; set; } = DefaultOpenCap;
    internal bool CapEnd { get; set; } = DefaultOpenCap;
    internal HashSet<int>? SelectedEdges { get; set; }
    internal RecoveredBoundary? Recovered { get; set; }
    internal int PickedEdge => Edges.Select((curve, index) => (index, distance: Distance(curve, PickPoint))).OrderBy(item => item.distance).First().index;
    internal bool Includes(int index) => SelectedEdges?.Contains(index) ?? index == PickedEdge;
    public void Dispose()
    {
      if (Recovered != null) foreach (var curve in Recovered.Trimmed.Values) curve.Dispose();
      Outline.Dispose();
      foreach (var edge in Edges) edge.Dispose();
    }
  }

  private sealed record BoxTarget(Part Part, int[] Edges);
  private sealed class PartSelection(List<Part> parts) : IDisposable
  {
    internal List<Part> Parts { get; } = parts;
    internal Dictionary<Part, PreparedSeam> Previews { get; } = [];
    public void Dispose()
    {
      foreach (var preview in Previews.Values) preview.Dispose();
      foreach (var part in Parts) part.Dispose();
    }
  }

  private sealed class Existing(int count) : IDisposable
  {
    internal Curve?[] Curves { get; } = new Curve?[count];
    internal double[] Distances { get; } = new double[count];
    internal List<ExistingObject> Objects { get; } = [];
    internal HashSet<Guid> ZeroSources { get; } = [];
    internal int OpenSide { get; set; }
    public void Dispose() { foreach (var curve in Curves) curve?.Dispose(); }
  }

  private sealed class Plan : IDisposable
  {
    internal List<Piece> Pieces { get; } = [];
    internal int AffectedEdges { get; set; }
    internal double[]? Allowances { get; set; }
    internal int OffsetSide { get; set; }=DefaultOpenSide;
    public void Dispose() { foreach (var piece in Pieces) piece.Curve.Dispose(); Pieces.Clear(); }
  }

  private sealed record HistoryRequest(bool Redo);

  private sealed class PreparedSeam(Existing existing, Plan plan, int[] edges, SeamOptions settings) : IDisposable
  {
    internal Existing Existing { get; } = existing;
    internal Plan Plan { get; } = plan;
    internal int[] Edges { get; } = edges;
    internal SeamOptions Settings { get; } = settings;
    internal Dictionary<Guid, GeometryBase> Geometry { get; } = plan.Pieces.ToDictionary(_ => Guid.NewGuid(), piece => (GeometryBase)piece.Curve);
    internal List<ExistingObject> Suppressed { get; } = [.. existing.Objects];
    public void Dispose() { Plan.Dispose(); Existing.Dispose(); }
  }

  private static bool IsSmoothSelectionJoin(Curve first,Curve second,double tolerance,double kinkCosine)
  {
    if(first.PointAtEnd.DistanceTo(second.PointAtStart)>tolerance)return false;
    var incoming=first.TangentAtEnd;
    var outgoing=second.TangentAtStart;
    return incoming.Unitize()&&outgoing.Unitize()&&incoming*outgoing>kinkCosine;
  }

  private static int[] GroupEdgeSections(int count,bool closed,Func<int,int,bool> smooth)
  {
    var sections=new int[count];
    for(int i=1;i<count;i++)sections[i]=sections[i-1]+(smooth(i-1,i)?0:1);
    if(closed&&count>1&&sections[^1]!=0&&smooth(count-1,0))
    {
      int last=sections[^1];
      for(int i=count-1;i>0&&sections[i]==last;i--)sections[i]=0;
    }
    return sections;
  }

  private static int[] PreviewEdges(Part part, int[]? edges)
  {
    if(_settings.Type==SeamType.Part)return Enumerable.Range(0,part.Edges.Count).ToArray();
    var sections=(edges is {Length:>0}?edges:[part.PickedEdge]).Select(i=>part.SelectionSections[i]).ToHashSet();
    return Enumerable.Range(0,part.Edges.Count).Where(i=>sections.Contains(part.SelectionSections[i])).ToArray();
  }

  private static PreparedSeam PrepareSeam(RhinoDoc doc, Part part, int[]? selectedEdges = null)
  {
    var edges = PreviewEdges(part, selectedEdges);
    var before = part.SelectedEdges;
    var existing = new Existing(part.Edges.Count);
    try
    {
      part.SelectedEdges = edges.ToHashSet();
      ReadExisting(doc, part, existing);
      if (existing.ZeroSources.Count > 0 && _settings.Allowance > 0)
      {
        // The closing edge already is the finished line; only the sew edges need offsets.
        var zero = existing.ZeroSources.Select(id => part.Recovered?.Trimmed.GetValueOrDefault(id)
          ?? (Curve)doc.Objects.FindId(id)!.Geometry).ToArray();
        part.SelectedEdges.RemoveWhere(i => zero.Any(curve => OnBoundary(part.Edges[i], curve, doc.ModelAbsoluteTolerance)));
        if (part.SelectedEdges.Count == 0 || part.SelectedEdges.Count == edges.Length)
          throw new InvalidOperationException("Cannot uniquely match the zero-allowance edge to the finished outline.");
        var plan = BuildPlan(part, existing, _settings with { Type = SeamType.Edge }, doc.ModelAbsoluteTolerance);
        var prepared = new PreparedSeam(existing, plan, edges, _settings);
        if (part.Recovered is {} recovery)
        {
          foreach (var (id,curve) in recovery.Trimmed)
          {
            var source = part.Sources.Single(item => item.Id == id);
            prepared.Geometry[source.Id] = curve;
            prepared.Suppressed.Add(new ExistingObject(source.Id,source.Serial,source.GeometryCrc,source.AttributesCrc));
          }
        }
        return prepared;
      }
      return new PreparedSeam(existing, BuildPlan(part, existing, _settings, doc.ModelAbsoluteTolerance), edges, _settings);
    }
    catch { existing.Dispose(); throw; }
    finally { part.SelectedEdges = before; }
  }

  private sealed class AllowancePreviewDisplay : Rhino.Display.DisplayConduit, IDisposable
  {
    private sealed record Frame(HashSet<uint> Replaced, IReadOnlyDictionary<Guid, GeometryBase> Geometry);
    private static readonly Frame EmptyFrame = new([], new Dictionary<Guid, GeometryBase>());
    private readonly uint _documentSerial;
    private readonly PreviewDisplay.ObjectHighlighter _highlight;
    private readonly Dictionary<Guid, Frame> _drawingFrames = [];
    private Frame _next = EmptyFrame;
    private Frame _highlighted = EmptyFrame;

    internal AllowancePreviewDisplay(RhinoDoc doc, PreviewDisplay.ObjectHighlightStyle style)
    {
      _documentSerial = doc.RuntimeSerialNumber;
      _highlight = new PreviewDisplay.ObjectHighlighter(doc, style)
      { RedrawOnChange = false, DrawOnTop = true, AutomaticForegroundDrawing = false, AutomaticShadedDrawing = false };
      GeometryFilter = ObjectType.Curve;
      Enabled = true;
    }

    internal void SetFrame(IEnumerable<ExistingObject> originals, IReadOnlyDictionary<Guid, GeometryBase> geometry)
    {
      // Runtime serials identify the exact old curves, even if Rhino reuses an object ID.
      System.Threading.Volatile.Write(ref _next, new Frame(originals.Select(obj => obj.Serial).ToHashSet(), geometry));
    }

    internal void Clear() => System.Threading.Volatile.Write(ref _next, EmptyFrame);

    protected override void PreDrawObjects(Rhino.Display.DrawEventArgs e)
    {
      if (e.RhinoDoc.RuntimeSerialNumber != _documentSerial) return;
      // Latch both halves before Rhino draws the document. A hover change can only affect the next frame.
      _drawingFrames[e.Viewport.Id] = System.Threading.Volatile.Read(ref _next);
    }

    protected override void PreDrawObject(Rhino.Display.DrawObjectEventArgs e)
    {
      if (e.RhinoDoc.RuntimeSerialNumber == _documentSerial && _drawingFrames.TryGetValue(e.Viewport.Id, out var frame) &&
          frame.Replaced.Contains(e.RhinoObject.RuntimeSerialNumber))
        e.DrawObject = false;
    }

    protected override void DrawForeground(Rhino.Display.DrawEventArgs e)
    {
      // Never show an updated preview on a feedback-only frame with a cached document background.
      if (e.RhinoDoc.RuntimeSerialNumber != _documentSerial || !_drawingFrames.Remove(e.Viewport.Id, out var frame)) return;
      if (!ReferenceEquals(_highlighted, frame))
      {
        _highlight.SetObjects(frame.Geometry.Keys, frame.Geometry);
        _highlighted = frame;
      }
      if (frame.Geometry.Count != 0) _highlight.DrawForegroundHighlights(e);
    }

    public void Dispose()
    {
      Enabled = false;
      Clear();
      _drawingFrames.Clear();
      _highlight.Dispose();
      _highlighted = EmptyFrame;
    }
  }

  private sealed class SeamPreview : IDisposable
  {
    private readonly record struct Key(Part Part, string Edges, SeamOptions Settings,int OffsetSide);
    private readonly RhinoDoc _doc;
    private readonly Dictionary<Key, PreparedSeam> _cache = [];
    private readonly Dictionary<Key, string> _errors = [];
    private readonly AllowancePreviewDisplay _display;
    private PreparedSeam[] _shown = [];
    internal ExistingObject[] Replaced { get; private set; } = [];
    internal string? LastError { get; private set; }
    internal SeamPreview(RhinoDoc doc)
    {
      _doc = doc;
      int layer = LayerSelector.IsCurrentLayerValue(_settings.Layer, DuplicateCommandSupport.CurrentLayerOption)
        ? doc.Layers.CurrentLayerIndex : doc.Layers.FindByFullPath(_settings.Layer, -1);
      var color = layer >= 0 ? doc.Layers[layer].Color : NewCutLayerColor;
      var style = new PreviewDisplay.ObjectHighlightStyle(color, color, color, 0)
      { StrokeEmphasis = ConfiguredPreviewStrokeEmphasis, OutlineEmphasis = ConfiguredPreviewStrokeEmphasis };
      _display = new AllowancePreviewDisplay(doc, style);
    }
    private static Key CacheKey(Part part, int[]? edges) => new(part, string.Join(",", PreviewEdges(part, edges)), _settings,part.OffsetSide);
    internal PreparedSeam? Get(Part part, int[]? edges = null)
    {
      var key = CacheKey(part, edges);
      if (_cache.TryGetValue(key, out var cached)) return cached;
      if (_errors.TryGetValue(key, out var error)) { LastError = error; return null; }
      try { var prepared = PrepareSeam(_doc, part, edges); _cache.Add(key, prepared); return prepared; }
      catch (Exception ex)
      {
        _errors[key] = LastError = ex.Message;
        Log.Write(Section, $"Preview rejected owner={part.Owner} edges={key.Edges}: {ex.Message}");
        return null;
      }
    }
    internal bool Show(IReadOnlyList<BoxTarget> targets)
    {
      LastError = null;
      var next = targets.Select(target => Get(target.Part, target.Edges)).OfType<PreparedSeam>().ToArray();
      if (_shown.SequenceEqual(next)) return false;
      _shown = next;
      Replaced = next.SelectMany(entry => entry.Suppressed).DistinctBy(obj => obj.Serial).ToArray();
      var geometry = next.SelectMany(entry => entry.Geometry).ToDictionary(pair => pair.Key, pair => pair.Value);
      _display.SetFrame(Replaced, geometry);
      return true;
    }
    internal void Clear()
    {
      _shown = [];
      Replaced = [];
      _display.Clear();
      LastError = null;
    }
    internal PreparedSeam? Take(Part part, int[]? edges = null)
    {
      var prepared = Get(part, edges);
      if (prepared != null) _cache.Remove(CacheKey(part, edges));
      return prepared;
    }
    public void Dispose()
    {
      Clear();
      _display.Dispose();
      foreach (var prepared in _cache.Values) prepared.Dispose();
      _cache.Clear(); _errors.Clear(); _shown = [];
      _doc.Views.Redraw();
    }
  }

  private sealed class ObjectState(RhinoObject obj) : IDisposable
  {
    internal GeometryBase Geometry { get; } = obj.Geometry.Duplicate();
    internal ObjectAttributes Attributes { get; } = obj.Attributes.Duplicate();
    private readonly uint _geometryCrc = obj.Geometry.DataCRC(0);
    private readonly string _attributesStamp = AttributeStamp(obj.Attributes);
    internal bool Matches(RhinoObject? obj) => obj is { IsDeleted: false } &&
      obj.Geometry.DataCRC(0) == _geometryCrc && AttributeStamp(obj.Attributes) == _attributesStamp;
    public void Dispose() { Geometry.Dispose(); Attributes.Dispose(); }
  }

  private sealed class HistoryObject(RhinoObject obj) : IDisposable
  {
    internal Guid Id { get; } = obj.Id;
    internal uint DeletedSerial { get; set; } = obj.RuntimeSerialNumber;
    internal ObjectState? Before { get; set; } = new(obj);
    internal ObjectState? After { get; set; }
    public void Dispose() { Before?.Dispose(); After?.Dispose(); }
  }

  private sealed class HistoryRecord : IDisposable
  {
    internal List<HistoryObject> Objects { get; } = [];
    internal int CreatedGroup { get; private set; } = -1;
    internal HistoryRecord(RhinoDoc doc, IEnumerable<Guid> ids)
    {
      try { foreach (var id in ids.Distinct()) Track(doc,id); }
      catch { Dispose(); throw; }
    }
    internal void Track(RhinoDoc doc,Guid id)
    {
      if(Objects.Any(item=>item.Id==id))return;
      Objects.Add(new HistoryObject(doc.Objects.FindId(id)
        ?? throw new InvalidOperationException("A seam object disappeared before it could be recorded.")));
    }
    internal void Complete(RhinoDoc doc, IEnumerable<Guid> added, int group)
    {
      CreatedGroup = group;
      foreach (var id in added)
      {
        var item = new HistoryObject(doc.Objects.FindId(id)
          ?? throw new InvalidOperationException("A new seam object disappeared before it could be recorded."));
        item.Before!.Dispose(); item.Before = null; Objects.Add(item);
      }
      foreach (var item in Objects)
        if (doc.Objects.FindId(item.Id) is {} obj) item.After = new ObjectState(obj);
    }
    internal bool Apply(RhinoDoc doc, bool redo)
    {
      if (!redo && CreatedGroup >= 0 && (doc.Groups.GroupMembers(CreatedGroup) ?? [])
        .Any(obj => !obj.IsDeleted && Objects.All(item => item.Id != obj.Id)))
      { RhinoApp.WriteLine("vSeam: the seam group has new members; history was not applied."); return false; }
      foreach (var item in Objects)
      {
        var expected = redo ? item.Before : item.After;
        var obj = doc.Objects.FindId(item.Id);
        if (expected == null ? obj != null : !expected.Matches(obj) || obj is not { IsLocked: false, IsReference: false, IsDeletable: true })
        { RhinoApp.WriteLine("vSeam: seam objects changed or are locked; history was not applied."); return false; }
      }
      try { Restore(doc, redo); return true; }
      catch (Exception ex)
      {
        Log.Write(Section, $"Local {(redo ? "redo" : "undo")} failed: {ex}");
        try { Restore(doc, !redo); }
        catch (Exception rollback) { Log.Write(Section, $"History rollback failed: {rollback}"); }
        RhinoApp.WriteLine("vSeam: could not restore the complete seam; see the diagnostic log.");
        return false;
      }
    }
    private void Restore(RhinoDoc doc, bool redo)
    {
      if (redo && CreatedGroup >= 0 && doc.Groups[CreatedGroup] is { IsDeleted: true } && !doc.Groups.Undelete(CreatedGroup))
        throw new InvalidOperationException("Cannot restore the seam group.");
      foreach (var item in Objects)
      {
        var state = redo ? item.After : item.Before;
        if (state == null) continue;
        var obj = doc.Objects.FindId(item.Id);
        if (obj == null)
        {
          if (!doc.Objects.Undelete(item.DeletedSerial)) throw new InvalidOperationException("Cannot restore a deleted seam object.");
          obj = doc.Objects.FindId(item.Id) ?? throw new InvalidOperationException("Restored seam object has a different identity.");
        }
        if (obj.Geometry.DataCRC(0) != state.Geometry.DataCRC(0))
        {
          using var geometry = state.Geometry.Duplicate();
          if (!doc.Objects.Replace(item.Id, geometry, false)) throw new InvalidOperationException("Cannot restore seam or notch geometry.");
        }
        // Native writes may normalize the supplied attributes. Never give them the stored history snapshot.
        using var attributes = state.Attributes.Duplicate();
        if (!doc.Objects.ModifyAttributes(item.Id, attributes, true))
          throw new InvalidOperationException("Cannot restore seam layers, groups or metadata.");
      }
      foreach (var item in Objects.Where(item => (redo ? item.After : item.Before) == null))
        if (doc.Objects.FindId(item.Id) is {} obj)
        {
          item.DeletedSerial = obj.RuntimeSerialNumber;
          if (!doc.Objects.Delete(item.Id, true)) throw new InvalidOperationException("Cannot remove a seam object.");
        }
      if (!redo && CreatedGroup >= 0 && doc.Groups[CreatedGroup] is { IsDeleted: false } && !doc.Groups.Delete(CreatedGroup))
        throw new InvalidOperationException("Cannot remove the seam group.");
    }
    public void Dispose() { foreach (var item in Objects) item.Dispose(); Objects.Clear(); }
  }

  private sealed class SessionHistory : IDisposable
  {
    private readonly Stack<HistoryRecord> _undo = new();
    private readonly Stack<HistoryRecord> _redo = new();
    internal void Push(HistoryRecord record)
    { foreach (var previous in _redo) previous.Dispose(); _redo.Clear(); _undo.Push(record); }
    internal bool Move(RhinoDoc doc, bool redo)
    {
      var source = redo ? _redo : _undo;
      var target = redo ? _undo : _redo;
      if (!source.TryPeek(out var record)) { RhinoApp.WriteLine(redo ? "vSeam: nothing to redo." : "vSeam: nothing to undo."); return false; }
      if (!record.Apply(doc, redo)) return false;
      source.Pop(); target.Push(record); doc.Views.Redraw();
      RhinoApp.WriteLine(redo ? "vSeam: seam redone." : "vSeam: seam undone.");
      return true;
    }
    public void Dispose() { foreach (var record in _undo.Concat(_redo)) record.Dispose(); _undo.Clear(); _redo.Clear(); }
  }

  protected override Result RunCommand(RhinoDoc doc, RunMode mode)
  {
    _settings = ToolsOptionStore.Read(Section, LoadOptions);
    bool preselect = true;
    int applied = 0;
    using var history = new SessionHistory();
    var preselected = doc.Objects.GetSelectedObjects(false, false).ToArray();
    if (RestoreTranslatedCopyLinks(doc,preselected))
      preselected=preselected.Select(obj=>doc.Objects.FindId(obj.Id)).OfType<RhinoObject>().ToArray();
    if (preselected.Length > 0 && preselected.All(IsSeamEditCandidate) &&
        CopiedCornerGroup(doc,preselected[0]) == null && FindSeamBatches(doc,preselected,true).Length>0)
      return RunSeamEditor(doc, mode, preselected);
    while (true)
    {
      using var selection = PickPart(doc, mode, preselect, out var result, out var historyRequest, out bool edit);
      preselect = false;
      if (edit) return RunSeamEditor(doc, mode, []);
      if (historyRequest != null) { history.Move(doc, historyRequest.Redo); continue; }
      if (selection == null) return applied > 0 ? Result.Success : result;
      var applyTimer = System.Diagnostics.Stopwatch.StartNew();
      foreach (var part in selection.Parts)
      {
        try
        {
          using var prepared=NeedsOpenSide(part)?PickOpenSide(doc,part):
            selection.Previews.Remove(part,out var previewed)?previewed:PrepareSeam(doc,part,part.SelectedEdges?.ToArray());
          if(prepared==null)continue;
          if (prepared.Settings != _settings) throw new InvalidOperationException("Seam options changed during preview. Pick the part again.");
          part.SelectedEdges = _settings.Type == SeamType.Edge ? prepared.Edges.ToHashSet() : null;
          var plan = prepared.Plan;
          if (Commit(doc, part, prepared.Existing, plan, history))
          {
            applied++;
            int affected = _settings.Type == SeamType.Edge
              ? prepared.Edges.Select(index=>part.SelectionSections[index]).Distinct().Count() : plan.AffectedEdges;
            RhinoApp.WriteLine(_settings.Allowance == 0
              ? $"vSeam: converted {CountText.Format(affected, "finished edge")} to {CountText.Form(affected, "a cutting edge", "cutting edges")}."
              : $"vSeam: Seam={_settings.Allowance:G6} applied to {CountText.Format(affected, "edge")}; finished geometry retained.");
          }
        }
        catch (Exception ex)
        {
          Log.Write(Section, $"Seam rejected owner={part.Owner} sources={string.Join(",", part.Sources.Select(source => source.Id))} type={_settings.Type} edge={part.PickedEdge} allowance={_settings.Allowance:G17}: {ex}");
          RhinoApp.WriteLine($"vSeam: {ex.Message}");
        }
      }
      long applyMs = applyTimer.ElapsedMilliseconds;
      doc.Views.Redraw();
      Log.Write(Section, $"Pick complete parts={selection.Parts.Count} apply={applyMs}ms redraw={applyTimer.ElapsedMilliseconds-applyMs}ms");
    }
  }

  private static SeamOptions LoadOptions(System.Text.Json.Nodes.JsonObject? section)
    => ReadOptions(section,out _partAllowance,out _edgeAllowance);

  private static SeamOptions ReadOptions(System.Text.Json.Nodes.JsonObject? section,out double partAllowance,out double edgeAllowance)
  {
    var type = ToolsOptionStore.TryGetString(section, "type", out var name) && Enum.TryParse<SeamType>(name, true, out var parsed) && Enum.IsDefined(parsed) ? parsed : Defaults.Type;
    double legacy = ReadDistance("allowance", Defaults.Allowance);
    partAllowance = ReadDistance("partSeam", type == SeamType.Part ? legacy : Defaults.Allowance);
    edgeAllowance = ReadDistance("edgeSeam", type == SeamType.Edge ? legacy : Defaults.Allowance);
    return new SeamOptions(type == SeamType.Part ? partAllowance : edgeAllowance, type,
      ToolsOptionStore.TryGetString(section, "layer", out var layer) ? layer : Defaults.Layer,
      ToolsOptionStore.TryGetBool(section, "chamfer", out var chamfer) ? chamfer : Defaults.Chamfer)
      { ChamferAngle = ToolsOptionStore.TryGetDouble(section, "chamferAngle", out var angle) && double.IsFinite(angle) && angle >= 0 && angle <= 180 ? angle : Defaults.ChamferAngle };
    double ReadDistance(string key, double fallback) => ToolsOptionStore.TryGetDouble(section, key, out var value) && double.IsFinite(value) && value >= 0 ? value : fallback;
  }

  private static SeamOptions ReadPanelDefaults() => ToolsOptionStore.Read(Section,section=>ReadOptions(section,out _,out _));

  private static void SetSeamDistance(double distance, SeamType type)
  {
    if (_settings.Type == SeamType.Part) _partAllowance = distance;
    else _edgeAllowance = distance;
    _settings = _settings with { Type = type, Allowance = type == SeamType.Part ? _partAllowance : _edgeAllowance };
  }

  private sealed class Controls
  {
    internal readonly OptionDouble Allowance = new(_settings.Allowance, 0, double.MaxValue);
    internal readonly OptionToggle Chamfer = new(_settings.Chamfer, "No", "Yes");
    internal readonly OptionDouble ChamferAngle = new(_settings.ChamferAngle, 0, 180);
    internal readonly int TypeIndex;
    internal readonly int[] DirectTypeIndices;
    internal readonly int[] ShortTypeIndices;
    internal readonly int LayerIndex;
    internal Controls(GetBaseClass getter)
    {
      var distance = Allowance; getter.AddOptionDouble("Seam", ref distance);
      TypeIndex = getter.AddOptionList("Type", Types, (int)_settings.Type);
      DirectTypeIndices = Types.Select(type => getter.AddOption(type, string.Empty, true)).ToArray();
      ShortTypeIndices = Types.Select(type => getter.AddOption(type[..1], string.Empty, true)).ToArray();
      LayerIndex = getter.AddOption("Layer", _settings.Layer);
      var chamfer = Chamfer; getter.AddOptionToggle("Chamfer", ref chamfer);
      var angle = ChamferAngle; getter.AddOptionDouble("ChamferAngle", ref angle);
    }
  }

  private static void ReadControls(RhinoDoc doc, RunMode mode, GetBaseClass getter, GetResult result, Controls controls)
  {
    double distance = result == GetResult.Number ? getter.Number() : controls.Allowance.CurrentValue;
    if (!double.IsFinite(distance) || distance < 0) { RhinoApp.WriteLine("vSeam: Seam must be zero or greater."); return; }
    double angle = controls.ChamferAngle.CurrentValue;
    if (!double.IsFinite(angle) || angle < 0 || angle > 180) { RhinoApp.WriteLine("vSeam: ChamferAngle must be from 0 through 180 degrees."); return; }
    var type = _settings.Type;
    if (getter.Option()?.Index == controls.TypeIndex) type = (SeamType)getter.Option()!.CurrentListOptionIndex;
    int directType = Array.IndexOf(controls.DirectTypeIndices, getter.Option()?.Index ?? -1);
    if (directType < 0) directType = Array.IndexOf(controls.ShortTypeIndices, getter.Option()?.Index ?? -1);
    if (directType >= 0) type = (SeamType)directType;
    SetSeamDistance(distance, type);
    _settings = _settings with { Chamfer = controls.Chamfer.CurrentValue, ChamferAngle = angle };
    if (getter.Option()?.Index == controls.LayerIndex && LayerSelector.TrySelect(doc, _settings.Layer,
      DuplicateCommandSupport.CurrentLayerOption, "Seam output layer", mode, allowNewLayer: true, out var selected))
      _settings = _settings with { Layer = selected };
    if (!ToolsOptionStore.Update(Section, section =>
      { section["allowance"] = _settings.Allowance; section["partSeam"] = _partAllowance; section["edgeSeam"] = _edgeAllowance; section["type"] = _settings.Type.ToString(); section["layer"] = _settings.Layer; section["chamfer"] = _settings.Chamfer; section["chamferAngle"] = _settings.ChamferAngle; }))
      Log.Write(Section, $"Could not save options: {ToolsOptionStore.LastError}");
  }

  private sealed record SeamBatch(string Owner, string Stamp, string? Detached, Guid[] Outputs);
  internal sealed record CoverAllowanceBoundary(RhinoObject[] Finished, RhinoObject[] Cut, double JoinTolerance);
  internal sealed record ExportAllowance(Guid[] Outputs,IReadOnlyDictionary<Guid,double> SignedWidths,
    IReadOnlyDictionary<Guid,ImportedStyle>? Styles=null);
  internal static bool IsAttachedAllowance(RhinoObject obj) =>
    obj.Attributes.GetUserString(OwnerKey)!=null && !IsDetached(obj);

  internal static bool IsAllowanceEdge(RhinoObject obj) =>
    IsAttachedAllowance(obj) && obj.Attributes.GetUserString(RoleKey) == "edge";

  internal static bool IsJoinedAllowanceSource(RhinoObject obj) =>
    obj.Attributes.GetUserString(JoinedSectionsKey)=="1" && obj.Attributes.GetUserString(SourceOwnerKey)!=null;

  internal static bool HasCopyLink(ObjectAttributes attributes)=>
    attributes.GetUserString(OwnerKey)!=null||attributes.GetUserString(SourceOwnerKey)!=null;

  internal static bool IsFinishedSeamSource(ObjectAttributes attributes)=>
    attributes.GetUserString(SourceOwnerKey)!=null&&attributes.GetUserString(OwnerKey)==null;

  internal static HashSet<Guid> SplitPerimeterAllowanceSources(RhinoDoc doc,Curve cut,IEnumerable<Guid> originalIds)
  {
    var originals=originalIds.Distinct().Select(doc.Objects.FindId).OfType<RhinoObject>().ToArray();
    var result=new HashSet<Guid>();
    foreach(var batch in FindSeamBatches(doc,originals))
      if(batch.Outputs.Any(id=>doc.Objects.FindId(id)?.Geometry is Curve edge&&OnBoundary(edge,cut,doc.ModelAbsoluteTolerance)))
        result.UnionWith(ReadSourceIds(batch.Stamp));
    return result;
  }

  internal static void ClearSplitAllowanceLink(ObjectAttributes attributes)
  {
    if(!HasCopyLink(attributes))return;
    foreach(string key in new[]{SourceOwnerKey,SourceRootKey,SourceCurveKey,ProfileKey,ProfileRootKey,
      ImportedStyleKey,OwnerKey,StampKey,RoleKey,EdgeKey,DistanceKey,VersionKey,GeometryStampKey,
      DetachedKey,DetachedProfileKey,DetachedObjectKey,FinishedCutKey,FinishedLayerKey,SplitEnvelopeKey,FacingInsetKey})
      attributes.SetUserString(key,null);
  }

  internal static void PreserveUncutSplitAllowances(RhinoDoc doc,IReadOnlyDictionary<Guid,Guid> intact,Transform transform)
  {
    if(intact.Count==0)return;
    var originals=intact.ToDictionary(pair=>pair.Value,pair=>doc.Objects.FindId(pair.Key)!);
    var changes=new Dictionary<Guid,ObjectAttributes>();
    ObjectAttributes Edit(RhinoObject copy)
    {
      if(changes.TryGetValue(copy.Id,out var existing))return existing;
      var attributes=copy.Attributes.Duplicate();
      var strings=originals[copy.Id].Attributes.GetUserStrings();
      foreach(string? key in strings.AllKeys)
        if(key!=null&&key.StartsWith("vSeam.",StringComparison.Ordinal))attributes.SetUserString(key,strings[key]);
      changes.Add(copy.Id,attributes);
      return attributes;
    }
    try
    {
      RebindCopiedAllowances(doc,intact,intact.Values.ToHashSet(),transform,Edit);
      foreach(var (id,attributes) in changes)
        if(!doc.Objects.ModifyAttributes(id,attributes,true))
          throw new InvalidOperationException("Cannot link an intact allowance inside the split piece.");
    }
    finally{foreach(var attributes in changes.Values)attributes.Dispose();}
  }

  internal sealed record SplitAllowanceProfile((Curve Edge,double Width)[] Edges,bool Chamfer,double Angle) : IDisposable
  {
    public void Dispose(){foreach(var (edge,_) in Edges)edge.Dispose();}
  }

  internal static bool SameGeneratedSeamSpan(Curve first,Curve second,double tolerance) =>
    OnBoundary(first,second,tolerance)&&OnBoundary(second,first,tolerance);

  internal static void MarkFacingInset(ObjectAttributes attributes)
  {
    ClearSplitAllowanceLink(attributes);
    attributes.SetUserString(FinishedCutKey,"1");
    attributes.SetUserString(FacingInsetKey,"1");
  }

  internal static double MeasureGeneratedSeam(Curve cut,Curve cutGuide,Curve finished,double tolerance)
  {
    var distances=new List<double>();
    int side=0;
    double contact=tolerance*ConfiguredBoundaryToleranceFactor;
    for(int i=1;i<=ConfiguredMatchSamples;i++)
    {
      if(!cut.NormalizedLengthParameter((double)i/(ConfiguredMatchSamples+1),out var t))continue;
      var point=cut.PointAt(t);
      if(Distance(cutGuide,point)>contact || !finished.ClosestPoint(point,out var f))continue;
      var nearest=finished.PointAt(f);
      if(nearest.DistanceTo(finished.PointAtStart)<=tolerance || nearest.DistanceTo(finished.PointAtEnd)<=tolerance)continue;
      var delta=point-nearest;
      double width=delta.Length;
      var tangent=finished.TangentAt(f);
      if(width<=contact || Math.Abs(tangent*cut.TangentAt(t))<MatchCosine)continue;
      double signed=delta*Outward(tangent,Vector3d.ZAxis);
      if(Math.Abs(signed)<width*MatchCosine)continue;
      int sign=Math.Sign(signed);
      if(side!=0 && side!=sign)return 0;
      side=sign;
      distances.Add(width);
    }
    if(distances.Count<Math.Max(3,ConfiguredMatchSamples/2))return 0;
    double result=distances.Average();
    return distances.Max()-distances.Min()<=Math.Max(contact,result*MatchVariation)?result:0;
  }

  internal static void RegisterGeneratedSeam(RhinoDoc doc,Guid cutId,Guid finishedId,double width)
  {
    if(doc.Objects.FindId(cutId) is not {Geometry:Curve cut} output ||
      doc.Objects.FindId(finishedId) is not {Geometry:Curve finished} source)return;
    if(IsFinishedCut(output))throw new InvalidOperationException("A zero-allowance cut cannot be linked as a generated allowance.");
    using var part=CaptureOutline(doc,finished.DuplicateCurve(),[source],finished.PointAtStart);
    int side=InferOpenSide(part,[cut],doc.ModelAbsoluteTolerance);
    // Keep the exact authored cut, even when its end treatment cannot be replayed as an ordinary offset.
    part.CapStart=part.CapEnd=false;
    var profile=side==0?null:SerializeProfile(doc,part,source,Enumerable.Repeat(width,part.Edges.Count).ToArray(),Defaults,side);
    using var edits=new SeamChanges(doc);
    using var finishedAttributes=source.Attributes.Duplicate();
    string root=source.Id.ToString("D");
    LinkFinishedSource(finishedAttributes,part.Owner,root,root);
    finishedAttributes.SetUserString(ProfileKey,profile);
    finishedAttributes.SetUserString(ProfileRootKey,profile==null?null:"1");
    edits.SetAttributes(source.Id,finishedAttributes);
    using var cutAttributes=output.Attributes.Duplicate();
    SetAllowanceAttributes(cutAttributes,cut,part.Owner,part.Stamp,ImportedJoinedRole,0,width);
    cutAttributes.Name=output.Attributes.Name;
    cutAttributes.ColorSource=output.Attributes.ColorSource;
    edits.SetAttributes(cutId,cutAttributes);
    edits.Complete();
  }

  internal static void RegisterFacingAllowance(RhinoDoc doc,Guid cutId,Guid insetId,IReadOnlyDictionary<Guid,double> widths)
  {
    if(widths.Count==0 || doc.Objects.FindId(cutId) is not {Geometry:Curve {IsClosed:false} cut} output ||
      doc.Objects.FindId(insetId) is not {Geometry:Curve} inset || !IsFinishedCut(inset))
      throw new InvalidOperationException("The facing's cut or zero-allowance edge is missing.");
    var sources=widths.Keys.Append(insetId).Select(doc.Objects.FindId).OfType<RhinoObject>().ToArray();
    if(sources.Length!=widths.Count+1 || sources.Any(obj=>obj.Geometry is not Curve))
      throw new InvalidOperationException("A facing sew line is missing.");
    double tolerance=doc.ModelAbsoluteTolerance;
    var joined=JoinSeamSources(sources.Select(obj=>(Curve)obj.Geometry),
      tolerance*(double.IsFinite(JoinToleranceFactor)&&JoinToleranceFactor>0?JoinToleranceFactor:BoundaryJoinToleranceFactor));
    if(joined is not [{IsClosed:true} contour])
    {
      foreach(var curve in joined)curve.Dispose();
      throw new InvalidOperationException("The facing's sew lines and zero-allowance edge do not close.");
    }
    using var part=CaptureOutline(doc,contour,sources.ToList(),contour.PointAtStart);
    if(part.Sources.Length!=sources.Length)
      throw new InvalidOperationException("The facing's finished edges could not be assigned to the boundary.");
    var owners=part.Edges.Select(edge=>sources.Where(obj=>OnBoundary(edge,(Curve)obj.Geometry,tolerance)).Take(2).ToArray()).ToArray();
    var root=sources.First(obj=>obj.Id!=insetId);
    // An exact authored cut remains linked even if one or more corner offsets cannot be safely replayed.
    string? profile=owners.All(matches=>matches.Length==1) && widths.Values.All(width=>width>tolerance)
      ?SerializeProfile(doc,part,root,owners.Select(matches=>widths.GetValueOrDefault(matches[0].Id)).ToArray(),Defaults,DefaultOpenSide):null;
    using var edits=new SeamChanges(doc);
    string rootId=root.Id.ToString("D");
    foreach(var source in sources)
    {
      using var attributes=source.Attributes.Duplicate();
      LinkFinishedSource(attributes,part.Owner,rootId,source.Id.ToString("D"));
      attributes.SetUserString(ProfileKey,profile);
      attributes.SetUserString(ProfileRootKey,profile!=null&&source.Id==root.Id?"1":null);
      edits.SetAttributes(source.Id,attributes);
    }
    using var cutAttributes=output.Attributes.Duplicate();
    double maximum=widths.Values.Max();
    SetAllowanceAttributes(cutAttributes,cut,part.Owner,part.Stamp,ImportedJoinedRole,0,maximum);
    if(maximum<=tolerance)cutAttributes.SetUserString(DistanceKey,null);
    cutAttributes.Name=output.Attributes.Name;
    cutAttributes.ColorSource=output.Attributes.ColorSource;
    edits.SetAttributes(cutId,cutAttributes);
    edits.Complete();
    Log.Write(Section,"Facing allowance linked: cut={0} inset={1} editable={2}",cutId,insetId,profile!=null);
  }

  internal static SplitAllowanceProfile? ReadSplitAllowanceProfile(RhinoDoc doc,Curve outline,IEnumerable<Guid> originalIds)
  {
    var candidates=originalIds.Distinct().Select(doc.Objects.FindId).OfType<RhinoObject>()
      .Where(source=>source.Geometry is Curve&&!source.IsDeleted).ToList();
    if(!candidates.Any(source=>IsFinishedSeamSource(source.Attributes)))return null;
    try
    {
      using var part=CaptureOutline(doc,outline.DuplicateCurve(),candidates,outline.PointAtStart);
      var sources=part.Sources.Select(source=>doc.Objects.FindId(source.Id)).OfType<RhinoObject>().ToArray();
      if(ProfileRoot(sources) is not {} root||GetSourceProfile(sources) is not {} profile)return null;
      var widths=new double[part.Edges.Count];
      if(!MapProfile(doc,part,root,profile,widths,false,out _))return null;
      return new(part.Edges.Select((edge,index)=>(edge.DuplicateCurve(),widths[index])).ToArray(),
        profile.Chamfer??Defaults.Chamfer,profile.ChamferAngle??Defaults.ChamferAngle);
    }
    catch(InvalidOperationException ex){Log.Write(Section,"Split source allowance profile unavailable: {0}",ex.Message);return null;}
  }

  private static Curve? SplitPanelFinishedOutline(RhinoObject[] sources,Curve? cut,double tolerance)
  {
    var curves=sources.Select(source=>(Curve)source.Geometry).ToArray();
    var joined=Curve.JoinCurves(curves,tolerance);
    var regions=joined.Length==1&&joined[0].IsClosed?[]:GroupBoundaryTopology.PlanarRegions(curves,tolerance,tolerance);
    try
    {
      return joined.Concat(regions).Where(curve=>curve.IsClosed&&curve.TryGetPlane(out _,tolerance))
        .Where(curve=>cut==null||(curve.TryGetPlane(out var plane,tolerance)&&Enumerable.Range(0,ConfiguredMatchSamples)
          .All(i=>cut.Contains(curve.PointAtNormalizedLength((double)i/ConfiguredMatchSamples),plane,tolerance)
            is PointContainment.Inside or PointContainment.Coincident)))
        .OrderByDescending(curve=>{using var area=AreaMassProperties.Compute(curve);return area?.Area??0;})
        .FirstOrDefault()?.DuplicateCurve();
    }
    finally{foreach(var curve in joined.Concat(regions))curve.Dispose();}
  }

  internal static bool RegisterSplitPanelAllowance(RhinoDoc doc,Guid cutId,IEnumerable<Guid> inheritedIds,
    IReadOnlyCollection<Guid> newSewIds,double splitWidth,Transform fromOriginal,SplitAllowanceProfile? inheritedProfile)
  {
    if(doc.Objects.FindId(cutId) is not {Geometry:Curve cut} cutObject)return false;
    var sources=inheritedIds.Concat(newSewIds).Distinct().Select(doc.Objects.FindId).OfType<RhinoObject>()
      .Where(source=>source.Geometry is Curve&&!source.IsDeleted).ToArray();
    double tolerance=doc.ModelAbsoluteTolerance;
    if(sources.Length==0||(splitWidth<=tolerance&&inheritedProfile==null))return false;
    var newSew=sources.Where(source=>newSewIds.Contains(source.Id)).Select(source=>(Curve)source.Geometry).ToArray();
    using var contour=SplitPanelFinishedOutline(sources,cut,tolerance);
    string? profile=null;
    double maximum=Math.Max(splitWidth,inheritedProfile?.Edges.Max(edge=>edge.Width)??0);
    if(contour!=null&&fromOriginal.TryGetInverse(out var toOriginal))
    {
      try
      {
        using var part=CaptureOutline(doc,contour.DuplicateCurve(),sources.ToList(),contour.PointAtStart);
        var contributors=part.Sources.Select(source=>source.Id).ToHashSet();
        sources=sources.Where(source=>contributors.Contains(source.Id)).ToArray();
        var widths=new double[part.Edges.Count];
        bool known=true;
        for(int i=0;i<part.Edges.Count;i++)
        {
          var edge=part.Edges[i];
          if(OnTargets(edge,newSew,tolerance)){widths[i]=splitWidth;continue;}
          using var originalEdge=edge.DuplicateCurve();
          originalEdge.Transform(toOriginal);
          var matches=inheritedProfile?.Edges.Where(span=>OnBoundary(originalEdge,span.Edge,tolerance))
            .Select(span=>span.Width).Distinct().Take(2).ToArray()??[];
          if(matches.Length==1)widths[i]=matches[0];
          else if(!OnBoundary(edge,cut,tolerance)){known=false;break;}
        }
        if(known)
        {
          maximum=widths.Max();
          if(maximum<=tolerance)return false;
          var settings=Defaults with {Chamfer=inheritedProfile?.Chamfer??Defaults.Chamfer,
            ChamferAngle=inheritedProfile?.Angle??Defaults.ChamferAngle};
          profile=SerializeProfile(doc,part,sources[0],widths,settings,DefaultOpenSide);
        }
      }
      catch(InvalidOperationException ex){Log.Write(Section,"Split panel allowance kept at its exact perimeter: {0}",ex.Message);}
    }

    var (owner,stamp)=BoundaryIdentity(sources);
    var rootId=sources[0].Id;
    foreach(var source in sources)
    {
      using var attributes=source.Attributes.Duplicate();
      LinkFinishedSource(attributes,owner,rootId.ToString("D"),source.Id.ToString("D"));
      attributes.SetUserString(ProfileKey,profile);
      attributes.SetUserString(ProfileRootKey,profile!=null&&source.Id==rootId?"1":null);
      if(!doc.Objects.ModifyAttributes(source.Id,attributes,true))
        throw new InvalidOperationException("Cannot link a split panel's finished edge.");
    }
    using var output=cutObject.Attributes.Duplicate();
    var name=output.Name;var color=output.ColorSource;
    SetAllowanceAttributes(output,cut,owner,stamp,"envelope",0,maximum);
    output.Name=name;output.ColorSource=color;
    output.SetUserString(SplitEnvelopeKey,"1");
    if(!doc.Objects.ModifyAttributes(cutId,output,true))
      throw new InvalidOperationException("Cannot link a split panel's cutting perimeter.");
    Log.Write(Section,"Split panel allowance linked: cut={0} sources={1} profile={2}",cutId,sources.Length,profile!=null);
    return profile!=null;
  }

  internal static CoverAllowanceBoundary[] ReadCoverAllowanceBoundaries(RhinoDoc doc, IReadOnlyList<RhinoObject> selected,
    bool allowPartDetails = false)
  {
    var selectedIds = selected.Select(obj => obj.Id).ToArray();
    var result = new List<CoverAllowanceBoundary>();
    double tolerance = doc.ModelAbsoluteTolerance *
      (double.IsFinite(JoinToleranceFactor) && JoinToleranceFactor > 0 ? JoinToleranceFactor : BoundaryJoinToleranceFactor);
    foreach (var batch in FindSeamBatches(doc, selected))
    {
      var sourceIds = ReadSourceIds(batch.Stamp);
      var finished = sourceIds.Select(doc.Objects.FindId).Where(obj => obj is { IsDeleted: false, Geometry: Curve } &&
        obj.Attributes.GetUserString(SourceOwnerKey) == batch.Owner).OfType<RhinoObject>().ToArray();
      var output = batch.Outputs.Select(doc.Objects.FindId).Where(obj => obj is { IsDeleted: false, Geometry: Curve })
        .OfType<RhinoObject>().ToArray();
      if (finished.Length != sourceIds.Length || output.Length != batch.Outputs.Length) continue;
      var cut = output.Concat(finished.Where(IsFinishedCut)).ToArray();
      var cutIds = cut.Select(obj => obj.Id).ToHashSet();
      bool coversSelection = selectedIds.All(sourceIds.Contains) || selectedIds.All(cutIds.Contains);
      if (!coversSelection && allowPartDetails)
      {
        if (selectedIds.All(id => sourceIds.Contains(id) || cutIds.Contains(id))) coversSelection = true;
        else if (finished.Length > 0)
        {
          // Only the smallest group shared by the seam and its source can supply extra part details.
          int group = (finished[0].Attributes.GetGroupList() ?? [])
            .Where(index => doc.Groups[index] is { IsDeleted: false } &&
              finished.Concat(cut).All(obj => obj.Attributes.IsInGroup(index)))
            .OrderBy(doc.Groups.GroupObjectCount).FirstOrDefault(-1);
          coversSelection = group >= 0 && selected.All(obj => obj.Attributes.IsInGroup(group));
        }
      }
      if (!coversSelection) continue;
      result.Add(new CoverAllowanceBoundary(finished, cut, tolerance));
    }
    return result.ToArray();
  }

  internal static string? CopyIdentity(ObjectAttributes attributes)=>HasCopyLink(attributes)?string.Join("|",
    attributes.GetUserString(OwnerKey),attributes.GetUserString(SourceOwnerKey),attributes.GetUserString(SourceRootKey),
    attributes.GetUserString(SourceCurveKey),attributes.GetUserString(StampKey),attributes.GetUserString(RoleKey),
    attributes.GetUserString(EdgeKey),attributes.GetUserString(DetachedObjectKey)):null;

  internal static bool PrepareTranslatedAllowanceStamps(RhinoDoc doc,IReadOnlyList<RhinoObject> objects,
    IReadOnlyDictionary<Guid,(GeometryBase Geometry,ObjectAttributes Attributes)> translated)
  {
    var verified=new HashSet<Guid>();
    foreach(var batch in FindSeamBatches(doc,objects))
    {
      var sources=ReadSourceIds(batch.Stamp);
      if(!sources.Concat(batch.Outputs).All(translated.ContainsKey))return false;
      var original=sources.Select(doc.Objects.FindId).OfType<RhinoObject>().ToArray();
      if(original.Length!=sources.Length||BoundaryIdentity(original).Stamp!=batch.Stamp)return false;
      string stamp=BoundaryStamp(sources.Select(id=>(id,translated[id].Geometry)));
      foreach(var id in batch.Outputs)
      {
        var (geometry,attributes)=translated[id];
        attributes.SetUserString(StampKey,stamp);
        attributes.SetUserString(GeometryStampKey,geometry.DataCRC(0).ToString("X8",CultureInfo.InvariantCulture));
      }
      verified.UnionWith(sources);
      verified.UnionWith(batch.Outputs);
    }
    // A complete translation is not a seam edit and must not trigger an allowance rebuild.
    return objects.All(obj=>!IsSeamEditCandidate(obj)||IsDetached(obj)||verified.Contains(obj.Id));
  }

  internal static int RebindCopiedAllowances(RhinoDoc doc,IReadOnlyDictionary<Guid,Guid> ids,IReadOnlySet<Guid> added,
    Transform transform,Func<RhinoObject,ObjectAttributes> edit)
  {
    var originals=ids.Keys.Select(doc.Objects.FindId).OfType<RhinoObject>().Where(IsSeamEditCandidate).ToArray();
    var copies=originals.Select(obj=>doc.Objects.FindId(ids[obj.Id])).OfType<RhinoObject>()
      .Where(obj=>!obj.IsDeleted&&obj.Geometry is Curve).ToDictionary(obj=>obj.Id);
    var rebound=new HashSet<Guid>();

    foreach(var batch in FindSeamBatches(doc,originals))
    {
      var sources=ReadSourceIds(batch.Stamp);
      var outputs=batch.Outputs.Where(id=>!added.Contains(id)).ToArray();
      if(sources.Length==0||outputs.Length==0||!sources.Concat(outputs).All(id=>ids.TryGetValue(id,out var copy)&&copies.ContainsKey(copy)))continue;
      var before=sources.Select(doc.Objects.FindId).OfType<RhinoObject>().ToArray();
      if(before.Length!=sources.Length||before.Any(obj=>obj.Attributes.GetUserString(SourceOwnerKey)!=batch.Owner))continue;
      var after=sources.Select(id=>copies[ids[id]]).ToArray();
      string owner=SourceIdentity(after.Select(obj=>obj.Id));
      string stamp=BoundaryIdentity(after).Stamp;
      var root=ProfileRoot(before)??before.FirstOrDefault(obj=>Guid.TryParse(obj.Attributes.GetUserString(SourceRootKey),out var saved)&&saved==obj.Id)??before[0];
      Guid newRoot=ids[root.Id];
      string? profile=GetSourceProfile(before) is {} savedProfile
        ? System.Text.Json.JsonSerializer.Serialize(RebindCopiedProfile(savedProfile,ids,transform)):null;
      // A source split into several pieces still has one lineage, but only inside the copied part.
      string Lineage(RhinoObject obj)=>obj.Attributes.GetUserString(SourceCurveKey)??obj.Id.ToString("D");
      var copiedLineages=before.GroupBy(Lineage,StringComparer.OrdinalIgnoreCase).ToDictionary(group=>group.Key,
        group=>group.Select(source=>ids[source.Id]).Min().ToString("D"),StringComparer.OrdinalIgnoreCase);
      for(int i=0;i<after.Length;i++)
      {
        var source=after[i];
        var attributes=edit(source);
        attributes.SetUserString(SourceOwnerKey,owner);
        attributes.SetUserString(SourceRootKey,newRoot.ToString("D"));
        attributes.SetUserString(SourceCurveKey,copiedLineages[Lineage(before[i])]);
        attributes.SetUserString(ProfileKey,profile);
        attributes.SetUserString(ProfileRootKey,profile!=null&&source.Id==newRoot?"1":null);
        rebound.Add(source.Id);
      }
      foreach(var id in outputs)
      {
        var output=copies[ids[id]];
        var attributes=edit(output);
        attributes.SetUserString(OwnerKey,owner);
        attributes.SetUserString(StampKey,stamp);
        attributes.SetUserString(GeometryStampKey,output.Geometry.DataCRC(0).ToString("X8",CultureInfo.InvariantCulture));
        rebound.Add(output.Id);
      }
    }

    // Incomplete copies remain ordinary curves rather than pointing into the original part.
    foreach(var copy in added.Where(id=>!rebound.Contains(id)).Select(doc.Objects.FindId).OfType<RhinoObject>()
      .Where(obj=>!obj.IsDeleted&&IsSeamEditCandidate(obj)))
    {
      var attributes=edit(copy);
      ClearCopiedAllowanceLinks(attributes);
    }
    return rebound.Count;
  }

  internal static void ClearCopiedAllowanceLinks(ObjectAttributes attributes)
  {
    ClearAllowanceSource(attributes);
    foreach(string key in new[]{OwnerKey,StampKey,RoleKey,EdgeKey,DistanceKey,VersionKey,GeometryStampKey,
      DetachedKey,DetachedProfileKey,DetachedObjectKey})attributes.SetUserString(key,null);
  }

  private static void ClearAllowanceSource(ObjectAttributes attributes)
  {
    foreach(string key in new[]{SourceOwnerKey,SourceRootKey,SourceCurveKey,ProfileKey,ProfileRootKey,JoinedSectionsKey,
      ImportedStyleKey})attributes.SetUserString(key,null);
  }

  private static bool RestoreTranslatedCopyLinks(RhinoDoc doc,IReadOnlyList<RhinoObject> picks)
  {
    bool restored=false;
    foreach(int group in picks.Where(IsSeamEditCandidate).Select(obj=>SmallestGroup(doc,obj)).Where(index=>index>=0).Distinct())
    {
      var local=(doc.Groups.GroupMembers(group)??[]).Where(IsSeamEditCandidate).ToArray();
      foreach(var outputs in local.Where(IsAttachedAllowance)
        .GroupBy(obj=>(Owner:obj.Attributes.GetUserString(OwnerKey),Stamp:obj.Attributes.GetUserString(StampKey))))
      {
        if(outputs.Key.Owner is not {} owner || outputs.Key.Stamp is not {} stamp)continue;
        var saved=ReadSourceIds(stamp);
        if(saved.Length==0 || local.Any(obj=>saved.Contains(obj.Id)))continue;
        if(!picks.Any(obj=>local.Any(member=>member.Id==obj.Id) &&
          (obj.Attributes.GetUserString(OwnerKey)==owner || obj.Attributes.GetUserString(SourceOwnerKey)==owner)))continue;
        var originalSources=saved.Select(doc.Objects.FindId).OfType<RhinoObject>().ToArray();
        if(originalSources.Length!=saved.Length || BoundaryIdentity(originalSources).Stamp!=stamp)continue;
        var originalBatches=FindSeamBatches(doc,originalSources).Where(batch=>batch.Owner==owner&&batch.Stamp==stamp).Take(2).ToArray();
        if(originalBatches is not [var original])continue;
        var originalOutputs=original.Outputs.Select(doc.Objects.FindId).OfType<RhinoObject>().ToArray();
        var localSources=local.Where(obj=>obj.Attributes.GetUserString(OwnerKey)==null&&obj.Attributes.GetUserString(SourceOwnerKey)==owner).ToArray();
        var copies=localSources.Concat(outputs).ToArray();
        if(localSources.Length!=originalSources.Length || originalOutputs.Length!=outputs.Count() ||
          copies.Any(obj=>obj.IsLocked||obj.IsReference) || originalOutputs.Any(obj=>copies.Any(copy=>copy.Id==obj.Id)))continue;

        BoundingBox Bounds(IEnumerable<RhinoObject> objects)=>objects.Aggregate(BoundingBox.Empty,
          (bounds,obj)=>BoundingBox.Union(bounds,obj.Geometry.GetBoundingBox(true)));
        var before=Bounds(originalSources); var after=Bounds(localSources);
        if(!before.IsValid||!after.IsValid)continue;
        var transform=Transform.Translation(after.Center-before.Center);
        try
        {
          var map=PartCopyLinks.MatchCompleteSeamCopy(doc,transform,originalSources.Concat(originalOutputs).ToArray(),copies);
          if(map==null)continue;
          restored|=PartCopyLinks.ApplyLinks(doc,map,copies.Select(obj=>obj.Id).ToHashSet(),transform,rebindNotches:false);
        }
        catch(Exception ex){Log.Write(Section,$"Could not restore translated seam copy group={group}: {ex.Message}");}
      }
    }
    return restored;
  }

  private static AllowanceProfile RebindCopiedProfile(AllowanceProfile profile,IReadOnlyDictionary<Guid,Guid> ids,Transform transform)
  {
    string EdgeKeyForCopy(string key)
    {
      int colon=key.IndexOf(':');
      string id=colon<0?key:key[..colon];
      return Guid.TryParseExact(id,"N",out var oldId)&&ids.TryGetValue(oldId,out var newId)
        ? newId.ToString("N")+(colon<0?"":key[colon..]):string.Empty;
    }
    var normal=profile.OpenPlaneNormal;
    if(normal is {Length:3})
    {
      var rotated=transform*new Vector3d(normal[0],normal[1],normal[2]);
      if(rotated.Unitize())normal=[rotated.X,rotated.Y,rotated.Z];
    }
    return profile with {EdgeSources=profile.EdgeSources?.Select(EdgeKeyForCopy).ToArray(),OpenPlaneNormal=normal,
      SourceDirections=profile.SourceDirections?.Where(pair=>ids.ContainsKey(pair.Key)).ToDictionary(pair=>ids[pair.Key],pair=>pair.Value)};
  }

  internal static List<ExportAllowance> ExportAllowances(RhinoDoc doc,RhinoObject[] selected)
  {
    var ids=selected.Select(obj=>obj.Id).ToHashSet();
    var result=new List<ExportAllowance>();
    var included=new HashSet<Guid>();
    foreach(var batch in FindSeamBatches(doc,selected))
    {
      var sources=ReadSourceIds(batch.Stamp);
      if(!sources.All(ids.Contains) || !batch.Outputs.All(ids.Contains))continue;
      var objects=sources.Select(doc.Objects.FindId).OfType<RhinoObject>().ToArray();
      if(objects.Length!=sources.Length || objects.Any(obj=>obj.Attributes.GetUserString(SourceOwnerKey)!=batch.Owner) ||
        BoundaryIdentity(objects).Stamp!=batch.Stamp)continue;
      Add(sources,objects,batch.Outputs);
    }
    // Placed copies retain the original source stamps. Only resolve them inside a single placed part.
    foreach(var placement in selected.Where(obj=>obj.Attributes.GetUserString("vNest.instance")!=null)
      .GroupBy(obj=>(obj.Attributes.GetUserString("vNest.session"),obj.Attributes.GetUserString("vNest.instance"))))
    {
      if(string.IsNullOrEmpty(placement.Key.Item1))continue;
      var pieces=placement.ToArray();
      foreach(var output in pieces.Where(obj=>!IsDetached(obj) && obj.Attributes.GetUserString(OwnerKey)!=null)
        .GroupBy(obj=>(Owner:obj.Attributes.GetUserString(OwnerKey),Stamp:obj.Attributes.GetUserString(StampKey))))
      {
        if(output.Key.Stamp==null)continue;
        var recorded=ReadSourceIds(output.Key.Stamp);
        var outputs=output.Select(obj=>obj.Id).ToArray();
        if(recorded.Length==0 || outputs.Any(included.Contains))continue;
        var candidates=pieces.Where(obj=>obj.Attributes.GetUserString(SourceOwnerKey)==output.Key.Owner &&
          obj.Attributes.GetUserString(OwnerKey)==null).ToLookup(obj=>
            Guid.TryParse(obj.Attributes.GetUserString(SourceCurveKey),out var id)?id:Guid.Empty);
        if(recorded.Any(id=>candidates[id].Count()!=1))continue;
        Add(recorded,recorded.Select(id=>candidates[id].First()).ToArray(),outputs);
      }
    }
    // A copied part with one joined sew curve can retain the original batch's root and stamp.
    foreach(var scope in selected.Where(obj=>IsAttachedAllowance(obj) && !included.Contains(obj.Id))
      .GroupBy(obj=>SmallestGroup(doc,obj)).Where(group=>group.Key>=0))
    {
      var members=(doc.Groups.GroupMembers(scope.Key)??[]).Where(obj=>!obj.IsDeleted && obj.Geometry is Curve).ToArray();
      foreach(var batch in scope.GroupBy(obj=>(Owner:obj.Attributes.GetUserString(OwnerKey),Stamp:obj.Attributes.GetUserString(StampKey))))
      {
        if(batch.Key.Stamp is not {} stamp)continue;
        var recorded=ReadSourceIds(stamp);
        if(recorded.Length!=1)continue;
        var original=recorded[0];
        var sources=members.Where(obj=>obj.Attributes.GetUserString(OwnerKey)==null &&
          obj.Attributes.GetUserString(SourceOwnerKey)==batch.Key.Owner &&
          Guid.TryParse(obj.Attributes.GetUserString(SourceRootKey),out var root) && root==original).Take(2).ToArray();
        if(sources.Length!=1 || sources[0].Id==original || !ids.Contains(sources[0].Id))continue;
        var outputs=members.Where(obj=>IsAttachedAllowance(obj) && obj.Attributes.GetUserString(OwnerKey)==batch.Key.Owner &&
          obj.Attributes.GetUserString(StampKey)==stamp).Select(obj=>obj.Id).ToArray();
        if(outputs.Length==0 || !outputs.All(ids.Contains) || outputs.Any(included.Contains))continue;
        Add(recorded,sources,outputs);
      }
    }
    return result;

    void Add(Guid[] recorded,RhinoObject[] objects,Guid[] outputs)
    {
      var authored=new Dictionary<Guid,ImportedStyle>();
      foreach(var obj in objects)
      {
        var fields=obj.Attributes.GetUserString(ImportedStyleKey)?.Split('|');
        if(fields is {Length:3} && double.TryParse(fields[0],NumberStyles.Float,CultureInfo.InvariantCulture,out double width) &&
          double.IsFinite(width) && width!=0)authored[obj.Id]=new(width,fields[1],fields[2]);
      }
      if(authored.Count>0)
      {
        result.Add(new(outputs,objects.ToDictionary(obj=>obj.Id,obj=>authored.GetValueOrDefault(obj.Id)?.SignedWidth??0),authored));
        included.UnionWith(outputs);
      }
      var profile=GetSourceProfile(objects);
      if(profile==null || !MapSeparatedWidths(profile,recorded.Select(id=>id.ToString("N")).ToArray(),out var widths))return;
      int side=profile.Open==false?DefaultOpenSide:profile.Side.GetValueOrDefault();
      if(side is not (1 or -1))return;
      var signed=new Dictionary<Guid,double>();
      for(int i=0;i<recorded.Length;i++)
      {
        int direction=profile.SourceDirections?.GetValueOrDefault(recorded[i])??0;
        if(direction==0 && recorded.Length==1)direction=1;
        if(direction is not (1 or -1) && widths[i]>0)return;
        signed.Add(objects[i].Id,widths[i]*side*direction);
      }
      result.Add(new(outputs,signed));
      included.UnionWith(outputs);
    }
  }
  private sealed record EditOptions(double? Width=null, bool? Chamfer=null, double? Angle=null, string? Layer=null, bool Flip=false,
    bool WholeBoundary=false);
  private static readonly EditOptions UnchangedEdit = new();

  private static bool IsDetached(RhinoObject obj) => obj.Attributes.GetUserString(DetachedKey)!=null;
  private static bool IsSeamEditCandidate(RhinoObject obj) => !obj.IsDeleted && obj.Geometry is Curve &&
    (obj.Attributes.GetUserString(OwnerKey)!=null || obj.Attributes.GetUserString(SourceOwnerKey)!=null);

  private static Guid[] ReadSourceIds(string stamp)
  {
    var entries=stamp.Split(';');
    var ids=new Guid[entries.Length];
    for(int i=0;i<entries.Length;i++)
    {
      int colon=entries[i].IndexOf(':');
      if(colon!=32 || !Guid.TryParseExact(entries[i][..colon],"N",out ids[i]) || ids[i]==Guid.Empty ||
        !uint.TryParse(entries[i][(colon+1)..],NumberStyles.HexNumber,CultureInfo.InvariantCulture,out _))return [];
    }
    return ids.Distinct().Count()==ids.Length?ids:[];
  }

  private static RhinoObject[] BatchSources(RhinoDoc doc,SeamBatch batch)
  {
    var ids=ReadSourceIds(batch.Stamp);
    var sources=ids.Select(doc.Objects.FindId).Where(obj=>obj is {IsDeleted:false,Geometry:Curve} &&
      obj.Attributes.GetUserString(OwnerKey)==null && obj.Attributes.GetUserString(SourceOwnerKey)==batch.Owner)
      .Cast<RhinoObject>().ToArray();
    if(ids.Length==0 || sources.Length!=ids.Length)
      throw new InvalidOperationException("The saved source curves are no longer available.");
    return sources;
  }

  private static RhinoObject? ProfileRoot(IEnumerable<RhinoObject> sources)
  {
    var roots=sources.Where(obj=>obj.Attributes.GetUserString(ProfileRootKey)=="1").Take(2).ToArray();
    return roots.Length==1?roots[0]:null;
  }

  private static AllowanceProfile? GetSourceProfile(IEnumerable<RhinoObject> sources)
    => ParseProfile(ProfileRoot(sources)?.Attributes.GetUserString(ProfileKey));

  private static Curve[] JoinSeamSources(IEnumerable<Curve> sources,double tolerance)
  {
    var curves=sources.ToArray();
    return curves.Length==1?[curves[0].DuplicateCurve()]:Curve.JoinCurves(curves,tolerance)??[];
  }

  private static IEnumerable<RhinoObject> FindSeamOutputs(RhinoDoc doc,string owner) =>
    doc.Objects.FindByUserString(OwnerKey,owner,true,false,true,ObjectType.Curve)??[];

  private static SeamBatch[] FindSeamBatches(RhinoDoc doc,IEnumerable<RhinoObject> picks,bool includeDetached=false)
    => FindSeamBatchSteps(doc,picks,includeDetached,null).Last()!;

  private static IEnumerable<SeamBatch[]?> FindSeamBatchSteps(RhinoDoc doc,IEnumerable<RhinoObject> picks,
    bool includeDetached,ILookup<string,RhinoObject>? panelOutputs)
  {
    var objects=picks.Where(IsSeamEditCandidate).ToArray();
    var ids=objects.Select(obj=>obj.Id).ToHashSet();
    var sourceIds=objects.Where(obj=>obj.Attributes.GetUserString(OwnerKey)==null).Select(obj=>obj.Id).ToHashSet();
    var owners=objects.Select(obj=>obj.Attributes.GetUserString(OwnerKey)??obj.Attributes.GetUserString(SourceOwnerKey)).Distinct();
    var batches=new List<SeamBatch>();
    var sizes=new Dictionary<int,int>();
    int GroupSize(int index)
    {
      if(!sizes.TryGetValue(index,out int size))sizes[index]=size=doc.Groups.GroupObjectCount(index);
      return size;
    }
    int OutputGroup(RhinoObject obj)
    {
      var groups=obj.Attributes.GetGroupList();
      if(groups==null||groups.Length==0)return -1;
      if(groups.Length==1)return doc.Groups[groups[0]] is {IsDeleted:false}?groups[0]:-1;
      return groups.Where(index=>doc.Groups[index] is {IsDeleted:false}).OrderBy(GroupSize).FirstOrDefault(-1);
    }
    foreach(string? owner in owners)
    {
      yield return null;
      var outputs=panelOutputs?[owner!]??FindSeamOutputs(doc,owner!);
      foreach(var group in outputs.Where(obj=>!obj.IsDeleted).GroupBy(obj=>(
        Stamp:obj.Attributes.GetUserString(StampKey), Detached:obj.Attributes.GetUserString(DetachedKey))))
      {
        if(string.IsNullOrEmpty(group.Key.Stamp))continue;
        var sources=ReadSourceIds(group.Key.Stamp);
        if(sources.Length==0)continue;
        bool sourcePicked=sources.Any(sourceIds.Contains);
        if(group.Key.Detached!=null && !includeDetached)continue;
        if(!sourcePicked && !group.Any(obj=>ids.Contains(obj.Id)))continue;

        var members=group.ToArray();
        // Copied groups may still contain the original allowance's user strings.
        if(group.Key.Detached==null)
        {
          var root=doc.Objects.FindId(sources[0]);
          var common=(root?.Attributes.GetGroupList()??[]).Where(index=>sources.All(id=>
            (doc.Objects.FindId(id)?.Attributes.GetGroupList()??[]).Contains(index))).ToHashSet();
          if(common.Count>0)members=members.Where(obj=>common.Contains(OutputGroup(obj))).ToArray();
          else if(root is not {IsDeleted:false})
          {
            var pickedGroups=members.Where(obj=>ids.Contains(obj.Id)).Select(OutputGroup).Distinct().ToArray();
            if(pickedGroups.Length!=1)continue;
            members=members.Where(obj=>OutputGroup(obj)==pickedGroups[0]).ToArray();
          }
        }
        else members=members.Where(obj=>obj.Attributes.GetUserString(DetachedObjectKey)==obj.Id.ToString("N")).ToArray();
        if(members.Length==0 || !sourcePicked && !members.Any(obj=>ids.Contains(obj.Id)))continue;
        batches.Add(new SeamBatch(owner!,group.Key.Stamp,group.Key.Detached,members.Select(obj=>obj.Id).ToArray()));
      }
    }
    if(!includeDetached){yield return batches.ToArray();yield break;}
    var attachedSources=batches.Where(batch=>batch.Detached==null).SelectMany(batch=>ReadSourceIds(batch.Stamp)).ToHashSet();
    yield return batches.Where(batch=>batch.Detached==null || batch.Outputs.Any(ids.Contains) ||
      !ReadSourceIds(batch.Stamp).Any(attachedSources.Contains)).ToArray();
  }

  private static IEnumerable<SeamBatch[]?> PanelSeamBatchSteps(RhinoDoc doc,RhinoObject[] selection)
  {
    // A separate FindByUserString per owner repeatedly scans the same document on Select All.
    var owners=selection.Select(obj=>obj.Attributes.GetUserString(OwnerKey)??obj.Attributes.GetUserString(SourceOwnerKey))
      .OfType<string>().ToHashSet(StringComparer.Ordinal);
    var outputs=owners.Count>1 ? FindSeamOutputs(doc,"*")
      .Select(obj=>(Object:obj,Owner:obj.Attributes.GetUserString(OwnerKey)))
      .Where(item=>item.Owner!=null && owners.Contains(item.Owner))
      .ToLookup(item=>item.Owner!,item=>item.Object,StringComparer.Ordinal) : null;
    yield return null;
    var batches=new List<SeamBatch>();
    foreach(var step in FindSeamBatchSteps(doc,selection,true,outputs))
      if(step==null)yield return null;else batches.AddRange(step);
    var linked=batches.SelectMany(batch=>ReadSourceIds(batch.Stamp)).ToHashSet();
    foreach(var edge in selection.Where(IsFinishedCut))
    {
      yield return null;
      if(linked.Contains(edge.Id) || edge.Attributes.GetUserString(SourceOwnerKey) is not {} owner ||
        !Guid.TryParse(edge.Attributes.GetUserString(SourceRootKey),out var rootId) ||
        doc.Objects.FindId(rootId) is not {IsDeleted:false,Geometry:Curve} root ||
        root.Attributes.GetUserString(ProfileRootKey)!="1" ||
        ParseProfile(root.Attributes.GetUserString(ProfileKey)) is not {} profile ||
        !IsSavedZeroProfile(profile,edge.Id,rootId))continue;

      var memberIds=profile.SourceDirections!.Keys.ToHashSet();
      var sources=memberIds.Select(doc.Objects.FindId).OfType<RhinoObject>().ToArray();
      if(sources.Length!=memberIds.Count || sources.Any(source=>source.IsDeleted || source.Geometry is not Curve ||
        !IsFinishedCut(source) || source.Attributes.GetUserString(OwnerKey)!=null ||
        source.Attributes.GetUserString(SourceOwnerKey)!=owner ||
        !Guid.TryParse(source.Attributes.GetUserString(SourceRootKey),out var savedRoot) || savedRoot!=rootId))continue;
      // A saved zero-width profile has no offset objects. Do not adopt another part's profile or a detached offset.
      if((outputs?[owner]??FindSeamOutputs(doc,owner)).Any(output=>!output.IsDeleted &&
        output.Attributes.GetUserString(StampKey) is {} stamp && memberIds.Overlaps(ReadSourceIds(stamp))))continue;

      batches.Add(new(owner,BoundaryIdentity(sources).Stamp,null,[]));
      linked.UnionWith(memberIds);
    }
    yield return batches.ToArray();
  }

  private static bool IsSavedZeroProfile(AllowanceProfile profile,Guid picked,Guid root) =>
    profile.SourceDirections is {} sources && sources.ContainsKey(root) && sources.ContainsKey(picked) &&
    profile.Distances.All(width=>width==0);

  private static Result RunSeamEditor(RhinoDoc doc,RunMode mode,RhinoObject[] initial)
  {
    bool applied=false;
    var picks=initial;
    while(true)
    {
      if(picks.Length==0)
      {
        doc.Objects.UnselectAll();
        using var getter=new GetObject();
        getter.SetCommandPrompt("Edit seams: select finished or allowance curves. Enter when done");
        getter.GeometryFilter=ObjectType.Curve;
        getter.GroupSelect=false;
        getter.SubObjectSelect=false;
        getter.SetCustomGeometryFilter((obj,_,_)=>IsSeamEditCandidate(obj));
        getter.AcceptNothing(true);
        if(getter.GetMultiple(1,0)!=GetResult.Object)
          return applied||getter.Result()==GetResult.Nothing?Result.Success:getter.CommandResult();
        picks=Enumerable.Range(0,getter.ObjectCount).Select(i=>getter.Object(i).Object()).OfType<RhinoObject>().ToArray();
      }
      try
      {
        if(RestoreTranslatedCopyLinks(doc,picks))
          picks=picks.Select(obj=>doc.Objects.FindId(obj.Id)).OfType<RhinoObject>().ToArray();
        var batches=FindSeamBatches(doc,picks,true);
        if(batches.Length==0){RhinoApp.WriteLine("vSeam: No linked allowance found for the selected curves.");continue;}
        using var highlight=new PreviewDisplay.ObjectHighlighter(doc);
        doc.Objects.UnselectAll();
        highlight.SetObjects(batches.SelectMany(batch=>batch.Outputs.Concat(ReadSourceIds(batch.Stamp))).Distinct().ToArray());
        applied|=EditSeamBatches(doc,mode,batches,picks.Select(obj=>obj.Id).ToHashSet());
      }
      catch(Exception ex){ReportSeamFailure(ex);}
      finally{picks=[];doc.Objects.UnselectAll();doc.Views.Redraw();}
    }
  }

  private static bool EditSeamBatches(RhinoDoc doc,RunMode mode,SeamBatch[] batches,HashSet<Guid> picks)
  {
    var edit=UnchangedEdit;
    var outputs=batches.SelectMany(batch=>batch.Outputs).Distinct().Select(doc.Objects.FindId).OfType<RhinoObject>().ToArray();
    var widths=outputs.Where(obj=>obj.Attributes.GetUserString(RoleKey) is "edge" or "envelope" or ImportedJoinedRole)
      .Select(obj=>double.TryParse(obj.Attributes.GetUserString(DistanceKey),NumberStyles.Float,CultureInfo.InvariantCulture,out double width)?width:0)
      .Where(width=>width>0 && double.IsFinite(width)).Distinct().ToArray();
    string? action=null;
    while(true)
    {
      using var getter=new GetOption();
      getter.SetCommandPrompt($"Edit {CountText.Format(batches.Length,"seam allowance")}. Enter to apply");
      getter.AcceptNothing(true);
      int widthOption=getter.AddOption("Seam",edit.Width?.ToString("G6",CultureInfo.InvariantCulture)??
        (widths.Length==1?widths[0].ToString("G6",CultureInfo.InvariantCulture):"Varies"));
      int chamfer=getter.AddOptionList("Chamfer",["Keep","Yes","No"],edit.Chamfer is true?1:edit.Chamfer is false?2:0);
      int angle=getter.AddOption("ChamferAngle",edit.Angle?.ToString("G6",CultureInfo.InvariantCulture)??"Keep");
      int layer=getter.AddOption("Layer",edit.Layer??"Keep");
      var flip=new OptionToggle(edit.Flip,"Keep","Flip");
      getter.AddOptionToggle("FlipSide",ref flip);
      var scope=new OptionToggle(edit.WholeBoundary,"Selected","Part");
      getter.AddOptionToggle("Scope",ref scope);
      int detach=batches.Any(batch=>batch.Detached==null)?getter.AddOption("Detach"):-1;
      int reattach=batches.Any(batch=>batch.Detached!=null)?getter.AddOption("Reattach"):-1;
      int remove=getter.AddOption("Remove");
      int reselect=getter.AddOption("Reselect");
      var result=getter.Get();
      if(result==GetResult.Nothing)break;
      if(result!=GetResult.Option)return false;
      var option=getter.Option()!;
      if(option.Index==reselect)return false;
      edit=edit with {Flip=flip.CurrentValue,WholeBoundary=scope.CurrentValue};
      if(option.Index==detach){action="Detach";break;}
      if(option.Index==reattach){action="Reattach";break;}
      if(option.Index==remove){action="Remove";break;}
      if(option.Index==widthOption)
      {
        using var number=new GetNumber();
        number.SetCommandPrompt("New positive allowance width");
        number.SetDefaultNumber(edit.Width??(widths.Length==1?widths[0]:_settings.Allowance>0?_settings.Allowance:Defaults.Allowance));
        number.SetLowerLimit(0,true);
        if(number.Get()==GetResult.Number && double.IsFinite(number.Number()))edit=edit with {Width=number.Number()};
      }
      if(option.Index==chamfer)edit=edit with {Chamfer=option.CurrentListOptionIndex switch {1=>true,2=>false,_=>null}};
      if(option.Index==angle)
      {
        using var number=new GetNumber();
        number.SetCommandPrompt("New chamfer angle");
        number.SetDefaultNumber(edit.Angle??_settings.ChamferAngle);
        number.SetLowerLimit(0,false);
        number.SetUpperLimit(180,false);
        if(number.Get()==GetResult.Number && double.IsFinite(number.Number()))edit=edit with {Angle=number.Number()};
      }
      if(option.Index==layer && LayerSelector.TrySelect(doc,edit.Layer??_settings.Layer,DuplicateCommandSupport.CurrentLayerOption,
        "Seam output layer",mode,allowNewLayer:true,out var pickedLayer))edit=edit with {Layer=pickedLayer};
    }
    if(action==null && (edit with {WholeBoundary=false})==UnchangedEdit)return false;
    int changed=ApplySeamBatchEdits(doc,batches,edit,action??"Apply",picks,ReportSeamFailure);
    if(changed>0)RhinoApp.WriteLine($"vSeam: {(action=="Detach"?"Detached":action=="Reattach"?"Reattached":action=="Remove"?"Removed":"Updated")} {CountText.Format(changed,"seam allowance")}.");
    else RhinoApp.WriteLine("vSeam: No allowances changed.");
    return changed>0;
  }

  private static int ApplySeamBatchEdits(RhinoDoc doc,SeamBatch[] batches,EditOptions edit,string action,
    HashSet<Guid> picks,Action<Exception> onError)
  {
    int changed=0;
    foreach(var batch in batches)
    {
      try
      {
        switch(action)
        {
          case "Detach" when batch.Detached==null: DetachSeam(doc,batch); changed++; break;
          case "Remove":
            if(batch.Outputs.Length==0 || batch.Detached!=null || edit.WholeBoundary ||
              ReadSourceIds(batch.Stamp).Any(id=>doc.Objects.FindId(id) is not {IsDeleted:false}))
            {RemoveSeam(doc,batch);changed++;}
            else if(RebuildSeam(doc,batch,UnchangedEdit with {Width=0},false,picks))changed++;
            break;
          case "Reattach" when batch.Detached!=null:
          case "Apply" when batch.Detached==null:
            if(RebuildSeam(doc,batch,edit,false,picks,keepZeroAsCut:action=="Apply"&&edit.Width==0))changed++;
            break;
        }
      }
      catch(Exception ex){onError(ex);}
    }
    return changed;
  }

  private sealed record SeamSelectionState(int Available,int Attached,int Detached,bool Open,double? Width,
    bool? Chamfer,double? Angle,string? Layer,bool CanFlip);
  private sealed record SeamSelectionResult(int Changed,string Message);

  private static RhinoObject[] PanelCurves(RhinoDoc doc,Guid[] ids) => ids.Distinct().Select(doc.Objects.FindId)
    .OfType<RhinoObject>().Where(obj=>IsSeamEditCandidate(obj)||IsBoundarySource(obj)).ToArray();

  private static RhinoObject[] UnlinkedCurves(RhinoObject[] selection,SeamBatch[] batches)
  {
    var linked=batches.SelectMany(batch=>ReadSourceIds(batch.Stamp)).ToHashSet();
    return selection.Where(obj=>IsBoundarySource(obj) && !obj.IsReference && !obj.IsLocked && !linked.Contains(obj.Id)).ToArray();
  }

  private static double[]? SelectedSourceWidths(AllowanceProfile? profile,Guid[] sources)
  {
    if(profile?.EdgeSources is not {} keys || keys.Length!=profile.Distances.Length || sources.Length==0)return null;
    var widths=new List<double>();
    foreach(var id in sources)
    {
      string key=id.ToString("N");
      var matched=keys.Select((source,index)=>(source,index)).Where(item=>item.source==key ||
        item.source.StartsWith(key+":",StringComparison.Ordinal)).Select(item=>profile.Distances[item.index]).ToArray();
      if(matched.Length==0)return null;
      widths.AddRange(matched);
    }
    return widths.ToArray();
  }

  /// <summary>Read the selected curves' seam settings for the Properties+ Seam panel.</summary>
  public static string GetSeamSelection(RhinoDoc doc,Guid[] ids)
    =>GetSeamSelectionSteps(doc,ids).Last()!;

  /// <summary>Read on the Rhino thread. Nulls are pause points; the last step is the complete panel state.</summary>
  public static IEnumerable<string?> GetSeamSelectionSteps(RhinoDoc doc,Guid[] ids)
  {
    var selection=PanelCurves(doc,ids);
    yield return null;
    SeamBatch[] batches=[];
    foreach(var step in PanelSeamBatchSteps(doc,selection))
      if(step==null)yield return null;else batches=step;
    var unlinked=UnlinkedCurves(selection,batches);
    var saved=new List<AllowanceProfile>();
    var selectedWidths=new List<double>();
    bool sourceSelection=selection.Length>0 && unlinked.Length==0 && selection.All(obj=>obj.Attributes.GetUserString(OwnerKey)==null);
    var selectedIds=selection.Select(obj=>obj.Id).ToHashSet();
    bool canFlip=false;
    var outputs=batches.SelectMany(batch=>batch.Outputs).Distinct().Select(doc.Objects.FindId).OfType<RhinoObject>().ToArray();
    foreach(var batch in batches)
    {
      yield return null;
      var sourceIds=ReadSourceIds(batch.Stamp);
      var profile=batch.Detached==null?GetSourceProfile(sourceIds.Select(doc.Objects.FindId).OfType<RhinoObject>()):
        ParseProfile(doc.Objects.FindId(batch.Outputs[0])?.Attributes.GetUserString(DetachedProfileKey));
      if(sourceSelection)
      {
        var widthsForSources=SelectedSourceWidths(profile,sourceIds.Where(selectedIds.Contains).ToArray());
        if(widthsForSources==null)sourceSelection=false;
        else selectedWidths.AddRange(widthsForSources);
      }
      if(profile!=null)saved.Add(profile);
      if(batch.Detached==null && batch.Outputs.Length>0 && profile?.Open==true)canFlip=true;
    }
    var settings=batches.Length==0?ReadPanelDefaults():Defaults;
    double defaultWidth=settings.Allowance>0?settings.Allowance:Defaults.Allowance;
    var widths=(sourceSelection && selectedWidths.Count>0?selectedWidths:outputs.Where(obj=>obj.Attributes.GetUserString(RoleKey) is "edge" or "envelope" or ImportedJoinedRole)
      .Select(obj=>double.TryParse(obj.Attributes.GetUserString(DistanceKey),NumberStyles.Float,CultureInfo.InvariantCulture,out double width)?width:0)
      .Where(width=>width>0)).Distinct().ToArray();
    bool hasZero=selection.Any(IsFinishedCut),onlyZero=hasZero&&selection.All(IsFinishedCut);
    double? width=onlyZero?0:hasZero?null:batches.Length==0?defaultWidth:widths.Length==1?widths[0]:null;
    var chamfer=saved.Select(profile=>profile.Chamfer??Defaults.Chamfer).Distinct().ToArray();
    var angles=saved.Select(profile=>profile.ChamferAngle??Defaults.ChamferAngle).Distinct().ToArray();
    var layers=outputs.Concat(batches.Where(batch=>batch.Outputs.Length==0).SelectMany(batch=>ReadSourceIds(batch.Stamp))
      .Select(doc.Objects.FindId).OfType<RhinoObject>()).Select(obj=>doc.Layers[obj.Attributes.LayerIndex].FullPath).Distinct().ToArray();
    yield return System.Text.Json.JsonSerializer.Serialize(new SeamSelectionState(unlinked.Length,batches.Count(batch=>batch.Detached==null),
      batches.Count(batch=>batch.Detached!=null),saved.Any(profile=>profile.Open==true)||unlinked.Any(obj=>obj.Geometry is Curve {IsClosed:false}),
      width,
      batches.Length==0?settings.Chamfer:chamfer.Length==1?chamfer[0]:null,
      batches.Length==0?settings.ChamferAngle:angles.Length==1?angles[0]:null,
      batches.Length==0?settings.Layer:layers.Length==1?layers[0]:null,canFlip));
  }

  /// <summary>Choose a seam layer through the same vTools picker used by the command.</summary>
  public static string? PickSeamOutputLayer(RhinoDoc doc,string current)
    => LayerSelector.TrySelect(doc,string.IsNullOrEmpty(current)?Defaults.Layer:current,DuplicateCommandSupport.CurrentLayerOption,
      "Seam output layer",RunMode.Interactive,allowNewLayer:true,out var selected)?selected:null;

  /// <summary>Apply Properties+ edits using vSeam's normal planner and transactional edit actions.</summary>
  public static string ApplySeamSelection(RhinoDoc doc,Guid[] ids,string action,string options)
  {
    string ResultJson(int changed,string message) => System.Text.Json.JsonSerializer.Serialize(new SeamSelectionResult(changed,message));
    if(doc.InCommand(false)!=0)return ResultJson(0,"Finish the active Rhino command first.");
    EditOptions edit;
    try{edit=System.Text.Json.JsonSerializer.Deserialize<EditOptions>(options)??UnchangedEdit;}
    catch(System.Text.Json.JsonException){return ResultJson(0,"Invalid seam settings.");}
    if(edit.Width is double width && (!double.IsFinite(width)||width<0||width==0&&action!="Apply") ||
      edit.Angle is double angle && (!double.IsFinite(angle)||angle<0||angle>180))
      return ResultJson(0,action=="Apply"?"Enter a nonnegative width and an angle from 0 through 180.":
        "Enter a positive width and an angle from 0 through 180.");
    if(action is not ("Enable" or "Apply" or "Detach" or "Reattach" or "Remove"))return ResultJson(0,"Unknown seam action.");
    if(action=="Apply" && (edit with {WholeBoundary=false})==UnchangedEdit)return ResultJson(0,"No settings changed.");
    var selection=PanelCurves(doc,ids);
    var batches=PanelSeamBatchSteps(doc,selection).Last()!;
    var skipped=new List<string>();
    void OnError(Exception ex){skipped.Add(ex.Message);Log.Write(Section,$"Seam properties edit rejected: {ex}");}
    int changed=0;
    uint undo=doc.UndoRecordingEnabled?doc.BeginUndoRecord("Edit seam allowances"):0;
    try
    {
      if(action=="Enable")
      {
        var preferred=ReadPanelDefaults();
        var settings=preferred with {Type=SeamType.Part,Allowance=edit.Width??(preferred.Allowance>0?preferred.Allowance:Defaults.Allowance),
          Layer=edit.Layer??preferred.Layer,Chamfer=edit.Chamfer??preferred.Chamfer,ChamferAngle=edit.Angle??preferred.ChamferAngle};
        foreach(var obj in UnlinkedCurves(selection,batches))
        {
          try
          {
            var curve=(Curve)obj.Geometry;
            using var part=CaptureOutline(doc,curve.DuplicateCurve(),[obj],curve.PointAtStart);
            part.OffsetSide=edit.Flip?-DefaultOpenSide:DefaultOpenSide;
            using var existing=new Existing(part.Edges.Count);
            using var plan=BuildPlan(part,existing,settings,doc.ModelAbsoluteTolerance);
            if(Commit(doc,part,existing,plan,options:settings))changed++;
            else skipped.Add("Could not apply an allowance. See Rhino's command history.");
          }
          catch(Exception ex){OnError(ex);}
        }
      }
      else changed=ApplySeamBatchEdits(doc,batches,edit,action,selection.Select(obj=>obj.Id).ToHashSet(),OnError);
    }
    finally
    {
      if(undo!=0)doc.EndUndoRecord(undo);
      if(changed>0)doc.Views.Redraw();
    }
    string summary=changed>0?$"{CountText.Format(changed,"allowance")} changed.":"No allowances changed.";
    return ResultJson(changed,skipped.Count==0?summary:$"{summary} {skipped[0]}");
  }

  private static void RemoveSeam(RhinoDoc doc,SeamBatch batch)
  {
    var outputs=EditableOutputs(doc,batch);
    using var rollback=new SeamChanges(doc);
    if(batch.Detached==null)
      foreach(var id in ReadSourceIds(batch.Stamp))
      {
        if(doc.Objects.FindId(id) is not {IsDeleted:false} source ||
          source.Attributes.GetUserString(SourceOwnerKey)!=batch.Owner)continue;
        using var attributes=source.Attributes.Duplicate();
        attributes.SetUserString(ProfileKey,null);
        attributes.SetUserString(ProfileRootKey,null);
        rollback.SetAttributes(id,attributes);
      }
    foreach(var output in outputs)rollback.Delete(output);
    rollback.Complete();
  }

  private static void ReportSeamFailure(Exception ex)
  {
    Log.Write(Section,$"Seam edit/update rejected: {ex}");
    RhinoApp.WriteLine($"vSeam: {ex.Message} The previous allowance was kept.");
  }

  private static RhinoObject[] EditableOutputs(RhinoDoc doc,SeamBatch batch)
  {
    var outputs=batch.Outputs.Select(doc.Objects.FindId).ToArray();
    if(outputs.Any(obj=>obj is not {IsDeleted:false,IsLocked:false,IsReference:false,Geometry:Curve} ||
      obj.Attributes.GetUserString(StampKey)!=batch.Stamp || obj.Attributes.GetUserString(DetachedKey)!=batch.Detached))
      throw new InvalidOperationException("An allowance is unavailable, locked or referenced.");
    if(outputs.Where(obj=>obj!.Attributes.GetUserString(RoleKey) is "edge" or "envelope")
      .GroupBy(obj=>(obj!.Attributes.GetUserString(RoleKey),obj.Attributes.GetUserString(EdgeKey))).Any(group=>group.Skip(1).Any()))
      throw new InvalidOperationException("Duplicate allowance curves share the same source edge.");
    return outputs.Cast<RhinoObject>().ToArray();
  }

  private static void DetachSeam(RhinoDoc doc,SeamBatch batch)
  {
    var sources=BatchSources(doc,batch);
    var outputs=EditableOutputs(doc,batch);
    if(outputs.Length==0)throw new InvalidOperationException("This seam has zero width and no offset to detach.");
    string key=Guid.NewGuid().ToString("N");
    string? profile=ProfileRoot(sources)?.Attributes.GetUserString(ProfileKey);
    var sourceGroups=sources.SelectMany(obj=>obj.Attributes.GetGroupList()??[]).ToHashSet();
    using var rollback=new SeamChanges(doc);
    foreach(var output in outputs)
    {
      using var attributes=output.Attributes.Duplicate();
      attributes.SetUserString(DetachedKey,key);
      attributes.SetUserString(DetachedProfileKey,profile);
      attributes.SetUserString(DetachedObjectKey,output.Id.ToString("N"));
      foreach(int group in (attributes.GetGroupList()??[]).Where(sourceGroups.Contains))attributes.RemoveFromGroup(group);
      rollback.SetAttributes(output.Id,attributes);
    }
    rollback.Complete();
  }

  private static bool RebuildSeam(RhinoDoc doc,SeamBatch batch,EditOptions edit,bool automatic,HashSet<Guid>? picks=null,
    IReadOnlyDictionary<Guid,Curve>? previousSources=null,bool keepZeroAsCut=false)
  {
    var sources=BatchSources(doc,batch);
    var root=ProfileRoot(sources)??sources[0];
    var outputs=EditableOutputs(doc,batch);
    bool sourceOnly=outputs.Length==0;
    if(sourceOnly && (edit.Width is not >0 || picks==null || edit.WholeBoundary && sources.Length>1))
      throw new InvalidOperationException("Select the zero-width edge, turn off Whole part, and enter a positive width.");
    bool splitEnvelope=outputs.Length==1&&outputs[0].Attributes.GetUserString(SplitEnvelopeKey)=="1";
    bool changed=BoundaryIdentity(sources).Stamp!=batch.Stamp;
    if(automatic && !changed)return false;
    if(batch.Detached!=null && FindSeamBatches(doc,sources).Length>0)
      throw new InvalidOperationException("The source already has an attached allowance. Detach it before reattaching another.");
    if(sources.Any(obj=>obj.IsLocked||obj.IsReference))
      throw new InvalidOperationException("A source curve is locked or referenced.");
    double tolerance=doc.ModelAbsoluteTolerance;
    var profile=ParseProfile(batch.Detached==null?root.Attributes.GetUserString(ProfileKey):
      outputs[0].Attributes.GetUserString(DetachedProfileKey));
    double joinFactor=double.IsFinite(JoinToleranceFactor)&&JoinToleranceFactor>0?JoinToleranceFactor:BoundaryJoinToleranceFactor;
    var curves=sources.Select(obj=>(Curve)obj.Geometry).ToArray();
    int[] sourceChains=[0];
    var chain=curves.Length==1?[curves[0].DuplicateCurve()]:
      Curve.JoinCurves(curves,tolerance*joinFactor,false,out sourceChains);
    if(splitEnvelope&&(chain.Length!=1||!chain[0].IsClosed))
    {
      foreach(var curve in chain)curve.Dispose();
      var finished=SplitPanelFinishedOutline(sources,null,tolerance);
      if(finished==null)throw new InvalidOperationException("The split panel's sew lines no longer form a closed boundary; the cutting perimeter was kept.");
      chain=[finished];
    }
    if(chain.Length!=1)
    {
      try
      {
        if(chain.Length<2 || !automatic || profile==null || sourceChains.Length!=sources.Length ||
          sourceChains.Any(index=>index<0||index>=chain.Length) || sourceChains.Distinct().Count()!=chain.Length)
          throw new InvalidOperationException("The sources no longer form a single boundary.");
        RebuildSeparatedSeam(doc,sources,outputs,profile,chain,sourceChains,tolerance*joinFactor,previousSources);
        return true;
      }
      finally { foreach(var curve in chain)curve.Dispose(); }
    }
    using var part=CaptureOutline(doc,chain[0],sources.ToList(),chain[0].PointAtStart,profile?.OpenPlaneNormal);
    part.CapStart=profile?.CapStart??DefaultOpenCap;
    part.CapEnd=profile?.CapEnd??DefaultOpenCap;
    if(part.Sources.Length!=sources.Length || part.Owner!=batch.Owner)
      throw new InvalidOperationException("The source curves no longer identify this allowance unambiguously.");
    if(!part.Outline.IsClosed)
    {
      int side=profile?.Side is int saved && saved is 1 or -1?saved:
        changed?0:InferOpenSide(part,outputs.Select(obj=>(Curve)obj.Geometry),tolerance);
      if(side==0)throw new InvalidOperationException("The saved allowance side is unknown. Choose a side in Part mode.");
      part.OffsetSide=edit.Flip?-side:side;
    }
    else if(edit==new EditOptions(Flip:true) && batch.Detached==null)return false;
    using var existing=new Existing(part.Edges.Count){OpenSide=part.OffsetSide};
    if(profile==null || !MapProfile(doc,part,root,profile,existing.Distances,changed,out _))
      throw new InvalidOperationException("The saved edge widths cannot be matched safely. Rebuild in Part mode.");
    var previousWidths=existing.Distances.ToArray();
    var recovered=!sourceOnly && batch.Detached==null && !automatic && !changed && part.Outline.IsClosed
      ? FindUnlinkedGeneratedAllowances(doc,part,existing.Distances,outputs[0].Attributes.LayerIndex) : [];
    WidthConversions conversions=new([],[]);
    if(edit.Width is double width)
    {
      bool whole=edit.WholeBoundary&&!sourceOnly;
      var affected=whole||picks==null?null:SelectedSeamEdges(part,sources,outputs,picks,tolerance,changed);
      if(affected?.Count==0)throw new InvalidOperationException("Pick an allowance edge or finished curve to change its width, or use Part scope.");
      if(keepZeroAsCut && affected==null && !edit.WholeBoundary && sources.Count(source=>!IsFinishedCut(source))>1)
        throw new InvalidOperationException("Select the finished edge to set its width to zero, or use Part scope for the entire part.");
      conversions=SetEditWidths(part.Edges,sources,existing.Distances,affected,whole?null:picks,width,tolerance,keepZeroAsCut);
    }
    var settings=Defaults with {Type=SeamType.Edge,Chamfer=edit.Chamfer??profile.Chamfer??Defaults.Chamfer,
      ChamferAngle=edit.Angle??profile.ChamferAngle??Defaults.ChamferAngle};
    part.SelectedEdges=[];
    using var plan=BuildPlan(part,existing,settings,tolerance);
    bool hasAllowance=existing.Distances.Any(distance=>distance>0);
    if(!hasAllowance && edit.Width==0 && !keepZeroAsCut)
    {RemoveSeam(doc,batch);return true;}
    if(hasAllowance && !plan.Pieces.Any(piece=>piece.Allowance>0))throw new InvalidOperationException("No valid allowance could be rebuilt.");
    int layer=edit.Layer==null?-1:LayerSelector.IsCurrentLayerValue(edit.Layer,DuplicateCommandSupport.CurrentLayerOption)
      ?doc.Layers.CurrentLayerIndex:UzipCommon.EnsureLayer(doc,edit.Layer,NewCutLayerColor);
    if(edit.Layer!=null && layer<0)throw new InvalidOperationException("Cannot create the seam output layer.");
    var layerSources=sourceOnly?sources.Where(source=>conversions.ToSew.Contains(source.Id)):outputs.AsEnumerable();
    var outputLayers=layerSources.Select(obj=>obj.Attributes.LayerIndex).Distinct().Take(2).ToArray();
    if(layer<0 && outputLayers.Length>1)
      throw new InvalidOperationException("The allowance uses multiple layers. Choose one output layer to rebuild it.");
    int cuttingLayer=layer>=0?layer:outputLayers.FirstOrDefault(root.Attributes.LayerIndex);

    var pieces=plan.Pieces.Where(piece=>piece.Allowance>0).ToArray();
    Curve[] joined=[];
    if(splitEnvelope && hasAllowance)
    {
      var zeroEdges=part.Edges.Where((_,i)=>existing.Distances[i]==0&&!plan.Pieces.Any(piece=>piece.Role=="edge"&&piece.Edge==i));
      joined=Curve.JoinCurves(plan.Pieces.Select(piece=>piece.Curve).Concat(zeroEdges),tolerance);
      if(joined.Length!=1||!joined[0].IsClosed)
      {
        foreach(var curve in joined)curve.Dispose();
        throw new InvalidOperationException("The split panel's cut must remain a single closed outline; the previous outline was kept.");
      }
      pieces=[new Piece(joined[0],"envelope",0,pieces.Max(piece=>piece.Allowance))];
    }
    else if(pieces.Length>0 && outputs.Length==1 && outputs[0].Attributes.GetUserString(RoleKey) is "envelope" or ImportedJoinedRole)
    {
      joined=Curve.JoinCurves(pieces.Select(piece=>piece.Curve),tolerance);
      if(joined.Length==1)pieces=[new Piece(joined[0],joined[0].IsClosed?"envelope":ImportedJoinedRole,0,pieces.Max(piece=>piece.Allowance))];
    }
    try
    {
      bool zeroInEnvelope=splitEnvelope&&hasAllowance;
      var newCutSources=zeroInEnvelope?new HashSet<Guid>():conversions.ToCut.Values.ToHashSet();
      bool facing=sources.Any(obj=>obj.Attributes.GetUserString(FacingInsetKey)=="1") ||
        sources.Any(IsFinishedCut) && sources.All(obj=>obj.Attributes.GetUserString(vFacing.FacingPartKey)==bool.TrueString);
      if(part.Outline.IsClosed && !zeroInEnvelope && (facing||keepZeroAsCut||sourceOnly))
      {
        var zeroEdges=sources.Where(obj=>newCutSources.Contains(obj.Id)||IsFinishedCut(obj)&&!conversions.ToSew.Contains(obj.Id)).ToArray();
        var perimeter=JoinSeamSources(pieces.Select(piece=>piece.Curve).Concat(zeroEdges.Select(obj=>(Curve)obj.Geometry)),tolerance);
        try
        {
          if((zeroEdges.Length>0 && pieces.Any(piece=>piece.Curve.IsClosed)) || perimeter is not [{IsClosed:true} outline] ||
            FindFinishedCrossings(outline,tolerance).Length>0)
            throw new InvalidOperationException("The new allowance and zero-width edges do not form a closed cut boundary.");
        }
        finally{foreach(var curve in perimeter)curve.Dispose();}
      }
      var previous=outputs.ToLookup(obj=>(obj.Attributes.GetUserString(RoleKey),obj.Attributes.GetUserString(EdgeKey)));
      var used=new HashSet<Guid>();
      using var rollback=new SeamChanges(doc);
      using var notches=new AllowanceNotchTracking(doc,part,edit.Width is >0||keepZeroAsCut?outputs:[],previousWidths);
      var replacementCuts=new List<AllowanceResult>();
      foreach(var piece in pieces)
      {
        var original=outputs.Length==1 && pieces.Length==1?outputs[0]:
          previous[(piece.Role,piece.Edge.ToString(CultureInfo.InvariantCulture))].FirstOrDefault(obj=>!used.Contains(obj.Id));
        using var attributes=sourceOnly?new ObjectAttributes():(original??outputs[0]).Attributes.Duplicate();
        attributes.LayerIndex=cuttingLayer;
        if(batch.Detached!=null || sourceOnly)
          foreach(int group in part.Groups)attributes.AddToGroup(group);
        string? name=sourceOnly?AllowanceObjectName:attributes.Name;
        var colorSource=attributes.ColorSource;
        SetAllowanceAttributes(attributes,piece.Curve,part.Owner,part.Stamp,piece.Role,piece.Edge,piece.Allowance);
        attributes.Name=name;
        attributes.ColorSource=colorSource;
        attributes.SetUserString(DetachedKey,null);
        attributes.SetUserString(DetachedProfileKey,null);
        attributes.SetUserString(DetachedObjectKey,null);
        var id=original?.Id??rollback.Add(piece.Curve,attributes);
        replacementCuts.Add(new(id,piece));
        if(original!=null)
        {
          used.Add(id);
          if(!GeometryBase.GeometryEquals(original.Geometry,piece.Curve))rollback.Replace(id,piece.Curve);
          rollback.SetAttributes(id,attributes);
        }
      }
      foreach(var (edgeIndex,id) in conversions.ToCut)
        replacementCuts.Add(new(id,new Piece(part.Edges[edgeIndex],"edge",edgeIndex,0)));
      notches.Apply(doc,replacementCuts,rollback,plan.Allowances);
      string serialized=SerializeProfile(doc,part,root,existing.Distances,settings,part.OffsetSide);
      string finishedLayer=FinishedLayerName;
      if(conversions.ToSew.Count>0 && sources.Where(source=>!IsFinishedCut(source)).Select(source=>source.Attributes.LayerIndex)
        .Distinct().Take(2).ToArray() is [var index])finishedLayer=doc.Layers[index].FullPath;
      foreach(var source in sources)
      {
        using var attributes=source.Attributes.Duplicate();
        if(conversions.ToSew.Contains(source.Id))RestoreFinishedEdge(doc,attributes,finishedLayer);
        else if(newCutSources.Contains(source.Id))UseFinishedEdgeForCut(doc,attributes,cuttingLayer);
        attributes.SetUserString(ProfileKey,serialized);
        attributes.SetUserString(ProfileRootKey,source.Id==root.Id?"1":null);
        rollback.SetAttributes(source.Id,attributes);
      }
      foreach(var output in outputs.Where(obj=>!used.Contains(obj.Id)))rollback.Delete(output);
      foreach(var unlinked in recovered)rollback.Delete(unlinked);
      rollback.Complete();
      return true;
    }
    finally{foreach(var curve in joined)curve.Dispose();}
  }

  private sealed record WidthConversions(HashSet<Guid> ToSew,Dictionary<int,Guid> ToCut);

  private static WidthConversions SetEditWidths(IReadOnlyList<Curve> edges,RhinoObject[] sources,double[] distances,
    HashSet<int>? affected,HashSet<Guid>? picks,double width,double tolerance,bool keepZeroAsCut)
  {
    var convertedSources=new HashSet<Guid>();
    var convertedEdges=new HashSet<int>();
    if(width>0 && picks!=null)
      foreach(var source in sources.Where(obj=>picks.Contains(obj.Id)&&IsFinishedCut(obj)))
      {
        var sections=Enumerable.Range(0,edges.Count).Where(i=>OnBoundary(edges[i],(Curve)source.Geometry,tolerance)).ToArray();
        if(sections.Length==0 || sections.Any(i=>distances[i]!=0 || affected!=null&&!affected.Contains(i)))
          throw new InvalidOperationException("The selected zero-width edge could not be matched to a complete finished section.");
        convertedSources.Add(source.Id);
        convertedEdges.UnionWith(sections);
      }
    if(affected!=null && !affected.Any(i=>distances[i]>0) && convertedEdges.Count==0)
      throw new InvalidOperationException("The selected edge has zero allowance; pick an existing allowance or enter a positive width.");
    var toCut=new Dictionary<int,Guid>();
    if(keepZeroAsCut)
    {
      var zeroed=Enumerable.Range(0,distances.Length).Where(i=>distances[i]>0 && (affected==null||affected.Contains(i))).ToHashSet();
      foreach(var source in sources.Where(obj=>!IsFinishedCut(obj)))
      {
        var sections=Enumerable.Range(0,edges.Count).Where(i=>OnBoundary(edges[i],(Curve)source.Geometry,tolerance)).ToArray();
        var changed=sections.Where(zeroed.Contains).ToArray();
        if(changed.Length==0)continue;
        if(sections.Any(i=>distances[i]>0&&!zeroed.Contains(i)) || changed.Any(toCut.ContainsKey))
          throw new InvalidOperationException("Select the complete finished curve to set its width to zero.");
        foreach(int index in changed)toCut.Add(index,source.Id);
      }
      if(toCut.Count!=zeroed.Count)
        throw new InvalidOperationException("The zero-width edges could not be matched to their finished curves.");
    }
    for(int i=0;i<distances.Length;i++)
      if(convertedEdges.Contains(i) || distances[i]>0 && (affected==null||affected.Contains(i)))distances[i]=width;
    return new(convertedSources,toCut);
  }

  private static void RebuildSeparatedSeam(RhinoDoc doc,RhinoObject[] sources,RhinoObject[] outputs,
    AllowanceProfile profile,Curve[] chains,int[] sourceChains,double joinTolerance,
    IReadOnlyDictionary<Guid,Curve>? previousSources)
  {
    if(outputs.Select(obj=>obj.Attributes.LayerIndex).Distinct().Skip(1).Any())
      throw new InvalidOperationException("The allowance uses several output layers. Set one layer in Edit before moving sources apart.");
    var settings=Defaults with { Type=SeamType.Edge, Chamfer=profile.Chamfer??Defaults.Chamfer,
      ChamferAngle=profile.ChamferAngle??Defaults.ChamferAngle };
    var directions=profile.SourceDirections;
    var normal=profile.OpenPlaneNormal;
    int side=profile.Open==false?DefaultOpenSide:profile.Side.GetValueOrDefault();
    if(directions==null || normal is not {Length:3} || sources.Any(source=>directions.GetValueOrDefault(source.Id) is not (1 or -1)))
    {
      var previous=sources.Select(obj=>previousSources?.GetValueOrDefault(obj.Id)??(Curve)obj.Geometry).ToArray();
      var oldChains=JoinSeamSources(previous,joinTolerance);
      try
      {
        if(oldChains.Length==1)
        {
          var outline=oldChains[0];
          int anchor=Array.IndexOf(sources,sources.MinBy(obj=>obj.Id)!);
          var plane=OrientOutline(doc,outline,previous[anchor],normal);
          normal=[plane.Normal.X,plane.Normal.Y,plane.Normal.Z];
          directions=sources.Select((source,i)=>(source.Id,Sign:DirectionOnOutline(previous[i],outline,joinTolerance)))
            .ToDictionary(item=>item.Id,item=>item.Sign);
          if(outline.IsClosed)side=DefaultOpenSide;
        }
      }
      finally { foreach(var curve in oldChains)curve.Dispose(); }
    }

    double tolerance=doc.ModelAbsoluteTolerance;
    using var rollback=new SeamChanges(doc);
    for(int i=0;i<chains.Length;i++)
    {
      var members=sources.Where((_,index)=>sourceChains[index]==i).ToList();
      using var part=CaptureOutline(doc,chains[i].DuplicateCurve(),members,chains[i].PointAtStart,normal);
      if(part.Sources.Length!=members.Count)
        throw new InvalidOperationException("Could not identify the sources of a separated boundary.");
      var keys=ProfileEdgeSources(part,members,0,tolerance);
      if(!MapSeparatedWidths(profile,keys,out var distances))
        throw new InvalidOperationException("Could not match the saved widths to the separated curves.");
      var root=members.MinBy(obj=>obj.Id)!;
      if(!part.Outline.IsClosed && distances.Any(width=>width>0))
      {
        int oldDirection=directions?.GetValueOrDefault(root.Id)??0;
        int newDirection=DirectionOnOutline((Curve)root.Geometry,part.Outline,joinTolerance);
        if(oldDirection==0 || newDirection==0 || side is not (1 or -1) || normal is not {Length:3})
          throw new InvalidOperationException("The previous allowance side is unknown. Reconnect the source curves before moving them apart.");
        var previousNormal=new Vector3d(normal[0],normal[1],normal[2]);
        part.OffsetSide=side*oldDirection*newDirection*(previousNormal*part.Plane.Normal<0?-1:1);
      }
      StageSeamComponent(doc,rollback,part,members,root,distances,settings,outputs[0]);
    }
    foreach(var output in outputs)rollback.Delete(output);
    rollback.Complete();
  }

  private static bool MapSeparatedWidths(AllowanceProfile profile,string[] edgeSources,out double[] distances)
  {
    distances=new double[edgeSources.Length];
    if(profile.Distances.All(width=>width==profile.Distances[0]))
    {
      Array.Fill(distances,profile.Distances[0]);
      return true;
    }
    if(profile.EdgeSources is not { } keys || keys.Length!=profile.Distances.Length)return false;
    var widths=keys.Zip(profile.Distances).Where(item=>!string.IsNullOrEmpty(item.First))
      .ToLookup(item=>item.First,item=>item.Second,StringComparer.Ordinal);
    for(int i=0;i<edgeSources.Length;i++)
    {
      var candidates=widths[edgeSources[i]].Distinct().Take(2).ToArray();
      if(candidates.Length!=1)return false;
      distances[i]=candidates[0];
    }
    return true;
  }

  private static void StageSeamComponent(RhinoDoc doc,SeamChanges changes,Part part,IEnumerable<RhinoObject> sources,
    RhinoObject root,double[] distances,SeamOptions settings,RhinoObject template,bool newSourceLineage=false,bool useCommonGroups=false,
    IReadOnlySet<Guid>? joinedSources=null)
  {
    using var existing=new Existing(part.Edges.Count){OpenSide=part.OffsetSide};
    Array.Copy(distances,existing.Distances,distances.Length);
    part.SelectedEdges=[];
    using var plan=BuildPlan(part,existing,settings,doc.ModelAbsoluteTolerance);
    string owner=SourceIdentity(part.Sources.Select(source=>source.Id));
    bool hasAllowance=plan.Pieces.Any(piece=>piece.Allowance>0);
    if(!hasAllowance && distances.Any(distance=>distance>0))
      throw new InvalidOperationException("No valid allowance could be rebuilt for a source component.");
    string? profile=hasAllowance?SerializeProfile(doc,part,root,distances,settings,part.OffsetSide,joinedSources):null;
    foreach(var source in sources)
    {
      using var attributes=source.Attributes.Duplicate();
      string lineage=source.Id.ToString("D");
      if(!hasAllowance)ClearAllowanceSource(attributes);
      else
      {
        bool joined=joinedSources?.Contains(source.Id)==true;
        LinkFinishedSource(attributes,owner,root.Id.ToString("D"),newSourceLineage||joined?lineage:attributes.GetUserString(SourceCurveKey)??lineage);
        attributes.SetUserString(ProfileKey,profile);
        attributes.SetUserString(ProfileRootKey,source.Id==root.Id?"1":null);
        if(joined)attributes.SetUserString(JoinedSectionsKey,"1");
      }
      changes.SetAttributes(source.Id,attributes);
    }
    foreach(var piece in plan.Pieces.Where(piece=>piece.Allowance>0))
    {
      using var output=template.Attributes.Duplicate();
      if(useCommonGroups)
      {
        foreach(int group in output.GetGroupList()??[])output.RemoveFromGroup(group);
        foreach(int group in part.Groups)output.AddToGroup(group);
      }
      SetAllowanceAttributes(output,piece.Curve,owner,part.Stamp,piece.Role,piece.Edge,piece.Allowance);
      output.Name=template.Attributes.Name;
      output.ColorSource=template.Attributes.ColorSource;
      changes.Add(piece.Curve,output);
    }
  }

  private static bool IsEndpointSource(RhinoObject obj) => IsBoundarySource(obj) &&
    !obj.IsHidden && !obj.IsLocked && !obj.IsReference && obj.Geometry is Curve {IsClosed:false};

  private static bool ExtendSeamBoundaries(RhinoDoc doc,IReadOnlySet<Guid> changed,ref uint undo)
  {
    if(changed.Count==0 || !changed.Select(doc.Objects.FindId).OfType<RhinoObject>().Any(IsEndpointSource) ||
      !(doc.Objects.FindByUserString(OwnerKey,"*",true,false,true,ObjectType.Curve)??[])
      .Any(obj=>!obj.IsDeleted && !IsDetached(obj)))return false;
    double joinFactor=double.IsFinite(JoinToleranceFactor)&&JoinToleranceFactor>0?JoinToleranceFactor:BoundaryJoinToleranceFactor;
    double tolerance=doc.ModelAbsoluteTolerance*joinFactor;
    var sources=doc.Objects.GetObjectList(ObjectType.Curve).Where(IsEndpointSource).ToArray();
    var endpoints=sources.SelectMany(obj=>new[]{((Curve)obj.Geometry).PointAtStart,((Curve)obj.Geometry).PointAtEnd}).ToArray();
    using var tree=new RTree();
    for(int i=0;i<endpoints.Length;i++)tree.Insert(endpoints[i],i);
    var visited=new HashSet<int>();
    bool rebuilt=false;
    for(int i=0;i<sources.Length;i++)
    {
      if(!changed.Contains(sources[i].Id) || !visited.Add(i))continue;
      var component=new List<RhinoObject>();
      var pending=new Queue<int>();
      pending.Enqueue(i);
      bool branched=false;
      while(pending.TryDequeue(out int index))
      {
        component.Add(sources[index]);
        for(int end=index*2;end<=index*2+1;end++)
        {
          int matches=0;
          tree.Search(new Sphere(endpoints[end],tolerance),(_,hit)=>
          {
            int other=hit.Id/2;
            if(other==index)return;
            matches++;
            if(visited.Add(other))pending.Enqueue(other);
          });
          if(matches>1)branched=true;
        }
      }
      if(branched || component.Count<2)continue;
      try { rebuilt|=ExtendSeamBoundary(doc,component,tolerance,ref undo); }
      catch(Exception ex){Log.Write(Section,$"Could not extend connected seam allowances: {ex}");}
    }
    return rebuilt;
  }

  private static bool ExtendSeamBoundary(RhinoDoc doc,List<RhinoObject> sources,double joinTolerance,ref uint undo)
  {
    var batches=FindSeamBatches(doc,sources);
    if(batches.Length==0)return false;
    var ids=sources.Select(source=>source.Id).ToHashSet();
    var linkedIds=batches.SelectMany(batch=>ReadSourceIds(batch.Stamp)).ToArray();
    if(linkedIds.Distinct().Count()!=linkedIds.Length || linkedIds.Any(id=>!ids.Contains(id)) ||
      batches.Length==1 && linkedIds.Length==sources.Count)return false;
    var linkedSet=linkedIds.ToHashSet();
    var extensions=sources.Where(source=>!linkedSet.Contains(source.Id)).ToArray();
    // Do not adopt an explicitly detached allowance or a copied source whose original is elsewhere.
    if(extensions.Any(source=>source.Attributes.GetUserString(SourceOwnerKey)!=null && !IsFinishedCut(source)))return false;
    var joined=JoinSeamSources(sources.OrderBy(source=>source.Id).Select(source=>(Curve)source.Geometry),joinTolerance);
    if(joined.Length!=1)
    {
      foreach(var curve in joined)curve.Dispose();
      return false;
    }
    using var part=CaptureOutline(doc,joined[0],sources,joined[0].PointAtStart);
    if(part.Sources.Length!=sources.Count)return false;

    var oldParts=new List<Part>();
    var outputs=new List<RhinoObject>();
    var widths=new List<(Curve Edge,double Width)>();
    SeamOptions? settings=null;
    int side=0;
    try
    {
      foreach(var batch in batches)
      {
        var current=BatchSources(doc,batch);
        var root=ProfileRoot(current);
        var profile=ParseProfile(root?.Attributes.GetUserString(ProfileKey));
        if(root==null || profile==null)return false;
        var previous=JoinSeamSources(current.Select(source=>(Curve)source.Geometry),joinTolerance);
        if(previous.Length!=1)
        {
          foreach(var curve in previous)curve.Dispose();
          return false;
        }
        var old=CaptureOutline(doc,previous[0],current.ToList(),previous[0].PointAtStart,profile.OpenPlaneNormal);
        oldParts.Add(old);
        if(old.Sources.Length!=current.Length)return false;
        var saved=new double[old.Edges.Count];
        if(!MapProfile(doc,old,root,profile,saved,old.Stamp!=batch.Stamp,out _))return false;
        widths.AddRange(old.Edges.Select((edge,index)=>(edge,saved[index])));
        var currentOutputs=EditableOutputs(doc,batch);
        outputs.AddRange(currentOutputs);
        var options=Defaults with {Type=SeamType.Edge,Chamfer=profile.Chamfer??Defaults.Chamfer,
          ChamferAngle=profile.ChamferAngle??Defaults.ChamferAngle};
        if(settings!=null && (settings.Chamfer!=options.Chamfer ||
          options.Chamfer && settings.ChamferAngle!=options.ChamferAngle))return false;
        settings=options;
        if(!part.Outline.IsClosed && saved.Any(width=>width>0))
        {
          var reference=(Curve)root.Geometry;
          int oldDirection=DirectionOnOutline(reference,old.Outline,joinTolerance);
          int newDirection=DirectionOnOutline(reference,part.Outline,joinTolerance);
          int oldSide=profile.Side is 1 or -1?profile.Side.Value:
            InferOpenSide(old,currentOutputs.Select(obj=>(Curve)obj.Geometry),doc.ModelAbsoluteTolerance);
          int sameNormal=old.Plane.Normal*part.Plane.Normal<0?-1:1;
          int currentSide=oldSide*oldDirection*newDirection*sameNormal;
          if(currentSide==0 || side!=0 && side!=currentSide)return false;
          side=currentSide;
        }
      }
      if(outputs.Count==0 || outputs.Select(obj=>obj.Attributes.LayerIndex).Distinct().Skip(1).Any())return false;
      widths.AddRange(extensions.Where(IsFinishedCut).Select(source=>((Curve)source.Geometry,0.0)));
      var unknown=extensions.Where(source=>!IsFinishedCut(source)).Select(source=>(Curve)source.Geometry).ToArray();
      var spans=widths.GroupBy(item=>item.Width).Select(group=>(Width:group.Key,Edges:group.Select(item=>item.Edge).ToArray())).ToArray();
      var assigned=new double?[part.Edges.Count];
      for(int i=0;i<assigned.Length;i++)
      {
        var edge=part.Edges[i];
        var matches=spans.Where(span=>OnTargets(edge,span.Edges,doc.ModelAbsoluteTolerance)).Take(2).ToArray();
        if(matches.Length==1)assigned[i]=matches[0].Width;
        else if(matches.Length>1 || !OnTargets(edge,unknown,doc.ModelAbsoluteTolerance))return false;
      }
      if(!InheritAdjacentWidths(assigned,part.Outline.IsClosed,out var distances))return false;
      if(side!=0)part.OffsetSide=side;
      if(undo==0 && !doc.UndoRecordingIsActive && doc.UndoRecordingEnabled)undo=doc.BeginUndoRecord("Update seam allowances");
      using var rollback=new SeamChanges(doc);
      StageSeamComponent(doc,rollback,part,sources,sources.MinBy(obj=>obj.Id)!,distances,settings!,outputs[0],useCommonGroups:true);
      foreach(var output in outputs)rollback.Delete(output);
      rollback.Complete();
      return true;
    }
    finally{foreach(var old in oldParts)old.Dispose();}
  }

  private static bool InheritAdjacentWidths(double?[] assigned,bool closed,out double[] result)
  {
    int count=assigned.Length;
    result=new double[count];
    int first=Array.FindIndex(assigned,width=>width.HasValue);
    if(first<0)return false;
    int previous=first;
    result[first]=assigned[first]!.Value;
    if(!closed)Array.Fill(result,result[first],0,first);
    int limit=closed?first+count:count-1;
    for(int current=first+1;current<=limit;current++)
    {
      if(assigned[current%count] is not double nextWidth)continue;
      double previousWidth=result[previous%count];
      for(int i=previous+1;i<current;i++)
        result[i%count]=i-previous<=current-i?previousWidth:nextWidth;
      result[current%count]=nextWidth;
      previous=current;
    }
    if(!closed)Array.Fill(result,result[previous],previous+1,count-previous-1);
    return true;
  }

  private static HashSet<int>? SelectedSeamEdges(Part part,RhinoObject[] sources,RhinoObject[] outputs,
    HashSet<Guid> picks,double tolerance,bool changed)
  {
    var pickedOutputs=outputs.Where(obj=>picks.Contains(obj.Id)).ToArray();
    if(pickedOutputs.Any(obj=>obj.Attributes.GetUserString(RoleKey) is "envelope" or ImportedJoinedRole))return null;
    var pickedSources=sources.Where(obj=>picks.Contains(obj.Id)).Select(obj=>(Curve)obj.Geometry).ToArray();
    var edges=new HashSet<int>();
    for(int i=0;i<part.Edges.Count;i++)
      if(pickedSources.Length>0 && OnTargets(part.Edges[i],pickedSources,tolerance))edges.Add(i);
    if(!changed)
      foreach(var output in pickedOutputs)
        if(output.Attributes.GetUserString(RoleKey)=="edge" &&
          int.TryParse(output.Attributes.GetUserString(EdgeKey),out int edge) && edge>=0 && edge<part.Edges.Count)edges.Add(edge);
    return edges;
  }

  private sealed class SeamChanges(RhinoDoc doc) : IDisposable
  {
    private readonly Stack<Action> _rollback=new();
    private readonly List<IDisposable> _snapshots=[];
    internal void Complete()=>_rollback.Clear();
    internal void SetAttributes(Guid id,ObjectAttributes attributes)
    {
      var before=doc.Objects.FindId(id)!.Attributes.Duplicate();
      _snapshots.Add(before);
      if(AttributeStamp(before)==AttributeStamp(attributes))return;
      if(!doc.Objects.ModifyAttributes(id,attributes,true))throw new InvalidOperationException("Cannot save the seam attributes.");
      _rollback.Push(()=>Check(doc.Objects.ModifyAttributes(id,before,true),id));
    }
    internal void Replace(Guid id,GeometryBase geometry)
    {
      var before=doc.Objects.FindId(id)!.Geometry.Duplicate();
      _snapshots.Add(before);
      if(!doc.Objects.Replace(id,geometry,false))throw new InvalidOperationException("Cannot replace the allowance or notch geometry.");
      _rollback.Push(()=>Check(doc.Objects.Replace(id,before,false),id));
    }
    internal Guid Add(Curve curve,ObjectAttributes attributes)
    {
      var id=doc.Objects.AddCurve(curve,attributes);
      if(id==Guid.Empty)throw new InvalidOperationException("Cannot add the complete allowance.");
      _rollback.Push(()=>Check(doc.Objects.Delete(id,true),id));
      return id;
    }
    internal void Delete(RhinoObject obj)
    {
      uint serial=obj.RuntimeSerialNumber;
      var id=obj.Id;
      if(!doc.Objects.Delete(id,true))throw new InvalidOperationException("Cannot remove an outdated allowance curve.");
      _rollback.Push(()=>Check(doc.Objects.Undelete(serial),id));
    }
    private static void Check(bool success,Guid id)
    {
      if(!success)Log.Write(Section,$"Failed to restore allowance object {id}.");
    }
    public void Dispose()
    {
      while(_rollback.TryPop(out var restore))
        try{restore();}catch(Exception ex){Log.Write(Section,$"Seam rollback failed: {ex}");}
      foreach(var snapshot in _snapshots)snapshot.Dispose();
    }
  }

  private sealed record AllowanceResult(Guid Id,Piece Piece);

  private sealed class AllowanceNotchTracking : IDisposable
  {
    private sealed record Cut(Guid Id,string? Role,string? Edge,double Width,Curve Geometry) : IDisposable
    {
      public void Dispose()=>Geometry.Dispose();
    }
    private sealed record CutContact(Cut Cut,Point3d Anchor,Vector3d Direction,bool Stranded=false);
    private sealed record OffsetHit(AllowanceResult Result,Point3d Point,double Error,int Priority);
    private sealed record Notch(Guid Id,ObjectAttributes Attributes,Curve Reference,double Station,double Offset,
      string Side,Guid[] Direct,CutContact? Guide,bool Opposite,Vector3d? LabelDirection) : IDisposable
    {
      public void Dispose(){Attributes.Dispose();Reference.Dispose();}
    }
    private readonly List<Cut> _cuts=[];
    private readonly List<Notch> _notches=[];
    private readonly List<(Guid Id, Curve Edge, Point3d Point, bool Reversed)> _closingStations = [];
    private readonly Dictionary<Guid,(string Station,CutContact Guide)> _notchContacts=[];
    private readonly Dictionary<(Guid Set,string Station),CutContact> _componentContacts=[];
    private readonly Part _part;
    private readonly IReadOnlyList<double> _previousWidths;
    private readonly double _tolerance;
    private readonly double _contactTolerance;

    internal AllowanceNotchTracking(RhinoDoc doc,Part part,IEnumerable<RhinoObject> outputs,IReadOnlyList<double> previousWidths)
    {
      _part=part;
      _previousWidths=previousWidths;
      _tolerance=Math.Max(doc.ModelAbsoluteTolerance,RhinoMath.ZeroTolerance);
      _contactTolerance=_tolerance*ConfiguredBoundaryToleranceFactor;
      try
      {
        var oldCuts=outputs.ToArray();
        // Some exploded copies inherited the same corner metadata on every edge. In that
        // case require a geometric contact instead of discarding all the old cut guides.
        bool staleCorners=part.Groups.Length>0 && HasStaleCornerRoles(oldCuts,part.Sources.Select(source=>source.Id));
        foreach(var output in oldCuts)
          if(output.Geometry is Curve curve)
            _cuts.Add(new(output.Id,staleCorners || part.Recovered?.Offsets.Contains(output.Id)==true ? ImportedJoinedRole : output.Attributes.GetUserString(RoleKey),output.Attributes.GetUserString(EdgeKey),
              ReadNumber(output.Attributes,DistanceKey),curve.DuplicateCurve()));
        if(_cuts.Count==0)return;
        var cutIds=_cuts.Select(cut=>cut.Id).ToHashSet();
        var sewIds=part.Sources.Select(source=>source.Id).ToHashSet();
        var deferred=new List<(RhinoObject Object,double Offset)>();
        var candidates=(doc.Objects.FindByUserString(MatchingNotches.CurveReferenceKey,"*",true)??[])
          .Concat(doc.Objects.FindByUserString(MatchingNotches.Prefix+"curve_id","*",true)??[]).DistinctBy(obj=>obj.Id);
        foreach(var obj in candidates)
        {
          if(obj.IsDeleted || obj.Geometry is not (Curve or TextEntity) || !MatchingNotches.HasMetadata(obj.Attributes))continue;
          var attributes=obj.Attributes;
          var ids=MatchingNotches.ReferenceIds(attributes);
          if(ids.Length==0 && Guid.TryParse(attributes.GetUserString(MatchingNotches.Prefix+"curve_id"),out var legacy))ids=[legacy];
          var direct=ids.Where(cutIds.Contains).Distinct().ToArray();
          double offset=ReadNumber(attributes,MatchingNotches.Prefix+"notch_offset");
          if(direct.Length==0 && !ids.Any(sewIds.Contains))continue;
          var closingId = part.Recovered is {} recovery ? ids.FirstOrDefault(recovery.Trimmed.ContainsKey) : Guid.Empty;
          if (closingId != Guid.Empty && part.Recovered!.Trimmed.TryGetValue(closingId,out var closing))
          {
            // Removing a joined end cap changes both the distance and percentage at a fixed notch.
            if (MatchingNotches.TryResolve(doc,attributes,out var reference,out double at))
            {
              using (reference)
              {
                var original = (Curve)doc.Objects.FindId(closingId)!.Geometry;
                if (ids.Length != 1 || Math.Abs(reference!.GetLength()-original.GetLength()) > _tolerance)
                  throw new InvalidOperationException("A linked notch spans the closing cap. Reassociate it before rebuilding the seam.");
                _closingStations.Add((obj.Id,closing,MatchingNotches.PointAtLength(reference,at),
                  reference.PointAtStart.DistanceTo(original.PointAtEnd) <= _tolerance));
              }
            }
            continue;
          }
          if(!Capture(doc,obj,direct,offset,allowIndirectFallback:false) && direct.Length==0)
            deferred.Add((obj,offset));
        }
        if (_notches.Count == 0 && deferred.Count >= sewIds.Count && part.Groups.Length > 0 &&
            part.Outline.IsClosed && sewIds.Count > 1 && oldCuts.All(cut => cut.Attributes.GetUserString(StampKey) == part.Stamp))
          RecoverStrandedSlits(doc,sewIds,deferred);
        // A label or a secondary notch component may not touch the cut itself.
        foreach(var (obj,offset) in deferred)
          Capture(doc,obj,[],offset,allowIndirectFallback:true);
      }
      catch{Dispose();throw;}
    }

    // An earlier rebuild can leave every slit at the previous width on an exploded copy.
    // An isolated offset mark is not evidence: require one shared ancestor, a matching
    // physical mouth on every source and a current cut on the same side at each station.
    private void RecoverStrandedSlits(RhinoDoc doc,HashSet<Guid> sources,List<(RhinoObject Object,double Offset)> deferred)
    {
      if (_previousWidths.Count == 0 || _previousWidths[0] <= _contactTolerance ||
          _previousWidths.Any(width => Math.Abs(width-_previousWidths[0]) > _tolerance)) return;
      var origins = sources.Select(id => doc.Objects.FindId(id)?.Attributes.GetUserString(SourceCurveKey)).Distinct().ToArray();
      if (origins.Length != 1 || !Guid.TryParse(origins[0],out var ancestor) || ancestor == Guid.Empty ||
          doc.Objects.FindId(ancestor) is { IsDeleted:false }) return;
      var covered = new HashSet<Guid>();
      var contacts = new Dictionary<Guid,(string Station,CutContact Guide)>();
      double? previous = null;
      foreach (var (obj,offset) in deferred)
      {
        if (obj.Geometry is not Curve slit || offset <= _contactTolerance ||
            !(obj.Attributes.GetGroupList() ?? []).Contains(_part.Groups[0])) continue;
        var attributes = obj.Attributes;
        previous ??= offset;
        if (Math.Abs(previous.Value-offset) > _tolerance || Math.Abs(_previousWidths[0]-offset) <= _contactTolerance ||
            attributes.GetUserString(MatchingNotches.Prefix+"notch_type") != "I" ||
            attributes.GetUserString(MatchingNotches.CurveReferenceKey) is not {} key ||
            MatchingNotches.ReferenceIds(attributes) is not [var id] || !sources.Contains(id) ||
            !MatchingNotches.TryResolve(doc,attributes,out var reference,out double station)) return;
        using (reference)
        {
          string side = attributes.GetUserString(MatchingNotches.Prefix+"curve_side") == "Right" ? "Right" : "Left";
          if (!TryFrame(reference!,station,side,out var point,out var tangent,out var direction) ||
              slit.PointAtStart.DistanceTo(point+direction*offset) > _contactTolerance ||
              (slit.PointAtStart-slit.PointAtEnd)*direction <= _tolerance ||
              NominalContact(point,tangent,direction,_previousWidths[0]) is not {} current) return;
          contacts[obj.Id] = (key,current with { Anchor=slit.PointAtStart, Stranded=true });
          covered.Add(id);
        }
      }
      if (!covered.SetEquals(sources)) return;
      foreach (var (id,contact) in contacts) _notchContacts[id] = contact;
      Log.Write(Section,$"Recovered {contacts.Count} stranded notch contacts across {covered.Count} copied sew edges.");
    }

    private static double ReadNumber(ObjectAttributes attributes,string key)=>
      double.TryParse(attributes.GetUserString(key),NumberStyles.Float,CultureInfo.InvariantCulture,out var value) &&
        double.IsFinite(value)?value:0;

    private static bool TryFrame(Curve reference,double station,string side,out Point3d point,out Vector3d tangent,out Vector3d direction)
    {
      point=MatchingNotches.PointAtLength(reference,station);
      vNotches.GetAllowanceFrameDirections(reference,station,side,out tangent,out direction);
      return point.IsValid && tangent.IsValid && direction.IsValid;
    }

    private bool Capture(RhinoDoc doc,RhinoObject obj,Guid[] direct,double offset,bool allowIndirectFallback)
    {
      var attributes=obj.Attributes.Duplicate();
      Curve? reference=null;
      bool saved=false;
      try
      {
        if(attributes.GetUserString(MatchingNotches.CurveReferenceKey)==null &&
          !MatchingNotches.UpgradeReference(doc,obj,attributes))return false;
        if(!MatchingNotches.TryResolve(doc,attributes,out reference,out double station))return false;
        string side=attributes.GetUserString(MatchingNotches.Prefix+"curve_side")=="Right"?"Right":"Left";
        if(!TryFrame(reference!,station,side,out var point,out var tangent,out var direction))return false;
        var label=obj.Geometry as TextEntity;
        CutContact? guide=null;
        bool opposite=false;
        if(direct.Length==0)
        {
          var referenceKey=attributes.GetUserString(MatchingNotches.CurveReferenceKey)!;
          Guid.TryParse(attributes.GetUserString(MatchingNotches.Prefix+"component_set"),out var component);
          var profile=MatchingNotches.ProfileType(MatchingNotches.CanonicalType(attributes.GetUserString(MatchingNotches.Prefix+"notch_type")));
          double halfWidth=Math.Abs(ReadNumber(attributes,MatchingNotches.Prefix+"notch_width"))*0.5;
          if(obj.Geometry is Curve curve)
          {
            guide=PhysicalContact(curve,reference!,profile,point,tangent,direction,halfWidth,offset);
            if(guide!=null)
            {
              _notchContacts[obj.Id]=(referenceKey,guide);
              if(component!=Guid.Empty)_componentContacts.TryAdd((component,referenceKey),guide);
            }
          }
          if(guide==null)
          {
            if(!allowIndirectFallback)return false;
            if(_notchContacts.TryGetValue(obj.Id,out var savedContact) && savedContact.Station==referenceKey)
              guide=savedContact.Guide;
            else if(Guid.TryParse(attributes.GetUserString(MatchingNotches.Prefix+"notch_id"),out var notchId) &&
              _notchContacts.TryGetValue(notchId,out var linked) && linked.Station==referenceKey)
              guide=linked.Guide;
            if(guide==null && component!=Guid.Empty)_componentContacts.TryGetValue((component,referenceKey),out guide);
            if(guide==null && offset>0)guide=NominalContact(point,tangent,direction,offset);
            if(guide==null)return false;
            opposite=label==null && attributes.GetUserString(MatchingNotches.Prefix+"both_sides")=="1" &&
              (obj.Geometry.GetBoundingBox(true).Center-point)*guide.Direction<0;
          }
        }
        if(label!=null && !LabelBelongsToStation(obj.Id,label,attributes,point,
          Math.Max(Math.Abs(offset),guide==null?0:guide.Anchor.DistanceTo(point))))return false;
        Vector3d? labelDirection=label==null?null:ResolveLabelDirection(label,attributes,point,direction,guide,offset);
        _notches.Add(new(obj.Id,attributes,reference!,station,offset,side,direct,guide,opposite,labelDirection));
        saved=true;
        return true;
      }
      finally{if(!saved){attributes.Dispose();reference?.Dispose();}}
    }

    private bool LabelBelongsToStation(Guid id,TextEntity label,ObjectAttributes attributes,Point3d station,double offset)
    {
      if(Guid.TryParse(MatchingNotches.CopyMemberIdentity(attributes),out var member) && member!=id)return false;
      var bounds=label.GetBoundingBox(true);
      var origin=label.Plane.Origin;
      if(!origin.IsValid)return false;
      // Old copies can retain the original curve and notch IDs. Their actual text must still be near that station.
      string prefix=MatchingNotches.Prefix;
      double reach=Math.Max(label.TextHeight,bounds.IsValid?bounds.Diagonal.Length:0)+Math.Abs(offset)+
        Math.Abs(ReadNumber(attributes,prefix+"notch_length"))+Math.Abs(ReadNumber(attributes,prefix+"notch_width"))+
        Math.Abs(ReadNumber(attributes,prefix+"label_offset"))+Math.Abs(ReadNumber(attributes,prefix+"label_offset_y"));
      return origin.DistanceTo(station)<=reach+_contactTolerance;
    }

    private Vector3d ResolveLabelDirection(TextEntity label,ObjectAttributes attributes,Point3d station,Vector3d primary,
      CutContact? guide,double offset)
    {
      string prefix=MatchingNotches.Prefix;
      if(attributes.GetUserString(prefix+"both_sides")!="1")return guide?.Direction??primary;
      double width=guide==null?offset:(guide.Anchor-station)*guide.Direction;
      double expected=(MatchingLabels.AllowanceAnchor(station,primary,width)-station)*primary+
        ReadNumber(attributes,prefix+"label_offset_y");
      double observed=(label.Plane.Origin-station)*primary;
      double difference=Math.Abs(observed+expected)-Math.Abs(observed-expected);
      if(Math.Abs(difference)>_contactTolerance)return difference>0?primary:-primary;
      return attributes.GetUserString(prefix+"component_index")=="1"?-primary:primary;
    }

    private static bool IsCutGuide(Cut cut)=>cut.Role is "edge" or "envelope" or ImportedJoinedRole;

    private CutContact? NominalContact(Point3d point,Vector3d tangent,Vector3d direction,double offset)
    {
      var anchor=point+direction*offset;
      var hit=_cuts.Where(IsCutGuide).Select(cut=>(Cut:cut,At:Closest(cut.Geometry,anchor)))
        .Where(candidate=>candidate.At.Point.IsValid && candidate.At.Point.DistanceTo(anchor)<=_contactTolerance)
        .OrderBy(candidate=>candidate.At.Point.DistanceTo(anchor))
        .ThenByDescending(candidate=>Math.Abs(candidate.At.Tangent*tangent)).FirstOrDefault();
      return hit.Cut==null?null:new(hit.Cut,anchor,direction);
    }

    private CutContact? PhysicalContact(Curve notch,Curve reference,string profile,Point3d station,
      Vector3d tangent,Vector3d direction,double halfWidth,double offset)
    {
      var start=notch.PointAtStart;
      var end=notch.PointAtEnd;
      // With no stored offset, a slit starting at its sew station or a V with both lips on the sew
      // curve is a sew-line notch. An inner tip touching the cut edge does not make it a cut notch.
      bool shaped=profile is "V" or "U";
      if(offset<=0 && Distance(reference,start)<=_contactTolerance &&
        (shaped?Distance(reference,end)<=_contactTolerance:start.DistanceTo(station)<=_contactTolerance))
        return null;

      var mouths=new[]{start,end}.Where(mouth=>mouth.IsValid && Distance(reference,mouth)>_contactTolerance &&
        Math.Abs((mouth-station)*tangent)<=halfWidth+_contactTolerance).ToArray();
      if(mouths.Length==0)return null;

      CutContact? best=null;
      double bestScore=double.PositiveInfinity;
      foreach(var cut in _cuts.Where(IsCutGuide))
      {
        foreach(var mouth in mouths)
        {
          var edge=Closest(cut.Geometry,mouth).Point;
          if(!edge.IsValid || edge.DistanceTo(mouth)>_contactTolerance)continue;
          double signed=(edge-station)*direction;
          if(Math.Abs(signed)<=_contactTolerance)continue;
          var outward=signed<0?-direction:direction;
          var expected=station+direction*signed;
          if(!vNotches.TryFindCenterOffsetContact([cut.Geometry],station,outward,expected,_tolerance,out var anchor) ||
            (anchor-station)*outward<=_tolerance || Math.Abs((anchor-station)*tangent)>halfWidth+_contactTolerance)continue;
          double score=edge.DistanceTo(mouth)+Math.Abs((edge-station)*tangent);
          if(score<bestScore){bestScore=score;best=new(cut,anchor,outward);}
        }
      }
      return best;
    }

    private static (Point3d Point,Vector3d Tangent) Closest(Curve curve,Point3d point)=>
      curve.ClosestPoint(point,out var at)?(curve.PointAt(at),curve.TangentAt(at)):(Point3d.Unset,Vector3d.Unset);

    private AllowanceResult? Replacement(Cut cut,IReadOnlyList<AllowanceResult> results)
    {
      var same=results.FirstOrDefault(result=>result.Id==cut.Id)??results.FirstOrDefault(result=>result.Piece.Role==cut.Role &&
        result.Piece.Edge.ToString(CultureInfo.InvariantCulture)==cut.Edge);
      return same??(_cuts.Count==1 && results.Count==1?results[0]:null);
    }

    private OffsetHit? FindOffsetReplacement(CutContact guide,Point3d station,Vector3d tangent,
      IReadOnlyList<AllowanceResult> results,IReadOnlyList<double>? newWidths)
    {
      double oldOffset=(guide.Anchor-station)*guide.Direction;
      var atStation=_part.Edges.Select((edge,index)=>(Index:index,At:Closest(edge,station)))
        .Where(item=>item.At.Point.IsValid && item.At.Point.DistanceTo(station)<=_contactTolerance).ToArray();
      var parallel=atStation.Where(item=>Math.Abs(item.At.Tangent*tangent)>=MatchCosine).ToArray();
      var local=(parallel.Length>0?parallel:atStation).Select(item=>item.Index).ToHashSet();
      var hits=new List<OffsetHit>();
      foreach(var result in results)
      {
        var piece=result.Piece;
        bool edge=piece.Role=="edge",combined=piece.Role is "envelope" or ImportedJoinedRole;
        if(!edge && !combined && piece.Role is not ("cap" or "chamfer" or "join"))continue;
        if(edge && local.Count>0 && !local.Contains(piece.Edge))continue;
        if(!edge && !combined && local.Count>0 && !local.Contains(piece.Edge) &&
          !local.Contains(_part.Outline.IsClosed?(piece.Edge+1)%_part.Edges.Count:piece.Edge+1))continue;
        IEnumerable<int> indices=edge?[piece.Edge]:local.Count>0?local:[-1];
        foreach(int index in indices)
        {
          double before=guide.Stranded?oldOffset:index>=0 && index<_previousWidths.Count && _previousWidths[index]>_tolerance
            ?_previousWidths[index]:guide.Cut.Role=="edge" && guide.Cut.Width>_tolerance?guide.Cut.Width:oldOffset;
          double after=combined && newWidths!=null && index>=0 && index<newWidths.Count?newWidths[index]:piece.Allowance;
          if(after<=_tolerance)
          {
            if(edge && piece.Allowance==0 && local.Contains(piece.Edge))
            {
              var at=Closest(piece.Curve,station).Point;
              if(at.IsValid && at.DistanceTo(station)<=_contactTolerance)hits.Add(new(result,at,0,0));
            }
            continue;
          }
          double delta=after-before;
          double expectedDistance=Math.Max(_tolerance,oldOffset+delta);
          var expected=station+guide.Direction*expectedDistance;
          if(!vNotches.TryFindCenterOffsetContact([piece.Curve],station,guide.Direction,expected,_tolerance,out var point) || !point.IsValid)continue;
          var separation=point-station;
          double distance=separation*guide.Direction;
          double error=Math.Abs(distance-expectedDistance);
          // The helper can return a nearest point when the ray misses. Do not jump to that edge or to a distant intersection.
          if(distance<=_tolerance || (separation-guide.Direction*distance).Length>_contactTolerance ||
            error>Math.Max(_contactTolerance,Math.Max(oldOffset,after)+Math.Abs(delta)))continue;
          int priority=edge||combined?0:1;
          hits.Add(new(result,point,error,priority));
        }
      }
      var ranked=hits.OrderBy(hit=>hit.Priority).ThenBy(hit=>hit.Error).ToArray();
      if(ranked.Length==0)return null;
      var best=ranked[0];
      // A shared endpoint is fine; two distinct, equally plausible contacts are not.
      return ranked.Skip(1).Any(hit=>hit.Priority==best.Priority && hit.Error-best.Error<=_contactTolerance &&
        hit.Point.DistanceTo(best.Point)>_contactTolerance)?null:best;
    }

    internal void Apply(RhinoDoc doc,IReadOnlyList<AllowanceResult> results,SeamChanges edits,
      IReadOnlyList<double>? newWidths,HistoryRecord? history=null)
    {
      foreach (var (id,closing,point,reversed) in _closingStations)
      {
        using var edge = closing.DuplicateCurve();
        if (reversed) edge.Reverse();
        if (!edge.ClosestPoint(point,out double t) || edge.PointAt(t).DistanceTo(point)>_contactTolerance)
          throw new InvalidOperationException("A notch lies on the old cap, not on the zero-allowance edge.");
        double station = t <= edge.Domain.T0 ? 0 : edge.GetLength(new Interval(edge.Domain.T0,t));
        using var attributes = doc.Objects.FindId(id)!.Attributes.Duplicate();
        MatchingNotches.RefreshAllowanceStation(attributes,edge,station,edge.TangentAt(t),ReadNumber(attributes,MatchingNotches.Prefix+"notch_offset"));
        history?.Track(doc,id);
        edits.SetAttributes(id,attributes);
      }
      if(_notches.Count==0)return;
      var mapped=new Dictionary<Guid,(Guid Id,bool Reversed)>();
      foreach(var id in _notches.SelectMany(notch=>notch.Direct).Distinct())
      {
        var from=_cuts.First(cut=>cut.Id==id);
        var to=Replacement(from,results)??throw new InvalidOperationException("A notch's cut edge cannot be matched to the new allowance.");
        double middle=from.Geometry.Domain.Mid;
        var at=Closest(to.Piece.Curve,from.Geometry.PointAt(middle));
        mapped[id]=(to.Id,at.Tangent.IsValid && from.Geometry.TangentAt(middle)*at.Tangent<0);
      }
      foreach(var notch in _notches)
      {
        using var attributes=notch.Attributes.Duplicate();
        if(!TryFrame(notch.Reference,notch.Station,notch.Side,out var oldPoint,out var tangent,out var direction))continue;
        Curve? updated=null;
        try
        {
          Curve reference=notch.Reference;
          double station=notch.Station,offset=notch.Offset;
          var oldAnchor=oldPoint+direction*offset;
          var newAnchor=oldAnchor;
          var newTangent=tangent;
          Curve? oldCut=null,newCut=null;
          if(notch.Direct.Length>0)
          {
            MatchingNotches.RemapAllowanceReferences(attributes,mapped);
            if(!MatchingNotches.TryResolve(doc,attributes,out updated,out station) ||
              !TryFrame(updated!,station,notch.Side,out var point,out newTangent,out var newDirection))
              throw new InvalidOperationException("A notch's position no longer fits its cut edge; the allowance was not changed.");
            reference=updated!;
            newAnchor=point+newDirection*offset;
            if(notch.LabelDirection is {} labelDirection)
            {
              oldAnchor=MatchingLabels.AllowanceAnchor(oldPoint,labelDirection,offset);
              newAnchor=MatchingLabels.AllowanceAnchor(point,labelDirection*direction<0?-newDirection:newDirection,offset);
            }
            if(offset<=_tolerance){oldCut=notch.Reference;newCut=reference;}
          }
          else if(notch.Guide is {} guide)
          {
            var hit=FindOffsetReplacement(guide,oldPoint,tangent,results,newWidths);
            if(hit==null)
            {
              Log.Write(Section,"No unique offset notch contact: notch={0} oldCut={1} oldRole={2} station={3} pieces={4}",
                notch.Id,guide.Cut.Id,guide.Cut.Role??string.Empty,oldPoint,results.Count);
              throw new InvalidOperationException("An offset notch could not be placed at its sew-line station on the new cut. The previous allowance was kept.");
            }
            oldAnchor=guide.Anchor;
            var contact=hit.Point;
            bool onFinishedEdge=hit.Result.Piece is {Role:"edge",Allowance:0};
            offset=onFinishedEdge?0:(contact-oldPoint)*guide.Direction;
            if(!contact.IsValid || !onFinishedEdge && offset<=_tolerance)
              throw new InvalidOperationException("An offset notch cannot reach the new cut edge; the allowance was not changed.");
            if(guide.Direction*direction<0)
              attributes.SetUserString(MatchingNotches.Prefix+"curve_side",notch.Side=="Right"?"Left":"Right");
            if(notch.LabelDirection is {} labelDirection)
            {
              // Move the existing label from its original placement frame; do not recalculate its text layout or offsets.
              oldAnchor=MatchingLabels.AllowanceAnchor(oldPoint,labelDirection,(guide.Anchor-oldPoint)*guide.Direction);
              newAnchor=MatchingLabels.AllowanceAnchor(oldPoint,labelDirection,offset);
            }
            else if(notch.Opposite){oldAnchor=oldPoint-(guide.Anchor-oldPoint);newAnchor=oldPoint-(contact-oldPoint);}
            else{newAnchor=contact;oldCut=guide.Cut.Geometry;newCut=hit.Result.Piece.Curve;}
          }
          bool moving=newAnchor.DistanceTo(oldAnchor)>_tolerance || (newTangent-tangent).Length>RhinoMath.ZeroTolerance;
          bool metadataChanged=Math.Abs(offset-notch.Offset)>_tolerance ||
            attributes.GetUserString(MatchingNotches.Prefix+"curve_side")!=notch.Attributes.GetUserString(MatchingNotches.Prefix+"curve_side");
          if(!moving && !metadataChanged && (notch.Direct.Length==0 || (notch.Direct.All(id=>mapped[id]==(id,false)) &&
            GeometryBase.GeometryEquals(notch.Reference,reference))))continue;
          if(doc.Objects.FindId(notch.Id) is not {IsDeleted:false,IsLocked:false,IsReference:false} obj)
            throw new InvalidOperationException("A notch or its label is locked or unavailable; the allowance was not changed.");
          history?.Track(doc,notch.Id);
          if(moving)
          {
            using var geometry=obj.Geometry.Duplicate();
            var from=new Plane(oldAnchor,tangent,Vector3d.CrossProduct(Vector3d.ZAxis,tangent));
            var to=new Plane(newAnchor,newTangent,Vector3d.CrossProduct(Vector3d.ZAxis,newTangent));
            if(!geometry.Transform(Transform.PlaneToPlane(from,to)))
              throw new InvalidOperationException("Cannot move a notch or its label with the allowance.");
            if(geometry is Curve curve && obj.Geometry is Curve before && oldCut!=null && newCut!=null)
            {
              SnapMouth(before.PointAtStart,curve.PointAtStart,curve.SetStartPoint);
              SnapMouth(before.PointAtEnd,curve.PointAtEnd,curve.SetEndPoint);
              void SnapMouth(Point3d prior,Point3d next,Func<Point3d,bool> set)
              {
                if(Distance(oldCut,prior)>_contactTolerance)return;
                var contact=Closest(newCut,next).Point;
                if(contact.IsValid && contact.DistanceTo(next)>_tolerance && !set(contact))
                  throw new InvalidOperationException("Cannot keep a notch mouth on the changed cut edge.");
              }
            }
            edits.Replace(notch.Id,geometry);
          }
          MatchingNotches.RefreshAllowanceStation(attributes,reference,station,newTangent,offset);
          edits.SetAttributes(notch.Id,attributes);
        }
        finally{updated?.Dispose();}
      }
    }

    public void Dispose()
    {
      foreach(var notch in _notches)notch.Dispose();
      foreach(var cut in _cuts)cut.Dispose();
    }
  }

  private sealed class SourceChanges : IDisposable
  {
    internal Dictionary<Guid,Curve> Before { get; }=[];
    internal HashSet<Guid> Connections { get; }=[];
    public void Dispose(){foreach(var curve in Before.Values)curve.Dispose();}
  }

  private static readonly Dictionary<uint,SourceChanges> PendingSourceChanges=[];
  private static readonly Dictionary<uint,SourceTopologyTracking> ActiveTopologyChanges=[];

  private sealed class SourceTopologyTracking(string command) : IDisposable
  {
    internal string Command { get; }=command;
    internal bool Splitting { get; }=command is "Split" or "vSplit" or "vSplitAtCorners";
    internal bool Joining { get; }=command is "Join" or "vJoin";
    internal bool Filleting { get; }=command is "Fillet" or "FilletCrv";
    internal HashSet<Guid> NewIds { get; }=[];
    internal HashSet<Guid> ChangedIds { get; }=[];
    internal HashSet<Guid> HandledSeamSources { get; }=[];
    internal Dictionary<Guid,Guid[]> SplitResults { get; }=[];
    internal Dictionary<Guid,Guid[]> JoinResults { get; }=[];
    internal Dictionary<string,SplitBatch> Batches { get; }=[];
    internal Dictionary<Guid,Curve> Originals { get; }=[];
    public void Dispose()
    {
      foreach(var batch in Batches.Values)batch.Dispose();
      foreach(var curve in Originals.Values)curve.Dispose();
    }
  }

  private sealed record SplitBatch(SeamBatch Batch,Part Part,Dictionary<Guid,Curve> Sources,AllowanceProfile Profile,
    double[] Distances,int Side) : IDisposable
  {
    public void Dispose(){Part.Dispose();foreach(var curve in Sources.Values)curve.Dispose();}
  }

  internal static void StartSourceTracking()
  {
    RhinoDoc.ReplaceRhinoObject+=OnSourceReplaced;
    RhinoDoc.BeforeTransformObjects+=OnSourcesTransforming;
    RhinoDoc.AddRhinoObject+=OnSeamObjectAdded;
    RhinoDoc.DeleteRhinoObject+=OnTopologyObjectDeleted;
    RhinoDoc.CloseDocument+=OnSeamDocumentClosed;
    Command.BeginCommand+=OnSeamCommandBeginning;
    Command.EndCommand+=OnSeamCommandEnded;
    RhinoApp.Idle+=UpdateSourceChanges;
  }

  internal static void StopSourceTracking()
  {
    RhinoApp.Idle-=UpdateSourceChanges;
    Command.EndCommand-=OnSeamCommandEnded;
    Command.BeginCommand-=OnSeamCommandBeginning;
    RhinoDoc.CloseDocument-=OnSeamDocumentClosed;
    RhinoDoc.DeleteRhinoObject-=OnTopologyObjectDeleted;
    RhinoDoc.AddRhinoObject-=OnSeamObjectAdded;
    RhinoDoc.BeforeTransformObjects-=OnSourcesTransforming;
    RhinoDoc.ReplaceRhinoObject-=OnSourceReplaced;
    foreach(var number in PendingSourceChanges.Keys.ToArray())DiscardSourceChanges(number);
    foreach(var topology in ActiveTopologyChanges.Values)topology.Dispose();
    ActiveTopologyChanges.Clear();
  }

  private static void OnSeamDocumentClosed(object? sender,DocumentEventArgs e)
  {
    DiscardSourceChanges(e.Document.RuntimeSerialNumber);
    if(ActiveTopologyChanges.Remove(e.Document.RuntimeSerialNumber,out var topology))topology.Dispose();
  }

  private static void OnSourceReplaced(object? sender,RhinoReplaceObjectEventArgs e)
  {
    if(e.OldRhinoObject is {Geometry:Curve} before)
    {
      CaptureTopologySource(before);
      QueueSourceChange(before);
    }
  }

  private static bool TracksTopology(string name) =>
    name is "Split" or "vSplit" or "vSplitAtCorners" or "Join" or "vJoin" or "Fillet" or "FilletCrv";

  internal static void RecordSplitSections(RhinoDoc doc,Guid source,IReadOnlyCollection<Guid> sections)
  {
    if(ActiveTopologyChanges.TryGetValue(doc.RuntimeSerialNumber,out var topology) && topology.Splitting && topology.ChangedIds.Contains(source))
      topology.SplitResults[source]=sections.ToArray();
  }

  internal static void RecordJoinedCurves(RhinoDoc doc,IReadOnlyDictionary<Guid,Guid[]> results)
  {
    if(ActiveTopologyChanges.TryGetValue(doc.RuntimeSerialNumber,out var topology) && topology.Command=="vJoin")
      foreach(var (result,inputs) in results)topology.JoinResults[result]=inputs;
  }

  internal static bool IsAllowanceOfSelectedSource(RhinoObject obj,IReadOnlySet<Guid> selection)
  {
    var attributes=obj.Attributes;
    return attributes.GetUserString(OwnerKey)!=null && attributes.GetUserString(DetachedKey)==null &&
      attributes.GetUserString(StampKey) is { } stamp && ReadSourceIds(stamp).Any(selection.Contains);
  }

  private static void OnSeamCommandBeginning(object? sender,CommandEventArgs e)
  {
    if(!TracksTopology(e.CommandEnglishName) || e.Document is not {IsHeadless:false} doc)return;
    ActiveTopologyChanges.TryAdd(doc.RuntimeSerialNumber,new SourceTopologyTracking(e.CommandEnglishName));
  }

  private static void OnSeamCommandEnded(object? sender,CommandEventArgs e)
  {
    if(e.Document is not {IsHeadless:false} doc)return;
    FinishSourceTopology(doc,e.CommandEnglishName,e.CommandResult==Result.Success);
    if(e.CommandEnglishName==Section && PendingSourceChanges.TryGetValue(doc.RuntimeSerialNumber,out var pending))
      pending.Connections.Clear();
    if(doc.UndoRecordingIsActive && RhinoApp.InCommand<=1)UpdateSourceChanges(doc);
  }

  internal static void FinishSourceTopology(RhinoDoc doc,string command,bool committed=true)
  {
    if(ActiveTopologyChanges.TryGetValue(doc.RuntimeSerialNumber,out var topology) && topology.Command==command &&
      ActiveTopologyChanges.Remove(doc.RuntimeSerialNumber))
      using(topology)
        if(committed)
        {
          if(topology.Splitting)TransferSplitAllowances(doc,topology);
          else
          {
            TransferJoinedAllowances(doc,topology);
            if(topology.Command!="vJoin" || topology.JoinResults.Count>0)
              foreach(var id in topology.NewIds.Concat(topology.ChangedIds).Distinct())
                if(!topology.HandledSeamSources.Contains(id) && doc.Objects.FindId(id) is {IsDeleted:false} obj)
                  QueueSourceChange(obj,capturePrevious:false);
          }
        }
  }

  private static void OnSeamObjectAdded(object? sender,RhinoObjectEventArgs e)
  {
    if(e.TheObject is not {Geometry:Curve} obj || obj.Document is not { } doc)return;
    if(PartCopyLinks.IsCapturing(doc))return;
    if(ActiveTopologyChanges.TryGetValue(doc.RuntimeSerialNumber,out var topology))topology.NewIds.Add(obj.Id);
    else QueueSourceChange(obj,capturePrevious:false);
  }

  private static void OnTopologyObjectDeleted(object? sender,RhinoObjectEventArgs e)
  {
    if(ActiveTopologyChanges.Count>0 && e.TheObject is {Geometry:Curve} obj)CaptureTopologySource(obj);
  }

  private static void CaptureTopologySource(RhinoObject obj)
  {
    if(ActiveTopologyChanges.Count==0 || obj.Document is not {UndoActive:false,RedoActive:false} doc ||
      !ActiveTopologyChanges.TryGetValue(doc.RuntimeSerialNumber,out var topology) || obj.Geometry is not Curve curve ||
      obj.Attributes.GetUserString(OwnerKey)!=null || topology.NewIds.Contains(obj.Id) || !topology.ChangedIds.Add(obj.Id))return;
    if(!topology.Splitting)topology.Originals.Add(obj.Id,curve.DuplicateCurve());
    if(obj.Attributes.GetUserString(SourceOwnerKey) is not { } owner)return;
    var groups=obj.Attributes.GetGroupList()??[];
    var matching=(doc.Objects.FindByUserString(OwnerKey,owner,true,false,true,ObjectType.Curve)??[])
      .Where(output=>!output.IsDeleted && !IsDetached(output) && (groups.Length==0 || groups.Contains(SmallestGroup(doc,output))))
      .GroupBy(output=>output.Attributes.GetUserString(StampKey));
    foreach(var group in matching)
    {
      if(group.Key is not { } stamp || topology.Batches.ContainsKey(stamp))continue;
      var ids=ReadSourceIds(stamp);
      if(!ids.Contains(obj.Id))continue;
      try
      {
        var sources=ids.Select(id=>id==obj.Id?obj:doc.Objects.FindId(id)).OfType<RhinoObject>().ToArray();
        if(sources.Length!=ids.Length || sources.Any(source=>source.Geometry is not Curve))continue;
        var root=ProfileRoot(sources);
        var profile=ParseProfile(root?.Attributes.GetUserString(ProfileKey));
        if(root==null || profile==null)continue;
        var curves=sources.Select(source=>(Curve)source.Geometry).ToArray();
        var chain=JoinSeamSources(curves,doc.ModelAbsoluteTolerance*JoinToleranceFactor);
        if(chain.Length!=1){foreach(var fragment in chain)fragment.Dispose();continue;}
        var part=CaptureOutline(doc,chain[0],sources.ToList(),chain[0].PointAtStart,profile.OpenPlaneNormal);
        bool retained=false;
        try
        {
          double[] distances=new double[part.Edges.Count];
          if(!MapProfile(doc,part,root,profile,distances,part.Stamp!=stamp,out _))continue;
          int side=part.Outline.IsClosed?DefaultOpenSide:profile.Side??InferOpenSide(part,group.Select(output=>(Curve)output.Geometry),doc.ModelAbsoluteTolerance);
          if(side is not (1 or -1))continue;
          var batch=new SeamBatch(owner,stamp,null,group.Select(output=>output.Id).ToArray());
          topology.Batches[stamp]=new SplitBatch(batch,part,sources.ToDictionary(source=>source.Id,source=>((Curve)source.Geometry).DuplicateCurve()),profile,distances,side);
          retained=true;
        }
        finally{if(!retained)part.Dispose();}
      }
      catch(Exception ex){Log.Write(Section,$"Could not snapshot a seam before a source topology change: {ex}");}
    }
  }

  private static void TransferSplitAllowances(RhinoDoc doc,SourceTopologyTracking split)
  {
    if(split.Batches.Count==0)return;
    var added=split.NewIds.Concat(split.ChangedIds).Distinct().Select(doc.Objects.FindId)
      .Where(obj=>obj is {IsDeleted:false,Geometry:Curve}).Cast<RhinoObject>().ToArray();
    uint undo=0;
    try
    {
      if(!doc.UndoRecordingIsActive && doc.UndoRecordingEnabled)undo=doc.BeginUndoRecord("Transfer split seam allowances");
      foreach(var saved in split.Batches.Values)
      {
        try{TransferSplitAllowance(doc,split,saved,added);}
        catch(Exception ex){ReportSeamFailure(ex);}
      }
    }
    finally{if(undo!=0)doc.EndUndoRecord(undo);}
    doc.Views.Redraw();
  }

  private static void TransferSplitAllowance(RhinoDoc doc,SourceTopologyTracking split,SplitBatch saved,RhinoObject[] added)
  {
    double tolerance=doc.ModelAbsoluteTolerance;
    var sections=new List<RhinoObject>();
    var sourceIds=saved.Sources.Keys.ToHashSet();
    bool splitConfirmed=false;
    foreach(var (id,old) in saved.Sources)
    {
      var current=doc.Objects.FindId(id);
      if(current is {IsDeleted:false,Geometry:Curve} && (!split.ChangedIds.Contains(id) || GeometryBase.GeometryEquals(current.Geometry,old)))
      {sections.Add(current);continue;}
      bool exact=split.SplitResults.TryGetValue(id,out var resultIds);
      var children=exact?added.Where(obj=>resultIds!.Contains(obj.Id)).ToArray():
        added.Where(obj=>(obj.Id==id || !sourceIds.Contains(obj.Id)) &&
          obj.Attributes.GetUserString(SourceOwnerKey)==saved.Batch.Owner &&
          OnBoundary((Curve)obj.Geometry,old,tolerance)).ToArray();
      var curves=children.Select(obj=>(Curve)obj.Geometry).ToArray();
      // Custom splits report committed pieces, including when the user deliberately discarded short sections.
      bool covers=exact?children.Length>0 && children.Length==resultIds!.Length:
        (curves.Length>1 || (curves.Length==1 && old.IsClosed && !curves[0].IsClosed)) &&
        Math.Abs(curves.Sum(curve=>curve.GetLength())-old.GetLength())<=tolerance*curves.Length &&
        OnTargets(old,curves,tolerance) && !curves.Select((curve,index)=>(curve,index)).Any(item=>curves.Take(item.index)
          .Any(other=>Intersection.CurveCurve(item.curve,other,tolerance,tolerance)?.Any(hit=>hit.IsOverlap)==true));
      if(!covers)throw new InvalidOperationException("Could not verify which sections inherited the split seam.");
      sections.AddRange(children);
      splitConfirmed=true;
    }
    if(!splitConfirmed)return;
    if(sections.Select(obj=>obj.Id).Distinct().Count()!=sections.Count)
      throw new InvalidOperationException("A split section matches more than one source.");
    var outputs=EditableOutputs(doc,saved.Batch);
    if(outputs.Select(obj=>obj.Attributes.LayerIndex).Distinct().Skip(1).Any())
      throw new InvalidOperationException("The split allowance uses several output layers. Set one layer in Edit first.");
    var settings=Defaults with {Type=SeamType.Edge,Chamfer=saved.Profile.Chamfer??Defaults.Chamfer,
      ChamferAngle=saved.Profile.ChamferAngle??Defaults.ChamferAngle};
    var normal=saved.Part.Plane.Normal;
    var spans=saved.Part.Edges.Select((edge,index)=>(edge,Width:saved.Distances[index])).GroupBy(item=>item.Width)
      .Select(group=>(group.Key,Edges:group.Select(item=>item.edge).ToArray())).ToArray();
    using var rollback=new SeamChanges(doc);
    foreach(var source in sections)
    {
      var curve=(Curve)source.Geometry;
      using var part=CaptureOutline(doc,curve.DuplicateCurve(),[source],curve.PointAtStart,[normal.X,normal.Y,normal.Z]);
      if(part.Outline.IsClosed)throw new InvalidOperationException("A new split section is not open.");
      var point=part.Outline.PointAtNormalizedLength(0.5);
      if(!part.Outline.ClosestPoint(point,out double here) || !saved.Part.Outline.ClosestPoint(point,out double there))
        throw new InvalidOperationException("Could not preserve the split allowance side.");
      part.OffsetSide=part.Outline.TangentAt(here)*saved.Part.Outline.TangentAt(there)*
        (part.Plane.Normal*normal)<0?-saved.Side:saved.Side;
      bool KeepCap(Point3d point)=>!saved.Part.Outline.IsClosed &&
        ((saved.Profile.CapStart??DefaultOpenCap) && point.DistanceTo(saved.Part.Outline.PointAtStart)<=tolerance ||
         (saved.Profile.CapEnd??DefaultOpenCap) && point.DistanceTo(saved.Part.Outline.PointAtEnd)<=tolerance);
      part.CapStart=KeepCap(part.Outline.PointAtStart);
      part.CapEnd=KeepCap(part.Outline.PointAtEnd);
      var distances=new double[part.Edges.Count];
      for(int i=0;i<part.Edges.Count;i++)
      {
        var widths=spans.Where(span=>OnTargets(part.Edges[i],span.Edges,tolerance)).Select(span=>span.Key).Take(2).ToArray();
        if(widths.Length!=1)throw new InvalidOperationException("Could not match the saved widths to the split sections.");
        distances[i]=widths[0];
      }
      StageSeamComponent(doc,rollback,part,[source],source,distances,settings,outputs[0],newSourceLineage:true);
    }
    foreach(var output in outputs)rollback.Delete(output);
    rollback.Complete();
    SuppressTopologyRebuild(doc,split,sections.Select(source=>source.Id));
    RhinoApp.WriteLine($"vSeam: Transferred the allowance to {CountText.Format(sections.Count,"source section")}.");
  }

  private static int SharedSpanDirection(Curve a,Curve b,double tolerance)
  {
    if(a.GetLength()>tolerance && OnBoundary(a,b,tolerance))
    {
      int sign=DirectionOnOutline(a,b,tolerance);
      if(sign!=0)return sign;
    }
    if(b.GetLength()>tolerance && OnBoundary(b,a,tolerance))
    {
      int sign=DirectionOnOutline(b,a,tolerance);
      if(sign!=0)return sign;
    }
    var hits=Intersection.CurveCurve(a,b,tolerance,tolerance);
    if(hits==null)return 0;
    foreach(var hit in hits)
    {
      if(!hit.IsOverlap || a.GetLength(hit.OverlapA)<=tolerance)continue;
      double at=hit.OverlapA.Mid;
      if(!b.ClosestPoint(a.PointAt(at),out double bt))continue;
      double dot=a.TangentAt(at)*b.TangentAt(bt);
      if(Math.Abs(dot)>=MatchCosine)return Math.Sign(dot);
    }
    return 0;
  }

  private static void TransferJoinedAllowances(RhinoDoc doc,SourceTopologyTracking topology)
  {
    bool exact=topology.Command=="vJoin";
    if((exact?topology.JoinResults.Count==0:topology.Originals.Count<2) ||
      topology.Filleting && topology.Batches.Count==0)return;
    uint undo=0;
    bool changed=false;
    try
    {
      double tolerance=doc.ModelAbsoluteTolerance;
      var originals=topology.Originals.Select(pair=>(Id:pair.Key,Curve:pair.Value,Current:doc.Objects.FindId(pair.Key)))
        .Where(item=>item.Current is not {IsDeleted:false,Geometry:Curve} ||
          !GeometryBase.GeometryEquals(item.Curve,item.Current.Geometry)).ToArray();
      var results=topology.NewIds.Concat(topology.ChangedIds).Distinct().Select(doc.Objects.FindId).OfType<RhinoObject>()
        .Where(obj=>IsBoundarySource(obj) && !obj.IsLocked && !obj.IsReference)
        .Select(obj=>(Object:obj,Inputs:exact?(topology.JoinResults.GetValueOrDefault(obj.Id)??[]):originals.Where(input=>
          (input.Current is not {IsDeleted:false} || input.Id==obj.Id) &&
          (topology.Filleting?SharedSpanDirection(input.Curve,(Curve)obj.Geometry,tolerance)!=0:
            OnBoundary(input.Curve,(Curve)obj.Geometry,tolerance))).Select(input=>input.Id).ToArray()))
        .Where(result=>exact?result.Inputs.Length>0 && result.Inputs.All(id=>topology.Originals.ContainsKey(id) &&
            doc.Objects.FindId(id) is not {IsDeleted:false}):result.Inputs.Length>=2 && (topology.Filleting ||
          JoinPreservesPath((Curve)result.Object.Geometry,result.Inputs.Select(id=>topology.Originals[id]).ToArray(),tolerance))).ToArray();
      var counts=results.SelectMany(result=>result.Inputs).GroupBy(id=>id).ToDictionary(group=>group.Key,group=>group.Count());
      var replacements=results.Where(result=>result.Inputs.All(id=>counts[id]==1))
        .SelectMany(result=>result.Inputs.Select(id=>(id,result.Object))).ToDictionary(pair=>pair.id,pair=>pair.Object);

      if(topology.Joining && replacements.Count>0)
        changed|=TransferJoinedNotches(doc,topology,replacements,ref undo);

      // A join can consume sources belonging to several independent allowance profiles.
      var batches=topology.Batches.Values.Select(saved=>(Saved:saved,Products:saved.Sources.Keys
        .Where(replacements.ContainsKey).Select(id=>replacements[id].Id).ToHashSet())).Where(item=>item.Products.Count>0).ToList();
      while(batches.Count>0)
      {
        var (first,products)=batches[0];
        batches.RemoveAt(0);
        var group=new List<SplitBatch>{first};
        for(int i=0;i<batches.Count;)
        {
          if(!products.Overlaps(batches[i].Products)){i++;continue;}
          products.UnionWith(batches[i].Products);
          group.Add(batches[i].Saved);
          batches.RemoveAt(i);
          i=0;
        }
        try
        {
          RebuildJoinedAllowance(doc,topology,group,replacements,products,ref undo);
          changed=true;
        }
        catch(Exception ex){ReportSeamFailure(ex);}
      }
    }
    catch(Exception ex){ReportSeamFailure(ex);}
    finally
    {
      if(undo!=0)doc.EndUndoRecord(undo);
      if(changed)doc.Views.Redraw();
    }
  }

  private static bool JoinPreservesPath(Curve joined,Curve[] before,double tolerance) =>
    Math.Abs(joined.GetLength()-before.Sum(curve=>curve.GetLength()))<=tolerance*before.Length &&
    OnTargets(joined,before,tolerance);

  private static bool TransferJoinedNotches(RhinoDoc doc,SourceTopologyTracking topology,
    IReadOnlyDictionary<Guid,RhinoObject> replacements,ref uint undo)
  {
    var joined=replacements.ToDictionary(pair=>pair.Key,pair=>(topology.Originals[pair.Key],pair.Value.Id));
    using var changes=new SeamChanges(doc);
    bool changed=false;
    foreach(var obj in doc.Objects.FindByUserString(MatchingNotches.CurveReferenceKey,"*",true)??[])
    {
      if(obj.IsDeleted || obj.IsReference || !MatchingNotches.HasJoinedSource(obj.Attributes,joined))continue;
      using var attributes=obj.Attributes.Duplicate();
      if(!MatchingNotches.RebindJoinedReference(doc,attributes,joined))continue;
      if(undo==0 && !doc.UndoRecordingIsActive && doc.UndoRecordingEnabled)undo=doc.BeginUndoRecord("Transfer joined source associations");
      changes.SetAttributes(obj.Id,attributes);
      changed=true;
    }
    changes.Complete();
    return changed;
  }

  private static void RebuildJoinedAllowance(RhinoDoc doc,SourceTopologyTracking topology,List<SplitBatch> group,
    IReadOnlyDictionary<Guid,RhinoObject> replacements,
    IReadOnlySet<Guid> joinedSources,ref uint undo)
  {
    var members=new Dictionary<Guid,RhinoObject>();
    foreach(var (id,old) in group.SelectMany(saved=>saved.Sources))
    {
      if(replacements.TryGetValue(id,out var product))members[product.Id]=product;
      else if(doc.Objects.FindId(id) is {IsDeleted:false,IsLocked:false,IsReference:false,Geometry:Curve} source &&
        GeometryBase.GeometryEquals(source.Geometry,old))members[id]=source;
      else throw new InvalidOperationException("Could not identify every source of the joined allowance.");
    }
    var outputs=group.SelectMany(saved=>EditableOutputs(doc,saved.Batch)).DistinctBy(obj=>obj.Id).ToArray();
    if(outputs.Select(obj=>obj.Attributes.LayerIndex).Distinct().Skip(1).Any())
      throw new InvalidOperationException("The joined allowances use different output layers.");
    SeamOptions Options(AllowanceProfile profile)=>Defaults with {Type=SeamType.Edge,Chamfer=profile.Chamfer??Defaults.Chamfer,
      ChamferAngle=profile.ChamferAngle??Defaults.ChamferAngle};
    var settings=Options(group[0].Profile);
    if(group.Skip(1).Select(saved=>Options(saved.Profile)).Any(other=>other.Chamfer!=settings.Chamfer ||
      settings.Chamfer && other.ChamferAngle!=settings.ChamferAngle))
      throw new InvalidOperationException("The joined allowances use different corner settings.");
    double tolerance=doc.ModelAbsoluteTolerance;
    var sources=members.Values.OrderBy(obj=>obj.Id).ToList();
    double factor=double.IsFinite(JoinToleranceFactor)&&JoinToleranceFactor>0?JoinToleranceFactor:BoundaryJoinToleranceFactor;
    var chains=JoinSeamSources(sources.Select(source=>(Curve)source.Geometry),tolerance*factor);
    if(chains.Length!=1)
    {
      foreach(var chain in chains)chain.Dispose();
      throw new InvalidOperationException("The joined sources do not form a single boundary.");
    }
    using var part=CaptureOutline(doc,chains[0],sources,chains[0].PointAtStart,group[0].Profile.OpenPlaneNormal,joinedSources);
    if(part.Sources.Length!=sources.Count)throw new InvalidOperationException("Could not assign the joined boundary sources.");

    var assigned=new double?[part.Edges.Count];
    int side=0;
    for(int i=0;i<part.Edges.Count;i++)
    {
      var edge=part.Edges[i];
      foreach(var saved in group)
        for(int j=0;j<saved.Part.Edges.Count;j++)
        {
          int sign=SharedSpanDirection(edge,saved.Part.Edges[j],tolerance);
          if(sign==0)continue;
          double width=saved.Distances[j];
          if(assigned[i] is double previous && previous!=width)
            throw new InvalidOperationException("One joined section spans different allowance widths.");
          assigned[i]=width;
          if(part.Outline.IsClosed || width<=0)continue;
          int current=saved.Side*sign*(saved.Part.Plane.Normal*part.Plane.Normal<0?-1:1);
          if(side!=0 && side!=current)throw new InvalidOperationException("The joined allowances are on different sides.");
          side=current;
        }
    }
    if(!InheritAdjacentWidths(assigned,part.Outline.IsClosed,out var distances) || !distances.Any(width=>width>0) ||
      !part.Outline.IsClosed && side==0)
      throw new InvalidOperationException("Could not match the allowance to the joined boundary.");
    if(!part.Outline.IsClosed)
    {
      part.OffsetSide=side;
      bool UseCap(Point3d point)
      {
        foreach(var saved in group.Where(saved=>!saved.Part.Outline.IsClosed))
        {
          if(point.DistanceTo(saved.Part.Outline.PointAtStart)<=tolerance)return saved.Profile.CapStart??DefaultOpenCap;
          if(point.DistanceTo(saved.Part.Outline.PointAtEnd)<=tolerance)return saved.Profile.CapEnd??DefaultOpenCap;
        }
        return DefaultOpenCap;
      }
      part.CapStart=UseCap(part.Outline.PointAtStart);
      part.CapEnd=UseCap(part.Outline.PointAtEnd);
    }
    if(undo==0 && !doc.UndoRecordingIsActive && doc.UndoRecordingEnabled)undo=doc.BeginUndoRecord("Update joined seam allowances");
    using var rollback=new SeamChanges(doc);
    if(topology.Joining && group.Count==1 && part.Outline.IsClosed==group[0].Part.Outline.IsClosed &&
      JoinPreservesPath(part.Outline,group[0].Sources.Values.ToArray(),tolerance))
    {
      RetainJoinedAllowance(doc,rollback,part,sources,distances,settings,outputs,group[0],joinedSources);
      rollback.Complete();
      SuppressTopologyRebuild(doc,topology,sources.Select(source=>source.Id));
      return;
    }
    StageSeamComponent(doc,rollback,part,sources,sources[0],distances,settings,outputs[0],useCommonGroups:true,joinedSources:joinedSources);
    foreach(var output in outputs)rollback.Delete(output);
    rollback.Complete();
    SuppressTopologyRebuild(doc,topology,sources.Select(source=>source.Id));
  }

  private static void SuppressTopologyRebuild(RhinoDoc doc,SourceTopologyTracking topology,IEnumerable<Guid> sources)
  {
    foreach(var id in sources)
    {
      topology.HandledSeamSources.Add(id);
      if(!PendingSourceChanges.TryGetValue(doc.RuntimeSerialNumber,out var pending))continue;
      pending.Connections.Remove(id);
      if(pending.Before.Remove(id,out var previous))previous.Dispose();
    }
  }

  private static void RetainJoinedAllowance(RhinoDoc doc,SeamChanges changes,Part part,List<RhinoObject> sources,
    double[] distances,SeamOptions settings,RhinoObject[] outputs,SplitBatch before,IReadOnlySet<Guid> joinedSources)
  {
    var root=sources[0];
    string rootId=root.Id.ToString("D");
    string owner=SourceIdentity(sources.Select(source=>source.Id));
    string profile=SerializeProfile(doc,part,root,distances,settings,part.OffsetSide,joinedSources);
    foreach(var source in sources)
    {
      using var attributes=source.Attributes.Duplicate();
      bool joined=joinedSources.Contains(source.Id);
      var style=joined?null:attributes.GetUserString(ImportedStyleKey);
      LinkFinishedSource(attributes,owner,rootId,joined?source.Id.ToString("D"):
        attributes.GetUserString(SourceCurveKey)??source.Id.ToString("D"));
      attributes.SetUserString(ImportedStyleKey,style);
      attributes.SetUserString(ProfileKey,profile);
      attributes.SetUserString(ProfileRootKey,source.Id==root.Id?"1":null);
      if(joined)attributes.SetUserString(JoinedSectionsKey,"1");
      changes.SetAttributes(source.Id,attributes);
    }
    foreach(var output in outputs)
    {
      using var attributes=output.Attributes.Duplicate();
      attributes.SetUserString(OwnerKey,owner);
      attributes.SetUserString(StampKey,part.Stamp);
      if(attributes.GetUserString(RoleKey)=="edge")
      {
        int[] matches=int.TryParse(attributes.GetUserString(EdgeKey),out int oldEdge) && oldEdge>=0 && oldEdge<before.Part.Edges.Count
          ?Enumerable.Range(0,part.Edges.Count).Where(index=>distances[index]==before.Distances[oldEdge] &&
            OnBoundary(before.Part.Edges[oldEdge],part.Edges[index],doc.ModelAbsoluteTolerance)).Take(2).ToArray():[];
        if(matches.Length==1)attributes.SetUserString(EdgeKey,matches[0].ToString(CultureInfo.InvariantCulture));
        else attributes.SetUserString(RoleKey,ImportedJoinedRole);
      }
      changes.SetAttributes(output.Id,attributes);
    }
  }

  private static void OnSourcesTransforming(object? sender,RhinoTransformObjectsEventArgs e)
  {
    if(e.ObjectsWillBeCopied)return;
    foreach(var obj in e.Objects.Concat(e.GripOwners))QueueSourceChange(obj);
  }

  private static void QueueSourceChange(RhinoObject obj,bool capturePrevious=true)
  {
    if(obj.Document is not {IsHeadless:false,UndoActive:false,RedoActive:false} doc ||
      obj.Attributes.GetUserString(OwnerKey)!=null || obj.Geometry is not Curve curve)return;
    bool linked=capturePrevious && obj.Attributes.GetUserString(SourceOwnerKey)!=null;
    bool connect=!ActiveTopologyChanges.ContainsKey(doc.RuntimeSerialNumber) && IsEndpointSource(obj);
    if(!linked && !connect)return;
    if(!PendingSourceChanges.TryGetValue(doc.RuntimeSerialNumber,out var changes))
      PendingSourceChanges[doc.RuntimeSerialNumber]=changes=new SourceChanges();
    if(connect)changes.Connections.Add(obj.Id);
    if(linked && !changes.Before.ContainsKey(obj.Id))changes.Before.Add(obj.Id,curve.DuplicateCurve());
  }

  private static void DiscardSourceChanges(uint document)
  {
    if(PendingSourceChanges.Remove(document,out var changes))changes.Dispose();
  }

  private static void UpdateSourceChanges(object? sender,EventArgs e)
  {
    if(PendingSourceChanges.Count==0 || RhinoApp.InCommand!=0)return;
    foreach(var number in PendingSourceChanges.Keys.ToArray())
    {
      var doc=RhinoDoc.FromRuntimeSerialNumber(number);
      if(doc==null){DiscardSourceChanges(number);continue;}
      if(doc.InCommand(false)==0)UpdateSourceChanges(doc);
    }
  }

  private static void UpdateSourceChanges(RhinoDoc doc)
  {
      if(doc.UndoActive || doc.RedoActive || ActiveTopologyChanges.ContainsKey(doc.RuntimeSerialNumber) ||
        !PendingSourceChanges.Remove(doc.RuntimeSerialNumber,out var changes))return;
      uint undo=0;
      bool changed=false;
      try
      {
        try { changed|=ExtendSeamBoundaries(doc,changes.Connections,ref undo); }
        catch(Exception ex){Log.Write(Section,$"Could not check connected seam sources: {ex}");}
        var batches=FindSeamBatches(doc,changes.Before.Keys.Select(doc.Objects.FindId).OfType<RhinoObject>());
        foreach(var batch in batches)
        {
          try
          {
            if(BoundaryIdentity(BatchSources(doc,batch)).Stamp==batch.Stamp)continue;
            if(undo==0 && !doc.UndoRecordingIsActive && doc.UndoRecordingEnabled)undo=doc.BeginUndoRecord("Update seam allowances");
            changed|=RebuildSeam(doc,batch,UnchangedEdit,true,previousSources:changes.Before);
          }
          catch(Exception ex){ReportSeamFailure(ex);}
        }
      }
      catch(Exception ex){ReportSeamFailure(ex);}
      finally
      {
        changes.Dispose();
        if(undo!=0)doc.EndUndoRecord(undo);
        if(changed)doc.Views.Redraw();
      }
  }

  private static Plan BuildPlan(Part part, Existing existing, SeamOptions settings, double tolerance)
  {
    try { return BuildJoinedPlan(part, existing, settings, tolerance); }
    catch (InvalidOperationException failure) when (part.Outline.IsClosed)
    {
      return BuildEnvelope(part, existing, settings, tolerance, failure as AllowanceLocationFailure);
    }
  }

  private static Plan BuildJoinedPlan(Part part, Existing existing, SeamOptions settings, double tolerance)
  {
    int count = part.Edges.Count;
    var cuts = existing.Curves.Select(curve => curve?.DuplicateCurve()).ToArray();
    var distances = existing.Distances.ToArray();
    var plan = new Plan();
    int currentEdge = -1;
    bool atCorner = false;
    try
    {
      bool closed=part.Outline.IsClosed;
      int side=closed?DefaultOpenSide:part.OffsetSide;
      if(!closed&&settings.Type==SeamType.Edge&&Enumerable.Range(0,count).Any(i=>!part.Includes(i)&&distances[i]>0))
      {
        if(settings.Allowance==0&&existing.OpenSide!=0)side=existing.OpenSide;
        else if(existing.OpenSide!=side)throw new InvalidOperationException("Switch the side of existing neighboring allowances in Part mode.");
      }
      var outwardNormal=part.Plane.Normal*side;
      for (int i = 0; i < count; i++)
      {
        currentEdge = i;
        if (settings.Type == SeamType.Edge && !part.Includes(i))
        {
          if (cuts[i] == null && distances[i] > 0) cuts[i] = OffsetEdge(part.Edges[i], part.Plane, distances[i], tolerance,side);
          continue;
        }
        var replacement = settings.Allowance == 0 ? part.Edges[i].DuplicateCurve() : OffsetEdge(part.Edges[i], part.Plane, settings.Allowance, tolerance,side);
        cuts[i]?.Dispose(); cuts[i] = replacement; distances[i] = settings.Allowance;
        plan.AffectedEdges++;
      }
      atCorner = true;
      if (!(count == 1 && part.Edges[0].IsClosed))
        for (int i = 0; i < (closed?count:count-1); i++)
        {
          currentEdge = i;
          int next = (i + 1) % count;
          var before = cuts[i]; var after = cuts[next];
          var vertex = part.Edges[i].PointAtEnd;
          bool beforeAllowance = before != null && distances[i] > 0;
          bool afterAllowance = after != null && distances[next] > 0;
          if (!beforeAllowance && !afterAllowance) continue;
          if (!beforeAllowance || !afterAllowance)
          {
            int index = beforeAllowance ? i : next;
            bool start = !beforeAllowance;
            var tangent = start ? part.Edges[index].TangentAtStart : part.Edges[index].TangentAtEnd;
            var trimmed = SliceEnd(cuts[index]!, start, new Plane(vertex, tangent), distances[index] * CornerReach, tolerance);
            Replace(cuts, index, trimmed);
            var end = start ? trimmed.PointAtStart : trimmed.PointAtEnd;
            if (vertex.DistanceTo(end) > tolerance)
              plan.Pieces.Add(new Piece(new LineCurve(vertex, end), "cap", i, distances[index]));
            continue;
          }
          double allowance = Math.Max(distances[i], distances[next]);
          var incoming = Unit(part.Edges[i].TangentAtEnd);
          var outgoing = Unit(part.Edges[next].TangentAtStart);
          var chamfer = settings.Chamfer && IsPointy(incoming, outgoing, outwardNormal, settings.ChamferAngle);
          if (chamfer)
          {
            var direction = Unit(Outward(incoming, outwardNormal) + Outward(outgoing, outwardNormal));
            var section = new Plane(vertex + direction * allowance, direction);
            Replace(cuts, i, SliceEnd(before!, false, section, allowance * CornerReach, tolerance));
            Replace(cuts, next, SliceEnd(after!, true, section, allowance * CornerReach, tolerance));
          }
          else if (incoming * outgoing >= KinkCosine)
          {
            // Parallel unequal allowances form the perpendicular step shown in the source pattern.
            var section = new Plane(vertex, Unit(incoming + outgoing));
            Replace(cuts, i, SliceEnd(before!, false, section, allowance * CornerReach, tolerance));
            Replace(cuts, next, SliceEnd(after!, true, section, allowance * CornerReach, tolerance));
          }
          else
          {
            var joined = JoinEnds(before!, after!, vertex, part, allowance * CornerReach, tolerance);
            Replace(cuts, i, joined.Before); Replace(cuts, next, joined.After);
          }
          var a = cuts[i]!.PointAtEnd; var b = cuts[next]!.PointAtStart;
          if (a.DistanceTo(b) > tolerance)
            plan.Pieces.Add(new Piece(new LineCurve(a, b), chamfer ? "chamfer" : "join", i, allowance));
        }
      currentEdge = -1;
      if(!closed)
      {
        if(part.CapStart)CapEnd(0,true);
        if(part.CapEnd)CapEnd(count-1,false);
      }
      void CapEnd(int index,bool start)
      {
        if(cuts[index] is not {} cut||distances[index]<=0)return;
        var edge=part.Edges[index];
        var vertex=start?edge.PointAtStart:edge.PointAtEnd;
        var tangent=start?edge.TangentAtStart:edge.TangentAtEnd;
        var trimmed=SliceEnd(cut,start,new Plane(vertex,tangent),distances[index]*CornerReach,tolerance);
        Replace(cuts,index,trimmed);
        var end=start?trimmed.PointAtStart:trimmed.PointAtEnd;
        if(vertex.DistanceTo(end)>tolerance)plan.Pieces.Add(new Piece(new LineCurve(vertex,end),"cap",index,distances[index]));
      }
      for (int i = 0; i < count; i++)
        if (cuts[i] != null)
        { plan.Pieces.Add(new Piece(cuts[i]!, "edge", i, distances[i])); cuts[i] = null; }
      ValidatePlan(part, plan, tolerance);
      plan.Allowances=distances;
      plan.OffsetSide=side;
      return plan;
    }
    catch (InvalidOperationException ex) when (currentEdge >= 0 && part.Outline.IsClosed)
    { plan.Dispose(); throw new AllowanceLocationFailure(ex, currentEdge, atCorner); }
    catch { plan.Dispose(); throw; }
    finally { foreach (var curve in cuts) curve?.Dispose(); }
  }

  private static IEnumerable<DartMouth> DartMouths(Part part, double[] distances, double tolerance)
  {
    var edges = part.Edges;
    var normal = part.Plane.Normal;
    if (edges.Count < 4) yield break;
    for (int first = 0; first < edges.Count; first++)
    {
      int before = (first + edges.Count - 1) % edges.Count, second = (first + 1) % edges.Count, after = (first + 2) % edges.Count;
      if (distances[before] <= 0 || distances[first] <= 0 || distances[second] <= 0 || distances[after] <= 0) continue;
      var a = edges[first]; var b = edges[second];
      var intoTip = Unit(a.TangentAtEnd); var outOfTip = Unit(b.TangentAtStart);
      // A dart is an acute recess between two outward turns at its mouth.
      if (intoTip * outOfTip >= 0 || Vector3d.CrossProduct(intoTip, outOfTip) * normal > RhinoMath.ZeroTolerance ||
          Vector3d.CrossProduct(Unit(edges[before].TangentAtEnd), Unit(a.TangentAtStart)) * normal <= RhinoMath.ZeroTolerance ||
          Vector3d.CrossProduct(Unit(b.TangentAtEnd), Unit(edges[after].TangentAtStart)) * normal <= RhinoMath.ZeroTolerance) continue;
      var opening = b.PointAtEnd - a.PointAtStart;
      if (opening.Length <= tolerance || !opening.Unitize()) continue;
      var middle = a.PointAtStart + (b.PointAtEnd - a.PointAtStart) * 0.5;
      var tip = a.PointAtEnd - middle;
      if ((tip - opening * (tip * opening)).Length <= tolerance ||
          part.Outline.Contains(middle, part.Plane, tolerance) == PointContainment.Inside) continue;
      yield return new DartMouth(before, first, second, after);
    }
  }

  private static Curve DartBridgeRegion(Part part, DartMouth dart, Curve before, Curve after, double tolerance)
  {
    var first = part.Edges[dart.First];
    var second = part.Edges[dart.Second];
    using var exit = new LineCurve(second.PointAtEnd, after.PointAtStart);
    using var bridge = new LineCurve(after.PointAtStart, before.PointAtEnd);
    using var enter = new LineCurve(before.PointAtEnd, first.PointAtStart);
    var pieces = new[] { first, second, exit, bridge, enter };
    var joined = Curve.JoinCurves(pieces.Where(curve => curve.GetLength() > tolerance), tolerance);
    if (joined is { Length: 1 } && joined[0].IsClosed) return joined[0];
    if (joined != null) foreach (var curve in joined) curve.Dispose();
    throw new InvalidOperationException("Cannot make a closed straight bridge across the dart.");
  }

  private static Plan BuildEnvelope(Part part, Existing existing, SeamOptions settings, double tolerance, AllowanceLocationFailure? failure)
  {
    int count = part.Edges.Count;
    var distances = existing.Distances.ToArray();
    var cuts = new Curve?[count];
    var regions = new List<Curve>();
    var plan = new Plan();
    Curve[]? union = null;
    try
    {
      for (int i = 0; i < count; i++)
      {
        bool selected = settings.Type == SeamType.Part || part.Includes(i);
        if (selected) { distances[i] = settings.Allowance; plan.AffectedEdges++; }
      }
      var darts = DartMouths(part, distances, tolerance).ToArray();
      var bridges = new List<DartMouth>();
      var skipped = new HashSet<int>();
      bool Bridge(DartMouth dart)
      {
        if (skipped.Contains(dart.Before) || skipped.Contains(dart.After) || skipped.Contains(dart.First) || skipped.Contains(dart.Second) ||
            bridges.Any(other => dart.IsFlank(other.Before) || dart.IsFlank(other.After))) return false;
        bridges.Add(dart);
        skipped.Add(dart.First); skipped.Add(dart.Second);
        return true;
      }
      if (failure != null)
        foreach (var dart in darts.Where(dart => failure.Corner ? dart.ContainsCorner(failure.Edge) : dart.IsFlank(failure.Edge)))
          Bridge(dart);

      for (int i = 0; i < count; i++)
      {
        if (distances[i] <= 0 || skipped.Contains(i)) continue;
        bool selected = settings.Type == SeamType.Part || part.Includes(i);
        try
        {
          cuts[i] = !selected && existing.Curves[i] != null
            ? existing.Curves[i]!.DuplicateCurve() : OffsetEdge(part.Edges[i], part.Plane, distances[i], tolerance);
        }
        catch (InvalidOperationException) when (darts.Any(dart => dart.IsFlank(i) && Bridge(dart))) { }
      }
      foreach (var dart in darts)
      {
        if (skipped.Contains(dart.First) || skipped.Contains(dart.Second)) continue;
        if (cuts[dart.First] is not {} first || cuts[dart.Second] is not {} second) continue;
        try
        {
          double reach = Math.Max(distances[dart.First], distances[dart.Second]) * CornerReach;
          var joined = JoinEnds(first, second, part.Edges[dart.First].PointAtEnd, part, reach, tolerance);
          joined.Before.Dispose(); joined.After.Dispose();
        }
        catch (InvalidOperationException) { Bridge(dart); }
      }
      foreach (int shoulder in bridges.SelectMany(dart => new[] { dart.Before, dart.After }).Distinct())
      {
        // Use the original side offset at the mouth, not a retained miter or chamfer extended past it.
        if (settings.Type == SeamType.Edge && !part.Includes(shoulder) && existing.Curves[shoulder] != null)
          Replace(cuts, shoulder, OffsetEdge(part.Edges[shoulder], part.Plane, distances[shoulder], tolerance));
      }
      foreach (var dart in bridges)
      {
        regions.Add(DartBridgeRegion(part, dart, cuts[dart.Before]!, cuts[dart.After]!, tolerance));
        Log.Write(Section, $"Straight dart bridge flanks={dart.First},{dart.Second} from={cuts[dart.Before]!.PointAtEnd} to={cuts[dart.After]!.PointAtStart}");
      }
      for (int i = 0; i < count; i++)
      {
        int next = (i + 1) % count;
        if (skipped.Contains(i) || skipped.Contains(next)) continue;
        var vertex = part.Edges[i].PointAtEnd;
        var incoming = Unit(part.Edges[i].TangentAtEnd);
        var outgoing = Unit(part.Edges[next].TangentAtStart);
        if (cuts[i] == null || cuts[next] == null)
        {
          int edge = cuts[i] != null ? i : next;
          if (cuts[edge] == null) continue;
          bool start = edge == next;
          Replace(cuts, edge, SliceEnd(cuts[edge]!, start, new Plane(vertex, start ? outgoing : incoming), distances[edge] * CornerReach, tolerance));
          continue;
        }
        double distance = Math.Max(distances[i], distances[next]);
        double turn = Vector3d.CrossProduct(incoming, outgoing) * part.Plane.Normal;
        if (turn < -RhinoMath.ZeroTolerance) continue; // Boolean union trims concave overlaps, including closed darts.
        if (settings.Chamfer && IsPointy(incoming, outgoing, part.Plane.Normal, settings.ChamferAngle))
        {
          var direction = Unit(Outward(incoming, part.Plane.Normal) + Outward(outgoing, part.Plane.Normal));
          var section = new Plane(vertex + direction * distance, direction);
          Replace(cuts, i, SliceEnd(cuts[i]!, false, section, distance * CornerReach, tolerance));
          Replace(cuts, next, SliceEnd(cuts[next]!, true, section, distance * CornerReach, tolerance));
        }
        else if (incoming * outgoing >= KinkCosine)
        {
          var section = new Plane(vertex, Unit(incoming + outgoing));
          Replace(cuts, i, SliceEnd(cuts[i]!, false, section, distance * CornerReach, tolerance));
          Replace(cuts, next, SliceEnd(cuts[next]!, true, section, distance * CornerReach, tolerance));
        }
        else
        {
          var joined = JoinEnds(cuts[i]!, cuts[next]!, vertex, part, distance * CornerReach, tolerance, allowInterior: true);
          Replace(cuts, i, joined.Before); Replace(cuts, next, joined.After);
        }
        var a = cuts[i]!.PointAtEnd; var b = cuts[next]!.PointAtStart;
        if (Vector3d.CrossProduct(a - vertex, b - vertex).Length > tolerance * tolerance)
          regions.Add(new PolylineCurve([vertex, a, b, vertex]));
      }
      regions.Add(part.Outline.DuplicateCurve());
      for (int i = 0; i < count; i++)
      {
        if (skipped.Contains(i) || cuts[i] is not {} cut) continue;
        using var reverse = cut.DuplicateCurve(); reverse.Reverse();
        var source = part.Edges[i];
        var pieces = new List<Curve> { source.DuplicateCurve() };
        try
        {
          if (source.PointAtEnd.DistanceTo(cut.PointAtEnd) > tolerance) pieces.Add(new LineCurve(source.PointAtEnd, cut.PointAtEnd));
          pieces.Add(reverse.DuplicateCurve());
          if (cut.PointAtStart.DistanceTo(source.PointAtStart) > tolerance) pieces.Add(new LineCurve(cut.PointAtStart, source.PointAtStart));
          var joined = Curve.JoinCurves(pieces, tolerance);
          if (joined?.Length != 1 || !joined[0].IsClosed)
          { if (joined != null) foreach (var curve in joined) curve.Dispose(); throw new InvalidOperationException("Cannot close an exact allowance strip around this edge."); }
          regions.Add(joined[0]);
        }
        finally { foreach (var curve in pieces) curve.Dispose(); }
      }
      union = Curve.CreateBooleanUnion(regions, tolerance);
      if (union?.Length != 1 || !union[0].IsClosed)
        throw new InvalidOperationException("The seam envelope is disconnected or ambiguous; no geometry was changed.");
      var boundary = union[0].DuplicateSegments();
      if (boundary == null || boundary.Length == 0) boundary = [union[0].DuplicateCurve()];
      var outside = new List<Curve>();
      try
      {
        foreach (var curve in boundary)
        {
          var hits = Intersection.CurveCurve(curve, part.Outline, tolerance, tolerance);
          double epsilon = Math.Abs(curve.Domain.Length) * ParameterFraction;
          var parameters = (hits?.SelectMany(hit => hit.IsOverlap
              ? new[] { hit.OverlapA.T0, hit.OverlapA.T1 } : new[] { hit.ParameterA }) ?? [])
            .Where(t => t > curve.Domain.T0 + epsilon && t < curve.Domain.T1 - epsilon).OrderBy(t => t)
            .Aggregate(new List<double>(), (values, t) =>
              { if (values.Count == 0 || t - values[^1] > epsilon) values.Add(t); return values; });
          foreach (var fragment in TrimSections(curve, parameters))
            if (fragment.GetLength() > tolerance && !OnBoundary(fragment, part.Outline, tolerance)) outside.Add(fragment);
            else fragment.Dispose();
        }
        var output = Curve.JoinCurves(outside, tolerance) ?? [];
        foreach (var curve in output) plan.Pieces.Add(new Piece(curve, "envelope", 0, distances.Max()));
        if (plan.Pieces.Count == 0 && distances.Any(distance => distance > 0))
          throw new InvalidOperationException("Rhino did not produce an outward allowance boundary.");
      }
      finally { foreach (var curve in outside.Concat(boundary)) curve.Dispose(); }
      plan.Allowances = distances;
      ValidatePlan(part, plan, tolerance);
      return plan;
    }
    catch { plan.Dispose(); throw; }
    finally
    {
      foreach (var curve in cuts) curve?.Dispose();
      foreach (var curve in regions) curve.Dispose();
      if (union != null) foreach (var curve in union) curve.Dispose();
    }
  }

  private static Vector3d Unit(Vector3d vector)
  { if (!vector.Unitize()) throw new InvalidOperationException("A boundary tangent is degenerate."); return vector; }
  private static Vector3d Outward(Vector3d tangent, Vector3d normal) => Unit(Vector3d.CrossProduct(tangent, normal));
  private static double Distance(Curve curve, Point3d point) => point.IsValid && curve.ClosestPoint(point, out double t)
    ? curve.PointAt(t).DistanceTo(point) : double.PositiveInfinity;
  private static bool IsPointy(Vector3d incoming, Vector3d outgoing, Vector3d normal, double angle = ChamferInteriorDegrees) => angle > 0 &&
    Vector3d.CrossProduct(incoming, outgoing) * normal > RhinoMath.ZeroTolerance &&
    180 - Math.Acos(Math.Clamp(incoming * outgoing, -1, 1)) * 180 / Math.PI <= angle + 1e-9;
  private static void Replace(Curve?[] curves, int index, Curve replacement)
  { curves[index]?.Dispose(); curves[index] = replacement; }

  private static Curve OffsetEdge(Curve edge, Plane plane, double distance, double tolerance,int side=DefaultOpenSide)
  {
    if (!edge.NormalizedLengthParameter(0.5, out var t)) throw new InvalidOperationException("Cannot measure a finished edge.");
    var directionPoint = edge.PointAt(t) + Outward(edge.TangentAt(t), plane.Normal) * (distance*side);
    var offsets = edge.Offset(directionPoint, plane.Normal, distance, tolerance, CurveOffsetCornerStyle.Sharp);
    if (offsets == null || offsets.Length == 0) throw new InvalidOperationException("Rhino could not offset this edge; try a smaller allowance.");
    try
    {
      var joined = Curve.JoinCurves(offsets, tolerance);
      if (joined == null || joined.Length != 1)
      { if (joined != null) foreach (var curve in joined) curve.Dispose(); throw new InvalidOperationException("The offset is disconnected; no partial seam was created."); }
      var result = joined[0];
      if (edge.IsClosed && !result.IsClosed)
      { result.Dispose(); throw new InvalidOperationException("Rhino returned an open offset for this closed section; no partial seam was created."); }
      if (result.TangentAt(result.Domain.Mid) * edge.TangentAt(t) < 0) result.Reverse();
      return result;
    }
    finally { foreach (var curve in offsets) curve.Dispose(); }
  }

  private static Curve Extended(Curve curve, bool start, double reach)
  {
    return curve.Extend(start ? CurveEnd.Start : CurveEnd.End, reach,
      CornerExtensionStyle)
      ?? curve.DuplicateCurve();
  }

  private static Curve TrimEnd(Curve curve, bool start, double parameter)
  {
    double epsilon = Math.Max(Math.Abs(curve.Domain.Length) * ParameterFraction, RhinoMath.ZeroTolerance);
    if (Math.Abs(parameter - (start ? curve.Domain.T0 : curve.Domain.T1)) <= epsilon) return curve.DuplicateCurve();
    var domain = start ? new Interval(parameter, curve.Domain.T1) : new Interval(curve.Domain.T0, parameter);
    if (domain.Length <= epsilon) throw new InvalidOperationException("Allowance consumes an entire edge; try a smaller distance.");
    return curve.Trim(domain) ?? throw new InvalidOperationException("Cannot trim the seam without changing its shape.");
  }

  private static Curve SliceEnd(Curve curve, bool start, Plane section, double reach, double tolerance)
  {
    using var extended = Extended(curve, start, reach);
    var hits = Intersection.CurvePlane(extended, section, tolerance);
    double epsilon = Math.Abs(extended.Domain.Length) * ParameterFraction;
    var candidates = hits?.Where(hit => hit.IsPoint && (start ? hit.ParameterA < extended.Domain.T1 - epsilon : hit.ParameterA > extended.Domain.T0 + epsilon))
      .OrderBy(hit => hit.PointA.DistanceTo(start ? curve.PointAtStart : curve.PointAtEnd)).ToArray();
    if (candidates == null || candidates.Length == 0) throw new InvalidOperationException("Cannot reach an end cap/chamfer by trimming or extending this seam.");
    return TrimEnd(extended, start, candidates[0].ParameterA);
  }

  private static (Curve Before, Curve After) JoinEnds(Curve before, Curve after, Point3d vertex, Part part, double reach, double tolerance, bool allowInterior = false)
  {
    if (before.PointAtEnd.DistanceTo(after.PointAtStart) <= tolerance)
      return (before.DuplicateCurve(), after.DuplicateCurve());
    using var a = Extended(before, false, reach);
    using var b = Extended(after, true, reach);
    var hits = Intersection.CurveCurve(a, b, tolerance, tolerance);
    var candidates = hits?.Where(hit => hit.IsPoint && hit.ParameterA > a.Domain.T0 && hit.ParameterB < b.Domain.T1 &&
      hit.PointA.DistanceTo(vertex) <= reach && (allowInterior || !part.Outline.IsClosed || part.Outline.Contains(hit.PointA, part.Plane, tolerance) != PointContainment.Inside))
      .OrderBy(hit => hit.PointA.DistanceTo(vertex)).ToArray();
    if (candidates == null || candidates.Length == 0)
    {
      Log.Write(Section, $"Corner join rejected vertex={vertex} reach={reach:G17} envelope={allowInterior} before={before.GetType().Name} extendedEnd={a.PointAtEnd} after={after.GetType().Name} extendedStart={b.PointAtStart} hits={hits?.Count ?? 0}");
      throw new InvalidOperationException("Neighbor allowances cannot be joined by trimming/extending alone.");
    }
    Curve first = TrimEnd(a, false, candidates[0].ParameterA);
    try { return (first, TrimEnd(b, true, candidates[0].ParameterB)); }
    catch { first.Dispose(); throw; }
  }

  private static void ValidatePlan(Part part, Plan plan, double tolerance)
  {
    foreach (var piece in plan.Pieces)
    {
      if (!piece.Curve.IsValid || piece.Curve.GetLength() <= tolerance) throw new InvalidOperationException("The seam contains a degenerate section.");
      using var self = Intersection.CurveSelf(piece.Curve, tolerance);
      if (self != null && self.Any(hit => !ClosureContact(piece.Curve, hit, tolerance)))
        throw new InvalidOperationException("An offset section crosses itself; try a smaller allowance.");
      if (piece.Role == "edge" && piece.Allowance == 0) continue;
      using var sourceHits = Intersection.CurveCurve(piece.Curve, part.Outline, tolerance, tolerance);
      if (sourceHits != null && sourceHits.Any(hit => hit.IsOverlap || hit.IsPoint &&
        (piece.Role is not ("cap" or "envelope") || hit.PointA.DistanceTo(piece.Curve.PointAtStart) > tolerance && hit.PointA.DistanceTo(piece.Curve.PointAtEnd) > tolerance)))
        throw new InvalidOperationException("The allowance crosses the finished boundary; try a smaller distance.");
    }
    if (plan.Pieces.Count < 2) return;
    var bounds = plan.Pieces.Select(piece => piece.Curve.GetBoundingBox(true)).ToArray();
    for (int i = 0; i < plan.Pieces.Count; i++)
      for (int j = 0; j < i; j++)
      {
        var a = plan.Pieces[i].Curve; var b = plan.Pieces[j].Curve;
        if (!BoundingBox.Intersection(bounds[i], bounds[j]).IsValid) continue;
        using var hits = Intersection.CurveCurve(a, b, tolerance, tolerance);
        if (hits != null && hits.Any(hit => hit.IsOverlap || hit.IsPoint &&
          !(NearEnd(a, hit.PointA, tolerance) && NearEnd(b, hit.PointB, tolerance))))
          throw new InvalidOperationException("Allowance sections cross or overlap; try a smaller distance.");
      }
  }
  private static bool NearEnd(Curve curve, Point3d point, double tolerance) =>
    point.DistanceTo(curve.PointAtStart) <= tolerance || point.DistanceTo(curve.PointAtEnd) <= tolerance;

  private static bool ClosureContact(Curve curve, IntersectionEvent hit, double tolerance)
  {
    double epsilon = Math.Abs(curve.Domain.Length) * ParameterFraction;
    return hit.IsPoint && curve.IsClosed && hit.PointA.DistanceTo(curve.PointAtStart) <= tolerance &&
      (Math.Abs(hit.ParameterA - curve.Domain.T0) <= epsilon && Math.Abs(hit.ParameterB - curve.Domain.T1) <= epsilon ||
       Math.Abs(hit.ParameterB - curve.Domain.T0) <= epsilon && Math.Abs(hit.ParameterA - curve.Domain.T1) <= epsilon);
  }

  internal static Point3d[] FindFinishedCrossings(Curve outline, double tolerance)
  {
    // A narrow dart can be within model tolerance on both sides of its tip without crossing.
    var contacts = Intersection.CurveSelf(outline, tolerance);
    if (contacts == null || !contacts.Any(hit => !ClosureContact(outline, hit, tolerance))) return [];

    double confirmationTolerance = Math.Min(tolerance, Math.Max(RhinoMath.ZeroTolerance, tolerance * SelfIntersectionConfirmationFactor));
    var confirmed = confirmationTolerance < tolerance ? Intersection.CurveSelf(outline, confirmationTolerance) : contacts;
    return confirmed == null ? [] : confirmed.Where(hit => !ClosureContact(outline, hit, confirmationTolerance))
      .SelectMany(hit => hit.IsOverlap ? new[] { hit.PointA, hit.PointA2 } : [hit.PointA]).Distinct().ToArray();
  }

  private static bool NeedsOpenSide(Part part)=>!part.Outline.IsClosed&&_settings.Allowance>0;

  private static int SideAt(Curve edge,Plane plane,Point3d point,double tolerance)
  {
    if(!edge.ClosestPoint(point,out double t))return 0;
    var right=Vector3d.CrossProduct(edge.TangentAt(t),plane.Normal);
    if(!right.Unitize())return 0;
    double distance=(point-edge.PointAt(t))*right;
    return Math.Abs(distance)<=tolerance?0:Math.Sign(distance);
  }

  private static int InferOpenSide(Part part,IEnumerable<Curve> outputs,double tolerance)
  {
    var sides=outputs.SelectMany(curve=>Enumerable.Range(1,ConfiguredMatchSamples)
      .Select(i=>SideAt(part.Outline,part.Plane,curve.PointAtNormalizedLength((double)i/(ConfiguredMatchSamples+1)),tolerance)))
      .Where(side=>side!=0).Distinct().Take(2).ToArray();
    return sides.Length==1?sides[0]:0;
  }

  private static PreparedSeam? PickOpenSide(RhinoDoc doc,Part part)
  {
    int[] edges=PreviewEdges(part,part.SelectedEdges?.ToArray());
    using(var existing=new Existing(part.Edges.Count))
    {
      ReadExisting(doc,part,existing);
      if(existing.OpenSide!=0)part.OffsetSide=existing.OpenSide;
    }
    using var highlight=new PreviewDisplay.ObjectHighlighter(doc){RedrawOnChange=false};
    var sources=edges.ToDictionary(_=>Guid.NewGuid(),index=>(GeometryBase)part.Edges[index]);
    highlight.SetObjects(sources.Keys,sources);
    using var preview=new SeamPreview(doc);
    var targets=new[]{new BoxTarget(part,edges)};
    int Choose(Point3d point)
    {
      var nearest=edges.Select(index=>part.Edges[index]).MinBy(edge=>Distance(edge,point))!;
      return SideAt(nearest,part.Plane,point,doc.ModelAbsoluteTolerance);
    }
    while(true)
    {
      using var getter=new GetPoint();
      getter.FullFrameRedrawDuringGet=true;
      getter.SetCommandPrompt("Click the allowance side, FlipSide, or press Enter to use the preview");
      getter.AcceptNothing(true);
      getter.PermitObjectSnap(false);getter.EnableObjectSnapCursors(false);
      getter.Constrain(part.Plane,false);
      int flip=getter.AddOption("FlipSide");
      getter.MouseMove+=(_,e)=>
      {
        int side=Choose(e.Point);
        if(side==0||side==part.OffsetSide)return;
        part.OffsetSide=side;
        if(preview.Show(targets))doc.Views.Redraw();
      };
      preview.Show(targets);doc.Views.Redraw();
      var result=getter.Get();
      if(result==GetResult.Option&&getter.Option()?.Index==flip){part.OffsetSide=-part.OffsetSide;continue;}
      if(result==GetResult.Point)
      {int picked=Choose(getter.Point());if(picked!=0)part.OffsetSide=picked;}
      if(result is not (GetResult.Point or GetResult.Nothing))return null;
      if(preview.Take(part,edges) is {} prepared)return prepared;
      RhinoApp.WriteLine("vSeam: "+(preview.LastError??"No valid offset was found on that side."));
    }
  }

  private static PartSelection? PickPart(RhinoDoc doc, RunMode mode, bool preselect, out Result result, out HistoryRequest? historyRequest, out bool edit)
  {
    var setupTimer = System.Diagnostics.Stopwatch.StartNew();
    historyRequest = null;
    edit = false;
    if (preselect)
    {
      var preselected=doc.Objects.GetSelectedObjects(false,false).Where(obj=>obj.Geometry is Curve&&!IsLabelObject(obj)).ToArray();
      var selected=preselected.Where(obj=>obj.Attributes.GetUserString(OwnerKey)==null).ToArray();
      foreach (var source in preselected)
      {
        try
        {
          var part = CaptureBoundary(doc, source, ((Curve)source.Geometry).PointAtNormalizedLength(0.5),selected);
          doc.Objects.UnselectAll(); result = Result.Success; return new PartSelection([part]);
        }
        catch (Exception ex) { Log.Write(Section, $"Preselected boundary rejected id={source.Id}: {ex.Message}"); }
      }
    }
    doc.Objects.UnselectAll();
    Rhino.Display.RhinoViewport? lastViewport = null;
    System.Drawing.Point lastPixel = default;
    while (true)
    {
      using var getter = new GetPoint();
      getter.FullFrameRedrawDuringGet = true; // DynamicDraw's cached background cannot reflect a changing cull set.
      getter.PermitObjectSnap(PickerObjectSnaps);
      getter.EnableObjectSnapCursors(PickerObjectSnaps);
      using var picker = new PartPicker(doc);
      using var highlight = new PreviewDisplay.ObjectHighlighter(doc) { RedrawOnChange = false };
      using var boundaryErrors = new PreviewDisplay.ObjectHighlighter(doc, BoundaryErrorHighlightStyle) { RedrawOnChange = false };
      using var preview = new SeamPreview(doc);
      var highlightIds = new Dictionary<Curve, Guid>(ReferenceEqualityComparer.Instance);
      var shownSources = new HashSet<Curve>(ReferenceEqualityComparer.Instance);
      IReadOnlyDictionary<Guid, GeometryBase>? shownErrors = null;
      void Show(IReadOnlyList<BoxTarget> targets)
      {
        var curves = targets.SelectMany(target => _settings.Type == SeamType.Part
          ? new[] { target.Part.Outline } : PreviewEdges(target.Part, target.Edges).Select(i => target.Part.Edges[i])).ToHashSet<Curve>(ReferenceEqualityComparer.Instance);
        bool changed = !shownSources.SetEquals(curves) || !ReferenceEquals(shownErrors, picker.ErrorGeometry);
        shownErrors = picker.ErrorGeometry;
        boundaryErrors.SetObjects(shownErrors.Keys, shownErrors);
        shownSources = curves;
        var geometry = curves.ToDictionary(curve =>
        {
          if (!highlightIds.TryGetValue(curve, out var id)) highlightIds[curve] = id = Guid.NewGuid();
          return id;
        }, curve => (GeometryBase)curve);
        highlight.SetObjects(geometry.Keys, geometry);
        if (preview.Show(targets.Where(target=>!NeedsOpenSide(target.Part)).ToArray()) || changed) doc.Views.Redraw();
      }
      Rhino.Display.RhinoViewport? clickedViewport = null;
      System.Drawing.Point clickedPoint = default;
      System.Drawing.Point boxEnd = default;
      bool dragging = false;
      long previewTick = 0;
      getter.SetCommandPrompt(_settings.Type == SeamType.Part ? "Click a finished boundary or inside a closed part. Enter when done" : "Select finished edge between kinks. Enter when done");
      getter.AcceptNothing(true);
      getter.AcceptNumber(true, true);
      getter.AcceptString(true);
      getter.AcceptCustomMessage(true);
      getter.MouseMove += (_, e) =>
      {
        lastViewport = e.Viewport; lastPixel = e.WindowPoint;
        if (clickedViewport?.Id == e.Viewport.Id && e.LeftButtonDown)
        {
          boxEnd = e.WindowPoint;
          dragging |= Math.Abs(boxEnd.X - clickedPoint.X) >= ConfiguredBoxDragThresholdPixels || Math.Abs(boxEnd.Y - clickedPoint.Y) >= ConfiguredBoxDragThresholdPixels;
          if (dragging)
          {
            if (System.Environment.TickCount64 - previewTick >= ConfiguredBoxPreviewIntervalMilliseconds)
            {
              var targets = picker.ResolveBox(e.Viewport, SelectionRectangle(clickedPoint, boxEnd), boxEnd.X < clickedPoint.X);
              Show(targets);
              previewTick = System.Environment.TickCount64;
            }
            return;
          }
        }
        var hovered = picker.Resolve(e.Viewport, e.WindowPoint, preview.Replaced);
        Show(hovered == null ? [] : [new BoxTarget(hovered, [])]);
      };
      getter.MouseDown += (_, e) => { clickedViewport = e.Viewport; clickedPoint = boxEnd = e.WindowPoint; dragging = false; previewTick = 0; };
      getter.DynamicDraw += (_, e) =>
      {
        if (dragging && clickedViewport?.Id == e.Viewport.Id)
          e.Display.Draw2dRectangle(SelectionRectangle(clickedPoint, boxEnd), BoxColor, ConfiguredBoxLineThicknessPixels, System.Drawing.Color.Transparent);
      };
      var controls = new Controls(getter);
      int editIndex = getter.AddOption("Edit");
      if (lastViewport != null)
      {
        var hovered = picker.Resolve(lastViewport, lastPixel);
        Show(hovered == null ? [] : [new BoxTarget(hovered, [])]);
      }
      GetResult input;
      Log.Write(Section, $"Picker ready type={_settings.Type} setup={setupTimer.ElapsedMilliseconds}ms");
      using (var shortcuts = new LocalUndoRedoShortcutSession(Section, redo => new HistoryRequest(redo))) input = getter.Get(onMouseUp: true);
      setupTimer.Restart();
      var replacedAtClick = preview.Replaced;
      preview.Clear();
      highlight.SetObjects([]);
      boundaryErrors.SetObjects([]);
      if (input == GetResult.CustomMessage && getter.CustomMessage() is HistoryRequest request) historyRequest = request;
      else if (input == GetResult.String) historyRequest = ParseHistoryRequest(getter.StringResult());
      if (historyRequest != null) { result = Result.Success; return null; }
      if (input == GetResult.Option && getter.Option()?.Index == editIndex)
      { edit = true; result = Result.Success; return null; }
      if (input == GetResult.String) { RhinoApp.WriteLine("vSeam: unrecognized input."); continue; }
      if (input is GetResult.Option or GetResult.Number) { ReadControls(doc, mode, getter, input, controls); continue; }
      result = input == GetResult.Nothing ? Result.Success : getter.CommandResult();
      if (input != GetResult.Point) return null;
      var viewport = clickedViewport ?? doc.Views.ActiveView?.ActiveViewport;
      if (viewport == null) return null;
      if (dragging)
      {
        var targets = picker.ResolveBox(viewport, SelectionRectangle(clickedPoint, boxEnd), boxEnd.X < clickedPoint.X);
        if (targets.Count == 0) { RhinoApp.WriteLine("vSeam: no finished parts or edges selected by the box."); continue; }
        var selection = new PartSelection([]);
        foreach (var target in targets)
        {
          if(NeedsOpenSide(target.Part))
          {
            target.Part.SelectedEdges=_settings.Type==SeamType.Edge?target.Edges.ToHashSet():null;
            selection.Parts.Add(picker.Take(target.Part));
            continue;
          }
          var prepared = preview.Take(target.Part, target.Edges);
          if (prepared == null) { RhinoApp.WriteLine($"vSeam: {preview.LastError}"); continue; }
          target.Part.SelectedEdges = _settings.Type == SeamType.Edge ? target.Edges.ToHashSet() : null;
          selection.Parts.Add(picker.Take(target.Part));
          selection.Previews.Add(target.Part, prepared);
        }
        if (selection.Parts.Count > 0) return selection;
        selection.Dispose(); continue;
      }
      if (clickedViewport == null)
      {
        var pixel = viewport.WorldToClient(getter.Point());
        clickedPoint = new System.Drawing.Point((int)Math.Round(pixel.X), (int)Math.Round(pixel.Y));
      }
      var selected = picker.Resolve(viewport, clickedPoint, replacedAtClick);
      if (selected != null)
      {
        if(NeedsOpenSide(selected))return new PartSelection([picker.Take(selected)]);
        var prepared = preview.Take(selected);
        if (prepared != null)
        {
          var selection = new PartSelection([picker.Take(selected)]);
          selection.Previews.Add(selected, prepared);
          return selection;
        }
      }
      RhinoApp.WriteLine($"vSeam: {preview.LastError ?? picker.LastError ?? "No finished part was found at that point."}");
      Log.Write(Section, $"Boundary pick rejected: {preview.LastError ?? picker.LastError}");
    }
  }

  private static System.Drawing.Rectangle SelectionRectangle(System.Drawing.Point start, System.Drawing.Point end) =>
    new(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y), Math.Max(1, Math.Abs(end.X - start.X)), Math.Max(1, Math.Abs(end.Y - start.Y)));

  private static HistoryRequest? ParseHistoryRequest(string? text) => text?.Trim().TrimStart('_', '-').ToLowerInvariant() switch
  { "u" or "undo" => new(false), "r" or "redo" => new(true), _ => null };

  private sealed class PartPicker : IDisposable
  {
    private readonly RhinoDoc _doc;
    private readonly Dictionary<Guid, Part> _parts = [];
    private readonly Dictionary<Guid, (string Message, Dictionary<Guid, GeometryBase> Markers)> _errors = [];
    private readonly Dictionary<Guid, GeometryBase> _noErrors = [];
    private sealed class SearchRegion
    {
      internal int Members;
      internal BoundingBox Bounds = BoundingBox.Empty;
      internal BoundingBox Pixels = BoundingBox.Empty;
    }
    private sealed record Seed(RhinoObject Object, SearchRegion Region);
    private Seed[]? _seeds;
    private SearchRegion[] _regions = [];
    private Guid _viewportId;
    private Transform _projection = Transform.Unset;
    internal string? LastError { get; private set; }
    internal IReadOnlyDictionary<Guid, GeometryBase> ErrorGeometry { get; private set; }
    internal PartPicker(RhinoDoc doc)
    {
      _doc = doc;
      ErrorGeometry = _noErrors;
    }

    // Direct picks never need a drawing-wide search. Count memberships and collect conservative
    // curve bounds together, without a separate document search per group or per member.
    private void BuildSearchRegions()
    {
      var groups = new Dictionary<int, SearchRegion>();
      var curves = new List<(RhinoObject Object, int[] Groups, BoundingBox Bounds)>();
      var inventory = new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = true,
        HiddenObjects = true, ReferenceObjects = true };
      foreach (var obj in _doc.Objects.GetObjectList(inventory))
      {
        var attributes = obj.Attributes;
        var indices = attributes.GetGroupList() ?? [];
        foreach (int index in indices)
        {
          if (!groups.TryGetValue(index, out var region)) groups[index] = region = new SearchRegion();
          region.Members++;
        }
        if (obj.ObjectType != ObjectType.Curve || obj.Geometry is not Curve curve) continue;
        if (attributes.GetUserString(OwnerKey) != null &&
            (indices.Length == 0 || attributes.GetUserString(RoleKey) is not ("cap" or "chamfer") ||
             !IsLayer(_doc,obj,FinishedLayerName))) continue;
        var bounds = curve.GetBoundingBox(false);
        foreach (int index in indices) groups[index].Bounds.Union(bounds);
        if (!obj.IsReference && obj.IsSelectable(true, true, false, false) && !IsLabelObject(obj))
          curves.Add((obj, indices, bounds));
      }

      foreach (int index in groups.Keys.ToArray())
        if (_doc.Groups[index] is not { IsDeleted: false }) groups.Remove(index);
      var preferred = new List<Seed>();
      var other = new List<Seed>();
      var layers = new Dictionary<int, bool>();
      foreach (var (obj, indices, bounds) in curves)
      {
        SearchRegion? region = null;
        foreach (int index in indices)
          if (groups.TryGetValue(index, out var candidate) && (region == null || candidate.Members < region.Members))
            region = candidate;
        int layer = obj.Attributes.LayerIndex;
        if (!layers.TryGetValue(layer, out bool plot)) layers[layer] = plot = IsLayer(_doc, obj, FinishedLayerName);
        (plot ? preferred : other).Add(new Seed(obj, region ?? new SearchRegion { Bounds = bounds }));
      }
      preferred.AddRange(other);
      _regions = preferred.Select(seed => seed.Region).Distinct().ToArray();
      _seeds = preferred.ToArray();
    }

    private Seed[] SearchSeeds(Rhino.Display.RhinoViewport viewport)
    {
      var projection = viewport.GetTransform(CoordinateSystem.World, CoordinateSystem.Screen);
      if (_seeds != null && _viewportId == viewport.Id && _projection == projection) return _seeds;
      bool first = _seeds == null;
      var timer = System.Diagnostics.Stopwatch.StartNew();
      if (first) BuildSearchRegions();
      long collectMs = timer.ElapsedMilliseconds;
      foreach (var region in _regions)
      {
        region.Pixels = BoundingBox.Empty;
        if (!region.Bounds.IsValid) continue;
        foreach (var corner in region.Bounds.GetCorners())
        {
          var p = viewport.WorldToClient(corner);
          if (p.IsValid) region.Pixels.Union(new Point3d(p.X, p.Y, 0));
        }
      }
      _viewportId = viewport.Id;
      _projection = projection;
      if (first) Log.Write(Section, $"Pick search curves={_seeds!.Length} regions={_regions.Length} collect={collectMs}ms project={timer.ElapsedMilliseconds-collectMs}ms");
      return _seeds!;
    }
    private Part? Capture(RhinoObject obj, Point3d point)
    {
      if (_parts.TryGetValue(obj.Id, out var part)) { part.PickPoint = point; return part; }
      if (_errors.TryGetValue(obj.Id, out var error)) { LastError = error.Message; ErrorGeometry = error.Markers; return null; }
      try
      {
        part = CapturePart(_doc, obj, point);
        _parts[obj.Id] = part;
        foreach (var source in part.Sources) _parts.TryAdd(source.Id, part);
        return part;
      }
      catch (Exception ex)
      {
        var markers = ex is BoundaryIssueException issue
          ? issue.Locations.ToDictionary(_ => Guid.NewGuid(), point => (GeometryBase)new Rhino.Geometry.Point(point)) : [];
        _errors[obj.Id] = (ex.Message, markers); LastError = ex.Message; ErrorGeometry = markers; return null;
      }
    }
    internal Part? Resolve(Rhino.Display.RhinoViewport viewport, System.Drawing.Point pixel, IReadOnlyList<ExistingObject>? replaced = null)
    {
      try { return ResolveCore(viewport, pixel, replaced); }
      catch (Exception ex) { LastError = ex.Message; return null; }
    }
    internal List<BoxTarget> ResolveBox(Rhino.Display.RhinoViewport viewport, System.Drawing.Rectangle rectangle, bool crossing)
    {
      ErrorGeometry = _noErrors;
      var targets = new List<BoxTarget>();
      if (viewport.ParentView is not {} view) return targets;
      using var context = new PickContext { View = view, PickStyle = crossing ? PickStyle.CrossingPick : PickStyle.WindowPick,
        PickMode = PickMode.Wireframe, PickGroupsEnabled = false, SubObjectSelectionEnabled = false };
      context.SetPickTransform(viewport.GetPickTransform(rectangle)); context.UpdateClippingPlanes();
      var seen = new HashSet<string>();
      foreach (var seed in SearchSeeds(viewport))
      {
        var pixels = seed.Region.Pixels;
        if (!pixels.IsValid || pixels.Max.X < rectangle.Left || pixels.Min.X > rectangle.Right ||
          pixels.Max.Y < rectangle.Top || pixels.Min.Y > rectangle.Bottom) continue;
        var part = Capture(seed.Object, ((Curve)seed.Object.Geometry).PointAtNormalizedLength(0.5));
        if (part == null || !seen.Add(part.Owner)) continue;
        bool Hit(Curve curve)
        { using var nurbs = curve.ToNurbsCurve(); return nurbs != null && context.PickFrustumTest(nurbs, out _, out _, out _); }
        if (_settings.Type == SeamType.Part)
        { if (Hit(part.Outline)) targets.Add(new BoxTarget(part, [])); }
        else
        {
          var edges = Enumerable.Range(0, part.Edges.Count).Where(i => Hit(part.Edges[i])).ToArray();
          if (edges.Length > 0) targets.Add(new BoxTarget(part, edges));
        }
      }
      return targets;
    }
    private Part? ResolveCore(Rhino.Display.RhinoViewport viewport, System.Drawing.Point pixel, IReadOnlyList<ExistingObject>? replaced)
    {
      LastError = null;
      ErrorGeometry = _noErrors;
      if (viewport.ParentView is not {} view || !viewport.GetFrustumLine(pixel.X, pixel.Y, out var ray)) return null;
      using var context = new PickContext { View = view, PickLine = ray, PickStyle = PickStyle.PointPick,
        PickMode = PickMode.Wireframe, PickGroupsEnabled = false, SubObjectSelectionEnabled = false };
      context.SetPickTransform(viewport.GetPickTransform(pixel)); context.UpdateClippingPlanes();
      var references = _doc.Objects.PickObjects(context) ?? [];
      try
      {
        var hits = new List<(RhinoObject Object, Point3d Point, double Distance)>();
        var seen = new HashSet<Guid>();
        void AddHit(RhinoObject? obj)
        {
          if (obj is not { Geometry: Curve curve, IsDeleted: false, IsHidden: false } || !seen.Add(obj.Id) ||
            IsLabelObject(obj) || !obj.IsSelectable(true, false, false, false)) return;
          using var nurbs = curve.ToNurbsCurve();
          if (nurbs == null || !context.PickFrustumTest(nurbs, out double t, out _, out _)) return;
          var point = nurbs.PointAt(t); var screen = viewport.WorldToClient(point);
          hits.Add((obj, point, Math.Pow(screen.X - pixel.X, 2) + Math.Pow(screen.Y - pixel.Y, 2)));
        }
        foreach (var reference in references) AddHit(reference.Object());
        // The native pick pass can omit a culled allowance while the pointer is still on it.
        foreach (var existing in replaced ?? [])
          if (_doc.Objects.FindId(existing.Id) is {} obj && obj.RuntimeSerialNumber == existing.Serial) AddHit(obj);
        foreach (var hit in hits.OrderBy(hit => hit.Distance))
          if (Capture(hit.Object, hit.Point) is {} part) { ErrorGeometry = _noErrors; LastError = null; return part; }
      }
      finally { foreach (var reference in references) reference.Dispose(); }
      if (_settings.Type != SeamType.Part) return null;
      foreach (var seed in SearchSeeds(viewport))
      {
        var pixels = seed.Region.Pixels;
        if (!pixels.IsValid || pixel.X < pixels.Min.X || pixel.X > pixels.Max.X ||
          pixel.Y < pixels.Min.Y || pixel.Y > pixels.Max.Y) continue;
        var part = Capture(seed.Object, ((Curve)seed.Object.Geometry).PointAtNormalizedLength(0.5));
        if (part == null || !part.Outline.IsClosed || !Intersection.LinePlane(ray, part.Plane, out double t)) continue;
        var point = ray.PointAt(t);
        if (part.Outline.Contains(point, part.Plane, _doc.ModelAbsoluteTolerance) == PointContainment.Outside) continue;
        part.PickPoint = point; ErrorGeometry = _noErrors; LastError = null; return part;
      }
      return null;
    }
    internal Part Take(Part part)
    { foreach (var id in _parts.Where(pair => ReferenceEquals(pair.Value, part)).Select(pair => pair.Key).ToArray()) _parts.Remove(id); return part; }
    public void Dispose()
    {
      foreach (var part in _parts.Values.Distinct()) part.Dispose(); _parts.Clear();
      foreach (var marker in _errors.Values.SelectMany(error => error.Markers.Values)) marker.Dispose();
      _errors.Clear(); ErrorGeometry = _noErrors;
    }
  }

  private static bool IsLayer(RhinoDoc doc, RhinoObject obj, string name) =>
    string.Equals(doc.Layers[obj.Attributes.LayerIndex].Name, name, StringComparison.OrdinalIgnoreCase);
  private static bool IsFinishedCut(RhinoObject obj) => obj.Attributes.GetUserString(FinishedCutKey) == "1";
  private static bool IsLabelObject(RhinoObject obj) => obj.Geometry is not Curve ||
    obj.Attributes.GetUserString("vTitle") == "1" || obj.Attributes.GetUserString("vTitleFrame") == "1" ||
    obj.Attributes.GetUserString("notch.object_role") == "label" ||
    obj.Attributes.Name is "PartLabel" or "NotchLabel";

  private static Part CapturePart(RhinoDoc doc, RhinoObject picked, Point3d pickPoint)
    => CaptureBoundary(doc,picked,pickPoint,[]);

  private static RhinoObject[] ConnectedSources(IEnumerable<RhinoObject> objects,RhinoObject picked,Point3d pickPoint,double tolerance)
  {
    var pool=objects.Where(IsBoundarySource).OrderBy(obj=>obj.Id).ToArray();
    var seed=pool.FirstOrDefault(obj=>obj.Id==picked.Id)??pool.OrderBy(obj=>Distance((Curve)obj.Geometry,pickPoint)).FirstOrDefault();
    if(seed==null)return [];
    var selected=(Curve)seed.Geometry;
    var connected=new HashSet<Guid>{seed.Id};
    var ends=new List<Point3d>{selected.PointAtStart,selected.PointAtEnd};
    bool changed;
    do
    {
      changed=false;
      foreach(var obj in pool.Where(obj=>!connected.Contains(obj.Id)))
      {
        var curve=(Curve)obj.Geometry;
        if(!ends.Any(point=>point.DistanceTo(curve.PointAtStart)<=tolerance||point.DistanceTo(curve.PointAtEnd)<=tolerance))continue;
        connected.Add(obj.Id);ends.Add(curve.PointAtStart);ends.Add(curve.PointAtEnd);changed=true;
      }
    }while(changed);
    return pool.Where(obj=>connected.Contains(obj.Id)).ToArray();
  }

  private static bool HasStaleCornerRoles(RhinoObject[] curves, IEnumerable<Guid> localIds)
  {
    if (curves.Length < 2) return false;
    var first = curves[0].Attributes;
    if (first.GetUserString(RoleKey) is not ("cap" or "chamfer") ||
        first.GetUserString(OwnerKey) is not {} owner || first.GetUserString(StampKey) is not {} stamp) return false;
    var ids = ReadSourceIds(stamp);
    return ids.Length > 0 && !localIds.Intersect(ids).Any() && curves.All(obj => !IsDetached(obj) &&
      obj.Attributes.GetUserString(OwnerKey) == owner && obj.Attributes.GetUserString(StampKey) == stamp &&
      obj.Attributes.GetUserString(RoleKey) == first.GetUserString(RoleKey));
  }

  private static RhinoObject[]? CopiedCornerGroup(RhinoDoc doc,RhinoObject picked)
  {
    if (_settings.Type != SeamType.Part || _settings.Allowance <= 0 ||
        picked.Attributes.GetUserString(RoleKey) is not ("cap" or "chamfer") ||
        picked.Attributes.GetUserString(OwnerKey) is not {} owner) return null;
    int group = SmallestGroup(doc,picked);
    if (group < 0) return null;
    var members = doc.Groups.GroupMembers(group) ?? [];
    if (members.Any(obj => obj.Attributes.GetUserString(SourceOwnerKey) == owner)) return null;
    var curves = members.Where(obj => IsBoundaryCurve(obj) && obj.Attributes.GetUserString(OwnerKey) == owner).ToArray();
    return curves.Any(obj => IsLayer(doc,obj,FinishedLayerName)) && HasStaleCornerRoles(curves,members.Select(obj => obj.Id))
      ? curves : null;
  }

  // Both sew tips must land on the same closed cut ring. Keep the short connecting run
  // in the original curve directions, even when its ends fall inside joined end caps.
  private static List<(RhinoObject Cut,Interval Span)> ClosingRun(Curve ring, Curve chain, RhinoObject[] cuts, double tolerance)
  {
    bool Contact(Curve curve,Point3d point,out double t) =>
      curve.ClosestPoint(point,out t) && curve.PointAt(t).DistanceTo(point) <= tolerance;
    if (!Contact(ring,chain.PointAtStart,out var a) || !Contact(ring,chain.PointAtEnd,out var b)) return [];
    if (a > b) (a,b) = (b,a);
    var between = new Interval(a,b);
    double length = ring.GetLength(between), total = ring.GetLength();
    if (Math.Min(length,total-length) <= tolerance || Math.Abs(total-2*length) <= tolerance) return [];
    bool wraps = length > total-length;
    var run = new List<(RhinoObject Cut,Interval Span)>();
    foreach (var cut in cuts)
    {
      var curve = (Curve)cut.Geometry;
      var breaks = new List<double> { curve.Domain.T0, curve.Domain.T1 };
      foreach (var tip in new[] { chain.PointAtStart, chain.PointAtEnd })
        if (tip.DistanceTo(curve.PointAtStart)>tolerance && tip.DistanceTo(curve.PointAtEnd)>tolerance &&
            Contact(curve,tip,out var t)) breaks.Add(t);
      breaks.Sort();
      for (int i = 1; i < breaks.Count; i++)
      {
        var span = new Interval(breaks[i-1],breaks[i]);
        if (!Contact(ring,curve.PointAt(span.Mid),out var mid)) return [];
        if (between.IncludesParameter(mid) == wraps) continue;
        // Discard only straight caps. A curved remainder could be another finished edge.
        bool Cap(double start,double end)
        {
          if (start == end) return true;
          using var cap = curve.Trim(start,end);
          return cap != null && cap.IsLinear(tolerance);
        }
        if (!Cap(curve.Domain.T0,span.T0) || !Cap(span.T1,curve.Domain.T1)) return [];
        run.Add((cut,span));
      }
    }
    return run;
  }

  private static Part? RecoverMixedBoundary(RhinoDoc doc, RhinoObject[] members, Point3d pickPoint, double tolerance,
    bool copiedOutputs = false)
  {
    var cuts = members.Where(obj => IsLayer(doc, obj, DefaultLayer)).ToArray();
    if (cuts.Length < 2 || cuts.Any(IsDetached)) return null;
    if (!copiedOutputs)
    {
      if (!Guid.TryParse(cuts[0].Attributes.GetUserString(SourceRootKey), out var root) ||
          members.Any(obj => obj.Id == root) || cuts[0].Attributes.GetUserString(SourceOwnerKey) is not {} owner) return null;
      bool SameSource(RhinoObject obj) => obj.Attributes.GetUserString(SourceOwnerKey) == owner &&
        Guid.TryParse(obj.Attributes.GetUserString(SourceRootKey), out var id) && id == root;
      if (!cuts.All(SameSource)) return null;
      members = members.Where(SameSource).ToArray();
    }
    var sew = members.Where(obj => IsLayer(doc, obj, FinishedLayerName)).ToArray();
    if (sew.Length < 2) return null;
    var rings = Curve.JoinCurves(cuts.Select(obj => (Curve)obj.Geometry), tolerance);
    var chains = Curve.JoinCurves(sew.Select(obj => (Curve)obj.Geometry), tolerance, false, out var indices);
    var trimmed = new Dictionary<Guid,Curve>();
    try
    {
      if (rings is not [{ IsClosed: true } ring] || !ring.TryGetPlane(out var plane, tolerance) ||
          indices.Length != sew.Length || chains.Any(chain => chain.IsClosed)) return null;
      var matches = new List<(Curve Chain, List<(RhinoObject Cut,Interval Span)> Run, List<RhinoObject> Sources)>();
      for (int i = 0; i < chains.Length; ++i)
      {
        var chain = chains[i];
        var sources = sew.Where((_, index) => indices[index] == i).ToList();
        if (sources.Count < 2 || !chain.IsInPlane(plane, tolerance)) continue;
        var run = ClosingRun(ring,chain,cuts,tolerance);
        if (run.Count > 0) matches.Add((chain,run,sources));
      }
      if (matches.Count != 1) return null;
      var match = matches[0];
      if (match.Sources.Any(obj => ring.Contains(((Curve)obj.Geometry).PointAtNormalizedLength(0.5),plane,tolerance)
          != PointContainment.Inside)) return null;
      var closingIds = new HashSet<Guid>();
      var boundary = new List<Curve> { match.Chain };
      foreach (var (cut,span) in match.Run)
      {
        if (!closingIds.Add(cut.Id)) return null;
        var curve = (Curve)cut.Geometry;
        if (span != curve.Domain)
        {
          if (curve.Trim(span) is not {} edge) return null;
          trimmed.Add(cut.Id,edge);
          if (edge.GetLength() <= tolerance) return null;
          curve = edge;
        }
        boundary.Add(curve);
        match.Sources.Add(cut);
      }
      var joined = Curve.JoinCurves(boundary, tolerance);
      if (joined is not [{ IsClosed: true } outline])
      {
        foreach (var piece in joined) piece.Dispose();
        return null;
      }
      var part = CaptureOutline(doc,outline,match.Sources,pickPoint);
      if (part.Sources.Length != match.Sources.Count)
      {
        part.Dispose();
        throw new InvalidOperationException("Cannot match all finished edges on the copied part.");
      }
      part.Recovered = new(closingIds, trimmed, cuts.Select(cut => cut.Id).Except(closingIds).ToHashSet());
      trimmed = [];
      Log.Write(Section, $"Recovered sew boundary owner={part.Owner} sources={part.Sources.Length} closing={string.Join(",",closingIds)}");
      return part;
    }
    finally { foreach (var curve in rings.Concat(chains).Concat(trimmed.Values)) curve.Dispose(); }
  }

  private static Part CaptureBoundary(RhinoDoc doc,RhinoObject picked,Point3d pickPoint,IReadOnlyList<RhinoObject> selectedSources)
  {
    double tolerance = doc.ModelAbsoluteTolerance * (double.IsFinite(JoinToleranceFactor) && JoinToleranceFactor > 0 ? JoinToleranceFactor : BoundaryJoinToleranceFactor);
    if (IsLabelObject(picked)) throw new InvalidOperationException("Text and label outlines are not finished part boundaries.");
    if(IsDetached(picked))throw new InvalidOperationException("Use Edit > Reattach to reconnect a detached allowance.");
    if(picked.Attributes.GetUserString(OwnerKey) is {} owner)
    {
      if (CopiedCornerGroup(doc,picked) is {} copied &&
          RecoverMixedBoundary(doc,copied,pickPoint,tolerance,copiedOutputs:true) is {} repaired) return repaired;
      int group=SmallestGroup(doc,picked);
      var linked=(doc.Objects.FindByUserString(SourceOwnerKey,owner,true,false,true,ObjectType.Curve)??[])
        .Where(obj=>obj.Geometry is Curve&&!obj.IsDeleted&&obj.Attributes.GetUserString(OwnerKey)==null&&
          (group<0||(obj.Attributes.GetGroupList()??[]).Contains(group))).ToArray();
      if(linked.MinBy(obj=>Distance((Curve)obj.Geometry,pickPoint)) is {} source)
      {picked=source;selectedSources=linked;}
    }
    if(IsSeamEditCandidate(picked) && FindSeamBatches(doc,[picked]).FirstOrDefault() is {} batch)
    {
      var linked=BatchSources(doc,batch);
      var profile=GetSourceProfile(linked);
      var joined=JoinSeamSources(linked.Select(obj=>(Curve)obj.Geometry),tolerance);
      if(joined.Length==1)
      {
        var part=CaptureOutline(doc,joined[0],linked.ToList(),pickPoint,profile?.OpenPlaneNormal);
        part.CapStart=profile?.CapStart??DefaultOpenCap;
        part.CapEnd=profile?.CapEnd??DefaultOpenCap;
        return part;
      }
      foreach(var curve in joined)curve.Dispose();
    }
    var selected = (Curve)picked.Geometry;
    var candidates = new List<RhinoObject>();
    RhinoObject[] incomplete = [];
    Curve? outline = null;
    // A directly picked closed finished curve has an unambiguous identity, even without grouping.
    bool grouped = (picked.Attributes.GetGroupList() ?? []).Any(index => doc.Groups[index] is { IsDeleted: false });
    if (!grouped && selected.IsClosed && (IsKnownFinishedSource(picked) || !IsLayer(doc, picked, DefaultLayer))) { candidates.Add(picked); outline = selected.DuplicateCurve(); }
    else
    {
      var groups = (picked.Attributes.GetGroupList() ?? []).Where(index => doc.Groups[index] is { IsDeleted: false })
        .OrderBy(doc.Groups.GroupObjectCount).ToArray();
      foreach (int group in groups)
      {
        var members=(doc.Groups.GroupMembers(group)??[]).Where(IsBoundarySource).ToArray();
        if (_settings.Type == SeamType.Part && _settings.Allowance > 0 && RecoverMixedBoundary(doc,members,pickPoint,tolerance) is {} recovered)
          return recovered;
        var plot = members.Where(obj => IsLayer(doc, obj, FinishedLayerName) || IsKnownFinishedSource(obj)).ToArray();
        var pool = plot.Length > 0 ? plot : members.Where(obj => !IsLayer(doc, obj, DefaultLayer)).ToArray();
        outline = FindOutline(pool, selected, pickPoint, tolerance,!pool.Any(obj=>obj.Id==picked.Id));
        if (outline != null) { candidates.AddRange(pool); break; }
        // A partial preferred-layer set is not a complete part. Add only end-connected source edges, never a detached reference offset.
        var connected=ConnectedSources(members.Where(obj=>IsKnownFinishedSource(obj)||!IsLayer(doc,obj,DefaultLayer)),picked,pickPoint,tolerance);
        if(incomplete.Length==0&&connected.Any(obj=>obj.Id==picked.Id))incomplete=connected;
        outline=FindOutline(connected,selected,pickPoint,tolerance,!connected.Any(obj=>obj.Id==picked.Id));
        if(outline!=null){candidates.AddRange(connected);break;}
      }
      if (outline == null)
      {
        var visible=doc.Objects.GetObjectList(ObjectType.Curve).Where(obj=>!obj.IsHidden&&IsBoundarySource(obj)).ToArray();
        var pools=new[]{selectedSources.ToArray(),visible.Where(obj=>obj.Attributes.LayerIndex==picked.Attributes.LayerIndex).ToArray(),
          visible.Where(obj=>IsKnownFinishedSource(obj)||!IsLayer(doc,obj,DefaultLayer)).ToArray()};
        foreach(var pool in pools)
        {
          if(pool.Length==0)continue;
          var connected=ConnectedSources(pool,picked,pickPoint,tolerance);
          if (incomplete.Length == 0&&connected.Any(obj=>obj.Id==picked.Id)) incomplete=connected;
          outline=FindOutline(connected,selected,pickPoint,tolerance,false);
          if(outline==null)continue;
          candidates.AddRange(connected);break;
        }
      }
    }
    if (outline == null)
    {
      var openSources=incomplete.Length>0?incomplete:[picked];
      var joined=JoinSeamSources(openSources.Select(obj=>(Curve)obj.Geometry),tolerance);
      if(joined.Length==1&&!joined[0].IsClosed)
      {outline=joined[0];candidates.AddRange(openSources);}
      else
      {
        foreach(var curve in joined)curve.Dispose();
        var gaps=BoundaryGaps(openSources,tolerance);
        if(gaps.Length>0)throw new BoundaryIssueException("Pick a single planar boundary or an unbranched chain; red markers identify unmatched endpoints.", gaps);
      }
    }
    if (outline == null && _settings.Allowance == 0) { candidates.Clear(); candidates.Add(picked); outline = selected.DuplicateCurve(); }
    if (outline == null) throw new InvalidOperationException("No unambiguous planar finished boundary was found.");
    return CaptureOutline(doc, outline, candidates, pickPoint);
  }

  private static bool IsKnownFinishedSource(RhinoObject obj)=>IsFinishedCut(obj)||
    obj.Attributes.GetUserString(SourceRootKey)!=null;
  private static bool IsBoundaryCurve(RhinoObject obj)=>obj.Geometry is Curve&&!obj.IsDeleted&&!IsLabelObject(obj)&&
    obj.Attributes.GetUserString("notch.object_role")==null&&obj.Attributes.Name!="Notch";
  private static bool IsBoundarySource(RhinoObject obj)=>IsBoundaryCurve(obj)&&obj.Attributes.GetUserString(OwnerKey)==null;
  private static int SmallestGroup(RhinoDoc doc,RhinoObject obj)=>(obj.Attributes.GetGroupList()??[])
    .Where(index=>doc.Groups[index] is {IsDeleted:false}).OrderBy(doc.Groups.GroupObjectCount).FirstOrDefault(-1);

  private static Point3d[] BoundaryGaps(IReadOnlyList<RhinoObject> sources, double tolerance)
  {
    var curves = sources.Where(obj => obj.Geometry is Curve && obj.Attributes.GetUserString(OwnerKey) == null)
      .Select(obj => (Curve)obj.Geometry).ToArray();
    var endpoints = new List<Point3d>();
    foreach (var curve in curves.Where(curve => !curve.IsClosed))
      foreach (var point in new[] { curve.PointAtStart, curve.PointAtEnd })
        if (!curves.Any(other => !ReferenceEquals(curve, other) && other.ClosestPoint(point, out var t) && other.PointAt(t).DistanceTo(point) <= tolerance) &&
          !endpoints.Any(existing => existing.DistanceTo(point) <= tolerance)) endpoints.Add(point);
    return endpoints.ToArray();
  }

  private static int DirectionOnOutline(Curve source,Curve outline,double tolerance)
  {
    if(!source.NormalizedLengthParameter(0.5,out double t))return 0;
    var point=source.PointAt(t);
    if(!outline.ClosestPoint(point,out double at) || outline.PointAt(at).DistanceTo(point)>tolerance)return 0;
    double dot=outline.TangentAt(at)*source.TangentAt(t);
    return dot>=MatchCosine?1:dot<=-MatchCosine?-1:0;
  }

  private static Plane OrientOutline(RhinoDoc doc,Curve outline,Curve? anchor,double[]? openPlaneNormal)
  {
      double tolerance=doc.ModelAbsoluteTolerance;
      var activePlane=doc.Views.ActiveView?.ActiveViewport.ConstructionPlane()??Plane.WorldXY;
      bool straight=!outline.IsClosed && outline.IsLinear(tolerance);
      if(straight)activePlane=new Plane(outline.PointAtStart,activePlane.XAxis,activePlane.YAxis);
      if(straight && openPlaneNormal is {Length:3})
      {
        var normalHint=new Vector3d(openPlaneNormal[0],openPlaneNormal[1],openPlaneNormal[2]);
        var saved=new Plane(outline.PointAtStart,normalHint);
        if(saved.IsValid && outline.IsInPlane(saved,tolerance))activePlane=saved;
      }
      var fitted=activePlane;
      if ((!straight||!outline.IsInPlane(activePlane,tolerance))&&
        !outline.TryGetPlane(out fitted,tolerance))
      {
        fitted=activePlane;
        if (!outline.IsInPlane(fitted, tolerance)) throw new InvalidOperationException("The finished boundary is not planar.");
      }
      var normal = fitted.Normal;
      double[] components = [normal.X, normal.Y, normal.Z];
      int major = Enumerable.Range(0, 3).OrderByDescending(index => Math.Abs(components[index])).First();
      if (components[major] < 0) normal = -normal;
      var xAxis = Vector3d.XAxis - normal.X * normal;
      if (!xAxis.Unitize()) xAxis = Unit(Vector3d.YAxis - normal.Y * normal);
      var plane = new Plane(fitted.Origin, xAxis, Vector3d.CrossProduct(normal, xAxis));
      if (outline.IsClosed)
      {
        var orientation = outline.ClosedCurveOrientation(plane);
        if (orientation == CurveOrientation.Clockwise) outline.Reverse();
        else if (orientation != CurveOrientation.CounterClockwise) throw new InvalidOperationException("The finished boundary orientation is ambiguous.");
      }
      else if(anchor!=null &&
        anchor.NormalizedLengthParameter(0.5,out double sourceParameter) &&
        outline.ClosestPoint(anchor.PointAt(sourceParameter),out double t) &&
        outline.TangentAt(t)*anchor.TangentAt(sourceParameter)<0)outline.Reverse();
      return plane;
  }

  private static bool KeepsJoinedSections(RhinoObject source,IReadOnlySet<Guid>? pending) =>
    pending?.Contains(source.Id)==true || source.Attributes.GetUserString(JoinedSectionsKey)=="1";

  private static Point3d[] JoinedJunctions(Curve curve)
  {
    var segments=curve.DuplicateSegments()??[];
    try { return segments.Skip(1).Select(segment=>segment.PointAtStart).ToArray(); }
    finally { foreach(var segment in segments)segment.Dispose(); }
  }

  private static Part CaptureOutline(RhinoDoc doc, Curve outline, List<RhinoObject> candidates, Point3d pickPoint,
    double[]? openPlaneNormal=null,IReadOnlySet<Guid>? joinedSources=null)
  {
    double tolerance=doc.ModelAbsoluteTolerance;
    try
    {
      var plane=OrientOutline(doc,outline,candidates.MinBy(obj=>obj.Id)?.Geometry as Curve,openPlaneNormal);
      var crossings = FindFinishedCrossings(outline, tolerance);
      if (crossings.Length > 0)
      {
        Log.Write(Section, $"Finished boundary crosses itself sources={string.Join(",", candidates.Select(obj => obj.Id))} at={string.Join("; ", crossings.Select(point => point.ToString()))}");
        throw new BoundaryIssueException("The finished boundary intersects itself; red markers identify the crossings.", crossings);
      }
      var junctions=candidates.Where(obj=>KeepsJoinedSections(obj,joinedSources)).SelectMany(obj=>JoinedJunctions((Curve)obj.Geometry));
      double joining=tolerance*(double.IsFinite(JoinToleranceFactor)&&JoinToleranceFactor>0?JoinToleranceFactor:BoundaryJoinToleranceFactor);
      var edges = SplitEdges(outline,candidates.Select(obj => (Curve)obj.Geometry),joining,junctions);
      var boundaryObjects = candidates.Where(obj => OnBoundary((Curve)obj.Geometry, outline, tolerance) ||
        edges.Any(edge => OnBoundary(edge, (Curve)obj.Geometry, tolerance))).OrderBy(obj => obj.Id).ToArray();
      if (boundaryObjects.Length == 0) throw new InvalidOperationException("No source curves could be assigned to the finished boundary.");
      var (owner,stamp)=BoundaryIdentity(boundaryObjects);
      var common = (boundaryObjects[0].Attributes.GetGroupList() ?? []).Where(index => doc.Groups[index] is { IsDeleted: false } &&
        boundaryObjects.All(obj => (obj.Attributes.GetGroupList() ?? []).Contains(index))).OrderBy(doc.Groups.GroupObjectCount).ToArray();
      var sources = boundaryObjects.Select(obj => new SourceObject(obj.Id, obj.RuntimeSerialNumber, obj.Geometry.DataCRC(0), AttributeStamp(obj.Attributes))).ToArray();
      return new Part(outline,plane,edges,sources,common,owner,stamp,pickPoint,joining,KinkCosine);
    }
    catch { outline.Dispose(); throw; }
  }

  private static (string Owner,string Stamp) BoundaryIdentity(IEnumerable<RhinoObject> objects)
  {
    var boundary=objects.OrderBy(obj=>obj.Id).ToArray();
    var ids=boundary.Select(obj=>obj.Id).ToHashSet();
    var savedOwners=boundary.Where(obj=>Guid.TryParse(obj.Attributes.GetUserString(SourceRootKey),out var root)&&ids.Contains(root))
      .Select(obj=>obj.Attributes.GetUserString(SourceOwnerKey)).Where(value=>!string.IsNullOrEmpty(value)).Distinct().ToArray();
    string owner=savedOwners.Length==1?savedOwners[0]!:SourceIdentity(boundary.Select(obj=>obj.Id));
    string stamp=BoundaryStamp(boundary.Select(obj=>(obj.Id,obj.Geometry)));
    return (owner,stamp);
  }

  private static string BoundaryStamp(IEnumerable<(Guid Id,GeometryBase Geometry)> objects)=>
    string.Join(";",objects.OrderBy(obj=>obj.Id).Select(obj=>obj.Id.ToString("N")+":"+obj.Geometry.DataCRC(0).ToString("X8",CultureInfo.InvariantCulture)));

  private static string SourceIdentity(IEnumerable<Guid> ids) =>
    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(";",ids.Order().Select(id=>id.ToString("N"))))));

  private static Curve? FindOutline(IEnumerable<RhinoObject> objects, Curve selected, Point3d pickPoint, double tolerance, bool allowContaining)
  {
    var curves = objects.GroupBy(obj => obj.Attributes.GetUserString(SourceCurveKey) ?? obj.Id.ToString("D"))
      .OrderBy(group => group.Key, StringComparer.Ordinal).SelectMany(group =>
        Curve.JoinCurves(group.OrderBy(obj => obj.Id).Select(obj => (Curve)obj.Geometry), tolerance, preserveDirection: true) ?? []).ToArray();
    if (curves.Length == 0) return null;
    var joined = Curve.JoinCurves(curves, tolerance) ?? [];
    var loops = joined.Where(curve => curve.IsClosed && curve.TryGetPlane(out _, tolerance)).ToList();
    // Resolve crossings consistently: splitting a source must not make endpoint joining choose a different perimeter.
    if (curves.Length > 1 || loops.Count == 0)
    {
      var regions = GroupBoundaryTopology.PlanarRegions(curves, tolerance, tolerance);
      if (regions.Count > 0) { loops.Clear(); loops.AddRange(regions); }
    }
    try
    {
      var eligible = loops.Where(curve => curve.IsClosed && curve.TryGetPlane(out _, tolerance)).ToArray();
      var choices = eligible.Where(curve =>
        (OnBoundary(selected, curve, tolerance) || pickPoint.IsValid && Distance(curve, pickPoint) <= tolerance * ConfiguredBoundaryToleranceFactor ||
          allowContaining && curve.TryGetPlane(out var plane, tolerance) &&
          curve.Contains(pickPoint.IsValid ? pickPoint : selected.PointAtNormalizedLength(0.5), plane, tolerance) != PointContainment.Outside));
      var best = choices.OrderByDescending(curve => { using var mass = AreaMassProperties.Compute(curve); return mass?.Area ?? 0; }).FirstOrDefault();
      if (best == null && allowContaining && pickPoint.IsValid)
        best = eligible.OrderBy(curve => Distance(curve, pickPoint)).FirstOrDefault();
      return best?.DuplicateCurve();
    }
    finally { foreach (var curve in curves.Concat(joined).Concat(loops).Distinct()) curve.Dispose(); }
  }

  private static bool OnBoundary(Curve curve, Curve outline, double tolerance) => Enumerable.Range(0, ConfiguredMatchSamples).All(index =>
    Distance(outline, curve.PointAtNormalizedLength((double)index / (ConfiguredMatchSamples - 1))) <= tolerance * ConfiguredBoundaryToleranceFactor);

  private static List<Curve> SplitEdges(Curve outline, IEnumerable<Curve> sources, double tolerance,
    IEnumerable<Point3d>? additionalJunctions=null)
  {
    var parameters = new List<double>();
    var domain = outline.Domain;
    double epsilon = Math.Abs(domain.Length) * ParameterFraction;
    double cursor = domain.T0;
    while (outline.GetNextDiscontinuity(Continuity.G1_continuous, cursor,
      cosAngleTolerance: KinkCosine, curvatureTolerance: 0, t1: domain.T1, t: out double next))
    { if (next <= cursor || next >= domain.T1 - epsilon) break; parameters.Add(next); cursor = Math.Min(next + epsilon, domain.T1); }
    // Preserve source and native join junctions even when the tangents match.
    var junctions=sources.Where(curve=>!curve.IsClosed).SelectMany(curve=>new[]{curve.PointAtStart,curve.PointAtEnd})
      .Concat(additionalJunctions??[]).ToArray();
    foreach(var point in junctions)
      if(outline.ClosestPoint(point,out double t) && outline.PointAt(t).DistanceTo(point)<=tolerance && t>domain.T0+epsilon && t<domain.T1-epsilon)
        parameters.Add(t);
    var split = parameters.OrderBy(t => t).Aggregate(new List<double>(), (values, t) =>
      { if (values.Count == 0 || t - values[^1] > epsilon) values.Add(t); return values; });
    // Keep sub-tolerance slivers in their neighboring exact section, not as independently offsettable edges.
    double start = domain.T0;
    split = split.Where(t =>
    {
      if (outline.GetLength(new Interval(start, t)) <= tolerance) return false;
      start = t; return true;
    }).ToList();
    if (split.Count > 0 && outline.GetLength(new Interval(split[^1], domain.T1)) <= tolerance) split.RemoveAt(split.Count - 1);
    var edges = TrimSections(outline, split);
    if (edges.Count == 0) throw new InvalidOperationException("Could not split the finished boundary into exact edges.");
    bool sourceJoin=junctions.Any(point=>point.DistanceTo(outline.PointAtStart)<=tolerance);
    if (outline.IsClosed && edges.Count > 1 && !sourceJoin &&
      edges[^1].PointAtEnd.DistanceTo(edges[0].PointAtStart) <= tolerance &&
      Unit(edges[^1].TangentAtEnd) * Unit(edges[0].TangentAtStart) >= KinkCosine)
    {
      var wrapped = Curve.JoinCurves([edges[^1], edges[0]], tolerance, preserveDirection: true);
      if (wrapped?.Length == 1)
      { edges[^1].Dispose(); edges[0].Dispose(); edges.RemoveAt(edges.Count - 1); edges[0] = wrapped[0]; }
      else if (wrapped != null) foreach (var curve in wrapped) curve.Dispose();
    }
    return edges;
  }

  private static List<Curve> TrimSections(Curve source, IReadOnlyList<double> parameters)
  {
    if (parameters.Count == 0) return [source.DuplicateCurve()];
    var pieces = new List<Curve>();
    double start = source.Domain.T0;
    try
    {
      foreach (double end in parameters.Append(source.Domain.T1))
      {
        pieces.Add(source.Trim(new Interval(start, end))
          ?? throw new InvalidOperationException("Cannot extract an exact finished section."));
        start = end;
      }
      return pieces;
    }
    catch { foreach (var piece in pieces) piece.Dispose(); throw; }
  }

  private static string AttributeStamp(ObjectAttributes attributes)
  {
    var strings = attributes.GetUserStrings();
    var data = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
    {
      attributes.LayerIndex, attributes.Name, attributes.Mode, attributes.ColorSource,
      Color = attributes.ObjectColor.ToArgb(), attributes.MaterialIndex, attributes.MaterialSource,
      Groups = (attributes.GetGroupList() ?? []).OrderBy(index => index).ToArray(),
      Strings = strings.AllKeys.Where(key => key != null).OrderBy(key => key, StringComparer.Ordinal)
        .Select(key => new { Key = key, Value = strings[key!] }).ToArray()
    });
    return Convert.ToHexString(SHA256.HashData(data));
  }

  private static bool SnapshotMatches(RhinoObject? obj, uint serial, uint geometry, string attributes) =>
    obj != null && !obj.IsDeleted && obj.RuntimeSerialNumber == serial && obj.Geometry.DataCRC(0) == geometry && AttributeStamp(obj.Attributes) == attributes;

  private sealed record LegacyCandidate(RhinoObject Object, Curve[] Pieces, int[] Edges, double[] Distances);

  private static int ProfileAnchor(Part part, RhinoObject root) => part.Edges.Select((edge, index) =>
    (index, distance: Distance(edge, ((Curve)root.Geometry).PointAtStart), start: edge.PointAtStart.DistanceTo(((Curve)root.Geometry).PointAtStart)))
    .OrderBy(item => item.distance <= RhinoMath.ZeroTolerance ? 0 : item.distance).ThenBy(item => item.start).First().index;

  private static string[] ProfileEdgeSources(Part part, IEnumerable<RhinoObject> sources, int anchor, double tolerance,
    IReadOnlySet<Guid>? joinedSources=null)
  {
    var curves=sources.Select(obj=>(obj.Id,Curve:(Curve)obj.Geometry,Sections:KeepsJoinedSections(obj,joinedSources))).ToArray();
    var segments=curves.Where(item=>item.Sections).ToDictionary(item=>item.Id,item=>item.Curve.DuplicateSegments()??[]);
    try
    {
      return Enumerable.Range(0,part.Edges.Count).Select(i =>
      {
        var edge=part.Edges[(anchor+i)%part.Edges.Count];
        var matches=curves.Where(item=>OnBoundary(edge,item.Curve,tolerance)).Take(2).ToArray();
        if(matches.Length!=1)return string.Empty;
        string key=matches[0].Id.ToString("N");
        if(!segments.TryGetValue(matches[0].Id,out var sections) || sections.Length<2)return key;
        var indices=Enumerable.Range(0,sections.Length).Where(index=>OnBoundary(edge,sections[index],tolerance)).Take(2).ToArray();
        return indices.Length==1?key+":"+indices[0].ToString(CultureInfo.InvariantCulture):string.Empty;
      }).ToArray();
    }
    finally { foreach(var segment in segments.Values.SelectMany(sections=>sections))segment.Dispose(); }
  }

  private static string SerializeProfile(RhinoDoc doc,Part part,RhinoObject root,double[] distances,SeamOptions settings,int side,
    IReadOnlySet<Guid>? joinedSources=null)
  {
    int anchor=ProfileAnchor(part,root);
    var indices=Enumerable.Range(0,part.Edges.Count).Select(i=>(i+anchor)%part.Edges.Count).ToArray();
    var sources=part.Sources.Select(source=>doc.Objects.FindId(source.Id)).OfType<RhinoObject>().ToArray();
    return System.Text.Json.JsonSerializer.Serialize(new AllowanceProfile(
      indices.Select(i=>part.Edges[i].GetLength()).ToArray(),indices.Select(i=>distances[i]).ToArray())
    {
      EdgeSources=ProfileEdgeSources(part,sources,anchor,doc.ModelAbsoluteTolerance,joinedSources),
      SourceDirections=sources.ToDictionary(source=>source.Id,source=>DirectionOnOutline((Curve)source.Geometry,part.Outline,
        doc.ModelAbsoluteTolerance*ConfiguredBoundaryToleranceFactor)),
      Side=side is 1 or -1?side:null, Open=!part.Outline.IsClosed, Chamfer=settings.Chamfer, ChamferAngle=settings.ChamferAngle,
      OpenPlaneNormal=[part.Plane.Normal.X,part.Plane.Normal.Y,part.Plane.Normal.Z],
      CapStart=part.Outline.IsClosed?null:part.CapStart, CapEnd=part.Outline.IsClosed?null:part.CapEnd
    });
  }

  private static void SetAllowanceAttributes(ObjectAttributes attributes,Curve geometry,string owner,string stamp,
    string role,int edge,double allowance)
  {
    attributes.Name=AllowanceObjectName;
    attributes.ColorSource=ObjectColorSource.ColorFromLayer;
    attributes.SetUserString(OwnerKey,owner);attributes.SetUserString(StampKey,stamp);
    attributes.SetUserString(VersionKey,SchemaVersion);attributes.SetUserString(RoleKey,role);
    attributes.SetUserString(EdgeKey,edge.ToString(CultureInfo.InvariantCulture));
    attributes.SetUserString(DistanceKey,allowance.ToString("R",CultureInfo.InvariantCulture));
    attributes.SetUserString(GeometryStampKey,geometry.DataCRC(0).ToString("X8",CultureInfo.InvariantCulture));
  }

  private static void LinkFinishedSource(ObjectAttributes attributes,string owner,string root,string origin)
  {
    attributes.SetUserString(SourceOwnerKey,owner);
    attributes.SetUserString(SourceRootKey,root);
    attributes.SetUserString(SourceCurveKey,origin);
    attributes.SetUserString(ImportedStyleKey,null);
  }

  internal static void RegisterImportedAllowances(RhinoDoc doc,IReadOnlyDictionary<Guid,double> widths,
    IReadOnlyDictionary<Guid,bool> boundary,IReadOnlyList<ImportedAllowance> allowances,Func<int>? createGroup,
    IReadOnlyDictionary<Guid,ImportedStyle> styles)
  {
    var sources=boundary.Keys.Union(widths.Keys).Select(id=>doc.Objects.FindId(id) is {Geometry:Curve} obj?obj:
      throw new InvalidOperationException("An imported finished curve is unavailable.")).ToArray();
    if(sources.Length==0||allowances.Count==0)return;
    double tolerance=doc.ModelAbsoluteTolerance;
    double joinTolerance=tolerance*(double.IsFinite(JoinToleranceFactor)&&JoinToleranceFactor>0?JoinToleranceFactor:BoundaryJoinToleranceFactor);
    var joined=Curve.JoinCurves(sources.Select(source=>(Curve)source.Geometry),joinTolerance,false,out int[] keys);
    try
    {
      bool haveChains=joined.Length>0&&keys.Length==sources.Length&&keys.All(key=>key>=0&&key<joined.Length);
      if(!haveChains)keys=Enumerable.Range(0,sources.Length).ToArray();
      var byId=sources.Select((source,index)=>(source,Chain:keys[index])).ToDictionary(entry=>entry.source.Id);
      var byChain=byId.Values.ToLookup(entry=>entry.Chain,entry=>entry.source);
      var parents=Enumerable.Range(0,haveChains?joined.Length:sources.Length).ToArray();
      int Find(int chain)
      {
        while(parents[chain]!=chain){parents[chain]=parents[parents[chain]];chain=parents[chain];}
        return chain;
      }
      // A native joined offset may cover more than one original chain; keep all of its declared sources together.
      foreach(var allowance in allowances)
      {
        int root=Find(byId[allowance.Sources[0]].Chain);
        foreach(var id in allowance.Sources)parents[Find(byId[id].Chain)]=root;
      }
      foreach(var batch in allowances.GroupBy(allowance=>Find(byId[allowance.Sources[0]].Chain)))
      {
        var known=batch.SelectMany(allowance=>allowance.Sources).Distinct().ToArray();
        var chains=known.Select(id=>byId[id].Chain).Distinct().ToArray();
        var finished=known.Select(id=>byId[id].source).ToArray();
        Part? captured=null;
        try
        {
          if(haveChains&&chains.Length==1)
          {
            try
            {
              var contour=joined[chains[0]];
              captured=CaptureOutline(doc,contour.DuplicateCurve(),byChain[chains[0]].ToList(),contour.PointAtStart);
              var ids=captured.Sources.Select(source=>source.Id).ToHashSet();
              if(known.All(ids.Contains))finished=captured.Sources.Select(source=>byId[source.Id].source).ToArray();
              else {captured.Dispose();captured=null;}
            }
            catch(InvalidOperationException ex)
            {Log.Write(Section,"Imported allowance has no editable profile: {0}",ex.Message);}
          }
          WriteImportedSeamBatch(doc,batch,finished,captured,widths,boundary,createGroup,styles);
        }
        finally{captured?.Dispose();}
      }
    }
    finally{foreach(var curve in joined)curve.Dispose();}
  }

  private static void WriteImportedSeamBatch(RhinoDoc doc,IEnumerable<ImportedAllowance> allowances,RhinoObject[] finished,
    Part? part,IReadOnlyDictionary<Guid,double> widths,IReadOnlyDictionary<Guid,bool> boundary,Func<int>? createGroup,
    IReadOnlyDictionary<Guid,ImportedStyle> styles)
  {
    var (owner,stamp)=BoundaryIdentity(finished);
    var root=finished.MinBy(source=>source.Id)!;
    string rootId=root.Id.ToString("D");
    double[]? distances=null;
    if(part!=null)
    {
      var spans=finished.GroupBy(source=>widths.GetValueOrDefault(source.Id))
        .Select(group=>(Width:group.Key,Curves:group.Select(source=>(Curve)source.Geometry).ToArray())).ToArray();
      var values=part.Edges.Select(edge=>spans.Where(span=>OnTargets(edge,span.Curves,doc.ModelAbsoluteTolerance))
        .Select(span=>span.Width).ToArray()).ToArray();
      if(values.All(value=>value.Length==1))distances=values.Select(value=>value[0]).ToArray();
    }
    int side=part==null||part.Outline.IsClosed?DefaultOpenSide:InferOpenSide(part,
      allowances.Select(entry=>doc.Objects.FindId(entry.Id)?.Geometry).OfType<Curve>(),doc.ModelAbsoluteTolerance);
    string? profile=distances==null?null:SerializeProfile(doc,part!,root,distances,Defaults,side);
    int group=createGroup?.Invoke()??-1;
    foreach(var source in finished)
    {
      using var attributes=source.Attributes.Duplicate();
      LinkFinishedSource(attributes,owner,rootId,source.Id.ToString("D"));
      if(styles.TryGetValue(source.Id,out var style))
        attributes.SetUserString(ImportedStyleKey,string.Join("|",style.SignedWidth.ToString("R",CultureInfo.InvariantCulture),style.Start,style.End));
      attributes.SetUserString(ProfileKey,profile);
      attributes.SetUserString(ProfileRootKey,profile!=null&&source.Id==root.Id?"1":null);
      if(!widths.ContainsKey(source.Id)&&boundary.GetValueOrDefault(source.Id))attributes.SetUserString(FinishedCutKey,"1");
      if(group>=0)attributes.AddToGroup(group);
      if(!doc.Objects.ModifyAttributes(source.Id,attributes,true))
        throw new InvalidOperationException("Cannot link an imported finished edge to its allowance.");
    }
    foreach(var allowance in allowances)
    {
      if(doc.Objects.FindId(allowance.Id) is not {Geometry:Curve curve} obj)
        throw new InvalidOperationException("An imported allowance is unavailable.");
      double width=allowance.Sources.Max(id=>widths[id]);
      string role=curve.IsClosed?"envelope":ImportedJoinedRole;
      int edge=0;
      if(role==ImportedJoinedRole&&part!=null&&distances!=null&&allowance.Sources.Length==1)
      {
        var candidates=Enumerable.Range(0,part.Edges.Count).Where(i=>distances[i]==width&&
          MatchAllowance(curve,part.Edges[i],part,doc.ModelAbsoluteTolerance,out double measured,out _)&&
          Math.Abs(measured-width)<=Math.Max(doc.ModelAbsoluteTolerance*ConfiguredBoundaryToleranceFactor,width*MatchVariation)).ToArray();
        if(candidates.Length==1){role="edge";edge=candidates[0];}
      }
      using var attributes=obj.Attributes.Duplicate();
      SetAllowanceAttributes(attributes,curve,owner,stamp,role,edge,width);
      if(group>=0)attributes.AddToGroup(group);
      if(!doc.Objects.ModifyAttributes(obj.Id,attributes,true))
        throw new InvalidOperationException("Cannot save the imported seam allowance metadata.");
    }
  }

  private static AllowanceProfile? ParseProfile(string? value)
  {
    try
    {
      var profile=System.Text.Json.JsonSerializer.Deserialize<AllowanceProfile>(value??"null");
      return profile?.Lengths is {Length:>0} && profile.Distances!=null && profile.Lengths.Length==profile.Distances.Length &&
        profile.Lengths.All(length=>double.IsFinite(length)&&length>0) &&
        profile.Distances.All(distance=>double.IsFinite(distance)&&distance>=0)?profile:null;
    }
    catch(System.Text.Json.JsonException ex){Log.Write(Section,$"Invalid allowance profile: {ex.Message}");return null;}
  }

  private static bool ReadProfile(RhinoDoc doc, Part part, double[] distances, out bool recoveredUniform)
  {
    recoveredUniform = false;
    var sources = part.Sources.Select(source => doc.Objects.FindId(source.Id)).OfType<RhinoObject>().ToArray();
    var roots = sources.Where(obj => obj.Attributes.GetUserString(ProfileRootKey) == "1").ToArray();
    if (roots.Length != 1) return false;
    var profile=ParseProfile(roots[0].Attributes.GetUserString(ProfileKey));
    return profile!=null && MapProfile(doc,part,roots[0],profile,distances,false,out recoveredUniform);
  }

  private static bool MapProfile(RhinoDoc doc,Part part,RhinoObject root,AllowanceProfile profile,double[] distances,
    bool sourceChanged,out bool recoveredUniform)
  {
    recoveredUniform=false;
    // Closing or opening a chain changes its order and caps, but not the widths tied to its sources.
    bool sameTopology=profile.Open is not bool wasOpen || wasOpen!=part.Outline.IsClosed;
    int count=part.Edges.Count,anchor=ProfileAnchor(part,root);
    bool matches=!sourceChanged && sameTopology && profile.Lengths.Length==count && Enumerable.Range(0,count).All(i =>
      Math.Abs(profile.Lengths[i]-part.Edges[(i+anchor)%count].GetLength())<=doc.ModelAbsoluteTolerance*ConfiguredBoundaryToleranceFactor);
    if(!matches && profile.EdgeSources is { } keys && keys.Length==count && keys.All(key=>key.Length>0) &&
      keys.Distinct().Count()==count)
    {
      var current=ProfileEdgeSources(part,part.Sources.Select(source=>doc.Objects.FindId(source.Id)).OfType<RhinoObject>(),anchor,doc.ModelAbsoluteTolerance);
      var indices=current.Select(key=>Array.IndexOf(keys,key)).ToArray();
      if(indices.All(index=>index>=0) && indices.Distinct().Count()==count)
      {
        for(int i=0;i<count;i++)distances[(i+anchor)%count]=profile.Distances[indices[i]];
        return true;
      }
    }
    if(!matches)
    {
      if(profile.Distances.Any(value=>value!=profile.Distances[0]))return false;
      Array.Fill(distances,profile.Distances[0]);
      recoveredUniform=true;
      return true;
    }
    for(int i=0;i<count;i++)distances[(i+anchor)%count]=profile.Distances[i];
    return true;
  }

  private static string WriteProfile(RhinoDoc doc, Part original, double[] distances, Guid rootId, int side, SeamOptions settings)
  {
    var root = doc.Objects.FindId(rootId) ?? throw new InvalidOperationException("The allowance-profile anchor disappeared.");
    var sources = doc.Objects.GetObjectList(ObjectType.Curve).Where(obj => obj.Attributes.GetUserString(OwnerKey) == null &&
      obj.Attributes.GetUserString(SourceOwnerKey) == original.Owner &&
      string.Equals(obj.Attributes.GetUserString(SourceRootKey), rootId.ToString("D"), StringComparison.OrdinalIgnoreCase) &&
      (original.Groups.Length == 0 || (obj.Attributes.GetGroupList() ?? []).Contains(original.Groups[0]))).ToList();
    // Source splitting must not let the bookkeeping root select a different region from the one previewed.
    using var current = CaptureOutline(doc, original.Outline.DuplicateCurve(), sources, original.PickPoint);
    current.CapStart=original.CapStart;
    current.CapEnd=original.CapEnd;
    if(!current.Outline.IsClosed && current.Outline.PointAtStart.DistanceTo(original.Outline.PointAtEnd)<=doc.ModelAbsoluteTolerance)
    {
      side=-side;
      (current.CapStart,current.CapEnd)=(current.CapEnd,current.CapStart);
    }
    var mapped = current.Edges.Select(edge =>
    {
      var matches = Enumerable.Range(0, original.Edges.Count).GroupBy(i => distances[i])
        .Where(group => OnTargets(edge, group.Select(i => original.Edges[i]).ToArray(), doc.ModelAbsoluteTolerance)).Select(group => group.Key).ToArray();
      if (matches.Length != 1)
      {
        Log.Write(Section, $"Profile correspondence rejected start={edge.PointAtStart} end={edge.PointAtEnd} length={edge.GetLength():G17} matches={string.Join(",", matches)} originalEdges={original.Edges.Count} currentEdges={current.Edges.Count}");
        throw new InvalidOperationException("Cannot preserve the allowance assigned to a finished section.");
      }
      return matches[0];
    }).ToArray();
    string profile=SerializeProfile(doc,current,root,mapped,settings,side);
    foreach (var source in current.Sources)
    {
      var obj = doc.Objects.FindId(source.Id) ?? throw new InvalidOperationException("A finished section disappeared while saving its allowance.");
      using var attributes = obj.Attributes.Duplicate();
      attributes.SetUserString(ProfileKey, profile);
      attributes.SetUserString(ProfileRootKey, source.Id == rootId ? "1" : null);
      if (!doc.Objects.ModifyAttributes(source.Id, attributes, true)) throw new InvalidOperationException("Cannot save the per-edge allowances.");
    }
    return current.Stamp;
  }

  private static IEnumerable<RhinoObject> RedundantAllowanceCopies(RhinoDoc doc,int group,IEnumerable<RhinoObject> owned)
  {
    if(group<0)return [];
    var layers=owned.Where(obj=>!obj.IsDeleted && obj.Geometry is Curve).ToLookup(obj=>obj.Attributes.LayerIndex);
    double tolerance=Math.Min(doc.ModelAbsoluteTolerance,
      Math.Max(RhinoMath.ZeroTolerance,doc.ModelAbsoluteTolerance*SelfIntersectionConfirmationFactor));
    return (doc.Groups.GroupMembers(group)??[]).Where(obj=>IsUnlinkedGeneratedAllowance(obj) && obj.Geometry is Curve curve &&
      layers[obj.Attributes.LayerIndex].Any(output=>PartCopyLinks.SameCurvePath((Curve)output.Geometry,curve,tolerance)));
  }

  private static bool IsUnlinkedGeneratedAllowance(RhinoObject obj)=>obj is
    {IsDeleted:false,IsHidden:false,IsLocked:false,IsReference:false,IsDeletable:true,Geometry:Curve} &&
    obj.Attributes.Name==AllowanceObjectName && !HasCopyLink(obj.Attributes) && !IsDetached(obj);

  private static RhinoObject[] FindUnlinkedGeneratedAllowances(RhinoDoc doc,Part part,double[] savedWidths,int outputLayer)
  {
    int group=part.Groups.FirstOrDefault(-1);
    if(group<0 || !(doc.Groups.GroupMembers(group)??[]).Any(obj=>IsUnlinkedGeneratedAllowance(obj)&&obj.Attributes.LayerIndex==outputLayer))
      return [];
    using var found=new Existing(part.Edges.Count);
    ReadExisting(doc,part,found,savedWidths,outputLayer);
    return found.Objects.Select(obj=>doc.Objects.FindId(obj.Id)).OfType<RhinoObject>()
      .Where(obj=>IsUnlinkedGeneratedAllowance(obj)&&obj.Attributes.LayerIndex==outputLayer).ToArray();
  }

  private static void ReadExisting(RhinoDoc doc, Part part, Existing state,double[]? recoverWidths=null,int recoverLayer=-1)
  {
    var processed = new HashSet<Guid>();
    if (part.Recovered is {} recovered)
    {
      state.ZeroSources.UnionWith(recovered.ClosingIds);
      foreach (var id in recovered.Offsets)
        Remember(doc.Objects.FindId(id) ?? throw new InvalidOperationException("The original cut boundary changed."));
      return;
    }
    var settings=recoverWidths==null?_settings:Defaults with {Type=SeamType.Part};
    bool profile = ReadProfile(doc, part, state.Distances, out bool recoveredUniform);
    if (settings.Type == SeamType.Part && recoverWidths == null && profile &&
        state.Distances.Any(width => width > 0) && state.Distances.Contains(0))
      foreach (var source in part.Sources)
        if (doc.Objects.FindId(source.Id) is {} obj && IsFinishedCut(obj)) state.ZeroSources.Add(source.Id);
    if (settings.Type == SeamType.Edge)
      for (int edge = 0; edge < part.Edges.Count; edge++)
        if (part.Sources.Select(source => doc.Objects.FindId(source.Id)).Any(obj => obj != null && IsFinishedCut(obj) &&
          OnBoundary(part.Edges[edge], (Curve)obj.Geometry, doc.ModelAbsoluteTolerance)))
        { state.Curves[edge] = part.Edges[edge].DuplicateCurve(); state.Distances[edge] = 0; }
    var sourceIds = part.Sources.Select(source => source.Id).ToHashSet();
    var sources = part.Sources.Select(source => doc.Objects.FindId(source.Id)).OfType<RhinoObject>().ToArray();
    // Geometry profiles may be stale after editing, but their part-scoped ownership still identifies the old output.
    bool LinkedOwner(RhinoObject source)
    {
      if (part.Groups.Length > 0) return true;
      string? owner = source.Attributes.GetUserString(SourceOwnerKey);
      return owner != null && Guid.TryParse(source.Attributes.GetUserString(SourceRootKey), out var root) &&
        doc.Objects.FindId(root) is not { IsDeleted: false } &&
        !(doc.Objects.FindByUserString(SourceOwnerKey, owner, true, false, true, ObjectType.Curve) ?? [])
          .Any(obj => !sourceIds.Contains(obj.Id) && obj.Attributes.GetUserString(OwnerKey) == null);
    }
    var owners = sources.Where(LinkedOwner).Select(source => source.Attributes.GetUserString(SourceOwnerKey))
      .Where(owner => owner != null).Cast<string>().Append(part.Owner).Distinct().ToArray();
    if (part.Groups.Length > 0 && owners.Any(owner => owner != part.Owner) && (doc.Groups.GroupMembers(part.Groups[0]) ?? []).Any(obj =>
      !sourceIds.Contains(obj.Id) && owners.Contains(obj.Attributes.GetUserString(SourceOwnerKey)) &&
      (obj.Attributes.GetUserString(ProfileRootKey) == "1" ||
       Guid.TryParse(obj.Attributes.GetUserString(SourceRootKey), out var root) && obj.Id == root)))
      throw new InvalidOperationException("Copied seam sources share a group; group the parts separately before editing their allowances.");
    var owned = owners.SelectMany(owner => doc.Objects.FindByUserString(OwnerKey, owner, true, false, true, ObjectType.Curve) ?? [])
      .Where(obj => !IsDetached(obj) && (part.Groups.Length == 0 || (obj.Attributes.GetGroupList() ?? []).Contains(part.Groups[0]))).ToList();
    if (settings.Type == SeamType.Part && recoverWidths==null)
    {
      // Zero-seam detachment can retire an earlier owner. Recover its entire output from source lineage, not offset shape.
      var scope = part.Groups.Length > 0 ? doc.Groups.GroupMembers(part.Groups[0]) ?? [] : doc.Objects.GetObjectList(ObjectType.Curve).ToArray();
      var lineage = sourceIds.Concat(sources.Select(source => Guid.TryParse(source.Attributes.GetUserString(SourceCurveKey), out var id) ? id : Guid.Empty))
        .Where(id => id != Guid.Empty).ToHashSet();
      var foreignLineage = scope.Where(obj => !obj.IsDeleted && !sourceIds.Contains(obj.Id) && obj.Attributes.GetUserString(OwnerKey) == null)
        .Select(obj => Guid.TryParse(obj.Attributes.GetUserString(SourceCurveKey), out var id) ? id : Guid.Empty).ToHashSet();
      foreach (var obj in scope.Where(obj => !obj.IsDeleted && !IsDetached(obj) && obj.Geometry is Curve && obj.Attributes.GetUserString(OwnerKey) != null && owned.All(known => known.Id != obj.Id)))
      {
        var stamp = obj.Attributes.GetUserString(StampKey);
        if (string.IsNullOrEmpty(stamp)) continue;
        var ancestors = stamp.Split(';').Select(value => value.Split(':')).ToArray();
        if (ancestors.Any(value => value.Length != 2 || !Guid.TryParseExact(value[0], "N", out var id) || !lineage.Contains(id) ||
          foreignLineage.Contains(id) || doc.Objects.FindId(id) is { IsDeleted: false } && !sourceIds.Contains(id) ||
          !uint.TryParse(value[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))) continue;
        owned.Add(obj);
        Log.Write(Section, $"Replacing retired seam lineage object={obj.Id} owner={obj.Attributes.GetUserString(OwnerKey)} currentOwner={part.Owner}");
      }
    }
    void Remember(RhinoObject obj)
    {
      if (processed.Add(obj.Id)) state.Objects.Add(new ExistingObject(obj.Id, obj.RuntimeSerialNumber, obj.Geometry.DataCRC(0), AttributeStamp(obj.Attributes)));
    }
    foreach (var obj in owned.Where(obj => !obj.IsDeleted))
    {
      bool sameSource = obj.Attributes.GetUserString(StampKey) == part.Stamp && obj.Attributes.GetUserString(VersionKey) == SchemaVersion;
      if (settings.Type == SeamType.Part) { Remember(obj); continue; }
      // A copied or trimmed remainder shorter than document tolerance cannot supply an edge.
      if (profile && part.Groups.Length>0 && obj.Geometry is Curve fragment &&
        obj.Attributes.Name==AllowanceObjectName && fragment.GetLength()<=doc.ModelAbsoluteTolerance)
      { Remember(obj); continue; }
      if(obj.Attributes.GetUserString(RoleKey)==ImportedJoinedRole&&!profile)
      {
        if(part.Outline.IsClosed)throw new InvalidOperationException("The imported allowance has no verified finished profile; use Part mode to rebuild it.");
        continue;
      }
      if (obj.Attributes.GetUserString(RoleKey) == "envelope")
      {
        if (!profile) throw new InvalidOperationException("The filled seam's finished sections changed; use Part mode to rebuild it.");
        if ((sameSource || recoveredUniform) && obj.Attributes.GetUserString(GeometryStampKey) != obj.Geometry.DataCRC(0).ToString("X8", CultureInfo.InvariantCulture))
          throw new InvalidOperationException("The filled seam was edited manually; use Part mode to rebuild it.");
      }
      if (obj.Attributes.GetUserString(RoleKey) == "edge")
      {
        if (!double.TryParse(obj.Attributes.GetUserString(DistanceKey), NumberStyles.Float, CultureInfo.InvariantCulture, out double distance) || !double.IsFinite(distance) || distance <= 0)
          throw new InvalidOperationException("Existing seam metadata is inconsistent; use Part mode to rebuild it.");
        bool Matches(int index) => index >= 0 && index < part.Edges.Count &&
          MatchAllowance((Curve)obj.Geometry, part.Edges[index], part, doc.ModelAbsoluteTolerance, out double measured, out _) &&
          Math.Abs(measured - distance) <= Math.Max(doc.ModelAbsoluteTolerance * ConfiguredBoundaryToleranceFactor, distance * MatchVariation);
        int edge = sameSource && int.TryParse(obj.Attributes.GetUserString(EdgeKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out int saved) && Matches(saved)
          ? saved : Enumerable.Range(0, part.Edges.Count).Where(Matches).DefaultIfEmpty(-1).First();
        if (edge < 0) continue; // Joined legacy pieces still use the conservative recognition path below.
        if (state.Curves[edge] != null) throw new InvalidOperationException("Duplicate seam objects refer to the same edge; remove the duplicate first.");
        state.Curves[edge] = ((Curve)obj.Geometry).DuplicateCurve(); state.Distances[edge] = distance;
      }
      // Owned caps/chamfers are rebuilt; their old edge indices need not survive a zero-seam source split.
      Remember(obj);
    }
    var candidates = new List<LegacyCandidate>();
    double tolerance = doc.ModelAbsoluteTolerance;
    var search = part.Outline.GetBoundingBox(true); search.Inflate(Math.Max(settings.Allowance, Defaults.Allowance) * ConfiguredLegacySearchFactor);
    int partGroup = part.Groups.FirstOrDefault(-1);
    foreach(var duplicate in RedundantAllowanceCopies(doc,partGroup,owned))Remember(duplicate);
    try
    {
      IEnumerable<RhinoObject> scope=partGroup>=0?doc.Groups.GroupMembers(partGroup)??[]:doc.Objects.GetObjectList(ObjectType.Curve);
      foreach (var obj in scope)
      {
        if (obj.IsDeleted || obj.IsHidden || IsDetached(obj) || processed.Contains(obj.Id) || sourceIds.Contains(obj.Id) ||
          obj.Attributes.Name?.StartsWith("Notch", StringComparison.OrdinalIgnoreCase) == true || obj.Attributes.GetUserString("notch.object_role") != null) continue;
        if (recoverWidths!=null && (!IsUnlinkedGeneratedAllowance(obj) || obj.Attributes.LayerIndex!=recoverLayer)) continue;
        if (obj.Geometry is not Curve curve) continue;
        bool sameGroup = partGroup >= 0 && (obj.Attributes.GetGroupList() ?? []).Contains(partGroup);
        if (partGroup >= 0 && !sameGroup) continue;
        string? owner = obj.Attributes.GetUserString(OwnerKey);
        if (owner != null && owner != part.Owner && !sameGroup) continue;
        bool cuttingLayer = recoverWidths!=null || IsLayer(doc, obj, DefaultLayer) || string.Equals(doc.Layers[obj.Attributes.LayerIndex].FullPath, settings.Layer, StringComparison.OrdinalIgnoreCase);
        if (owner != part.Owner && (!cuttingLayer || !sameGroup && !BoundingBox.Intersection(search, obj.Geometry.GetBoundingBox(true)).IsValid)) continue;
        if (!curve.IsInPlane(part.Plane, tolerance)) continue;
        var pieces = curve.DuplicateSegments();
        if (pieces == null || pieces.Length == 0) pieces = [curve.DuplicateCurve()];
        var indices = Enumerable.Repeat(-1, pieces.Length).ToArray(); var distances = new double[pieces.Length];
        for (int i = 0; i < pieces.Length; i++)
        {
          double bestCoverage = 0;
          for (int edge = 0; edge < part.Edges.Count; edge++)
            if ((recoverWidths==null || recoverWidths[edge]>0) &&
              MatchAllowance(pieces[i], part.Edges[edge], part, tolerance, out double allowance, out double coverage) && coverage > bestCoverage &&
              (recoverWidths==null || Math.Abs(allowance-recoverWidths[edge])<=Math.Max(tolerance,recoverWidths[edge]*MatchVariation)))
            { bestCoverage = coverage; indices[i] = edge; distances[i] = allowance; }
        }
        candidates.Add(new LegacyCandidate(obj, pieces, indices, distances));
      }
      var active = candidates.ToList();
      var sourceCorners=part.Edges.Count==1&&part.Edges[0].IsClosed?[]:
        (part.Outline.IsClosed?part.Edges.Select(edge=>edge.PointAtStart):
          part.Edges.Select(edge=>edge.PointAtStart).Append(part.Outline.PointAtEnd)).ToArray();
      bool changed;
      do
      {
        var offsetEnds = active.SelectMany(candidate => candidate.Pieces.Where((_, index) => candidate.Edges[index] >= 0))
          .Concat(state.Curves.OfType<Curve>()).SelectMany(curve => new[] { curve.PointAtStart, curve.PointAtEnd }).ToArray();
        bool Near(Point3d point, IEnumerable<Point3d> values) => values.Any(value => value.DistanceTo(point) <= tolerance * ConfiguredBoundaryToleranceFactor);
        bool Connector(Curve curve) => curve.IsLinear(tolerance) &&
          (Near(curve.PointAtStart, offsetEnds) && (Near(curve.PointAtEnd, offsetEnds) || Near(curve.PointAtEnd, sourceCorners)) ||
           Near(curve.PointAtEnd, offsetEnds) && Near(curve.PointAtStart, sourceCorners));
        var valid = active.Where(candidate => candidate.Pieces.Select((piece, index) => candidate.Edges[index] >= 0 || Connector(piece)).All(value => value)).ToList();
        changed = valid.Count != active.Count; active = valid;
      } while (changed);
      foreach (var candidate in active) Remember(candidate.Object);
      if(!part.Outline.IsClosed)
        state.OpenSide=GetSourceProfile(sources)?.Side is int savedSide && savedSide is 1 or -1 ? savedSide :
          InferOpenSide(part,state.Objects.Select(entry=>doc.Objects.FindId(entry.Id)?.Geometry).OfType<Curve>(),tolerance);
      if (settings.Type == SeamType.Edge && owned.Any(obj => !obj.IsDeleted && !processed.Contains(obj.Id)))
        throw new InvalidOperationException("Existing seam no longer follows the finished boundary. Use Part mode to rebuild it.");
      if (settings.Type == SeamType.Part) return;
      for (int edge = 0; edge < state.Curves.Length; edge++)
      {
        var matches = active.SelectMany(candidate => candidate.Pieces.Select((piece, index) =>
          (piece, Edge: candidate.Edges[index], Distance: candidate.Distances[index]))).Where(item => item.Edge == edge).ToArray();
        if (matches.Length == 0) continue;
        if (state.Curves[edge] != null || matches.Any(item => Math.Abs(item.Distance - matches[0].Distance) > Math.Max(tolerance, matches[0].Distance * MatchVariation)))
          throw new InvalidOperationException("Overlapping or conflicting allowances exist on one edge; remove the duplicate first.");
        var joined = Curve.JoinCurves(matches.Select(item => item.piece), tolerance);
        if (joined?.Length != 1)
        { if (joined != null) foreach (var curve in joined) curve.Dispose(); throw new InvalidOperationException("Existing edge allowance is disconnected; no geometry was changed."); }
        var result = joined[0];
        if (result.TangentAt(result.Domain.Mid) * part.Edges[edge].TangentAt(part.Edges[edge].Domain.Mid) < 0) result.Reverse();
        state.Curves[edge] = result; state.Distances[edge] = matches.Average(item => item.Distance);
      }
    }
    finally { foreach (var candidate in candidates) foreach (var piece in candidate.Pieces) piece.Dispose(); }
  }

  private static bool MatchAllowance(Curve candidate, Curve source, Part part, double tolerance, out double allowance, out double coverage)
  {
    allowance = coverage = 0;
    var distances = new List<double>(); var parameters = new List<double>();
    for (int i = 1; i <= ConfiguredMatchSamples; i++)
    {
      if (!candidate.NormalizedLengthParameter((double)i / (ConfiguredMatchSamples + 1), out double t)) continue;
      var point = candidate.PointAt(t);
      if (!source.ClosestPoint(point, out double s)) continue;
      var nearest = source.PointAt(s); var delta = point - nearest;
      if (delta.Length <= tolerance || part.Outline.IsClosed&&part.Outline.Contains(point, part.Plane, tolerance) != PointContainment.Outside) continue;
      if (!source.IsClosed && (nearest.DistanceTo(source.PointAtStart) <= tolerance || nearest.DistanceTo(source.PointAtEnd) <= tolerance)) continue;
      var tangent = source.TangentAt(s); var cutTangent = candidate.TangentAt(t);
      if (!tangent.Unitize() || !cutTangent.Unitize() || Math.Abs(tangent * cutTangent) < MatchCosine) continue;
      double side=Unit(delta)*Outward(tangent,part.Plane.Normal);
      if((part.Outline.IsClosed?side:Math.Abs(side))<MatchCosine)continue;
      distances.Add(delta.Length); parameters.Add(s);
    }
    if (distances.Count < Math.Max(3, ConfiguredMatchSamples / 2)) return false;
    allowance = distances.Average();
    if (distances.Max() - distances.Min() > Math.Max(tolerance * ConfiguredBoundaryToleranceFactor, allowance * MatchVariation)) return false;
    double length = source.GetLength();
    if (length <= tolerance) return false;
    coverage = source.GetLength(new Interval(parameters.Min(), parameters.Max())) / length;
    return coverage >= MinimumMatchCoverage;
  }

  private sealed class SourceEdit(RhinoObject obj) : IDisposable
  {
    internal Guid Id { get; } = obj.Id;
    internal Curve Before { get; } = ((Curve)obj.Geometry).DuplicateCurve();
    internal ObjectAttributes Attributes { get; } = obj.Attributes.Duplicate();
    internal string Origin { get; } = obj.Attributes.GetUserString(SourceCurveKey) ?? obj.Id.ToString("D");
    internal List<Curve> Selected { get; } = [];
    internal List<Curve> Remaining { get; } = [];
    internal bool GeometryChanged { get; set; }
    internal bool AttributesChanged { get; set; }
    public void Dispose()
    { Before.Dispose(); Attributes.Dispose(); foreach (var curve in Selected.Concat(Remaining)) curve.Dispose(); }
  }

  private static bool OnTargets(Curve curve, IReadOnlyList<Curve> targets, double tolerance) =>
    Enumerable.Range(0, ConfiguredMatchSamples).All(index => targets.Any(target =>
      Distance(target, curve.PointAtNormalizedLength((double)index / (ConfiguredMatchSamples - 1))) <= tolerance * ConfiguredBoundaryToleranceFactor));

  private static void PartitionSource(SourceEdit edit, IReadOnlyList<Curve> targets, double tolerance)
  {
    var source = edit.Before;
    if (OnTargets(source, targets, tolerance)) { edit.Selected.Add(source.DuplicateCurve()); return; }
    double epsilon = Math.Abs(source.Domain.Length) * ParameterFraction;
    var parameters = targets.SelectMany(edge => new[] { edge.PointAtStart, edge.PointAtEnd })
      .Select(point => source.ClosestPoint(point, out double t) && source.PointAt(t).DistanceTo(point) <= tolerance ? t : double.NaN)
      .Where(t => double.IsFinite(t) && t > source.Domain.T0 + epsilon && t < source.Domain.T1 - epsilon &&
        source.GetLength(new Interval(source.Domain.T0, t)) > tolerance && source.GetLength(new Interval(t, source.Domain.T1)) > tolerance)
      .OrderBy(t => t).Aggregate(new List<double>(), (values, t) =>
        { if (values.Count == 0 || t - values[^1] > epsilon && source.GetLength(new Interval(values[^1], t)) > tolerance) values.Add(t); return values; });
    var pieces = TrimSections(source, parameters).ToArray();
    try
    {
      var selected = pieces.Where(piece => OnTargets(piece, targets, tolerance)).ToArray();
      if (selected.Length == 0) return;
      if (selected.Length == pieces.Length) { edit.Selected.Add(source.DuplicateCurve()); return; }
      var remaining = pieces.Except(selected).ToArray();
      var moved = Curve.JoinCurves(selected, tolerance, preserveDirection: true);
      if (moved == null || moved.Length == 0) throw new InvalidOperationException("Cannot preserve the selected finished section.");
      edit.Selected.AddRange(moved);
      var kept = Curve.JoinCurves(remaining, tolerance, preserveDirection: true);
      if (kept == null || kept.Length == 0) throw new InvalidOperationException("Cannot preserve the unselected finished sections.");
      edit.Remaining.AddRange(kept);
    }
    finally { foreach (var piece in pieces) piece.Dispose(); }
  }

  private static ObjectAttributes ConvertedAttributes(RhinoDoc doc, ObjectAttributes before, int cuttingLayer, string owner, string root)
  {
    var attributes = before.Duplicate();
    attributes.SetUserString(SourceOwnerKey, owner);
    attributes.SetUserString(SourceRootKey, root);
    if (_settings.Allowance == 0)
    {
      UseFinishedEdgeForCut(doc,attributes,cuttingLayer);
    }
    else
    {
      try { RestoreFinishedEdge(doc,attributes,FinishedLayerName); }
      catch { attributes.Dispose(); throw; }
    }
    return attributes;
  }

  private static void UseFinishedEdgeForCut(RhinoDoc doc,ObjectAttributes attributes,int cuttingLayer)
  {
    if(attributes.GetUserString(FinishedLayerKey)==null)
      attributes.SetUserString(FinishedLayerKey,doc.Layers[attributes.LayerIndex].FullPath);
    attributes.SetUserString(FinishedCutKey,"1");
    attributes.LayerIndex=cuttingLayer;
  }

  private static void RestoreFinishedEdge(RhinoDoc doc,ObjectAttributes attributes,string fallbackLayer)
  {
    string previous=attributes.GetUserString(FinishedLayerKey)??fallbackLayer;
    int layer=doc.Layers.FindByFullPath(previous,-1);
    if(layer<0)layer=UzipCommon.EnsureLayer(doc,previous);
    if(layer<0)throw new InvalidOperationException("Cannot restore the finished-edge layer.");
    attributes.LayerIndex=layer;
    attributes.SetUserString(FinishedCutKey,null);
    attributes.SetUserString(FinishedLayerKey,null);
  }

  private static bool Commit(RhinoDoc doc, Part part, Existing existing, Plan plan, SessionHistory? history = null,SeamOptions? options=null)
  {
    var settings=options??_settings;
    HistoryRecord? record = null;
    var added = new List<Guid>();
    var deleted = new List<uint>();
    var edits = new List<SourceEdit>();
    int newGroup = -1;
    var notchChanges=new SeamChanges(doc);
    try
    {
      if (part.Sources.Any(source => !SnapshotMatches(doc.Objects.FindId(source.Id), source.Serial, source.GeometryCrc, source.AttributesCrc)) ||
        existing.Objects.Any(source => !SnapshotMatches(doc.Objects.FindId(source.Id), source.Serial, source.GeometryCrc, source.AttributesCrc)))
        throw new InvalidOperationException("Source or allowance objects changed during preview. Pick the part again.");
      if (existing.Objects.Any(source => doc.Objects.FindId(source.Id) is not { IsLocked: false, IsReference: false, IsDeletable: true }))
        throw new InvalidOperationException("An existing allowance is locked or referenced; nothing was changed.");
      if (history != null) record = new HistoryRecord(doc, part.Sources.Select(source => source.Id).Concat(existing.Objects.Select(source => source.Id)));
      var targets = settings.Type == SeamType.Part ? part.Edges.ToArray() : part.Edges.Where((_, index) => part.Includes(index)).ToArray();
      foreach (var source in part.Sources)
      {
        var obj = doc.Objects.FindId(source.Id)!;
        if (obj.IsLocked || obj.IsReference) throw new InvalidOperationException("A finished boundary is locked or referenced; nothing was changed.");
        var edit = new SourceEdit(obj); edits.Add(edit);
        if (part.Recovered != null && part.Recovered.Trimmed.TryGetValue(edit.Id, out var closing))
          edit.Remaining.Add(closing.DuplicateCurve());
        if (!existing.ZeroSources.Contains(edit.Id) && (settings.Allowance == 0 || IsFinishedCut(obj)))
          PartitionSource(edit, targets, doc.ModelAbsoluteTolerance);
      }
      if (settings.Allowance == 0 && !edits.Any(edit => edit.Selected.Count > 0))
        throw new InvalidOperationException("The chosen finished section could not be detached; nothing was changed.");
      if (!HistoryBreakWarning.ConfirmEdits(doc, nameof(vSeam), existing.Objects.Select(item => item.Id)
            .Concat(edits.Where(edit => edit.Remaining.Count > 0).Select(edit => edit.Id))))
        return false;
      var sourceIds = part.Sources.Select(source => source.Id).ToHashSet();
      string root = edits.Select(edit => edit.Attributes.GetUserString(SourceRootKey))
        .FirstOrDefault(value => Guid.TryParse(value, out var id) && sourceIds.Contains(id)) ?? part.Sources[0].Id.ToString("D");
      int layer = LayerSelector.IsCurrentLayerValue(settings.Layer, DuplicateCommandSupport.CurrentLayerOption)
        ? doc.Layers.CurrentLayerIndex : UzipCommon.EnsureLayer(doc, settings.Layer, NewCutLayerColor);
      if (layer < 0) throw new InvalidOperationException("Cannot create the seam output layer.");
      using var notches=new AllowanceNotchTracking(doc,part,settings.Allowance>0?
        existing.Objects.Select(item=>doc.Objects.FindId(item.Id)).OfType<RhinoObject>():[],existing.Distances);
      var replacementCuts=new List<AllowanceResult>();
      foreach (var piece in plan.Pieces)
      {
        if (piece.Role == "edge" && piece.Allowance == 0) continue; // Exact source curves supply these cut edges, without coincident copies.
        using var attributes = new ObjectAttributes { LayerIndex = layer };
        foreach (int group in part.Groups.Where(index => doc.Groups[index] is { IsDeleted: false })) attributes.AddToGroup(group);
        SetAllowanceAttributes(attributes,piece.Curve,part.Owner,part.Stamp,piece.Role,piece.Edge,piece.Allowance);
        var id = doc.Objects.AddCurve(piece.Curve, attributes);
        if (id == Guid.Empty) throw new InvalidOperationException("Rhino could not add the complete seam.");
        added.Add(id);
        replacementCuts.Add(new(id,piece));
      }
      // Stage detached curves before replacing any joined source. The original survives every failed addition.
      foreach (var edit in edits.Where(edit => edit.Selected.Count > 0 && edit.Remaining.Count > 0))
      {
        using var converted = ConvertedAttributes(doc, edit.Attributes, layer, part.Owner, root);
        converted.SetUserString(SourceCurveKey, edit.Origin);
        foreach (var curve in edit.Selected)
        {
          var id = doc.Objects.AddCurve(curve, converted);
          if (id == Guid.Empty) throw new InvalidOperationException("Cannot add the detached cutting/finished section.");
          added.Add(id);
        }
        using var remainingAttributes = edit.Attributes.Duplicate();
        remainingAttributes.SetUserString(SourceOwnerKey, part.Owner);
        remainingAttributes.SetUserString(SourceRootKey, root);
        remainingAttributes.SetUserString(SourceCurveKey, edit.Origin);
        foreach (var curve in edit.Remaining.Skip(1))
        {
          var id = doc.Objects.AddCurve(curve, remainingAttributes);
          if (id == Guid.Empty) throw new InvalidOperationException("Cannot preserve the remaining joined curve.");
          added.Add(id);
        }
      }
      foreach (var edit in edits)
      {
        if (edit.Remaining.Count > 0)
        {
          if (!doc.Objects.Replace(edit.Id, edit.Remaining[0])) throw new InvalidOperationException("Cannot split the original joined curve.");
          edit.GeometryChanged = true;
        }
        using var attributes = edit.Selected.Count > 0 && edit.Remaining.Count == 0
          ? ConvertedAttributes(doc, edit.Attributes, layer, part.Owner, root) : edit.Attributes.Duplicate();
        if (part.Recovered != null && attributes.GetUserString(OwnerKey) != null)
        {
          ClearSplitAllowanceLink(attributes);
          if (attributes.Name == AllowanceObjectName) attributes.Name = string.Empty;
        }
        if (existing.ZeroSources.Contains(edit.Id))
        {
          if (attributes.GetUserString(FinishedLayerKey) == null) attributes.SetUserString(FinishedLayerKey, FinishedLayerName);
          UseFinishedEdgeForCut(doc, attributes, layer);
        }
        LinkFinishedSource(attributes,part.Owner,root,edit.Origin);
        if (!doc.Objects.ModifyAttributes(edit.Id, attributes, true)) throw new InvalidOperationException("Cannot update the finished/cutting edge layer.");
        edit.AttributesChanged = true;
      }
      if (part.Groups.Length == 0 && (added.Count > 0 || edits.Any(edit => edit.Selected.Count > 0)))
      {
        newGroup = doc.Groups.Add(part.Sources.Select(source => source.Id).Concat(added));
        if (newGroup < 0) throw new InvalidOperationException("Could not group the allowance with its finished boundary.");
      }
      notches.Apply(doc,replacementCuts,notchChanges,plan.Allowances,record);
      foreach (var previous in existing.Objects)
      {
        if (!doc.Objects.Delete(previous.Id, true)) throw new InvalidOperationException("Could not replace an existing allowance.");
        deleted.Add(previous.Serial);
      }
      if (plan.Allowances != null)
      {
        string stamp = WriteProfile(doc, part, plan.Allowances, Guid.Parse(root), plan.OffsetSide,settings);
        foreach (var id in added)
        {
          var obj = doc.Objects.FindId(id)!;
          if (obj.Attributes.GetUserString(OwnerKey) != part.Owner) continue;
          using var attributes = obj.Attributes.Duplicate(); attributes.SetUserString(StampKey, stamp);
          if (!doc.Objects.ModifyAttributes(id, attributes, true)) throw new InvalidOperationException("Cannot preserve the updated seam ownership.");
        }
      }
      Log.Write(Section, $"Applied owner={part.Owner} type={settings.Type} allowance={settings.Allowance:G17} edges={plan.AffectedEdges} added={added.Count} replaced={deleted.Count}");
      if (record != null) { record.Complete(doc, added, newGroup); history!.Push(record); record = null; }
      notchChanges.Complete();
      return true;
    }
    catch (Exception ex)
    {
      foreach (var serial in deleted) if (!doc.Objects.Undelete(serial)) Log.Write(Section, $"Rollback could not restore object serial={serial}");
      if (newGroup >= 0) doc.Groups.Delete(newGroup);
      foreach (var id in added) if (!doc.Objects.Delete(id, true)) Log.Write(Section, $"Rollback could not remove staged object={id}");
      foreach (var edit in edits.AsEnumerable().Reverse())
      {
        if (edit.GeometryChanged && !doc.Objects.Replace(edit.Id, edit.Before)) Log.Write(Section, $"Rollback could not restore finished curve={edit.Id}");
        if ((edit.GeometryChanged || edit.AttributesChanged) && !doc.Objects.ModifyAttributes(edit.Id, edit.Attributes, true))
          Log.Write(Section, $"Rollback could not restore finished attributes={edit.Id}");
      }
      Log.Write(Section, $"Apply failed: {ex}");
      RhinoApp.WriteLine($"vSeam: {ex.Message}");
      return false;
    }
    finally { notchChanges.Dispose(); record?.Dispose(); foreach (var edit in edits) edit.Dispose(); }
  }
}
